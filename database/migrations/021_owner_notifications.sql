-- Migration 021: Lightweight Owner Notifications for Custom Orders (Member 2: M.T.R. Mathota)
-- Records concise actor + action notifications for Owners whenever custom orders are created,
-- saved as drafts, updated, cancelled, or deleted.

BEGIN;

CREATE TABLE IF NOT EXISTS public.owner_notifications (
    notification_id BIGSERIAL PRIMARY KEY,
    actor_user_id INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    actor_name VARCHAR(100) NOT NULL DEFAULT 'System',
    action_type VARCHAR(40) NOT NULL,
    entity_name VARCHAR(50) NOT NULL,
    entity_id BIGINT,
    message TEXT NOT NULL,
    is_read BOOLEAN NOT NULL DEFAULT FALSE,
    read_at TIMESTAMP WITH TIME ZONE,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

ALTER TABLE public.owner_notifications
    ADD COLUMN IF NOT EXISTS read_at TIMESTAMP WITH TIME ZONE;

CREATE INDEX IF NOT EXISTS idx_owner_notifications_unread_created
    ON public.owner_notifications (is_read, created_at DESC, notification_id DESC);

CREATE OR REPLACE FUNCTION public.fn_trg_custom_quotations_owner_notify()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_actor_id INT;
    v_actor_name VARCHAR(100);
    v_customer_name VARCHAR(100);
    v_action VARCHAR(40);
    v_message TEXT;
    v_entity_id BIGINT;
BEGIN
    v_actor_id := NULLIF(current_setting('app.current_user_id', true), '')::INT;
    IF v_actor_id IS NOT NULL THEN
        SELECT full_name INTO v_actor_name FROM public.users WHERE user_id = v_actor_id;
    END IF;
    v_actor_name := COALESCE(NULLIF(BTRIM(v_actor_name), ''), 'System');

    IF TG_OP = 'INSERT' THEN
        v_entity_id := NEW.quotation_id;
        SELECT full_name INTO v_customer_name FROM public.customers WHERE customer_id = NEW.customer_id;
        v_customer_name := COALESCE(v_customer_name, 'a customer');

        IF NEW.quotation_status = 'PRICE_AGREED' THEN
            v_action := 'CUSTOM_ORDER_AGREED';
            v_message := FORMAT(
                '%s created custom order %s for %s (%s %s) with agreed price Rs. %s.',
                v_actor_name, NEW.quotation_number, v_customer_name, NEW.timber_type, NEW.furniture_category,
                TO_CHAR(COALESCE(NEW.agreed_price, NEW.suggested_selling_price), 'FM999,999,990.00')
            );
        ELSE
            v_action := 'CUSTOM_ORDER_DRAFT_CREATED';
            v_message := FORMAT(
                '%s saved a new custom order draft %s for %s (%s %s).',
                v_actor_name, NEW.quotation_number, v_customer_name, NEW.timber_type, NEW.furniture_category
            );
        END IF;

    ELSIF TG_OP = 'UPDATE' THEN
        -- Do not emit a duplicate "updated" notification when payment confirms/converts the order
        -- (trg_order_deposits_owner_notify already records the payment notification).
        IF OLD.quotation_status IS DISTINCT FROM 'CONVERTED' AND NEW.quotation_status = 'CONVERTED' THEN
            RETURN NULL;
        END IF;

        -- Ignore no-op updates (visiting or saving without changing any field)
        IF OLD.quotation_status IS NOT DISTINCT FROM NEW.quotation_status
           AND OLD.quantity IS NOT DISTINCT FROM NEW.quantity
           AND OLD.agreed_price IS NOT DISTINCT FROM NEW.agreed_price
           AND OLD.suggested_selling_price IS NOT DISTINCT FROM NEW.suggested_selling_price
           AND OLD.furniture_category IS NOT DISTINCT FROM NEW.furniture_category
           AND OLD.item_name IS NOT DISTINCT FROM NEW.item_name
           AND OLD.timber_type IS NOT DISTINCT FROM NEW.timber_type
           AND OLD.furniture_description IS NOT DISTINCT FROM NEW.furniture_description
           AND OLD.dimensions_spec IS NOT DISTINCT FROM NEW.dimensions_spec
           AND OLD.design_notes IS NOT DISTINCT FROM NEW.design_notes
           AND OLD.representative_name IS NOT DISTINCT FROM NEW.representative_name
           AND OLD.sketch_storage_key IS NOT DISTINCT FROM NEW.sketch_storage_key THEN
            RETURN NULL;
        END IF;

        v_entity_id := NEW.quotation_id;
        SELECT full_name INTO v_customer_name FROM public.customers WHERE customer_id = NEW.customer_id;
        v_customer_name := COALESCE(v_customer_name, 'a customer');

        IF OLD.quotation_status IS DISTINCT FROM 'CANCELLED' AND NEW.quotation_status = 'CANCELLED' THEN
            v_action := 'CUSTOM_ORDER_CANCELLED';
            v_message := FORMAT('%s cancelled custom order %s for %s.', v_actor_name, NEW.quotation_number, v_customer_name);
        ELSIF OLD.quotation_status IS DISTINCT FROM 'PRICE_AGREED' AND NEW.quotation_status = 'PRICE_AGREED' THEN
            v_action := 'CUSTOM_ORDER_AGREED';
            v_message := FORMAT(
                '%s marked custom order %s for %s as Price Agreed (Rs. %s).',
                v_actor_name, NEW.quotation_number, v_customer_name,
                TO_CHAR(COALESCE(NEW.agreed_price, NEW.suggested_selling_price), 'FM999,999,990.00')
            );
        ELSE
            v_action := 'CUSTOM_ORDER_UPDATED';
            v_message := FORMAT('%s updated custom order %s for %s.', v_actor_name, NEW.quotation_number, v_customer_name);
        END IF;

    ELSIF TG_OP = 'DELETE' THEN
        v_entity_id := OLD.quotation_id;
        SELECT full_name INTO v_customer_name FROM public.customers WHERE customer_id = OLD.customer_id;
        v_customer_name := COALESCE(v_customer_name, 'a customer');

        IF OLD.quotation_status = 'DRAFT' THEN
            v_action := 'CUSTOM_ORDER_DRAFT_DELETED';
            v_message := FORMAT('%s deleted custom order draft %s for %s.', v_actor_name, OLD.quotation_number, v_customer_name);
        ELSE
            v_action := 'CUSTOM_ORDER_EXPIRED_PURGED';
            v_message := FORMAT('Expired cancelled custom order %s for %s was auto-deleted after 7 days.', OLD.quotation_number, v_customer_name);
        END IF;
    ELSE
        RETURN NULL;
    END IF;

    INSERT INTO public.owner_notifications (
        actor_user_id, actor_name, action_type, entity_name, entity_id, message
    ) VALUES (
        v_actor_id, v_actor_name, v_action, 'custom_quotations', v_entity_id, v_message
    );

    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_custom_quotations_owner_notify ON public.custom_quotations;
CREATE TRIGGER trg_custom_quotations_owner_notify
AFTER INSERT OR UPDATE OR DELETE ON public.custom_quotations
FOR EACH ROW
EXECUTE FUNCTION public.fn_trg_custom_quotations_owner_notify();

-- Stamp read_at when a notification is marked as read
CREATE OR REPLACE FUNCTION public.fn_trg_owner_notifications_read_at()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.is_read IS DISTINCT FROM TRUE AND NEW.is_read = TRUE AND NEW.read_at IS NULL THEN
        NEW.read_at := CURRENT_TIMESTAMP;
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_owner_notifications_read_at ON public.owner_notifications;
CREATE TRIGGER trg_owner_notifications_read_at
BEFORE UPDATE OF is_read ON public.owner_notifications
FOR EACH ROW
EXECUTE FUNCTION public.fn_trg_owner_notifications_read_at();

-- Auto-purge policy:
--   * Read notifications are deleted after 7 days (from read_at)
--   * Unread notifications are deleted after 1 month (from created_at)
CREATE OR REPLACE PROCEDURE public.sp_purge_expired_owner_notifications()
LANGUAGE plpgsql
AS $$
BEGIN
    DELETE FROM public.owner_notifications
    WHERE (is_read = TRUE AND COALESCE(read_at, created_at) <= CURRENT_TIMESTAMP - INTERVAL '7 days')
       OR (is_read = FALSE AND created_at <= CURRENT_TIMESTAMP - INTERVAL '1 month');
END;
$$;

COMMIT;
