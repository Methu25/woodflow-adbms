-- Migration 024: Universal Installment Payment Management (Customized & Non-Customized Orders)
-- Member 2: M.T.R. Mathota (ID: 36231)
-- Backward-compatible extension of Migration 023:
--   * Extends installment_agreements for retail/non-custom orders, editing, cancellation & delivery confirmation
--   * Reuses public.order_deposits as the ONE unified receipt & payment ledger (no second ledger)
--   * Adds universal payment allocation, edit, cancel, delivery confirm, and Member 1 registration procedures
--   * Adds vw_universal_installment_agreements for live dashboard KPIs, overdue tracking & filters
--   * Preserves all Member 1 POS tables and existing audit trigger branches.

BEGIN;

-- 1. Extend public.installment_agreements for non-custom orders, edits, cancellations & delivery sign-off
ALTER TABLE public.installment_agreements
    ADD COLUMN IF NOT EXISTS retail_invoice_id INT REFERENCES public.showroom_invoices (invoice_id) ON DELETE RESTRICT,
    ADD COLUMN IF NOT EXISTS retail_order_number VARCHAR(50),
    ADD COLUMN IF NOT EXISTS cancellation_reason TEXT,
    ADD COLUMN IF NOT EXISTS cancelled_by_user_id INT REFERENCES public.users (user_id),
    ADD COLUMN IF NOT EXISTS cancelled_by_name VARCHAR(100),
    ADD COLUMN IF NOT EXISTS cancelled_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS requires_refund_review BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS requires_production_review BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS last_adjustment_reason TEXT,
    ADD COLUMN IF NOT EXISTS last_adjusted_by INT REFERENCES public.users (user_id),
    ADD COLUMN IF NOT EXISTS last_adjusted_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_by INT REFERENCES public.users (user_id);

CREATE UNIQUE INDEX IF NOT EXISTS uq_installment_agreements_retail_invoice_id
    ON public.installment_agreements (retail_invoice_id)
    WHERE retail_invoice_id IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_installment_agreements_source_status
    ON public.installment_agreements (source_type, agreement_status);

-- 2. Allow public.order_deposits to store unified installment payments for RETAIL_ORDER too (order_id nullable when agreement_id set)
ALTER TABLE public.order_deposits
    ALTER COLUMN order_id DROP NOT NULL;

ALTER TABLE public.order_deposits
    ADD COLUMN IF NOT EXISTS allocation_summary JSONB;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_order_deposits_order_or_agreement'
    ) THEN
        ALTER TABLE public.order_deposits
            ADD CONSTRAINT chk_order_deposits_order_or_agreement
            CHECK (order_id IS NOT NULL OR agreement_id IS NOT NULL);
    END IF;
END $$;

-- 3. Universal Dashboard View: live overdue amounts, due-today counts, next installment & display status
DROP VIEW IF EXISTS public.vw_universal_installment_agreements;
CREATE VIEW public.vw_universal_installment_agreements AS
SELECT
    ia.agreement_id,
    ia.agreement_number,
    ia.source_type,
    ia.custom_order_id,
    ia.quotation_id,
    ia.retail_invoice_id,
    COALESCE(co.order_number, si.invoice_number, ia.retail_order_number, ia.agreement_number) AS order_reference,
    COALESCE(q.quotation_number, co.order_number, si.invoice_number, ia.retail_order_number) AS source_reference,
    ia.customer_id,
    c.full_name AS customer_name,
    c.phone_number AS customer_phone,
    c.whatsapp_number AS customer_whatsapp,
    ia.is_trusted_customer,
    ia.guarantor_name,
    ia.guarantor_phone,
    ia.guarantor_nic,
    ia.guarantor_address,
    ia.approved_by_user_id,
    ia.approved_by_name,
    ia.approved_at,
    ia.collection_option,
    ia.installment_count,
    ia.delivery_eligible,
    ia.delivery_confirmed,
    ia.delivery_confirmed_at,
    ia.original_agreed_price,
    ia.charge_type,
    ia.charge_value,
    ia.additional_charge_amount,
    ia.final_installment_total,
    ia.min_initial_payment_amount,
    ia.initial_payment_amount,
    ia.completion_discount_percent,
    ia.completion_discount_amount,
    ia.completion_discount_applied,
    ia.agreement_status,
    ia.total_paid,
    ia.remaining_balance,
    COALESCE(co.order_status, si.invoice_status, 'CONFIRMED') AS order_status,
    CASE
        WHEN ia.agreement_status = 'COMPLETED' OR ia.remaining_balance <= 0 THEN 'PAID'
        WHEN ia.total_paid > 0 THEN 'PARTIALLY_PAID'
        ELSE 'UNPAID'
    END AS payment_status,
    pj.job_id AS linked_job_id,
    pj.job_ticket_no AS linked_job_ticket_no,
    pj.current_stage AS linked_job_stage,
    ia.cancellation_reason,
    ia.cancelled_by_name,
    ia.cancelled_at,
    ia.requires_refund_review,
    ia.requires_production_review,
    ia.last_adjustment_reason,
    ia.created_at,
    ia.updated_at,
    COALESCE(sched.overdue_amount, 0.00)::NUMERIC(12, 2) AS overdue_amount,
    COALESCE(sched.overdue_count, 0)::INT AS overdue_count,
    COALESCE(sched.due_today_amount, 0.00)::NUMERIC(12, 2) AS due_today_amount,
    COALESCE(sched.due_today_count, 0)::INT AS due_today_count,
    sched.current_installment_number,
    sched.next_due_date,
    COALESCE(sched.next_due_amount, 0.00)::NUMERIC(12, 2) AS next_due_amount,
    CASE
        WHEN ia.agreement_status = 'COMPLETED' THEN 'COMPLETED'
        WHEN ia.agreement_status = 'CANCELLED' THEN 'CANCELLED'
        WHEN COALESCE(sched.overdue_amount, 0) > 0 THEN 'OVERDUE'
        ELSE 'ONGOING'
    END AS display_status
FROM public.installment_agreements ia
JOIN public.customers c ON c.customer_id = ia.customer_id
LEFT JOIN public.custom_orders co ON co.order_id = ia.custom_order_id
LEFT JOIN public.custom_quotations q ON q.quotation_id = ia.quotation_id
LEFT JOIN public.showroom_invoices si ON si.invoice_id = ia.retail_invoice_id
LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
LEFT JOIN LATERAL (
    SELECT
        SUM(CASE
            WHEN s.item_status <> 'PAID' AND s.due_date < CURRENT_DATE
                THEN GREATEST(0.00, s.scheduled_amount - s.paid_amount - s.discount_applied_amount)
            ELSE 0.00
        END) AS overdue_amount,
        COUNT(*) FILTER (WHERE s.item_status <> 'PAID' AND s.due_date < CURRENT_DATE) AS overdue_count,
        SUM(CASE
            WHEN s.item_status <> 'PAID' AND s.due_date = CURRENT_DATE
                THEN GREATEST(0.00, s.scheduled_amount - s.paid_amount - s.discount_applied_amount)
            ELSE 0.00
        END) AS due_today_amount,
        COUNT(*) FILTER (WHERE s.item_status <> 'PAID' AND s.due_date = CURRENT_DATE) AS due_today_count,
        (SELECT s2.installment_number
         FROM public.installment_schedule_items s2
         WHERE s2.agreement_id = ia.agreement_id AND s2.item_status <> 'PAID'
         ORDER BY s2.installment_number ASC LIMIT 1) AS current_installment_number,
        (SELECT s2.due_date
         FROM public.installment_schedule_items s2
         WHERE s2.agreement_id = ia.agreement_id AND s2.item_status <> 'PAID'
         ORDER BY s2.installment_number ASC LIMIT 1) AS next_due_date,
        (SELECT GREATEST(0.00, s2.scheduled_amount - s2.paid_amount - s2.discount_applied_amount)
         FROM public.installment_schedule_items s2
         WHERE s2.agreement_id = ia.agreement_id AND s2.item_status <> 'PAID'
         ORDER BY s2.installment_number ASC LIMIT 1) AS next_due_amount
    FROM public.installment_schedule_items s
    WHERE s.agreement_id = ia.agreement_id
) sched ON TRUE;

-- 4. Member 1 Integration Procedure: Register a Non-Custom (Retail POS) Installment Agreement
--    Reuses the initial payment already collected by Member 1's POS without creating a duplicate receipt or workshop job.
CREATE OR REPLACE PROCEDURE public.sp_register_retail_installment_agreement(
    p_retail_invoice_id INT,
    p_retail_order_number VARCHAR,
    p_customer_id INT,
    p_original_bill_total NUMERIC,
    p_is_trusted_customer BOOLEAN,
    p_guarantor_name VARCHAR,
    p_guarantor_phone VARCHAR,
    p_guarantor_nic VARCHAR,
    p_guarantor_address TEXT,
    p_guarantee_notes TEXT,
    p_collection_option VARCHAR,
    p_installment_count INT,
    p_charge_type VARCHAR,
    p_charge_value NUMERIC,
    p_completion_discount_percent NUMERIC,
    p_due_dates DATE[],
    p_initial_payment_amount NUMERIC,
    p_initial_payment_method VARCHAR,
    p_initial_receipt_reference VARCHAR,
    p_idempotency_key VARCHAR,
    p_actor_id INT,
    p_actor_name VARCHAR,
    OUT p_agreement_id INT,
    OUT p_agreement_number VARCHAR,
    OUT p_deposit_id INT,
    OUT p_receipt_number VARCHAR,
    OUT p_was_duplicate BOOLEAN
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_policy RECORD;
    v_calc RECORD;
    v_existing RECORD;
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

    -- Idempotency check by idempotency_key or existing retail_invoice_id
    IF p_idempotency_key IS NOT NULL AND BTRIM(p_idempotency_key) <> '' THEN
        SELECT ia.agreement_id, ia.agreement_number, d.deposit_id, d.receipt_number
        INTO v_existing
        FROM public.order_deposits d
        JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
        WHERE d.idempotency_key = BTRIM(p_idempotency_key)
        LIMIT 1;
        IF FOUND THEN
            p_agreement_id := v_existing.agreement_id;
            p_agreement_number := v_existing.agreement_number;
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;

    IF p_retail_invoice_id IS NOT NULL THEN
        SELECT ia.agreement_id, ia.agreement_number, d.deposit_id, d.receipt_number
        INTO v_existing
        FROM public.installment_agreements ia
        LEFT JOIN public.order_deposits d ON d.agreement_id = ia.agreement_id
        WHERE ia.retail_invoice_id = p_retail_invoice_id
        ORDER BY d.deposit_id ASC
        LIMIT 1;
        IF FOUND THEN
            p_agreement_id := v_existing.agreement_id;
            p_agreement_number := v_existing.agreement_number;
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;

    IF COALESCE(p_is_trusted_customer, FALSE) IS NOT TRUE THEN
        RAISE EXCEPTION 'TRUSTED_CUSTOMER_REQUIRED: Installment plans require Owner approval for a trusted customer.';
    END IF;

    IF p_collection_option NOT IN ('KEEP_IN_SHOP', 'EARLY_COLLECTION') THEN
        RAISE EXCEPTION 'INVALID_COLLECTION_OPTION: Collection option must be KEEP_IN_SHOP or EARLY_COLLECTION.';
    END IF;

    IF p_installment_count NOT IN (3, 6) THEN
        RAISE EXCEPTION 'INVALID_INSTALLMENT_COUNT: Installment plan must be 3 or 6 installments.';
    END IF;

    IF p_due_dates IS NULL OR array_length(p_due_dates, 1) IS DISTINCT FROM p_installment_count THEN
        RAISE EXCEPTION 'INVALID_DUE_DATES: Exactly % custom installment due dates are required.', p_installment_count;
    END IF;

    v_prev_date := NULL;
    FOR v_idx IN 1..p_installment_count LOOP
        IF p_due_dates[v_idx] IS NULL OR (v_prev_date IS NOT NULL AND p_due_dates[v_idx] <= v_prev_date) THEN
            RAISE EXCEPTION 'INVALID_DUE_DATES: Installment due dates must be valid and strictly ascending.';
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
        p_original_bill_total,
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
        RAISE EXCEPTION 'USE_FULL_PAYMENT: Initial payment covers 100 percent of the total.';
    END IF;

    v_remaining := ROUND(v_calc.final_installment_total - v_initial, 2);
    p_agreement_number := 'INST-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_installment_agreement_number')::TEXT, 4, '0');
    p_receipt_number := COALESCE(
        NULLIF(BTRIM(COALESCE(p_initial_receipt_reference, '')), ''),
        'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0')
    );

    INSERT INTO public.installment_agreements (
        agreement_number, source_type, retail_invoice_id, retail_order_number, customer_id,
        is_trusted_customer, guarantor_name, guarantor_phone, guarantor_nic, guarantor_address, guarantee_notes,
        approved_by_user_id, approved_by_name, approved_at,
        collection_option, installment_count, delivery_eligible,
        original_agreed_price, charge_type, charge_value, additional_charge_amount,
        final_installment_total, min_initial_payment_amount, initial_payment_amount,
        completion_discount_percent, completion_discount_amount, completion_discount_applied,
        agreement_status, total_paid, remaining_balance
    ) VALUES (
        p_agreement_number, 'RETAIL_ORDER', p_retail_invoice_id,
        NULLIF(BTRIM(COALESCE(p_retail_order_number, '')), ''), p_customer_id,
        TRUE, BTRIM(p_guarantor_name), BTRIM(p_guarantor_phone), BTRIM(p_guarantor_nic), BTRIM(p_guarantor_address),
        NULLIF(BTRIM(COALESCE(p_guarantee_notes, '')), ''),
        p_actor_id, BTRIM(p_actor_name), CURRENT_TIMESTAMP,
        p_collection_option, p_installment_count, (p_collection_option = 'EARLY_COLLECTION'),
        ROUND(p_original_bill_total, 2), p_charge_type, ROUND(p_charge_value, 2), v_calc.additional_charge_amount,
        v_calc.final_installment_total, v_calc.min_initial_payment_amount, v_initial,
        v_disc_pct, v_calc.eligible_completion_discount, FALSE,
        'ACTIVE', v_initial, v_remaining
    )
    RETURNING agreement_id INTO p_agreement_id;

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

    -- Link initial POS payment record (reusing its receipt reference; NEVER creates a workshop job)
    INSERT INTO public.order_deposits (
        order_id, agreement_id, installment_number,
        deposit_amount, payment_method, reference_number,
        received_by, recorded_by_name, payment_type, receipt_number,
        payment_status, idempotency_key, whatsapp_status
    ) VALUES (
        NULL, p_agreement_id, 0,
        v_initial, COALESCE(NULLIF(BTRIM(p_initial_payment_method), ''), 'CASH'),
        NULLIF(BTRIM(COALESCE(p_initial_receipt_reference, '')), ''),
        p_actor_id, NULLIF(BTRIM(p_actor_name), ''),
        'ADVANCE_DEPOSIT', p_receipt_number,
        'SUCCEEDED', NULLIF(BTRIM(COALESCE(p_idempotency_key, '')), ''), 'READY'
    )
    RETURNING deposit_id INTO p_deposit_id;
END;
$$;

-- 5. Universal Installment Payment Recording (works identically for CUSTOM_ORDER and RETAIL_ORDER)
--    Allocates oldest unpaid installment first, spills excess forward, preserves due dates & overdue visibility,
--    and persists exact JSONB allocation_summary on order_deposits.
CREATE OR REPLACE PROCEDURE public.sp_record_universal_installment_payment(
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
    v_alloc_json JSONB := '[]'::JSONB;
    v_new_status VARCHAR(20);
BEGIN
    p_was_duplicate := FALSE;
    p_discount_applied := 0.00;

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

    SELECT * INTO v_ag
    FROM public.installment_agreements
    WHERE agreement_id = p_agreement_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'AGREEMENT_NOT_FOUND: Installment agreement #% was not found.', p_agreement_id;
    END IF;

    IF v_ag.custom_order_id IS NOT NULL THEN
        PERFORM 1 FROM public.custom_orders WHERE order_id = v_ag.custom_order_id FOR UPDATE;
    END IF;

    IF v_ag.agreement_status <> 'ACTIVE' OR v_ag.remaining_balance <= 0 THEN
        RAISE EXCEPTION 'AGREEMENT_NOT_ACTIVE: This installment agreement is % and cannot accept payments.', v_ag.agreement_status;
    END IF;

    IF p_payment_method NOT IN ('CASH', 'CARD', 'BANK_TRANSFER') THEN
        RAISE EXCEPTION 'INVALID_PAYMENT_METHOD: Unsupported payment method %.', p_payment_method;
    END IF;

    v_amount := ROUND(COALESCE(p_amount_paid, 0), 2);
    IF v_amount <= 0 THEN
        RAISE EXCEPTION 'INVALID_PAYMENT_AMOUNT: Payment amount must be greater than zero.';
    END IF;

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

    SELECT installment_number INTO v_first_inst_no
    FROM public.installment_schedule_items
    WHERE agreement_id = p_agreement_id AND item_status <> 'PAID'
    ORDER BY installment_number ASC
    LIMIT 1;

    p_receipt_number := 'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0');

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

    -- Allocate oldest unpaid installment first, spilling excess forward without altering original due dates
    v_to_allocate := v_amount;
    v_disc_to_allocate := p_discount_applied;

    FOR v_item IN
        SELECT schedule_item_id, installment_number, due_date, scheduled_amount, paid_amount, discount_applied_amount
        FROM public.installment_schedule_items
        WHERE agreement_id = p_agreement_id AND item_status <> 'PAID'
        ORDER BY installment_number ASC
        FOR UPDATE
    LOOP
        EXIT WHEN v_to_allocate <= 0 AND v_disc_to_allocate <= 0;

        v_item_rem := ROUND(v_item.scheduled_amount - v_item.paid_amount - v_item.discount_applied_amount, 2);
        IF v_item_rem <= 0 THEN CONTINUE; END IF;

        v_apply_cash := LEAST(v_item_rem, v_to_allocate);
        v_to_allocate := ROUND(v_to_allocate - v_apply_cash, 2);
        v_item_rem := ROUND(v_item_rem - v_apply_cash, 2);

        v_apply_disc := 0.00;
        IF v_item_rem > 0 AND v_disc_to_allocate > 0 THEN
            v_apply_disc := LEAST(v_item_rem, v_disc_to_allocate);
            v_disc_to_allocate := ROUND(v_disc_to_allocate - v_apply_disc, 2);
            v_item_rem := ROUND(v_item_rem - v_apply_disc, 2);
        END IF;

        v_new_status := CASE WHEN v_item_rem <= 0 THEN 'PAID' ELSE 'PARTIAL' END;

        UPDATE public.installment_schedule_items
        SET paid_amount = ROUND(paid_amount + v_apply_cash, 2),
            discount_applied_amount = ROUND(discount_applied_amount + v_apply_disc, 2),
            item_status = v_new_status,
            paid_at = CASE WHEN v_new_status = 'PAID' THEN CURRENT_TIMESTAMP ELSE paid_at END,
            last_deposit_id = p_deposit_id
        WHERE schedule_item_id = v_item.schedule_item_id;

        v_alloc_json := v_alloc_json || jsonb_build_array(jsonb_build_object(
            'installmentNumber', v_item.installment_number,
            'dueDate', TO_CHAR(v_item.due_date, 'YYYY-MM-DD'),
            'appliedAmount', v_apply_cash,
            'discountApplied', v_apply_disc,
            'remainingAfter', v_item_rem,
            'resultingStatus', v_new_status
        ));
    END LOOP;

    UPDATE public.order_deposits
    SET allocation_summary = v_alloc_json
    WHERE deposit_id = p_deposit_id;

    UPDATE public.installment_agreements
    SET total_paid = v_new_total_paid,
        remaining_balance = v_new_remaining,
        completion_discount_applied = CASE WHEN v_is_final AND p_discount_applied > 0 THEN TRUE ELSE completion_discount_applied END,
        agreement_status = CASE WHEN v_is_final THEN 'COMPLETED' ELSE 'ACTIVE' END,
        delivery_eligible = CASE WHEN v_is_final THEN TRUE ELSE delivery_eligible END,
        updated_at = CURRENT_TIMESTAMP
    WHERE agreement_id = p_agreement_id;

    IF v_ag.custom_order_id IS NOT NULL THEN
        UPDATE public.custom_orders
        SET agreed_price = CASE
                WHEN v_is_final AND p_discount_applied > 0 THEN ROUND(agreed_price - p_discount_applied, 2)
                ELSE agreed_price
            END,
            deposit_paid = v_new_total_paid,
            payment_status = CASE WHEN v_is_final THEN 'PAID' ELSE 'PARTIALLY_PAID' END
        WHERE order_id = v_ag.custom_order_id;
    END IF;

    p_remaining_balance := v_new_remaining;
END;
$$;

-- 6. Edit Installment Agreement (preserves posted payments, receipts, and PAID schedule rows)
CREATE OR REPLACE PROCEDURE public.sp_edit_installment_agreement(
    p_agreement_id INT,
    p_guarantor_name VARCHAR,
    p_guarantor_phone VARCHAR,
    p_guarantor_nic VARCHAR,
    p_guarantor_address TEXT,
    p_guarantee_notes TEXT,
    p_collection_option VARCHAR,
    p_charge_type VARCHAR,
    p_charge_value NUMERIC,
    p_completion_discount_percent NUMERIC,
    p_future_due_dates DATE[],
    p_adjustment_reason TEXT,
    p_is_owner BOOLEAN,
    p_actor_id INT
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_ag RECORD;
    v_calc RECORD;
    v_financial_changed BOOLEAN := FALSE;
    v_new_collection VARCHAR(25);
    v_new_charge_type VARCHAR(15);
    v_new_charge_value NUMERIC(12, 2);
    v_new_disc_pct NUMERIC(5, 2);
    v_new_remaining NUMERIC(12, 2);
    v_unpaid_ids INT[];
    v_unpaid_count INT;
    v_idx INT;
    v_prev_date DATE;
    v_base NUMERIC(12, 2);
    v_allocated NUMERIC(12, 2) := 0.00;
    v_amt NUMERIC(12, 2);
    v_paid_on_unpaid NUMERIC(12, 2);
BEGIN
    SELECT * INTO v_ag
    FROM public.installment_agreements
    WHERE agreement_id = p_agreement_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'AGREEMENT_NOT_FOUND: Installment agreement #% was not found.', p_agreement_id;
    END IF;

    IF v_ag.agreement_status <> 'ACTIVE' THEN
        RAISE EXCEPTION 'AGREEMENT_NOT_ACTIVE: Only active agreements can be edited.';
    END IF;

    v_new_collection := COALESCE(NULLIF(BTRIM(p_collection_option), ''), v_ag.collection_option);
    v_new_charge_type := COALESCE(NULLIF(BTRIM(p_charge_type), ''), v_ag.charge_type);
    v_new_charge_value := COALESCE(p_charge_value, v_ag.charge_value);
    v_new_disc_pct := CASE
        WHEN v_new_collection = 'KEEP_IN_SHOP' THEN COALESCE(p_completion_discount_percent, v_ag.completion_discount_percent)
        ELSE 0.00
    END;

    v_financial_changed :=
        (v_new_charge_type IS DISTINCT FROM v_ag.charge_type)
        OR (ROUND(v_new_charge_value, 2) IS DISTINCT FROM ROUND(v_ag.charge_value, 2))
        OR (ROUND(v_new_disc_pct, 2) IS DISTINCT FROM ROUND(v_ag.completion_discount_percent, 2))
        OR (v_new_collection IS DISTINCT FROM v_ag.collection_option);

    IF v_financial_changed THEN
        IF NOT COALESCE(p_is_owner, FALSE) THEN
            RAISE EXCEPTION 'OWNER_ONLY_FINANCIAL_EDIT: Only the Owner can modify charges, discounts, or collection terms.';
        END IF;
        IF NULLIF(BTRIM(COALESCE(p_adjustment_reason, '')), '') IS NULL THEN
            RAISE EXCEPTION 'ADJUSTMENT_REASON_REQUIRED: A reason is required for financial adjustments.';
        END IF;
    END IF;

    SELECT * INTO v_calc
    FROM public.fn_calculate_installment_plan(
        v_ag.original_agreed_price,
        v_new_charge_type,
        v_new_charge_value,
        50.00,
        v_new_collection,
        v_new_disc_pct
    );

    IF v_calc.final_installment_total <= v_ag.total_paid THEN
        RAISE EXCEPTION 'INVALID_FINANCIAL_ADJUSTMENT: Adjusted final total cannot be less than or equal to amount already paid (Rs. %).', v_ag.total_paid;
    END IF;

    v_new_remaining := ROUND(v_calc.final_installment_total - v_ag.total_paid, 2);

    -- Collect unpaid schedule items (NEVER modify PAID items)
    SELECT array_agg(schedule_item_id ORDER BY installment_number ASC)
    INTO v_unpaid_ids
    FROM public.installment_schedule_items
    WHERE agreement_id = p_agreement_id AND item_status <> 'PAID';

    v_unpaid_count := COALESCE(array_length(v_unpaid_ids, 1), 0);

    -- Update due dates of unpaid schedule items if supplied
    IF p_future_due_dates IS NOT NULL AND array_length(p_future_due_dates, 1) > 0 THEN
        IF array_length(p_future_due_dates, 1) IS DISTINCT FROM v_unpaid_count THEN
            RAISE EXCEPTION 'INVALID_DUE_DATES: Provide exactly % due dates for remaining unpaid installments.', v_unpaid_count;
        END IF;

        v_prev_date := NULL;
        FOR v_idx IN 1..v_unpaid_count LOOP
            IF p_future_due_dates[v_idx] IS NULL OR (v_prev_date IS NOT NULL AND p_future_due_dates[v_idx] <= v_prev_date) THEN
                RAISE EXCEPTION 'INVALID_DUE_DATES: Future installment due dates must be strictly ascending.';
            END IF;
            v_prev_date := p_future_due_dates[v_idx];
            UPDATE public.installment_schedule_items
            SET due_date = p_future_due_dates[v_idx]
            WHERE schedule_item_id = v_unpaid_ids[v_idx];
        END LOOP;
    END IF;

    -- If financial total changed, redistribute remaining balance across unpaid schedule items without touching paid amounts
    IF v_financial_changed AND v_unpaid_count > 0 THEN
        SELECT COALESCE(SUM(paid_amount + discount_applied_amount), 0.00)
        INTO v_paid_on_unpaid
        FROM public.installment_schedule_items
        WHERE schedule_item_id = ANY(v_unpaid_ids);

        v_base := TRUNC((v_new_remaining + v_paid_on_unpaid) / v_unpaid_count, 2);
        v_allocated := 0.00;
        FOR v_idx IN 1..v_unpaid_count LOOP
            IF v_idx < v_unpaid_count THEN
                v_amt := v_base;
                v_allocated := v_allocated + v_amt;
            ELSE
                v_amt := ROUND((v_new_remaining + v_paid_on_unpaid) - v_allocated, 2);
            END IF;

            UPDATE public.installment_schedule_items
            SET scheduled_amount = GREATEST(paid_amount + discount_applied_amount, v_amt)
            WHERE schedule_item_id = v_unpaid_ids[v_idx];
        END LOOP;
    END IF;

    UPDATE public.installment_agreements
    SET guarantor_name = COALESCE(NULLIF(BTRIM(p_guarantor_name), ''), guarantor_name),
        guarantor_phone = COALESCE(NULLIF(BTRIM(p_guarantor_phone), ''), guarantor_phone),
        guarantor_nic = COALESCE(NULLIF(BTRIM(p_guarantor_nic), ''), guarantor_nic),
        guarantor_address = COALESCE(NULLIF(BTRIM(p_guarantor_address), ''), guarantor_address),
        guarantee_notes = NULLIF(BTRIM(COALESCE(p_guarantee_notes, '')), ''),
        collection_option = v_new_collection,
        delivery_eligible = (v_new_collection = 'EARLY_COLLECTION'),
        charge_type = v_new_charge_type,
        charge_value = ROUND(v_new_charge_value, 2),
        additional_charge_amount = v_calc.additional_charge_amount,
        final_installment_total = v_calc.final_installment_total,
        completion_discount_percent = ROUND(v_new_disc_pct, 2),
        completion_discount_amount = v_calc.eligible_completion_discount,
        remaining_balance = v_new_remaining,
        last_adjustment_reason = CASE WHEN v_financial_changed THEN BTRIM(p_adjustment_reason) ELSE last_adjustment_reason END,
        last_adjusted_by = CASE WHEN v_financial_changed THEN p_actor_id ELSE last_adjusted_by END,
        last_adjusted_at = CASE WHEN v_financial_changed THEN CURRENT_TIMESTAMP ELSE last_adjusted_at END,
        updated_at = CURRENT_TIMESTAMP
    WHERE agreement_id = p_agreement_id;

    IF v_financial_changed AND v_ag.custom_order_id IS NOT NULL THEN
        UPDATE public.custom_orders
        SET agreed_price = v_calc.final_installment_total
        WHERE order_id = v_ag.custom_order_id;
    END IF;
END;
$$;

-- 7. Cancel Installment Agreement (preserves history, receipts & audit; flags refund/production review safely)
CREATE OR REPLACE PROCEDURE public.sp_cancel_installment_agreement(
    p_agreement_id INT,
    p_cancellation_reason TEXT,
    p_actor_id INT,
    p_actor_name VARCHAR
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_ag RECORD;
    v_has_job BOOLEAN := FALSE;
BEGIN
    IF NULLIF(BTRIM(COALESCE(p_cancellation_reason, '')), '') IS NULL THEN
        RAISE EXCEPTION 'CANCELLATION_REASON_REQUIRED: A cancellation reason is required.';
    END IF;

    SELECT * INTO v_ag
    FROM public.installment_agreements
    WHERE agreement_id = p_agreement_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'AGREEMENT_NOT_FOUND: Installment agreement #% was not found.', p_agreement_id;
    END IF;

    IF v_ag.agreement_status <> 'ACTIVE' THEN
        RAISE EXCEPTION 'AGREEMENT_NOT_ACTIVE: Only active agreements can be cancelled (current status: %).', v_ag.agreement_status;
    END IF;

    IF v_ag.custom_order_id IS NOT NULL THEN
        SELECT EXISTS(SELECT 1 FROM public.production_jobs WHERE order_id = v_ag.custom_order_id)
        INTO v_has_job;
    END IF;

    UPDATE public.installment_agreements
    SET agreement_status = 'CANCELLED',
        cancellation_reason = BTRIM(p_cancellation_reason),
        cancelled_by_user_id = p_actor_id,
        cancelled_by_name = BTRIM(p_actor_name),
        cancelled_at = CURRENT_TIMESTAMP,
        requires_refund_review = (v_ag.total_paid > 0),
        requires_production_review = v_has_job,
        updated_at = CURRENT_TIMESTAMP
    WHERE agreement_id = p_agreement_id;
END;
$$;

-- 8. Confirm Collection / Delivery on Eligible Agreement
CREATE OR REPLACE PROCEDURE public.sp_confirm_installment_delivery(
    p_agreement_id INT,
    p_actor_id INT
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_ag RECORD;
BEGIN
    SELECT * INTO v_ag
    FROM public.installment_agreements
    WHERE agreement_id = p_agreement_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'AGREEMENT_NOT_FOUND: Installment agreement #% was not found.', p_agreement_id;
    END IF;

    IF v_ag.agreement_status = 'CANCELLED' THEN
        RAISE EXCEPTION 'AGREEMENT_CANCELLED: Cancelled agreements cannot be marked delivered.';
    END IF;

    IF NOT v_ag.delivery_eligible THEN
        RAISE EXCEPTION 'DELIVERY_NOT_ELIGIBLE: Option A agreements must be fully paid before collection or delivery.';
    END IF;

    UPDATE public.installment_agreements
    SET delivery_confirmed = TRUE,
        delivery_confirmed_at = CURRENT_TIMESTAMP,
        delivery_confirmed_by = p_actor_id,
        updated_at = CURRENT_TIMESTAMP
    WHERE agreement_id = p_agreement_id;
END;
$$;

-- 9. Update centralized fn_audit_changes() for universal installment actions (preserving all existing branches)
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
            WHEN NEW.payment_type = 'INSTALLMENT' THEN 'INSTALLMENT_PAYMENT_RECORDED'
            WHEN NEW.payment_type = 'FINAL_SETTLEMENT' THEN 'INSTALLMENT_FINAL_SETTLEMENT_RECORDED'
            WHEN NEW.agreement_id IS NOT NULL THEN 'INSTALLMENT_INITIAL_PAYMENT_RECORDED'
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
        ELSIF OLD.agreement_status IS DISTINCT FROM 'CANCELLED' AND NEW.agreement_status = 'CANCELLED' THEN
            event_action := 'INSTALLMENT_AGREEMENT_CANCELLED';
        ELSIF OLD.delivery_confirmed IS DISTINCT FROM TRUE AND NEW.delivery_confirmed = TRUE THEN
            event_action := 'INSTALLMENT_DELIVERY_CONFIRMED';
        ELSIF (OLD.final_installment_total IS DISTINCT FROM NEW.final_installment_total)
           OR (OLD.completion_discount_percent IS DISTINCT FROM NEW.completion_discount_percent)
           OR (OLD.collection_option IS DISTINCT FROM NEW.collection_option) THEN
            event_action := 'INSTALLMENT_FINANCIAL_ADJUSTED';
        ELSE
            event_action := 'INSTALLMENT_AGREEMENT_UPDATED';
        END IF;
        IF TG_OP = 'UPDATE' THEN
            before_values := jsonb_build_object(
                'agreement_status', OLD.agreement_status,
                'collection_option', OLD.collection_option,
                'charge_type', OLD.charge_type,
                'charge_value', OLD.charge_value,
                'final_installment_total', OLD.final_installment_total,
                'completion_discount_percent', OLD.completion_discount_percent,
                'total_paid', OLD.total_paid,
                'remaining_balance', OLD.remaining_balance,
                'delivery_eligible', OLD.delivery_eligible,
                'delivery_confirmed', OLD.delivery_confirmed);
        END IF;
        after_values := jsonb_build_object(
            'agreement_number', NEW.agreement_number,
            'source_type', NEW.source_type,
            'custom_order_id', NEW.custom_order_id,
            'retail_invoice_id', NEW.retail_invoice_id,
            'collection_option', NEW.collection_option,
            'installment_count', NEW.installment_count,
            'charge_type', NEW.charge_type,
            'charge_value', NEW.charge_value,
            'final_installment_total', NEW.final_installment_total,
            'completion_discount_percent', NEW.completion_discount_percent,
            'agreement_status', NEW.agreement_status,
            'total_paid', NEW.total_paid,
            'remaining_balance', NEW.remaining_balance,
            'delivery_eligible', NEW.delivery_eligible,
            'delivery_confirmed', NEW.delivery_confirmed,
            'requires_refund_review', NEW.requires_refund_review,
            'requires_production_review', NEW.requires_production_review,
            'reason', COALESCE(NEW.cancellation_reason, NEW.last_adjustment_reason));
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

-- 10. Enhance Owner Notification Triggers for Universal Payments, Cancellations, Completions & Financial Adjustments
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
        v_actor_id, v_actor_name, 'CUSTOM_ORDER_PAID', 'order_deposits', NEW.deposit_id, v_msg
    );

    RETURN NULL;
END;
$$;

CREATE OR REPLACE FUNCTION public.fn_trg_installment_agreements_owner_notify()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_actor_id INT;
    v_actor_name VARCHAR(100);
    v_customer_name VARCHAR(100);
    v_order_ref VARCHAR(50);
    v_action VARCHAR(40);
    v_msg TEXT;
BEGIN
    IF TG_OP <> 'UPDATE' THEN
        RETURN NULL;
    END IF;

    v_actor_id := COALESCE(NEW.cancelled_by_user_id, NEW.last_adjusted_by, NULLIF(current_setting('app.current_user_id', true), '')::INT);
    IF v_actor_id IS NOT NULL THEN
        SELECT full_name INTO v_actor_name FROM public.users WHERE user_id = v_actor_id;
    END IF;
    v_actor_name := COALESCE(NULLIF(BTRIM(v_actor_name), ''), NULLIF(BTRIM(NEW.cancelled_by_name), ''), 'Staff');

    SELECT c.full_name INTO v_customer_name FROM public.customers c WHERE c.customer_id = NEW.customer_id;
    SELECT COALESCE(co.order_number, si.invoice_number, NEW.retail_order_number, NEW.agreement_number)
    INTO v_order_ref
    FROM (SELECT 1) _
    LEFT JOIN public.custom_orders co ON co.order_id = NEW.custom_order_id
    LEFT JOIN public.showroom_invoices si ON si.invoice_id = NEW.retail_invoice_id;

    IF OLD.agreement_status IS DISTINCT FROM 'CANCELLED' AND NEW.agreement_status = 'CANCELLED' THEN
        v_action := 'INSTALLMENT_CANCELLED';
        v_msg := FORMAT(
            '%s cancelled installment agreement %s for %s (%s). Paid: Rs. %s · Reason: %s%s',
            v_actor_name, NEW.agreement_number, v_order_ref, COALESCE(v_customer_name, 'Customer'),
            TO_CHAR(NEW.total_paid, 'FM999,999,990.00'),
            COALESCE(NEW.cancellation_reason, 'Not specified'),
            CASE WHEN NEW.requires_refund_review THEN ' [Refund review required]' ELSE '' END
        );
    ELSIF OLD.agreement_status IS DISTINCT FROM 'COMPLETED' AND NEW.agreement_status = 'COMPLETED' THEN
        v_action := 'INSTALLMENT_COMPLETED';
        v_msg := FORMAT(
            'Installment agreement %s for %s (%s) is now COMPLETED (Total paid: Rs. %s, Remaining: Rs. 0.00).',
            NEW.agreement_number, v_order_ref, COALESCE(v_customer_name, 'Customer'),
            TO_CHAR(NEW.total_paid, 'FM999,999,990.00')
        );
    ELSIF (OLD.final_installment_total IS DISTINCT FROM NEW.final_installment_total)
       OR (OLD.completion_discount_percent IS DISTINCT FROM NEW.completion_discount_percent) THEN
        v_action := 'INSTALLMENT_ADJUSTED';
        v_msg := FORMAT(
            '%s adjusted installment agreement %s for %s (%s): New Total Rs. %s, Balance Rs. %s. Reason: %s',
            v_actor_name, NEW.agreement_number, v_order_ref, COALESCE(v_customer_name, 'Customer'),
            TO_CHAR(NEW.final_installment_total, 'FM999,999,990.00'),
            TO_CHAR(NEW.remaining_balance, 'FM999,999,990.00'),
            COALESCE(NEW.last_adjustment_reason, 'Adjustment recorded')
        );
    ELSE
        RETURN NULL;
    END IF;

    INSERT INTO public.owner_notifications (
        actor_user_id, actor_name, action_type, entity_name, entity_id, message
    ) VALUES (
        v_actor_id, v_actor_name, v_action, 'installment_agreements', NEW.agreement_id, v_msg
    );

    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_installment_agreements_owner_notify ON public.installment_agreements;
CREATE TRIGGER trg_installment_agreements_owner_notify
AFTER UPDATE ON public.installment_agreements
FOR EACH ROW
EXECUTE FUNCTION public.fn_trg_installment_agreements_owner_notify();

COMMIT;
