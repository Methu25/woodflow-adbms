-- ============================================================================
-- WoodFlow Database Schema (PostgreSQL 16)
-- Target: Wimalasiri Furniture, High Level Road, Kottawa
-- Academic Module: CS304.3 Advanced Database Management Systems
-- Team: 10 Full-Stack Modular Vertical Slices
-- Consolidated structure through migration 007. Run once in an EMPTY database.
-- Existing installations must use outstanding migrations, not reapply this file.
-- ============================================================================

-- Enable UUID extension if required
CREATE EXTENSION IF NOT EXISTS "uuid-ossp";

-- ============================================================================
-- 1. CORE ADMINISTRATION & USERS (SHARED FOUNDATION)
-- ============================================================================

CREATE TABLE IF NOT EXISTS users (
    user_id SERIAL PRIMARY KEY,
    username VARCHAR(50) UNIQUE NOT NULL,
    password_hash VARCHAR(255) NOT NULL,
    full_name VARCHAR(100) NOT NULL,
    role VARCHAR(30) NOT NULL CHECK (role IN ('OWNER', 'ASSISTANT')),
    is_active BOOLEAN DEFAULT TRUE,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP,
    account_status VARCHAR(20) NOT NULL DEFAULT 'ACTIVE'
        CONSTRAINT users_account_status_check CHECK (account_status IN ('ACTIVE', 'SUSPENDED', 'DEACTIVATED')),
    auth_version INTEGER NOT NULL DEFAULT 0
);

CREATE OR REPLACE FUNCTION public.sync_user_account_status() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.is_active IS NOT TRUE AND NEW.account_status = 'ACTIVE' THEN
            NEW.account_status := 'DEACTIVATED';
        END IF;
    ELSE
        IF OLD.account_status = 'DEACTIVATED' AND
            (NEW.account_status <> 'DEACTIVATED' OR NEW.is_active IS TRUE) THEN
            RAISE EXCEPTION 'Deactivated accounts cannot be restored' USING ERRCODE = '23514';
        END IF;
        IF NEW.account_status = OLD.account_status AND NEW.is_active IS DISTINCT FROM OLD.is_active THEN
            NEW.account_status := CASE WHEN NEW.is_active IS TRUE THEN 'ACTIVE' ELSE 'DEACTIVATED' END;
        END IF;
        IF NEW.account_status IS DISTINCT FROM OLD.account_status OR NEW.role IS DISTINCT FROM OLD.role THEN
            NEW.auth_version := OLD.auth_version + 1;
        END IF;
    END IF;
    NEW.is_active := (NEW.account_status = 'ACTIVE');
    RETURN NEW;
END $$;
CREATE OR REPLACE TRIGGER users_sync_account_status BEFORE INSERT OR UPDATE ON public.users
FOR EACH ROW EXECUTE FUNCTION public.sync_user_account_status();

-- Role-wide assistant permissions; no administrative permission keys are editable.
CREATE TABLE IF NOT EXISTS public.assistant_permission_settings (
    id SMALLINT PRIMARY KEY CHECK (id = 1),
    granted_keys TEXT[] NOT NULL DEFAULT ARRAY['dashboard.view']::TEXT[],
    version BIGINT NOT NULL DEFAULT 0 CHECK (version >= 0)
);
INSERT INTO public.assistant_permission_settings (id) VALUES (1) ON CONFLICT (id) DO NOTHING;

CREATE TABLE IF NOT EXISTS public.assistant_user_permissions (
    user_id INTEGER PRIMARY KEY REFERENCES public.users(user_id) ON DELETE RESTRICT,
    granted_keys TEXT[], -- NULL means inherit the ASSISTANT role defaults.
    version BIGINT NOT NULL DEFAULT 0 CHECK (version >= 0)
);
-- Retain the version on reset, preventing stale edits after override/reset cycles.
-- Role changes discard old overrides so they cannot resurface after promotion/demotion.
CREATE OR REPLACE FUNCTION public.clear_assistant_permission_override() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.role IS DISTINCT FROM OLD.role THEN
        UPDATE public.assistant_user_permissions SET granted_keys = NULL, version = version + 1
        WHERE user_id = NEW.user_id;
    END IF;
    RETURN NEW;
END $$;
CREATE OR REPLACE TRIGGER users_clear_permission_override AFTER UPDATE OF role ON public.users
FOR EACH ROW EXECUTE FUNCTION public.clear_assistant_permission_override();

-- Secure first-owner bootstrap state. Existing installations apply migration 002 manually.
CREATE TABLE IF NOT EXISTS owner_setup_state (
    id SMALLINT PRIMARY KEY CHECK (id = 1),
    code_hash BYTEA CHECK (code_hash IS NULL OR octet_length(code_hash) = 32),
    expires_at TIMESTAMPTZ,
    consumed_at TIMESTAMPTZ,
    initialized_at TIMESTAMPTZ,
    initialized_owner_id INT REFERENCES users(user_id) ON DELETE RESTRICT,
    CHECK ((code_hash IS NULL) = (expires_at IS NULL)),
    CHECK (initialized_at IS NULL OR (code_hash IS NULL AND consumed_at IS NOT NULL))
);
INSERT INTO owner_setup_state (id) VALUES (1) ON CONFLICT (id) DO NOTHING;

-- Password recovery: final structure from migrations 006 and 007.
-- New installations start with no requests or reset-code hashes.
CREATE TABLE IF NOT EXISTS public.password_recovery_requests (
    request_id UUID PRIMARY KEY,
    requester_user_id INTEGER NOT NULL REFERENCES public.users(user_id),
    selected_owner_id INTEGER NOT NULL REFERENCES public.users(user_id),
    status VARCHAR(12) NOT NULL DEFAULT 'PENDING'
        CHECK (status IN ('PENDING','APPROVED','COMPLETED','DENIED','EXPIRED')),
    created_at TIMESTAMPTZ NOT NULL DEFAULT clock_timestamp(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT clock_timestamp(),
    expires_at TIMESTAMPTZ NOT NULL,
    requester_auth_version INTEGER NOT NULL,
    processed_by_owner_id INTEGER REFERENCES public.users(user_id),
    approving_owner_auth_version INTEGER,
    processed_at TIMESTAMPTZ,
    code_hash BYTEA,
    consumed_at TIMESTAMPTZ,
    previous_owner_id INTEGER REFERENCES public.users(user_id),
    resolved_by_owner_id INTEGER REFERENCES public.users(user_id),
    resolved_at TIMESTAMPTZ,
    CHECK (requester_user_id <> selected_owner_id),
    CHECK (processed_by_owner_id IS NULL OR processed_by_owner_id = selected_owner_id),
    CHECK (code_hash IS NULL OR octet_length(code_hash) = 32),
    CHECK ((status = 'APPROVED') = (code_hash IS NOT NULL)),
    CHECK ((status = 'COMPLETED') = (consumed_at IS NOT NULL)),
    CHECK (status NOT IN ('APPROVED','COMPLETED','DENIED') OR
        (processed_by_owner_id IS NOT NULL AND processed_at IS NOT NULL)),
    CHECK (status NOT IN ('APPROVED','COMPLETED') OR approving_owner_auth_version IS NOT NULL)
);
CREATE UNIQUE INDEX IF NOT EXISTS recovery_one_open_per_user
    ON public.password_recovery_requests(requester_user_id) WHERE status IN ('PENDING','APPROVED');
CREATE UNIQUE INDEX IF NOT EXISTS recovery_code_hash
    ON public.password_recovery_requests(code_hash) WHERE code_hash IS NOT NULL;
CREATE INDEX IF NOT EXISTS recovery_owner_inbox
    ON public.password_recovery_requests(selected_owner_id, created_at DESC);
CREATE INDEX IF NOT EXISTS recovery_requester_history
    ON public.password_recovery_requests(requester_user_id, created_at DESC);

-- Server-side authentication sessions: only hashes of random handles are stored.
-- No sessions are seeded. Logout revocation and account versioning remain independent.
CREATE TABLE IF NOT EXISTS public.auth_sessions (
    session_hash BYTEA PRIMARY KEY CHECK (octet_length(session_hash)=32),
    user_id INTEGER NOT NULL REFERENCES public.users(user_id) ON DELETE RESTRICT,
    auth_version INTEGER NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT clock_timestamp(),
    expires_at TIMESTAMPTZ NOT NULL DEFAULT (clock_timestamp()+interval '8 hours'),
    revoked_at TIMESTAMPTZ,
    CHECK (expires_at > created_at)
);
CREATE INDEX IF NOT EXISTS auth_sessions_expiry ON public.auth_sessions(expires_at);
CREATE INDEX IF NOT EXISTS auth_sessions_user ON public.auth_sessions(user_id);

CREATE TABLE IF NOT EXISTS audit_logs (
    log_id BIGSERIAL PRIMARY KEY,
    user_id INT REFERENCES users(user_id) ON DELETE SET NULL,
    action VARCHAR(50) NOT NULL,
    entity_name VARCHAR(50) NOT NULL,
    entity_id BIGINT,
    CONSTRAINT audit_logs_anonymous_login_target CHECK (
        entity_id IS NOT NULL OR
        (action = 'LOGIN_FAILED' AND entity_name = 'authentication' AND user_id IS NULL)
    ),
    old_values JSONB,
    new_values JSONB,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

-- ============================================================================
-- Users & Roles audit
-- ============================================================================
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
    ELSE
        RAISE EXCEPTION 'Unsupported audit table: %', TG_TABLE_NAME;
    END CASE;
    IF TG_OP = 'UPDATE' AND before_values = after_values THEN
        RETURN NULL;
    END IF;

    -- NULL means no authenticated actor was supplied (including initial setup).
    INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, old_values, new_values)
    VALUES (NULLIF(current_setting('app.current_user_id', true), '')::integer,
        event_action, TG_TABLE_NAME, affected_id, before_values, after_values);
    RETURN NULL; -- AFTER row trigger
END;
$$;

CREATE OR REPLACE TRIGGER trg_users_audit_changes
AFTER INSERT OR UPDATE ON public.users
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

-- ============================================================================
-- 2. CUSTOMERS (SHARED ACROSS SALES & WORKSHOP)
-- ============================================================================

CREATE TABLE IF NOT EXISTS customers (
    customer_id SERIAL PRIMARY KEY,
    full_name VARCHAR(100) NOT NULL,
    phone_number VARCHAR(20) UNIQUE NOT NULL,
    whatsapp_number VARCHAR(20),
    delivery_address TEXT,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

-- ============================================================================
-- 3. RETAIL INVENTORY: FINISHED FURNITURE (MEMBER 5)
-- ============================================================================

CREATE TABLE IF NOT EXISTS finished_furniture (
    product_id SERIAL PRIMARY KEY,
    sku_code VARCHAR(30) UNIQUE NOT NULL,
    item_name VARCHAR(100) NOT NULL,
    category VARCHAR(50) NOT NULL, -- e.g., 'Bed', 'Dining Set', 'Wardrobe', 'Sofa'
    retail_price DECIMAL(12,2) NOT NULL CHECK (retail_price >= 0),
    current_stock INT NOT NULL DEFAULT 0 CHECK (current_stock >= 0),
    is_active BOOLEAN DEFAULT TRUE,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS showroom_stock_movements (
    movement_id BIGSERIAL PRIMARY KEY,
    product_id INT NOT NULL REFERENCES finished_furniture(product_id) ON DELETE RESTRICT,
    movement_type VARCHAR(30) NOT NULL CHECK (movement_type IN ('SHOWROOM_INTAKE', 'POS_SALE', 'WORKSHOP_COMPLETED', 'STOCK_CORRECTION')),
    quantity_changed INT NOT NULL,
    stock_before INT NOT NULL,
    stock_after INT NOT NULL,
    reference_id VARCHAR(50),
    performed_by INT REFERENCES users(user_id),
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

-- ============================================================================
-- 4. SHOWROOM POS & COUNTER BILLING (MEMBER 1)
-- ============================================================================

CREATE TABLE IF NOT EXISTS showroom_invoices (
    invoice_id SERIAL PRIMARY KEY,
    invoice_number VARCHAR(30) UNIQUE NOT NULL,
    customer_id INT REFERENCES customers(customer_id) ON DELETE SET NULL,
    total_amount DECIMAL(12,2) NOT NULL CHECK (total_amount >= 0),
    payment_mode VARCHAR(20) NOT NULL CHECK (payment_mode IN ('CASH', 'CARD', 'BANK_TRANSFER')),
    invoice_date TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP,
    billed_by INT REFERENCES users(user_id)
);

CREATE TABLE IF NOT EXISTS showroom_invoice_items (
    item_id SERIAL PRIMARY KEY,
    invoice_id INT NOT NULL REFERENCES showroom_invoices(invoice_id) ON DELETE CASCADE,
    product_id INT NOT NULL REFERENCES finished_furniture(product_id) ON DELETE RESTRICT,
    quantity INT NOT NULL CHECK (quantity > 0),
    unit_price DECIMAL(12,2) NOT NULL CHECK (unit_price >= 0),
    subtotal DECIMAL(12,2) GENERATED ALWAYS AS (quantity * unit_price) STORED
);

-- ============================================================================
-- 5. CUSTOM QUOTATIONS & 1/3 DEPOSIT ENGINE (MEMBER 2)
-- ============================================================================

CREATE TABLE IF NOT EXISTS custom_orders (
    order_id SERIAL PRIMARY KEY,
    order_number VARCHAR(30) UNIQUE NOT NULL,
    customer_id INT NOT NULL REFERENCES customers(customer_id) ON DELETE RESTRICT,
    furniture_description TEXT NOT NULL,
    agreed_price DECIMAL(12,2) NOT NULL CHECK (agreed_price > 0),
    min_deposit_required DECIMAL(12,2) GENERATED ALWAYS AS (ROUND(agreed_price / 3.0, 2)) STORED,
    deposit_paid DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (deposit_paid >= 0),
    remaining_balance DECIMAL(12,2) GENERATED ALWAYS AS (agreed_price - deposit_paid) STORED,
    order_status VARCHAR(30) DEFAULT 'DEPOSIT_PENDING' 
        CHECK (order_status IN ('DEPOSIT_PENDING', 'CONFIRMED', 'IN_PRODUCTION', 'READY_FOR_DELIVERY', 'COMPLETED', 'CANCELLED')),
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS order_deposits (
    deposit_id SERIAL PRIMARY KEY,
    order_id INT NOT NULL REFERENCES custom_orders(order_id) ON DELETE RESTRICT,
    deposit_amount DECIMAL(12,2) NOT NULL CHECK (deposit_amount > 0),
    payment_method VARCHAR(20) NOT NULL CHECK (payment_method IN ('CASH', 'BANK_TRANSFER', 'CARD')),
    reference_number VARCHAR(50),
    payment_date TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP,
    received_by INT REFERENCES users(user_id)
);

-- ============================================================================
-- 6. WORKSHOP PRODUCTION: CARPENTRY & FINISHING (MEMBERS 3 & 4)
-- ============================================================================

CREATE TABLE IF NOT EXISTS production_jobs (
    job_id SERIAL PRIMARY KEY,
    job_ticket_no VARCHAR(30) UNIQUE NOT NULL,
    order_id INT REFERENCES custom_orders(order_id) ON DELETE SET NULL, -- Nullable for decoupling
    furniture_type VARCHAR(100) NOT NULL,
    timber_type VARCHAR(50) NOT NULL, -- 'Teak', 'Mahogany', 'Nadun', etc.
    custom_dimensions TEXT,
    varnish_finish VARCHAR(50),
    current_stage VARCHAR(30) NOT NULL DEFAULT 'DESIGN_APPROVAL'
        CHECK (current_stage IN (
            'DESIGN_APPROVAL',           -- Stage 1
            'TIMBER_CUTTING_FRAMEWORK',  -- Stage 2
            'CUSHIONING_UPHOLSTERY',     -- Stage 3
            'SANDING_SPRAY_POLISHING',   -- Stage 4
            'QUALITY_INSPECTION',        -- Stage 5
            'DELIVERY'                   -- Stage 6
        )),
    customer_name VARCHAR(100) DEFAULT 'Walk-in Workshop Customer',
    priority VARCHAR(20) DEFAULT 'NORMAL',
    dimensions_spec VARCHAR(100) DEFAULT 'Standard Dimensions',
    design_notes TEXT,
    target_delivery_date DATE,
    is_completed BOOLEAN DEFAULT FALSE,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- Stage 1 & 2 Framework Tracking (Member 3)
CREATE TABLE IF NOT EXISTS framework_logs (
    framework_id SERIAL PRIMARY KEY,
    job_id INT UNIQUE NOT NULL REFERENCES production_jobs(job_id) ON DELETE CASCADE,
    design_approved BOOLEAN DEFAULT FALSE,
    design_approved_date TIMESTAMP WITH TIME ZONE,
    timber_cut_date TIMESTAMP WITH TIME ZONE,
    framework_completed_date TIMESTAMP WITH TIME ZONE,
    timber_requirements_notes TEXT,
    estimated_board_feet DECIMAL(10,2) DEFAULT 0.00,
    cutting_checklist_completed BOOLEAN DEFAULT FALSE,
    jointing_checklist_completed BOOLEAN DEFAULT FALSE,
    assembly_checklist_completed BOOLEAN DEFAULT FALSE,
    lead_carpenter_id INT -- References employees table
);

-- Stage 3, 4, 5, 6 Finishing & Delivery Tracking (Member 4)
CREATE TABLE IF NOT EXISTS finishing_logs (
    finishing_id SERIAL PRIMARY KEY,
    job_id INT UNIQUE NOT NULL REFERENCES production_jobs(job_id) ON DELETE CASCADE,
    cushioning_done BOOLEAN DEFAULT FALSE,
    cushioning_date TIMESTAMP WITH TIME ZONE,
    spray_polish_done BOOLEAN DEFAULT FALSE,
    spray_polish_date TIMESTAMP WITH TIME ZONE,
    quality_passed BOOLEAN DEFAULT FALSE,
    inspection_notes TEXT,
    delivery_date TIMESTAMP WITH TIME ZONE,
    delivery_lorry_no VARCHAR(20),
    balance_collected_at_door DECIMAL(12,2) DEFAULT 0.00
);

-- ============================================================================
-- 7. RAW MATERIALS & WORKSHOP SUPPLIES (MEMBER 6)
-- ============================================================================

CREATE TABLE IF NOT EXISTS raw_materials (
    material_id SERIAL PRIMARY KEY,
    material_code VARCHAR(30) UNIQUE NOT NULL,
    material_name VARCHAR(100) NOT NULL,
    unit_of_measure VARCHAR(20) NOT NULL, -- 'BOARD_FEET', 'METERS', 'GALLONS', 'BOXES'
    current_stock DECIMAL(10,2) NOT NULL DEFAULT 0.00 CHECK (current_stock >= 0),
    reorder_level DECIMAL(10,2) NOT NULL DEFAULT 10.00,
    unit_cost DECIMAL(10,2) NOT NULL CHECK (unit_cost >= 0),
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS job_materials (
    allocation_id SERIAL PRIMARY KEY,
    job_id INT NOT NULL REFERENCES production_jobs(job_id) ON DELETE CASCADE,
    material_id INT NOT NULL REFERENCES raw_materials(material_id) ON DELETE RESTRICT,
    quantity_allocated DECIMAL(10,2) NOT NULL CHECK (quantity_allocated > 0),
    unit_cost_at_time DECIMAL(10,2) NOT NULL,
    allocated_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

-- ============================================================================
-- 8. WORKFORCE & ARTISAN LABOR (MEMBERS 7, 8 & 9)
-- ============================================================================

-- Staff Directory (Member 7)
CREATE TABLE IF NOT EXISTS employees (
    employee_id SERIAL PRIMARY KEY,
    full_name VARCHAR(100) NOT NULL,
    nic_number VARCHAR(15) UNIQUE NOT NULL,
    phone_number VARCHAR(20) NOT NULL,
    employment_type VARCHAR(30) NOT NULL CHECK (employment_type IN ('MONTHLY_SALARIED', 'PIECEWORK_ONLY', 'HYBRID')),
    base_monthly_salary DECIMAL(10,2) DEFAULT 0.00,
    is_active BOOLEAN DEFAULT TRUE,
    joined_date DATE DEFAULT CURRENT_DATE
);

CREATE TABLE IF NOT EXISTS attendance_records (
    attendance_id SERIAL PRIMARY KEY,
    employee_id INT NOT NULL REFERENCES employees(employee_id) ON DELETE RESTRICT,
    work_date DATE NOT NULL DEFAULT CURRENT_DATE,
    status VARCHAR(20) NOT NULL CHECK (status IN ('PRESENT', 'ABSENT', 'HALF_DAY')),
    UNIQUE(employee_id, work_date)
);

-- Artisan Piecework (Member 8)
CREATE TABLE IF NOT EXISTS piecework_credits (
    credit_id SERIAL PRIMARY KEY,
    job_id INT REFERENCES production_jobs(job_id) ON DELETE SET NULL,
    employee_id INT NOT NULL REFERENCES employees(employee_id) ON DELETE RESTRICT,
    stage_assigned VARCHAR(50) NOT NULL, -- e.g., 'Bed Frame Carpentry', 'Spray Polishing'
    agreed_labor_cost DECIMAL(10,2) NOT NULL CHECK (agreed_labor_cost > 0),
    is_approved BOOLEAN DEFAULT FALSE,
    approved_by INT REFERENCES users(user_id),
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

-- Worker Cash Advances & Daily Petty Cash (Member 9)
CREATE TABLE IF NOT EXISTS worker_advances (
    advance_id SERIAL PRIMARY KEY,
    employee_id INT NOT NULL REFERENCES employees(employee_id) ON DELETE RESTRICT,
    amount DECIMAL(10,2) NOT NULL CHECK (amount > 0),
    request_date DATE DEFAULT CURRENT_DATE,
    is_settled BOOLEAN DEFAULT FALSE,
    issued_by INT REFERENCES users(user_id)
);

CREATE TABLE IF NOT EXISTS petty_cash_ledger (
    entry_id SERIAL PRIMARY KEY,
    transaction_date DATE NOT NULL DEFAULT CURRENT_DATE,
    entry_type VARCHAR(20) NOT NULL CHECK (entry_type IN ('CASH_IN', 'CASH_OUT')),
    category VARCHAR(50) NOT NULL, -- 'WORKER_ADVANCE', 'TEA_SNACKS', 'TRANSPORT', 'WORKSHOP_HARDWARE', 'DRAWER_REPLENISHMENT'
    amount DECIMAL(10,2) NOT NULL CHECK (amount > 0),
    description TEXT,
    logged_by INT REFERENCES users(user_id),
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS monthly_payroll_settlements (
    settlement_id SERIAL PRIMARY KEY,
    employee_id INT NOT NULL REFERENCES employees(employee_id) ON DELETE RESTRICT,
    settlement_period VARCHAR(7) NOT NULL, -- 'YYYY-MM'
    base_salary_paid DECIMAL(10,2) DEFAULT 0.00,
    total_piecework_earned DECIMAL(10,2) DEFAULT 0.00,
    advances_deducted DECIMAL(10,2) DEFAULT 0.00,
    net_payout DECIMAL(10,2) NOT NULL,
    settled_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

-- ============================================================================
-- 9. ADVANCED DATABASE CONCEPTS: PROCEDURES, TRIGGERS & VIEWS
-- ============================================================================

-- A. ACID Transaction Stored Procedure: 1/3 Deposit Validation & Order Creation (Member 2)
CREATE OR REPLACE PROCEDURE sp_create_order_with_deposit(
    p_customer_id INT,
    p_furniture_desc TEXT,
    p_agreed_price DECIMAL,
    p_deposit_amount DECIMAL,
    p_payment_method VARCHAR,
    p_user_id INT,
    OUT p_order_id INT,
    OUT p_order_number VARCHAR
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_min_deposit DECIMAL(12,2);
BEGIN
    v_min_deposit := ROUND(p_agreed_price / 3.0, 2);

    -- Enforce Mandatory 1/3 Advance Rule
    IF p_deposit_amount < v_min_deposit THEN
        RAISE EXCEPTION 'Deposit amount Rs. % is below the mandatory 1/3 deposit of Rs. %',
            p_deposit_amount, v_min_deposit;
    END IF;

    -- Generate Unique Order Number: ORD-YYYYMMDD-XXXX
    p_order_number := 'ORD-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(FLOOR(RANDOM()*10000)::TEXT, 4, '0');

    -- Insert Custom Order Header
    INSERT INTO custom_orders (
        order_number, customer_id, furniture_description, agreed_price,
        deposit_paid, order_status
    ) VALUES (
        p_order_number, p_customer_id, p_furniture_desc, p_agreed_price,
        p_deposit_amount, 'CONFIRMED'
    ) RETURNING order_id INTO p_order_id;

    -- Record in Deposit Ledger atomically
    INSERT INTO order_deposits (
        order_id, deposit_amount, payment_method, received_by
    ) VALUES (
        p_order_id, p_deposit_amount, p_payment_method, p_user_id
    );

    -- Auto-spawn Production Job Ticket
    INSERT INTO production_jobs (
        job_ticket_no, order_id, furniture_type, timber_type, current_stage
    ) VALUES (
        'JOB-' || TO_CHAR(CURRENT_DATE, 'YYMM') || '-' || LPAD(p_order_id::TEXT, 4, '0'),
        p_order_id, p_furniture_desc, 'Teak', 'DESIGN_APPROVAL'
    );
END;
$$;

-- B. Stored Procedure: Settle Monthly Payroll (Base + Piecework - Advances) (Members 7, 8 & 9)
CREATE OR REPLACE PROCEDURE sp_settle_monthly_payroll(
    p_employee_id INT,
    p_period VARCHAR, -- 'YYYY-MM'
    OUT p_net_payout DECIMAL
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_base_salary DECIMAL(10,2) := 0.00;
    v_piecework DECIMAL(10,2) := 0.00;
    v_advances DECIMAL(10,2) := 0.00;
BEGIN
    -- Get base salary
    SELECT COALESCE(base_monthly_salary, 0.00) INTO v_base_salary
    FROM employees WHERE employee_id = p_employee_id;

    -- Aggregate approved piecework
    SELECT COALESCE(SUM(agreed_labor_cost), 0.00) INTO v_piecework
    FROM piecework_credits
    WHERE employee_id = p_employee_id AND is_approved = TRUE;

    -- Aggregate unsettled advances
    SELECT COALESCE(SUM(amount), 0.00) INTO v_advances
    FROM worker_advances
    WHERE employee_id = p_employee_id AND is_settled = FALSE;

    -- Calculate net payout
    p_net_payout := (v_base_salary + v_piecework) - v_advances;

    -- Record settlement
    INSERT INTO monthly_payroll_settlements (
        employee_id, settlement_period, base_salary_paid, total_piecework_earned, advances_deducted, net_payout
    ) VALUES (
        p_employee_id, p_period, v_base_salary, v_piecework, v_advances, p_net_payout
    );

    -- Mark advances as settled
    UPDATE worker_advances
    SET is_settled = TRUE
    WHERE employee_id = p_employee_id AND is_settled = FALSE;
END;
$$;

-- C. Trigger: Automatically Deduct Finished Furniture Stock on POS Sale (Member 1 & 5)
CREATE OR REPLACE FUNCTION fn_trg_deduct_showroom_stock()
RETURNS TRIGGER AS $$
DECLARE
    v_stock_before INT;
    v_stock_after INT;
BEGIN
    SELECT current_stock INTO v_stock_before FROM finished_furniture WHERE product_id = NEW.product_id;
    
    IF v_stock_before < NEW.quantity THEN
        RAISE EXCEPTION 'Insufficient showroom stock for product ID %. Available: %, Requested: %',
            NEW.product_id, v_stock_before, NEW.quantity;
    END IF;

    v_stock_after := v_stock_before - NEW.quantity;

    -- Update inventory table
    UPDATE finished_furniture
    SET current_stock = v_stock_after
    WHERE product_id = NEW.product_id;

    -- Log to Stock Movement Ledger
    INSERT INTO showroom_stock_movements (
        product_id, movement_type, quantity_changed, stock_before, stock_after, reference_id
    ) VALUES (
        NEW.product_id, 'POS_SALE', -NEW.quantity, v_stock_before, v_stock_after, 'INV-' || NEW.invoice_id::TEXT
    );

    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE OR REPLACE TRIGGER trg_pos_stock_deduct
AFTER INSERT ON showroom_invoice_items
FOR EACH ROW
EXECUTE FUNCTION fn_trg_deduct_showroom_stock();

-- D. Trigger: Log Workshop Stage Transitions into Audit Logs (Member 3 & 4)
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

CREATE OR REPLACE TRIGGER trg_log_stage_change
AFTER UPDATE ON production_jobs
FOR EACH ROW
EXECUTE FUNCTION fn_trg_log_stage_change();

-- E. Analytical Views for Executive Dashboard (Member 10)
CREATE OR REPLACE VIEW vw_customer_outstanding_balances AS
SELECT 
    c.customer_id,
    c.full_name,
    c.phone_number,
    c.whatsapp_number,
    COUNT(co.order_id) AS total_custom_orders,
    COALESCE(SUM(co.agreed_price), 0.00) AS total_quotation_value,
    COALESCE(SUM(co.deposit_paid), 0.00) AS total_deposits_received,
    COALESCE(SUM(co.remaining_balance), 0.00) AS total_balance_due
FROM customers c
JOIN custom_orders co ON c.customer_id = co.customer_id
WHERE co.remaining_balance > 0
GROUP BY c.customer_id, c.full_name, c.phone_number, c.whatsapp_number;

CREATE MATERIALIZED VIEW IF NOT EXISTS mat_vw_monthly_profit_summary AS
SELECT 
    TO_CHAR(si.invoice_date, 'YYYY-MM') AS report_month,
    COUNT(DISTINCT si.invoice_id) AS total_pos_sales_count,
    COALESCE(SUM(si.total_amount), 0.00) AS total_revenue
FROM showroom_invoices si
GROUP BY TO_CHAR(si.invoice_date, 'YYYY-MM');

CREATE UNIQUE INDEX IF NOT EXISTS idx_mat_vw_month ON mat_vw_monthly_profit_summary(report_month);

-- ============================================================================
-- 10. REALISTIC SEED DATA (FOR IMMEDIATE TESTING & DEMO)
-- ============================================================================

-- Demo placeholders cannot authenticate. Never treat them as initialized owners.
-- Bootstrap creates a separate account with an unused username; no automatic cleanup.
-- Production installations should omit these demo rows.
-- Initial Users
INSERT INTO users (username, password_hash, full_name, role) VALUES
('wimalasiri', 'hash_owner_123', 'Wimalasiri (Owner)', 'OWNER'),
('kasun_cashier', 'hash_cashier_123', 'Kasun (Counter Clerk)', 'ASSISTANT'),
('bandara_foreman', 'hash_foreman_123', 'Bandara (Workshop Lead)', 'ASSISTANT')
ON CONFLICT (username) DO NOTHING;

-- Initial Customers
INSERT INTO customers (full_name, phone_number, whatsapp_number, delivery_address) VALUES
('Sunil Jayakody', '0774581290', '0774581290', 'No 45, Pannipitiya Road, Kottawa'),
('Dr. Nimal Perera', '0718893421', '0718893421', '12/A, Hospital Road, Maharagama'),
('Kumari Silva', '0761239845', '0761239845', 'Athurugiriya Road, Malabe')
ON CONFLICT (phone_number) DO NOTHING;

-- Initial Finished Goods
INSERT INTO finished_furniture (sku_code, item_name, category, retail_price, current_stock) VALUES
('FURN-BED-001', 'King Size Teak Bed (Modern Slat Design)', 'Bed', 125000.00, 3),
('FURN-DIN-002', '6-Seater Mahogany Dining Table with Chairs', 'Dining Set', 165000.00, 2),
('FURN-WAR-003', '3-Door Teak Wardrobe (Fitted Mirror)', 'Wardrobe', 145000.00, 1),
('FURN-SOF-004', 'L-Shape Velvet Sofa (Ash Grey Fabric)', 'Sofa', 185000.00, 2)
ON CONFLICT (sku_code) DO NOTHING;

-- Initial Raw Materials
INSERT INTO raw_materials (material_code, material_name, unit_of_measure, current_stock, reorder_level, unit_cost) VALUES
('RAW-TIM-01', 'Teak Timber Planks (2"x4"x8'')', 'BOARD_FEET', 45.00, 25.00, 1450.00),
('RAW-TIM-02', 'Mahogany Slabs (Grade A)', 'BOARD_FEET', 60.00, 20.00, 1200.00),
('RAW-POL-01', 'Jchem High Gloss Polyurethane Spray Polish', 'GALLONS', 8.00, 4.00, 8200.00),
('RAW-FAB-01', 'Heavy GSM Ash Grey Velvet Upholstery Fabric', 'METERS', 35.00, 15.00, 2100.00)
ON CONFLICT (material_code) DO NOTHING;

-- Initial Employees
INSERT INTO employees (full_name, nic_number, phone_number, employment_type, base_monthly_salary) VALUES
('Kamal Gunasekara', '198214500213', '0714589912', 'HYBRID', 45000.00),
('Jagath Kumara', '197931400892', '0723341190', 'PIECEWORK_ONLY', 0.00),
('Nihal Silva', '198545900114', '0778890041', 'MONTHLY_SALARIED', 65000.00)
ON CONFLICT (nic_number) DO NOTHING;

-- Initial Petty Cash Entries
INSERT INTO petty_cash_ledger (transaction_date, entry_type, category, amount, description) VALUES
(CURRENT_DATE, 'CASH_IN', 'DRAWER_REPLENISHMENT', 25000.00, 'Opening daily petty cash float from owner'),
(CURRENT_DATE, 'CASH_OUT', 'TEA_SNACKS', 850.00, 'Morning tea and bread for workshop craftsmen'),
(CURRENT_DATE, 'CASH_OUT', 'WORKSHOP_HARDWARE', 1400.00, 'Emergency brass screws and sandpaper sheets')
ON CONFLICT DO NOTHING;

-- Financial audit & Member 1 POS / Universal Full Payments consolidated schema
-- (Syncs migrations 010, 013, 023_pos_till_defaults_and_seed, 026_universal_full_payments, and 028_pos_invoice_history_indexes
--  for fresh empty installations. Existing databases apply outstanding migrations individually.)

ALTER TABLE public.finished_furniture
    ADD COLUMN IF NOT EXISTS barcode VARCHAR(30),
    ADD COLUMN IF NOT EXISTS min_reorder_level INT NOT NULL DEFAULT 3,
    ADD COLUMN IF NOT EXISTS image_key VARCHAR(40) NOT NULL DEFAULT 'lounge',
    ADD COLUMN IF NOT EXISTS cost_price DECIMAL(12,2);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_finished_furniture_cost_price'
    ) THEN
        ALTER TABLE public.finished_furniture
            ADD CONSTRAINT chk_finished_furniture_cost_price
            CHECK (cost_price IS NULL OR cost_price >= 0.00);
    END IF;
END $$;

ALTER TABLE public.showroom_stock_movements
    DROP CONSTRAINT IF EXISTS showroom_stock_movements_movement_type_check;
ALTER TABLE public.showroom_stock_movements
    ADD CONSTRAINT showroom_stock_movements_movement_type_check
    CHECK (movement_type IN ('SHOWROOM_INTAKE', 'POS_SALE', 'WORKSHOP_COMPLETED', 'STOCK_CORRECTION', 'CUSTOM_DELIVERY', 'SHOWROOM_RETURN'));

ALTER TABLE public.showroom_invoices
    ADD COLUMN IF NOT EXISTS subtotal_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (subtotal_amount >= 0),
    ADD COLUMN IF NOT EXISTS discount_code VARCHAR(40),
    ADD COLUMN IF NOT EXISTS discount_percent DECIMAL(5,2) NOT NULL DEFAULT 0.00 CHECK (discount_percent >= 0 AND discount_percent <= 100),
    ADD COLUMN IF NOT EXISTS discount_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (discount_amount >= 0),
    ADD COLUMN IF NOT EXISTS cash_received DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (cash_received >= 0),
    ADD COLUMN IF NOT EXISTS change_due DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (change_due >= 0),
    ADD COLUMN IF NOT EXISTS payment_reference VARCHAR(60),
    ADD COLUMN IF NOT EXISTS invoice_status VARCHAR(20) NOT NULL DEFAULT 'PAID'
        CHECK (invoice_status IN ('PAID', 'PENDING', 'VOIDED', 'REFUNDED')),
    ADD COLUMN IF NOT EXISTS is_custom_order_deposit BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS till_number VARCHAR(20) NOT NULL DEFAULT 'Till #01',
    ADD COLUMN IF NOT EXISTS billed_by_name VARCHAR(100) NOT NULL DEFAULT 'Yohan Methusael E J',
    ADD COLUMN IF NOT EXISTS void_reason TEXT,
    ADD COLUMN IF NOT EXISTS voided_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS voided_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS payment_plan VARCHAR(20) NOT NULL DEFAULT 'FULL',
    ADD COLUMN IF NOT EXISTS idempotency_key VARCHAR(100),
    ADD COLUMN IF NOT EXISTS delivery_confirmed BOOLEAN NOT NULL DEFAULT TRUE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    ADD COLUMN IF NOT EXISTS proof_file_name VARCHAR(200),
    ADD COLUMN IF NOT EXISTS proof_content_type VARCHAR(100),
    ADD COLUMN IF NOT EXISTS proof_storage_key VARCHAR(200);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint WHERE conname = 'chk_showroom_invoices_payment_plan'
    ) THEN
        ALTER TABLE public.showroom_invoices
            ADD CONSTRAINT chk_showroom_invoices_payment_plan
            CHECK (payment_plan IN ('FULL', 'INSTALLMENTS'));
    END IF;
END $$;

CREATE UNIQUE INDEX IF NOT EXISTS uq_showroom_invoices_idempotency_key
    ON public.showroom_invoices (idempotency_key)
    WHERE idempotency_key IS NOT NULL;

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_payment_plan_date
    ON public.showroom_invoices (payment_plan, invoice_date DESC);

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_date_id_desc
    ON public.showroom_invoices (invoice_date DESC, invoice_id DESC);

CREATE INDEX IF NOT EXISTS idx_showroom_invoices_mode_date_desc
    ON public.showroom_invoices (payment_mode, invoice_date DESC, invoice_id DESC);

ALTER TABLE public.showroom_invoice_items
    ADD COLUMN IF NOT EXISTS item_name_snapshot VARCHAR(120),
    ADD COLUMN IF NOT EXISTS sku_code_snapshot VARCHAR(30),
    ADD COLUMN IF NOT EXISTS is_refunded BOOLEAN NOT NULL DEFAULT FALSE;

CREATE INDEX IF NOT EXISTS idx_showroom_invoice_items_invoice_id
    ON public.showroom_invoice_items (invoice_id);

CREATE TABLE IF NOT EXISTS public.cash_counter_transactions (
    transaction_id BIGSERIAL PRIMARY KEY,
    invoice_id INT REFERENCES public.showroom_invoices(invoice_id) ON DELETE SET NULL,
    till_number VARCHAR(20) NOT NULL DEFAULT 'Till #01',
    transaction_type VARCHAR(30) NOT NULL
        CHECK (transaction_type IN ('OPENING_FLOAT', 'CASH_SALE', 'CARD_SALE', 'BANK_TRANSFER_SALE', 'VOID_REFUND', 'SAFE_DEPOSIT', 'RETAIL_BALANCE_PAYMENT')),
    payment_mode VARCHAR(20) NOT NULL
        CHECK (payment_mode IN ('CASH', 'CARD', 'BANK_TRANSFER')),
    amount DECIMAL(12,2) NOT NULL,
    cash_received DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    change_due DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    reference_code VARCHAR(60),
    recorded_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    recorded_by_name VARCHAR(100) NOT NULL DEFAULT 'Yohan Methusael E J',
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_cash_counter_tx_created_at
    ON public.cash_counter_transactions(created_at DESC);

CREATE INDEX IF NOT EXISTS idx_cash_counter_tx_invoice_void
    ON public.cash_counter_transactions (invoice_id)
    WHERE transaction_type = 'VOID_REFUND';

CREATE TABLE IF NOT EXISTS public.pos_till_sessions (
    session_id SERIAL PRIMARY KEY,
    session_date DATE NOT NULL UNIQUE,
    till_number VARCHAR(20) NOT NULL DEFAULT 'Till #01',
    opening_float DECIMAL(12,2) NOT NULL DEFAULT 25000.00 CHECK (opening_float >= 0),
    opened_at VARCHAR(20) NOT NULL DEFAULT '08:30 AM',
    notes_5000_count INT NOT NULL DEFAULT 5 CHECK (notes_5000_count >= 0),
    notes_1000_count INT NOT NULL DEFAULT 0 CHECK (notes_1000_count >= 0),
    notes_500_count INT NOT NULL DEFAULT 0 CHECK (notes_500_count >= 0),
    notes_100_count INT NOT NULL DEFAULT 0 CHECK (notes_100_count >= 0),
    coins_50_count INT NOT NULL DEFAULT 0 CHECK (coins_50_count >= 0),
    coins_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (coins_amount >= 0),
    counted_cash_amount DECIMAL(12,2) NOT NULL DEFAULT 25000.00 CHECK (counted_cash_amount >= 0),
    expected_cash_amount DECIMAL(12,2) NOT NULL DEFAULT 25000.00 CHECK (expected_cash_amount >= 0),
    variance_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    gross_day_revenue DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    safe_deposit_cash DECIMAL(12,2) NOT NULL DEFAULT 0.00,
    session_status VARCHAR(20) NOT NULL DEFAULT 'OPEN'
        CHECK (session_status IN ('OPEN', 'CLOSED')),
    z_report_number VARCHAR(40),
    closed_by_name VARCHAR(100),
    verified_by_name VARCHAR(100),
    closed_at TIMESTAMP WITH TIME ZONE
);

CREATE SEQUENCE IF NOT EXISTS public.seq_pos_draft_number
    START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE CACHE 1;

CREATE TABLE IF NOT EXISTS public.pos_draft_bills (
    draft_id SERIAL PRIMARY KEY,
    draft_number VARCHAR(30) NOT NULL UNIQUE,
    draft_status VARCHAR(30) NOT NULL DEFAULT 'DRAFT'
        CHECK (draft_status IN ('DRAFT', 'PENDING_APPROVAL', 'APPROVED', 'CONVERTED', 'CANCELLED')),
    approval_type VARCHAR(30) NOT NULL DEFAULT 'NONE'
        CHECK (approval_type IN ('NONE', 'DISCOUNT', 'INSTALLMENT')),
    customer_id INT REFERENCES public.customers(customer_id) ON DELETE SET NULL,
    plan_type VARCHAR(20) NOT NULL DEFAULT 'FULL'
        CHECK (plan_type IN ('FULL', 'INSTALLMENTS')),
    full_payment_mode VARCHAR(20) NOT NULL DEFAULT 'FULL'
        CHECK (full_payment_mode IN ('FULL', 'ADVANCE_THIRD', 'CUSTOM_ADVANCE')),
    custom_advance_amount DECIMAL(12,2),
    discount_type VARCHAR(15) NOT NULL DEFAULT 'PERCENT'
        CHECK (discount_type IN ('PERCENT', 'FIXED')),
    discount_value DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (discount_value >= 0.00),
    payment_mode VARCHAR(20) NOT NULL DEFAULT 'CASH',
    items_json JSONB NOT NULL,
    installment_json JSONB,
    notes TEXT,
    created_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    created_by_name VARCHAR(100) NOT NULL DEFAULT 'Showroom Staff',
    updated_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    updated_by_name VARCHAR(100),
    approved_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    approved_by_name VARCHAR(100),
    approved_at TIMESTAMP WITH TIME ZONE,
    approval_notes TEXT,
    converted_invoice_id INT REFERENCES public.showroom_invoices(invoice_id) ON DELETE SET NULL,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_pos_draft_bills_status_updated
    ON public.pos_draft_bills (draft_status, updated_at DESC);

CREATE OR REPLACE VIEW public.vw_daily_counter_sales AS
SELECT
    DATE(si.invoice_date AT TIME ZONE 'Asia/Colombo') AS sale_date,
    COUNT(*) FILTER (WHERE si.invoice_status IN ('PAID', 'PENDING')) AS active_invoice_count,
    COUNT(*) FILTER (WHERE si.payment_mode = 'CASH' AND si.invoice_status = 'PAID') AS cash_invoice_count,
    COUNT(*) FILTER (WHERE si.payment_mode = 'CARD' AND si.invoice_status = 'PAID') AS card_slip_count,
    COUNT(*) FILTER (WHERE si.payment_mode = 'BANK_TRANSFER' AND si.invoice_status IN ('PAID', 'PENDING')) AS bank_slip_count,
    COALESCE(SUM(si.total_amount) FILTER (WHERE si.payment_mode = 'CASH' AND si.invoice_status = 'PAID'), 0.00) AS cash_sales_total,
    COALESCE(SUM(si.total_amount) FILTER (WHERE si.payment_mode = 'CARD' AND si.invoice_status = 'PAID'), 0.00) AS card_sales_total,
    COALESCE(SUM(si.total_amount) FILTER (WHERE si.payment_mode = 'BANK_TRANSFER' AND si.invoice_status IN ('PAID', 'PENDING')), 0.00) AS bank_transfer_total,
    COALESCE(SUM(si.total_amount) FILTER (WHERE si.invoice_status IN ('PAID', 'PENDING')), 0.00) AS gross_revenue,
    COALESCE(SUM(si.discount_amount) FILTER (WHERE si.invoice_status IN ('PAID', 'PENDING')), 0.00) AS total_discounts_granted,
    COUNT(*) FILTER (WHERE si.invoice_status IN ('VOIDED', 'REFUNDED')) AS voided_or_refunded_count
FROM public.showroom_invoices si
GROUP BY DATE(si.invoice_date AT TIME ZONE 'Asia/Colombo');

-- Prerequisites for Universal Full Payments (019, 021, 022, 023_installments, 024, 026) on fresh empty databases
CREATE SEQUENCE IF NOT EXISTS public.seq_custom_quotation_number
    START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE CACHE 1;
CREATE SEQUENCE IF NOT EXISTS public.seq_custom_order_number
    START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE CACHE 1;
CREATE SEQUENCE IF NOT EXISTS public.seq_custom_order_receipt_number
    START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE CACHE 1;
CREATE SEQUENCE IF NOT EXISTS public.seq_installment_agreement_number
    START WITH 1 INCREMENT BY 1 NO MINVALUE NO MAXVALUE CACHE 1;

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

CREATE TABLE IF NOT EXISTS public.custom_quotations (
    quotation_id SERIAL PRIMARY KEY,
    quotation_number VARCHAR(30) UNIQUE NOT NULL,
    customer_id INT NOT NULL REFERENCES public.customers(customer_id) ON DELETE RESTRICT,
    secondary_phone VARCHAR(20),
    representative_name VARCHAR(100),
    customer_notes TEXT,
    furniture_category VARCHAR(50) NOT NULL
        CHECK (furniture_category IN ('Almari', 'Dining Table and Chairs', 'Wooden Chair Settee', 'Chairs', 'Other')),
    item_name VARCHAR(120) NOT NULL DEFAULT '',
    timber_type VARCHAR(50) NOT NULL
        CHECK (timber_type IN ('Teak', 'Mahogany', 'Nadun', 'Buruta', 'Other')),
    furniture_description TEXT NOT NULL CHECK (LENGTH(BTRIM(furniture_description)) > 0),
    quantity INT NOT NULL DEFAULT 1 CHECK (quantity > 0),
    dimensions_spec VARCHAR(150),
    design_notes TEXT,
    sketch_file_name VARCHAR(255),
    sketch_content_type VARCHAR(60),
    sketch_storage_key VARCHAR(255),
    raw_moratuwa_cost DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (raw_moratuwa_cost >= 0.00),
    delivery_cost DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (delivery_cost >= 0.00),
    finishing_cost DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (finishing_cost >= 0.00),
    other_costs DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (other_costs >= 0.00),
    profit_percent DECIMAL(5,2) NOT NULL DEFAULT 20.00 CHECK (profit_percent >= 0.00 AND profit_percent <= 500.00),
    tax_percent DECIMAL(5,2) NOT NULL DEFAULT 0.00 CHECK (tax_percent >= 0.00 AND tax_percent <= 100.00),
    discount_percent DECIMAL(5,2) NOT NULL DEFAULT 0.00 CHECK (discount_percent >= 0.00 AND discount_percent <= 50.00),
    total_estimated_cost DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (total_estimated_cost >= 0.00),
    price_after_profit DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (price_after_profit >= 0.00),
    tax_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (tax_amount >= 0.00),
    discount_amount DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (discount_amount >= 0.00),
    suggested_selling_price DECIMAL(12,2) NOT NULL DEFAULT 0.00 CHECK (suggested_selling_price >= 0.00),
    agreed_price DECIMAL(12,2) CHECK (agreed_price IS NULL OR agreed_price > 0.00),
    quotation_status VARCHAR(25) NOT NULL DEFAULT 'DRAFT'
        CHECK (quotation_status IN ('DRAFT', 'PRICE_AGREED', 'CONVERTED', 'CANCELLED')),
    created_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    updated_by INT REFERENCES public.users(user_id) ON DELETE SET NULL,
    cancelled_at TIMESTAMP WITH TIME ZONE,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

ALTER TABLE public.custom_orders
    ADD COLUMN IF NOT EXISTS quotation_id INT REFERENCES public.custom_quotations(quotation_id) ON DELETE RESTRICT,
    ADD COLUMN IF NOT EXISTS payment_plan VARCHAR(20) NOT NULL DEFAULT 'FULL',
    ADD COLUMN IF NOT EXISTS payment_status VARCHAR(20) NOT NULL DEFAULT 'UNPAID',
    ADD COLUMN IF NOT EXISTS confirmed_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed BOOLEAN NOT NULL DEFAULT FALSE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_at TIMESTAMP WITH TIME ZONE,
    ADD COLUMN IF NOT EXISTS delivery_confirmed_by INT REFERENCES public.users(user_id) ON DELETE SET NULL;

CREATE TABLE IF NOT EXISTS public.installment_agreements (
    agreement_id SERIAL PRIMARY KEY,
    agreement_number VARCHAR(30) NOT NULL UNIQUE,
    source_type VARCHAR(20) NOT NULL DEFAULT 'CUSTOM_ORDER'
        CHECK (source_type IN ('CUSTOM_ORDER', 'RETAIL_ORDER')),
    custom_order_id INT REFERENCES public.custom_orders (order_id) ON DELETE RESTRICT,
    quotation_id INT REFERENCES public.custom_quotations (quotation_id) ON DELETE RESTRICT,
    retail_invoice_id INT REFERENCES public.showroom_invoices (invoice_id) ON DELETE RESTRICT,
    retail_order_number VARCHAR(50),
    customer_id INT NOT NULL REFERENCES public.customers (customer_id) ON DELETE RESTRICT,
    is_trusted_customer BOOLEAN NOT NULL CHECK (is_trusted_customer = TRUE),
    guarantor_name VARCHAR(120) NOT NULL,
    guarantor_phone VARCHAR(30) NOT NULL,
    guarantor_nic VARCHAR(40) NOT NULL,
    guarantor_address TEXT NOT NULL,
    guarantee_notes TEXT,
    guarantee_file_name VARCHAR(255),
    guarantee_content_type VARCHAR(60),
    guarantee_storage_key VARCHAR(255),
    approved_by_user_id INT NOT NULL REFERENCES public.users (user_id),
    approved_by_name VARCHAR(100) NOT NULL,
    approved_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    collection_option VARCHAR(25) NOT NULL CHECK (collection_option IN ('KEEP_IN_SHOP', 'EARLY_COLLECTION')),
    installment_count INT NOT NULL CHECK (installment_count IN (3, 6)),
    delivery_eligible BOOLEAN NOT NULL DEFAULT FALSE,
    delivery_confirmed BOOLEAN NOT NULL DEFAULT FALSE,
    delivery_confirmed_at TIMESTAMP WITH TIME ZONE,
    delivery_confirmed_by INT REFERENCES public.users (user_id),
    original_agreed_price NUMERIC(12, 2) NOT NULL CHECK (original_agreed_price > 0),
    charge_type VARCHAR(15) NOT NULL CHECK (charge_type IN ('PERCENT', 'FIXED')),
    charge_value NUMERIC(12, 2) NOT NULL CHECK (charge_value >= 0),
    additional_charge_amount NUMERIC(12, 2) NOT NULL CHECK (additional_charge_amount >= 0),
    final_installment_total NUMERIC(12, 2) NOT NULL CHECK (final_installment_total >= original_agreed_price),
    min_initial_payment_amount NUMERIC(12, 2) NOT NULL CHECK (min_initial_payment_amount > 0),
    initial_payment_amount NUMERIC(12, 2) NOT NULL CHECK (initial_payment_amount >= min_initial_payment_amount),
    completion_discount_percent NUMERIC(5, 2) NOT NULL DEFAULT 0.00 CHECK (completion_discount_percent >= 0 AND completion_discount_percent <= 50),
    completion_discount_amount NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (completion_discount_amount >= 0),
    completion_discount_applied BOOLEAN NOT NULL DEFAULT FALSE,
    agreement_status VARCHAR(20) NOT NULL DEFAULT 'ACTIVE' CHECK (agreement_status IN ('ACTIVE', 'COMPLETED', 'CANCELLED')),
    total_paid NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (total_paid >= 0),
    remaining_balance NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (remaining_balance >= 0),
    cancellation_reason TEXT,
    cancelled_by_user_id INT REFERENCES public.users (user_id),
    cancelled_by_name VARCHAR(100),
    cancelled_at TIMESTAMP WITH TIME ZONE,
    requires_refund_review BOOLEAN NOT NULL DEFAULT FALSE,
    requires_production_review BOOLEAN NOT NULL DEFAULT FALSE,
    last_adjustment_reason TEXT,
    last_adjusted_by INT REFERENCES public.users (user_id),
    last_adjusted_at TIMESTAMP WITH TIME ZONE,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS public.installment_schedule_items (
    schedule_item_id SERIAL PRIMARY KEY,
    agreement_id INT NOT NULL REFERENCES public.installment_agreements (agreement_id) ON DELETE CASCADE,
    installment_number INT NOT NULL CHECK (installment_number BETWEEN 1 AND 6),
    due_date DATE NOT NULL,
    scheduled_amount NUMERIC(12, 2) NOT NULL CHECK (scheduled_amount > 0),
    paid_amount NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (paid_amount >= 0),
    discount_applied_amount NUMERIC(12, 2) NOT NULL DEFAULT 0.00 CHECK (discount_applied_amount >= 0),
    item_status VARCHAR(20) NOT NULL DEFAULT 'PENDING' CHECK (item_status IN ('PENDING', 'PARTIAL', 'PAID')),
    paid_at TIMESTAMP WITH TIME ZONE,
    last_deposit_id INT,
    CONSTRAINT uq_installment_schedule_agreement_num UNIQUE (agreement_id, installment_number)
);

ALTER TABLE public.order_deposits
    ALTER COLUMN order_id DROP NOT NULL;

ALTER TABLE public.order_deposits
    ADD COLUMN IF NOT EXISTS payment_type VARCHAR(25) NOT NULL DEFAULT 'ADVANCE_DEPOSIT',
    ADD COLUMN IF NOT EXISTS receipt_number VARCHAR(30),
    ADD COLUMN IF NOT EXISTS payment_status VARCHAR(20) NOT NULL DEFAULT 'SUCCEEDED',
    ADD COLUMN IF NOT EXISTS idempotency_key VARCHAR(100),
    ADD COLUMN IF NOT EXISTS proof_file_name VARCHAR(255),
    ADD COLUMN IF NOT EXISTS proof_content_type VARCHAR(60),
    ADD COLUMN IF NOT EXISTS proof_storage_key VARCHAR(255),
    ADD COLUMN IF NOT EXISTS recorded_by_name VARCHAR(100),
    ADD COLUMN IF NOT EXISTS whatsapp_status VARCHAR(25) NOT NULL DEFAULT 'READY',
    ADD COLUMN IF NOT EXISTS whatsapp_share_url TEXT,
    ADD COLUMN IF NOT EXISTS agreement_id INT REFERENCES public.installment_agreements (agreement_id),
    ADD COLUMN IF NOT EXISTS installment_number INT,
    ADD COLUMN IF NOT EXISTS completion_discount_applied NUMERIC(12, 2) NOT NULL DEFAULT 0.00,
    ADD COLUMN IF NOT EXISTS allocation_summary JSONB,
    ADD COLUMN IF NOT EXISTS retail_invoice_id INT REFERENCES public.showroom_invoices(invoice_id) ON DELETE RESTRICT;

CREATE INDEX IF NOT EXISTS idx_order_deposits_retail_invoice_id
    ON public.order_deposits (retail_invoice_id)
    WHERE retail_invoice_id IS NOT NULL;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'chk_order_deposits_order_or_agreement') THEN
        ALTER TABLE public.order_deposits DROP CONSTRAINT chk_order_deposits_order_or_agreement;
    END IF;
    ALTER TABLE public.order_deposits
        ADD CONSTRAINT chk_order_deposits_order_or_agreement
        CHECK (order_id IS NOT NULL OR agreement_id IS NOT NULL OR retail_invoice_id IS NOT NULL);
END $$;

CREATE OR REPLACE VIEW public.vw_universal_full_payment_orders AS
SELECT
    'CUSTOM_ORDER'::VARCHAR(20) AS source_type,
    co.order_id AS source_id,
    co.order_number::VARCHAR(50) AS order_number,
    q.quotation_number::VARCHAR(60) AS secondary_reference,
    co.customer_id AS customer_id,
    c.full_name::VARCHAR(100) AS customer_name,
    c.phone_number::VARCHAR(20) AS customer_phone,
    c.whatsapp_number::VARCHAR(20) AS customer_whatsapp,
    COALESCE(co.confirmed_at, co.created_at) AS order_date,
    co.agreed_price::DECIMAL(12,2) AS original_order_total,
    co.deposit_paid::DECIMAL(12,2) AS total_paid,
    GREATEST(COALESCE(co.remaining_balance, co.agreed_price - co.deposit_paid), 0.00)::DECIMAL(12,2) AS remaining_balance,
    (CASE
        WHEN co.order_status = 'CANCELLED' THEN 'CANCELLED'
        WHEN COALESCE(co.remaining_balance, co.agreed_price - co.deposit_paid) <= 0.00 THEN 'PAID'
        WHEN co.deposit_paid > 0.00 THEN 'PARTIALLY_PAID'
        ELSE 'UNPAID'
    END)::VARCHAR(20) AS payment_status,
    COALESCE(co.order_status, 'CONFIRMED')::VARCHAR(30) AS order_status,
    pj.current_stage::VARCHAR(40) AS production_stage,
    pj.job_ticket_no::VARCHAR(30) AS linked_job_ticket_no,
    COALESCE(dep.latest_payment_date, co.confirmed_at, co.created_at) AS latest_payment_date,
    dep.latest_payment_method::VARCHAR(20) AS latest_payment_method,
    COALESCE(dep.payment_count, 0)::INT AS payment_count,
    COALESCE(dep.initial_advance_amount, co.deposit_paid)::DECIMAL(12,2) AS initial_advance_amount,
    COALESCE(co.furniture_description, '')::TEXT AS item_summary,
    (COALESCE(co.order_status, 'CONFIRMED') <> 'CANCELLED'
     AND GREATEST(COALESCE(co.remaining_balance, co.agreed_price - co.deposit_paid), 0.00) <= 0.00)::BOOLEAN AS delivery_eligible,
    COALESCE(co.delivery_confirmed, FALSE)::BOOLEAN AS delivery_confirmed,
    co.delivery_confirmed_at AS delivery_confirmed_at
FROM public.custom_orders co
JOIN public.customers c ON c.customer_id = co.customer_id
LEFT JOIN public.custom_quotations q ON q.quotation_id = co.quotation_id
LEFT JOIN public.production_jobs pj ON pj.order_id = co.order_id
LEFT JOIN LATERAL (
    SELECT
        COUNT(*)::INT AS payment_count,
        MAX(d.payment_date) AS latest_payment_date,
        (ARRAY_AGG(d.payment_method ORDER BY d.payment_date DESC, d.deposit_id DESC))[1] AS latest_payment_method,
        (ARRAY_AGG(d.deposit_amount ORDER BY d.payment_date ASC, d.deposit_id ASC))[1] AS initial_advance_amount
    FROM public.order_deposits d
    WHERE d.order_id = co.order_id
      AND d.agreement_id IS NULL
      AND COALESCE(d.payment_status, 'SUCCEEDED') = 'SUCCEEDED'
) dep ON TRUE
WHERE NOT EXISTS (
    SELECT 1 FROM public.installment_agreements ia
    WHERE ia.custom_order_id = co.order_id
)
UNION ALL
SELECT
    'RETAIL_ORDER'::VARCHAR(20) AS source_type,
    si.invoice_id AS source_id,
    si.invoice_number::VARCHAR(50) AS order_number,
    si.payment_reference::VARCHAR(60) AS secondary_reference,
    si.customer_id AS customer_id,
    COALESCE(c.full_name, 'Walk-in Customer')::VARCHAR(100) AS customer_name,
    c.phone_number::VARCHAR(20) AS customer_phone,
    c.whatsapp_number::VARCHAR(20) AS customer_whatsapp,
    si.invoice_date AS order_date,
    calc.original_order_total::DECIMAL(12,2) AS original_order_total,
    calc.total_paid::DECIMAL(12,2) AS total_paid,
    calc.remaining_balance::DECIMAL(12,2) AS remaining_balance,
    (CASE
        WHEN COALESCE(si.invoice_status, 'PAID') = 'VOIDED' THEN 'VOIDED'
        WHEN COALESCE(si.invoice_status, 'PAID') = 'REFUNDED' THEN 'REFUNDED'
        WHEN calc.remaining_balance <= 0.00 THEN 'PAID'
        WHEN calc.total_paid > 0.00 THEN 'PARTIALLY_PAID'
        ELSE 'UNPAID'
    END)::VARCHAR(20) AS payment_status,
    COALESCE(si.invoice_status, 'PAID')::VARCHAR(30) AS order_status,
    NULL::VARCHAR(40) AS production_stage,
    NULL::VARCHAR(30) AS linked_job_ticket_no,
    COALESCE(dep.latest_payment_date, si.invoice_date) AS latest_payment_date,
    COALESCE(dep.latest_payment_method, si.payment_mode)::VARCHAR(20) AS latest_payment_method,
    (1 + COALESCE(dep.extra_count, 0))::INT AS payment_count,
    si.total_amount::DECIMAL(12,2) AS initial_advance_amount,
    COALESCE(li.item_summary, 'Showroom Retail Sale')::TEXT AS item_summary,
    (COALESCE(si.invoice_status, 'PAID') NOT IN ('VOIDED', 'REFUNDED')
     AND calc.remaining_balance <= 0.00)::BOOLEAN AS delivery_eligible,
    COALESCE(si.delivery_confirmed, TRUE)::BOOLEAN AS delivery_confirmed,
    si.delivery_confirmed_at AS delivery_confirmed_at
FROM public.showroom_invoices si
LEFT JOIN public.customers c ON c.customer_id = si.customer_id
LEFT JOIN LATERAL (
    SELECT
        COUNT(*)::INT AS extra_count,
        COALESCE(SUM(d.deposit_amount), 0.00) AS extra_paid,
        MAX(d.payment_date) AS latest_payment_date,
        (ARRAY_AGG(d.payment_method ORDER BY d.payment_date DESC, d.deposit_id DESC))[1] AS latest_payment_method
    FROM public.order_deposits d
    WHERE d.retail_invoice_id = si.invoice_id
      AND d.agreement_id IS NULL
      AND COALESCE(d.payment_status, 'SUCCEEDED') = 'SUCCEEDED'
) dep ON TRUE
LEFT JOIN LATERAL (
    SELECT COALESCE(SUM(t.amount), 0.00) AS refund_delta
    FROM public.cash_counter_transactions t
    WHERE t.invoice_id = si.invoice_id
      AND t.transaction_type = 'VOID_REFUND'
) rf ON TRUE
CROSS JOIN LATERAL (
    SELECT
        ROUND(GREATEST(COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) - COALESCE(si.discount_amount, 0.00), si.total_amount), 2) AS original_order_total,
        (CASE
            WHEN COALESCE(si.invoice_status, 'PAID') = 'VOIDED' THEN 0.00
            ELSE GREATEST(0.00, ROUND(si.total_amount + COALESCE(dep.extra_paid, 0.00) + COALESCE(rf.refund_delta, 0.00), 2))
        END) AS total_paid,
        (CASE
            WHEN COALESCE(si.invoice_status, 'PAID') IN ('VOIDED', 'REFUNDED') THEN 0.00
            ELSE GREATEST(0.00, ROUND(
                GREATEST(COALESCE(NULLIF(si.subtotal_amount, 0), si.total_amount) - COALESCE(si.discount_amount, 0.00), si.total_amount)
                - GREATEST(0.00, ROUND(si.total_amount + COALESCE(dep.extra_paid, 0.00) + COALESCE(rf.refund_delta, 0.00), 2)),
            2))
        END) AS remaining_balance
) calc
LEFT JOIN LATERAL (
    SELECT STRING_AGG(
        sii.quantity::TEXT || 'x ' || COALESCE(NULLIF(BTRIM(sii.item_name_snapshot), ''), ff.item_name, 'Furniture Item'),
        ', ' ORDER BY sii.item_id
    ) AS item_summary
    FROM public.showroom_invoice_items sii
    LEFT JOIN public.finished_furniture ff ON ff.product_id = sii.product_id
    WHERE sii.invoice_id = si.invoice_id
) li ON TRUE
WHERE COALESCE(si.payment_plan, 'FULL') = 'FULL'
  AND NOT EXISTS (
      SELECT 1 FROM public.installment_agreements ia
      WHERE ia.retail_invoice_id = si.invoice_id
  );

CREATE OR REPLACE PROCEDURE public.sp_record_custom_order_remaining_payment(
    p_order_id INT,
    p_amount_paid NUMERIC,
    p_payment_method VARCHAR,
    p_reference_number VARCHAR,
    p_idempotency_key VARCHAR,
    p_actor_id INT,
    p_actor_name VARCHAR,
    p_proof_file_name VARCHAR,
    p_proof_content_type VARCHAR,
    p_proof_storage_key VARCHAR,
    OUT p_deposit_id INT,
    OUT p_receipt_number VARCHAR,
    OUT p_new_total_paid NUMERIC,
    OUT p_new_remaining NUMERIC,
    OUT p_new_payment_status VARCHAR,
    OUT p_was_duplicate BOOLEAN
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_order RECORD;
    v_existing RECORD;
    v_amount NUMERIC(12,2);
    v_remaining NUMERIC(12,2);
    v_method VARCHAR(20);
    v_payment_type VARCHAR(25);
BEGIN
    p_was_duplicate := FALSE;
    IF p_idempotency_key IS NOT NULL AND BTRIM(p_idempotency_key) <> '' THEN
        SELECT d.deposit_id, d.receipt_number, co.deposit_paid, co.remaining_balance, co.payment_status
        INTO v_existing
        FROM public.order_deposits d
        JOIN public.custom_orders co ON co.order_id = d.order_id
        WHERE d.idempotency_key = BTRIM(p_idempotency_key)
        LIMIT 1;
        IF FOUND THEN
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_new_total_paid := v_existing.deposit_paid;
            p_new_remaining := GREATEST(v_existing.remaining_balance, 0.00);
            p_new_payment_status := v_existing.payment_status;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;
    SELECT * INTO v_order FROM public.custom_orders WHERE order_id = p_order_id FOR UPDATE;
    IF NOT FOUND THEN RAISE EXCEPTION 'ORDER_NOT_FOUND: Custom order #% was not found.', p_order_id; END IF;
    IF v_order.order_status = 'CANCELLED' THEN RAISE EXCEPTION 'ORDER_CANCELLED: Cannot record payments against cancelled order %.', v_order.order_number; END IF;
    IF EXISTS (SELECT 1 FROM public.installment_agreements ia WHERE ia.custom_order_id = p_order_id) THEN
        RAISE EXCEPTION 'INSTALLMENT_ORDER_NOT_ALLOWED: Custom order % is on an installment plan.', v_order.order_number;
    END IF;
    v_remaining := ROUND(GREATEST(COALESCE(v_order.remaining_balance, v_order.agreed_price - v_order.deposit_paid), 0.00), 2);
    IF v_remaining <= 0.00 THEN RAISE EXCEPTION 'ALREADY_PAID: Custom order % is already fully settled.', v_order.order_number; END IF;
    v_amount := ROUND(COALESCE(p_amount_paid, 0.00), 2);
    IF v_amount <= 0.00 THEN RAISE EXCEPTION 'INVALID_AMOUNT: Payment amount must be greater than zero.'; END IF;
    IF v_amount > v_remaining THEN RAISE EXCEPTION 'OVERPAYMENT_NOT_ALLOWED: Payment amount Rs. % exceeds the remaining balance of Rs. %.', v_amount, v_remaining; END IF;
    v_method := UPPER(BTRIM(COALESCE(p_payment_method, '')));
    IF v_method NOT IN ('CASH', 'CARD', 'BANK_TRANSFER') THEN RAISE EXCEPTION 'INVALID_PAYMENT_METHOD: Payment method must be CASH, CARD, or BANK_TRANSFER.'; END IF;
    p_new_total_paid := ROUND(v_order.deposit_paid + v_amount, 2);
    p_new_remaining := ROUND(GREATEST(v_order.agreed_price - p_new_total_paid, 0.00), 2);
    p_new_payment_status := CASE WHEN p_new_remaining <= 0.00 THEN 'PAID' ELSE 'PARTIALLY_PAID' END;
    v_payment_type := CASE WHEN p_new_remaining <= 0.00 THEN 'FULL_PAYMENT' ELSE 'ADVANCE_DEPOSIT' END;
    p_receipt_number := 'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0');
    UPDATE public.custom_orders SET deposit_paid = p_new_total_paid, payment_plan = 'FULL', payment_status = p_new_payment_status WHERE order_id = p_order_id;
    INSERT INTO public.order_deposits (
        order_id, agreement_id, deposit_amount, payment_method, reference_number, received_by, recorded_by_name,
        payment_type, receipt_number, payment_status, idempotency_key, proof_file_name, proof_content_type, proof_storage_key, whatsapp_status
    ) VALUES (
        p_order_id, NULL, v_amount, v_method, NULLIF(BTRIM(COALESCE(p_reference_number, '')), ''), p_actor_id, NULLIF(BTRIM(COALESCE(p_actor_name, '')), ''),
        v_payment_type, p_receipt_number, 'SUCCEEDED', NULLIF(BTRIM(COALESCE(p_idempotency_key, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_file_name, '')), ''), NULLIF(BTRIM(COALESCE(p_proof_content_type, '')), ''), NULLIF(BTRIM(COALESCE(p_proof_storage_key, '')), ''), 'READY'
    ) RETURNING deposit_id INTO p_deposit_id;
END;
$$;

CREATE OR REPLACE PROCEDURE public.sp_record_retail_order_remaining_payment(
    p_invoice_id INT,
    p_amount_paid NUMERIC,
    p_payment_method VARCHAR,
    p_reference_number VARCHAR,
    p_cash_received NUMERIC,
    p_idempotency_key VARCHAR,
    p_actor_id INT,
    p_actor_name VARCHAR,
    p_proof_file_name VARCHAR,
    p_proof_content_type VARCHAR,
    p_proof_storage_key VARCHAR,
    OUT p_deposit_id INT,
    OUT p_receipt_number VARCHAR,
    OUT p_new_total_paid NUMERIC,
    OUT p_new_remaining NUMERIC,
    OUT p_new_payment_status VARCHAR,
    OUT p_was_duplicate BOOLEAN
)
LANGUAGE plpgsql
AS $$
DECLARE
    v_inv RECORD;
    v_existing RECORD;
    v_net_bill NUMERIC(12,2);
    v_extra_paid NUMERIC(12,2) := 0.00;
    v_current_paid NUMERIC(12,2);
    v_remaining NUMERIC(12,2);
    v_amount NUMERIC(12,2);
    v_cash_recv NUMERIC(12,2);
    v_method VARCHAR(20);
    v_payment_type VARCHAR(25);
BEGIN
    p_was_duplicate := FALSE;
    IF p_idempotency_key IS NOT NULL AND BTRIM(p_idempotency_key) <> '' THEN
        SELECT d.deposit_id, d.receipt_number, d.retail_invoice_id INTO v_existing
        FROM public.order_deposits d
        WHERE d.idempotency_key = BTRIM(p_idempotency_key) AND d.retail_invoice_id IS NOT NULL LIMIT 1;
        IF FOUND THEN
            SELECT si.subtotal_amount, si.discount_amount, si.total_amount INTO v_inv FROM public.showroom_invoices si WHERE si.invoice_id = v_existing.retail_invoice_id;
            v_net_bill := ROUND(GREATEST(COALESCE(NULLIF(v_inv.subtotal_amount, 0), v_inv.total_amount) - COALESCE(v_inv.discount_amount, 0.00), v_inv.total_amount), 2);
            SELECT COALESCE(SUM(d2.deposit_amount), 0.00) INTO v_extra_paid FROM public.order_deposits d2
            WHERE d2.retail_invoice_id = v_existing.retail_invoice_id AND d2.agreement_id IS NULL AND COALESCE(d2.payment_status, 'SUCCEEDED') = 'SUCCEEDED';
            p_deposit_id := v_existing.deposit_id;
            p_receipt_number := v_existing.receipt_number;
            p_new_total_paid := ROUND(v_inv.total_amount + v_extra_paid, 2);
            p_new_remaining := ROUND(GREATEST(v_net_bill - p_new_total_paid, 0.00), 2);
            p_new_payment_status := CASE WHEN p_new_remaining <= 0.00 THEN 'PAID' ELSE 'PARTIALLY_PAID' END;
            p_was_duplicate := TRUE;
            RETURN;
        END IF;
    END IF;
    SELECT * INTO v_inv FROM public.showroom_invoices WHERE invoice_id = p_invoice_id FOR UPDATE;
    IF NOT FOUND THEN RAISE EXCEPTION 'ORDER_NOT_FOUND: Retail invoice #% was not found.', p_invoice_id; END IF;
    IF COALESCE(v_inv.invoice_status, 'PAID') IN ('VOIDED', 'REFUNDED') THEN RAISE EXCEPTION 'ORDER_CANCELLED: Cannot record payments against % invoice %.', LOWER(v_inv.invoice_status), v_inv.invoice_number; END IF;
    IF COALESCE(v_inv.payment_plan, 'FULL') = 'INSTALLMENTS' OR EXISTS (SELECT 1 FROM public.installment_agreements ia WHERE ia.retail_invoice_id = p_invoice_id) THEN
        RAISE EXCEPTION 'INSTALLMENT_ORDER_NOT_ALLOWED: Retail invoice % is on an installment plan.', v_inv.invoice_number;
    END IF;
    v_net_bill := ROUND(GREATEST(COALESCE(NULLIF(v_inv.subtotal_amount, 0), v_inv.total_amount) - COALESCE(v_inv.discount_amount, 0.00), v_inv.total_amount), 2);
    SELECT COALESCE(SUM(d.deposit_amount), 0.00) INTO v_extra_paid FROM public.order_deposits d
    WHERE d.retail_invoice_id = p_invoice_id AND d.agreement_id IS NULL AND COALESCE(d.payment_status, 'SUCCEEDED') = 'SUCCEEDED';
    v_current_paid := ROUND(v_inv.total_amount + v_extra_paid, 2);
    v_remaining := ROUND(GREATEST(v_net_bill - v_current_paid, 0.00), 2);
    IF v_remaining <= 0.00 THEN RAISE EXCEPTION 'ALREADY_PAID: Retail invoice % is already fully settled.', v_inv.invoice_number; END IF;
    v_amount := ROUND(COALESCE(p_amount_paid, 0.00), 2);
    IF v_amount <= 0.00 THEN RAISE EXCEPTION 'INVALID_AMOUNT: Payment amount must be greater than zero.'; END IF;
    IF v_amount > v_remaining THEN RAISE EXCEPTION 'OVERPAYMENT_NOT_ALLOWED: Payment amount Rs. % exceeds the remaining balance of Rs. %.', v_amount, v_remaining; END IF;
    v_method := UPPER(BTRIM(COALESCE(p_payment_method, '')));
    IF v_method NOT IN ('CASH', 'CARD', 'BANK_TRANSFER') THEN RAISE EXCEPTION 'INVALID_PAYMENT_METHOD: Payment method must be CASH, CARD, or BANK_TRANSFER.'; END IF;
    v_cash_recv := CASE WHEN v_method = 'CASH' THEN GREATEST(v_amount, ROUND(COALESCE(p_cash_received, v_amount), 2)) ELSE v_amount END;
    p_new_total_paid := ROUND(v_current_paid + v_amount, 2);
    p_new_remaining := ROUND(GREATEST(v_net_bill - p_new_total_paid, 0.00), 2);
    p_new_payment_status := CASE WHEN p_new_remaining <= 0.00 THEN 'PAID' ELSE 'PARTIALLY_PAID' END;
    v_payment_type := CASE WHEN p_new_remaining <= 0.00 THEN 'FULL_PAYMENT' ELSE 'ADVANCE_DEPOSIT' END;
    p_receipt_number := 'RCP-' || TO_CHAR(CURRENT_DATE, 'YYYYMMDD') || '-' || LPAD(NEXTVAL('public.seq_custom_order_receipt_number')::TEXT, 4, '0');
    INSERT INTO public.order_deposits (
        order_id, agreement_id, retail_invoice_id, deposit_amount, payment_method, reference_number, received_by, recorded_by_name,
        payment_type, receipt_number, payment_status, idempotency_key, proof_file_name, proof_content_type, proof_storage_key, whatsapp_status
    ) VALUES (
        NULL, NULL, p_invoice_id, v_amount, v_method, NULLIF(BTRIM(COALESCE(p_reference_number, '')), ''), p_actor_id, NULLIF(BTRIM(COALESCE(p_actor_name, '')), ''),
        v_payment_type, p_receipt_number, 'SUCCEEDED', NULLIF(BTRIM(COALESCE(p_idempotency_key, '')), ''),
        NULLIF(BTRIM(COALESCE(p_proof_file_name, '')), ''), NULLIF(BTRIM(COALESCE(p_proof_content_type, '')), ''), NULLIF(BTRIM(COALESCE(p_proof_storage_key, '')), ''), 'READY'
    ) RETURNING deposit_id INTO p_deposit_id;
    INSERT INTO public.cash_counter_transactions (
        invoice_id, till_number, transaction_type, payment_mode, amount, cash_received, change_due, reference_code, recorded_by, recorded_by_name
    ) VALUES (
        p_invoice_id, COALESCE(NULLIF(BTRIM(v_inv.till_number), ''), 'Till #01'), 'RETAIL_BALANCE_PAYMENT', v_method,
        v_amount, v_cash_recv, GREATEST(0.00, v_cash_recv - v_amount), COALESCE(NULLIF(BTRIM(COALESCE(p_reference_number, '')), ''), p_receipt_number),
        p_actor_id, COALESCE(NULLIF(BTRIM(COALESCE(p_actor_name, '')), ''), 'Showroom Staff')
    );
    INSERT INTO public.audit_logs (user_id, action, entity_name, entity_id, new_values)
    VALUES (
        p_actor_id,
        CASE WHEN p_new_remaining <= 0.00 THEN 'RETAIL_FULL_PAYMENT_SETTLED' ELSE 'RETAIL_REMAINING_PAYMENT_RECORDED' END,
        'showroom_invoices',
        p_invoice_id,
        jsonb_build_object(
            'invoice_number', v_inv.invoice_number, 'receipt_number', p_receipt_number, 'amount_paid', v_amount,
            'payment_method', v_method, 'new_total_paid', p_new_total_paid, 'new_remaining', p_new_remaining, 'payment_status', p_new_payment_status
        )
    );
END;
$$;

CREATE OR REPLACE FUNCTION public.fn_trg_showroom_invoices_owner_notify()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_actor_id INT;
    v_actor_name VARCHAR(100);
    v_customer_name VARCHAR(100);
    v_method_label TEXT;
    v_net_bill NUMERIC(12,2);
    v_remaining NUMERIC(12,2);
    v_msg TEXT;
BEGIN
    IF COALESCE(NEW.payment_plan, 'FULL') <> 'FULL' THEN RETURN NULL; END IF;
    v_actor_id := COALESCE(NEW.billed_by, NULLIF(current_setting('app.current_user_id', true), '')::INT);
    IF v_actor_id IS NOT NULL THEN SELECT full_name INTO v_actor_name FROM public.users WHERE user_id = v_actor_id; END IF;
    v_actor_name := COALESCE(NULLIF(BTRIM(v_actor_name), ''), NULLIF(BTRIM(NEW.billed_by_name), ''), 'Showroom Staff');
    IF NEW.customer_id IS NOT NULL THEN SELECT full_name INTO v_customer_name FROM public.customers WHERE customer_id = NEW.customer_id; END IF;
    v_customer_name := COALESCE(NULLIF(BTRIM(v_customer_name), ''), 'Walk-in Customer');
    v_method_label := CASE NEW.payment_mode WHEN 'BANK_TRANSFER' THEN 'Bank Transfer' WHEN 'CARD' THEN 'Card' ELSE 'Cash' END;
    v_net_bill := ROUND(GREATEST(COALESCE(NULLIF(NEW.subtotal_amount, 0), NEW.total_amount) - COALESCE(NEW.discount_amount, 0.00), NEW.total_amount), 2);
    v_remaining := ROUND(GREATEST(v_net_bill - NEW.total_amount, 0.00), 2);
    IF COALESCE(NEW.is_custom_order_deposit, FALSE) = TRUE AND v_remaining > 0.00 THEN
        v_msg := FORMAT('%s recorded retail advance payment %s of Rs. %s (Remaining: Rs. %s) via %s for %s.',
            v_actor_name, NEW.invoice_number, TO_CHAR(NEW.total_amount, 'FM999,999,990.00'), TO_CHAR(v_remaining, 'FM999,999,990.00'), v_method_label, v_customer_name);
    ELSE
        v_msg := FORMAT('%s completed retail full payment %s of Rs. %s via %s for %s.',
            v_actor_name, NEW.invoice_number, TO_CHAR(NEW.total_amount, 'FM999,999,990.00'), v_method_label, v_customer_name);
    END IF;
    INSERT INTO public.owner_notifications (actor_user_id, actor_name, action_type, entity_name, entity_id, message)
    VALUES (v_actor_id, v_actor_name, 'RETAIL_FULL_PAYMENT_RECORDED', 'showroom_invoices', NEW.invoice_id, v_msg);
    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_showroom_invoices_owner_notify ON public.showroom_invoices;
CREATE TRIGGER trg_showroom_invoices_owner_notify
AFTER INSERT ON public.showroom_invoices
FOR EACH ROW EXECUTE FUNCTION public.fn_trg_showroom_invoices_owner_notify();

CREATE OR REPLACE FUNCTION public.fn_trg_order_deposits_owner_notify()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
DECLARE
    v_actor_id INT;
    v_actor_name VARCHAR(100);
    v_order_no VARCHAR(50);
    v_customer_name VARCHAR(100);
    v_agreement_no VARCHAR(30);
    v_source_label TEXT := 'Custom Order';
    v_remaining NUMERIC(12, 2);
    v_method_label TEXT;
    v_pay_label TEXT;
    v_msg TEXT;
BEGIN
    v_actor_id := COALESCE(NEW.received_by, NULLIF(current_setting('app.current_user_id', true), '')::INT);
    IF v_actor_id IS NOT NULL THEN SELECT full_name INTO v_actor_name FROM public.users WHERE user_id = v_actor_id; END IF;
    v_actor_name := COALESCE(NULLIF(BTRIM(v_actor_name), ''), NULLIF(BTRIM(NEW.recorded_by_name), ''), 'System');
    IF NEW.agreement_id IS NOT NULL THEN
        SELECT ia.agreement_number, CASE WHEN ia.source_type = 'RETAIL_ORDER' THEN 'Non-Custom Order' ELSE 'Custom Order' END,
            COALESCE(co.order_number, si.invoice_number, ia.retail_order_number, ia.agreement_number), c.full_name, ia.remaining_balance
        INTO v_agreement_no, v_source_label, v_order_no, v_customer_name, v_remaining
        FROM public.installment_agreements ia
        JOIN public.customers c ON c.customer_id = ia.customer_id
        LEFT JOIN public.custom_orders co ON co.order_id = ia.custom_order_id
        LEFT JOIN public.showroom_invoices si ON si.invoice_id = ia.retail_invoice_id
        WHERE ia.agreement_id = NEW.agreement_id;
    ELSIF NEW.order_id IS NOT NULL THEN
        SELECT co.order_number, c.full_name, co.remaining_balance INTO v_order_no, v_customer_name, v_remaining
        FROM public.custom_orders co JOIN public.customers c ON c.customer_id = co.customer_id WHERE co.order_id = NEW.order_id;
    ELSIF NEW.retail_invoice_id IS NOT NULL THEN
        v_source_label := 'Non-Custom Order';
        SELECT si.invoice_number, COALESCE(c.full_name, 'Walk-in Customer') INTO v_order_no, v_customer_name
        FROM public.showroom_invoices si LEFT JOIN public.customers c ON c.customer_id = si.customer_id WHERE si.invoice_id = NEW.retail_invoice_id;
    END IF;
    v_method_label := CASE NEW.payment_method WHEN 'BANK_TRANSFER' THEN 'Bank Transfer' WHEN 'CARD' THEN 'Card' ELSE 'Cash' END;
    v_pay_label := CASE
        WHEN NEW.payment_type = 'FULL_PAYMENT' THEN 'full payment'
        WHEN NEW.payment_type = 'FINAL_SETTLEMENT' THEN 'final installment settlement' || COALESCE(' (' || v_agreement_no || ')', '')
        WHEN NEW.payment_type = 'INSTALLMENT' THEN 'installment' || CASE WHEN NEW.installment_number IS NOT NULL THEN ' #' || NEW.installment_number::TEXT ELSE '' END || ' payment' || COALESCE(' (' || v_agreement_no || ')', '')
        WHEN NEW.agreement_id IS NOT NULL THEN 'initial installment payment' || COALESCE(' (' || v_agreement_no || ')', '')
        WHEN NEW.retail_invoice_id IS NOT NULL THEN 'remaining balance payment'
        ELSE 'advance payment'
    END;
    v_msg := FORMAT('%s recorded %s of Rs. %s via %s for %s %s (%s) — Receipt %s.',
        v_actor_name, v_pay_label, TO_CHAR(NEW.deposit_amount, 'FM999,999,990.00'), v_method_label,
        v_source_label, COALESCE(v_order_no, 'Order'), COALESCE(v_customer_name, 'Customer'), COALESCE(NEW.receipt_number, '#' || NEW.deposit_id::TEXT));
    INSERT INTO public.owner_notifications (actor_user_id, actor_name, action_type, entity_name, entity_id, message)
    VALUES (v_actor_id, v_actor_name, CASE WHEN NEW.retail_invoice_id IS NOT NULL AND NEW.agreement_id IS NULL THEN 'RETAIL_FULL_PAYMENT_RECORDED' ELSE 'CUSTOM_ORDER_PAID' END, 'order_deposits', NEW.deposit_id, v_msg);
    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_order_deposits_owner_notify ON public.order_deposits;
CREATE TRIGGER trg_order_deposits_owner_notify
AFTER INSERT ON public.order_deposits
FOR EACH ROW EXECUTE FUNCTION public.fn_trg_order_deposits_owner_notify();

UPDATE public.finished_furniture
SET cost_price = ROUND(retail_price / 1.25, 2)
WHERE cost_price IS NULL;

INSERT INTO public.customers (full_name, phone_number, whatsapp_number, delivery_address) VALUES
('Nimal Silva', '+94 77 123 4567', '+94 77 123 4567', 'Walk-in · Kottawa Showroom'),
('Kavinda Bandara', '077 842 1190', '077 842 1190', 'No. 18, High Level Road, Pannipitiya'),
('Sunethra J.', '071 553 9082', '071 553 9082', '42/B, Mattegoda Housing Scheme, Kottawa'),
('Dilshan M.', '076 910 3341', '076 910 3341', 'Walk-in · Kottawa Showroom'),
('Ceylon Timber Co.', '011 284 7720', '077 284 7720', 'Industrial Zone, Homagama'),
('Hasini Peiris', '077 612 4409', '077 612 4409', 'No. 9, Rukmalgama Road, Kottawa'),
('Roshan Silva', '075 339 8120', '075 339 8120', 'Walk-in · Kottawa Showroom'),
('Amaya Fernando', '077 998 2301', '077 998 2301', '74/1, Old Road, Maharagama')
ON CONFLICT (phone_number) DO NOTHING;

DO $$
DECLARE
    v_p1 INT; v_sku1 VARCHAR(30); v_name1 VARCHAR(120); v_price1 DECIMAL(12,2);
    v_p2 INT; v_sku2 VARCHAR(30); v_name2 VARCHAR(120); v_price2 DECIMAL(12,2);
    v_p3 INT; v_sku3 VARCHAR(30); v_name3 VARCHAR(120); v_price3 DECIMAL(12,2);
    v_c1 INT; v_c2 INT; v_c3 INT;
    v_inv1 INT; v_inv2 INT; v_inv3 INT;
    v_disc2 DECIMAL(12,2); v_tot2 DECIMAL(12,2);
    v_cash_received1 DECIMAL(12,2);
BEGIN
    IF NOT EXISTS (SELECT 1 FROM public.showroom_invoices)
       AND EXISTS (SELECT 1 FROM public.finished_furniture) THEN
        SELECT product_id, sku_code, item_name, retail_price INTO v_p1, v_sku1, v_name1, v_price1
          FROM public.finished_furniture ORDER BY CASE WHEN sku_code = 'FF-OFF-009' THEN 0 ELSE 1 END, product_id LIMIT 1;
        SELECT product_id, sku_code, item_name, retail_price INTO v_p2, v_sku2, v_name2, v_price2
          FROM public.finished_furniture ORDER BY CASE WHEN sku_code = 'FF-BED-004' THEN 0 ELSE 1 END, product_id DESC LIMIT 1;
        SELECT product_id, sku_code, item_name, retail_price INTO v_p3, v_sku3, v_name3, v_price3
          FROM public.finished_furniture ORDER BY CASE WHEN sku_code = 'FF-LIV-001' THEN 0 ELSE 1 END, product_id LIMIT 1;
        SELECT customer_id INTO v_c1 FROM public.customers WHERE phone_number = '077 842 1190' LIMIT 1;
        SELECT customer_id INTO v_c2 FROM public.customers WHERE phone_number = '071 553 9082' LIMIT 1;
        SELECT customer_id INTO v_c3 FROM public.customers WHERE phone_number = '011 284 7720' LIMIT 1;
        UPDATE public.finished_furniture SET current_stock = current_stock + 1 WHERE product_id = v_p1;
        UPDATE public.finished_furniture SET current_stock = current_stock + 1 WHERE product_id = v_p2;
        UPDATE public.finished_furniture SET current_stock = current_stock + 1 WHERE product_id = v_p3;
        v_cash_received1 := CEIL(v_price1 / 5000.0) * 5000.0;
        INSERT INTO public.showroom_invoices (
            invoice_number, customer_id, subtotal_amount, discount_code, discount_percent, discount_amount,
            total_amount, payment_mode, cash_received, change_due, payment_reference,
            invoice_status, is_custom_order_deposit, till_number, billed_by_name, invoice_date
        ) VALUES (
            'INV-2026-0481', v_c1, v_price1, NULL, 0.00, 0.00,
            v_price1, 'CASH', v_cash_received1, v_cash_received1 - v_price1, 'CASH-TILL01-0481',
            'PAID', FALSE, 'Till #01', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '2 hours'
        ) RETURNING invoice_id INTO v_inv1;
        INSERT INTO public.showroom_invoice_items (invoice_id, product_id, quantity, unit_price, sku_code_snapshot, item_name_snapshot)
        VALUES (v_inv1, v_p1, 1, v_price1, v_sku1, v_name1);
        INSERT INTO public.cash_counter_transactions (invoice_id, till_number, transaction_type, payment_mode, amount, cash_received, change_due, reference_code, recorded_by_name, created_at)
        VALUES (v_inv1, 'Till #01', 'CASH_SALE', 'CASH', v_price1, v_cash_received1, v_cash_received1 - v_price1, 'CASH-TILL01-0481', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '2 hours');
        v_disc2 := ROUND(v_price2 * 0.05, 2);
        v_tot2 := v_price2 - v_disc2;
        INSERT INTO public.showroom_invoices (
            invoice_number, customer_id, subtotal_amount, discount_code, discount_percent, discount_amount,
            total_amount, payment_mode, cash_received, change_due, payment_reference,
            invoice_status, is_custom_order_deposit, till_number, billed_by_name, invoice_date
        ) VALUES (
            'INV-2026-0482', v_c2, v_price2, 'LOYAL5', 5.00, v_disc2,
            v_tot2, 'CARD', 0.00, 0.00, 'VISA-4821',
            'PAID', FALSE, 'Till #01', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '75 minutes'
        ) RETURNING invoice_id INTO v_inv2;
        INSERT INTO public.showroom_invoice_items (invoice_id, product_id, quantity, unit_price, sku_code_snapshot, item_name_snapshot)
        VALUES (v_inv2, v_p2, 1, v_price2, v_sku2, v_name2);
        INSERT INTO public.cash_counter_transactions (invoice_id, till_number, transaction_type, payment_mode, amount, cash_received, change_due, reference_code, recorded_by_name, created_at)
        VALUES (v_inv2, 'Till #01', 'CARD_SALE', 'CARD', v_tot2, 0.00, 0.00, 'VISA-4821', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '75 minutes');
        INSERT INTO public.showroom_invoices (
            invoice_number, customer_id, subtotal_amount, discount_code, discount_percent, discount_amount,
            total_amount, payment_mode, cash_received, change_due, payment_reference,
            invoice_status, is_custom_order_deposit, till_number, billed_by_name, invoice_date
        ) VALUES (
            'INV-2026-0483', v_c3, v_price3, NULL, 0.00, 0.00,
            v_price3, 'BANK_TRANSFER', 0.00, 0.00, 'BOC-SLIP-99214',
            'PAID', FALSE, 'Till #01', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '25 minutes'
        ) RETURNING invoice_id INTO v_inv3;
        INSERT INTO public.showroom_invoice_items (invoice_id, product_id, quantity, unit_price, sku_code_snapshot, item_name_snapshot)
        VALUES (v_inv3, v_p3, 1, v_price3, v_sku3, v_name3);
        INSERT INTO public.cash_counter_transactions (invoice_id, till_number, transaction_type, payment_mode, amount, cash_received, change_due, reference_code, recorded_by_name, created_at)
        VALUES (v_inv3, 'Till #01', 'BANK_TRANSFER_SALE', 'BANK_TRANSFER', v_price3, 0.00, 0.00, 'BOC-SLIP-99214', 'Yohan Methusael E J', CURRENT_TIMESTAMP - INTERVAL '25 minutes');
    END IF;
END $$;

CREATE OR REPLACE TRIGGER trg_showroom_invoices_audit
AFTER INSERT ON public.showroom_invoices
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_pos_till_sessions_audit
AFTER UPDATE ON public.pos_till_sessions
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_worker_advances_audit
AFTER INSERT OR UPDATE OF is_settled ON public.worker_advances
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_monthly_payroll_settlements_audit
AFTER INSERT ON public.monthly_payroll_settlements
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

CREATE TABLE IF NOT EXISTS public.suppliers (
    supplier_id SERIAL PRIMARY KEY,
    supplier_code VARCHAR(20) UNIQUE NOT NULL,
    company_name VARCHAR(120) NOT NULL,
    contact_person VARCHAR(100) NOT NULL DEFAULT '',
    phone VARCHAR(30) NOT NULL DEFAULT '',
    email VARCHAR(100) NOT NULL DEFAULT '',
    address VARCHAR(200) NOT NULL DEFAULT '',
    primary_category VARCHAR(50) NOT NULL DEFAULT 'Timber',
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    rating NUMERIC(3,2) NOT NULL DEFAULT 4.50,
    created_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS public.raw_material_receipts (
    receipt_id SERIAL PRIMARY KEY,
    grn_number VARCHAR(30) UNIQUE NOT NULL,
    material_id INT NOT NULL REFERENCES public.raw_materials(material_id) ON DELETE RESTRICT,
    supplier_id INT REFERENCES public.suppliers(supplier_id) ON DELETE SET NULL,
    quantity_received NUMERIC(12,2) NOT NULL CHECK (quantity_received > 0),
    unit_cost NUMERIC(12,2) NOT NULL CHECK (unit_cost >= 0),
    moisture_pct NUMERIC(5,2) NOT NULL DEFAULT 12.00,
    received_by VARCHAR(100) NOT NULL DEFAULT 'Workshop Foreman',
    notes TEXT DEFAULT '',
    received_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS public.raw_material_consumptions (
    consumption_id SERIAL PRIMARY KEY,
    job_reference VARCHAR(50) NOT NULL DEFAULT 'JOB-WORKSHOP-GEN',
    production_job_id INT REFERENCES public.production_jobs(job_id) ON DELETE SET NULL,
    material_id INT NOT NULL REFERENCES public.raw_materials(material_id) ON DELETE RESTRICT,
    quantity_issued NUMERIC(12,2) NOT NULL CHECK (quantity_issued > 0),
    unit_cost_at_time NUMERIC(12,2) NOT NULL DEFAULT 0.00 CHECK (unit_cost_at_time >= 0),
    artisan_name VARCHAR(100) NOT NULL DEFAULT 'Senior Artisan',
    notes TEXT DEFAULT '',
    issued_at TIMESTAMP WITH TIME ZONE NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE OR REPLACE TRIGGER trg_raw_material_receipts_audit
AFTER INSERT ON public.raw_material_receipts
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_raw_material_consumptions_audit
AFTER INSERT ON public.raw_material_consumptions
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_showroom_manual_movement_audit
AFTER INSERT ON public.showroom_stock_movements
FOR EACH ROW WHEN (current_setting('app.audit_inventory_source', true) = 'MANUAL')
EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_showroom_retail_price_audit
AFTER UPDATE OF retail_price ON public.finished_furniture
FOR EACH ROW WHEN (OLD.retail_price IS DISTINCT FROM NEW.retail_price)
EXECUTE FUNCTION public.fn_audit_changes();

CREATE OR REPLACE TRIGGER trg_workshop_job_created_audit
AFTER INSERT ON public.production_jobs
FOR EACH ROW EXECUTE FUNCTION public.fn_audit_changes();

-- ============================================================================
-- Workshop Finishing & Delivery (Member 4 — synced from migration 027)
-- ============================================================================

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

    IF p_status = 'FAILED' AND v_current_stage = 'QUALITY_INSPECTION' THEN
        IF p_target_stage NOT IN ('CUSHIONING_UPHOLSTERY', 'SANDING_SPRAY_POLISHING') THEN
            RAISE EXCEPTION 'QC failure rework must route back to CUSHIONING_UPHOLSTERY or SANDING_SPRAY_POLISHING.';
        END IF;
    ELSIF p_target_stage = v_current_stage THEN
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

    INSERT INTO public.finishing_stage_history (
        job_id, stage, assigned_worker_id, status, qc_passed, notes, logged_by
    ) VALUES (
        p_job_id, p_target_stage, p_worker_id, p_status, p_qc_passed, p_notes, v_actor_id
    );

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

    UPDATE public.production_jobs
    SET current_stage = p_target_stage,
        is_completed = CASE WHEN p_target_stage = 'DELIVERY' THEN TRUE ELSE is_completed END,
        updated_at = CURRENT_TIMESTAMP
    WHERE job_id = p_job_id;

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
