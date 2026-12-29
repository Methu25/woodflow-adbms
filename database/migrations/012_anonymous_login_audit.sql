BEGIN;

-- A rejected sign-in identifies neither an actor nor an affected account.
ALTER TABLE public.audit_logs
    ALTER COLUMN entity_id DROP NOT NULL,
    ADD CONSTRAINT audit_logs_anonymous_login_target CHECK (
        entity_id IS NOT NULL OR
        (action = 'LOGIN_FAILED' AND entity_name = 'authentication' AND user_id IS NULL)
    );

COMMIT;
