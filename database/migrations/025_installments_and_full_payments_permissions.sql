-- Migration 025: Default Assistant Permissions for Installment Payments
-- Security Owner / Member 2: M.T.R. Mathota (ID: 36231)
-- Grants assistants installments.view and installments.create by default so they can view
-- the Installment Payments workspace and record installment payments, while keeping
-- agreement edits, delivery confirmation, and cancellations strictly Owner-only.
-- Preserves all existing granted_keys and user overrides without touching migrations 001-007.

BEGIN;

UPDATE public.assistant_permission_settings
SET granted_keys = (
    SELECT ARRAY(
        SELECT DISTINCT k
        FROM unnest(
            COALESCE(granted_keys, ARRAY['dashboard.view']::TEXT[])
            || ARRAY['installments.view', 'installments.create']::TEXT[]
        ) AS k
        ORDER BY k
    )
)
WHERE id = 1
  AND NOT (granted_keys @> ARRAY['installments.view', 'installments.create']::TEXT[]);

-- Harden Owner Notification triggers so visiting pages or no-op saves NEVER emit "updated" notifications.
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
        -- Never emit a duplicate "updated" notification when payment confirms/converts the order
        IF OLD.quotation_status IS DISTINCT FROM 'CONVERTED' AND NEW.quotation_status = 'CONVERTED' THEN
            RETURN NULL;
        END IF;

        -- Only notify if at least one meaningful field actually changed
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

-- Only notify on installment_agreements when an actual field or status changes (never on visits/no-ops)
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

    v_actor_id := COALESCE(NEW.cancelled_by_user_id, NEW.last_adjusted_by, NEW.delivery_confirmed_by, NULLIF(current_setting('app.current_user_id', true), '')::INT);
    IF v_actor_id IS NOT NULL THEN
        SELECT full_name INTO v_actor_name FROM public.users WHERE user_id = v_actor_id;
    END IF;
    v_actor_name := COALESCE(NULLIF(BTRIM(v_actor_name), ''), NULLIF(BTRIM(NEW.cancelled_by_name), ''), 'Owner');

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
    ELSIF OLD.delivery_confirmed IS DISTINCT FROM TRUE AND NEW.delivery_confirmed = TRUE THEN
        v_action := 'INSTALLMENT_DELIVERY_CONFIRMED';
        v_msg := FORMAT(
            '%s confirmed delivery/collection for installment agreement %s (%s · %s).',
            v_actor_name, NEW.agreement_number, v_order_ref, COALESCE(v_customer_name, 'Customer')
        );
    ELSIF (OLD.final_installment_total IS DISTINCT FROM NEW.final_installment_total)
       OR (OLD.completion_discount_percent IS DISTINCT FROM NEW.completion_discount_percent)
       OR (OLD.collection_option IS DISTINCT FROM NEW.collection_option) THEN
        v_action := 'INSTALLMENT_ADJUSTED';
        v_msg := FORMAT(
            '%s adjusted installment agreement %s for %s (%s): New Total Rs. %s, Balance Rs. %s. Reason: %s',
            v_actor_name, NEW.agreement_number, v_order_ref, COALESCE(v_customer_name, 'Customer'),
            TO_CHAR(NEW.final_installment_total, 'FM999,999,990.00'),
            TO_CHAR(NEW.remaining_balance, 'FM999,999,990.00'),
            COALESCE(NEW.last_adjustment_reason, 'Adjustment recorded')
        );
    ELSIF (OLD.guarantor_name IS DISTINCT FROM NEW.guarantor_name)
       OR (OLD.guarantor_phone IS DISTINCT FROM NEW.guarantor_phone)
       OR (OLD.guarantor_nic IS DISTINCT FROM NEW.guarantor_nic)
       OR (OLD.guarantor_address IS DISTINCT FROM NEW.guarantor_address) THEN
        v_action := 'INSTALLMENT_UPDATED';
        v_msg := FORMAT(
            '%s updated guarantor details on installment agreement %s (%s · %s).',
            v_actor_name, NEW.agreement_number, v_order_ref, COALESCE(v_customer_name, 'Customer')
        );
    ELSE
        -- No meaningful field changed (e.g., regular payment already notified by trg_order_deposits_owner_notify, or no-op save)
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

-- 6-Month Retention Policy for Completed & Cancelled Installment Agreements
-- Receipts (order_deposits) and centralized audit_logs remain preserved via ON DELETE SET NULL.
ALTER TABLE public.installment_agreements
    ADD COLUMN IF NOT EXISTS completed_at TIMESTAMP WITH TIME ZONE;

UPDATE public.installment_agreements
SET completed_at = updated_at
WHERE agreement_status = 'COMPLETED' AND completed_at IS NULL;

DO $$
DECLARE
    v_conname TEXT;
BEGIN
    SELECT conname INTO v_conname
    FROM pg_constraint
    WHERE conrelid = 'public.order_deposits'::regclass
      AND confrelid = 'public.installment_agreements'::regclass
      AND contype = 'f'
    LIMIT 1;

    IF v_conname IS NOT NULL THEN
        EXECUTE format('ALTER TABLE public.order_deposits DROP CONSTRAINT %I', v_conname);
    END IF;

    ALTER TABLE public.order_deposits
        ADD CONSTRAINT fk_order_deposits_agreement_set_null
        FOREIGN KEY (agreement_id)
        REFERENCES public.installment_agreements (agreement_id)
        ON DELETE SET NULL;
END $$;

CREATE OR REPLACE FUNCTION public.fn_trg_installment_agreements_completed_at()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF OLD.agreement_status IS DISTINCT FROM 'COMPLETED' AND NEW.agreement_status = 'COMPLETED' AND NEW.completed_at IS NULL THEN
        NEW.completed_at := CURRENT_TIMESTAMP;
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_installment_agreements_completed_at ON public.installment_agreements;
CREATE TRIGGER trg_installment_agreements_completed_at
BEFORE UPDATE OF agreement_status ON public.installment_agreements
FOR EACH ROW
EXECUTE FUNCTION public.fn_trg_installment_agreements_completed_at();

CREATE OR REPLACE PROCEDURE public.sp_purge_expired_installment_agreements()
LANGUAGE plpgsql
AS $$
BEGIN
    DELETE FROM public.installment_agreements
    WHERE (agreement_status = 'COMPLETED' AND COALESCE(completed_at, updated_at) <= CURRENT_TIMESTAMP - INTERVAL '6 months')
       OR (agreement_status = 'CANCELLED' AND COALESCE(cancelled_at, updated_at) <= CURRENT_TIMESTAMP - INTERVAL '6 months');
END;
$$;

COMMIT;
