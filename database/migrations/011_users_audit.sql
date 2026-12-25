BEGIN;

-- Phase 1 configuration: users.user_id is the entity key. Only the fields
-- explicitly listed below are copied. Add a separate branch for future tables.
CREATE OR REPLACE FUNCTION public.fn_audit_changes() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE
    affected_id integer;
    before_values jsonb;
    after_values jsonb;
BEGIN
    IF TG_TABLE_SCHEMA <> 'public' OR TG_TABLE_NAME <> 'users' THEN
        RAISE EXCEPTION 'Unsupported audit table: %.%', TG_TABLE_SCHEMA, TG_TABLE_NAME;
    END IF;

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
    IF TG_OP = 'UPDATE' AND before_values = after_values THEN
        RETURN NULL;
    END IF;

    -- NULL means no authenticated actor was supplied (including initial setup).
    INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, old_values, new_values)
    VALUES (NULLIF(current_setting('app.current_user_id', true), '')::integer,
        TG_OP, TG_TABLE_NAME, affected_id, before_values, after_values);
    RETURN NULL; -- AFTER row trigger
END;
$$;

CREATE OR REPLACE TRIGGER trg_users_audit_changes
AFTER INSERT OR UPDATE ON public.users
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

COMMIT;
