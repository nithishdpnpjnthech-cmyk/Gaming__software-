CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261202120000_InitialPostgreSqlSchema') THEN
    -- Gaming Cafe Management System - Database Schema
    -- Strict 17-Table ERD Implementation for PostgreSQL

    CREATE EXTENSION IF NOT EXISTS pgcrypto;

    -- 1. Roles
    CREATE TABLE IF NOT EXISTS roles (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        code varchar(50) NOT NULL UNIQUE,
        name varchar(100) NOT NULL,
        is_system_role boolean NOT NULL DEFAULT false,
        created_at timestamptz NOT NULL DEFAULT now()
    );

    -- 2. Permissions
    CREATE TABLE IF NOT EXISTS permissions (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        code varchar(100) NOT NULL UNIQUE,
        module varchar(50) NOT NULL,
        action varchar(50) NOT NULL,
        description text,
        UNIQUE(module, action)
    );

    -- 3. Users
    CREATE TABLE IF NOT EXISTS users (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        username varchar(100) NOT NULL UNIQUE,
        email varchar(255) UNIQUE,
        password_hash text NOT NULL,
        is_active boolean NOT NULL DEFAULT true,
        created_at timestamptz NOT NULL DEFAULT now(),
        updated_at timestamptz NOT NULL DEFAULT now()
    );

    -- 4. User Roles
    CREATE TABLE IF NOT EXISTS user_roles (
        user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
        role_id uuid NOT NULL REFERENCES roles(id) ON DELETE RESTRICT,
        assigned_at timestamptz NOT NULL DEFAULT now(),
        PRIMARY KEY(user_id, role_id)
    );

    -- 5. Role Permissions
    CREATE TABLE IF NOT EXISTS role_permissions (
        role_id uuid NOT NULL REFERENCES roles(id) ON DELETE CASCADE,
        permission_id uuid NOT NULL REFERENCES permissions(id) ON DELETE CASCADE,
        PRIMARY KEY(role_id, permission_id)
    );

    -- 6. Audit Logs
    CREATE TABLE IF NOT EXISTS audit_logs (
        id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        user_id uuid REFERENCES users(id) ON DELETE SET NULL,
        action varchar(100) NOT NULL,
        target_type varchar(50),
        target_id uuid,
        details jsonb,
        occurred_at timestamptz NOT NULL DEFAULT now()
    );

    -- 7. System Settings
    CREATE TABLE IF NOT EXISTS system_settings (
        setting_key varchar(100) PRIMARY KEY,
        setting_value jsonb NOT NULL,
        updated_by uuid REFERENCES users(id) ON DELETE SET NULL,
        updated_at timestamptz NOT NULL DEFAULT now()
    );

    -- 8. Devices
    CREATE TABLE IF NOT EXISTS devices (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        device_code varchar(50) NOT NULL UNIQUE,
        display_name varchar(100) NOT NULL,
        hostname varchar(255),
        hardware_fingerprint_hash varchar(128),
        agent_version varchar(30),
        registration_status varchar(20) NOT NULL DEFAULT 'PENDING' CHECK (registration_status IN ('PENDING','APPROVED','REJECTED','REVOKED')),
        approved_by uuid REFERENCES users(id) ON DELETE SET NULL,
        approved_at timestamptz,
        created_at timestamptz NOT NULL DEFAULT now(),
        updated_at timestamptz NOT NULL DEFAULT now()
    );

    -- 9. Device Credentials
    CREATE TABLE IF NOT EXISTS device_credentials (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
        certificate_thumbprint varchar(128) NOT NULL UNIQUE,
        certificate_serial_number varchar(128),
        certificate_subject text,
        credential_status varchar(20) NOT NULL DEFAULT 'PENDING' CHECK (credential_status IN ('PENDING','ACTIVE','REVOKED','EXPIRED')),
        issued_at timestamptz,
        expires_at timestamptz,
        revoked_at timestamptz,
        created_at timestamptz NOT NULL DEFAULT now()
    );

    -- 10. Device Status
    CREATE TABLE IF NOT EXISTS device_status (
        device_id uuid PRIMARY KEY REFERENCES devices(id) ON DELETE CASCADE,
        maintenance_expires_at_utc timestamptz,
        last_seen_at timestamptz,
        last_ip_address inet,
        reported_power_state varchar(20) CHECK (reported_power_state IN ('ON','SLEEP','HIBERNATE','SHUTDOWN','UNKNOWN')),
        last_status_change_at timestamptz,
        updated_at timestamptz NOT NULL DEFAULT now()
    );

    CREATE TABLE IF NOT EXISTS maintenance_audit_events (
        device_id uuid NOT NULL,
        event_id uuid NOT NULL,
        event_type varchar(32) NOT NULL,
        occurred_at timestamptz NOT NULL,
        payload jsonb NOT NULL,
        PRIMARY KEY (device_id, event_id)
    );

    -- 11. Device Network Interfaces
    CREATE TABLE IF NOT EXISTS device_network_interfaces (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
        interface_name varchar(100),
        mac_address macaddr NOT NULL,
        ip_address inet,
        subnet_cidr cidr,
        is_primary boolean NOT NULL DEFAULT false,
        wol_enabled boolean NOT NULL DEFAULT false,
        wol_supported boolean,
        last_reported_at timestamptz,
        UNIQUE(device_id, mac_address)
    );

    CREATE UNIQUE INDEX IF NOT EXISTS uq_device_primary_interface ON device_network_interfaces(device_id) WHERE is_primary;

    -- 12. Device Heartbeats
    CREATE TABLE IF NOT EXISTS device_heartbeats (
        id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
        received_at timestamptz NOT NULL DEFAULT now(),
        agent_version varchar(30),
        source_ip inet
    );

    -- 13. Device Connection Logs
    CREATE TABLE IF NOT EXISTS device_connection_logs (
        id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
        event_type varchar(30) NOT NULL CHECK (event_type IN ('CONNECTED','DISCONNECTED','TIMEOUT','RECONNECTED')),
        event_time timestamptz NOT NULL DEFAULT now(),
        details text
    );

    -- 14. Agent Logs
    CREATE TABLE IF NOT EXISTS agent_logs (
        id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        event_id uuid NOT NULL UNIQUE,
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
        log_level varchar(20) NOT NULL CHECK (log_level IN ('Verbose','Debug','Information','Warning','Error','Fatal')),
        event_type varchar(50) NOT NULL,
        message text NOT NULL,
        exception_details text,
        correlation_id uuid,
        occurred_at timestamptz NOT NULL,
        received_at timestamptz NOT NULL DEFAULT now()
    );

    -- 15. Device Commands
    CREATE TABLE IF NOT EXISTS device_commands (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
        requested_by uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        command_type varchar(30) NOT NULL CHECK (command_type IN ('WAKE','SHUTDOWN','RESTART','SLEEP','HIBERNATE','LOCK','GET_STATUS')),
        command_status varchar(30) NOT NULL DEFAULT 'PENDING' CHECK (command_status IN ('PENDING','DISPATCHED','ACKNOWLEDGED','SUCCEEDED','FAILED','EXPIRED','CANCELLED')),
        reason text,
        requested_at timestamptz NOT NULL DEFAULT now(),
        expires_at timestamptz NOT NULL,
        dispatched_at timestamptz,
        completed_at timestamptz,
        error_message text,
        CHECK (expires_at > requested_at)
    );

    -- 16. Device Command Logs
    CREATE TABLE IF NOT EXISTS device_command_logs (
        id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        command_id uuid NOT NULL REFERENCES device_commands(id) ON DELETE CASCADE,
        event_type varchar(30) NOT NULL CHECK (event_type IN ('CREATED','DISPATCHED','ACKNOWLEDGED','EXECUTING','SUCCEEDED','FAILED','EXPIRED','CANCELLED')),
        details text,
        event_time timestamptz NOT NULL DEFAULT now()
    );

    -- 17. Security Events
    CREATE TABLE IF NOT EXISTS security_events (
        id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        device_id uuid REFERENCES devices(id) ON DELETE SET NULL,
        event_type varchar(60) NOT NULL,
        outcome varchar(20) NOT NULL CHECK (outcome IN ('SUCCESS','FAILURE','DENIED')),
        details text,
        occurred_at timestamptz NOT NULL DEFAULT now()
    );

    -- Indexes
    CREATE INDEX IF NOT EXISTS idx_device_heartbeats_device_time ON device_heartbeats(device_id, received_at DESC);
    CREATE INDEX IF NOT EXISTS idx_device_connections_device_time ON device_connection_logs(device_id, event_time DESC);
    CREATE INDEX IF NOT EXISTS idx_device_commands_device_status ON device_commands(device_id, command_status, requested_at DESC);
    CREATE INDEX IF NOT EXISTS idx_device_command_logs_command_time ON device_command_logs(command_id, event_time DESC);
    CREATE INDEX IF NOT EXISTS idx_agent_logs_device_time ON agent_logs(device_id, occurred_at DESC);
    CREATE INDEX IF NOT EXISTS idx_security_events_device_time ON security_events(device_id, occurred_at DESC);
    CREATE INDEX IF NOT EXISTS idx_audit_logs_user_time ON audit_logs(user_id, occurred_at DESC);
    CREATE INDEX IF NOT EXISTS idx_device_credentials_device ON device_credentials(device_id);
    CREATE INDEX IF NOT EXISTS idx_user_roles_role ON user_roles(role_id);
    CREATE INDEX IF NOT EXISTS idx_role_permissions_permission ON role_permissions(permission_id);

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261202120000_InitialPostgreSqlSchema') THEN
    -- Credential-free base roles and permissions. Does not create a user.

    INSERT INTO roles (id, code, name, is_system_role) VALUES
     ('00000000-0000-0000-0000-000000000001','SUPER_ADMIN','Super Administrator',true),
     ('00000000-0000-0000-0000-000000000002','ADMIN','Administrator',true),
     ('00000000-0000-0000-0000-000000000003','STAFF','Staff Member',true)
    ON CONFLICT (code) DO NOTHING;

    INSERT INTO permissions (id, code, module, action, description)
    SELECT gen_random_uuid(), code, module, action, description FROM (VALUES
     ('users:read','Users','read','View users'), ('users:write','Users','write','Manage users'),
     ('users:delete','Users','delete','Deactivate users'), ('roles:read','Roles','read','View roles'),
     ('roles:write','Roles','write','Manage roles'), ('devices:read','Devices','read','View devices'),
     ('devices:approve','Devices','approve','Approve devices'), ('devices:reject','Devices','reject','Reject devices'),
     ('devices:revoke','Devices','revoke','Revoke devices'), ('commands:dispatch','Commands','dispatch','Dispatch commands'),
     ('commands:read','Commands','read','View commands'), ('logs:read','Logs','read','View logs'),
     ('settings:read','Settings','read','View settings'), ('settings:write','Settings','write','Manage settings'),
     ('dashboard:read','Dashboard','read','View dashboard')
    ) AS p(code,module,action,description) ON CONFLICT (code) DO NOTHING;

    INSERT INTO role_permissions (role_id, permission_id)
    SELECT r.id, p.id FROM roles r CROSS JOIN permissions p
    WHERE r.code = 'SUPER_ADMIN' OR (r.code = 'ADMIN' AND p.code NOT IN ('settings:write','users:delete'))
       OR (r.code = 'STAFF' AND p.action = 'read')
    ON CONFLICT (role_id, permission_id) DO NOTHING;

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261202120000_InitialPostgreSqlSchema') THEN
    -- ============================================================================
    -- Gaming Cafe Management System (GCMS)
    -- Phase 21: Production Business Module - Gaming Session Management Schema
    -- Migration: 04_business_session_schema.sql
    -- ============================================================================
    -- 1. Preserves original 17 infrastructure tables in 01_schema.sql 100% unchanged.
    -- 2. Strictly adheres to Master Document v1.1 Sections 9, 21, 23 & 24.
    -- 3. Features separate tables for Invoices (session_invoices) and Payments (session_payments).
    -- 4. Provides backwards-compatible session_transactions view.
    -- 5. Includes database-level immutability triggers for financial payments.
    -- 6. Enforces composite foreign keys, idempotency keys, and partial unique indexes.
    -- ============================================================================

    CREATE EXTENSION IF NOT EXISTS pgcrypto;

    -- ----------------------------------------------------------------------------
    -- 1. Customers Table (Master Document Section 9.2 & 23.1)
    -- ----------------------------------------------------------------------------
    CREATE TABLE IF NOT EXISTS customers (
        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
        customer_code VARCHAR(50) NOT NULL UNIQUE,
        name VARCHAR(100) NOT NULL,
        phone VARCHAR(20),
        email VARCHAR(100),
        is_active BOOLEAN NOT NULL DEFAULT true,
        notes TEXT,
        created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
    );

    CREATE INDEX IF NOT EXISTS idx_customers_phone ON customers(phone);
    CREATE INDEX IF NOT EXISTS idx_customers_code ON customers(customer_code);

    -- ----------------------------------------------------------------------------
    -- 2. Session Rates & Pricing Tiers (Master Document Section 23.2)
    -- ----------------------------------------------------------------------------
    CREATE TABLE IF NOT EXISTS session_rates (
        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
        name VARCHAR(100) NOT NULL,
        description TEXT,
        hourly_rate NUMERIC(10, 2) NOT NULL CHECK (hourly_rate >= 0.00),
        weekend_rate NUMERIC(10, 2) CHECK (weekend_rate IS NULL OR weekend_rate >= 0.00),
        peak_rate NUMERIC(10, 2) CHECK (peak_rate IS NULL OR peak_rate >= 0.00),
        peak_start_hour INT CHECK (peak_start_hour IS NULL OR (peak_start_hour BETWEEN 0 AND 23)),
        peak_end_hour INT CHECK (peak_end_hour IS NULL OR (peak_end_hour BETWEEN 0 AND 23)),
        is_active BOOLEAN NOT NULL DEFAULT true,
        is_default BOOLEAN NOT NULL DEFAULT false,
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        CONSTRAINT chk_peak_hours_validity CHECK (
            (peak_start_hour IS NULL AND peak_end_hour IS NULL AND peak_rate IS NULL) OR
            (peak_start_hour IS NOT NULL AND peak_end_hour IS NOT NULL AND peak_rate IS NOT NULL)
        )
    );

    CREATE UNIQUE INDEX IF NOT EXISTS uq_session_rates_default
    ON session_rates(is_default) WHERE is_default = true;

    CREATE INDEX IF NOT EXISTS idx_session_rates_active
    ON session_rates(is_active);

    -- ----------------------------------------------------------------------------
    -- 3. Prepaid Session Packages (Master Document Section 23.2)
    -- ----------------------------------------------------------------------------
    CREATE TABLE IF NOT EXISTS session_packages (
        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
        name VARCHAR(100) NOT NULL,
        description TEXT,
        duration_minutes INT NOT NULL CHECK (duration_minutes > 0),
        price NUMERIC(10, 2) NOT NULL CHECK (price >= 0.00),
        is_active BOOLEAN NOT NULL DEFAULT true,
        sort_order INT NOT NULL DEFAULT 0,
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
    );

    CREATE INDEX IF NOT EXISTS idx_session_packages_active
    ON session_packages(is_active, sort_order);

    -- ----------------------------------------------------------------------------
    -- 4. Core Gaming Sessions Table (Master Document Section 23 & 24)
    -- ----------------------------------------------------------------------------
    CREATE TABLE IF NOT EXISTS gaming_sessions (
        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
        device_id UUID NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,

        -- Registered Customer or Approved Walk-In Guest Mode (Master Doc Section 23.1)
        customer_id UUID REFERENCES customers(id) ON DELETE SET NULL,
        customer_name VARCHAR(100) NOT NULL,
        customer_phone VARCHAR(20),

        session_status VARCHAR(30) NOT NULL DEFAULT 'CREATED'
            CHECK (session_status IN ('CREATED', 'ACTIVE', 'PAUSED', 'COMPLETED', 'CANCELLED', 'TERMINATED')),
        pricing_type VARCHAR(30) NOT NULL DEFAULT 'HOURLY'
            CHECK (pricing_type IN ('HOURLY', 'PACKAGE', 'CUSTOM')),

        -- Rate tier reference & immutable historical snapshots
        rate_id UUID REFERENCES session_rates(id) ON DELETE SET NULL,
        applied_rate_name VARCHAR(100) NOT NULL,
        applied_hourly_rate NUMERIC(10, 2) NOT NULL CHECK (applied_hourly_rate >= 0.00),

        -- Package reference & immutable historical snapshots
        package_id UUID REFERENCES session_packages(id) ON DELETE SET NULL,
        package_name_snapshot VARCHAR(100),
        package_duration_minutes_snapshot INT CHECK (package_duration_minutes_snapshot IS NULL OR package_duration_minutes_snapshot > 0),
        package_price_snapshot NUMERIC(10, 2) CHECK (package_price_snapshot IS NULL OR package_price_snapshot >= 0.00),

        -- Duration & Time Tracking (Authoritative Server UTC)
        allocated_duration_minutes INT NOT NULL CHECK (allocated_duration_minutes > 0),
        elapsed_seconds INT NOT NULL DEFAULT 0 CHECK (elapsed_seconds >= 0),
        start_time_utc TIMESTAMPTZ,
        end_time_utc TIMESTAMPTZ,
        actual_end_time_utc TIMESTAMPTZ,
        paused_at_utc TIMESTAMPTZ,
        total_paused_seconds INT NOT NULL DEFAULT 0 CHECK (total_paused_seconds >= 0),

        -- Financial & Tax Snapshots
        base_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (base_amount >= 0.00),
        discount_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (discount_amount >= 0.00),
        gst_percentage_snapshot NUMERIC(5, 2) NOT NULL DEFAULT 18.00 CHECK (gst_percentage_snapshot >= 0.00),
        tax_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (tax_amount >= 0.00),
        total_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (total_amount >= 0.00),
        payment_status VARCHAR(30) NOT NULL DEFAULT 'PENDING'
            CHECK (payment_status IN ('PENDING', 'PAID', 'PARTIALLY_PAID', 'REFUNDED')),
        payment_method VARCHAR(30) NOT NULL DEFAULT 'CASH'
            CHECK (payment_method IN ('CASH', 'UPI', 'CARD', 'WALLET', 'SPLIT')),

        created_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
        notes TEXT,
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

        -- Integrity Constraints
        CONSTRAINT uq_gaming_session_device_composite UNIQUE (id, device_id),
        CONSTRAINT chk_discount_not_exceed_base CHECK (discount_amount <= base_amount),
        CONSTRAINT chk_end_after_start CHECK (end_time_utc IS NULL OR start_time_utc IS NULL OR end_time_utc >= start_time_utc),
        CONSTRAINT chk_actual_end_after_start CHECK (actual_end_time_utc IS NULL OR start_time_utc IS NULL OR actual_end_time_utc >= start_time_utc)
    );

    -- Partial Unique Index: Exactly ONE active or paused session can exist on a PC
    CREATE UNIQUE INDEX IF NOT EXISTS uq_single_active_session_per_device
    ON gaming_sessions(device_id)
    WHERE session_status IN ('CREATED', 'ACTIVE', 'PAUSED');

    CREATE INDEX IF NOT EXISTS idx_gaming_sessions_device_status
    ON gaming_sessions(device_id, session_status);

    CREATE INDEX IF NOT EXISTS idx_gaming_sessions_status_end_time
    ON gaming_sessions(session_status, end_time_utc)
    WHERE session_status = 'ACTIVE';

    CREATE INDEX IF NOT EXISTS idx_gaming_sessions_created_at
    ON gaming_sessions(created_at DESC);

    -- ----------------------------------------------------------------------------
    -- 5. Session Extension Requests (Composite Foreign Key Integrity)
    -- ----------------------------------------------------------------------------
    CREATE TABLE IF NOT EXISTS session_extension_requests (
        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
        session_id UUID NOT NULL,
        device_id UUID NOT NULL,
        requested_duration_minutes INT NOT NULL CHECK (requested_duration_minutes > 0),
        calculated_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (calculated_amount >= 0.00),
        request_status VARCHAR(30) NOT NULL DEFAULT 'PENDING'
            CHECK (request_status IN ('PENDING', 'APPROVED', 'REJECTED', 'EXPIRED', 'CANCELLED')),
        admin_notes TEXT,
        reviewed_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
        requested_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        reviewed_at TIMESTAMPTZ,

        -- Composite FK guarantees device_id matches the session station
        CONSTRAINT fk_session_extension_session_device
            FOREIGN KEY (session_id, device_id)
            REFERENCES gaming_sessions(id, device_id)
            ON DELETE RESTRICT,
        CONSTRAINT chk_reviewed_after_requested CHECK (reviewed_at IS NULL OR reviewed_at >= requested_at)
    );

    CREATE UNIQUE INDEX IF NOT EXISTS uq_single_pending_extension_per_session
    ON session_extension_requests(session_id)
    WHERE request_status = 'PENDING';

    CREATE INDEX IF NOT EXISTS idx_session_extensions_status_time
    ON session_extension_requests(request_status, requested_at DESC);

    -- ----------------------------------------------------------------------------
    -- 6. Session Invoices (Master Document Section 9.2, 23.2 & 24)
    -- ----------------------------------------------------------------------------
    CREATE TABLE IF NOT EXISTS session_invoices (
        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
        session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
        invoice_number VARCHAR(100) NOT NULL UNIQUE,
        subtotal NUMERIC(10, 2) NOT NULL CHECK (subtotal >= 0.00),
        discount_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (discount_amount >= 0.00),
        tax_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00 CHECK (tax_amount >= 0.00),
        total_amount NUMERIC(10, 2) NOT NULL CHECK (total_amount >= 0.00),
        currency VARCHAR(10) NOT NULL DEFAULT 'INR',
        invoice_status VARCHAR(50) NOT NULL DEFAULT 'ISSUED'
            CHECK (invoice_status IN ('DRAFT', 'ISSUED', 'PAID', 'PARTIALLY_PAID', 'CANCELLED', 'REFUNDED')),
        created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        updated_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW()
    );

    CREATE INDEX IF NOT EXISTS idx_session_invoices_session ON session_invoices(session_id);
    CREATE INDEX IF NOT EXISTS idx_session_invoices_number ON session_invoices(invoice_number);

    -- ----------------------------------------------------------------------------
    -- 7. Session Payments (Master Document Section 9.2, 23.2 & 24 - Immutable Ledger)
    -- ----------------------------------------------------------------------------
    CREATE TABLE IF NOT EXISTS session_payments (
        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
        invoice_id UUID NOT NULL REFERENCES session_invoices(id) ON DELETE RESTRICT,
        session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
        payment_type VARCHAR(30) NOT NULL DEFAULT 'INITIAL_PAYMENT'
            CHECK (payment_type IN ('INITIAL_PAYMENT', 'EXTENSION_PAYMENT', 'ADJUSTMENT', 'REFUND')),
        amount NUMERIC(10, 2) NOT NULL CHECK (amount <> 0.00),
        currency VARCHAR(10) NOT NULL DEFAULT 'INR',
        payment_method VARCHAR(30) NOT NULL DEFAULT 'CASH'
            CHECK (payment_method IN ('CASH', 'UPI', 'CARD', 'WALLET')),
        payment_reference VARCHAR(100),
        payment_status VARCHAR(30) NOT NULL DEFAULT 'PAID'
            CHECK (payment_status IN ('PENDING', 'PAID', 'FAILED', 'REFUNDED')),
        idempotency_key VARCHAR(128) NOT NULL UNIQUE,
        recorded_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
        paid_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),

        -- Sign convention constraint: Refunds MUST have negative amount
        CONSTRAINT chk_payment_sign CHECK (
            (payment_type IN ('INITIAL_PAYMENT', 'EXTENSION_PAYMENT') AND amount > 0.00) OR
            (payment_type = 'REFUND' AND amount < 0.00) OR
            (payment_type = 'ADJUSTMENT')
        )
    );

    CREATE INDEX IF NOT EXISTS idx_session_payments_invoice ON session_payments(invoice_id);
    CREATE INDEX IF NOT EXISTS idx_session_payments_session ON session_payments(session_id, created_at DESC);
    CREATE INDEX IF NOT EXISTS idx_session_payments_idempotency ON session_payments(idempotency_key);

    -- Trigger: Database-level immutability protection for session_payments
    CREATE OR REPLACE FUNCTION fn_protect_session_payments_immutability()
    RETURNS TRIGGER AS $$
    BEGIN
        IF TG_OP = 'DELETE' THEN
            RAISE EXCEPTION 'Financial Ledger Violation: Deleting payment records from session_payments is strictly prohibited.';
        ELSIF TG_OP = 'UPDATE' THEN
            -- Allow state change ONLY from PENDING to PAID or FAILED (e.g. UPI webhook callback)
            IF OLD.payment_status = 'PENDING' AND NEW.payment_status IN ('PAID', 'FAILED') THEN
                RETURN NEW;
            ELSE
                RAISE EXCEPTION 'Financial Ledger Violation: Completed payment transactions in status % cannot be modified. Insert an ADJUSTMENT or REFUND ledger entry instead.', OLD.payment_status;
            END IF;
        END IF;
        RETURN NEW;
    END;
    $$ LANGUAGE plpgsql;

    DROP TRIGGER IF EXISTS trg_session_payments_immutability ON session_payments;
    CREATE TRIGGER trg_session_payments_immutability
    BEFORE UPDATE OR DELETE ON session_payments
    FOR EACH ROW EXECUTE FUNCTION fn_protect_session_payments_immutability();

    -- ----------------------------------------------------------------------------
    -- 8. Backwards-Compatible session_transactions View
    -- ----------------------------------------------------------------------------
    -- Allows existing queries and reports expecting session_transactions to function seamlessly
    CREATE OR REPLACE VIEW session_transactions AS
    SELECT
        id,
        session_id,
        payment_type AS transaction_type,
        amount,
        currency,
        payment_status,
        payment_method,
        payment_reference AS reference_id,
        idempotency_key,
        recorded_by_user_id AS processed_by_user_id,
        NULL::text AS notes,
        created_at
    FROM session_payments;

    -- ----------------------------------------------------------------------------
    -- 9. Session Events Table (Lifecycle Event Sourcing)
    -- ----------------------------------------------------------------------------
    CREATE TABLE IF NOT EXISTS session_events (
        id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
        session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
        device_id UUID NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
        event_type VARCHAR(50) NOT NULL CHECK (event_type IN (
            'SESSION_CREATED',
            'SESSION_PAID',
            'SESSION_STARTED',
            'SESSION_PAUSED',
            'SESSION_RESUMED',
            'EXTENSION_REQUESTED',
            'EXTENSION_APPROVED',
            'EXTENSION_REJECTED',
            'WARNING_15MIN_ISSUED',
            'WARNING_5MIN_ISSUED',
            'SESSION_EXPIRED',
            'SESSION_TERMINATED',
            'SESSION_CANCELLED',
            'CLIENT_DISCONNECTED',
            'CLIENT_RECONNECTED',
            'STATION_LOCKED',
            'STATION_UNLOCKED'
        )),
        elapsed_seconds_at_event INT NOT NULL DEFAULT 0 CHECK (elapsed_seconds_at_event >= 0),
        remaining_seconds_at_event INT NOT NULL DEFAULT 0 CHECK (remaining_seconds_at_event >= 0),
        triggered_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
        actor_type VARCHAR(20) NOT NULL DEFAULT 'SYSTEM' CHECK (actor_type IN ('ADMIN', 'CUSTOMER', 'AGENT', 'SYSTEM')),
        event_data JSONB,
        occurred_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
    );

    CREATE INDEX IF NOT EXISTS idx_session_events_session_timeline
    ON session_events(session_id, occurred_at ASC);

    CREATE INDEX IF NOT EXISTS idx_session_events_device_time
    ON session_events(device_id, occurred_at DESC);

    -- ----------------------------------------------------------------------------
    -- 10. Seed Default Rates and Packages
    -- ----------------------------------------------------------------------------
    INSERT INTO session_rates (id, name, description, hourly_rate, weekend_rate, peak_rate, peak_start_hour, peak_end_hour, is_active, is_default)
    VALUES
        ('11111111-1111-1111-1111-111111111111', 'Standard Gaming', 'Standard PC gaming rate tier with peak evening surcharge', 60.00, 80.00, 90.00, 18, 23, true, true),
        ('11111111-1111-1111-1111-222222222222', 'VIP Simulator Lounge', 'Premium racing simulator and VR gaming station tier', 120.00, 150.00, 180.00, 18, 23, true, false)
    ON CONFLICT (id) DO NOTHING;

    INSERT INTO session_packages (id, name, description, duration_minutes, price, is_active, sort_order)
    VALUES
        ('22222222-2222-2222-2222-111111111111', '1 Hour Quick Play', 'Standard 60 minutes casual gaming session', 60, 60.00, true, 1),
        ('22222222-2222-2222-2222-222222222222', '2 Hours Gamer Pass', '120 minutes with 10% promotional pass discount', 120, 110.00, true, 2),
        ('22222222-2222-2222-2222-333333333333', '3 Hours Pro Pass', '180 minutes competitive gaming marathon pass', 180, 150.00, true, 3),
        ('22222222-2222-2222-2222-444444444444', '5 Hours Night Out', '300 minutes all-nighter endurance package', 300, 220.00, true, 4)
    ON CONFLICT (id) DO NOTHING;

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261202120000_InitialPostgreSqlSchema') THEN
    -- Non-destructive patch to allow UNLOCK and session lifecycle command types in device_commands
    -- Preserves 01_schema.sql untouched while aligning DB constraint with SystemConstants.CommandTypes.

    ALTER TABLE device_commands DROP CONSTRAINT IF EXISTS device_commands_command_type_check;
    ALTER TABLE device_commands ADD CONSTRAINT device_commands_command_type_check
        CHECK (command_type IN (
            'WAKE', 'SHUTDOWN', 'RESTART', 'SLEEP', 'HIBERNATE',
            'LOCK', 'UNLOCK', 'GET_STATUS',
            'START_SESSION', 'PAUSE_SESSION', 'RESUME_SESSION', 'END_SESSION', 'UPDATE_SESSION_TIMER'
        ));

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261202120000_InitialPostgreSqlSchema') THEN
    -- Non-destructive: preserve existing snapshots and require an explicit rate on new sessions.
    ALTER TABLE gaming_sessions ALTER COLUMN gst_percentage_snapshot DROP DEFAULT;

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261202120000_InitialPostgreSqlSchema') THEN
    -- Additive migration: existing invoices remain unchanged and have an unknown rate snapshot.
    ALTER TABLE session_invoices ADD COLUMN IF NOT EXISTS tax_percentage_snapshot NUMERIC(5, 2)
        CHECK (tax_percentage_snapshot IS NULL OR tax_percentage_snapshot BETWEEN 0 AND 100);

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261202120000_InitialPostgreSqlSchema') THEN
    -- Phase 1 & Phase 2 Additive Migration: Durable Notification Outbox + Device Maintenance & Kiosk State
    -- Safe and idempotent; preserves all existing 17 infrastructure tables and data.

    CREATE TABLE IF NOT EXISTS notification_outbox (
        id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
        event_type VARCHAR(100) NOT NULL,
        target_group VARCHAR(100) NOT NULL,
        method_name VARCHAR(100) NOT NULL,
        payload_json JSONB NOT NULL,
        status VARCHAR(20) NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING', 'DELIVERED', 'FAILED')),
        attempt_count INTEGER NOT NULL DEFAULT 0,
        max_attempts INTEGER NOT NULL DEFAULT 5,
        next_attempt_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        last_error TEXT,
        created_at_utc TIMESTAMPTZ NOT NULL DEFAULT NOW(),
        delivered_at_utc TIMESTAMPTZ
    );

    CREATE INDEX IF NOT EXISTS idx_notification_outbox_pending
        ON notification_outbox(status, next_attempt_at_utc)
        WHERE status = 'PENDING';

    ALTER TABLE devices
        ADD COLUMN IF NOT EXISTS is_maintenance BOOLEAN NOT NULL DEFAULT false,
        ADD COLUMN IF NOT EXISTS maintenance_reason TEXT,
        ADD COLUMN IF NOT EXISTS desired_kiosk_state VARCHAR(20) NOT NULL DEFAULT 'LOCKED',
        ADD COLUMN IF NOT EXISTS observed_kiosk_state VARCHAR(20) NOT NULL DEFAULT 'UNKNOWN',
        ADD COLUMN IF NOT EXISTS kiosk_state_updated_at_utc TIMESTAMPTZ;

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261202120000_InitialPostgreSqlSchema') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261202120000_InitialPostgreSqlSchema', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203120000_BranchFoundation') THEN
    DO $gcms_stage$
    BEGIN
        IF to_regclass(format('%I.branches', current_schema())) IS NULL THEN
            EXECUTE $gcms_script$
            -- Stage 1 only. Run after the business session schema.

    SET LOCAL lock_timeout = '5s';

    CREATE TABLE branches (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        code varchar(32) NOT NULL UNIQUE CHECK (code <> '' AND code = upper(btrim(code))),
        name varchar(100) NOT NULL CHECK (btrim(name) <> ''),
        time_zone varchar(64) NOT NULL CHECK (btrim(time_zone) <> ''),
        tax_percent numeric(5, 2) NOT NULL CHECK (tax_percent BETWEEN 0 AND 100),
        tax_inclusive boolean NOT NULL,
        is_active boolean NOT NULL DEFAULT true,
        created_at timestamptz NOT NULL DEFAULT now(),
        updated_at timestamptz NOT NULL DEFAULT now()
    );

    INSERT INTO branches (id, code, name, time_zone, tax_percent, tax_inclusive)
    VALUES ('8d96b9bb-59c0-4ec9-8516-8fd899b79f31', 'DEFAULT', 'Default', 'Asia/Kolkata', 18.00, true);

    -- PostgreSQL supplies the constant default to existing rows and to legacy inserts.
    ALTER TABLE devices
        ADD COLUMN branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX idx_devices_branch ON devices(branch_id);

    ALTER TABLE customers
        ADD COLUMN branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX idx_customers_branch ON customers(branch_id);

    ALTER TABLE gaming_sessions
        ADD COLUMN branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX idx_gaming_sessions_branch ON gaming_sessions(branch_id);

    ALTER TABLE session_rates
        ADD COLUMN branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX idx_session_rates_branch ON session_rates(branch_id);

    ALTER TABLE session_packages
        ADD COLUMN branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX idx_session_packages_branch ON session_packages(branch_id);

            $gcms_script$;
        ELSIF NOT ((SELECT count(*) FROM information_schema.columns
     WHERE table_schema = current_schema() AND column_name = 'branch_id' AND is_nullable = 'NO'
       AND table_name IN ('devices','customers','gaming_sessions','session_rates','session_packages')) = 5
    AND EXISTS (SELECT 1 FROM branches WHERE id = '8d96b9bb-59c0-4ec9-8516-8fd899b79f31')
    AND (SELECT count(*) FROM pg_indexes WHERE schemaname = current_schema()
         AND indexname IN ('idx_devices_branch','idx_customers_branch','idx_gaming_sessions_branch',
                           'idx_session_rates_branch','idx_session_packages_branch')) = 5
    AND NOT EXISTS (
        SELECT 1 FROM unnest(ARRAY['devices','customers','gaming_sessions','session_rates','session_packages']) AS t(name)
        WHERE NOT EXISTS (
            SELECT 1 FROM pg_constraint
            WHERE contype = 'f' AND convalidated AND confrelid = 'branches'::regclass
              AND conrelid = to_regclass(format('%I.%I', current_schema(), t.name))
              AND conkey = ARRAY[(SELECT attnum FROM pg_attribute
                                  WHERE attrelid = conrelid AND attname = 'branch_id')]
        )
    )) THEN
            RAISE EXCEPTION 'Incomplete existing schema for 06_branch_foundation.sql. Reconcile it before running migrations.';
        END IF;
    END
    $gcms_stage$;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203120000_BranchFoundation') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261203120000_BranchFoundation', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203121000_StationFoundation') THEN
    DO $gcms_stage$
    BEGIN
        IF to_regclass(format('%I.stations', current_schema())) IS NULL THEN
            EXECUTE $gcms_script$

    SET LOCAL lock_timeout = '5s';
    LOCK TABLE devices, gaming_sessions IN SHARE ROW EXCLUSIVE MODE;

    ALTER TABLE devices ADD CONSTRAINT uq_devices_id_branch UNIQUE (id, branch_id);

    CREATE TABLE stations (
        id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
        branch_id uuid NOT NULL REFERENCES branches(id) ON DELETE RESTRICT,
        code varchar(83) NOT NULL CHECK (code ~ '^[A-Z0-9-]+(~[0-9a-f]{32})?$'),
        display_name varchar(100) NOT NULL CHECK (btrim(display_name) <> ''),
        station_type varchar(32) NOT NULL CHECK (station_type IN ('PC_STANDARD', 'PC_HIGH_END', 'PS5', 'XBOX', 'VIP')),
        needs_type_review boolean NOT NULL DEFAULT true,
        is_active boolean NOT NULL DEFAULT true,
        device_id uuid,
        created_at timestamptz NOT NULL DEFAULT now(),
        updated_at timestamptz NOT NULL DEFAULT now(),
        CONSTRAINT uq_stations_branch_code UNIQUE (branch_id, code),
        CONSTRAINT uq_stations_id_branch UNIQUE (id, branch_id),
        CONSTRAINT fk_stations_device_branch FOREIGN KEY (device_id, branch_id)
            REFERENCES devices(id, branch_id) ON DELETE RESTRICT
    );
    CREATE UNIQUE INDEX uq_stations_device ON stations(device_id) WHERE device_id IS NOT NULL;

    -- Keep this projection in sync with maintenance/stations_preflight.sql.
    WITH device_inventory AS (
        SELECT d.id AS device_id, d.device_code, d.branch_id, d.registration_status,
               btrim(regexp_replace(upper(btrim(d.device_code)), '[^A-Z0-9]+', '-', 'g'), '-') AS normalized_code,
               EXISTS (SELECT 1 FROM gaming_sessions AS s WHERE s.device_id = d.id) AS has_history
        FROM devices AS d
    ), candidates AS (
        SELECT *, count(*) OVER (PARTITION BY branch_id, normalized_code) AS code_count
        FROM device_inventory
        WHERE branch_id IS NOT NULL AND (registration_status = 'APPROVED' OR has_history)
    ), named AS (
        SELECT *, CASE
            WHEN normalized_code = '' OR code_count > 1
            THEN coalesce(nullif(normalized_code, ''), 'STATION') || '~' || replace(device_id::text, '-', '')
            ELSE normalized_code
        END AS station_code
        FROM candidates
    )
    INSERT INTO stations (id, branch_id, code, display_name, station_type, needs_type_review, is_active, device_id)
    SELECT n.device_id, n.branch_id, n.station_code, coalesce(nullif(btrim(d.display_name), ''), n.station_code),
           'PC_STANDARD', true, n.registration_status = 'APPROVED',
           CASE WHEN n.registration_status = 'APPROVED' THEN n.device_id END
    FROM named AS n JOIN devices AS d ON d.id = n.device_id;

    ALTER TABLE gaming_sessions ADD COLUMN station_id uuid;
    UPDATE gaming_sessions AS s SET station_id = t.id
    FROM stations AS t WHERE t.id = s.device_id AND t.branch_id = s.branch_id;

    DO $$
    BEGIN
        IF EXISTS (SELECT 1 FROM gaming_sessions WHERE station_id IS NULL) THEN
            RAISE EXCEPTION 'Unmapped sessions: run the Stage 2 stations preflight';
        END IF;
    END;
    $$;

    ALTER TABLE gaming_sessions
        ALTER COLUMN station_id SET NOT NULL,
        ADD CONSTRAINT fk_gaming_sessions_station_branch FOREIGN KEY (station_id, branch_id)
            REFERENCES stations(id, branch_id) ON DELETE RESTRICT;
    CREATE INDEX idx_gaming_sessions_station ON gaming_sessions(station_id);
    CREATE UNIQUE INDEX uq_single_active_session_per_station
        ON gaming_sessions(station_id) WHERE session_status IN ('ACTIVE', 'PAUSED');

    -- Serialize link changes and session creation, including legacy device-only inserts.
    CREATE FUNCTION gcms_guard_station_link() RETURNS trigger LANGUAGE plpgsql AS $$
    DECLARE
        prior_device uuid;
        is_revocation boolean;
    BEGIN
        PERFORM pg_advisory_xact_lock(73025, 2);
        IF TG_OP = 'UPDATE' THEN prior_device := OLD.device_id; END IF;
        IF TG_OP = 'UPDATE' AND NEW.device_id IS NOT DISTINCT FROM prior_device THEN RETURN NEW; END IF;

        IF NEW.device_id IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM devices WHERE id = NEW.device_id AND registration_status = 'APPROVED'
        ) THEN
            RAISE EXCEPTION 'Only an approved device can be assigned to a station'
                USING ERRCODE = '23514', CONSTRAINT = 'ck_stations_approved_device';
        END IF;
        is_revocation := NEW.device_id IS NULL AND EXISTS (
            SELECT 1 FROM devices WHERE id = prior_device AND registration_status <> 'APPROVED'
        );
        IF NOT is_revocation AND EXISTS (
            SELECT 1 FROM gaming_sessions
            WHERE session_status IN ('ACTIVE', 'PAUSED')
              AND (station_id = NEW.id OR device_id = prior_device OR device_id = NEW.device_id)
        ) THEN
            RAISE EXCEPTION 'End active or paused sessions before changing the station assignment'
                USING ERRCODE = '23514', CONSTRAINT = 'ck_stations_assignment_idle';
        END IF;
        RETURN NEW;
    END;
    $$;
    CREATE TRIGGER trg_stations_guard_link
        BEFORE INSERT OR UPDATE OF device_id ON stations FOR EACH ROW EXECUTE FUNCTION gcms_guard_station_link();

    CREATE FUNCTION gcms_sync_station_device_approval() RETURNS trigger LANGUAGE plpgsql AS $$
    DECLARE
        normalized_code text;
    BEGIN
        IF TG_OP = 'UPDATE' THEN
            IF OLD.registration_status = NEW.registration_status THEN RETURN NEW; END IF;
            IF OLD.registration_status = 'APPROVED' THEN
                UPDATE stations SET device_id = NULL, updated_at = now() WHERE device_id = NEW.id;
            END IF;
        END IF;

        IF NEW.registration_status = 'APPROVED' THEN
            PERFORM pg_advisory_xact_lock(73025, 2);
            -- Existing stations, including explicitly unlinked ones, keep their operator-managed assignment.
            IF NOT EXISTS (SELECT 1 FROM stations WHERE id = NEW.id OR device_id = NEW.id) THEN
                normalized_code := btrim(regexp_replace(upper(btrim(NEW.device_code)), '[^A-Z0-9]+', '-', 'g'), '-');
                IF normalized_code = '' OR EXISTS (
                    SELECT 1 FROM stations WHERE branch_id = NEW.branch_id AND code = normalized_code
                ) THEN
                    normalized_code := coalesce(nullif(normalized_code, ''), 'STATION') || '~' || replace(NEW.id::text, '-', '');
                END IF;
                INSERT INTO stations (id, branch_id, code, display_name, station_type, device_id)
                VALUES (NEW.id, NEW.branch_id, normalized_code, coalesce(nullif(btrim(NEW.display_name), ''), normalized_code),
                        'PC_STANDARD', NEW.id);
            END IF;
        END IF;
        RETURN NEW;
    END;
    $$;
    CREATE TRIGGER trg_devices_sync_station
        AFTER INSERT OR UPDATE OF registration_status ON devices FOR EACH ROW
        EXECUTE FUNCTION gcms_sync_station_device_approval();

    CREATE FUNCTION gcms_resolve_session_station() RETURNS trigger LANGUAGE plpgsql AS $$
    DECLARE
        linked_station uuid;
    BEGIN
        PERFORM pg_advisory_xact_lock(73025, 2);
        SELECT t.id INTO linked_station
        FROM stations AS t JOIN devices AS d ON d.id = t.device_id
        WHERE t.device_id = NEW.device_id AND t.branch_id = NEW.branch_id AND t.is_active
          AND d.registration_status = 'APPROVED';
        IF linked_station IS NULL OR (NEW.station_id IS NOT NULL AND NEW.station_id <> linked_station) THEN
            RAISE EXCEPTION 'Select an active station with the approved device assigned'
                USING ERRCODE = '23514', CONSTRAINT = 'ck_gaming_sessions_current_station';
        END IF;
        NEW.station_id := linked_station;
        RETURN NEW;
    END;
    $$;
    CREATE TRIGGER trg_gaming_sessions_resolve_station
        BEFORE INSERT ON gaming_sessions FOR EACH ROW EXECUTE FUNCTION gcms_resolve_session_station();

            $gcms_script$;
        ELSIF NOT (EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema()
            AND table_name = 'gaming_sessions' AND column_name = 'station_id' AND is_nullable = 'NO')
    AND EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = 'gaming_sessions'::regclass
                AND conname = 'fk_gaming_sessions_station_branch' AND convalidated)
    AND EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = 'stations'::regclass
                AND conname = 'fk_stations_device_branch' AND convalidated)
    AND EXISTS (SELECT 1 FROM pg_index WHERE indexrelid = to_regclass(format('%I.uq_stations_device', current_schema()))
                AND indisvalid AND indisunique)
    AND EXISTS (SELECT 1 FROM pg_index WHERE indexrelid = to_regclass(format('%I.uq_single_active_session_per_station', current_schema()))
                AND indisvalid AND indisunique)
    AND (SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal AND tgenabled IN ('O','A')
         AND ((tgrelid = 'devices'::regclass AND tgname = 'trg_devices_sync_station')
           OR (tgrelid = 'stations'::regclass AND tgname = 'trg_stations_guard_link')
           OR (tgrelid = 'gaming_sessions'::regclass AND tgname = 'trg_gaming_sessions_resolve_station'))) = 3) THEN
            RAISE EXCEPTION 'Incomplete existing schema for 07_stations.sql. Reconcile it before running migrations.';
        END IF;
    END
    $gcms_stage$;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203121000_StationFoundation') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261203121000_StationFoundation', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203122000_EnrollmentRevision') THEN

    SET LOCAL lock_timeout = '5s';

    ALTER TABLE devices ADD COLUMN enrollment_revision integer NOT NULL DEFAULT 1
        CHECK (enrollment_revision > 0);

    -- Pre-upgrade pending attempts have no reliable revision history. Require explicit
    -- confirmation against the new queue before allowing another review of those rows.
    UPDATE devices SET enrollment_revision = 2
    WHERE registration_status = 'PENDING';

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203122000_EnrollmentRevision') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261203122000_EnrollmentRevision', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203170000_K01LayoutsAndTelemetry') THEN

    ALTER TABLE device_status ADD COLUMN IF NOT EXISTS maintenance_expires_at_utc timestamptz;

    CREATE TABLE IF NOT EXISTS maintenance_audit_events (
        device_id uuid NOT NULL,
        event_id uuid NOT NULL,
        event_type varchar(32) NOT NULL,
        occurred_at timestamptz NOT NULL,
        payload jsonb NOT NULL,
        PRIMARY KEY (device_id, event_id)
    );

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203170000_K01LayoutsAndTelemetry') THEN
    ALTER TABLE devices ADD COLUMN maintenance_until_utc timestamptz;
    ALTER TABLE device_status ADD COLUMN observation_epoch varchar(128);
    CREATE TABLE device_telemetry (
        device_id uuid PRIMARY KEY REFERENCES devices(id) ON DELETE CASCADE,
        received_at_utc timestamptz NOT NULL,
        payload jsonb NOT NULL
    );
    CREATE TABLE pc_layouts (
        id uuid PRIMARY KEY,
        name varchar(100) NOT NULL CHECK (btrim(name) <> ''),
        revision bigint NOT NULL CHECK (revision > 0),
        updated_at_utc timestamptz NOT NULL
    );
    CREATE TABLE pc_stations (
        id uuid PRIMARY KEY,
        layout_id uuid NOT NULL REFERENCES pc_layouts(id) ON DELETE CASCADE,
        name varchar(100) NOT NULL CHECK (btrim(name) <> ''),
        x numeric NOT NULL CHECK (x BETWEEN 0 AND 100000),
        y numeric NOT NULL CHECK (y BETWEEN 0 AND 100000),
        width numeric NOT NULL CHECK (width BETWEEN 0.01 AND 100000),
        height numeric NOT NULL CHECK (height BETWEEN 0.01 AND 100000),
        device_id uuid REFERENCES devices(id) ON DELETE RESTRICT,
        UNIQUE (layout_id, name),
        UNIQUE (device_id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203170000_K01LayoutsAndTelemetry') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261203170000_K01LayoutsAndTelemetry', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203202951_BusinessModulesAndArenaActions') THEN
    CREATE TABLE IF NOT EXISTS cash_drawer_shifts (
        id uuid PRIMARY KEY,
        opened_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        closed_by_user_id uuid REFERENCES users(id) ON DELETE RESTRICT,
        opening_balance numeric(10,2) NOT NULL CHECK (opening_balance >= 0),
        expected_closing_cash numeric(10,2) NOT NULL DEFAULT 0,
        actual_closing_cash numeric(10,2),
        discrepancy numeric(10,2),
        status varchar(20) NOT NULL CHECK (status IN ('OPEN', 'CLOSED')),
        notes varchar(500),
        opened_at_utc timestamptz NOT NULL DEFAULT NOW(),
        closed_at_utc timestamptz
    );
    CREATE UNIQUE INDEX IF NOT EXISTS ux_cash_drawer_shifts_single_open ON cash_drawer_shifts (status) WHERE status = 'OPEN';

    CREATE TABLE IF NOT EXISTS cash_drawer_movements (
        id uuid PRIMARY KEY,
        shift_id uuid NOT NULL REFERENCES cash_drawer_shifts(id) ON DELETE CASCADE,
        movement_type varchar(20) NOT NULL CHECK (movement_type IN ('ADDITION', 'WITHDRAWAL', 'PAYMENT')),
        amount numeric(10,2) NOT NULL CHECK (amount > 0),
        reason varchar(300) NOT NULL,
        recorded_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        occurred_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS expense_categories (
        id uuid PRIMARY KEY,
        name varchar(100) NOT NULL UNIQUE,
        is_active boolean NOT NULL DEFAULT TRUE,
        created_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS expenses (
        id uuid PRIMARY KEY,
        category_id uuid NOT NULL REFERENCES expense_categories(id) ON DELETE RESTRICT,
        amount numeric(10,2) NOT NULL CHECK (amount > 0),
        description varchar(400) NOT NULL,
        expense_date_utc timestamptz NOT NULL,
        staff_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        status varchar(20) NOT NULL CHECK (status IN ('RECORDED', 'REVERSED')),
        reversed_by_user_id uuid REFERENCES users(id) ON DELETE RESTRICT,
        reversal_reason varchar(300),
        reversed_at_utc timestamptz,
        created_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS offers (
        id uuid PRIMARY KEY,
        name varchar(150) NOT NULL,
        code varchar(50) NOT NULL UNIQUE,
        discount_type varchar(20) NOT NULL CHECK (discount_type IN ('PERCENTAGE', 'FIXED')),
        discount_value numeric(10,2) NOT NULL CHECK (discount_value > 0),
        valid_from_utc timestamptz NOT NULL,
        valid_to_utc timestamptz NOT NULL,
        is_active boolean NOT NULL DEFAULT TRUE,
        created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        created_at_utc timestamptz NOT NULL DEFAULT NOW(),
        updated_at_utc timestamptz NOT NULL DEFAULT NOW(),
        CHECK (valid_to_utc >= valid_from_utc)
    );

    CREATE TABLE IF NOT EXISTS offer_applications (
        id uuid PRIMARY KEY,
        offer_id uuid NOT NULL REFERENCES offers(id) ON DELETE RESTRICT,
        invoice_id uuid NOT NULL UNIQUE REFERENCES session_invoices(id) ON DELETE RESTRICT,
        discount_amount numeric(10,2) NOT NULL CHECK (discount_amount >= 0),
        applied_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        applied_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS pos_categories (
        id uuid PRIMARY KEY,
        name varchar(100) NOT NULL UNIQUE,
        is_active boolean NOT NULL DEFAULT TRUE,
        created_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS pos_products (
        id uuid PRIMARY KEY,
        category_id uuid NOT NULL REFERENCES pos_categories(id) ON DELETE RESTRICT,
        name varchar(150) NOT NULL,
        selling_price numeric(10,2) NOT NULL CHECK (selling_price >= 0),
        stock_quantity integer NOT NULL CHECK (stock_quantity >= 0),
        is_available boolean NOT NULL DEFAULT TRUE,
        created_at_utc timestamptz NOT NULL DEFAULT NOW(),
        updated_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS pos_orders (
        id uuid PRIMARY KEY,
        order_number varchar(40) NOT NULL UNIQUE,
        customer_id uuid REFERENCES customers(id) ON DELETE SET NULL,
        session_id uuid REFERENCES gaming_sessions(id) ON DELETE SET NULL,
        total_amount numeric(10,2) NOT NULL CHECK (total_amount >= 0),
        payment_method varchar(30) NOT NULL,
        payment_status varchar(20) NOT NULL CHECK (payment_status IN ('PAID', 'CANCELLED')),
        created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        cancelled_by_user_id uuid REFERENCES users(id) ON DELETE RESTRICT,
        cancellation_reason varchar(300),
        created_at_utc timestamptz NOT NULL DEFAULT NOW(),
        cancelled_at_utc timestamptz
    );

    CREATE TABLE IF NOT EXISTS pos_order_items (
        id uuid PRIMARY KEY,
        order_id uuid NOT NULL REFERENCES pos_orders(id) ON DELETE CASCADE,
        product_id uuid NOT NULL REFERENCES pos_products(id) ON DELETE RESTRICT,
        product_name_snapshot varchar(150) NOT NULL,
        unit_price_snapshot numeric(10,2) NOT NULL,
        quantity integer NOT NULL CHECK (quantity > 0),
        line_total numeric(10,2) NOT NULL CHECK (line_total >= 0)
    );

    CREATE TABLE IF NOT EXISTS pos_stock_movements (
        id uuid PRIMARY KEY,
        product_id uuid NOT NULL REFERENCES pos_products(id) ON DELETE RESTRICT,
        movement_type varchar(20) NOT NULL CHECK (movement_type IN ('SALE', 'RESTOCK', 'ADJUSTMENT', 'REVERSAL')),
        quantity_delta integer NOT NULL,
        reference_id uuid,
        reason varchar(300) NOT NULL,
        recorded_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        occurred_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS station_bookings (
        id uuid PRIMARY KEY,
        customer_id uuid NOT NULL REFERENCES customers(id) ON DELETE RESTRICT,
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
        start_time_utc timestamptz NOT NULL,
        duration_minutes integer NOT NULL CHECK (duration_minutes > 0),
        end_time_utc timestamptz NOT NULL,
        status varchar(20) NOT NULL CHECK (status IN ('PENDING', 'CONFIRMED', 'CANCELLED', 'CONVERTED')),
        converted_session_id uuid REFERENCES gaming_sessions(id) ON DELETE SET NULL,
        notes varchar(400),
        created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        created_at_utc timestamptz NOT NULL DEFAULT NOW(),
        updated_at_utc timestamptz NOT NULL DEFAULT NOW(),
        CHECK (end_time_utc > start_time_utc)
    );

    CREATE TABLE IF NOT EXISTS games (
        id uuid PRIMARY KEY,
        title varchar(150) NOT NULL,
        category varchar(80) NOT NULL,
        publisher varchar(120),
        is_available boolean NOT NULL DEFAULT TRUE,
        created_at_utc timestamptz NOT NULL DEFAULT NOW(),
        updated_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS game_devices (
        game_id uuid NOT NULL REFERENCES games(id) ON DELETE CASCADE,
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
        PRIMARY KEY (game_id, device_id)
    );

    CREATE TABLE IF NOT EXISTS tournaments (
        id uuid PRIMARY KEY,
        name varchar(150) NOT NULL,
        game_id uuid NOT NULL REFERENCES games(id) ON DELETE RESTRICT,
        scheduled_at_utc timestamptz NOT NULL,
        max_participants integer NOT NULL CHECK (max_participants > 0),
        status varchar(20) NOT NULL CHECK (status IN ('SCHEDULED', 'OPEN', 'IN_PROGRESS', 'COMPLETED', 'CANCELLED')),
        winner_participant_id uuid,
        result_notes varchar(500),
        created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        created_at_utc timestamptz NOT NULL DEFAULT NOW(),
        updated_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS tournament_participants (
        id uuid PRIMARY KEY,
        tournament_id uuid NOT NULL REFERENCES tournaments(id) ON DELETE CASCADE,
        customer_id uuid REFERENCES customers(id) ON DELETE SET NULL,
        participant_name varchar(120) NOT NULL,
        placement integer,
        score_notes varchar(250),
        registered_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS session_transfers (
        id uuid PRIMARY KEY,
        session_id uuid NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
        from_device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
        to_device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
        transferred_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        reason varchar(300),
        transferred_at_utc timestamptz NOT NULL DEFAULT NOW()
    );

    CREATE TABLE IF NOT EXISTS player_messages (
        id uuid PRIMARY KEY,
        device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
        session_id uuid REFERENCES gaming_sessions(id) ON DELETE SET NULL,
        message_text varchar(500) NOT NULL,
        delivery_status varchar(20) NOT NULL CHECK (delivery_status IN ('DELIVERED', 'FAILED')),
        failure_reason varchar(300),
        sent_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
        sent_at_utc timestamptz NOT NULL DEFAULT NOW()
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261203202951_BusinessModulesAndArenaActions') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261203202951_BusinessModulesAndArenaActions', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261204190000_CommandLifecycle') THEN
    -- Forward-only expansion; existing rows and the older Agent statuses remain valid.
    ALTER TABLE device_commands DROP CONSTRAINT device_commands_command_status_check;
    ALTER TABLE device_commands ADD CONSTRAINT device_commands_command_status_check
        CHECK (command_status IN ('PENDING','DISPATCHED','ACKNOWLEDGED','SCHEDULED',
            'SUCCEEDED','FAILED','EXPIRED','REJECTED','UNSUPPORTED','UNKNOWN','CANCELLED'));

    ALTER TABLE device_command_logs DROP CONSTRAINT device_command_logs_event_type_check;
    ALTER TABLE device_command_logs ADD CONSTRAINT device_command_logs_event_type_check
        CHECK (event_type IN ('CREATED','DISPATCHED','ACKNOWLEDGED','EXECUTING','SCHEDULED',
            'SUCCEEDED','FAILED','EXPIRED','REJECTED','UNSUPPORTED','UNKNOWN','CANCELLED'));

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261204190000_CommandLifecycle') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261204190000_CommandLifecycle', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261204200000_CommandObservation') THEN
    -- Forward-only command result storage.  Existing command history remains intact.
    ALTER TABLE device_commands
        ADD COLUMN IF NOT EXISTS result_payload jsonb;

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261204200000_CommandObservation') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261204200000_CommandObservation', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261206160000_SessionRevision') THEN
    -- Revision is maintained in the same transaction as session state. It is a
    -- per-session value and does not order different sessions or event delivery.
    ALTER TABLE gaming_sessions ADD COLUMN IF NOT EXISTS session_revision bigint NOT NULL DEFAULT 1;

    CREATE OR REPLACE FUNCTION gcms_increment_session_revision() RETURNS trigger
    LANGUAGE plpgsql AS $$
    BEGIN
        IF (NEW.device_id, NEW.session_status, NEW.allocated_duration_minutes,
            NEW.start_time_utc, NEW.end_time_utc, NEW.actual_end_time_utc, NEW.paused_at_utc)
           IS DISTINCT FROM
           (OLD.device_id, OLD.session_status, OLD.allocated_duration_minutes,
            OLD.start_time_utc, OLD.end_time_utc, OLD.actual_end_time_utc, OLD.paused_at_utc) THEN
            NEW.session_revision := OLD.session_revision + 1;
        ELSE
            NEW.session_revision := OLD.session_revision;
        END IF;
        RETURN NEW;
    END;
    $$;

    CREATE TRIGGER trg_gcms_session_revision BEFORE UPDATE ON gaming_sessions
    FOR EACH ROW EXECUTE FUNCTION gcms_increment_session_revision();

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261206160000_SessionRevision') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261206160000_SessionRevision', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261206170000_DeviceSessionRevision') THEN
    -- The row lock taken by each upsert serializes changes for a device until
    -- commit, unlike a sequence whose values can commit out of order.
    CREATE TABLE device_session_revisions (
        device_id uuid PRIMARY KEY REFERENCES devices(id) ON DELETE CASCADE,
        revision bigint NOT NULL DEFAULT 0 CHECK (revision >= 0)
    );
    INSERT INTO device_session_revisions (device_id, revision)
    SELECT id, 0 FROM devices;

    CREATE OR REPLACE FUNCTION gcms_bump_device_session_revision() RETURNS trigger
    LANGUAGE plpgsql AS $$
    DECLARE target uuid;
    BEGIN
        IF TG_OP = 'UPDATE' AND NEW.session_revision = OLD.session_revision THEN
            RETURN NEW;
        END IF;
        -- Always acquire both transfer rows in the same order to avoid deadlocks.
        FOR target IN
            SELECT DISTINCT id FROM unnest(CASE WHEN TG_OP = 'INSERT' THEN ARRAY[NEW.device_id]
                ELSE ARRAY[OLD.device_id, NEW.device_id] END) AS u(id) ORDER BY id
        LOOP
            INSERT INTO device_session_revisions (device_id, revision) VALUES (target, 1)
            ON CONFLICT (device_id) DO UPDATE SET revision = device_session_revisions.revision + 1;
        END LOOP;
        RETURN NEW;
    END;
    $$;
    CREATE TRIGGER trg_gcms_device_session_revision AFTER INSERT OR UPDATE ON gaming_sessions
    FOR EACH ROW EXECUTE FUNCTION gcms_bump_device_session_revision();

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261206170000_DeviceSessionRevision') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261206170000_DeviceSessionRevision', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261206180000_SessionTransferEvent') THEN
    -- Preserve all existing event types while allowing the transfer event emitted
    -- by ArenaActionsService. Applied transactionally by the EF migration.
    ALTER TABLE session_events DROP CONSTRAINT session_events_event_type_check;
    ALTER TABLE session_events ADD CONSTRAINT session_events_event_type_check CHECK (event_type IN (
        'SESSION_CREATED', 'SESSION_PAID', 'SESSION_STARTED', 'SESSION_PAUSED', 'SESSION_RESUMED',
        'EXTENSION_REQUESTED', 'EXTENSION_APPROVED', 'EXTENSION_REJECTED',
        'WARNING_15MIN_ISSUED', 'WARNING_5MIN_ISSUED', 'SESSION_EXPIRED', 'SESSION_TERMINATED',
        'SESSION_CANCELLED', 'CLIENT_DISCONNECTED', 'CLIENT_RECONNECTED', 'STATION_LOCKED',
        'STATION_UNLOCKED', 'SESSION_TRANSFERRED'
    ));

    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261206180000_SessionTransferEvent') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261206180000_SessionTransferEvent', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207120000_SessionOperationIdempotency') THEN
    CREATE TABLE session_operations (
        caller_id uuid NOT NULL,
        operation character varying(16) NOT NULL,
        idempotency_key character varying(128) NOT NULL,
        request_fingerprint character varying(64) NOT NULL,
        status_code integer NOT NULL,
        response_body text NOT NULL,
        created_at_utc timestamp with time zone NOT NULL,
        CONSTRAINT pk_session_operations PRIMARY KEY (caller_id, operation, idempotency_key)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207120000_SessionOperationIdempotency') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261207120000_SessionOperationIdempotency', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207130000_DurableSessionCompletionLock') THEN
    ALTER TABLE device_commands
        ALTER COLUMN requested_by DROP NOT NULL,
        ADD COLUMN completion_session_id uuid REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
        ADD COLUMN completion_device_revision bigint,
        ADD COLUMN completion_dispatch_attempts integer NOT NULL DEFAULT 0,
        ADD COLUMN completion_next_attempt_utc timestamptz,
        ADD CONSTRAINT ck_device_commands_completion_lock CHECK (
            (completion_session_id IS NULL AND requested_by IS NOT NULL
                AND completion_device_revision IS NULL AND completion_next_attempt_utc IS NULL
                AND completion_dispatch_attempts = 0)
            OR (completion_session_id IS NOT NULL AND command_type = 'LOCK'
                AND completion_device_revision IS NOT NULL AND completion_device_revision >= 0
                AND completion_next_attempt_utc IS NOT NULL AND completion_dispatch_attempts BETWEEN 0 AND 5)
        );
    CREATE UNIQUE INDEX uq_device_commands_completion_session
        ON device_commands(completion_session_id);
    CREATE INDEX idx_device_commands_completion_due
        ON device_commands(completion_next_attempt_utc)
        WHERE completion_session_id IS NOT NULL AND command_status IN ('PENDING', 'DISPATCHED');
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207130000_DurableSessionCompletionLock') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261207130000_DurableSessionCompletionLock', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207140000_SessionInvoiceFinalization') THEN
    CREATE TABLE session_invoice_finalizations (
        id uuid PRIMARY KEY,
        session_id uuid NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
        session_event_id bigint NOT NULL REFERENCES session_events(id) ON DELETE RESTRICT,
        terminal_status varchar(30) NOT NULL CHECK (terminal_status IN ('COMPLETED', 'CANCELLED')),
        reason text NOT NULL,
        completed_at_utc timestamptz NOT NULL,
        finalized_at_utc timestamptz NOT NULL,
        billing_policy varchar(64) NOT NULL,
        invoice_ids uuid[] NOT NULL,
        actor_user_id uuid,
        correlation_id uuid NOT NULL,
        CONSTRAINT uq_session_invoice_finalizations_session UNIQUE (session_id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207140000_SessionInvoiceFinalization') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261207140000_SessionInvoiceFinalization', '10.0.0');
    END IF;
END $EF$;
COMMIT;
