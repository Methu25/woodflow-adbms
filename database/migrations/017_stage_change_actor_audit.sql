-- Replace the function in place; the existing trigger keeps its binding.
BEGIN;

CREATE OR REPLACE FUNCTION public.fn_trg_log_stage_change()
RETURNS TRIGGER AS $$
BEGIN
    IF OLD.current_stage IS DISTINCT FROM NEW.current_stage THEN
        -- Missing or cleared transaction context leaves legacy and automatic actions unattributed.
        INSERT INTO public.audit_logs (
            user_id, action, entity_name, entity_id, old_values, new_values
        ) VALUES (
            NULLIF(current_setting('app.current_user_id', true), '')::integer,
            'STAGE_CHANGE', 'production_jobs', NEW.job_id,
            jsonb_build_object('stage', OLD.current_stage),
            jsonb_build_object('stage', NEW.current_stage)
        );
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

COMMIT;
