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

BEGIN;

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

COMMIT;
