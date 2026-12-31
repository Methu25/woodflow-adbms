-- ============================================================================
-- Migration 026: Member 1 (Yohan Methusael E J - 36999)
-- Module: Universal Full Payments & Non-Customized Installment Integration
-- Scope:
--   1. Adds payment_plan ('FULL' | 'INSTALLMENTS') and idempotency_key to public.showroom_invoices
--      to cleanly separate full-payment retail invoices from retail installment invoices and
--      prevent duplicate invoice/stock deductions on network retry.
--   2. Backfills custom_orders.payment_plan = 'FULL' for non-installment orders (including
--      standard 1/3 advance orders created by sp_confirm_quotation_full_payment) and updates
--      sp_confirm_quotation_full_payment so future standard custom orders always record 'FULL'.
--   3. Creates public.vw_universal_full_payment_orders uniting:
--        - CUSTOM_ORDER rows without an installment_agreements link
--        - RETAIL_ORDER rows with payment_plan = 'FULL' and without an installment_agreements link
--   4. Creates public.sp_record_custom_order_remaining_payment for atomic, idempotent, FOR UPDATE-
--      locked collection of partial or final remaining balances on custom full-payment orders,
--      reusing public.order_deposits without modifying order_status or production_jobs.
--   5. Adds trg_showroom_invoices_owner_notify for non-installment retail full-payment sales
--      (skipping installment-linked invoices to prevent duplicate owner notifications).
-- Strictly additive & idempotent; never modifies migrations 001-025.
-- ============================================================================

BEGIN;

-- 1. Extend public.showroom_invoices with payment_plan and idempotency_key
ALTER TABLE public.showroom_invoices
    ADD COLUMN IF NOT EXISTS payment_plan VARCHAR(20) NOT NULL DEFAULT 'FULL',
    ADD COLUMN IF NOT EXISTS idempotency_key VARCHAR(100);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_showroom_invoices_payment_plan'
    ) THEN
        ALTER TABLE public.showroom_invoices
            ADD CONSTRAINT chk_showroom_invoices_payment_plan
            CHECK (payment_plan IN ('FULL', 'INSTALLMENTS'));
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS uq_showroom_invoices_idempotency_key
    ON public.showroom_invoices (idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_payment_plan_date
    ON public.showroom_invoices (payment_plan, invoice_date DESC);

-- Backfill any retail invoice already linked to an installment agreement
UPDATE public.showroom_invoices si
SET payment_plan = 'INSTALLMENTS'
WHERE si.payment_plan <> 'INSTALLMENTS'
  AND EXISTS (
      SELECT 1 FROM public.installment_agreements ia
      WHERE ia.retail_invoice_id = si.invoice_id
  );

-- 2. Fix custom_orders.payment_plan for non-installment 1/3-advance orders
UPDATE public.custom_orders co
SET payment_plan = 'FULL'
WHERE co.payment_plan = 'INSTALLMENTS'
  AND NOT EXISTS (
      SELECT 1 FROM public.installment_agreements ia
      WHERE ia.custom_order_id = co.order_id
  );

-- Keep exact signature from migration 022, changing only payment_plan to always be 'FULL'
-- (true custom installment orders are created exclusively by sp_create_custom_order_installment_agreement)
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

    -- 1. Create confirmed custom order under FULL payment plan (PAID if 100%, PARTIALLY_PAID if >= 1/3 advance)
    INSERT INTO public.custom_orders (
        order_number, quotation_id, customer_id, furniture_description,
        agreed_price, deposit_paid, order_status,
        payment_plan, payment_status, confirmed_at
    ) VALUES (
        p_order_number, p_quotation_id, v_q.customer_id,
        COALESCE(NULLIF(BTRIM(v_q.item_name), ''), v_q.furniture_category) || ' (' || v_q.timber_type || ', Qty ' || v_q.quantity || ') - ' || v_q.furniture_description,
        v_agreed, v_amount, 'CONFIRMED',
        'FULL',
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

-- 3. Delivery tracking & unified order_deposits extension for Retail Full-Payment advances
ALTER TABLE public.showroom_invoices
    ADD COLUMN IF NOT EXISTS delivery_confirmed BOOLEAN NOT NULL DEFAULT TRUE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_by INT REFERENCES public.users(user_id) ON DELETE SET NULL;

UPDATE public.showroom_invoices si
SET delivery_confirmed = FALSE
WHERE COALESCE(si.is_custom_order_deposit, FALSE) = TRUE
  AND COALESCE(si.payment_plan, 'FULL') = 'FULL'
  AND COALESCE(si.invoice_status, 'PAID') NOT IN ('VOIDED', 'REFUNDED')
  AND si.total_amount < GREATEST(0.00, COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) - COALESCE(si.discount_amount, 0.00))
  AND si.delivery_confirmed = TRUE
  AND si.delivery_confirmed_at IS NULL;

ALTER TABLE public.custom_orders
    ADD COLUMN IF NOT EXISTS delivery_confirmed BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_by INT REFERENCES public.users(user_id) ON DELETE SET NULL;

ALTER TABLE public.order_deposits
    ADD COLUMN IF NOT EXISTS retail_invoice_id INT REFERENCES public.showroom_invoices(invoice_id) ON DELETE RESTRICT;

CREATE INDEX IF NOT EXISTS idx_order_deposits_retail_invoice_id
    ON public.order_deposits (retail_invoice_id)
    WHERE retail_invoice_id IS NOT NULL;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'chk_order_deposits_order_or_agreement') THEN
        ALTER TABLE public.order_deposits DROP CONSTRAINT chk_order_deposits_order_or_agreement;
    END IF;
    ALTER TABLE public.order_deposits
        ADD CONSTRAINT chk_order_deposits_order_or_agreement
        CHECK (order_id IS NOT NULL OR agreement_id IS NOT NULL OR retail_invoice_id IS NOT NULL);
END $$;

-- 4. Unified Read View for Universal Full Payments (Customized & Non-Customized)
DROP VIEW IF EXISTS public.vw_universal_full_payment_orders;
CREATE VIEW public.vw_universal_full_payment_orders AS
SELECT
    'CUSTOM_ORDER'::VARCHAR(20) AS source_type,
    co.order_id AS source_id,
    co.order_number::VARCHAR(50) AS order_number,
    q.quotation_number::VARCHAR(60) AS secondary_reference,
    co.customer_id AS customer_id,
    c.full_name::VARCHAR(100) AS customer_name,
    c.phone_number::VARCHAR(20) AS customer_phone,
    c.whatsapp_number::VARCHAR(20) AS customer_whatsapp,
    COALESCE(co.confirmed_at, co.created_at) AS order_date,
    co.agreed_price::DECIMAL(12,2) AS original_order_total,
    co.deposit_paid::DECIMAL(12,2) AS total_paid,
    GREATEST(COALESCE(co.remaining_balance, co.agreed_price - co.deposit_paid), 0.00)::DECIMAL(12,2) AS remaining_balance,
    (CASE
        WHEN co.order_status = 'CANCELLED' THEN 'CANCELLED'
        WHEN COALESCE(co.remaining_balance, co.agreed_price - co.deposit_paid) <= 0.00 THEN 'PAID'
        WHEN co.deposit_paid > 0.00 THEN 'PARTIALLY_PAID'
        ELSE 'UNPAID'
    END)::VARCHAR(20) AS payment_status,
    COALESCE(co.order_status, 'CONFIRMED')::VARCHAR(30) AS order_status,
    pj.current_stage::VARCHAR(40) AS production_stage,
    pj.job_ticket_no::VARCHAR(30) AS linked_job_ticket_no,
    COALESCE(dep.latest_payment_date, co.confirmed_at, co.created_at) AS latest_payment_date,
    dep.latest_payment_method::VARCHAR(20) AS latest_payment_method,
    COALESCE(dep.payment_count, 0)::INT AS payment_count,
    COALESCE(dep.initial_advance_amount, co.deposit_paid)::DECIMAL(12,2) AS initial_advance_amount,
    COALESCE(co.furniture_description, '')::TEXT AS item_summary,
    (COALESCE(co.order_status, 'CONFIRMED') <> 'CANCELLED'
     AND GREATEST(COALESCE(co.remaining_balance, co.agreed_price - co.deposit_paid), 0.00) <= 0.00)::BOOLEAN AS delivery_eligible,
    COALESCE(co.delivery_confirmed, FALSE)::BOOLEAN AS delivery_confirmed,
    co.delivery_confirmed_at AS delivery_confirmed_at
FROM public.custom_orders co
JOIN public.customers c ON c.customer_id = co.customer_id
LEFT JOIN public.custom_quotations q ON q.quotation_id = co.quotation_id
LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
LEFT JOIN LATERAL (
    SELECT
        COUNT(*)::INT AS payment_count,
        MAX(d.payment_date) AS latest_payment_date,
        (ARRAY_AGG(d.payment_method ORDER BY d.payment_date DESC, d.deposit_id DESC))[1] AS latest_payment_method,
        (ARRAY_AGG(d.deposit_amount ORDER BY d.payment_date ASC, d.deposit_id ASC))[1] AS initial_advance_amount
    FROM public.order_deposits d
    WHERE d.order_id = co.order_id
      AND d.agreement_id IS NULL
      AND COALESCE(d.payment_status, 'SUCCEEDED') = 'SUCCEEDED'
) dep ON TRUE
WHERE NOT EXISTS (
    SELECT 1 FROM public.installment_agreements ia
    WHERE ia.custom_order_id = co.order_id
)

UNION ALL

SELECT
    'RETAIL_ORDER'::VARCHAR(20) AS source_type,
    si.invoice_id AS source_id,
    si.invoice_number::VARCHAR(50) AS order_number,
    si.payment_reference::VARCHAR(60) AS secondary_reference,
    si.customer_id AS customer_id,
    COALESCE(c.full_name, 'Walk-in Customer')::VARCHAR(100) AS customer_name,
    c.phone_number::VARCHAR(20) AS customer_phone,
    c.whatsapp_number::VARCHAR(20) AS customer_whatsapp,
    si.invoice_date AS order_date,
    calc.original_order_total::DECIMAL(12,2) AS original_order_total,
    calc.total_paid::DECIMAL(12,2) AS total_paid,
    calc.remaining_balance::DECIMAL(12,2) AS remaining_balance,
    (CASE
        WHEN COALESCE(si.invoice_status, 'PAID') = 'VOIDED' THEN 'VOIDED'
        WHEN COALESCE(si.invoice_status, 'PAID') = 'REFUNDED' THEN 'REFUNDED'
        WHEN calc.remaining_balance <= 0.00 THEN 'PAID'
        WHEN calc.total_paid > 0.00 THEN 'PARTIALLY_PAID'
        ELSE 'UNPAID'
    END)::VARCHAR(20) AS payment_status,
    COALESCE(si.invoice_status, 'PAID')::VARCHAR(30) AS order_status,
    NULL::VARCHAR(40) AS production_stage,
    NULL::VARCHAR(30) AS linked_job_ticket_no,
    COALESCE(dep.latest_payment_date, si.invoice_date) AS latest_payment_date,
    COALESCE(dep.latest_payment_method, si.payment_mode)::VARCHAR(20) AS latest_payment_method,
    (1 + COALESCE(dep.extra_count, 0))::INT AS payment_count,
    si.total_amount::DECIMAL(12,2) AS initial_advance_amount,
    COALESCE(li.item_summary, 'Showroom Retail Sale')::TEXT AS item_summary,
    (COALESCE(si.invoice_status, 'PAID') NOT IN ('VOIDED', 'REFUNDED')
     AND calc.remaining_balance <= 0.00)::BOOLEAN AS delivery_eligible,
    COALESCE(si.delivery_confirmed, TRUE)::BOOLEAN AS delivery_confirmed,
    si.delivery_confirmed_at AS delivery_confirmed_at
FROM public.showroom_invoices si
LEFT JOIN public.customers c ON c.customer_id = si.customer_id
LEFT JOIN LATERAL (
    SELECT
        COUNT(*)::INT AS extra_count,
        COALESCE(SUM(d.deposit_amount), 0.00) AS extra_paid,
        MAX(d.payment_date) AS latest_payment_date,
        (ARRAY_AGG(d.payment_method ORDER BY d.payment_date DESC, d.deposit_id DESC))[1] AS latest_payment_method
    FROM public.order_deposits d
    WHERE d.retail_invoice_id = si.invoice_id
      AND d.agreement_id IS NULL
      AND COALESCE(d.payment_status, 'SUCCEEDED') = 'SUCCEEDED'
) dep ON TRUE
LEFT JOIN LATERAL (
    SELECT COALESCE(SUM(t.amount), 0.00) AS refund_delta
    FROM public.cash_counter_transactions t
    WHERE t.invoice_id = si.invoice_id
      AND t.transaction_type = 'VOID_REFUND'
) rf ON TRUE
CROSS JOIN LATERAL (
    SELECT
        ROUND(GREATEST(COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) - COALESCE(si.discount_amount, 0.00), si.total_amount), 2) AS original_order_total,
        (CASE
            WHEN COALESCE(si.invoice_status, 'PAID') = 'VOIDED' THEN 0.00
            ELSE GREATEST(0.00, ROUND(si.total_amount + COALESCE(dep.extra_paid, 0.00) + COALESCE(rf.refund_delta, 0.00), 2))
        END) AS total_paid,
        (CASE
            WHEN COALESCE(si.invoice_status, 'PAID') IN ('VOIDED', 'REFUNDED') THEN 0.00
            ELSE GREATEST(0.00, ROUND(
                GREATEST(COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) - COALESCE(si.discount_amount, 0.00), si.total_amount)
                - GREATEST(0.00, ROUND(si.total_amount + COALESCE(dep.extra_paid, 0.00) + COALESCE(rf.refund_delta, 0.00), 2)),
            2))
        END) AS remaining_balance
) calc
LEFT JOIN LATERAL (
    SELECT STRING_AGG(
        sii.quantity::TEXT || 'x ' || COALESCE(NULLIF(BTRIM(sii.item_name_snapshot), ''), ff.item_name, 'Furniture Item'),
        ', ' ORDER BY sii.item_id
    ) AS item_summary
    FROM public.showroom_invoice_items sii
    LEFT JOIN public.finished_furniture ff ON ff.product_id = sii.product_id
    WHERE sii.invoice_id = si.invoice_id
) li ON TRUE
WHERE COALESCE(si.payment_plan, 'FULL') = 'FULL'
  AND NOT EXISTS (
      SELECT 1 FROM public.installment_agreements ia
      WHERE ia.retail_invoice_id = si.invoice_id
  );

-- 4. Atomic Stored Procedure: Collect Partial or Final Remaining Payment on Custom Full-Payment Order
--    Reuses public.order_deposits; locks custom_orders row FOR UPDATE; never alters order_status or production_jobs.
CREATE OR REPLACE PROCEDURE public.sp_record_custom_order_remaining_payment(
    p_order_id INT,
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
    OUT p_new_total_paid NUMERIC,
    OUT p_new_remaining NUMERIC,
    OUT p_new_payment_status VARCHAR,
    OUT p_was_duplicate BOOLEAN
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_order RECORD;
    v_existing RECORD;
    v_amount NUMERIC(12,2);
    v_remaining NUMERIC(12,2);
    v_method VARCHAR(20);
    v_payment_type VARCHAR(25);
BEGIN
    p_was_duplicate := FALSE;

    -- Idempotency check by idempotency_key
    IF p_idempotency_key IS NOT NULL AND BTRIM(p_idempotency_key) <> '' THEN
        SELECT
            d.deposit_id, d.receipt_number,
            co.deposit_paid, co.remaining_balance, co.payment_status
        INTO v_existing
        FROM public.order_deposits d
        JOIN public.custom_orders co ON co.order_id = d.order_id
        WHERE d.idempotency_key = BTRIM(p_idempotency_key)
        LIMIT 1;

        IF FOUND THEN
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_new_total_paid := v_existing.deposit_paid;
            p_new_remaining := GREATEST(v_existing.remaining_balance, 0.00);
            p_new_payment_status := v_existing.payment_status;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;

    -- Serialize concurrent payment attempts against the same custom order
    SELECT * INTO v_order
    FROM public.custom_orders
    WHERE order_id = p_order_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'ORDER_NOT_FOUND: Custom order #% was not found.', p_order_id;
    END IF;

    IF v_order.order_status = 'CANCELLED' THEN
        RAISE EXCEPTION 'ORDER_CANCELLED: Cannot record payments against cancelled order %.', v_order.order_number;
    END IF;

    IF EXISTS (
        SELECT 1 FROM public.installment_agreements ia
        WHERE ia.custom_order_id = p_order_id
    ) THEN
        RAISE EXCEPTION 'INSTALLMENT_ORDER_NOT_ALLOWED: Custom order % is on an installment plan. Collect payments via Universal Installment Payments.', v_order.order_number;
    END IF;

    v_remaining := ROUND(GREATEST(COALESCE(v_order.remaining_balance, v_order.agreed_price - v_order.deposit_paid), 0.00), 2);
    IF v_remaining <= 0.00 THEN
        RAISE EXCEPTION 'ALREADY_PAID: Custom order % is already fully settled.', v_order.order_number;
    END IF;

    v_amount := ROUND(COALESCE(p_amount_paid, 0.00), 2);
    IF v_amount <= 0.00 THEN
        RAISE EXCEPTION 'INVALID_AMOUNT: Payment amount must be greater than zero.';
    END IF;

    IF v_amount > v_remaining THEN
        RAISE EXCEPTION 'OVERPAYMENT_NOT_ALLOWED: Payment amount Rs. % exceeds the remaining balance of Rs. %.',
            v_amount, v_remaining;
    END IF;

    v_method := UPPER(BTRIM(COALESCE(p_payment_method, '')));
    IF v_method NOT IN ('CASH', 'CARD', 'BANK_TRANSFER') THEN
        RAISE EXCEPTION 'INVALID_PAYMENT_METHOD: Payment method must be CASH, CARD, or BANK_TRANSFER.';
    END IF;

    p_new_total_paid := ROUND(v_order.deposit_paid + v_amount, 2);
    p_new_remaining := ROUND(GREATEST(v_order.agreed_price - p_new_total_paid, 0.00), 2);
    p_new_payment_status := CASE WHEN p_new_remaining <= 0.00 THEN 'PAID' ELSE 'PARTIALLY_PAID' END;
    v_payment_type := CASE WHEN p_new_remaining <= 0.00 THEN 'FULL_PAYMENT' ELSE 'ADVANCE_DEPOSIT' END;

    p_receipt_number := 'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0');

    -- Update payment figures ONLY; keep order_status and production_jobs independent
    UPDATE public.custom_orders
    SET deposit_paid = p_new_total_paid,
        payment_plan = 'FULL',
        payment_status = p_new_payment_status
    WHERE order_id = p_order_id;

    INSERT INTO public.order_deposits (
        order_id, agreement_id, deposit_amount, payment_method, reference_number,
        received_by, recorded_by_name, payment_type, receipt_number,
        payment_status, idempotency_key,
        proof_file_name, proof_content_type, proof_storage_key,
        whatsapp_status
    ) VALUES (
        p_order_id, NULL, v_amount, v_method, NULLIF(BTRIM(COALESCE(p_reference_number, '')), ''),
        p_actor_id, NULLIF(BTRIM(COALESCE(p_actor_name, '')), ''),
        v_payment_type, p_receipt_number,
        'SUCCEEDED', NULLIF(BTRIM(COALESCE(p_idempotency_key, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_file_name, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_content_type, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_storage_key, '')), ''),
        'READY'
    )
    RETURNING deposit_id INTO p_deposit_id;
END;
$$;

-- 5. Atomic Stored Procedure: Collect Partial or Final Remaining Payment on Retail Advance Order
--    Reuses public.order_deposits (retail_invoice_id) and syncs public.cash_counter_transactions for Till Closing.
CREATE OR REPLACE PROCEDURE public.sp_record_retail_order_remaining_payment(
    p_invoice_id INT,
    p_amount_paid NUMERIC,
    p_payment_method VARCHAR,
    p_reference_number VARCHAR,
    p_cash_received NUMERIC,
    p_idempotency_key VARCHAR,
    p_actor_id INT,
    p_actor_name VARCHAR,
    p_proof_file_name VARCHAR,
    p_proof_content_type VARCHAR,
    p_proof_storage_key VARCHAR,
    OUT p_deposit_id INT,
    OUT p_receipt_number VARCHAR,
    OUT p_new_total_paid NUMERIC,
    OUT p_new_remaining NUMERIC,
    OUT p_new_payment_status VARCHAR,
    OUT p_was_duplicate BOOLEAN
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_inv RECORD;
    v_existing RECORD;
    v_net_bill NUMERIC(12,2);
    v_extra_paid NUMERIC(12,2) := 0.00;
    v_current_paid NUMERIC(12,2);
    v_remaining NUMERIC(12,2);
    v_amount NUMERIC(12,2);
    v_cash_recv NUMERIC(12,2);
    v_method VARCHAR(20);
    v_payment_type VARCHAR(25);
BEGIN
    p_was_duplicate := FALSE;

    -- Idempotency check by idempotency_key
    IF p_idempotency_key IS NOT NULL AND BTRIM(p_idempotency_key) <> '' THEN
        SELECT d.deposit_id, d.receipt_number, d.retail_invoice_id
        INTO v_existing
        FROM public.order_deposits d
        WHERE d.idempotency_key = BTRIM(p_idempotency_key)
          AND d.retail_invoice_id IS NOT NULL
        LIMIT 1;

        IF FOUND THEN
            SELECT si.subtotal_amount, si.discount_amount, si.total_amount, si.invoice_status
            INTO v_inv
            FROM public.showroom_invoices si
            WHERE si.invoice_id = v_existing.retail_invoice_id;

            v_net_bill := ROUND(GREATEST(COALESCE(NULLIF(v_inv.subtotal_amount, 0), v_inv.total_amount) - COALESCE(v_inv.discount_amount, 0.00), v_inv.total_amount), 2);
            SELECT COALESCE(SUM(d2.deposit_amount), 0.00) INTO v_extra_paid
            FROM public.order_deposits d2
            WHERE d2.retail_invoice_id = v_existing.retail_invoice_id
              AND d2.agreement_id IS NULL
              AND COALESCE(d2.payment_status, 'SUCCEEDED') = 'SUCCEEDED';

            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_new_total_paid := ROUND(v_inv.total_amount + v_extra_paid, 2);
            p_new_remaining := ROUND(GREATEST(v_net_bill - p_new_total_paid, 0.00), 2);
            p_new_payment_status := CASE WHEN p_new_remaining <= 0.00 THEN 'PAID' ELSE 'PARTIALLY_PAID' END;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;

    -- Serialize concurrent payment attempts against the same retail invoice
    SELECT * INTO v_inv
    FROM public.showroom_invoices
    WHERE invoice_id = p_invoice_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'ORDER_NOT_FOUND: Retail invoice #% was not found.', p_invoice_id;
    END IF;

    IF COALESCE(v_inv.invoice_status, 'PAID') IN ('VOIDED', 'REFUNDED') THEN
        RAISE EXCEPTION 'ORDER_CANCELLED: Cannot record payments against % invoice %.', LOWER(v_inv.invoice_status), v_inv.invoice_number;
    END IF;

    IF COALESCE(v_inv.payment_plan, 'FULL') = 'INSTALLMENTS' OR EXISTS (
        SELECT 1 FROM public.installment_agreements ia
        WHERE ia.retail_invoice_id = p_invoice_id
    ) THEN
        RAISE EXCEPTION 'INSTALLMENT_ORDER_NOT_ALLOWED: Retail invoice % is on an installment plan. Collect payments via Universal Installment Payments.', v_inv.invoice_number;
    END IF;

    v_net_bill := ROUND(GREATEST(COALESCE(NULLIF(v_inv.subtotal_amount, 0), v_inv.total_amount) - COALESCE(v_inv.discount_amount, 0.00), v_inv.total_amount), 2);
    SELECT COALESCE(SUM(d.deposit_amount), 0.00) INTO v_extra_paid
    FROM public.order_deposits d
    WHERE d.retail_invoice_id = p_invoice_id
      AND d.agreement_id IS NULL
      AND COALESCE(d.payment_status, 'SUCCEEDED') = 'SUCCEEDED';

    v_current_paid := ROUND(v_inv.total_amount + v_extra_paid, 2);
    v_remaining := ROUND(GREATEST(v_net_bill - v_current_paid, 0.00), 2);

    IF v_remaining <= 0.00 THEN
        RAISE EXCEPTION 'ALREADY_PAID: Retail invoice % is already fully settled.', v_inv.invoice_number;
    END IF;

    v_amount := ROUND(COALESCE(p_amount_paid, 0.00), 2);
    IF v_amount <= 0.00 THEN
        RAISE EXCEPTION 'INVALID_AMOUNT: Payment amount must be greater than zero.';
    END IF;

    IF v_amount > v_remaining THEN
        RAISE EXCEPTION 'OVERPAYMENT_NOT_ALLOWED: Payment amount Rs. % exceeds the remaining balance of Rs. %.',
            v_amount, v_remaining;
    END IF;

    v_method := UPPER(BTRIM(COALESCE(p_payment_method, '')));
    IF v_method NOT IN ('CASH', 'CARD', 'BANK_TRANSFER') THEN
        RAISE EXCEPTION 'INVALID_PAYMENT_METHOD: Payment method must be CASH, CARD, or BANK_TRANSFER.';
    END IF;

    v_cash_recv := CASE
        WHEN v_method = 'CASH' THEN GREATEST(v_amount, ROUND(COALESCE(p_cash_received, v_amount), 2))
        ELSE v_amount
    END;

    p_new_total_paid := ROUND(v_current_paid + v_amount, 2);
    p_new_remaining := ROUND(GREATEST(v_net_bill - p_new_total_paid, 0.00), 2);
    p_new_payment_status := CASE WHEN p_new_remaining <= 0.00 THEN 'PAID' ELSE 'PARTIALLY_PAID' END;
    v_payment_type := CASE WHEN p_new_remaining <= 0.00 THEN 'FULL_PAYMENT' ELSE 'ADVANCE_DEPOSIT' END;

    p_receipt_number := 'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0');

    -- Record receipt in unified order_deposits ledger
    INSERT INTO public.order_deposits (
        order_id, agreement_id, retail_invoice_id, deposit_amount, payment_method, reference_number,
        received_by, recorded_by_name, payment_type, receipt_number,
        payment_status, idempotency_key,
        proof_file_name, proof_content_type, proof_storage_key,
        whatsapp_status
    ) VALUES (
        NULL, NULL, p_invoice_id, v_amount, v_method, NULLIF(BTRIM(COALESCE(p_reference_number, '')), ''),
        p_actor_id, NULLIF(BTRIM(COALESCE(p_actor_name, '')), ''),
        v_payment_type, p_receipt_number,
        'SUCCEEDED', NULLIF(BTRIM(COALESCE(p_idempotency_key, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_file_name, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_content_type, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_storage_key, '')), ''),
        'READY'
    )
    RETURNING deposit_id INTO p_deposit_id;

    -- Sync into cash_counter_transactions so Till Closing reconciles today's collection accurately
    INSERT INTO public.cash_counter_transactions (
        invoice_id, till_number, transaction_type, payment_mode,
        amount, cash_received, change_due, reference_code, recorded_by, recorded_by_name
    ) VALUES (
        p_invoice_id,
        COALESCE(NULLIF(BTRIM(v_inv.till_number), ''), 'Till #01'),
        'RETAIL_BALANCE_PAYMENT',
        v_method,
        v_amount,
        v_cash_recv,
        GREATEST(0.00, v_cash_recv - v_amount),
        COALESCE(NULLIF(BTRIM(COALESCE(p_reference_number, '')), ''), p_receipt_number),
        p_actor_id,
        COALESCE(NULLIF(BTRIM(COALESCE(p_actor_name, '')), ''), 'Showroom Staff')
    );

    -- Record clear retail full-payment audit entry on showroom_invoices (keeps shared fn_audit_changes untouched)
    INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, new_values)
    VALUES (
        p_actor_id,
        CASE WHEN p_new_remaining <= 0.00 THEN 'RETAIL_FULL_PAYMENT_SETTLED' ELSE 'RETAIL_REMAINING_PAYMENT_RECORDED' END,
        'showroom_invoices',
        p_invoice_id,
        jsonb_build_object(
            'invoice_number', v_inv.invoice_number,
            'receipt_number', p_receipt_number,
            'amount_paid', v_amount,
            'payment_method', v_method,
            'new_total_paid', p_new_total_paid,
            'new_remaining', p_new_remaining,
            'payment_status', p_new_payment_status
        )
    );
END;
$$;

-- 6. Owner Notification Trigger for Retail Full-Payment & Advance Sales Only
--    (Skips payment_plan = 'INSTALLMENTS' so trg_order_deposits_owner_notify handles installment alerts without duplication.)
CREATE OR REPLACE FUNCTION public.fn_trg_showroom_invoices_owner_notify()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_actor_id INT;
    v_actor_name VARCHAR(100);
    v_customer_name VARCHAR(100);
    v_method_label TEXT;
    v_net_bill NUMERIC(12,2);
    v_remaining NUMERIC(12,2);
    v_msg TEXT;
BEGIN
    IF COALESCE(NEW.payment_plan, 'FULL') <> 'FULL' THEN
        RETURN NULL;
    END IF;

    v_actor_id := COALESCE(NEW.billed_by, NULLIF(current_setting('app.current_user_id', true), '')::INT);
    IF v_actor_id IS NOT NULL THEN
        SELECT full_name INTO v_actor_name FROM public.users WHERE user_id = v_actor_id;
    END IF;
    v_actor_name := COALESCE(NULLIF(BTRIM(v_actor_name), ''), NULLIF(BTRIM(NEW.billed_by_name), ''), 'Showroom Staff');

    IF NEW.customer_id IS NOT NULL THEN
        SELECT full_name INTO v_customer_name FROM public.customers WHERE customer_id = NEW.customer_id;
    END IF;
    v_customer_name := COALESCE(NULLIF(BTRIM(v_customer_name), ''), 'Walk-in Customer');

    v_method_label := CASE NEW.payment_mode
        WHEN 'BANK_TRANSFER' THEN 'Bank Transfer'
        WHEN 'CARD' THEN 'Card'
        ELSE 'Cash'
    END;

    v_net_bill := ROUND(GREATEST(COALESCE(NULLIF(NEW.subtotal_amount, 0), NEW.total_amount) - COALESCE(NEW.discount_amount, 0.00), NEW.total_amount), 2);
    v_remaining := ROUND(GREATEST(v_net_bill - NEW.total_amount, 0.00), 2);

    IF COALESCE(NEW.is_custom_order_deposit, FALSE) = TRUE AND v_remaining > 0.00 THEN
        v_msg := FORMAT(
            '%s recorded retail advance payment %s of Rs. %s (Remaining: Rs. %s) via %s for %s.',
            v_actor_name,
            NEW.invoice_number,
            TO_CHAR(NEW.total_amount, 'FM999,999,990.00'),
            TO_CHAR(v_remaining, 'FM999,999,990.00'),
            v_method_label,
            v_customer_name
        );
    ELSE
        v_msg := FORMAT(
            '%s completed retail full payment %s of Rs. %s via %s for %s.',
            v_actor_name,
            NEW.invoice_number,
            TO_CHAR(NEW.total_amount, 'FM999,999,990.00'),
            v_method_label,
            v_customer_name
        );
    END IF;

    INSERT INTO public.owner_notifications (
        actor_user_id, actor_name, action_type, entity_name, entity_id, message
    ) VALUES (
        v_actor_id, v_actor_name, 'RETAIL_FULL_PAYMENT_RECORDED', 'showroom_invoices', NEW.invoice_id, v_msg
    );

    RETURN NULL;
END;
$$;

-- 7. Extend Owner Notification Trigger on order_deposits for Retail Remaining Balance Receipts
--    (Preserves all existing Member 2 installment & custom order branches verbatim.)
CREATE OR REPLACE FUNCTION public.fn_trg_order_deposits_owner_notify()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_actor_id INT;
    v_actor_name VARCHAR(100);
    v_order_no VARCHAR(50);
    v_customer_name VARCHAR(100);
    v_agreement_no VARCHAR(30);
    v_source_label TEXT := 'Custom Order';
    v_remaining NUMERIC(12, 2);
    v_method_label TEXT;
    v_pay_label TEXT;
    v_msg TEXT;
BEGIN
    v_actor_id := COALESCE(NEW.received_by, NULLIF(current_setting('app.current_user_id', true), '')::INT);
    IF v_actor_id IS NOT NULL THEN
        SELECT full_name INTO v_actor_name FROM public.users WHERE user_id = v_actor_id;
    END IF;
    v_actor_name := COALESCE(NULLIF(BTRIM(v_actor_name), ''), NULLIF(BTRIM(NEW.recorded_by_name), ''), 'System');

    IF NEW.agreement_id IS NOT NULL THEN
        SELECT
            ia.agreement_number,
            CASE WHEN ia.source_type = 'RETAIL_ORDER' THEN 'Non-Custom Order' ELSE 'Custom Order' END,
            COALESCE(co.order_number, si.invoice_number, ia.retail_order_number, ia.agreement_number),
            c.full_name,
            ia.remaining_balance
        INTO v_agreement_no, v_source_label, v_order_no, v_customer_name, v_remaining
        FROM public.installment_agreements ia
        JOIN public.customers c ON c.customer_id = ia.customer_id
        LEFT JOIN public.custom_orders co ON co.order_id = ia.custom_order_id
        LEFT JOIN public.showroom_invoices si ON si.invoice_id = ia.retail_invoice_id
        WHERE ia.agreement_id = NEW.agreement_id;
    ELSIF NEW.order_id IS NOT NULL THEN
        SELECT co.order_number, c.full_name, co.remaining_balance
        INTO v_order_no, v_customer_name, v_remaining
        FROM public.custom_orders co
        JOIN public.customers c ON c.customer_id = co.customer_id
        WHERE co.order_id = NEW.order_id;
    ELSIF NEW.retail_invoice_id IS NOT NULL THEN
        v_source_label := 'Non-Custom Order';
        SELECT si.invoice_number, COALESCE(c.full_name, 'Walk-in Customer')
        INTO v_order_no, v_customer_name
        FROM public.showroom_invoices si
        LEFT JOIN public.customers c ON c.customer_id = si.customer_id
        WHERE si.invoice_id = NEW.retail_invoice_id;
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
        WHEN NEW.retail_invoice_id IS NOT NULL THEN
            'remaining balance payment'
        ELSE 'advance payment'
    END;

    v_msg := FORMAT(
        '%s recorded %s of Rs. %s via %s for %s %s (%s) — Receipt %s.',
        v_actor_name,
        v_pay_label,
        TO_CHAR(NEW.deposit_amount, 'FM999,999,990.00'),
        v_method_label,
        v_source_label,
        COALESCE(v_order_no, 'Order'),
        COALESCE(v_customer_name, 'Customer'),
        COALESCE(NEW.receipt_number, '#' || NEW.deposit_id::TEXT)
    );

    INSERT INTO public.owner_notifications (
        actor_user_id, actor_name, action_type, entity_name, entity_id, message
    ) VALUES (
        v_actor_id, v_actor_name,
        CASE WHEN NEW.retail_invoice_id IS NOT NULL AND NEW.agreement_id IS NULL THEN 'RETAIL_FULL_PAYMENT_RECORDED' ELSE 'CUSTOM_ORDER_PAID' END,
        'order_deposits', NEW.deposit_id, v_msg
    );

    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_showroom_invoices_owner_notify ON public.showroom_invoices;
CREATE TRIGGER trg_showroom_invoices_owner_notify
AFTER INSERT ON public.showroom_invoices
FOR EACH ROW
EXECUTE FUNCTION public.fn_trg_showroom_invoices_owner_notify();

-- 6. Extend public.pos_till_sessions to record small notes & coins (amounts under Rs. 50)
--    so non-multiple-of-50 cash totals (e.g. 50% installment initial cash payments or % discounts)
--    reconcile to an exact Rs. 0.00 variance without fractional note counts.
ALTER TABLE public.pos_till_sessions
    ADD COLUMN IF NOT EXISTS coins_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_pos_till_sessions_coins_amount'
    ) THEN
        ALTER TABLE public.pos_till_sessions
            ADD CONSTRAINT chk_pos_till_sessions_coins_amount
            CHECK (coins_amount >= 0);
    END IF;
END $$;

-- 7. Optional cost_price on public.finished_furniture for profit-protected retail discounts
--    (visible ONLY to OWNER and sales.edit; hidden from regular sales.create cashiers).
ALTER TABLE public.finished_furniture
    ADD COLUMN IF NOT EXISTS cost_price DECIMAL(12,2);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_finished_furniture_cost_price'
    ) THEN
        ALTER TABLE public.finished_furniture
            ADD CONSTRAINT chk_finished_furniture_cost_price
            CHECK (cost_price IS NULL OR cost_price >= 0.00);
    END IF;
END $$;

UPDATE public.finished_furniture
SET cost_price = ROUND(retail_price / 1.25, 2)
WHERE cost_price IS NULL;

-- 8. Payment proof image metadata on public.showroom_invoices (Bank Transfer required, Card optional)
ALTER TABLE public.showroom_invoices
    ADD COLUMN IF NOT EXISTS proof_file_name VARCHAR(200),
    ADD COLUMN IF NOT EXISTS proof_content_type VARCHAR(100),
    ADD COLUMN IF NOT EXISTS proof_storage_key VARCHAR(200);

-- 9. Saved Draft / Held Bills & Seamless Supervisor Approval table for Showroom POS
--    No stock is deducted until final checkout converts the draft (draft_status = 'CONVERTED').
CREATE SEQUENCE IF NOT EXISTS public.seq_pos_draft_number
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;

CREATE TABLE IF NOT EXISTS public.pos_draft_bills (
    draft_id SERIAL PRIMARY KEY,
    draft_number VARCHAR(30) NOT NULL UNIQUE,
    draft_status VARCHAR(30) NOT NULL DEFAULT 'DRAFT'
        CHECK (draft_status IN ('DRAFT', 'PENDING_APPROVAL', 'APPROVED', 'CONVERTED', 'CANCELLED')),
    approval_type VARCHAR(30) NOT NULL DEFAULT 'NONE'
        CHECK (approval_type IN ('NONE', 'DISCOUNT', 'INSTALLMENT')),
    customer_id INT REFERENCES public.customers(customer_id) ON DELETE SET NULL,
    plan_type VARCHAR(20) NOT NULL DEFAULT 'FULL'
        CHECK (plan_type IN ('FULL', 'INSTALLMENTS')),
    full_payment_mode VARCHAR(20) NOT NULL DEFAULT 'FULL'
        CHECK (full_payment_mode IN ('FULL', 'ADVANCE_THIRD', 'CUSTOM_ADVANCE')),
    custom_advance_amount DECIMAL(12,2),
    discount_type VARCHAR(15) NOT NULL DEFAULT 'PERCENT'
        CHECK (discount_type IN ('PERCENT', 'FIXED')),
    discount_value DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (discount_value >= 0.00),
    payment_mode VARCHAR(20) NOT NULL DEFAULT 'CASH',
    items_json JSONB NOT NULL,
    installment_json JSONB,
    notes TEXT,
    created_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    created_by_name VARCHAR(100) NOT NULL DEFAULT 'Showroom Staff',
    updated_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    updated_by_name VARCHAR(100),
    approved_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    approved_by_name VARCHAR(100),
    approved_at TIMESTAMP WITH TIME ZONE,
    approval_notes TEXT,
    converted_invoice_id INT REFERENCES public.showroom_invoices(invoice_id) ON DELETE SET NULL,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_pos_draft_bills_status_updated
    ON public.pos_draft_bills (draft_status, updated_at DESC);

COMMIT;
