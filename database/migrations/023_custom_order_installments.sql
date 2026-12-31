-- Migration 023: Custom Order Installment Agreements, Schedules & Reusable Policy
-- Member 2: M.T.R. Mathota (ID: 36231)
-- Designed so Member 1 (POS) can reuse installment_policy_settings, installment_agreements,
-- installment_schedule_items, and fn_calculate_installment_plan for non-custom orders later.
-- Preserves existing full-payment and 1/3 advance flows without modifying POS tables.

BEGIN;

-- 1. Sequence for collision-free installment agreement numbers (INST-YYYYMMDD-0001)
CREATE SEQUENCE IF NOT EXISTS public.seq_installment_agreement_number
    START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE CACHE 1;

-- 2. Configurable Installment Policy (singleton row, Owner-editable, never hardcoded)
CREATE TABLE IF NOT EXISTS public.installment_policy_settings (
    settings_id SMALLINT PRIMARY KEY DEFAULT 1 CHECK (settings_id = 1),
    default_charge_type VARCHAR(15) NOT NULL DEFAULT 'PERCENT'
        CHECK (default_charge_type IN ('PERCENT', 'FIXED')),
    default_charge_value NUMERIC(12, 2) NOT NULL DEFAULT 5.00
        CHECK (default_charge_value >= 0),
    default_completion_discount_percent NUMERIC(5, 2) NOT NULL DEFAULT 3.00
        CHECK (default_completion_discount_percent >= 0 AND default_completion_discount_percent <= 50),
    min_initial_payment_percent NUMERIC(5, 2) NOT NULL DEFAULT 50.00
        CHECK (min_initial_payment_percent >= 50 AND min_initial_payment_percent <= 100),
    updated_by INT REFERENCES public.users (user_id),
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

INSERT INTO public.installment_policy_settings (
    settings_id, default_charge_type, default_charge_value,
    default_completion_discount_percent, min_initial_payment_percent
)
VALUES (1, 'PERCENT', 5.00, 3.00, 50.00)
ON CONFLICT (settings_id) DO NOTHING;

-- 3. Reusable Installment Agreements table
--    source_type allows Member 1 to attach RETAIL_ORDER later without altering custom orders.
CREATE TABLE IF NOT EXISTS public.installment_agreements (
    agreement_id SERIAL PRIMARY KEY,
    agreement_number VARCHAR(30) NOT NULL UNIQUE,
    source_type VARCHAR(20) NOT NULL DEFAULT 'CUSTOM_ORDER'
        CHECK (source_type IN ('CUSTOM_ORDER', 'RETAIL_ORDER')),
    custom_order_id INT REFERENCES public.custom_orders (order_id) ON DELETE RESTRICT,
    quotation_id INT REFERENCES public.custom_quotations (quotation_id) ON DELETE RESTRICT,
    customer_id INT NOT NULL REFERENCES public.customers (customer_id) ON DELETE RESTRICT,

    -- Trusted customer & guarantor approval evidence
    is_trusted_customer BOOLEAN NOT NULL CHECK (is_trusted_customer = TRUE),
    guarantor_name VARCHAR(120) NOT NULL,
    guarantor_phone VARCHAR(30) NOT NULL,
    guarantor_nic VARCHAR(40) NOT NULL,
    guarantor_address TEXT NOT NULL,
    guarantee_notes TEXT,
    guarantee_file_name VARCHAR(255),
    guarantee_content_type VARCHAR(60),
    guarantee_storage_key VARCHAR(255),

    approved_by_user_id INT NOT NULL REFERENCES public.users (user_id),
    approved_by_name VARCHAR(100) NOT NULL,
    approved_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,

    -- Plan & collection rules
    collection_option VARCHAR(25) NOT NULL
        CHECK (collection_option IN ('KEEP_IN_SHOP', 'EARLY_COLLECTION')),
    installment_count INT NOT NULL
        CHECK (installment_count IN (3, 6)),
    delivery_eligible BOOLEAN NOT NULL DEFAULT FALSE,

    -- Financial snapshot
    original_agreed_price NUMERIC(12, 2) NOT NULL CHECK (original_agreed_price > 0),
    charge_type VARCHAR(15) NOT NULL CHECK (charge_type IN ('PERCENT', 'FIXED')),
    charge_value NUMERIC(12, 2) NOT NULL CHECK (charge_value >= 0),
    additional_charge_amount NUMERIC(12, 2) NOT NULL CHECK (additional_charge_amount >= 0),
    final_installment_total NUMERIC(12, 2) NOT NULL CHECK (final_installment_total >= original_agreed_price),
    min_initial_payment_amount NUMERIC(12, 2) NOT NULL CHECK (min_initial_payment_amount > 0),
    initial_payment_amount NUMERIC(12, 2) NOT NULL CHECK (initial_payment_amount >= min_initial_payment_amount),

    -- Option A completion discount
    completion_discount_percent NUMERIC(5, 2) NOT NULL DEFAULT 0.00
        CHECK (completion_discount_percent >= 0 AND completion_discount_percent <= 50),
    completion_discount_amount NUMERIC(12, 2) NOT NULL DEFAULT 0.00
        CHECK (completion_discount_amount >= 0),
    completion_discount_applied BOOLEAN NOT NULL DEFAULT FALSE,

    -- Running settlement state
    agreement_status VARCHAR(20) NOT NULL DEFAULT 'ACTIVE'
        CHECK (agreement_status IN ('ACTIVE', 'COMPLETED', 'CANCELLED')),
    total_paid NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (total_paid >= 0),
    remaining_balance NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (remaining_balance >= 0),
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE UNIQUE INDEX IF NOT EXISTS uq_installment_agreements_custom_order_id
    ON public.installment_agreements (custom_order_id)
    WHERE custom_order_id IS NOT NULL;

CREATE UNIQUE INDEX IF NOT EXISTS uq_installment_agreements_quotation_id
    ON public.installment_agreements (quotation_id)
    WHERE quotation_id IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_installment_agreements_customer_status
    ON public.installment_agreements (customer_id, agreement_status);

-- 4. Installment Schedule Items (3 or 6 remaining installments with custom manual due dates)
CREATE TABLE IF NOT EXISTS public.installment_schedule_items (
    schedule_item_id SERIAL PRIMARY KEY,
    agreement_id INT NOT NULL REFERENCES public.installment_agreements (agreement_id) ON DELETE CASCADE,
    installment_number INT NOT NULL CHECK (installment_number BETWEEN 1 AND 6),
    due_date DATE NOT NULL,
    scheduled_amount NUMERIC(12, 2) NOT NULL CHECK (scheduled_amount > 0),
    paid_amount NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (paid_amount >= 0),
    discount_applied_amount NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (discount_applied_amount >= 0),
    item_status VARCHAR(20) NOT NULL DEFAULT 'PENDING'
        CHECK (item_status IN ('PENDING', 'PARTIAL', 'PAID')),
    paid_at TIMESTAMP WITH TIME ZONE,
    last_deposit_id INT REFERENCES public.order_deposits (deposit_id),
    CONSTRAINT uq_installment_schedule_agreement_num UNIQUE (agreement_id, installment_number)
);

CREATE INDEX IF NOT EXISTS idx_installment_schedule_agreement_due
    ON public.installment_schedule_items (agreement_id, due_date);

-- 5. Link public.order_deposits to installment agreements (backward-compatible)
ALTER TABLE public.order_deposits
    ADD COLUMN IF NOT EXISTS agreement_id INT REFERENCES public.installment_agreements (agreement_id),
    ADD COLUMN IF NOT EXISTS installment_number INT,
    ADD COLUMN IF NOT EXISTS completion_discount_applied NUMERIC(12, 2) NOT NULL DEFAULT 0.00;

CREATE INDEX IF NOT EXISTS idx_order_deposits_agreement_id
    ON public.order_deposits (agreement_id, payment_date ASC)
    WHERE agreement_id IS NOT NULL;

-- 6. Pure Reusable PL/pgSQL Calculation Function (usable by Member 2 and Member 1)
CREATE OR REPLACE FUNCTION public.fn_calculate_installment_plan(
    p_original_price NUMERIC,
    p_charge_type VARCHAR,
    p_charge_value NUMERIC,
    p_min_initial_percent NUMERIC,
    p_collection_option VARCHAR,
    p_completion_discount_percent NUMERIC
)
RETURNS TABLE (
    additional_charge_amount NUMERIC(12, 2),
    final_installment_total NUMERIC(12, 2),
    min_initial_payment_amount NUMERIC(12, 2),
    eligible_completion_discount NUMERIC(12, 2)
)
LANGUAGE plpgsql
IMMUTABLE
AS $$
DECLARE
    v_orig NUMERIC(12, 2) := ROUND(GREATEST(COALESCE(p_original_price, 0), 0), 2);
    v_cval NUMERIC(12, 2) := ROUND(GREATEST(COALESCE(p_charge_value, 0), 0), 2);
    v_min_pct NUMERIC(5, 2) := GREATEST(COALESCE(p_min_initial_percent, 50.00), 50.00);
    v_disc_pct NUMERIC(5, 2) := CASE
        WHEN p_collection_option = 'KEEP_IN_SHOP' THEN GREATEST(COALESCE(p_completion_discount_percent, 0), 0)
        ELSE 0.00
    END;
BEGIN
    IF p_charge_type = 'FIXED' THEN
        additional_charge_amount := v_cval;
    ELSE
        additional_charge_amount := ROUND(v_orig * v_cval / 100.0, 2);
    END IF;

    final_installment_total := ROUND(v_orig + additional_charge_amount, 2);
    min_initial_payment_amount := ROUND(final_installment_total * v_min_pct / 100.0, 2);
    eligible_completion_discount := ROUND(final_installment_total * v_disc_pct / 100.0, 2);
    RETURN NEXT;
END;
$$;

-- 7. Atomic Stored Procedure: Create Custom Order Installment Agreement + Initial >=50% Payment + 1 Production Job
CREATE OR REPLACE PROCEDURE public.sp_create_custom_order_installment_agreement(
    p_quotation_id INT,
    p_is_trusted_customer BOOLEAN,
    p_guarantor_name VARCHAR,
    p_guarantor_phone VARCHAR,
    p_guarantor_nic VARCHAR,
    p_guarantor_address TEXT,
    p_guarantee_notes TEXT,
    p_guarantee_file_name VARCHAR,
    p_guarantee_content_type VARCHAR,
    p_guarantee_storage_key VARCHAR,
    p_collection_option VARCHAR,
    p_installment_count INT,
    p_charge_type VARCHAR,
    p_charge_value NUMERIC,
    p_completion_discount_percent NUMERIC,
    p_due_dates DATE[],
    p_initial_payment_amount NUMERIC,
    p_payment_method VARCHAR,
    p_reference_number VARCHAR,
    p_idempotency_key VARCHAR,
    p_actor_id INT,
    p_actor_name VARCHAR,
    p_proof_file_name VARCHAR,
    p_proof_content_type VARCHAR,
    p_proof_storage_key VARCHAR,
    OUT p_agreement_id INT,
    OUT p_agreement_number VARCHAR,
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
    v_policy RECORD;
    v_calc RECORD;
    v_existing RECORD;
    v_customer_name VARCHAR(100);
    v_initial NUMERIC(12, 2);
    v_remaining NUMERIC(12, 2);
    v_base_installment NUMERIC(12, 2);
    v_item_amount NUMERIC(12, 2);
    v_allocated NUMERIC(12, 2) := 0.00;
    v_idx INT;
    v_prev_date DATE;
    v_disc_pct NUMERIC(5, 2);
BEGIN
    p_was_duplicate := FALSE;

    -- Idempotency check 1: matching idempotency_key already recorded
    IF p_idempotency_key IS NOT NULL AND BTRIM(p_idempotency_key) <> '' THEN
        SELECT
            ia.agreement_id, ia.agreement_number, co.order_id, co.order_number,
            d.deposit_id, d.receipt_number, pj.job_id, pj.job_ticket_no
        INTO v_existing
        FROM public.order_deposits d
        JOIN public.custom_orders co ON co.order_id = d.order_id
        JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
        LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
        WHERE d.idempotency_key = BTRIM(p_idempotency_key)
        LIMIT 1;

        IF FOUND THEN
            p_agreement_id := v_existing.agreement_id;
            p_agreement_number := v_existing.agreement_number;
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

    -- Lock the quotation row so concurrent submissions serialize cleanly
    SELECT * INTO v_q
    FROM public.custom_quotations
    WHERE quotation_id = p_quotation_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'QUOTATION_NOT_FOUND: Custom order quotation #% was not found.', p_quotation_id;
    END IF;

    -- Idempotency check 2: already converted to an installment agreement
    IF v_q.quotation_status = 'CONVERTED' THEN
        SELECT
            ia.agreement_id, ia.agreement_number, co.order_id, co.order_number,
            d.deposit_id, d.receipt_number, pj.job_id, pj.job_ticket_no
        INTO v_existing
        FROM public.installment_agreements ia
        JOIN public.custom_orders co ON co.order_id = ia.custom_order_id
        LEFT JOIN public.order_deposits d ON d.agreement_id = ia.agreement_id
        LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
        WHERE ia.quotation_id = p_quotation_id
        ORDER BY d.deposit_id ASC
        LIMIT 1;

        IF FOUND THEN
            p_agreement_id := v_existing.agreement_id;
            p_agreement_number := v_existing.agreement_number;
            p_order_id := v_existing.order_id;
            p_order_number := v_existing.order_number;
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_job_id := v_existing.job_id;
            p_job_ticket_no := v_existing.job_ticket_no;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;

        RAISE EXCEPTION 'QUOTATION_ALREADY_CONVERTED: This custom order has already been confirmed with another payment.';
    END IF;

    IF v_q.quotation_status <> 'PRICE_AGREED' THEN
        RAISE EXCEPTION 'QUOTATION_NOT_AGREED: Only PRICE_AGREED custom orders can start an installment agreement.';
    END IF;

    IF v_q.agreed_price IS NULL OR v_q.agreed_price <= 0 THEN
        RAISE EXCEPTION 'AGREED_PRICE_MISSING: Final agreed price must be set before creating an installment agreement.';
    END IF;

    IF COALESCE(p_is_trusted_customer, FALSE) IS NOT TRUE THEN
        RAISE EXCEPTION 'TRUSTED_CUSTOMER_REQUIRED: Installment plans require Owner approval for a trusted customer.';
    END IF;

    IF NULLIF(BTRIM(COALESCE(p_guarantor_name, '')), '') IS NULL
       OR NULLIF(BTRIM(COALESCE(p_guarantor_phone, '')), '') IS NULL
       OR NULLIF(BTRIM(COALESCE(p_guarantor_nic, '')), '') IS NULL
       OR NULLIF(BTRIM(COALESCE(p_guarantor_address, '')), '') IS NULL THEN
        RAISE EXCEPTION 'GUARANTOR_REQUIRED: Guarantor name, phone, NIC/ID, and address are required.';
    END IF;

    IF p_collection_option NOT IN ('KEEP_IN_SHOP', 'EARLY_COLLECTION') THEN
        RAISE EXCEPTION 'INVALID_COLLECTION_OPTION: Collection option must be KEEP_IN_SHOP or EARLY_COLLECTION.';
    END IF;

    IF p_installment_count NOT IN (3, 6) THEN
        RAISE EXCEPTION 'INVALID_INSTALLMENT_COUNT: Installment plan must be 3 or 6 installments.';
    END IF;

    IF p_charge_type NOT IN ('PERCENT', 'FIXED') THEN
        RAISE EXCEPTION 'INVALID_CHARGE_TYPE: Additional charge type must be PERCENT or FIXED.';
    END IF;

    IF COALESCE(p_charge_value, -1) < 0 THEN
        RAISE EXCEPTION 'INVALID_CHARGE_VALUE: Additional charge cannot be negative.';
    END IF;

    IF p_payment_method NOT IN ('CASH', 'CARD', 'BANK_TRANSFER') THEN
        RAISE EXCEPTION 'INVALID_PAYMENT_METHOD: Unsupported payment method %.', p_payment_method;
    END IF;

    IF p_due_dates IS NULL OR array_length(p_due_dates, 1) IS DISTINCT FROM p_installment_count THEN
        RAISE EXCEPTION 'INVALID_DUE_DATES: Exactly % custom installment due dates are required.', p_installment_count;
    END IF;

    v_prev_date := NULL;
    FOR v_idx IN 1..p_installment_count LOOP
        IF p_due_dates[v_idx] IS NULL THEN
            RAISE EXCEPTION 'INVALID_DUE_DATES: All installment due dates must be valid dates.';
        END IF;
        IF v_prev_date IS NOT NULL AND p_due_dates[v_idx] <= v_prev_date THEN
            RAISE EXCEPTION 'INVALID_DUE_DATES: Installment due dates must be in strictly ascending order.';
        END IF;
        v_prev_date := p_due_dates[v_idx];
    END LOOP;

    SELECT * INTO v_policy FROM public.installment_policy_settings WHERE settings_id = 1;

    v_disc_pct := CASE
        WHEN p_collection_option = 'KEEP_IN_SHOP'
            THEN GREATEST(COALESCE(p_completion_discount_percent, v_policy.default_completion_discount_percent, 0), 0)
        ELSE 0.00
    END;

    SELECT * INTO v_calc
    FROM public.fn_calculate_installment_plan(
        v_q.agreed_price,
        p_charge_type,
        p_charge_value,
        COALESCE(v_policy.min_initial_payment_percent, 50.00),
        p_collection_option,
        v_disc_pct
    );

    v_initial := ROUND(COALESCE(p_initial_payment_amount, 0), 2);
    IF v_initial < v_calc.min_initial_payment_amount THEN
        RAISE EXCEPTION 'INITIAL_PAYMENT_BELOW_50_PERCENT: Initial payment Rs. % is below the mandatory % percent minimum of Rs. %.',
            v_initial, COALESCE(v_policy.min_initial_payment_percent, 50.00), v_calc.min_initial_payment_amount;
    END IF;

    IF v_initial >= v_calc.final_installment_total THEN
        RAISE EXCEPTION 'USE_FULL_PAYMENT: Initial payment covers 100 percent of the total. Please use Pay in Full instead.';
    END IF;

    v_remaining := ROUND(v_calc.final_installment_total - v_initial, 2);

    SELECT full_name INTO v_customer_name
    FROM public.customers
    WHERE customer_id = v_q.customer_id;
    v_customer_name := COALESCE(NULLIF(BTRIM(v_customer_name), ''), 'Walk-in Workshop Customer');

    -- Generate collision-free numbers
    p_agreement_number := 'INST-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_installment_agreement_number')::TEXT, 4, '0');
    p_order_number := 'ORD-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_number')::TEXT, 4, '0');
    p_receipt_number := 'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0');

    -- 1. Create confirmed custom order (agreed_price reflects final installment total)
    INSERT INTO public.custom_orders (
        order_number, quotation_id, customer_id, furniture_description,
        agreed_price, deposit_paid, order_status,
        payment_plan, payment_status, confirmed_at
    ) VALUES (
        p_order_number, p_quotation_id, v_q.customer_id,
        COALESCE(NULLIF(BTRIM(v_q.item_name), ''), v_q.furniture_category) || ' (' || v_q.timber_type || ', Qty ' || v_q.quantity || ') - ' || v_q.furniture_description,
        v_calc.final_installment_total, v_initial, 'CONFIRMED',
        'INSTALLMENTS', 'PARTIALLY_PAID', CURRENT_TIMESTAMP
    )
    RETURNING order_id INTO p_order_id;

    -- 2. Create installment agreement
    INSERT INTO public.installment_agreements (
        agreement_number, source_type, custom_order_id, quotation_id, customer_id,
        is_trusted_customer, guarantor_name, guarantor_phone, guarantor_nic, guarantor_address,
        guarantee_notes, guarantee_file_name, guarantee_content_type, guarantee_storage_key,
        approved_by_user_id, approved_by_name, approved_at,
        collection_option, installment_count, delivery_eligible,
        original_agreed_price, charge_type, charge_value, additional_charge_amount,
        final_installment_total, min_initial_payment_amount, initial_payment_amount,
        completion_discount_percent, completion_discount_amount, completion_discount_applied,
        agreement_status, total_paid, remaining_balance
    ) VALUES (
        p_agreement_number, 'CUSTOM_ORDER', p_order_id, p_quotation_id, v_q.customer_id,
        TRUE, BTRIM(p_guarantor_name), BTRIM(p_guarantor_phone), BTRIM(p_guarantor_nic), BTRIM(p_guarantor_address),
        NULLIF(BTRIM(COALESCE(p_guarantee_notes, '')), ''),
        NULLIF(BTRIM(COALESCE(p_guarantee_file_name, '')), ''),
        NULLIF(BTRIM(COALESCE(p_guarantee_content_type, '')), ''),
        NULLIF(BTRIM(COALESCE(p_guarantee_storage_key, '')), ''),
        p_actor_id, BTRIM(p_actor_name), CURRENT_TIMESTAMP,
        p_collection_option, p_installment_count, (p_collection_option = 'EARLY_COLLECTION'),
        ROUND(v_q.agreed_price, 2), p_charge_type, ROUND(p_charge_value, 2), v_calc.additional_charge_amount,
        v_calc.final_installment_total, v_calc.min_initial_payment_amount, v_initial,
        v_disc_pct, v_calc.eligible_completion_discount, FALSE,
        'ACTIVE', v_initial, v_remaining
    )
    RETURNING agreement_id INTO p_agreement_id;

    -- 3. Create 3 or 6 installment schedule rows with custom due dates
    v_base_installment := TRUNC(v_remaining / p_installment_count, 2);
    FOR v_idx IN 1..p_installment_count LOOP
        IF v_idx < p_installment_count THEN
            v_item_amount := v_base_installment;
            v_allocated := v_allocated + v_item_amount;
        ELSE
            v_item_amount := ROUND(v_remaining - v_allocated, 2);
        END IF;

        INSERT INTO public.installment_schedule_items (
            agreement_id, installment_number, due_date, scheduled_amount, paid_amount, item_status
        ) VALUES (
            p_agreement_id, v_idx, p_due_dates[v_idx], v_item_amount, 0.00, 'PENDING'
        );
    END LOOP;

    -- 4. Record initial >=50% payment + persistent WoodFlow receipt in order_deposits
    INSERT INTO public.order_deposits (
        order_id, agreement_id, installment_number,
        deposit_amount, payment_method, reference_number,
        received_by, recorded_by_name, payment_type, receipt_number,
        payment_status, idempotency_key,
        proof_file_name, proof_content_type, proof_storage_key,
        whatsapp_status
    ) VALUES (
        p_order_id, p_agreement_id, 0,
        v_initial, p_payment_method, NULLIF(BTRIM(COALESCE(p_reference_number, '')), ''),
        p_actor_id, NULLIF(BTRIM(p_actor_name), ''),
        'ADVANCE_DEPOSIT', p_receipt_number,
        'SUCCEEDED', NULLIF(BTRIM(COALESCE(p_idempotency_key, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_file_name, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_content_type, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_storage_key, '')), ''),
        'READY'
    )
    RETURNING deposit_id INTO p_deposit_id;

    -- 5. Spawn EXACTLY ONE workshop production job ticket (Stage 1: DESIGN_APPROVAL)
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

    INSERT INTO public.framework_logs (job_id, design_approved)
    VALUES (p_job_id, FALSE)
    ON CONFLICT (job_id) DO NOTHING;

    -- 6. Mark quotation as CONVERTED
    UPDATE public.custom_quotations
    SET quotation_status = 'CONVERTED',
        updated_by = p_actor_id
    WHERE quotation_id = p_quotation_id;
END;
$$;

-- 8. Atomic Stored Procedure: Record Subsequent Installment Payment (NEVER creates another order/job)
--    Uses a PL/pgSQL cursor loop to allocate payment across pending schedule rows cleanly,
--    and applies Option A completion discount automatically on final settlement.
CREATE OR REPLACE PROCEDURE public.sp_record_custom_order_installment_payment(
    p_agreement_id INT,
    p_amount_paid NUMERIC,
    p_payment_method VARCHAR,
    p_reference_number VARCHAR,
    p_idempotency_key VARCHAR,
    p_actor_id INT,
    p_actor_name VARCHAR,
    p_proof_file_name VARCHAR,
    p_proof_content_type VARCHAR,
    p_proof_storage_key VARCHAR,
    OUT p_deposit_id INT,
    OUT p_receipt_number VARCHAR,
    OUT p_remaining_balance NUMERIC,
    OUT p_discount_applied NUMERIC,
    OUT p_was_duplicate BOOLEAN
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_ag RECORD;
    v_existing RECORD;
    v_amount NUMERIC(12, 2);
    v_eligible_discount NUMERIC(12, 2) := 0.00;
    v_final_due_after_discount NUMERIC(12, 2);
    v_is_final BOOLEAN := FALSE;
    v_pay_type VARCHAR(25);
    v_to_allocate NUMERIC(12, 2);
    v_disc_to_allocate NUMERIC(12, 2) := 0.00;
    v_first_inst_no INT := NULL;
    v_item RECORD;
    v_item_rem NUMERIC(12, 2);
    v_apply_cash NUMERIC(12, 2);
    v_apply_disc NUMERIC(12, 2);
    v_new_total_paid NUMERIC(12, 2);
    v_new_remaining NUMERIC(12, 2);
BEGIN
    p_was_duplicate := FALSE;
    p_discount_applied := 0.00;

    -- Idempotency check by idempotency_key
    IF p_idempotency_key IS NOT NULL AND BTRIM(p_idempotency_key) <> '' THEN
        SELECT d.deposit_id, d.receipt_number, d.completion_discount_applied, ia.remaining_balance
        INTO v_existing
        FROM public.order_deposits d
        JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
        WHERE d.idempotency_key = BTRIM(p_idempotency_key)
        LIMIT 1;

        IF FOUND THEN
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_remaining_balance := v_existing.remaining_balance;
            p_discount_applied := COALESCE(v_existing.completion_discount_applied, 0.00);
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;

    -- Lock agreement and parent custom_order rows
    SELECT * INTO v_ag
    FROM public.installment_agreements
    WHERE agreement_id = p_agreement_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'AGREEMENT_NOT_FOUND: Installment agreement #% was not found.', p_agreement_id;
    END IF;

    PERFORM 1 FROM public.custom_orders WHERE order_id = v_ag.custom_order_id FOR UPDATE;

    IF v_ag.agreement_status <> 'ACTIVE' OR v_ag.remaining_balance <= 0 THEN
        RAISE EXCEPTION 'AGREEMENT_ALREADY_COMPLETED: This installment agreement is already fully settled.';
    END IF;

    IF p_payment_method NOT IN ('CASH', 'CARD', 'BANK_TRANSFER') THEN
        RAISE EXCEPTION 'INVALID_PAYMENT_METHOD: Unsupported payment method %.', p_payment_method;
    END IF;

    v_amount := ROUND(COALESCE(p_amount_paid, 0), 2);
    IF v_amount <= 0 THEN
        RAISE EXCEPTION 'INVALID_PAYMENT_AMOUNT: Payment amount must be greater than zero.';
    END IF;

    -- Option A completion discount check
    IF v_ag.collection_option = 'KEEP_IN_SHOP' AND NOT v_ag.completion_discount_applied AND v_ag.completion_discount_amount > 0 THEN
        v_eligible_discount := LEAST(v_ag.remaining_balance, v_ag.completion_discount_amount);
    END IF;

    v_final_due_after_discount := ROUND(GREATEST(0.00, v_ag.remaining_balance - v_eligible_discount), 2);

    IF v_amount > v_final_due_after_discount THEN
        RAISE EXCEPTION 'OVERPAYMENT_NOT_ALLOWED: Payment Rs. % exceeds the remaining amount due of Rs. %.',
            v_amount, v_final_due_after_discount;
    END IF;

    IF v_amount = v_final_due_after_discount THEN
        v_is_final := TRUE;
        p_discount_applied := v_eligible_discount;
        v_pay_type := 'FINAL_SETTLEMENT';
        v_new_remaining := 0.00;
    ELSE
        v_is_final := FALSE;
        p_discount_applied := 0.00;
        v_pay_type := 'INSTALLMENT';
        v_new_remaining := ROUND(v_ag.remaining_balance - v_amount, 2);
    END IF;

    v_new_total_paid := ROUND(v_ag.total_paid + v_amount, 2);

    -- Determine first unpaid installment number for receipt metadata
    SELECT installment_number INTO v_first_inst_no
    FROM public.installment_schedule_items
    WHERE agreement_id = p_agreement_id AND item_status <> 'PAID'
    ORDER BY installment_number ASC
    LIMIT 1;

    p_receipt_number := 'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0');

    -- 1. Insert payment & persistent receipt in order_deposits
    INSERT INTO public.order_deposits (
        order_id, agreement_id, installment_number,
        deposit_amount, completion_discount_applied,
        payment_method, reference_number,
        received_by, recorded_by_name, payment_type, receipt_number,
        payment_status, idempotency_key,
        proof_file_name, proof_content_type, proof_storage_key,
        whatsapp_status
    ) VALUES (
        v_ag.custom_order_id, p_agreement_id, v_first_inst_no,
        v_amount, p_discount_applied,
        p_payment_method, NULLIF(BTRIM(COALESCE(p_reference_number, '')), ''),
        p_actor_id, NULLIF(BTRIM(p_actor_name), ''),
        v_pay_type, p_receipt_number,
        'SUCCEEDED', NULLIF(BTRIM(COALESCE(p_idempotency_key, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_file_name, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_content_type, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_storage_key, '')), ''),
        'READY'
    )
    RETURNING deposit_id INTO p_deposit_id;

    -- 2. Allocate cash + any final completion discount sequentially across schedule rows (PL/pgSQL cursor loop)
    v_to_allocate := v_amount;
    v_disc_to_allocate := p_discount_applied;

    FOR v_item IN
        SELECT schedule_item_id, scheduled_amount, paid_amount, discount_applied_amount
        FROM public.installment_schedule_items
        WHERE agreement_id = p_agreement_id AND item_status <> 'PAID'
        ORDER BY installment_number ASC
        FOR UPDATE
    LOOP
        EXIT WHEN v_to_allocate <= 0 AND v_disc_to_allocate <= 0;

        v_item_rem := ROUND(v_item.scheduled_amount - v_item.paid_amount - v_item.discount_applied_amount, 2);
        IF v_item_rem <= 0 THEN
            CONTINUE;
        END IF;

        v_apply_cash := LEAST(v_item_rem, v_to_allocate);
        v_to_allocate := ROUND(v_to_allocate - v_apply_cash, 2);
        v_item_rem := ROUND(v_item_rem - v_apply_cash, 2);

        v_apply_disc := 0.00;
        IF v_item_rem > 0 AND v_disc_to_allocate > 0 THEN
            v_apply_disc := LEAST(v_item_rem, v_disc_to_allocate);
            v_disc_to_allocate := ROUND(v_disc_to_allocate - v_apply_disc, 2);
            v_item_rem := ROUND(v_item_rem - v_apply_disc, 2);
        END IF;

        UPDATE public.installment_schedule_items
        SET paid_amount = ROUND(paid_amount + v_apply_cash, 2),
            discount_applied_amount = ROUND(discount_applied_amount + v_apply_disc, 2),
            item_status = CASE WHEN v_item_rem <= 0 THEN 'PAID' ELSE 'PARTIAL' END,
            paid_at = CASE WHEN v_item_rem <= 0 THEN CURRENT_TIMESTAMP ELSE paid_at END,
            last_deposit_id = p_deposit_id
        WHERE schedule_item_id = v_item.schedule_item_id;
    END LOOP;

    -- 3. Update installment agreement running state
    UPDATE public.installment_agreements
    SET total_paid = v_new_total_paid,
        remaining_balance = v_new_remaining,
        completion_discount_applied = CASE WHEN v_is_final AND p_discount_applied > 0 THEN TRUE ELSE completion_discount_applied END,
        agreement_status = CASE WHEN v_is_final THEN 'COMPLETED' ELSE 'ACTIVE' END,
        delivery_eligible = CASE WHEN v_is_final THEN TRUE ELSE delivery_eligible END,
        updated_at = CURRENT_TIMESTAMP
    WHERE agreement_id = p_agreement_id;

    -- 4. Update parent custom_orders balance & payment_status (agreed_price reduced by applied completion discount so remaining_balance = 0 cleanly)
    UPDATE public.custom_orders
    SET agreed_price = CASE
            WHEN v_is_final AND p_discount_applied > 0 THEN ROUND(agreed_price - p_discount_applied, 2)
            ELSE agreed_price
        END,
        deposit_paid = v_new_total_paid,
        payment_status = CASE WHEN v_is_final THEN 'PAID' ELSE 'PARTIALLY_PAID' END
    WHERE order_id = v_ag.custom_order_id;

    p_remaining_balance := v_new_remaining;
END;
$$;

-- 9. Extend centralized fn_audit_changes() for installment_policy_settings and installment_agreements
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
            WHEN NEW.payment_type = 'INSTALLMENT' THEN 'CUSTOM_ORDER_INSTALLMENT_RECORDED'
            WHEN NEW.payment_type = 'FINAL_SETTLEMENT' THEN 'CUSTOM_ORDER_FINAL_SETTLEMENT_RECORDED'
            WHEN NEW.agreement_id IS NOT NULL THEN 'CUSTOM_ORDER_INSTALLMENT_INITIAL_RECORDED'
            ELSE 'CUSTOM_ORDER_PAYMENT_RECORDED'
        END;
        after_values := jsonb_build_object(
            'order_id', NEW.order_id,
            'agreement_id', NEW.agreement_id,
            'installment_number', NEW.installment_number,
            'payment_plan', CASE WHEN NEW.agreement_id IS NOT NULL THEN 'INSTALLMENTS' ELSE 'STANDARD' END,
            'receipt_number', NEW.receipt_number,
            'deposit_amount', NEW.deposit_amount,
            'completion_discount_applied', NEW.completion_discount_applied,
            'payment_method', NEW.payment_method,
            'payment_method_label', CASE NEW.payment_method
                WHEN 'BANK_TRANSFER' THEN 'Bank Transfer'
                WHEN 'CARD' THEN 'Card'
                ELSE 'Cash'
            END,
            'payment_type', NEW.payment_type,
            'payment_status', NEW.payment_status);
    WHEN 'installment_policy_settings' THEN
        affected_id := NEW.settings_id;
        event_action := 'INSTALLMENT_POLICY_UPDATED';
        IF TG_OP = 'UPDATE' THEN
            before_values := jsonb_build_object(
                'default_charge_type', OLD.default_charge_type,
                'default_charge_value', OLD.default_charge_value,
                'default_completion_discount_percent', OLD.default_completion_discount_percent,
                'min_initial_payment_percent', OLD.min_initial_payment_percent);
        END IF;
        after_values := jsonb_build_object(
            'default_charge_type', NEW.default_charge_type,
            'default_charge_value', NEW.default_charge_value,
            'default_completion_discount_percent', NEW.default_completion_discount_percent,
            'min_initial_payment_percent', NEW.min_initial_payment_percent);
    WHEN 'installment_agreements' THEN
        affected_id := NEW.agreement_id;
        IF TG_OP = 'INSERT' THEN
            event_action := 'INSTALLMENT_AGREEMENT_CREATED';
        ELSIF OLD.agreement_status IS DISTINCT FROM 'COMPLETED' AND NEW.agreement_status = 'COMPLETED' THEN
            event_action := 'INSTALLMENT_AGREEMENT_COMPLETED';
        ELSE
            event_action := 'INSTALLMENT_AGREEMENT_UPDATED';
        END IF;
        IF TG_OP = 'UPDATE' THEN
            before_values := jsonb_build_object(
                'agreement_status', OLD.agreement_status,
                'total_paid', OLD.total_paid,
                'remaining_balance', OLD.remaining_balance,
                'delivery_eligible', OLD.delivery_eligible,
                'completion_discount_applied', OLD.completion_discount_applied);
        END IF;
        after_values := jsonb_build_object(
            'agreement_number', NEW.agreement_number,
            'source_type', NEW.source_type,
            'custom_order_id', NEW.custom_order_id,
            'collection_option', NEW.collection_option,
            'installment_count', NEW.installment_count,
            'final_installment_total', NEW.final_installment_total,
            'agreement_status', NEW.agreement_status,
            'total_paid', NEW.total_paid,
            'remaining_balance', NEW.remaining_balance,
            'delivery_eligible', NEW.delivery_eligible,
            'completion_discount_applied', NEW.completion_discount_applied);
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

CREATE OR REPLACE TRIGGER trg_installment_policy_audit
AFTER INSERT OR UPDATE ON public.installment_policy_settings
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_installment_agreements_audit
AFTER INSERT OR UPDATE ON public.installment_agreements
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

-- 10. Enhance owner notification wording for installments, final settlement, and payment method
CREATE OR REPLACE FUNCTION public.fn_trg_order_deposits_owner_notify()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_actor_id INT;
    v_actor_name VARCHAR(100);
    v_order_no VARCHAR(30);
    v_customer_name VARCHAR(100);
    v_agreement_no VARCHAR(30);
    v_method_label TEXT;
    v_pay_label TEXT;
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

    IF NEW.agreement_id IS NOT NULL THEN
        SELECT agreement_number INTO v_agreement_no
        FROM public.installment_agreements
        WHERE agreement_id = NEW.agreement_id;
    END IF;

    v_method_label := CASE NEW.payment_method
        WHEN 'BANK_TRANSFER' THEN 'Bank Transfer'
        WHEN 'CARD' THEN 'Card'
        ELSE 'Cash'
    END;

    v_pay_label := CASE
        WHEN NEW.payment_type = 'FULL_PAYMENT' THEN 'full payment'
        WHEN NEW.payment_type = 'FINAL_SETTLEMENT' THEN
            'final installment settlement' || COALESCE(' (' || v_agreement_no || ')', '')
        WHEN NEW.payment_type = 'INSTALLMENT' THEN
            'installment' || CASE WHEN NEW.installment_number IS NOT NULL THEN ' #' || NEW.installment_number::TEXT ELSE '' END
            || ' payment' || COALESCE(' (' || v_agreement_no || ')', '')
        WHEN NEW.agreement_id IS NOT NULL THEN
            'initial installment payment' || COALESCE(' (' || v_agreement_no || ')', '')
        ELSE 'advance payment'
    END;

    v_msg := FORMAT(
        '%s recorded %s of Rs. %s via %s for Custom Order %s (%s) — Receipt %s.',
        v_actor_name,
        v_pay_label,
        TO_CHAR(NEW.deposit_amount, 'FM999,999,990.00'),
        v_method_label,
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

COMMIT;
