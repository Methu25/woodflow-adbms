-- Migration 020: Centralized Audit Triggers for Custom Orders & Pricing Policy (Member 2: M.T.R. Mathota)
-- Follows docs/AUDIT_INTEGRATION_GUIDE.md and docs/CENTRALIZED_AUDIT.md.
-- Requires: 016_production_job_audit.sql (latest fn_audit_changes) and 019_custom_quotations.sql.

BEGIN;

CREATE OR REPLACE FUNCTION public.fn_audit_changes() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    event_action text := TG_OP;
    affected_id bigint;
    before_values jsonb;
    after_values jsonb;
BEGIN
    IF TG_TABLE_SCHEMA <> 'public' THEN
        RAISE EXCEPTION 'Unsupported audit table: %.%', TG_TABLE_SCHEMA, TG_TABLE_NAME;
    END IF;

    CASE TG_TABLE_NAME
    WHEN 'showroom_stock_movements' THEN
        affected_id := NEW.movement_id;
        event_action := 'SHOWROOM_MANUAL_STOCK_MOVEMENT';
        after_values := jsonb_build_object(
            'product_id', NEW.product_id, 'movement_type', NEW.movement_type,
            'quantity_changed', NEW.quantity_changed,
            'stock_before', NEW.stock_before, 'stock_after', NEW.stock_after);
    WHEN 'finished_furniture' THEN
        affected_id := NEW.product_id;
        event_action := 'SHOWROOM_RETAIL_PRICE_CHANGED';
        before_values := jsonb_build_object('retail_price', OLD.retail_price);
        after_values := jsonb_build_object('retail_price', NEW.retail_price);
    WHEN 'production_jobs' THEN
        IF current_setting('app.audit_production_source', true) IS DISTINCT FROM 'WORKSHOP_TICKET' THEN
            RETURN NULL;
        END IF;
        affected_id := NEW.job_id;
        event_action := 'PRODUCTION_JOB_CREATED';
        after_values := jsonb_build_object('stage', NEW.current_stage);
    WHEN 'users' THEN
        IF TG_OP IN ('UPDATE', 'DELETE') THEN
            affected_id := OLD.user_id;
            before_values := jsonb_build_object('username', OLD.username, 'role', OLD.role,
                'account_status', OLD.account_status, 'is_active', OLD.is_active);
        END IF;
        IF TG_OP IN ('INSERT', 'UPDATE') THEN
            affected_id := NEW.user_id;
            after_values := jsonb_build_object('username', NEW.username, 'role', NEW.role,
                'account_status', NEW.account_status, 'is_active', NEW.is_active);
        END IF;
    WHEN 'showroom_invoices' THEN
        affected_id := NEW.invoice_id;
        event_action := 'POS_INVOICE_CREATED';
        after_values := jsonb_build_object(
            'subtotal_amount', NEW.subtotal_amount,
            'discount_percent', NEW.discount_percent,
            'discount_amount', NEW.discount_amount,
            'total_amount', NEW.total_amount,
            'payment_mode', NEW.payment_mode,
            'invoice_status', NEW.invoice_status);
    WHEN 'pos_till_sessions' THEN
        affected_id := NEW.session_id;
        event_action := 'TILL_COUNT_CORRECTED';
        after_values := jsonb_build_object(
            'opening_float', NEW.opening_float,
            'expected_cash_amount', NEW.expected_cash_amount,
            'counted_cash_amount', NEW.counted_cash_amount,
            'variance_amount', NEW.variance_amount,
            'safe_deposit_cash', NEW.safe_deposit_cash,
            'session_status', NEW.session_status);
        before_values := jsonb_build_object(
            'opening_float', OLD.opening_float,
            'expected_cash_amount', OLD.expected_cash_amount,
            'counted_cash_amount', OLD.counted_cash_amount,
            'variance_amount', OLD.variance_amount,
            'safe_deposit_cash', OLD.safe_deposit_cash,
            'session_status', OLD.session_status);
        IF OLD.session_status IS DISTINCT FROM NEW.session_status AND NEW.session_status = 'CLOSED' THEN
            event_action := 'TILL_CLOSED';
        END IF;
    WHEN 'worker_advances' THEN
        affected_id := NEW.advance_id;
        event_action := 'ADVANCE_ISSUED';
        after_values := jsonb_build_object(
            'employee_id', NEW.employee_id,
            'amount', NEW.amount,
            'is_settled', NEW.is_settled);
        IF TG_OP = 'UPDATE' THEN
            IF OLD.is_settled IS TRUE OR NEW.is_settled IS NOT TRUE THEN RETURN NULL; END IF;
            event_action := 'ADVANCE_SETTLED';
            before_values := jsonb_build_object(
                'employee_id', OLD.employee_id,
                'amount', OLD.amount,
                'is_settled', OLD.is_settled);
        END IF;
    WHEN 'raw_material_receipts' THEN
        affected_id := NEW.receipt_id;
        event_action := 'RAW_MATERIAL_RECEIVED';
        after_values := jsonb_build_object(
            'material_id', NEW.material_id,
            'supplier_id', NEW.supplier_id,
            'quantity_received', NEW.quantity_received,
            'unit_cost', NEW.unit_cost);
    WHEN 'raw_material_consumptions' THEN
        affected_id := NEW.consumption_id;
        event_action := 'RAW_MATERIAL_ISSUED';
        after_values := jsonb_build_object(
            'material_id', NEW.material_id,
            'quantity_issued', NEW.quantity_issued,
            'unit_cost_at_time', NEW.unit_cost_at_time);
    WHEN 'monthly_payroll_settlements' THEN
        affected_id := NEW.settlement_id;
        event_action := 'PAYROLL_SETTLEMENT_POSTED';
        after_values := jsonb_build_object(
            'employee_id', NEW.employee_id,
            'settlement_period', NEW.settlement_period,
            'base_salary_paid', NEW.base_salary_paid,
            'total_piecework_earned', NEW.total_piecework_earned,
            'advances_deducted', NEW.advances_deducted,
            'net_payout', NEW.net_payout);
    WHEN 'custom_quotations' THEN
        IF TG_OP IN ('UPDATE', 'DELETE') THEN
            affected_id := OLD.quotation_id;
            before_values := jsonb_build_object(
                'quotation_number', OLD.quotation_number,
                'furniture_category', OLD.furniture_category,
                'timber_type', OLD.timber_type,
                'quantity', OLD.quantity,
                'profit_percent', OLD.profit_percent,
                'tax_percent', OLD.tax_percent,
                'discount_percent', OLD.discount_percent,
                'suggested_selling_price', OLD.suggested_selling_price,
                'agreed_price', OLD.agreed_price,
                'quotation_status', OLD.quotation_status);
        END IF;
        IF TG_OP IN ('INSERT', 'UPDATE') THEN
            affected_id := NEW.quotation_id;
            after_values := jsonb_build_object(
                'quotation_number', NEW.quotation_number,
                'furniture_category', NEW.furniture_category,
                'timber_type', NEW.timber_type,
                'quantity', NEW.quantity,
                'profit_percent', NEW.profit_percent,
                'tax_percent', NEW.tax_percent,
                'discount_percent', NEW.discount_percent,
                'suggested_selling_price', NEW.suggested_selling_price,
                'agreed_price', NEW.agreed_price,
                'quotation_status', NEW.quotation_status);
        END IF;
        IF TG_OP = 'INSERT' THEN
            event_action := 'CUSTOM_ORDER_CREATED';
        ELSIF TG_OP = 'UPDATE' THEN
            IF OLD.quotation_status IS DISTINCT FROM 'CANCELLED' AND NEW.quotation_status = 'CANCELLED' THEN
                event_action := 'CUSTOM_ORDER_CANCELLED';
            ELSE
                event_action := 'CUSTOM_ORDER_UPDATED';
            END IF;
        ELSIF TG_OP = 'DELETE' THEN
            IF OLD.quotation_status = 'DRAFT' THEN
                event_action := 'CUSTOM_ORDER_DRAFT_DELETED';
            ELSE
                event_action := 'CUSTOM_ORDER_EXPIRED_PURGED';
            END IF;
        END IF;
    WHEN 'quotation_discount_settings' THEN
        affected_id := NEW.settings_id;
        event_action := 'QUOTATION_PRICING_POLICY_UPDATED';
        IF TG_OP = 'UPDATE' THEN
            before_values := jsonb_build_object(
                'default_profit_percent', OLD.default_profit_percent,
                'default_discount_percent', OLD.default_discount_percent,
                'assistant_max_delta_percent', OLD.assistant_max_delta_percent);
        END IF;
        after_values := jsonb_build_object(
            'default_profit_percent', NEW.default_profit_percent,
            'default_discount_percent', NEW.default_discount_percent,
            'assistant_max_delta_percent', NEW.assistant_max_delta_percent);
    ELSE
        RAISE EXCEPTION 'Unsupported audit table: %', TG_TABLE_NAME;
    END CASE;

    IF TG_OP = 'UPDATE' AND before_values = after_values THEN
        RETURN NULL;
    END IF;

    -- NULL means no authenticated actor was supplied (including initial setup and 7-day auto-purge).
    INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, old_values, new_values)
    VALUES (NULLIF(current_setting('app.current_user_id', true), '')::integer,
        event_action, TG_TABLE_NAME, affected_id, before_values, after_values);
    RETURN NULL; -- AFTER row trigger
END;
$$;

CREATE OR REPLACE TRIGGER trg_custom_quotations_audit
AFTER INSERT OR UPDATE OR DELETE ON public.custom_quotations
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_quotation_discount_settings_audit
AFTER INSERT OR UPDATE ON public.quotation_discount_settings
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

COMMIT;
