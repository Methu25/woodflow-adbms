
-- 1. MOCK PARENT TABLE (From Member 3 — Skip when integrating)
CREATE TABLE IF NOT EXISTS production_jobs (
    job_id SERIAL PRIMARY KEY,
    order_id INT NOT NULL,
    furniture_item VARCHAR(120) NOT NULL DEFAULT 'Custom Furniture',
    wood_type VARCHAR(50) NOT NULL DEFAULT 'Teak',
    current_stage INT NOT NULL CHECK (current_stage BETWEEN 1 AND 6),
    target_delivery_date DATE NOT NULL,
    updated_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- 2. CORE MODULE 4 TABLES
CREATE TABLE IF NOT EXISTS finishing_logs (
    finishing_id SERIAL PRIMARY KEY,
    job_id INT NOT NULL REFERENCES production_jobs(job_id) ON DELETE CASCADE,
    stage INT NOT NULL CHECK (stage BETWEEN 3 AND 6),
    assigned_worker_id INT NULL, -- Links to Member 7's employees table upon integration
    status VARCHAR(20) NOT NULL DEFAULT 'IN_PROGRESS'
        CHECK (status IN ('IN_PROGRESS', 'PASSED', 'FAILED', 'REWORK')),
    qc_passed BOOLEAN NULL,
    notes TEXT,
    logged_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS delivery_schedules (
    delivery_id SERIAL PRIMARY KEY,
    job_id INT NOT NULL UNIQUE REFERENCES production_jobs(job_id) ON DELETE CASCADE,
    customer_address TEXT NOT NULL,
    customer_phone VARCHAR(20) NOT NULL,
    scheduled_date DATE NOT NULL,
    driver_name VARCHAR(100) NOT NULL,
    lorry_number VARCHAR(30) NULL,
    delivery_status VARCHAR(20) NOT NULL DEFAULT 'SCHEDULED'
        CHECK (delivery_status IN ('SCHEDULED', 'IN_TRANSIT', 'DELIVERED')),
    balance_due NUMERIC(12,2) NOT NULL DEFAULT 0.00 CHECK (balance_due >= 0),
    final_balance_collected BOOLEAN NOT NULL DEFAULT FALSE,
    delivered_at TIMESTAMP NULL
);

-- 3. INDEXES (For fast Kanban & delivery queue lookups)
CREATE INDEX IF NOT EXISTS idx_finishing_logs_job_stage
    ON finishing_logs (job_id, stage, logged_at DESC);

CREATE INDEX IF NOT EXISTS idx_delivery_schedules_date_status
    ON delivery_schedules (scheduled_date, delivery_status);

-- 4. STORED PROCEDURE: Atomic Stage Transition & QC Pass/Fail Logic
CREATE OR REPLACE PROCEDURE sp_advance_finishing_stage(
    p_job_id INT,
    p_target_stage INT,
    p_worker_id INT,
    p_status VARCHAR(20),
    p_notes TEXT DEFAULT NULL,
    p_qc_passed BOOLEAN DEFAULT NULL
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_current_stage INT;
BEGIN
    SELECT current_stage INTO v_current_stage
    FROM production_jobs
    WHERE job_id = p_job_id
    FOR UPDATE; -- Prevent concurrent race conditions

    IF NOT FOUND THEN
        RAISE EXCEPTION 'Production job % not found.', p_job_id;
    END IF;

    -- Block jobs that haven't finished Stage 2 (Timber Framing)
    IF v_current_stage < 2 THEN
        RAISE EXCEPTION 'Job % is still in Stage %. Complete Stages 1-2 first.', p_job_id, v_current_stage;
    END IF;

    -- Enforce sequential progression (Allow rework rollback from Stage 5 -> 3 or 4)
    IF p_status = 'FAILED' AND v_current_stage = 5 THEN
        IF p_target_stage NOT IN (3, 4) THEN
            RAISE EXCEPTION 'QC failure rework must route back to Stage 3 (Cushioning) or Stage 4 (Polishing).';
        END IF;
    ELSIF p_target_stage > v_current_stage + 1 THEN
        RAISE EXCEPTION 'Cannot jump from Stage % to Stage %.', v_current_stage, p_target_stage;
    END IF;

    -- Insert audit log
    INSERT INTO finishing_logs (job_id, stage, assigned_worker_id, status, qc_passed, notes)
    VALUES (p_job_id, p_target_stage, p_worker_id, p_status, p_qc_passed, p_notes);

    -- Update parent job stage
    UPDATE production_jobs
    SET current_stage = p_target_stage,
        updated_at = CURRENT_TIMESTAMP
    WHERE job_id = p_job_id;
END;
$$;

-- 5. TRIGGER: Auto-update delivered_at & move job to Stage 6 on delivery completion
CREATE OR REPLACE FUNCTION fn_on_delivery_completed()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF NEW.delivery_status = 'DELIVERED' AND OLD.delivery_status IS DISTINCT FROM 'DELIVERED' THEN
        IF NEW.final_balance_collected = FALSE AND NEW.balance_due > 0 THEN
            RAISE EXCEPTION 'Cannot mark job % as DELIVERED until the remaining balance of LKR % is collected.',
                NEW.job_id, NEW.balance_due;
        END IF;

        NEW.delivered_at := COALESCE(NEW.delivered_at, CURRENT_TIMESTAMP);

        UPDATE production_jobs
        SET current_stage = 6,
            updated_at = CURRENT_TIMESTAMP
        WHERE job_id = NEW.job_id;

        INSERT INTO finishing_logs (job_id, stage, status, notes)
        VALUES (NEW.job_id, 6, 'PASSED', 'Doorstep handover completed by driver: ' || NEW.driver_name);
    END IF;

    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_on_delivery_completed ON delivery_schedules;
CREATE TRIGGER trg_on_delivery_completed
BEFORE UPDATE ON delivery_schedules
FOR EACH ROW
EXECUTE FUNCTION fn_on_delivery_completed();

-- 6. VIEW: Fast Retrieval for Finishing Kanban Board (Stages 2 ready -> Stage 6)
CREATE OR REPLACE VIEW vw_finishing_kanban AS
SELECT
    pj.job_id,
    pj.order_id,
    pj.furniture_item,
    pj.wood_type,
    pj.current_stage,
    pj.target_delivery_date,
    fl.finishing_id AS latest_log_id,
    fl.status AS latest_status,
    fl.assigned_worker_id,
    fl.qc_passed,
    fl.notes AS latest_notes,
    fl.logged_at AS last_stage_update,
    ds.delivery_id,
    ds.scheduled_date,
    ds.driver_name,
    ds.delivery_status,
    ds.balance_due,
    ds.final_balance_collected
FROM production_jobs pj
LEFT JOIN LATERAL (
    SELECT *
    FROM finishing_logs f
    WHERE f.job_id = pj.job_id
    ORDER BY f.logged_at DESC
    LIMIT 1
) fl ON TRUE
LEFT JOIN delivery_schedules ds ON ds.job_id = pj.job_id
WHERE pj.current_stage >= 2
ORDER BY pj.target_delivery_date ASC;

-- 7. MOCK SEED DATA (Jobs ready for your Kanban board)
INSERT INTO production_jobs (order_id, furniture_item, wood_type, current_stage, target_delivery_date)
VALUES
    (201, 'King Size Teak Bed', 'Teak', 2, CURRENT_DATE + 10),
    (202, '6-Seater Dining Table Set', 'Mahogany', 3, CURRENT_DATE + 7),
    (203, '3-Door Wardrobe', 'Nadun', 4, CURRENT_DATE + 4),
    (204, 'Custom Pantry Cupboard', 'Teak', 5, CURRENT_DATE + 2)
ON CONFLICT DO NOTHING;

INSERT INTO finishing_logs (job_id, stage, assigned_worker_id, status, notes)
VALUES
    (2, 3, 12, 'IN_PROGRESS', 'High-density foam padding underway.'),
    (3, 4, 14, 'IN_PROGRESS', 'First sealer coat applied; ready for clear lacquer.'),
    (4, 5, 11, 'IN_PROGRESS', 'Pending foreman squareness and finish check.');