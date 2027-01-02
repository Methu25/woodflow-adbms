-- ============================================================================
-- Migration 019: Order & Production Tracking (Member 3)
-- Additive migration. Preserves existing tables, data, and migrations 001-018.
-- ============================================================================
BEGIN;

CREATE TABLE IF NOT EXISTS public.order_tracking (
    tracking_id SERIAL PRIMARY KEY,
    order_code VARCHAR(30) UNIQUE NOT NULL,
    order_type VARCHAR(20) NOT NULL CHECK (order_type IN ('CUSTOM', 'NON_CUSTOM')),
    custom_order_id INT UNIQUE REFERENCES public.custom_orders(order_id) ON DELETE SET NULL,
    invoice_id INT UNIQUE REFERENCES public.showroom_invoices(invoice_id) ON DELETE SET NULL,
    production_job_id INT UNIQUE REFERENCES public.production_jobs(job_id) ON DELETE SET NULL,
    customer_name VARCHAR(120) NOT NULL,
    delivery_address TEXT NOT NULL DEFAULT '',
    item_summary VARCHAR(200) NOT NULL,
    quantity INT NOT NULL DEFAULT 1 CHECK (quantity > 0),
    order_date TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    current_stage VARCHAR(40) NOT NULL,
    current_location VARCHAR(30) NOT NULL DEFAULT 'WORKSHOP'
        CHECK (current_location IN ('SUPPLIER', 'WORKSHOP', 'SHOWROOM', 'IN_TRANSIT', 'DELIVERED')),
    is_company_supplied BOOLEAN NOT NULL DEFAULT FALSE,
    agreed_price DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (agreed_price >= 0),
    advance_paid DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (advance_paid >= 0),
    total_paid DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (total_paid >= 0),
    cancelled_at TIMESTAMP WITH TIME ZONE,
    cancelled_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    cancellation_reason TEXT,
    refund_amount DECIMAL(12,2) CHECK (refund_amount IS NULL OR refund_amount >= 0),
    deduction_amount DECIMAL(12,2) CHECK (deduction_amount IS NULL OR deduction_amount >= 0),
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    CONSTRAINT order_tracking_stage_by_type_check CHECK (
        (order_type = 'CUSTOM' AND current_stage IN (
            'AWAITING_RAW_FURNITURE',
            'CARPENTRY',
            'SPRAY_FINISHING',
            'READY_FOR_DELIVERY',
            'DELIVERED',
            'CANCELLED'
        )) OR
        (order_type = 'NON_CUSTOM' AND current_stage IN (
            'AWAITING_STOCK_CHECK',
            'AWAITING_COMPANY_SUPPLY',
            'RECEIVED_AT_SHOWROOM',
            'READY_FOR_DELIVERY',
            'DELIVERED',
            'CANCELLED'
        ))
    )
);

CREATE INDEX IF NOT EXISTS idx_order_tracking_type_stage
    ON public.order_tracking(order_type, current_stage);
CREATE INDEX IF NOT EXISTS idx_order_tracking_order_date
    ON public.order_tracking(order_date DESC);

CREATE TABLE IF NOT EXISTS public.order_tracking_history (
    history_id BIGSERIAL PRIMARY KEY,
    tracking_id INT NOT NULL REFERENCES public.order_tracking(tracking_id) ON DELETE CASCADE,
    event_type VARCHAR(30) NOT NULL DEFAULT 'STAGE_UPDATE'
        CHECK (event_type IN ('CREATED', 'STAGE_UPDATE', 'ORDER_EDITED', 'PAYMENT_UPDATED', 'CANCELLED')),
    from_stage VARCHAR(40),
    to_stage VARCHAR(40) NOT NULL,
    location VARCHAR(30) NOT NULL,
    note TEXT,
    changed_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    changed_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_order_tracking_history_tracking
    ON public.order_tracking_history(tracking_id, changed_at DESC, history_id DESC);

-- Auto-intake & payment sync for Custom Orders (Member 2 -> Member 3)
-- Creates one tracking record when >= 1/3 advance is paid; later installments update balance only.
CREATE OR REPLACE FUNCTION public.fn_trg_sync_custom_order_tracking()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_customer_name VARCHAR(120);
    v_delivery_address TEXT;
    v_job_id INT;
    v_existing_id INT;
BEGIN
    IF NEW.deposit_paid < NEW.min_deposit_required OR NEW.order_status = 'DEPOSIT_PENDING' THEN
        RETURN NEW;
    END IF;

    SELECT tracking_id INTO v_existing_id
    FROM public.order_tracking
    WHERE custom_order_id = NEW.order_id;

    IF v_existing_id IS NOT NULL THEN
        UPDATE public.order_tracking
        SET agreed_price = NEW.agreed_price,
            total_paid = GREATEST(total_paid, NEW.deposit_paid),
            updated_at = CURRENT_TIMESTAMP
        WHERE tracking_id = v_existing_id;
        RETURN NEW;
    END IF;

    SELECT COALESCE(c.full_name, 'Custom Order Customer'), COALESCE(c.delivery_address, '')
    INTO v_customer_name, v_delivery_address
    FROM public.customers c
    WHERE c.customer_id = NEW.customer_id;

    SELECT pj.job_id INTO v_job_id
    FROM public.production_jobs pj
    WHERE pj.order_id = NEW.order_id
    ORDER BY pj.job_id ASC
    LIMIT 1;

    INSERT INTO public.order_tracking (
        order_code, order_type, custom_order_id, production_job_id,
        customer_name, delivery_address, item_summary, quantity,
        order_date, current_stage, current_location, is_company_supplied,
        agreed_price, advance_paid, total_paid
    ) VALUES (
        NEW.order_number, 'CUSTOM', NEW.order_id, v_job_id,
        COALESCE(v_customer_name, 'Custom Order Customer'),
        COALESCE(v_delivery_address, ''),
        NEW.furniture_description, 1,
        COALESCE(NEW.created_at, CURRENT_TIMESTAMP),
        'AWAITING_RAW_FURNITURE', 'SUPPLIER', FALSE,
        NEW.agreed_price, NEW.deposit_paid, NEW.deposit_paid
    )
    ON CONFLICT (custom_order_id) DO NOTHING
    RETURNING tracking_id INTO v_existing_id;

    IF v_existing_id IS NOT NULL THEN
        INSERT INTO public.order_tracking_history (
            tracking_id, event_type, from_stage, to_stage, location, note
        ) VALUES (
            v_existing_id, 'CREATED', NULL, 'AWAITING_RAW_FURNITURE', 'SUPPLIER',
            'Custom order entered production tracking after required advance payment.'
        );
    END IF;

    RETURN NEW;
END;
$$;

CREATE OR REPLACE TRIGGER trg_sync_custom_order_tracking
AFTER INSERT OR UPDATE OF deposit_paid, order_status, agreed_price ON public.custom_orders
FOR EACH ROW EXECUTE FUNCTION public.fn_trg_sync_custom_order_tracking();

-- Auto-intake for Paid Non-Custom POS Orders (Member 1 -> Member 3)
CREATE OR REPLACE FUNCTION public.fn_trg_sync_pos_order_tracking()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_customer_name VARCHAR(120);
    v_delivery_address TEXT;
    v_item_summary VARCHAR(200);
    v_qty INT;
    v_tracking_id INT;
BEGIN
    IF NEW.invoice_status <> 'PAID' OR COALESCE(NEW.is_custom_order_deposit, FALSE) = TRUE THEN
        RETURN NEW;
    END IF;

    IF EXISTS (SELECT 1 FROM public.order_tracking WHERE invoice_id = NEW.invoice_id) THEN
        RETURN NEW;
    END IF;

    SELECT COALESCE(c.full_name, 'Walk-in Showroom Customer'), COALESCE(c.delivery_address, '')
    INTO v_customer_name, v_delivery_address
    FROM public.customers c
    WHERE c.customer_id = NEW.customer_id;

    SELECT
        COALESCE(STRING_AGG(ff.item_name, ', ' ORDER BY sii.item_id), 'Showroom Furniture Order'),
        COALESCE(SUM(sii.quantity), 1)
    INTO v_item_summary, v_qty
    FROM public.showroom_invoice_items sii
    JOIN public.finished_furniture ff ON ff.product_id = sii.product_id
    WHERE sii.invoice_id = NEW.invoice_id;

    INSERT INTO public.order_tracking (
        order_code, order_type, invoice_id,
        customer_name, delivery_address, item_summary, quantity,
        order_date, current_stage, current_location, is_company_supplied,
        agreed_price, advance_paid, total_paid
    ) VALUES (
        NEW.invoice_number, 'NON_CUSTOM', NEW.invoice_id,
        COALESCE(v_customer_name, 'Walk-in Showroom Customer'),
        COALESCE(v_delivery_address, 'Showroom Pickup / Kottawa'),
        LEFT(COALESCE(v_item_summary, 'Showroom Furniture Order'), 200),
        GREATEST(COALESCE(v_qty, 1), 1),
        COALESCE(NEW.invoice_date, CURRENT_TIMESTAMP),
        'AWAITING_STOCK_CHECK', 'SHOWROOM', FALSE,
        NEW.total_amount, NEW.total_amount, NEW.total_amount
    )
    ON CONFLICT (invoice_id) DO NOTHING
    RETURNING tracking_id INTO v_tracking_id;

    IF v_tracking_id IS NOT NULL THEN
        INSERT INTO public.order_tracking_history (
            tracking_id, event_type, from_stage, to_stage, location, note
        ) VALUES (
            v_tracking_id, 'CREATED', NULL, 'AWAITING_STOCK_CHECK', 'SHOWROOM',
            'Paid POS order entered non-custom tracking automatically.'
        );
    END IF;

    RETURN NEW;
END;
$$;

CREATE OR REPLACE TRIGGER trg_sync_pos_order_tracking
AFTER INSERT OR UPDATE OF invoice_status ON public.showroom_invoices
FOR EACH ROW EXECUTE FUNCTION public.fn_trg_sync_pos_order_tracking();

-- Refresh item summary & quantity on POS tracking rows as invoice line items are inserted
CREATE OR REPLACE FUNCTION public.fn_trg_sync_pos_tracking_items()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_item_summary VARCHAR(200);
    v_qty INT;
BEGIN
    SELECT
        LEFT(COALESCE(STRING_AGG(ff.item_name, ', ' ORDER BY sii.item_id), 'Showroom Furniture Order'), 200),
        GREATEST(COALESCE(SUM(sii.quantity), 1), 1)
    INTO v_item_summary, v_qty
    FROM public.showroom_invoice_items sii
    JOIN public.finished_furniture ff ON ff.product_id = sii.product_id
    WHERE sii.invoice_id = NEW.invoice_id;

    UPDATE public.order_tracking
    SET item_summary = v_item_summary,
        quantity = v_qty,
        updated_at = CURRENT_TIMESTAMP
    WHERE invoice_id = NEW.invoice_id;

    RETURN NEW;
END;
$$;

CREATE OR REPLACE TRIGGER trg_sync_pos_tracking_items
AFTER INSERT ON public.showroom_invoice_items
FOR EACH ROW EXECUTE FUNCTION public.fn_trg_sync_pos_tracking_items();

-- Seed realistic initial tracking records for immediate verification (idempotent)
INSERT INTO public.order_tracking (
    order_code, order_type, customer_name, delivery_address,
    item_summary, quantity, order_date, current_stage, current_location,
    is_company_supplied, agreed_price, advance_paid, total_paid
) VALUES
    ('ORD-2026-101', 'CUSTOM', 'Sunil Jayakody', 'No 45, Pannipitiya Road, Kottawa',
     'King Size Teak Bed (Custom Slat Headboard)', 1, CURRENT_TIMESTAMP - INTERVAL '3 days',
     'AWAITING_RAW_FURNITURE', 'SUPPLIER', FALSE, 165000.00, 60000.00, 60000.00),
    ('ORD-2026-102', 'CUSTOM', 'Dr. Nimal Perera', '12/A, Hospital Road, Maharagama',
     '8-Seater Nadun Dining Table & Chairs', 1, CURRENT_TIMESTAMP - INTERVAL '6 days',
     'CARPENTRY', 'WORKSHOP', FALSE, 240000.00, 90000.00, 140000.00),
    ('ORD-2026-103', 'CUSTOM', 'Kumari Silva', 'Athurugiriya Road, Malabe',
     '3-Door Teak Wardrobe with Beveled Mirror', 1, CURRENT_TIMESTAMP - INTERVAL '10 days',
     'SPRAY_FINISHING', 'WORKSHOP', FALSE, 185000.00, 70000.00, 120000.00),
    ('ORD-2026-104', 'CUSTOM', 'Chaminda Bandara', 'No 88, High Level Road, Homagama',
     'Executive Mahogany Study Desk', 1, CURRENT_TIMESTAMP - INTERVAL '12 days',
     'READY_FOR_DELIVERY', 'SHOWROOM', FALSE, 120000.00, 50000.00, 120000.00),
    ('INV-2026-201', 'NON_CUSTOM', 'Anura Wickramasinghe', 'No 19, Nawala Road, Nugegoda',
     'L-Shape Velvet Sofa (Ash Grey)', 1, CURRENT_TIMESTAMP - INTERVAL '1 day',
     'AWAITING_STOCK_CHECK', 'SHOWROOM', FALSE, 185000.00, 185000.00, 185000.00),
    ('INV-2026-202', 'NON_CUSTOM', 'Dilani Fernando', '45/B, Stanley Thilakaratne Mw, Nugegoda',
     '6-Seater Mahogany Dining Table', 1, CURRENT_TIMESTAMP - INTERVAL '4 days',
     'AWAITING_COMPANY_SUPPLY', 'SUPPLIER', TRUE, 165000.00, 165000.00, 165000.00),
    ('INV-2026-203', 'NON_CUSTOM', 'Ruwan Jayawardena', 'No 7, Hokandara South, Thalawathugoda',
     '3-Door Teak Wardrobe (Fitted Mirror)', 2, CURRENT_TIMESTAMP - INTERVAL '5 days',
     'RECEIVED_AT_SHOWROOM', 'SHOWROOM', TRUE, 290000.00, 290000.00, 290000.00),
    ('INV-2026-204', 'NON_CUSTOM', 'Malini De Silva', '102, Borella Cross Road, Colombo 08',
     'King Size Teak Bed (Modern Slat Design)', 1, CURRENT_TIMESTAMP - INTERVAL '2 days',
     'READY_FOR_DELIVERY', 'SHOWROOM', FALSE, 125000.00, 125000.00, 125000.00),
    ('ORD-2026-095', 'CUSTOM', 'Pradeep Gunasekara', 'No 14, Mattegoda Housing Scheme',
     'Teak Verandah Lounge Set (4-Piece)', 1, CURRENT_TIMESTAMP - INTERVAL '18 days',
     'DELIVERED', 'DELIVERED', FALSE, 210000.00, 80000.00, 210000.00)
ON CONFLICT (order_code) DO NOTHING;

INSERT INTO public.order_tracking_history (
    tracking_id, event_type, from_stage, to_stage, location, note, changed_at
)
SELECT ot.tracking_id, 'CREATED', NULL, ot.current_stage, ot.current_location,
       'Initial tracking record created.', ot.order_date
FROM public.order_tracking ot
WHERE NOT EXISTS (
    SELECT 1 FROM public.order_tracking_history h WHERE h.tracking_id = ot.tracking_id
);

COMMIT;
