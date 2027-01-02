-- ============================================================================
-- Migration 027: Workshop Finishing & Delivery (Member 4: D.S.S. Nayakasena)
-- Stages 3–6: Cushioning/Upholstery, Sanding/Spray Polishing, Quality Inspection, Delivery
-- Compatible and idempotent against existing woodflow_db schema & triggers.
-- ============================================================================

BEGIN;

-- 1. Ensure production_jobs has updated_at column without altering existing Stage columns/checks
ALTER TABLE public.production_jobs
    ADD COLUMN IF NOT EXISTS updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP;

-- 2. Multi-row per-stage finishing & QC/rework history (finishing_logs has UNIQUE(job_id) summary)
CREATE TABLE IF NOT EXISTS public.finishing_stage_history (
    history_id SERIAL PRIMARY KEY,
    job_id INT NOT NULL REFERENCES public.production_jobs(job_id) ON DELETE CASCADE,
    stage VARCHAR(30) NOT NULL CHECK (stage IN (
        'TIMBER_CUTTING_FRAMEWORK',
        'CUSHIONING_UPHOLSTERY',
        'SANDING_SPRAY_POLISHING',
        'QUALITY_INSPECTION',
        'DELIVERY'
    )),
    assigned_worker_id INT NULL,
    status VARCHAR(20) NOT NULL DEFAULT 'IN_PROGRESS'
        CHECK (status IN ('IN_PROGRESS', 'PASSED', 'FAILED', 'REWORK')),
    qc_passed BOOLEAN NULL,
    notes TEXT,
    logged_by INT NULL REFERENCES public.users(user_id) ON DELETE SET NULL,
    logged_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_finishing_stage_history_job
    ON public.finishing_stage_history (job_id, logged_at DESC, history_id DESC);

-- 3. Delivery Schedules table
CREATE TABLE IF NOT EXISTS public.delivery_schedules (
    delivery_id SERIAL PRIMARY KEY,
    job_id INT NOT NULL UNIQUE REFERENCES public.production_jobs(job_id) ON DELETE CASCADE,
    customer_address TEXT NOT NULL,
    customer_phone VARCHAR(20) NOT NULL,
    scheduled_date DATE NOT NULL,
    driver_name VARCHAR(100) NOT NULL,
    lorry_number VARCHAR(30) NULL,
    delivery_status VARCHAR(20) NOT NULL DEFAULT 'SCHEDULED'
        CHECK (delivery_status IN ('SCHEDULED', 'IN_TRANSIT', 'DELIVERED')),
    balance_due NUMERIC(12,2) NOT NULL DEFAULT 0.00 CHECK (balance_due >= 0),
    final_balance_collected BOOLEAN NOT NULL DEFAULT FALSE,
    delivered_at TIMESTAMPTZ NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_delivery_schedules_date_status
    ON public.delivery_schedules (scheduled_date, delivery_status);

-- 4. Drop legacy INT-based procedure if it was ever created
DROP PROCEDURE IF EXISTS public.sp_advance_finishing_stage(INT, INT, INT, VARCHAR, TEXT, BOOLEAN);

-- 5. Stored Procedure: Atomic Stage Transition & QC Pass/Fail Rework Logic
CREATE OR REPLACE PROCEDURE public.sp_advance_finishing_stage(
    p_job_id INT,
    p_target_stage VARCHAR(30),
    p_worker_id INT,
    p_status VARCHAR(20),
    p_notes TEXT DEFAULT NULL,
    p_qc_passed BOOLEAN DEFAULT NULL
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_current_stage VARCHAR(30);
    v_actor_id INT;
    v_tracking_id INT;
    v_tracking_stage VARCHAR(40);
BEGIN
    SELECT current_stage INTO v_current_stage
    FROM public.production_jobs
    WHERE job_id = p_job_id
    FOR UPDATE;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'Production job % not found.', p_job_id;
    END IF;

    IF v_current_stage = 'DESIGN_APPROVAL' THEN
        RAISE EXCEPTION 'Job % is still in DESIGN_APPROVAL. Complete Stages 1-2 first.', p_job_id;
    END IF;

    IF p_target_stage NOT IN (
        'CUSHIONING_UPHOLSTERY',
        'SANDING_SPRAY_POLISHING',
        'QUALITY_INSPECTION',
        'DELIVERY'
    ) THEN
        RAISE EXCEPTION 'Invalid finishing target stage: %.', p_target_stage;
    END IF;

    IF p_status NOT IN ('IN_PROGRESS', 'PASSED', 'FAILED', 'REWORK') THEN
        RAISE EXCEPTION 'Invalid finishing status: %.', p_status;
    END IF;

    -- Enforce sequential progression or QC failure rework rollback (Stage 5 -> Stage 3 or Stage 4)
    IF p_status = 'FAILED' AND v_current_stage = 'QUALITY_INSPECTION' THEN
        IF p_target_stage NOT IN ('CUSHIONING_UPHOLSTERY', 'SANDING_SPRAY_POLISHING') THEN
            RAISE EXCEPTION 'QC failure rework must route back to CUSHIONING_UPHOLSTERY or SANDING_SPRAY_POLISHING.';
        END IF;
    ELSIF p_target_stage = v_current_stage THEN
        -- Allow logging status/QC note on current stage
        NULL;
    ELSIF NOT (
        (v_current_stage = 'TIMBER_CUTTING_FRAMEWORK' AND p_target_stage = 'CUSHIONING_UPHOLSTERY') OR
        (v_current_stage = 'CUSHIONING_UPHOLSTERY' AND p_target_stage = 'SANDING_SPRAY_POLISHING') OR
        (v_current_stage = 'SANDING_SPRAY_POLISHING' AND p_target_stage = 'QUALITY_INSPECTION') OR
        (v_current_stage = 'QUALITY_INSPECTION' AND p_target_stage = 'DELIVERY')
    ) THEN
        RAISE EXCEPTION 'Cannot transition job % from % to %.', p_job_id, v_current_stage, p_target_stage;
    END IF;

    v_actor_id := NULLIF(current_setting('app.current_user_id', true), '')::INT;

    -- Append multi-row stage history entry
    INSERT INTO public.finishing_stage_history (
        job_id, stage, assigned_worker_id, status, qc_passed, notes, logged_by
    ) VALUES (
        p_job_id, p_target_stage, p_worker_id, p_status, p_qc_passed, p_notes, v_actor_id
    );

    -- Upsert 1-row summary in finishing_logs
    INSERT INTO public.finishing_logs (
        job_id,
        cushioning_done,
        cushioning_date,
        spray_polish_done,
        spray_polish_date,
        quality_passed,
        inspection_notes
    ) VALUES (
        p_job_id,
        (p_target_stage IN ('SANDING_SPRAY_POLISHING', 'QUALITY_INSPECTION', 'DELIVERY') AND p_status <> 'FAILED'),
        CASE WHEN p_target_stage IN ('SANDING_SPRAY_POLISHING', 'QUALITY_INSPECTION', 'DELIVERY') AND p_status <> 'FAILED'
             THEN CURRENT_TIMESTAMP ELSE NULL END,
        (p_target_stage IN ('QUALITY_INSPECTION', 'DELIVERY') AND p_status <> 'FAILED'),
        CASE WHEN p_target_stage IN ('QUALITY_INSPECTION', 'DELIVERY') AND p_status <> 'FAILED'
             THEN CURRENT_TIMESTAMP ELSE NULL END,
        COALESCE(p_qc_passed, FALSE),
        p_notes
    )
    ON CONFLICT (job_id) DO UPDATE SET
        cushioning_done = CASE
            WHEN p_status = 'FAILED' AND p_target_stage = 'CUSHIONING_UPHOLSTERY' THEN FALSE
            WHEN p_target_stage IN ('SANDING_SPRAY_POLISHING', 'QUALITY_INSPECTION', 'DELIVERY') AND p_status <> 'FAILED' THEN TRUE
            ELSE public.finishing_logs.cushioning_done
        END,
        cushioning_date = CASE
            WHEN p_target_stage IN ('SANDING_SPRAY_POLISHING', 'QUALITY_INSPECTION', 'DELIVERY') AND p_status <> 'FAILED'
                THEN COALESCE(public.finishing_logs.cushioning_date, CURRENT_TIMESTAMP)
            ELSE public.finishing_logs.cushioning_date
        END,
        spray_polish_done = CASE
            WHEN p_status = 'FAILED' AND p_target_stage IN ('CUSHIONING_UPHOLSTERY', 'SANDING_SPRAY_POLISHING') THEN FALSE
            WHEN p_target_stage IN ('QUALITY_INSPECTION', 'DELIVERY') AND p_status <> 'FAILED' THEN TRUE
            ELSE public.finishing_logs.spray_polish_done
        END,
        spray_polish_date = CASE
            WHEN p_target_stage IN ('QUALITY_INSPECTION', 'DELIVERY') AND p_status <> 'FAILED'
                THEN COALESCE(public.finishing_logs.spray_polish_date, CURRENT_TIMESTAMP)
            ELSE public.finishing_logs.spray_polish_date
        END,
        quality_passed = CASE
            WHEN p_status = 'FAILED' THEN FALSE
            WHEN p_qc_passed IS NOT NULL THEN p_qc_passed
            ELSE public.finishing_logs.quality_passed
        END,
        inspection_notes = COALESCE(p_notes, public.finishing_logs.inspection_notes);

    -- Update parent production_jobs row (fires trg_validate_framework_signoff and trg_log_stage_change)
    UPDATE public.production_jobs
    SET current_stage = p_target_stage,
        is_completed = CASE WHEN p_target_stage = 'DELIVERY' THEN TRUE ELSE is_completed END,
        updated_at = CURRENT_TIMESTAMP
    WHERE job_id = p_job_id;

    -- Sync linked order_tracking row if present
    IF to_regclass('public.order_tracking') IS NOT NULL THEN
        SELECT tracking_id, current_stage
        INTO v_tracking_id, v_tracking_stage
        FROM public.order_tracking
        WHERE production_job_id = p_job_id
          AND current_stage <> 'CANCELLED';

        IF v_tracking_id IS NOT NULL THEN
            IF p_target_stage IN ('CUSHIONING_UPHOLSTERY', 'SANDING_SPRAY_POLISHING', 'QUALITY_INSPECTION')
               AND v_tracking_stage <> 'SPRAY_FINISHING' THEN
                UPDATE public.order_tracking
                SET current_stage = 'SPRAY_FINISHING',
                    current_location = 'WORKSHOP',
                    updated_at = CURRENT_TIMESTAMP
                WHERE tracking_id = v_tracking_id;

                INSERT INTO public.order_tracking_history (
                    tracking_id, event_type, from_stage, to_stage, location, note, changed_by
                ) VALUES (
                    v_tracking_id, 'STAGE_UPDATE', v_tracking_stage, 'SPRAY_FINISHING', 'WORKSHOP',
                    COALESCE(p_notes, 'Workshop finishing stage updated: ' || p_target_stage), v_actor_id
                );
            ELSIF p_target_stage = 'DELIVERY' AND v_tracking_stage <> 'DELIVERED' THEN
                UPDATE public.order_tracking
                SET current_stage = 'DELIVERED',
                    current_location = 'DELIVERED',
                    updated_at = CURRENT_TIMESTAMP
                WHERE tracking_id = v_tracking_id;

                INSERT INTO public.order_tracking_history (
                    tracking_id, event_type, from_stage, to_stage, location, note, changed_by
                ) VALUES (
                    v_tracking_id, 'STAGE_UPDATE', v_tracking_stage, 'DELIVERED', 'DELIVERED',
                    COALESCE(p_notes, 'Job moved to DELIVERY.'), v_actor_id
                );
            END IF;
        END IF;
    END IF;
END;
$$;

-- 6. Trigger: Auto-update delivered_at & move job to DELIVERY on delivery completion
CREATE OR REPLACE FUNCTION public.fn_on_delivery_completed()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
DECLARE
    v_actor_id INT;
    v_tracking_id INT;
    v_tracking_stage VARCHAR(40);
BEGIN
    IF NEW.delivery_status = 'DELIVERED' AND OLD.delivery_status IS DISTINCT FROM 'DELIVERED' THEN
        IF NEW.final_balance_collected = FALSE AND NEW.balance_due > 0 THEN
            RAISE EXCEPTION 'Cannot mark job % as DELIVERED until the remaining balance of LKR % is collected.',
                NEW.job_id, NEW.balance_due;
        END IF;

        NEW.delivered_at := COALESCE(NEW.delivered_at, CURRENT_TIMESTAMP);
        NEW.updated_at := CURRENT_TIMESTAMP;
        v_actor_id := NULLIF(current_setting('app.current_user_id', true), '')::INT;

        UPDATE public.production_jobs
        SET current_stage = 'DELIVERY',
            is_completed = TRUE,
            updated_at = CURRENT_TIMESTAMP
        WHERE job_id = NEW.job_id;

        INSERT INTO public.finishing_logs (
            job_id, quality_passed, inspection_notes, delivery_date, delivery_lorry_no, balance_collected_at_door
        ) VALUES (
            NEW.job_id,
            TRUE,
            'Doorstep handover completed by driver: ' || NEW.driver_name,
            NEW.delivered_at,
            LEFT(COALESCE(NEW.lorry_number, ''), 20),
            CASE WHEN NEW.final_balance_collected THEN NEW.balance_due ELSE 0.00 END
        )
        ON CONFLICT (job_id) DO UPDATE SET
            quality_passed = TRUE,
            inspection_notes = 'Doorstep handover completed by driver: ' || NEW.driver_name,
            delivery_date = NEW.delivered_at,
            delivery_lorry_no = LEFT(COALESCE(NEW.lorry_number, ''), 20),
            balance_collected_at_door = CASE WHEN NEW.final_balance_collected THEN NEW.balance_due ELSE 0.00 END;

        INSERT INTO public.finishing_stage_history (
            job_id, stage, status, qc_passed, notes, logged_by
        ) VALUES (
            NEW.job_id, 'DELIVERY', 'PASSED', TRUE,
            'Doorstep handover completed by driver: ' || NEW.driver_name, v_actor_id
        );

        IF to_regclass('public.order_tracking') IS NOT NULL THEN
            SELECT tracking_id, current_stage
            INTO v_tracking_id, v_tracking_stage
            FROM public.order_tracking
            WHERE production_job_id = NEW.job_id
              AND current_stage NOT IN ('DELIVERED', 'CANCELLED');

            IF v_tracking_id IS NOT NULL THEN
                UPDATE public.order_tracking
                SET current_stage = 'DELIVERED',
                    current_location = 'DELIVERED',
                    updated_at = CURRENT_TIMESTAMP
                WHERE tracking_id = v_tracking_id;

                INSERT INTO public.order_tracking_history (
                    tracking_id, event_type, from_stage, to_stage, location, note, changed_by
                ) VALUES (
                    v_tracking_id, 'STAGE_UPDATE', v_tracking_stage, 'DELIVERED', 'DELIVERED',
                    'Delivered by driver: ' || NEW.driver_name, v_actor_id
                );
            END IF;
        END IF;
    END IF;

    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_on_delivery_completed ON public.delivery_schedules;
CREATE TRIGGER trg_on_delivery_completed
BEFORE UPDATE ON public.delivery_schedules
FOR EACH ROW
EXECUTE FUNCTION public.fn_on_delivery_completed();

-- 7. View: Fast Retrieval for Finishing Kanban Board (Stage 2 Ready -> Stage 6 Delivery)
DROP VIEW IF EXISTS public.vw_finishing_kanban;
CREATE OR REPLACE VIEW public.vw_finishing_kanban AS
SELECT
    pj.job_id,
    pj.job_ticket_no,
    pj.order_id,
    pj.furniture_type,
    pj.timber_type,
    pj.customer_name,
    pj.priority,
    pj.current_stage,
    pj.target_delivery_date,
    pj.is_completed,
    fsh.history_id AS latest_history_id,
    fsh.status AS latest_status,
    fsh.assigned_worker_id,
    COALESCE(fsh.qc_passed, fl.quality_passed) AS qc_passed,
    COALESCE(fsh.notes, fl.inspection_notes) AS latest_notes,
    fsh.logged_at AS last_stage_update,
    ds.delivery_id,
    ds.scheduled_date,
    ds.driver_name,
    ds.lorry_number,
    ds.delivery_status,
    ds.balance_due,
    ds.final_balance_collected
FROM public.production_jobs pj
LEFT JOIN LATERAL (
    SELECT h.history_id, h.status, h.assigned_worker_id, h.qc_passed, h.notes, h.logged_at
    FROM public.finishing_stage_history h
    WHERE h.job_id = pj.job_id
    ORDER BY h.logged_at DESC, h.history_id DESC
    LIMIT 1
) fsh ON TRUE
LEFT JOIN public.finishing_logs fl ON fl.job_id = pj.job_id
LEFT JOIN public.delivery_schedules ds ON ds.job_id = pj.job_id
WHERE pj.current_stage IN (
    'TIMBER_CUTTING_FRAMEWORK',
    'CUSHIONING_UPHOLSTERY',
    'SANDING_SPRAY_POLISHING',
    'QUALITY_INSPECTION',
    'DELIVERY'
)
ORDER BY pj.target_delivery_date ASC NULLS LAST, pj.job_id ASC;

-- 8. Idempotent Seed Data for Finishing Kanban Board (order_id = NULL, valid job_ticket_no)
DO $$
DECLARE
    v_emp_id INT;
    v_job_id INT;
BEGIN
    SELECT employee_id INTO v_emp_id FROM public.employees LIMIT 1;
    v_emp_id := COALESCE(v_emp_id, 1);

    INSERT INTO public.production_jobs (
        job_ticket_no, order_id, furniture_type, timber_type, current_stage,
        target_delivery_date, customer_name, priority
    ) VALUES
        ('JOB-FIN-001', NULL, 'King Size Teak Bed', 'Teak', 'TIMBER_CUTTING_FRAMEWORK', CURRENT_DATE + 10, 'Saman Kumara', 'HIGH'),
        ('JOB-FIN-002', NULL, '6-Seater Dining Table Set', 'Mahogany', 'CUSHIONING_UPHOLSTERY', CURRENT_DATE + 7, 'Nimali Fernando', 'NORMAL'),
        ('JOB-FIN-003', NULL, '3-Door Wardrobe', 'Nadun', 'SANDING_SPRAY_POLISHING', CURRENT_DATE + 4, 'Ruwan Perera', 'URGENT'),
        ('JOB-FIN-004', NULL, 'Custom Pantry Cupboard', 'Teak', 'QUALITY_INSPECTION', CURRENT_DATE + 2, 'Dilani Silva', 'NORMAL')
    ON CONFLICT (job_ticket_no) DO NOTHING;

    -- Ensure JOB-FIN-001 has completed framework sign-off so Stage 2 -> 3 handover trigger passes
    SELECT job_id INTO v_job_id FROM public.production_jobs WHERE job_ticket_no = 'JOB-FIN-001';
    IF v_job_id IS NOT NULL THEN
        INSERT INTO public.framework_logs (
            job_id, design_approved, design_approved_date, timber_cut_date, framework_completed_date,
            cutting_checklist_completed, jointing_checklist_completed, assembly_checklist_completed, lead_carpenter_id
        ) VALUES (
            v_job_id, TRUE, NOW() - INTERVAL '4 days', NOW() - INTERVAL '2 days', NOW() - INTERVAL '1 day',
            TRUE, TRUE, TRUE, v_emp_id
        )
        ON CONFLICT (job_id) DO NOTHING;
    END IF;

    -- Seed JOB-FIN-002 finishing summary & history
    SELECT job_id INTO v_job_id FROM public.production_jobs WHERE job_ticket_no = 'JOB-FIN-002';
    IF v_job_id IS NOT NULL THEN
        INSERT INTO public.finishing_logs (job_id, cushioning_done, inspection_notes)
        VALUES (v_job_id, FALSE, 'High-density foam padding underway.')
        ON CONFLICT (job_id) DO NOTHING;

        IF NOT EXISTS (SELECT 1 FROM public.finishing_stage_history WHERE job_id = v_job_id) THEN
            INSERT INTO public.finishing_stage_history (job_id, stage, assigned_worker_id, status, notes)
            VALUES (v_job_id, 'CUSHIONING_UPHOLSTERY', v_emp_id, 'IN_PROGRESS', 'High-density foam padding underway.');
        END IF;
    END IF;

    -- Seed JOB-FIN-003 finishing summary & history
    SELECT job_id INTO v_job_id FROM public.production_jobs WHERE job_ticket_no = 'JOB-FIN-003';
    IF v_job_id IS NOT NULL THEN
        INSERT INTO public.finishing_logs (job_id, cushioning_done, cushioning_date, spray_polish_done, inspection_notes)
        VALUES (v_job_id, TRUE, NOW() - INTERVAL '2 days', FALSE, 'First sealer coat applied; ready for clear lacquer.')
        ON CONFLICT (job_id) DO NOTHING;

        IF NOT EXISTS (SELECT 1 FROM public.finishing_stage_history WHERE job_id = v_job_id) THEN
            INSERT INTO public.finishing_stage_history (job_id, stage, assigned_worker_id, status, notes)
            VALUES (v_job_id, 'SANDING_SPRAY_POLISHING', v_emp_id, 'IN_PROGRESS', 'First sealer coat applied; ready for clear lacquer.');
        END IF;
    END IF;

    -- Seed JOB-FIN-004 finishing summary & history
    SELECT job_id INTO v_job_id FROM public.production_jobs WHERE job_ticket_no = 'JOB-FIN-004';
    IF v_job_id IS NOT NULL THEN
        INSERT INTO public.finishing_logs (job_id, cushioning_done, cushioning_date, spray_polish_done, spray_polish_date, quality_passed, inspection_notes)
        VALUES (v_job_id, TRUE, NOW() - INTERVAL '3 days', TRUE, NOW() - INTERVAL '1 day', FALSE, 'Pending foreman squareness and finish check.')
        ON CONFLICT (job_id) DO NOTHING;

        IF NOT EXISTS (SELECT 1 FROM public.finishing_stage_history WHERE job_id = v_job_id) THEN
            INSERT INTO public.finishing_stage_history (job_id, stage, assigned_worker_id, status, notes)
            VALUES (v_job_id, 'QUALITY_INSPECTION', v_emp_id, 'IN_PROGRESS', 'Pending foreman squareness and finish check.');
        END IF;
    END IF;
END $$;

COMMIT;
