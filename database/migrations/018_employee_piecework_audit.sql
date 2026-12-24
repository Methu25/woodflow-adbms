-- Phase 5 uses the Phase 2A triggers. Check their presence on existing
-- installations without replaying payroll or auditing employee seed data.
BEGIN READ ONLY;

DO $$
DECLARE
    required record;
BEGIN
    FOR required IN
        SELECT * FROM (VALUES
            ('public.worker_advances'::regclass, 'trg_worker_advances_audit'),
            ('public.monthly_payroll_settlements'::regclass, 'trg_monthly_payroll_settlements_audit')
        ) AS dependencies(relation_id, trigger_name)
    LOOP
        IF NOT EXISTS (
            SELECT FROM pg_catalog.pg_trigger
            WHERE tgrelid = required.relation_id AND tgname = required.trigger_name
              AND tgfoid = 'public.fn_audit_changes()'::regprocedure
              AND tgenabled IN ('O', 'A') AND NOT tgisinternal
        ) THEN
            RAISE EXCEPTION 'Missing or inactive centralized audit trigger % on %',
                required.trigger_name, required.relation_id;
        END IF;
    END LOOP;
END;
$$;

COMMIT;
