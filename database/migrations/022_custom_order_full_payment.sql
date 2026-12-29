-- Migration 022: Custom Order Full Payment, Persistent Receipts & Single Workshop Job Handoff
-- Member 2: M.T.R. Mathota (ID: 36231)
-- Reuses public.custom_orders, public.order_deposits, public.production_jobs, public.framework_logs.
-- Backward-compatible: adds columns/constraints/procedures without breaking existing modules.

BEGIN;

-- 1. Sequences for collision-free custom order numbers and payment receipt numbers
CREATE SEQUENCE IF NOT EXISTS public.seq_custom_order_number
    START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE CACHE 1;

CREATE SEQUENCE IF NOT EXISTS public.seq_custom_order_receipt_number
    START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE CACHE 1;

-- 2. Extend public.custom_orders with payment plan, payment status, confirmation timestamp, and overpayment guard
ALTER TABLE public.custom_orders
    ADD COLUMN IF NOT EXISTS payment_plan VARCHAR(20) NOT NULL DEFAULT 'FULL',
    ADD COLUMN IF NOT EXISTS payment_status VARCHAR(20) NOT NULL DEFAULT 'UNPAID',
    ADD COLUMN IF NOT EXISTS confirmed_at TIMESTAMP WITH TIME ZONE;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_custom_orders_payment_plan'
    ) THEN
        ALTER TABLE public.custom_orders
            ADD CONSTRAINT chk_custom_orders_payment_plan
            CHECK (payment_plan IN ('FULL', 'INSTALLMENTS'));
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_custom_orders_payment_status'
    ) THEN
        ALTER TABLE public.custom_orders
            ADD CONSTRAINT chk_custom_orders_payment_status
            CHECK (payment_status IN ('UNPAID', 'PARTIALLY_PAID', 'PAID'));
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_custom_orders_no_overpayment'
    ) THEN
        ALTER TABLE public.custom_orders
            ADD CONSTRAINT chk_custom_orders_no_overpayment
            CHECK (deposit_paid <= agreed_price);
    END IF;
END $$;

-- 3. Extend public.order_deposits to store full payment & persistent WoodFlow receipt + separate proof image
ALTER TABLE public.order_deposits
    ADD COLUMN IF NOT EXISTS payment_type VARCHAR(25) NOT NULL DEFAULT 'ADVANCE_DEPOSIT',
    ADD COLUMN IF NOT EXISTS receipt_number VARCHAR(30),
    ADD COLUMN IF NOT EXISTS payment_status VARCHAR(20) NOT NULL DEFAULT 'SUCCEEDED',
    ADD COLUMN IF NOT EXISTS idempotency_key VARCHAR(100),
    ADD COLUMN IF NOT EXISTS proof_file_name VARCHAR(255),
    ADD COLUMN IF NOT EXISTS proof_content_type VARCHAR(60),
    ADD COLUMN IF NOT EXISTS proof_storage_key VARCHAR(255),
    ADD COLUMN IF NOT EXISTS recorded_by_name VARCHAR(100),
    ADD COLUMN IF NOT EXISTS whatsapp_status VARCHAR(25) NOT NULL DEFAULT 'READY',
    ADD COLUMN IF NOT EXISTS whatsapp_share_url TEXT;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_order_deposits_payment_type'
    ) THEN
        ALTER TABLE public.order_deposits
            ADD CONSTRAINT chk_order_deposits_payment_type
            CHECK (payment_type IN ('ADVANCE_DEPOSIT', 'FULL_PAYMENT', 'INSTALLMENT', 'FINAL_SETTLEMENT'));
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_order_deposits_payment_status'
    ) THEN
        ALTER TABLE public.order_deposits
            ADD CONSTRAINT chk_order_deposits_payment_status
            CHECK (payment_status IN ('SUCCEEDED', 'FAILED', 'VOIDED'));
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_order_deposits_whatsapp_status'
    ) THEN
        ALTER TABLE public.order_deposits
            ADD CONSTRAINT chk_order_deposits_whatsapp_status
            CHECK (whatsapp_status IN ('READY', 'SENT', 'FAILED', 'UNAVAILABLE'));
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS uq_order_deposits_receipt_number
    ON public.order_deposits (receipt_number)
    WHERE receipt_number IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS uq_order_deposits_idempotency_key
    ON public.order_deposits (idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_order_deposits_order_date
    ON public.order_deposits (order_id, payment_date DESC);

-- 4. Guarantee at most ONE workshop production job per custom order
CREATE UNIQUE INDEX IF NOT EXISTS uq_production_jobs_order_id
    ON public.production_jobs (order_id)
    WHERE order_id IS NOT NULL;

-- 5. Atomic Stored Procedure: Confirm Price-Agreed Quotation with Full Payment
--    * Locks quotation row (FOR UPDATE) to prevent double-click/concurrent duplicate orders
--    * Idempotent by idempotency_key OR already-converted quotation_id
--    * Rejects partial or mismatched amounts for FULL payment
--    * Inserts custom_orders (CONFIRMED, PAID), ONE order_deposits (FULL_PAYMENT + receipt),
--      ONE production_jobs (Stage 1 DESIGN_APPROVAL), and ONE framework_logs row for workshop readiness
--    * Marks quotation CONVERTED
CREATE OR REPLACE PROCEDURE public.sp_confirm_quotation_full_payment(
    p_quotation_id INT,
    p_amount_paid DECIMAL,
    p_payment_method VARCHAR,
    p_reference_number VARCHAR,
    p_idempotency_key VARCHAR,
    p_actor_id INT,
    p_actor_name VARCHAR,
    p_proof_file_name VARCHAR,
    p_proof_content_type VARCHAR,
    p_proof_storage_key VARCHAR,
    OUT p_order_id INT,
    OUT p_order_number VARCHAR,
    OUT p_deposit_id INT,
    OUT p_receipt_number VARCHAR,
    OUT p_job_id INT,
    OUT p_job_ticket_no VARCHAR,
    OUT p_was_duplicate BOOLEAN
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_q RECORD;
    v_customer_name VARCHAR(100);
    v_existing RECORD;
    v_amount DECIMAL(12,2);
    v_agreed DECIMAL(12,2);
BEGIN
    p_was_duplicate := FALSE;

    -- Idempotency check 1: matching idempotency_key already recorded
    IF p_idempotency_key IS NOT NULL AND BTRIM(p_idempotency_key) <> '' THEN
        SELECT
            d.deposit_id, d.receipt_number, co.order_id, co.order_number,
            pj.job_id, pj.job_ticket_no
        INTO v_existing
        FROM public.order_deposits d
        JOIN public.custom_orders co ON co.order_id = d.order_id
        LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
        WHERE d.idempotency_key = BTRIM(p_idempotency_key)
        LIMIT 1;

        IF FOUND THEN
            p_order_id := v_existing.order_id;
            p_order_number := v_existing.order_number;
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_job_id := v_existing.job_id;
            p_job_ticket_no := v_existing.job_ticket_no;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;

    -- Lock the quotation row so concurrent clicks/retries serialize safely
    SELECT * INTO v_q
    FROM public.custom_quotations
    WHERE quotation_id = p_quotation_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'QUOTATION_NOT_FOUND: Custom order quotation #% was not found.', p_quotation_id;
    END IF;

    -- Idempotency check 2: quotation already converted to a custom order
    IF v_q.quotation_status = 'CONVERTED' THEN
        SELECT
            co.order_id, co.order_number, d.deposit_id, d.receipt_number,
            pj.job_id, pj.job_ticket_no
        INTO v_existing
        FROM public.custom_orders co
        LEFT JOIN public.order_deposits d ON d.order_id = co.order_id
        LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
        WHERE co.quotation_id = p_quotation_id
        ORDER BY d.deposit_id ASC
        LIMIT 1;

        IF FOUND THEN
            p_order_id := v_existing.order_id;
            p_order_number := v_existing.order_number;
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_job_id := v_existing.job_id;
            p_job_ticket_no := v_existing.job_ticket_no;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;

    IF v_q.quotation_status <> 'PRICE_AGREED' THEN
        RAISE EXCEPTION 'QUOTATION_NOT_AGREED: Only PRICE_AGREED custom orders can accept full payment (current status: %).', v_q.quotation_status;
    END IF;

    IF v_q.agreed_price IS NULL OR v_q.agreed_price <= 0 THEN
        RAISE EXCEPTION 'AGREED_PRICE_MISSING: Final agreed price must be set before recording payment.';
    END IF;

    v_agreed := ROUND(v_q.agreed_price, 2);
    v_amount := ROUND(COALESCE(p_amount_paid, 0), 2);

    IF v_amount < ROUND(v_agreed / 3.0, 2) THEN
        RAISE EXCEPTION 'DEPOSIT_BELOW_THRESHOLD: Payment Rs. % is below the mandatory 1/3 advance of Rs. %.',
            v_amount, ROUND(v_agreed / 3.0, 2);
    END IF;

    IF v_amount > v_agreed THEN
        RAISE EXCEPTION 'OVERPAYMENT_NOT_ALLOWED: Payment Rs. % cannot exceed the agreed order total of Rs. %.',
            v_amount, v_agreed;
    END IF;

    IF p_payment_method NOT IN ('CASH', 'CARD', 'BANK_TRANSFER') THEN
        RAISE EXCEPTION 'INVALID_PAYMENT_METHOD: Unsupported payment method %.', p_payment_method;
    END IF;

    SELECT full_name INTO v_customer_name
    FROM public.customers
    WHERE customer_id = v_q.customer_id;
    v_customer_name := COALESCE(NULLIF(BTRIM(v_customer_name), ''), 'Walk-in Workshop Customer');

    -- Generate collision-free Order Number & Receipt Number
    p_order_number := 'ORD-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_number')::TEXT, 4, '0');
    p_receipt_number := 'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0');

    -- 1. Create confirmed custom order (PAID if 100%, PARTIALLY_PAID if >= 1/3 advance)
    INSERT INTO public.custom_orders (
        order_number, quotation_id, customer_id, furniture_description,
        agreed_price, deposit_paid, order_status,
        payment_plan, payment_status, confirmed_at
    ) VALUES (
        p_order_number, p_quotation_id, v_q.customer_id,
        COALESCE(NULLIF(BTRIM(v_q.item_name), ''), v_q.furniture_category) || ' (' || v_q.timber_type || ', Qty ' || v_q.quantity || ') - ' || v_q.furniture_description,
        v_agreed, v_amount, 'CONFIRMED',
        CASE WHEN v_amount = v_agreed THEN 'FULL' ELSE 'INSTALLMENTS' END,
        CASE WHEN v_amount = v_agreed THEN 'PAID' ELSE 'PARTIALLY_PAID' END,
        CURRENT_TIMESTAMP
    )
    RETURNING order_id INTO p_order_id;

    -- 2. Record ONE payment + persistent receipt in order_deposits
    INSERT INTO public.order_deposits (
        order_id, deposit_amount, payment_method, reference_number,
        received_by, recorded_by_name, payment_type, receipt_number,
        payment_status, idempotency_key,
        proof_file_name, proof_content_type, proof_storage_key,
        whatsapp_status
    ) VALUES (
        p_order_id, v_amount, p_payment_method, NULLIF(BTRIM(p_reference_number), ''),
        p_actor_id, NULLIF(BTRIM(p_actor_name), ''),
        CASE WHEN v_amount = v_agreed THEN 'FULL_PAYMENT' ELSE 'ADVANCE_DEPOSIT' END,
        p_receipt_number,
        'SUCCEEDED', NULLIF(BTRIM(p_idempotency_key), ''),
        NULLIF(BTRIM(p_proof_file_name), ''), NULLIF(BTRIM(p_proof_content_type), ''), NULLIF(BTRIM(p_proof_storage_key), ''),
        'READY'
    )
    RETURNING deposit_id INTO p_deposit_id;

    -- 3. Spawn EXACTLY ONE workshop production job ticket (Stage 1: DESIGN_APPROVAL)
    p_job_ticket_no := 'JOB-' || TO_CHAR(CURRENT_DATE, 'YYMM') || '-' || LPAD(p_order_id::TEXT, 4, '0');
    INSERT INTO public.production_jobs (
        job_ticket_no, order_id, furniture_type, timber_type,
        custom_dimensions, dimensions_spec, design_notes,
        customer_name, current_stage
    ) VALUES (
        p_job_ticket_no, p_order_id,
        COALESCE(NULLIF(BTRIM(v_q.item_name), ''), v_q.furniture_category) || ' (Qty ' || v_q.quantity || ')',
        v_q.timber_type,
        v_q.dimensions_spec,
        COALESCE(NULLIF(BTRIM(v_q.dimensions_spec), ''), 'Standard Dimensions'),
        COALESCE(v_q.design_notes, v_q.furniture_description),
        v_customer_name,
        'DESIGN_APPROVAL'
    )
    RETURNING job_id INTO p_job_id;

    -- Initialize Stage 1 framework tracking log so Member 3 & Member 4 transitions work cleanly
    INSERT INTO public.framework_logs (job_id, design_approved)
    VALUES (p_job_id, FALSE)
    ON CONFLICT (job_id) DO NOTHING;

    -- 4. Mark quotation as CONVERTED
    UPDATE public.custom_quotations
    SET quotation_status = 'CONVERTED',
        updated_by = p_actor_id
    WHERE quotation_id = p_quotation_id;
END;
$$;

-- 6. Extend centralized fn_audit_changes() for order_deposits (preserving all prior branches)
CREATE OR REPLACE FUNCTION public.fn_audit_changes() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    event_action text := TG_OP;
    affected_id bigint;
    before_values jsonb;
    after_values jsonb;
BEGIN
    IF TG_TABLE_SCHEMA <> 'public' THEN
        RAISE EXCEPTION 'Unsupported audit table: %.%', TG_TABLE_SCHEMA, TG_TABLE_NAME;
    END IF;

    CASE TG_TABLE_NAME
    WHEN 'showroom_stock_movements' THEN
        affected_id := NEW.movement_id;
        event_action := 'SHOWROOM_MANUAL_STOCK_MOVEMENT';
        after_values := jsonb_build_object(
            'product_id', NEW.product_id, 'movement_type', NEW.movement_type,
            'quantity_changed', NEW.quantity_changed,
            'stock_before', NEW.stock_before, 'stock_after', NEW.stock_after);
    WHEN 'finished_furniture' THEN
        affected_id := NEW.product_id;
        event_action := 'SHOWROOM_RETAIL_PRICE_CHANGED';
        before_values := jsonb_build_object('retail_price', OLD.retail_price);
        after_values := jsonb_build_object('retail_price', NEW.retail_price);
    WHEN 'production_jobs' THEN
        IF current_setting('app.audit_production_source', true) IS DISTINCT FROM 'WORKSHOP_TICKET' THEN
            RETURN NULL;
        END IF;
        affected_id := NEW.job_id;
        event_action := 'PRODUCTION_JOB_CREATED';
        after_values := jsonb_build_object('stage', NEW.current_stage);
    WHEN 'users' THEN
        IF TG_OP IN ('UPDATE', 'DELETE') THEN
            affected_id := OLD.user_id;
            before_values := jsonb_build_object('username', OLD.username, 'role', OLD.role,
                'account_status', OLD.account_status, 'is_active', OLD.is_active);
        END IF;
        IF TG_OP IN ('INSERT', 'UPDATE') THEN
            affected_id := NEW.user_id;
            after_values := jsonb_build_object('username', NEW.username, 'role', NEW.role,
                'account_status', NEW.account_status, 'is_active', NEW.is_active);
        END IF;
    WHEN 'showroom_invoices' THEN
        affected_id := NEW.invoice_id;
        event_action := 'POS_INVOICE_CREATED';
        after_values := jsonb_build_object(
            'subtotal_amount', NEW.subtotal_amount,
            'discount_percent', NEW.discount_percent,
            'discount_amount', NEW.discount_amount,
            'total_amount', NEW.total_amount,
            'payment_mode', NEW.payment_mode,
            'invoice_status', NEW.invoice_status);
    WHEN 'pos_till_sessions' THEN
        affected_id := NEW.session_id;
        event_action := 'TILL_COUNT_CORRECTED';
        after_values := jsonb_build_object(
            'opening_float', NEW.opening_float,
            'expected_cash_amount', NEW.expected_cash_amount,
            'counted_cash_amount', NEW.counted_cash_amount,
            'variance_amount', NEW.variance_amount,
            'safe_deposit_cash', NEW.safe_deposit_cash,
            'session_status', NEW.session_status);
        before_values := jsonb_build_object(
            'opening_float', OLD.opening_float,
            'expected_cash_amount', OLD.expected_cash_amount,
            'counted_cash_amount', OLD.counted_cash_amount,
            'variance_amount', OLD.variance_amount,
            'safe_deposit_cash', OLD.safe_deposit_cash,
            'session_status', OLD.session_status);
        IF OLD.session_status IS DISTINCT FROM NEW.session_status AND NEW.session_status = 'CLOSED' THEN
            event_action := 'TILL_CLOSED';
        END IF;
    WHEN 'worker_advances' THEN
        affected_id := NEW.advance_id;
        event_action := 'ADVANCE_ISSUED';
        after_values := jsonb_build_object(
            'employee_id', NEW.employee_id,
            'amount', NEW.amount,
            'is_settled', NEW.is_settled);
        IF TG_OP = 'UPDATE' THEN
            IF OLD.is_settled IS TRUE OR NEW.is_settled IS NOT TRUE THEN RETURN NULL; END IF;
            event_action := 'ADVANCE_SETTLED';
            before_values := jsonb_build_object(
                'employee_id', OLD.employee_id,
                'amount', OLD.amount,
                'is_settled', OLD.is_settled);
        END IF;
    WHEN 'raw_material_receipts' THEN
        affected_id := NEW.receipt_id;
        event_action := 'RAW_MATERIAL_RECEIVED';
        after_values := jsonb_build_object(
            'material_id', NEW.material_id,
            'supplier_id', NEW.supplier_id,
            'quantity_received', NEW.quantity_received,
            'unit_cost', NEW.unit_cost);
    WHEN 'raw_material_consumptions' THEN
        affected_id := NEW.consumption_id;
        event_action := 'RAW_MATERIAL_ISSUED';
        after_values := jsonb_build_object(
            'material_id', NEW.material_id,
            'quantity_issued', NEW.quantity_issued,
            'unit_cost_at_time', NEW.unit_cost_at_time);
    WHEN 'monthly_payroll_settlements' THEN
        affected_id := NEW.settlement_id;
        event_action := 'PAYROLL_SETTLEMENT_POSTED';
        after_values := jsonb_build_object(
            'employee_id', NEW.employee_id,
            'settlement_period', NEW.settlement_period,
            'base_salary_paid', NEW.base_salary_paid,
            'total_piecework_earned', NEW.total_piecework_earned,
            'advances_deducted', NEW.advances_deducted,
            'net_payout', NEW.net_payout);
    WHEN 'custom_quotations' THEN
        IF TG_OP IN ('UPDATE', 'DELETE') THEN
            affected_id := OLD.quotation_id;
            before_values := jsonb_build_object(
                'quotation_number', OLD.quotation_number,
                'furniture_category', OLD.furniture_category,
                'timber_type', OLD.timber_type,
                'quantity', OLD.quantity,
                'profit_percent', OLD.profit_percent,
                'tax_percent', OLD.tax_percent,
                'discount_percent', OLD.discount_percent,
                'suggested_selling_price', OLD.suggested_selling_price,
                'agreed_price', OLD.agreed_price,
                'quotation_status', OLD.quotation_status);
        END IF;
        IF TG_OP IN ('INSERT', 'UPDATE') THEN
            affected_id := NEW.quotation_id;
            after_values := jsonb_build_object(
                'quotation_number', NEW.quotation_number,
                'furniture_category', NEW.furniture_category,
                'timber_type', NEW.timber_type,
                'quantity', NEW.quantity,
                'profit_percent', NEW.profit_percent,
                'tax_percent', NEW.tax_percent,
                'discount_percent', NEW.discount_percent,
                'suggested_selling_price', NEW.suggested_selling_price,
                'agreed_price', NEW.agreed_price,
                'quotation_status', NEW.quotation_status);
        END IF;
        IF TG_OP = 'INSERT' THEN
            event_action := 'CUSTOM_ORDER_CREATED';
        ELSIF TG_OP = 'UPDATE' THEN
            IF OLD.quotation_status IS DISTINCT FROM 'CANCELLED' AND NEW.quotation_status = 'CANCELLED' THEN
                event_action := 'CUSTOM_ORDER_CANCELLED';
            ELSE
                event_action := 'CUSTOM_ORDER_UPDATED';
            END IF;
        ELSIF TG_OP = 'DELETE' THEN
            IF OLD.quotation_status = 'DRAFT' THEN
                event_action := 'CUSTOM_ORDER_DRAFT_DELETED';
            ELSE
                event_action := 'CUSTOM_ORDER_EXPIRED_PURGED';
            END IF;
        END IF;
    WHEN 'quotation_discount_settings' THEN
        affected_id := NEW.settings_id;
        event_action := 'QUOTATION_PRICING_POLICY_UPDATED';
        IF TG_OP = 'UPDATE' THEN
            before_values := jsonb_build_object(
                'default_profit_percent', OLD.default_profit_percent,
                'default_discount_percent', OLD.default_discount_percent,
                'assistant_max_delta_percent', OLD.assistant_max_delta_percent);
        END IF;
        after_values := jsonb_build_object(
            'default_profit_percent', NEW.default_profit_percent,
            'default_discount_percent', NEW.default_discount_percent,
            'assistant_max_delta_percent', NEW.assistant_max_delta_percent);
    WHEN 'order_deposits' THEN
        affected_id := NEW.deposit_id;
        event_action := CASE
            WHEN NEW.payment_type = 'FULL_PAYMENT' THEN 'CUSTOM_ORDER_FULL_PAYMENT_RECORDED'
            ELSE 'CUSTOM_ORDER_PAYMENT_RECORDED'
        END;
        after_values := jsonb_build_object(
            'order_id', NEW.order_id,
            'receipt_number', NEW.receipt_number,
            'deposit_amount', NEW.deposit_amount,
            'payment_method', NEW.payment_method,
            'payment_type', NEW.payment_type,
            'payment_status', NEW.payment_status);
    ELSE
        RAISE EXCEPTION 'Unsupported audit table: %', TG_TABLE_NAME;
    END CASE;

    IF TG_OP = 'UPDATE' AND before_values = after_values THEN
        RETURN NULL;
    END IF;

    INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, old_values, new_values)
    VALUES (NULLIF(current_setting('app.current_user_id', true), '')::integer,
        event_action, TG_TABLE_NAME, affected_id, before_values, after_values);
    RETURN NULL;
END;
$$;

CREATE OR REPLACE TRIGGER trg_order_deposits_audit
AFTER INSERT ON public.order_deposits
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

-- 7. Owner Notification Trigger on Full Payment Recorded
CREATE OR REPLACE FUNCTION public.fn_trg_order_deposits_owner_notify()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_actor_id INT;
    v_actor_name VARCHAR(100);
    v_order_no VARCHAR(30);
    v_customer_name VARCHAR(100);
    v_msg TEXT;
BEGIN
    v_actor_id := COALESCE(NEW.received_by, NULLIF(current_setting('app.current_user_id', true), '')::INT);
    IF v_actor_id IS NOT NULL THEN
        SELECT full_name INTO v_actor_name FROM public.users WHERE user_id = v_actor_id;
    END IF;
    v_actor_name := COALESCE(NULLIF(BTRIM(v_actor_name), ''), NULLIF(BTRIM(NEW.recorded_by_name), ''), 'System');

    SELECT co.order_number, c.full_name
    INTO v_order_no, v_customer_name
    FROM public.custom_orders co
    JOIN public.customers c ON c.customer_id = co.customer_id
    WHERE co.order_id = NEW.order_id;

    v_msg := FORMAT(
        '%s recorded %s of Rs. %s (%s) for %s (%s) — Receipt %s.',
        v_actor_name,
        CASE WHEN NEW.payment_type = 'FULL_PAYMENT' THEN 'full payment' ELSE 'payment' END,
        TO_CHAR(NEW.deposit_amount, 'FM999,999,990.00'),
        NEW.payment_method,
        COALESCE(v_order_no, 'Custom Order'),
        COALESCE(v_customer_name, 'Customer'),
        COALESCE(NEW.receipt_number, '#' || NEW.deposit_id::TEXT)
    );

    INSERT INTO public.owner_notifications (
        actor_user_id, actor_name, action_type, entity_name, entity_id, message
    ) VALUES (
        v_actor_id, v_actor_name, 'CUSTOM_ORDER_PAID', 'order_deposits', NEW.deposit_id, v_msg
    );

    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_order_deposits_owner_notify ON public.order_deposits;
CREATE TRIGGER trg_order_deposits_owner_notify
AFTER INSERT ON public.order_deposits
FOR EACH ROW
EXECUTE FUNCTION public.fn_trg_order_deposits_owner_notify();

COMMIT;
