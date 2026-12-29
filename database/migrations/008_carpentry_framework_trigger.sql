-- Migration 008: Framework Sign-Off Trigger & Carpentry Staging (Member 3: P Kukarakshan)
-- Enforces validation before production jobs move beyond Stage 2 (TIMBER_CUTTING_FRAMEWORK)

CREATE OR REPLACE FUNCTION fn_trg_validate_framework_signoff()
RETURNS TRIGGER AS $$
DECLARE
    v_framework RECORD;
BEGIN
    -- Only validate when transitioning OUT of Stages 1 or 2 to downstream finishing stages (Stage 3, 4, 5, 6)
    IF OLD.current_stage IN ('DESIGN_APPROVAL', 'TIMBER_CUTTING_FRAMEWORK') 
       AND NEW.current_stage IN ('CUSHIONING_UPHOLSTERY', 'SANDING_SPRAY_POLISHING', 'QUALITY_INSPECTION', 'DELIVERY', 'COMPLETED') THEN
       
        SELECT * INTO v_framework FROM framework_logs WHERE job_id = NEW.job_id;
        
        IF NOT FOUND THEN
            RAISE EXCEPTION 'Cannot advance job % to %: No framework tracking log exists.', NEW.job_ticket_no, NEW.current_stage;
        END IF;

        IF v_framework.design_approved IS NOT TRUE THEN
            RAISE EXCEPTION 'Cannot advance job % to %: Stage 1 Design Approval is mandatory before handover.', NEW.job_ticket_no, NEW.current_stage;
        END IF;

        IF v_framework.lead_carpenter_id IS NULL THEN
            RAISE EXCEPTION 'Cannot advance job % to %: Lead carpenter must be assigned.', NEW.job_ticket_no, NEW.current_stage;
        END IF;

        IF v_framework.framework_completed_date IS NULL THEN
            RAISE EXCEPTION 'Cannot advance job % to %: Framework completion sign-off date is required.', NEW.job_ticket_no, NEW.current_stage;
        END IF;
    END IF;

    -- Also validate moving from Stage 1 directly to Stage 2
    IF OLD.current_stage = 'DESIGN_APPROVAL' AND NEW.current_stage = 'TIMBER_CUTTING_FRAMEWORK' THEN
        SELECT * INTO v_framework FROM framework_logs WHERE job_id = NEW.job_id;
        IF FOUND AND v_framework.design_approved IS NOT TRUE THEN
            RAISE EXCEPTION 'Cannot advance job % to Timber Cutting: Design approval is required.', NEW.job_ticket_no;
        END IF;
    END IF;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_validate_framework_signoff ON production_jobs;
CREATE TRIGGER trg_validate_framework_signoff
BEFORE UPDATE OF current_stage ON production_jobs
FOR EACH ROW
EXECUTE FUNCTION fn_trg_validate_framework_signoff();

-- Ensure framework_logs has additional helpful fields for checklists and specs
ALTER TABLE framework_logs 
ADD COLUMN IF NOT EXISTS timber_requirements_notes TEXT,
ADD COLUMN IF NOT EXISTS estimated_board_feet DECIMAL(10,2) DEFAULT 0.00,
ADD COLUMN IF NOT EXISTS cutting_checklist_completed BOOLEAN DEFAULT FALSE,
ADD COLUMN IF NOT EXISTS jointing_checklist_completed BOOLEAN DEFAULT FALSE,
ADD COLUMN IF NOT EXISTS assembly_checklist_completed BOOLEAN DEFAULT FALSE;

-- Also ensure production_jobs has customer_name, priority and dimensions for UI fidelity
ALTER TABLE production_jobs
ADD COLUMN IF NOT EXISTS customer_name VARCHAR(100) DEFAULT 'Walk-in Workshop Customer',
ADD COLUMN IF NOT EXISTS priority VARCHAR(20) DEFAULT 'NORMAL', -- 'NORMAL', 'HIGH', 'URGENT'
ADD COLUMN IF NOT EXISTS dimensions_spec VARCHAR(100) DEFAULT 'Standard Dimensions',
ADD COLUMN IF NOT EXISTS design_notes TEXT;

-- Seed demonstration jobs for Stages 1 and 2 if none exist
DO $$
DECLARE
    v_job_id INT;
    v_emp_id INT;
BEGIN
    SELECT employee_id INTO v_emp_id FROM employees LIMIT 1;

    IF NOT EXISTS (SELECT 1 FROM production_jobs WHERE job_ticket_no = 'JOB-2611-001') THEN
        INSERT INTO production_jobs (job_ticket_no, furniture_type, timber_type, current_stage, customer_name, priority, dimensions_spec, design_notes)
        VALUES ('JOB-2611-001', 'King Size Teak Bed', 'Teak', 'DESIGN_APPROVAL', 'Saman Kumara', 'URGENT', '72" x 78" x 45"', '3D headboard curve with mortise jointing')
        RETURNING job_id INTO v_job_id;

        INSERT INTO framework_logs (job_id, design_approved, timber_requirements_notes, estimated_board_feet, lead_carpenter_id)
        VALUES (v_job_id, FALSE, 'Teak 2"x4" planks (45 bd.ft)', 45.00, v_emp_id);
    END IF;

    IF NOT EXISTS (SELECT 1 FROM production_jobs WHERE job_ticket_no = 'JOB-2611-002') THEN
        INSERT INTO production_jobs (job_ticket_no, furniture_type, timber_type, current_stage, customer_name, priority, dimensions_spec, design_notes)
        VALUES ('JOB-2611-002', '3-Door Mahogany Wardrobe', 'Mahogany', 'TIMBER_CUTTING_FRAMEWORK', 'Dr. Nimal Perera', 'NORMAL', '78" x 60" x 24"', 'Internal shelves with bevelled panel framing')
        RETURNING job_id INTO v_job_id;

        INSERT INTO framework_logs (job_id, design_approved, design_approved_date, timber_cut_date, timber_requirements_notes, estimated_board_feet, cutting_checklist_completed, jointing_checklist_completed, lead_carpenter_id)
        VALUES (v_job_id, TRUE, NOW() - INTERVAL '2 days', NOW() - INTERVAL '1 day', 'Mahogany 1"x6" planks (65 bd.ft)', 65.00, TRUE, TRUE, v_emp_id);
    END IF;

    IF NOT EXISTS (SELECT 1 FROM production_jobs WHERE job_ticket_no = 'JOB-2611-003') THEN
        INSERT INTO production_jobs (job_ticket_no, furniture_type, timber_type, current_stage, customer_name, priority, dimensions_spec, design_notes)
        VALUES ('JOB-2611-003', 'Nadun 6-Seater Dining Table', 'Nadun', 'TIMBER_CUTTING_FRAMEWORK', 'Kumari Silva', 'HIGH', '72" x 36" x 30"', 'Solid slab top with square profile legs')
        RETURNING job_id INTO v_job_id;

        INSERT INTO framework_logs (job_id, design_approved, design_approved_date, timber_requirements_notes, estimated_board_feet, lead_carpenter_id)
        VALUES (v_job_id, TRUE, NOW() - INTERVAL '1 day', 'Nadun 3"x3" legs, 2" top (55 bd.ft)', 55.00, v_emp_id);
    END IF;
END $$;
