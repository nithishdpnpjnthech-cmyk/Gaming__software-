-- ============================================================================
-- Gaming Cafe Management System (GCMS)
-- Phase 12: Business Module - Gaming Session Management Schema
-- ============================================================================
-- Note: Original 17 infrastructure tables are untouched.
-- All business tables below connect to devices(id) and users(id) via foreign keys.
-- ============================================================================

-- 1. Session Pricing Rates & Tiers
CREATE TABLE IF NOT EXISTS session_rates (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(100) NOT NULL,
    hourly_rate NUMERIC(10, 2) NOT NULL,
    weekend_rate NUMERIC(10, 2),
    peak_rate NUMERIC(10, 2),
    peak_start_hour INT CHECK (peak_start_hour BETWEEN 0 AND 23),
    peak_end_hour INT CHECK (peak_end_hour BETWEEN 0 AND 23),
    is_active BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 2. Prepaid Session Packages
CREATE TABLE IF NOT EXISTS session_packages (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(100) NOT NULL,
    description TEXT,
    duration_minutes INT NOT NULL CHECK (duration_minutes > 0),
    price NUMERIC(10, 2) NOT NULL CHECK (price >= 0),
    is_active BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 3. Gaming Sessions Core Table
CREATE TABLE IF NOT EXISTS gaming_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    device_id UUID NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
    customer_name VARCHAR(100) NOT NULL,
    customer_phone VARCHAR(20),
    session_status VARCHAR(30) NOT NULL DEFAULT 'CREATED', 
    -- Statuses: CREATED, ACTIVE, PAUSED, COMPLETED, CANCELLED, TERMINATED
    pricing_type VARCHAR(30) NOT NULL DEFAULT 'HOURLY', -- HOURLY, PACKAGE, CUSTOM
    package_id UUID REFERENCES session_packages(id) ON DELETE SET NULL,
    
    allocated_duration_minutes INT NOT NULL,
    elapsed_seconds INT NOT NULL DEFAULT 0,
    
    start_time_utc TIMESTAMPTZ,
    end_time_utc TIMESTAMPTZ,
    actual_end_time_utc TIMESTAMPTZ,
    
    paused_at_utc TIMESTAMPTZ,
    total_paused_seconds INT NOT NULL DEFAULT 0,
    
    base_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    discount_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    tax_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    total_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    
    payment_status VARCHAR(30) NOT NULL DEFAULT 'PENDING', -- PENDING, PAID, REFUNDED
    payment_method VARCHAR(30) DEFAULT 'CASH', -- CASH, UPI, CARD, WALLET
    
    created_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Ensure only ONE ACTIVE or PAUSED session exists per PC at any point in time!
CREATE UNIQUE INDEX IF NOT EXISTS idx_single_active_session_per_device 
ON gaming_sessions(device_id) 
WHERE session_status IN ('CREATED', 'ACTIVE', 'PAUSED');

CREATE INDEX IF NOT EXISTS idx_gaming_sessions_device_status 
ON gaming_sessions(device_id, session_status);

CREATE INDEX IF NOT EXISTS idx_gaming_sessions_created_at 
ON gaming_sessions(created_at DESC);

-- 4. Session Extension Requests (Client Agent Initiated, Admin Approved)
CREATE TABLE IF NOT EXISTS session_extension_requests (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE CASCADE,
    device_id UUID NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
    requested_duration_minutes INT NOT NULL CHECK (requested_duration_minutes > 0),
    calculated_amount NUMERIC(10, 2) NOT NULL DEFAULT 0.00,
    request_status VARCHAR(30) NOT NULL DEFAULT 'PENDING', -- PENDING, APPROVED, REJECTED, EXPIRED, CANCELLED
    admin_notes TEXT,
    reviewed_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    requested_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    reviewed_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS idx_session_extensions_status 
ON session_extension_requests(session_id, request_status);

-- 5. Session Transactions (Immutable Financial Ledger)
CREATE TABLE IF NOT EXISTS session_transactions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL REFERENCES gaming_sessions(id) ON DELETE CASCADE,
    transaction_type VARCHAR(30) NOT NULL, -- INITIAL_CHARGE, EXTENSION, DISCOUNT, REFUND
    amount NUMERIC(10, 2) NOT NULL,
    currency VARCHAR(10) NOT NULL DEFAULT 'INR',
    payment_status VARCHAR(30) NOT NULL DEFAULT 'PAID', -- PENDING, PAID, FAILED, REFUNDED
    payment_method VARCHAR(30) NOT NULL DEFAULT 'CASH',
    reference_id VARCHAR(100),
    processed_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_session_transactions_session 
ON session_transactions(session_id, created_at);

-- 6. Seed Default Rates and Packages
INSERT INTO session_rates (id, name, hourly_rate, weekend_rate, peak_rate, peak_start_hour, peak_end_hour, is_active)
VALUES 
    ('11111111-1111-1111-1111-111111111111', 'Standard Gaming', 60.00, 80.00, 90.00, 18, 23, true)
ON CONFLICT (id) DO NOTHING;

INSERT INTO session_packages (id, name, description, duration_minutes, price, is_active)
VALUES
    ('22222222-2222-2222-2222-222222222222', '1 Hour Quick Play', 'Standard 60 minutes session', 60, 60.00, true),
    ('33333333-3333-3333-3333-333333333333', '2 Hours Gamer Pass', '120 minutes with 10% discount', 120, 110.00, true),
    ('44444444-4444-4444-4444-444444444444', '3 Hours Pro Pass', '180 minutes power gaming session', 180, 150.00, true),
    ('55555555-5555-5555-5555-555555555555', '5 Hours Night Out', '300 minutes marathon package', 300, 220.00, true)
ON CONFLICT (id) DO NOTHING;
