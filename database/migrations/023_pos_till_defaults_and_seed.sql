-- ============================================================================
-- Migration 023: Member 1 (Yohan Methusael E J - 36999)
-- Module: Showroom POS & Counter Billing
-- Aligns pos_till_sessions opening-float column defaults (Rs. 25,000.00 = 5 x Rs. 5,000)
-- and seeds 3 initial PostgreSQL showroom invoices when showroom_invoices is empty,
-- keeping historical migration 010 intact.
-- ============================================================================

BEGIN;

ALTER TABLE public.pos_till_sessions
    ALTER COLUMN notes_5000_count SET DEFAULT 5,
    ALTER COLUMN notes_1000_count SET DEFAULT 0,
    ALTER COLUMN notes_500_count SET DEFAULT 0,
    ALTER COLUMN notes_100_count SET DEFAULT 0,
    ALTER COLUMN coins_50_count SET DEFAULT 0,
    ALTER COLUMN counted_cash_amount SET DEFAULT 25000.00,
    ALTER COLUMN expected_cash_amount SET DEFAULT 25000.00;

-- Seed initial PostgreSQL showroom invoices & cash counter ledger (only when showroom_invoices is empty)
DO $$
DECLARE
    v_p1 INT; v_sku1 VARCHAR(30); v_name1 VARCHAR(120); v_price1 DECIMAL(12,2);
    v_p2 INT; v_sku2 VARCHAR(30); v_name2 VARCHAR(120); v_price2 DECIMAL(12,2);
    v_p3 INT; v_sku3 VARCHAR(30); v_name3 VARCHAR(120); v_price3 DECIMAL(12,2);
    v_c1 INT; v_c2 INT; v_c3 INT;
    v_inv1 INT; v_inv2 INT; v_inv3 INT;
    v_disc2 DECIMAL(12,2); v_tot2 DECIMAL(12,2);
    v_cash_received1 DECIMAL(12,2);
BEGIN
    IF NOT EXISTS (SELECT 1 FROM public.showroom_invoices)
       AND EXISTS (SELECT 1 FROM public.finished_furniture) THEN

        SELECT product_id, sku_code, item_name, retail_price
          INTO v_p1, v_sku1, v_name1, v_price1
          FROM public.finished_furniture
         ORDER BY CASE WHEN sku_code = 'FF-OFF-009' THEN 0 ELSE 1 END, product_id
         LIMIT 1;

        SELECT product_id, sku_code, item_name, retail_price
          INTO v_p2, v_sku2, v_name2, v_price2
          FROM public.finished_furniture
         ORDER BY CASE WHEN sku_code = 'FF-BED-004' THEN 0 ELSE 1 END, product_id DESC
         LIMIT 1;

        SELECT product_id, sku_code, item_name, retail_price
          INTO v_p3, v_sku3, v_name3, v_price3
          FROM public.finished_furniture
         ORDER BY CASE WHEN sku_code = 'FF-LIV-001' THEN 0 ELSE 1 END, product_id
         LIMIT 1;

        SELECT customer_id INTO v_c1 FROM public.customers WHERE phone_number = '077 842 1190' LIMIT 1;
        SELECT customer_id INTO v_c2 FROM public.customers WHERE phone_number = '071 553 9082' LIMIT 1;
        SELECT customer_id INTO v_c3 FROM public.customers WHERE phone_number = '011 284 7720' LIMIT 1;

        -- Replenish 1 unit per seeded sale so trg_pos_stock_deduct records POS_SALE while preserving net showroom stock
        UPDATE public.finished_furniture SET current_stock = current_stock + 1 WHERE product_id = v_p1;
        UPDATE public.finished_furniture SET current_stock = current_stock + 1 WHERE product_id = v_p2;
        UPDATE public.finished_furniture SET current_stock = current_stock + 1 WHERE product_id = v_p3;

        v_cash_received1 := CEIL(v_price1 / 5000.0) * 5000.0;
        INSERT INTO public.showroom_invoices (
            invoice_number, customer_id, subtotal_amount, discount_code, discount_percent, discount_amount,
            total_amount, payment_mode, cash_received, change_due, payment_reference,
            invoice_status, is_custom_order_deposit, till_number, billed_by_name, invoice_date
        ) VALUES (
            'INV-2026-0481', v_c1, v_price1, NULL, 0.00, 0.00,
            v_price1, 'CASH', v_cash_received1, v_cash_received1 - v_price1, 'CASH-TILL01-0481',
            'PAID', FALSE, 'Till #01', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '2 hours'
        ) RETURNING invoice_id INTO v_inv1;

        INSERT INTO public.showroom_invoice_items (invoice_id, product_id, quantity, unit_price, sku_code_snapshot, item_name_snapshot)
        VALUES (v_inv1, v_p1, 1, v_price1, v_sku1, v_name1);

        INSERT INTO public.cash_counter_transactions (
            invoice_id, till_number, transaction_type, payment_mode, amount, cash_received, change_due, reference_code, recorded_by_name, created_at
        ) VALUES (
            v_inv1, 'Till #01', 'CASH_SALE', 'CASH', v_price1, v_cash_received1, v_cash_received1 - v_price1, 'CASH-TILL01-0481', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '2 hours'
        );

        v_disc2 := ROUND(v_price2 * 0.05, 2);
        v_tot2 := v_price2 - v_disc2;
        INSERT INTO public.showroom_invoices (
            invoice_number, customer_id, subtotal_amount, discount_code, discount_percent, discount_amount,
            total_amount, payment_mode, cash_received, change_due, payment_reference,
            invoice_status, is_custom_order_deposit, till_number, billed_by_name, invoice_date
        ) VALUES (
            'INV-2026-0482', v_c2, v_price2, 'LOYAL5', 5.00, v_disc2,
            v_tot2, 'CARD', 0.00, 0.00, 'VISA-4821',
            'PAID', FALSE, 'Till #01', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '75 minutes'
        ) RETURNING invoice_id INTO v_inv2;

        INSERT INTO public.showroom_invoice_items (invoice_id, product_id, quantity, unit_price, sku_code_snapshot, item_name_snapshot)
        VALUES (v_inv2, v_p2, 1, v_price2, v_sku2, v_name2);

        INSERT INTO public.cash_counter_transactions (
            invoice_id, till_number, transaction_type, payment_mode, amount, cash_received, change_due, reference_code, recorded_by_name, created_at
        ) VALUES (
            v_inv2, 'Till #01', 'CARD_SALE', 'CARD', v_tot2, 0.00, 0.00, 'VISA-4821', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '75 minutes'
        );

        INSERT INTO public.showroom_invoices (
            invoice_number, customer_id, subtotal_amount, discount_code, discount_percent, discount_amount,
            total_amount, payment_mode, cash_received, change_due, payment_reference,
            invoice_status, is_custom_order_deposit, till_number, billed_by_name, invoice_date
        ) VALUES (
            'INV-2026-0483', v_c3, v_price3, NULL, 0.00, 0.00,
            v_price3, 'BANK_TRANSFER', 0.00, 0.00, 'BOC-SLIP-99214',
            'PAID', FALSE, 'Till #01', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '25 minutes'
        ) RETURNING invoice_id INTO v_inv3;

        INSERT INTO public.showroom_invoice_items (invoice_id, product_id, quantity, unit_price, sku_code_snapshot, item_name_snapshot)
        VALUES (v_inv3, v_p3, 1, v_price3, v_sku3, v_name3);

        INSERT INTO public.cash_counter_transactions (
            invoice_id, till_number, transaction_type, payment_mode, amount, cash_received, change_due, reference_code, recorded_by_name, created_at
        ) VALUES (
            v_inv3, 'Till #01', 'BANK_TRANSFER_SALE', 'BANK_TRANSFER', v_price3, 0.00, 0.00, 'BOC-SLIP-99214', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '25 minutes'
        );
    END IF;
END $$;

COMMIT;
