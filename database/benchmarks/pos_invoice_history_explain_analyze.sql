-- ============================================================================
-- Non-Destructive Rolled-Back EXPLAIN ANALYZE Benchmark
-- Member 1 (Yohan Methusael E J - 36999): Showroom POS Invoice History
-- Seeds 2,500 synthetic showroom_invoices + line items inside a transaction,
-- compares BEFORE (Seq Scan + Sort) vs AFTER (Migration 028 indexes), and ROLLS BACK.
-- Zero synthetic data persists in woodflow_db.
-- ============================================================================

BEGIN;

-- Disable audit/notify/stock triggers strictly within this rolled-back transaction
-- so synthetic load measures pure Invoice History SELECT performance.
ALTER TABLE public.showroom_invoices DISABLE TRIGGER trg_showroom_invoices_audit;
ALTER TABLE public.showroom_invoices DISABLE TRIGGER trg_showroom_invoices_owner_notify;
ALTER TABLE public.showroom_invoice_items DISABLE TRIGGER trg_pos_stock_deduct;

DO $$
DECLARE
    v_cust_id INT;
    v_prod_id INT;
BEGIN
    SELECT customer_id INTO v_cust_id FROM public.customers ORDER BY customer_id LIMIT 1;
    SELECT product_id INTO v_prod_id FROM public.finished_furniture ORDER BY product_id LIMIT 1;

    WITH inserted AS (
        INSERT INTO public.showroom_invoices (
            invoice_number, customer_id, subtotal_amount, discount_percent, discount_amount,
            total_amount, payment_mode, invoice_status, payment_plan, till_number, billed_by_name, invoice_date
        )
        SELECT
            'BENCH-2026-' || LPAD(gs::TEXT, 5, '0'),
            v_cust_id,
            125000.00,
            0.00,
            0.00,
            125000.00,
            CASE (gs % 3) WHEN 0 THEN 'CASH' WHEN 1 THEN 'CARD' ELSE 'BANK_TRANSFER' END,
            CASE WHEN gs % 25 = 0 THEN 'VOIDED' ELSE 'PAID' END,
            'FULL',
            'Till #01',
            'Benchmark Cashier',
            CURRENT_TIMESTAMP - (gs || ' minutes')::INTERVAL
        FROM generate_series(1, 2500) gs
        RETURNING invoice_id
    )
    INSERT INTO public.showroom_invoice_items (invoice_id, product_id, quantity, unit_price, sku_code_snapshot, item_name_snapshot)
    SELECT invoice_id, v_prod_id, 1, 125000.00, 'BENCH-SKU', 'Benchmark Furniture Item'
    FROM inserted;
END $$;

ANALYZE public.showroom_invoices;
ANALYZE public.showroom_invoice_items;

\echo '=== BEFORE: DROP INDEXES (Sequential Scan Baseline) ==='
DROP INDEX IF EXISTS public.idx_showroom_invoices_date_id_desc;
DROP INDEX IF EXISTS public.idx_showroom_invoices_mode_date_desc;
DROP INDEX IF EXISTS public.idx_showroom_invoice_items_invoice_id;

\echo '--- Q1 BEFORE: Recent 100 Invoices (no filter) ---'
EXPLAIN (ANALYZE, BUFFERS)
SELECT si.invoice_id, si.invoice_number, si.total_amount, si.payment_mode, si.invoice_status, si.invoice_date,
       COALESCE(c.full_name, 'Walk-in Customer') AS customer_name
FROM public.showroom_invoices si
LEFT JOIN public.customers c ON c.customer_id = si.customer_id
ORDER BY si.invoice_date DESC, si.invoice_id DESC
LIMIT 100;

\echo '--- Q2 BEFORE: Recent 100 CASH Invoices ---'
EXPLAIN (ANALYZE, BUFFERS)
SELECT si.invoice_id, si.invoice_number, si.total_amount, si.payment_mode, si.invoice_status, si.invoice_date,
       COALESCE(c.full_name, 'Walk-in Customer') AS customer_name
FROM public.showroom_invoices si
LEFT JOIN public.customers c ON c.customer_id = si.customer_id
WHERE si.payment_mode = 'CASH'
ORDER BY si.invoice_date DESC, si.invoice_id DESC
LIMIT 100;

\echo '--- Q3 BEFORE: Line-Item Batch Load (100 invoices) ---'
EXPLAIN (ANALYZE, BUFFERS)
SELECT sii.item_id, sii.invoice_id, sii.product_id, sii.quantity, sii.unit_price, sii.subtotal
FROM public.showroom_invoice_items sii
WHERE sii.invoice_id = ANY (ARRAY(
    SELECT invoice_id FROM public.showroom_invoices ORDER BY invoice_date DESC, invoice_id DESC LIMIT 100
));

\echo '=== AFTER: CREATE MIGRATION 028 INDEXES ==='
CREATE INDEX idx_showroom_invoices_date_id_desc
    ON public.showroom_invoices (invoice_date DESC, invoice_id DESC);
CREATE INDEX idx_showroom_invoices_mode_date_desc
    ON public.showroom_invoices (payment_mode, invoice_date DESC, invoice_id DESC);
CREATE INDEX idx_showroom_invoice_items_invoice_id
    ON public.showroom_invoice_items (invoice_id);

ANALYZE public.showroom_invoices;
ANALYZE public.showroom_invoice_items;

\echo '--- Q1 AFTER: Recent 100 Invoices (no filter) ---'
EXPLAIN (ANALYZE, BUFFERS)
SELECT si.invoice_id, si.invoice_number, si.total_amount, si.payment_mode, si.invoice_status, si.invoice_date,
       COALESCE(c.full_name, 'Walk-in Customer') AS customer_name
FROM public.showroom_invoices si
LEFT JOIN public.customers c ON c.customer_id = si.customer_id
ORDER BY si.invoice_date DESC, si.invoice_id DESC
LIMIT 100;

\echo '--- Q2 AFTER: Recent 100 CASH Invoices ---'
EXPLAIN (ANALYZE, BUFFERS)
SELECT si.invoice_id, si.invoice_number, si.total_amount, si.payment_mode, si.invoice_status, si.invoice_date,
       COALESCE(c.full_name, 'Walk-in Customer') AS customer_name
FROM public.showroom_invoices si
LEFT JOIN public.customers c ON c.customer_id = si.customer_id
WHERE si.payment_mode = 'CASH'
ORDER BY si.invoice_date DESC, si.invoice_id DESC
LIMIT 100;

\echo '--- Q3 AFTER: Line-Item Batch Load (100 invoices) ---'
EXPLAIN (ANALYZE, BUFFERS)
SELECT sii.item_id, sii.invoice_id, sii.product_id, sii.quantity, sii.unit_price, sii.subtotal
FROM public.showroom_invoice_items sii
WHERE sii.invoice_id = ANY (ARRAY(
    SELECT invoice_id FROM public.showroom_invoices ORDER BY invoice_date DESC, invoice_id DESC LIMIT 100
));

ROLLBACK;
