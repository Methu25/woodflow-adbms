-- Migration 019: Custom Quotations & Pricing Engine (Member 2: M.T.R. Mathota, ID: 36231)
-- Scope: Quotation drafts, cost-based pricing (markup on cost, optional tax % first,
--        discount % on taxed price), Owner discount-range policy, and quotation->order link.
-- Do NOT re-run migrations 001-007. Apply this migration once on existing databases.

BEGIN;

-- 1. Sequence for collision-free quotation numbers (QT-YYYYMMDD-XXXX)
CREATE SEQUENCE IF NOT EXISTS public.seq_custom_quotation_number
    START WITH 1
    INCREMENT BY 1
    NO MINVALUE
    NO MAXVALUE
    CACHE 1;

-- 2. Singleton Owner Pricing & Discount Policy Table
-- Owner sets default_profit_percent (0..500), default_discount_percent (0..50),
-- and assistant_max_delta_percent (1..5 points).
CREATE TABLE IF NOT EXISTS public.quotation_discount_settings (
    settings_id SMALLINT PRIMARY KEY DEFAULT 1 CHECK (settings_id = 1),
    default_profit_percent DECIMAL(5,2) NOT NULL DEFAULT 20.00
        CHECK (default_profit_percent >= 0.00 AND default_profit_percent <= 500.00),
    default_discount_percent DECIMAL(5,2) NOT NULL DEFAULT 5.00
        CHECK (default_discount_percent >= 0.00 AND default_discount_percent <= 50.00),
    assistant_max_delta_percent DECIMAL(5,2) NOT NULL DEFAULT 3.00
        CHECK (assistant_max_delta_percent >= 1.00 AND assistant_max_delta_percent <= 5.00),
    updated_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

ALTER TABLE public.quotation_discount_settings
    ADD COLUMN IF NOT EXISTS default_profit_percent DECIMAL(5,2) NOT NULL DEFAULT 20.00
        CHECK (default_profit_percent >= 0.00 AND default_profit_percent <= 500.00);

INSERT INTO public.quotation_discount_settings (settings_id, default_profit_percent, default_discount_percent, assistant_max_delta_percent)
VALUES (1, 20.00, 5.00, 3.00)
ON CONFLICT (settings_id) DO NOTHING;

-- 3. Custom Quotations Table
CREATE TABLE IF NOT EXISTS public.custom_quotations (
    quotation_id SERIAL PRIMARY KEY,
    quotation_number VARCHAR(30) UNIQUE NOT NULL,
    customer_id INT NOT NULL REFERENCES public.customers(customer_id) ON DELETE RESTRICT,
    secondary_phone VARCHAR(20),
    representative_name VARCHAR(100),
    customer_notes TEXT,

    furniture_category VARCHAR(50) NOT NULL
        CHECK (furniture_category IN (
            'Almari',
            'Dining Table and Chairs',
            'Wooden Chair Settee',
            'Chairs',
            'Other'
        )),
    item_name VARCHAR(120) NOT NULL DEFAULT '',
    timber_type VARCHAR(50) NOT NULL
        CHECK (timber_type IN (
            'Teak',
            'Mahogany',
            'Nadun',
            'Buruta',
            'Other'
        )),
    furniture_description TEXT NOT NULL CHECK (LENGTH(BTRIM(furniture_description)) > 0),
    quantity INT NOT NULL DEFAULT 1 CHECK (quantity > 0),
    dimensions_spec VARCHAR(150),
    design_notes TEXT,

    sketch_file_name VARCHAR(255),
    sketch_content_type VARCHAR(60),
    sketch_storage_key VARCHAR(255),

    -- Cost & pricing breakdown (estimated totals for the quoted quantity)
    raw_moratuwa_cost DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (raw_moratuwa_cost >= 0.00),
    delivery_cost DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (delivery_cost >= 0.00),
    finishing_cost DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (finishing_cost >= 0.00),
    other_costs DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (other_costs >= 0.00),

    profit_percent DECIMAL(5,2) NOT NULL DEFAULT 20.00 CHECK (profit_percent >= 0.00 AND profit_percent <= 500.00),
    tax_percent DECIMAL(5,2) NOT NULL DEFAULT 0.00 CHECK (tax_percent >= 0.00 AND tax_percent <= 100.00),
    discount_percent DECIMAL(5,2) NOT NULL DEFAULT 0.00 CHECK (discount_percent >= 0.00 AND discount_percent <= 50.00),

    -- Derived pricing fields maintained atomically by trigger + pricing function
    total_estimated_cost DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (total_estimated_cost >= 0.00),
    price_after_profit DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (price_after_profit >= 0.00),
    tax_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (tax_amount >= 0.00),
    discount_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (discount_amount >= 0.00),
    suggested_selling_price DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (suggested_selling_price >= 0.00),

    agreed_price DECIMAL(12,2) CHECK (agreed_price IS NULL OR agreed_price > 0.00),

    quotation_status VARCHAR(25) NOT NULL DEFAULT 'DRAFT'
        CHECK (quotation_status IN ('DRAFT', 'PRICE_AGREED', 'CONVERTED', 'CANCELLED')),

    created_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    updated_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    cancelled_at TIMESTAMP WITH TIME ZONE,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

ALTER TABLE public.custom_quotations
    ADD COLUMN IF NOT EXISTS cancelled_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS item_name VARCHAR(120) NOT NULL DEFAULT '',
    ADD COLUMN IF NOT EXISTS representative_name VARCHAR(100);

-- 4. Future-ready 1-to-1 link from custom_orders -> custom_quotations (for Feature 2)
ALTER TABLE public.custom_orders
    ADD COLUMN IF NOT EXISTS quotation_id INT REFERENCES public.custom_quotations(quotation_id) ON DELETE RESTRICT;

CREATE UNIQUE INDEX IF NOT EXISTS uq_custom_orders_quotation_id
    ON public.custom_orders (quotation_id)
    WHERE quotation_id IS NOT NULL;

-- 5. Indexes for listing, filtering, and customer history
CREATE INDEX IF NOT EXISTS idx_custom_quotations_status_created
    ON public.custom_quotations (quotation_status, created_at DESC);

CREATE INDEX IF NOT EXISTS idx_custom_quotations_customer_id
    ON public.custom_quotations (customer_id);

-- 6. Pure PL/pgSQL Pricing Function
-- Confirmed Business Rules:
--   1. Unit cost = raw + delivery + finishing + other; Total cost = unit_cost * quantity
--   2. Profit is markup on cost: price_after_profit = ROUND(total_cost * (1 + profit% / 100), 2)
--   3. Discount (%) is applied first: discount_amount = ROUND(price_after_profit * (discount% / 100), 2)
--   4. Optional Tax (%) is applied on the discounted price: tax_amount = ROUND((price_after_profit - discount_amount) * (tax% / 100), 2)
--   5. Suggested selling price = ROUND((price_after_profit - discount_amount) + tax_amount, 2)
DROP FUNCTION IF EXISTS public.fn_calculate_quotation_pricing(DECIMAL, DECIMAL, DECIMAL, DECIMAL, DECIMAL, DECIMAL, DECIMAL);
CREATE OR REPLACE FUNCTION public.fn_calculate_quotation_pricing(
    p_raw_moratuwa_cost DECIMAL,
    p_delivery_cost DECIMAL,
    p_finishing_cost DECIMAL,
    p_other_costs DECIMAL,
    p_profit_percent DECIMAL,
    p_tax_percent DECIMAL,
    p_discount_percent DECIMAL,
    p_quantity INT DEFAULT 1
)
RETURNS TABLE (
    total_estimated_cost DECIMAL(12,2),
    price_after_profit DECIMAL(12,2),
    tax_amount DECIMAL(12,2),
    discount_amount DECIMAL(12,2),
    suggested_selling_price DECIMAL(12,2)
)
LANGUAGE plpgsql
IMMUTABLE
AS $$
DECLARE
    v_unit_cost DECIMAL(12,2);
    v_qty INT;
    v_total_cost DECIMAL(12,2);
    v_after_profit DECIMAL(12,2);
    v_discount DECIMAL(12,2);
    v_after_discount DECIMAL(12,2);
    v_tax DECIMAL(12,2);
    v_suggested DECIMAL(12,2);
BEGIN
    v_qty := GREATEST(COALESCE(p_quantity, 1), 1);
    v_unit_cost := ROUND(
        COALESCE(p_raw_moratuwa_cost, 0.00)
        + COALESCE(p_delivery_cost, 0.00)
        + COALESCE(p_finishing_cost, 0.00)
        + COALESCE(p_other_costs, 0.00),
        2
    );
    v_total_cost := ROUND(v_unit_cost * v_qty, 2);

    v_after_profit := ROUND(v_total_cost * (1.0 + (COALESCE(p_profit_percent, 0.00) / 100.0)), 2);
    v_discount := ROUND(v_after_profit * (COALESCE(p_discount_percent, 0.00) / 100.0), 2);
    v_after_discount := v_after_profit - v_discount;
    v_tax := ROUND(v_after_discount * (COALESCE(p_tax_percent, 0.00) / 100.0), 2);
    v_suggested := ROUND(v_after_discount + v_tax, 2);

    RETURN QUERY SELECT v_total_cost, v_after_profit, v_tax, v_discount, v_suggested;
END;
$$;

-- 7. Integrity Trigger: auto-number, recalculate derived pricing, and lock converted quotations
CREATE OR REPLACE FUNCTION public.fn_trg_custom_quotations_integrity()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_calc RECORD;
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.quotation_number IS NULL OR BTRIM(NEW.quotation_number) = '' THEN
            NEW.quotation_number := 'QT-'
                || TO_CHAR(CURRENT_DATE, 'YYYYMMDD')
                || '-'
                || LPAD(NEXTVAL('public.seq_custom_quotation_number')::TEXT, 4, '0');
        END IF;
    ELSIF TG_OP = 'UPDATE' THEN
        IF OLD.quotation_status = 'CONVERTED' THEN
            RAISE EXCEPTION 'Converted quotation % cannot be modified.', OLD.quotation_number;
        END IF;
        NEW.quotation_number := OLD.quotation_number;
        NEW.created_at := OLD.created_at;
        NEW.created_by := OLD.created_by;
        NEW.updated_at := CURRENT_TIMESTAMP;

        IF NEW.quotation_status = 'CANCELLED' AND OLD.quotation_status IS DISTINCT FROM 'CANCELLED' THEN
            NEW.cancelled_at := CURRENT_TIMESTAMP;
        ELSIF NEW.quotation_status <> 'CANCELLED' THEN
            NEW.cancelled_at := NULL;
        ELSE
            NEW.cancelled_at := COALESCE(OLD.cancelled_at, CURRENT_TIMESTAMP);
        END IF;
    END IF;

    IF TG_OP = 'INSERT' AND NEW.quotation_status = 'CANCELLED' AND NEW.cancelled_at IS NULL THEN
        NEW.cancelled_at := CURRENT_TIMESTAMP;
    END IF;

    SELECT *
    INTO v_calc
    FROM public.fn_calculate_quotation_pricing(
        NEW.raw_moratuwa_cost,
        NEW.delivery_cost,
        NEW.finishing_cost,
        NEW.other_costs,
        NEW.profit_percent,
        NEW.tax_percent,
        NEW.discount_percent,
        NEW.quantity
    );

    NEW.total_estimated_cost := v_calc.total_estimated_cost;
    NEW.price_after_profit := v_calc.price_after_profit;
    NEW.tax_amount := v_calc.tax_amount;
    NEW.discount_amount := v_calc.discount_amount;
    NEW.suggested_selling_price := v_calc.suggested_selling_price;

    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_custom_quotations_integrity ON public.custom_quotations;
CREATE TRIGGER trg_custom_quotations_integrity
BEFORE INSERT OR UPDATE ON public.custom_quotations
FOR EACH ROW
EXECUTE FUNCTION public.fn_trg_custom_quotations_integrity();

-- 8. Delete Guard Trigger: allows deleting DRAFT rows, or CANCELLED rows older than 7 days
CREATE OR REPLACE FUNCTION public.fn_trg_custom_quotations_delete_guard()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.quotation_status = 'DRAFT' THEN
        RETURN OLD;
    END IF;

    IF OLD.quotation_status = 'CANCELLED'
       AND COALESCE(OLD.cancelled_at, OLD.updated_at) <= CURRENT_TIMESTAMP - INTERVAL '7 days' THEN
        RETURN OLD;
    END IF;

    RAISE EXCEPTION 'Only DRAFT orders (or CANCELLED orders older than 7 days) can be deleted. Record % has status %.',
        OLD.quotation_number, OLD.quotation_status;
END;
$$;

DROP TRIGGER IF EXISTS trg_custom_quotations_delete_guard ON public.custom_quotations;
CREATE TRIGGER trg_custom_quotations_delete_guard
BEFORE DELETE ON public.custom_quotations
FOR EACH ROW
EXECUTE FUNCTION public.fn_trg_custom_quotations_delete_guard();

-- 8b. Stored Procedure: Auto-purge CANCELLED custom orders older than 7 days
CREATE OR REPLACE PROCEDURE public.sp_purge_expired_cancelled_quotations()
LANGUAGE plpgsql
AS $$
BEGIN
    DELETE FROM public.custom_quotations
    WHERE quotation_status = 'CANCELLED'
      AND COALESCE(cancelled_at, updated_at) <= CURRENT_TIMESTAMP - INTERVAL '7 days';
END;
$$;

-- 9. Read View joining quotations with customers, creator, and optional converted order
DROP VIEW IF EXISTS public.vw_quotation_summary;
CREATE VIEW public.vw_quotation_summary AS
SELECT
    q.quotation_id,
    q.quotation_number,
    q.customer_id,
    c.full_name AS customer_name,
    c.phone_number AS primary_phone,
    c.whatsapp_number,
    c.delivery_address,
    q.secondary_phone,
    q.representative_name,
    q.furniture_category,
    q.item_name,
    q.timber_type,
    q.furniture_description,
    q.quantity,
    q.total_estimated_cost,
    q.suggested_selling_price,
    q.agreed_price,
    q.discount_percent,
    q.quotation_status,
    q.sketch_file_name,
    u.full_name AS created_by_name,
    co.order_id AS linked_order_id,
    co.order_number AS linked_order_number,
    q.created_at,
    q.updated_at
FROM public.custom_quotations q
JOIN public.customers c ON c.customer_id = q.customer_id
LEFT JOIN public.users u ON u.user_id = q.created_by
LEFT JOIN public.custom_orders co ON co.quotation_id = q.quotation_id;

COMMIT;
