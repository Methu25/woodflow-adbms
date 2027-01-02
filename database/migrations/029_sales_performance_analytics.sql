-- ============================================================================
-- Migration 029: Executive Analytics Phase 2 - Sales Performance Analytics
-- Built on 028 without modifying Phase 1 objects or operational schemas.
-- Adds:
--   1. Targeted partial/composite indexes for sales item & counter tx queries
--   2. Read-only views:
--      - vw_sales_product_performance
--      - vw_sales_category_performance
--      - vw_sales_payment_method_summary
--      - vw_sales_daily_trends
-- ============================================================================

BEGIN;

-- ============================================================================
-- 1. TARGETED INDEXES
-- ============================================================================

CREATE INDEX IF NOT EXISTS idx_showroom_invoice_items_active_prod
    ON public.showroom_invoice_items (invoice_id, product_id)
    WHERE is_refunded = FALSE;

CREATE INDEX IF NOT EXISTS idx_cash_counter_tx_type_created
    ON public.cash_counter_transactions (transaction_type, created_at);

-- ============================================================================
-- 2. SALES PERFORMANCE VIEWS (READ-ONLY)
-- ============================================================================

-- 2A. Product Performance:
--     - Excludes VOIDED invoices and refunded line items (is_refunded = TRUE).
--     - Allocates invoice-level discount_amount proportionally across all invoice lines
--       and assigns any 1-2 cent rounding residual to the largest/last item_id so
--       non-refunded items reconcile exactly with discounted invoice net value.
CREATE OR REPLACE VIEW public.vw_sales_product_performance AS
WITH inv_lines AS (
    SELECT
        DATE(si.invoice_date AT TIME ZONE 'Asia/Colombo') AS sale_date,
        si.invoice_id,
        sii.item_id,
        sii.product_id,
        sii.quantity,
        sii.subtotal AS gross_line_amount,
        sii.is_refunded,
        COALESCE(
            NULLIF(si.subtotal_amount, 0),
            NULLIF(SUM(sii.subtotal) OVER (PARTITION BY si.invoice_id), 0),
            si.total_amount
        ) AS inv_gross,
        COALESCE(si.discount_amount, 0.00) AS inv_discount,
        ROW_NUMBER() OVER (
            PARTITION BY si.invoice_id
            ORDER BY sii.subtotal DESC, sii.item_id DESC
        ) AS rn
    FROM public.showroom_invoice_items sii
    JOIN public.showroom_invoices si ON si.invoice_id = sii.invoice_id
    WHERE si.invoice_status IN ('PAID', 'PENDING', 'REFUNDED')
),
item_alloc AS (
    SELECT
        sale_date,
        invoice_id,
        item_id,
        product_id,
        quantity,
        gross_line_amount,
        is_refunded,
        GREATEST(0.00, inv_gross - inv_discount) AS inv_net,
        ROUND(
            gross_line_amount * (
                GREATEST(0.00, inv_gross - inv_discount) / NULLIF(inv_gross, 0)
            ),
            2
        ) AS base_net,
        rn
    FROM inv_lines
),
item_reconciled AS (
    SELECT
        sale_date,
        invoice_id,
        product_id,
        quantity,
        gross_line_amount,
        is_refunded,
        CASE
            WHEN rn = 1 THEN base_net + (inv_net - SUM(base_net) OVER (PARTITION BY invoice_id))
            ELSE base_net
        END AS net_line_amount
    FROM item_alloc
)
SELECT
    ir.sale_date,
    ir.product_id,
    ff.sku_code,
    ff.item_name,
    ff.category,
    SUM(ir.quantity)::BIGINT AS units_sold,
    COALESCE(SUM(ir.gross_line_amount), 0.00) AS gross_revenue,
    COALESCE(SUM(ir.gross_line_amount - ir.net_line_amount), 0.00) AS discount_allocated,
    COALESCE(SUM(ir.net_line_amount), 0.00) AS net_revenue,
    COUNT(DISTINCT ir.invoice_id)::BIGINT AS invoice_count
FROM item_reconciled ir
JOIN public.finished_furniture ff ON ff.product_id = ir.product_id
WHERE ir.is_refunded = FALSE
GROUP BY ir.sale_date, ir.product_id, ff.sku_code, ff.item_name, ff.category;

-- 2B. Category Performance
CREATE OR REPLACE VIEW public.vw_sales_category_performance AS
SELECT
    sale_date,
    category,
    SUM(units_sold)::BIGINT AS units_sold,
    COALESCE(SUM(gross_revenue), 0.00) AS gross_revenue,
    COALESCE(SUM(discount_allocated), 0.00) AS discount_allocated,
    COALESCE(SUM(net_revenue), 0.00) AS net_revenue,
    SUM(invoice_count)::BIGINT AS invoice_count
FROM public.vw_sales_product_performance
GROUP BY sale_date, category;

-- 2C. Retail Payment Method Summary:
--     - Combines cash_counter_transactions (initial POS + RETAIL_BALANCE_PAYMENT + VOID_REFUND)
--       with RETAIL_ORDER installment payments (installment_number >= 1) in order_deposits.
--     - Excludes RETAIL_ORDER installment_number = 0, retail_invoice_id follow-ups (already in
--       cash_counter_transactions), and all CUSTOM_ORDER deposits.
CREATE OR REPLACE VIEW public.vw_sales_payment_method_summary AS
WITH retail_tx AS (
    SELECT
        DATE(cct.created_at AT TIME ZONE 'Asia/Colombo') AS payment_date,
        cct.payment_mode AS payment_method,
        CASE WHEN cct.transaction_type <> 'VOID_REFUND' THEN cct.amount ELSE 0.00 END AS gross_amt,
        CASE WHEN cct.transaction_type = 'VOID_REFUND' THEN ABS(cct.amount) ELSE 0.00 END AS refund_amt
    FROM public.cash_counter_transactions cct
    WHERE cct.transaction_type IN (
        'CASH_SALE', 'CARD_SALE', 'BANK_TRANSFER_SALE', 'RETAIL_BALANCE_PAYMENT', 'VOID_REFUND'
    )
    UNION ALL
    SELECT
        DATE(d.payment_date AT TIME ZONE 'Asia/Colombo') AS payment_date,
        d.payment_method,
        d.deposit_amount AS gross_amt,
        0.00 AS refund_amt
    FROM public.order_deposits d
    JOIN public.installment_agreements ia ON ia.agreement_id = d.agreement_id
    WHERE d.payment_status = 'SUCCEEDED'
      AND ia.source_type = 'RETAIL_ORDER'
      AND COALESCE(d.installment_number, 0) >= 1
)
SELECT
    payment_date,
    payment_method,
    COALESCE(SUM(gross_amt), 0.00) AS gross_collected,
    COALESCE(SUM(refund_amt), 0.00) AS refunds_amount,
    COALESCE(SUM(gross_amt - refund_amt), 0.00) AS net_collected,
    COUNT(*)::BIGINT AS transaction_count
FROM retail_tx
GROUP BY payment_date, payment_method
ORDER BY payment_date DESC, payment_method;

-- 2D. Daily Retail Sales Trends (separates net_retail_sales from cash_collected_total)
CREATE OR REPLACE VIEW public.vw_sales_daily_trends AS
WITH inv_counts AS (
    SELECT
        DATE(si.invoice_date AT TIME ZONE 'Asia/Colombo') AS sale_date,
        COUNT(*) FILTER (
            WHERE si.invoice_status IN ('PAID', 'PENDING')
               OR (si.invoice_status = 'REFUNDED' AND EXISTS (
                   SELECT 1 FROM public.showroom_invoice_items sii
                   WHERE sii.invoice_id = si.invoice_id AND sii.is_refunded = FALSE
               ))
        ) AS valid_invoice_count,
        COUNT(*) FILTER (WHERE si.invoice_status = 'REFUNDED') AS refunded_invoice_count,
        COUNT(*) FILTER (WHERE si.invoice_status = 'VOIDED') AS voided_invoice_count
    FROM public.showroom_invoices si
    GROUP BY DATE(si.invoice_date AT TIME ZONE 'Asia/Colombo')
),
prod_daily AS (
    SELECT
        sale_date,
        SUM(units_sold)::BIGINT AS units_sold,
        COALESCE(SUM(gross_revenue), 0.00) AS gross_sales,
        COALESCE(SUM(discount_allocated), 0.00) AS discounts_granted,
        COALESCE(SUM(net_revenue), 0.00) AS net_retail_sales
    FROM public.vw_sales_product_performance
    GROUP BY sale_date
),
cash_daily AS (
    SELECT
        payment_date AS sale_date,
        COALESCE(SUM(net_collected), 0.00) AS cash_collected_total
    FROM public.vw_sales_payment_method_summary
    GROUP BY payment_date
),
all_dates AS (
    SELECT sale_date FROM inv_counts
    UNION
    SELECT sale_date FROM cash_daily
)
SELECT
    d.sale_date,
    COALESCE(ic.valid_invoice_count, 0)::BIGINT AS valid_invoice_count,
    COALESCE(ic.refunded_invoice_count, 0)::BIGINT AS refunded_invoice_count,
    COALESCE(ic.voided_invoice_count, 0)::BIGINT AS voided_invoice_count,
    COALESCE(pd.units_sold, 0)::BIGINT AS units_sold,
    COALESCE(pd.gross_sales, 0.00) AS gross_sales,
    COALESCE(pd.discounts_granted, 0.00) AS discounts_granted,
    COALESCE(pd.net_retail_sales, 0.00) AS net_retail_sales,
    COALESCE(cd.cash_collected_total, 0.00) AS cash_collected_total
FROM all_dates d
LEFT JOIN inv_counts ic ON ic.sale_date = d.sale_date
LEFT JOIN prod_daily pd ON pd.sale_date = d.sale_date
LEFT JOIN cash_daily cd ON cd.sale_date = d.sale_date
ORDER BY d.sale_date DESC;

COMMIT;
