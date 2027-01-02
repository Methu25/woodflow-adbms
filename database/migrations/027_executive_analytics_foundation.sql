-- ============================================================================
-- Migration 027: Executive Analytics - Database & Analytics Foundation
-- Built on 026 without modifying operational schemas or audit triggers.
-- Adds:
--   1. Targeted B-tree indexes for date/status/FK analytical queries
--   2. Read-only analytical views:
--      - vw_customer_outstanding_balances (excludes CANCELLED orders)
--      - vw_daily_cash_summary
--      - vw_monthly_revenue_summary
--      - vw_monthly_expense_summary
--      - vw_workshop_progress_summary
--   3. Updated mat_vw_monthly_profit_summary + unique index + sp_refresh_analytics_matviews()
-- ============================================================================

BEGIN;

-- ============================================================================
-- 1. TARGETED B-TREE INDEXES (for date-range, status & FK analytical queries)
-- ============================================================================

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_date_status
    ON public.showroom_invoices (invoice_date, invoice_status);

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_customer_id
    ON public.showroom_invoices (customer_id);

CREATE INDEX IF NOT EXISTS idx_showroom_invoice_items_invoice_id
    ON public.showroom_invoice_items (invoice_id);

CREATE INDEX IF NOT EXISTS idx_showroom_invoice_items_product_id
    ON public.showroom_invoice_items (product_id);

CREATE INDEX IF NOT EXISTS idx_custom_orders_status_created
    ON public.custom_orders (order_status, created_at);

CREATE INDEX IF NOT EXISTS idx_custom_orders_customer_id
    ON public.custom_orders (customer_id);

CREATE INDEX IF NOT EXISTS idx_order_deposits_status_date
    ON public.order_deposits (payment_status, payment_date);

CREATE INDEX IF NOT EXISTS idx_production_jobs_stage_completed
    ON public.production_jobs (current_stage, is_completed, target_delivery_date);

CREATE INDEX IF NOT EXISTS idx_raw_material_consumptions_issued_at
    ON public.raw_material_consumptions (issued_at);

CREATE INDEX IF NOT EXISTS idx_raw_material_consumptions_material_id
    ON public.raw_material_consumptions (material_id);

CREATE INDEX IF NOT EXISTS idx_raw_material_receipts_received_at
    ON public.raw_material_receipts (received_at);

CREATE INDEX IF NOT EXISTS idx_monthly_payroll_settlements_period
    ON public.monthly_payroll_settlements (settlement_period, employee_id);

CREATE INDEX IF NOT EXISTS idx_petty_cash_ledger_date_type
    ON public.petty_cash_ledger (transaction_date, entry_type);

CREATE INDEX IF NOT EXISTS idx_worker_advances_emp_settled_date
    ON public.worker_advances (employee_id, is_settled, request_date);

-- ============================================================================
-- 2. ANALYTICAL VIEWS (READ-ONLY)
-- ============================================================================

-- 2A. Customer Outstanding Balances (preserves schema.sql columns; excludes CANCELLED orders)
CREATE OR REPLACE VIEW public.vw_customer_outstanding_balances AS
SELECT
    c.customer_id,
    c.full_name,
    c.phone_number,
    c.whatsapp_number,
    COUNT(co.order_id) AS total_custom_orders,
    COALESCE(SUM(co.agreed_price), 0.00) AS total_quotation_value,
    COALESCE(SUM(co.deposit_paid), 0.00) AS total_deposits_received,
    COALESCE(SUM(co.remaining_balance), 0.00) AS total_balance_due
FROM public.customers c
JOIN public.custom_orders co ON c.customer_id = co.customer_id
WHERE co.remaining_balance > 0
  AND co.order_status <> 'CANCELLED'
GROUP BY c.customer_id, c.full_name, c.phone_number, c.whatsapp_number;

-- 2B. Daily Cash Summary (physical cash separated from card/bank; Asia/Colombo)
CREATE OR REPLACE VIEW public.vw_daily_cash_summary AS
WITH pos_tx AS (
    SELECT
        DATE(created_at AT TIME ZONE 'Asia/Colombo') AS summary_date,
        COALESCE(SUM(amount) FILTER (WHERE transaction_type = 'CASH_SALE'), 0.00) AS pos_cash_sales,
        COALESCE(SUM(amount) FILTER (WHERE transaction_type = 'CARD_SALE'), 0.00) AS pos_card_sales,
        COALESCE(SUM(amount) FILTER (WHERE transaction_type = 'BANK_TRANSFER_SALE'), 0.00) AS pos_bank_sales,
        COALESCE(SUM(ABS(amount)) FILTER (WHERE transaction_type = 'VOID_REFUND' AND payment_mode = 'CASH'), 0.00) AS pos_cash_refunds,
        COALESCE(SUM(ABS(amount)) FILTER (WHERE transaction_type = 'VOID_REFUND' AND payment_mode <> 'CASH'), 0.00) AS pos_non_cash_refunds,
        COALESCE(SUM(ABS(amount)) FILTER (WHERE transaction_type = 'SAFE_DEPOSIT'), 0.00) AS pos_safe_deposits
    FROM public.cash_counter_transactions
    GROUP BY DATE(created_at AT TIME ZONE 'Asia/Colombo')
),
custom_dep AS (
    SELECT
        DATE(payment_date AT TIME ZONE 'Asia/Colombo') AS summary_date,
        COALESCE(SUM(deposit_amount) FILTER (WHERE payment_method = 'CASH'), 0.00) AS custom_cash_collections,
        COALESCE(SUM(deposit_amount) FILTER (WHERE payment_method <> 'CASH'), 0.00) AS custom_non_cash_collections
    FROM public.order_deposits
    WHERE payment_status = 'SUCCEEDED'
      AND retail_invoice_id IS NULL
    GROUP BY DATE(payment_date AT TIME ZONE 'Asia/Colombo')
),
petty AS (
    SELECT
        transaction_date AS summary_date,
        COALESCE(SUM(amount) FILTER (WHERE entry_type = 'CASH_IN'), 0.00) AS petty_cash_in,
        COALESCE(SUM(amount) FILTER (WHERE entry_type = 'CASH_OUT'), 0.00) AS petty_cash_out
    FROM public.petty_cash_ledger
    GROUP BY transaction_date
),
all_dates AS (
    SELECT summary_date FROM pos_tx
    UNION
    SELECT summary_date FROM custom_dep
    UNION
    SELECT summary_date FROM petty
    UNION
    SELECT session_date AS summary_date FROM public.pos_till_sessions
)
SELECT
    d.summary_date,
    COALESCE(pts.opening_float, 0.00) AS till_opening_float,
    COALESCE(pts.expected_cash_amount, 0.00) AS till_expected_cash,
    COALESCE(pts.counted_cash_amount, 0.00) AS till_counted_cash,
    COALESCE(pts.variance_amount, 0.00) AS till_variance,
    COALESCE(pts.session_status, 'NOT_OPENED') AS till_status,
    COALESCE(pt.pos_cash_sales, 0.00) AS pos_cash_sales,
    COALESCE(cd.custom_cash_collections, 0.00) AS custom_cash_collections,
    COALESCE(pc.petty_cash_in, 0.00) AS petty_cash_in,
    (COALESCE(pt.pos_cash_sales, 0.00) + COALESCE(cd.custom_cash_collections, 0.00) + COALESCE(pc.petty_cash_in, 0.00)) AS total_cash_inflows,
    COALESCE(pt.pos_cash_refunds, 0.00) AS pos_cash_refunds,
    COALESCE(pc.petty_cash_out, 0.00) AS petty_cash_out,
    COALESCE(pt.pos_safe_deposits, 0.00) AS pos_safe_deposits,
    (COALESCE(pt.pos_cash_refunds, 0.00) + COALESCE(pc.petty_cash_out, 0.00)) AS total_cash_outflows,
    (COALESCE(pt.pos_cash_sales, 0.00) + COALESCE(cd.custom_cash_collections, 0.00) + COALESCE(pc.petty_cash_in, 0.00)
     - COALESCE(pt.pos_cash_refunds, 0.00) - COALESCE(pc.petty_cash_out, 0.00)) AS net_cash_movement,
    (COALESCE(pt.pos_card_sales, 0.00) + COALESCE(pt.pos_bank_sales, 0.00)
     + COALESCE(cd.custom_non_cash_collections, 0.00) - COALESCE(pt.pos_non_cash_refunds, 0.00)) AS non_cash_collections
FROM all_dates d
LEFT JOIN pos_tx pt ON pt.summary_date = d.summary_date
LEFT JOIN custom_dep cd ON cd.summary_date = d.summary_date
LEFT JOIN petty pc ON pc.summary_date = d.summary_date
LEFT JOIN public.pos_till_sessions pts ON pts.session_date = d.summary_date
ORDER BY d.summary_date DESC;

-- 2C. Monthly Revenue Summary (POS net sales excluding VOIDED/REFUNDED + Custom Order deposits)
CREATE OR REPLACE VIEW public.vw_monthly_revenue_summary AS
WITH pos_inv AS (
    SELECT
        TO_CHAR(invoice_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COUNT(*) FILTER (WHERE invoice_status IN ('PAID', 'PENDING')) AS pos_invoice_count,
        COUNT(*) FILTER (WHERE invoice_status IN ('VOIDED', 'REFUNDED')) AS voided_or_refunded_count,
        COALESCE(SUM(total_amount) FILTER (WHERE invoice_status IN ('PAID', 'PENDING')), 0.00) AS pos_gross_revenue,
        COALESCE(SUM(discount_amount) FILTER (WHERE invoice_status IN ('PAID', 'PENDING')), 0.00) AS pos_discounts_granted
    FROM public.showroom_invoices
    GROUP BY TO_CHAR(invoice_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
),
pos_ref AS (
    SELECT
        TO_CHAR(created_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COALESCE(SUM(ABS(amount)), 0.00) AS pos_refunds_amount
    FROM public.cash_counter_transactions
    WHERE transaction_type = 'VOID_REFUND'
    GROUP BY TO_CHAR(created_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
),
custom_rev AS (
    SELECT
        TO_CHAR(payment_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COUNT(*) FILTER (WHERE retail_invoice_id IS NULL) AS custom_payment_count,
        COALESCE(SUM(deposit_amount) FILTER (WHERE retail_invoice_id IS NULL), 0.00) AS custom_order_revenue,
        COALESCE(SUM(deposit_amount) FILTER (WHERE retail_invoice_id IS NOT NULL), 0.00) AS retail_followup_revenue
    FROM public.order_deposits
    WHERE payment_status = 'SUCCEEDED'
    GROUP BY TO_CHAR(payment_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
),
all_months AS (
    SELECT report_month FROM pos_inv
    UNION
    SELECT report_month FROM pos_ref
    UNION
    SELECT report_month FROM custom_rev
)
SELECT
    m.report_month,
    COALESCE(pi.pos_invoice_count, 0) AS pos_invoice_count,
    COALESCE(pi.voided_or_refunded_count, 0) AS voided_or_refunded_count,
    COALESCE(pi.pos_gross_revenue, 0.00) AS pos_gross_revenue,
    COALESCE(pr.pos_refunds_amount, 0.00) AS pos_refunds_amount,
    (GREATEST(0.00, COALESCE(pi.pos_gross_revenue, 0.00) - COALESCE(pr.pos_refunds_amount, 0.00))
     + COALESCE(cr.retail_followup_revenue, 0.00)) AS pos_net_revenue,
    COALESCE(pi.pos_discounts_granted, 0.00) AS pos_discounts_granted,
    COALESCE(cr.custom_payment_count, 0) AS custom_payment_count,
    COALESCE(cr.custom_order_revenue, 0.00) AS custom_order_revenue,
    (GREATEST(0.00, COALESCE(pi.pos_gross_revenue, 0.00) - COALESCE(pr.pos_refunds_amount, 0.00))
     + COALESCE(cr.retail_followup_revenue, 0.00)
     + COALESCE(cr.custom_order_revenue, 0.00)) AS total_net_revenue
FROM all_months m
LEFT JOIN pos_inv pi ON pi.report_month = m.report_month
LEFT JOIN pos_ref pr ON pr.report_month = m.report_month
LEFT JOIN custom_rev cr ON cr.report_month = m.report_month
ORDER BY m.report_month DESC;

-- 2D. Monthly Expense Summary (Material consumption COGS + Payroll + Petty Cash excluding advances)
CREATE OR REPLACE VIEW public.vw_monthly_expense_summary AS
WITH mat_cogs AS (
    SELECT
        TO_CHAR(issued_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COALESCE(SUM(quantity_issued * unit_cost_at_time), 0.00) AS material_consumption_cogs
    FROM public.raw_material_consumptions
    GROUP BY TO_CHAR(issued_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
),
mat_purch AS (
    SELECT
        TO_CHAR(received_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COALESCE(SUM(quantity_received * unit_cost), 0.00) AS material_purchases_total
    FROM public.raw_material_receipts
    GROUP BY TO_CHAR(received_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
),
payroll AS (
    SELECT
        settlement_period AS report_month,
        COALESCE(SUM(base_salary_paid + total_piecework_earned), 0.00) AS labor_payroll_expense
    FROM public.monthly_payroll_settlements
    GROUP BY settlement_period
),
petty_exp AS (
    SELECT
        TO_CHAR(transaction_date, 'YYYY-MM') AS report_month,
        COALESCE(SUM(amount), 0.00) AS petty_cash_operating_expense
    FROM public.petty_cash_ledger
    WHERE entry_type = 'CASH_OUT'
      AND category <> 'WORKER_ADVANCE'
    GROUP BY TO_CHAR(transaction_date, 'YYYY-MM')
),
all_months AS (
    SELECT report_month FROM mat_cogs
    UNION
    SELECT report_month FROM mat_purch
    UNION
    SELECT report_month FROM payroll
    UNION
    SELECT report_month FROM petty_exp
)
SELECT
    m.report_month,
    COALESCE(mc.material_consumption_cogs, 0.00) AS material_consumption_cogs,
    COALESCE(mp.material_purchases_total, 0.00) AS material_purchases_total,
    COALESCE(pr.labor_payroll_expense, 0.00) AS labor_payroll_expense,
    COALESCE(pe.petty_cash_operating_expense, 0.00) AS petty_cash_operating_expense,
    (COALESCE(mc.material_consumption_cogs, 0.00)
     + COALESCE(pr.labor_payroll_expense, 0.00)
     + COALESCE(pe.petty_cash_operating_expense, 0.00)) AS total_operating_expenses
FROM all_months m
LEFT JOIN mat_cogs mc ON mc.report_month = m.report_month
LEFT JOIN mat_purch mp ON mp.report_month = m.report_month
LEFT JOIN payroll pr ON pr.report_month = m.report_month
LEFT JOIN petty_exp pe ON pe.report_month = m.report_month
ORDER BY m.report_month DESC;

-- 2E. Workshop Progress Summary
CREATE OR REPLACE VIEW public.vw_workshop_progress_summary AS
SELECT
    COUNT(*) AS total_jobs,
    COUNT(*) FILTER (WHERE is_completed IS TRUE) AS completed_jobs,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE) AS pending_jobs,
    COUNT(*) FILTER (
        WHERE is_completed IS NOT TRUE
          AND target_delivery_date IS NOT NULL
          AND target_delivery_date < (CURRENT_TIMESTAMP AT TIME ZONE 'Asia/Colombo')::date
    ) AS delayed_jobs,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE AND current_stage = 'DESIGN_APPROVAL') AS stage_design_approval,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE AND current_stage = 'TIMBER_CUTTING_FRAMEWORK') AS stage_timber_cutting,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE AND current_stage = 'CUSHIONING_UPHOLSTERY') AS stage_cushioning_upholstery,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE AND current_stage = 'SANDING_SPRAY_POLISHING') AS stage_sanding_polishing,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE AND current_stage = 'QUALITY_INSPECTION') AS stage_quality_inspection,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE AND current_stage = 'DELIVERY') AS stage_delivery,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE AND priority = 'URGENT') AS urgent_jobs,
    COUNT(*) FILTER (WHERE is_completed IS NOT TRUE AND priority = 'HIGH') AS high_priority_jobs
FROM public.production_jobs;

-- ============================================================================
-- 3. MATERIALIZED VIEW & REFRESH PROCEDURE
-- ============================================================================

DROP MATERIALIZED VIEW IF EXISTS public.mat_vw_monthly_profit_summary;

CREATE MATERIALIZED VIEW public.mat_vw_monthly_profit_summary AS
SELECT
    COALESCE(r.report_month, e.report_month) AS report_month,
    COALESCE(r.pos_invoice_count, 0) AS pos_invoice_count,
    COALESCE(r.custom_payment_count, 0) AS custom_payment_count,
    COALESCE(r.pos_net_revenue, 0.00) AS pos_net_revenue,
    COALESCE(r.custom_order_revenue, 0.00) AS custom_order_revenue,
    COALESCE(r.total_net_revenue, 0.00) AS total_net_revenue,
    COALESCE(e.material_consumption_cogs, 0.00) AS material_consumption_cogs,
    COALESCE(e.labor_payroll_expense, 0.00) AS labor_payroll_expense,
    COALESCE(e.petty_cash_operating_expense, 0.00) AS petty_cash_operating_expense,
    COALESCE(e.total_operating_expenses, 0.00) AS total_operating_expenses,
    (COALESCE(r.total_net_revenue, 0.00) - COALESCE(e.material_consumption_cogs, 0.00)) AS gross_profit,
    (COALESCE(r.total_net_revenue, 0.00) - COALESCE(e.total_operating_expenses, 0.00)) AS net_profit
FROM public.vw_monthly_revenue_summary r
FULL OUTER JOIN public.vw_monthly_expense_summary e
    ON r.report_month = e.report_month
ORDER BY COALESCE(r.report_month, e.report_month) DESC;

CREATE UNIQUE INDEX IF NOT EXISTS idx_mat_vw_monthly_profit_month
    ON public.mat_vw_monthly_profit_summary (report_month);

CREATE OR REPLACE PROCEDURE public.sp_refresh_analytics_matviews()
LANGUAGE plpgsql
AS $$
BEGIN
    REFRESH MATERIALIZED VIEW CONCURRENTLY public.mat_vw_monthly_profit_summary;
END;
$$;

COMMIT;
