-- ============================================================================
-- Migration 028: Executive Analytics - Financial & Query Corrections
-- Preserves migration 027 and existing indexes untouched.
-- Fixes:
--   1. VOIDED vs REFUNDED POS invoice double-subtraction in vw_monthly_revenue_summary
--   2. Retail installment initial payment (installment_number = 0) double-counting
--      in vw_daily_cash_summary and vw_monthly_revenue_summary
--   3. Retail POS COGS (showroom_invoice_items * finished_furniture.cost_price)
--      in vw_monthly_expense_summary and mat_vw_monthly_profit_summary
-- ============================================================================

BEGIN;

-- 1. Daily Cash Summary: exclude RETAIL_ORDER installment_number = 0 from custom_dep
--    because that initial payment is already recorded in showroom_invoices & cash_counter_transactions.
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
        DATE(d.payment_date AT TIME ZONE 'Asia/Colombo') AS summary_date,
        COALESCE(SUM(d.deposit_amount) FILTER (WHERE d.payment_method = 'CASH'), 0.00) AS custom_cash_collections,
        COALESCE(SUM(d.deposit_amount) FILTER (WHERE d.payment_method <> 'CASH'), 0.00) AS custom_non_cash_collections
    FROM public.order_deposits d
    LEFT JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
    WHERE d.payment_status = 'SUCCEEDED'
      AND d.retail_invoice_id IS NULL
      AND NOT (ia.source_type = 'RETAIL_ORDER' AND COALESCE(d.installment_number, -1) = 0)
    GROUP BY DATE(d.payment_date AT TIME ZONE 'Asia/Colombo')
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

-- 2. Monthly Revenue Summary:
--    - Exclude VOIDED invoices from pos_gross_revenue and retail_followup_revenue.
--    - Include REFUNDED invoices in pos_gross_revenue and subtract VOID_REFUND only for REFUNDED invoices
--      (so VOIDED invoices are never subtracted twice, and partial/2-step full refunds are deducted once).
--    - Exclude RETAIL_ORDER installment_number = 0 from custom_order_revenue.
CREATE OR REPLACE VIEW public.vw_monthly_revenue_summary AS
WITH pos_inv AS (
    SELECT
        TO_CHAR(invoice_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COUNT(*) FILTER (WHERE invoice_status IN ('PAID', 'PENDING', 'REFUNDED')) AS pos_invoice_count,
        COUNT(*) FILTER (WHERE invoice_status IN ('VOIDED', 'REFUNDED')) AS voided_or_refunded_count,
        COALESCE(SUM(total_amount) FILTER (WHERE invoice_status IN ('PAID', 'PENDING', 'REFUNDED')), 0.00) AS pos_gross_revenue,
        COALESCE(SUM(discount_amount) FILTER (WHERE invoice_status IN ('PAID', 'PENDING', 'REFUNDED')), 0.00) AS pos_discounts_granted
    FROM public.showroom_invoices
    GROUP BY TO_CHAR(invoice_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
),
pos_ref AS (
    SELECT
        TO_CHAR(cct.created_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COALESCE(SUM(ABS(cct.amount)), 0.00) AS pos_refunds_amount
    FROM public.cash_counter_transactions cct
    JOIN public.showroom_invoices si ON si.invoice_id = cct.invoice_id
    WHERE cct.transaction_type = 'VOID_REFUND'
      AND si.invoice_status = 'REFUNDED'
    GROUP BY TO_CHAR(cct.created_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
),
custom_rev AS (
    SELECT
        TO_CHAR(d.payment_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COUNT(*) FILTER (
            WHERE d.retail_invoice_id IS NULL
              AND NOT (ia.source_type = 'RETAIL_ORDER' AND COALESCE(d.installment_number, -1) = 0)
        ) AS custom_payment_count,
        COALESCE(SUM(d.deposit_amount) FILTER (
            WHERE d.retail_invoice_id IS NULL
              AND NOT (ia.source_type = 'RETAIL_ORDER' AND COALESCE(d.installment_number, -1) = 0)
        ), 0.00) AS custom_order_revenue,
        COALESCE(SUM(d.deposit_amount) FILTER (
            WHERE d.retail_invoice_id IS NOT NULL
              AND COALESCE(si.invoice_status, 'PAID') <> 'VOIDED'
        ), 0.00) AS retail_followup_revenue
    FROM public.order_deposits d
    LEFT JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
    LEFT JOIN public.showroom_invoices si ON si.invoice_id = d.retail_invoice_id
    WHERE d.payment_status = 'SUCCEEDED'
    GROUP BY TO_CHAR(d.payment_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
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

-- 3. Monthly Expense Summary:
--    Add retail_cogs using non-refunded showroom_invoice_items * COALESCE(finished_furniture.cost_price, 0).
--    (Limitation: showroom_invoice_items has no historical unit-cost snapshot, so current cost_price is used.)
--    Note: DROP + CREATE is required because a new column (retail_cogs) is added.
DROP MATERIALIZED VIEW IF EXISTS public.mat_vw_monthly_profit_summary;
DROP VIEW IF EXISTS public.vw_monthly_expense_summary;

CREATE VIEW public.vw_monthly_expense_summary AS
WITH mat_cogs AS (
    SELECT
        TO_CHAR(issued_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COALESCE(SUM(quantity_issued * unit_cost_at_time), 0.00) AS material_consumption_cogs
    FROM public.raw_material_consumptions
    GROUP BY TO_CHAR(issued_at AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
),
retail_cogs AS (
    SELECT
        TO_CHAR(si.invoice_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM') AS report_month,
        COALESCE(SUM(sii.quantity * COALESCE(ff.cost_price, 0.00)), 0.00) AS retail_cogs
    FROM public.showroom_invoice_items sii
    JOIN public.showroom_invoices si ON si.invoice_id = sii.invoice_id
    JOIN public.finished_furniture ff ON ff.product_id = sii.product_id
    WHERE si.invoice_status IN ('PAID', 'PENDING', 'REFUNDED')
      AND COALESCE(sii.is_refunded, FALSE) = FALSE
    GROUP BY TO_CHAR(si.invoice_date AT TIME ZONE 'Asia/Colombo', 'YYYY-MM')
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
    SELECT report_month FROM retail_cogs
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
    COALESCE(rc.retail_cogs, 0.00) AS retail_cogs,
    COALESCE(mp.material_purchases_total, 0.00) AS material_purchases_total,
    COALESCE(pr.labor_payroll_expense, 0.00) AS labor_payroll_expense,
    COALESCE(pe.petty_cash_operating_expense, 0.00) AS petty_cash_operating_expense,
    (COALESCE(mc.material_consumption_cogs, 0.00)
     + COALESCE(rc.retail_cogs, 0.00)
     + COALESCE(pr.labor_payroll_expense, 0.00)
     + COALESCE(pe.petty_cash_operating_expense, 0.00)) AS total_operating_expenses
FROM all_months m
LEFT JOIN mat_cogs mc ON mc.report_month = m.report_month
LEFT JOIN retail_cogs rc ON rc.report_month = m.report_month
LEFT JOIN mat_purch mp ON mp.report_month = m.report_month
LEFT JOIN payroll pr ON pr.report_month = m.report_month
LEFT JOIN petty_exp pe ON pe.report_month = m.report_month
ORDER BY m.report_month DESC;

-- 4. Recreate mat_vw_monthly_profit_summary including retail_cogs
CREATE MATERIALIZED VIEW public.mat_vw_monthly_profit_summary AS
SELECT
    COALESCE(r.report_month, e.report_month) AS report_month,
    COALESCE(r.pos_invoice_count, 0) AS pos_invoice_count,
    COALESCE(r.custom_payment_count, 0) AS custom_payment_count,
    COALESCE(r.pos_net_revenue, 0.00) AS pos_net_revenue,
    COALESCE(r.custom_order_revenue, 0.00) AS custom_order_revenue,
    COALESCE(r.total_net_revenue, 0.00) AS total_net_revenue,
    COALESCE(e.material_consumption_cogs, 0.00) AS material_consumption_cogs,
    COALESCE(e.retail_cogs, 0.00) AS retail_cogs,
    COALESCE(e.labor_payroll_expense, 0.00) AS labor_payroll_expense,
    COALESCE(e.petty_cash_operating_expense, 0.00) AS petty_cash_operating_expense,
    COALESCE(e.total_operating_expenses, 0.00) AS total_operating_expenses,
    (COALESCE(r.total_net_revenue, 0.00)
     - COALESCE(e.material_consumption_cogs, 0.00)
     - COALESCE(e.retail_cogs, 0.00)) AS gross_profit,
    (COALESCE(r.total_net_revenue, 0.00) - COALESCE(e.total_operating_expenses, 0.00)) AS net_profit
FROM public.vw_monthly_revenue_summary r
FULL OUTER JOIN public.vw_monthly_expense_summary e
    ON r.report_month = e.report_month
ORDER BY COALESCE(r.report_month, e.report_month) DESC;

CREATE UNIQUE INDEX IF NOT EXISTS idx_mat_vw_monthly_profit_month
    ON public.mat_vw_monthly_profit_summary (report_month);

COMMIT;
