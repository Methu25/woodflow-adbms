-- ============================================================================
-- Migration 028: Member 1 (Yohan Methusael E J - 36999)
-- Module: Showroom POS & Counter Billing
-- Adds composite and targeted B-tree indexes supporting fast Invoice History
-- sorting/filtering, line-item batch loading, and partial-refund till lookups.
-- Strictly additive & idempotent; never modifies migrations 001-027.
-- ============================================================================

BEGIN;

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_date_id_desc
    ON public.showroom_invoices (invoice_date DESC, invoice_id DESC);

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_mode_date_desc
    ON public.showroom_invoices (payment_mode, invoice_date DESC, invoice_id DESC);

CREATE INDEX IF NOT EXISTS idx_showroom_invoice_items_invoice_id
    ON public.showroom_invoice_items (invoice_id);

CREATE INDEX IF NOT EXISTS idx_cash_counter_tx_invoice_void
    ON public.cash_counter_transactions (invoice_id)
    WHERE transaction_type = 'VOID_REFUND';

COMMIT;
