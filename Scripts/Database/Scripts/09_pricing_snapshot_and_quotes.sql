-- Pricing & tax rules: immutable pricing snapshots, binding quotes and optional per-rate minimum charge.
-- Additive and non-destructive: existing rows keep their values; new columns are nullable and have no defaults,
-- so no business value (tax rate, tax method, minimum charge) is invented here.
BEGIN;

ALTER TABLE session_rates
    ADD COLUMN IF NOT EXISTS minimum_charge NUMERIC(10, 2)
        CHECK (minimum_charge IS NULL OR minimum_charge >= 0.00);

CREATE TABLE IF NOT EXISTS pricing_quotes (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    quote_status VARCHAR(20) NOT NULL CHECK (quote_status IN ('ISSUED', 'CONSUMED')),
    pricing_type VARCHAR(30) NOT NULL CHECK (pricing_type IN ('HOURLY', 'PACKAGE')),
    duration_minutes INT NOT NULL CHECK (duration_minutes > 0),
    rate_id UUID REFERENCES session_rates(id) ON DELETE SET NULL,
    package_id UUID REFERENCES session_packages(id) ON DELETE SET NULL,
    package_name_snapshot VARCHAR(100),
    applied_rate_name VARCHAR(100) NOT NULL,
    applied_hourly_rate NUMERIC(10, 2) NOT NULL CHECK (applied_hourly_rate >= 0.00),
    rate_type_applied VARCHAR(20) NOT NULL,
    minimum_charge NUMERIC(10, 2) CHECK (minimum_charge IS NULL OR minimum_charge >= 0.00),
    minimum_charge_applied BOOLEAN NOT NULL,
    extension_hourly_rate NUMERIC(10, 2) CHECK (extension_hourly_rate IS NULL OR extension_hourly_rate >= 0.00),
    base_amount NUMERIC(10, 2) NOT NULL CHECK (base_amount >= 0.00),
    discount_amount NUMERIC(10, 2) NOT NULL CHECK (discount_amount >= 0.00),
    tax_percent NUMERIC(5, 2) NOT NULL CHECK (tax_percent BETWEEN 0 AND 100),
    tax_method VARCHAR(20) NOT NULL CHECK (tax_method IN ('INCLUSIVE', 'EXCLUSIVE')),
    tax_amount NUMERIC(10, 2) NOT NULL CHECK (tax_amount >= 0.00),
    total_amount NUMERIC(10, 2) NOT NULL CHECK (total_amount >= 0.00),
    currency VARCHAR(10) NOT NULL,
    rounding_rule VARCHAR(40) NOT NULL,
    customer_id UUID REFERENCES customers(id) ON DELETE SET NULL,
    customer_type VARCHAR(20) NOT NULL CHECK (customer_type IN ('GUEST', 'REGISTERED')),
    calculated_at_utc TIMESTAMPTZ NOT NULL,
    expires_at_utc TIMESTAMPTZ NOT NULL,
    created_by_user_id UUID REFERENCES users(id) ON DELETE SET NULL,
    consumed_by_session_id UUID REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
    consumed_at_utc TIMESTAMPTZ,
    CONSTRAINT chk_quote_discount_not_exceed_base CHECK (discount_amount <= base_amount),
    CONSTRAINT chk_quote_consumed CHECK (
        (quote_status = 'ISSUED' AND consumed_by_session_id IS NULL AND consumed_at_utc IS NULL) OR
        (quote_status = 'CONSUMED' AND consumed_by_session_id IS NOT NULL AND consumed_at_utc IS NOT NULL))
);
CREATE UNIQUE INDEX IF NOT EXISTS uq_pricing_quotes_consumed_session
    ON pricing_quotes(consumed_by_session_id) WHERE consumed_by_session_id IS NOT NULL;

ALTER TABLE gaming_sessions
    ADD COLUMN IF NOT EXISTS tax_method_snapshot VARCHAR(20)
        CHECK (tax_method_snapshot IS NULL OR tax_method_snapshot IN ('INCLUSIVE', 'EXCLUSIVE')),
    ADD COLUMN IF NOT EXISTS rate_type_snapshot VARCHAR(20),
    ADD COLUMN IF NOT EXISTS rounding_rule_snapshot VARCHAR(40),
    ADD COLUMN IF NOT EXISTS minimum_charge_snapshot NUMERIC(10, 2)
        CHECK (minimum_charge_snapshot IS NULL OR minimum_charge_snapshot >= 0.00),
    ADD COLUMN IF NOT EXISTS extension_hourly_rate_snapshot NUMERIC(10, 2)
        CHECK (extension_hourly_rate_snapshot IS NULL OR extension_hourly_rate_snapshot >= 0.00),
    ADD COLUMN IF NOT EXISTS customer_type_snapshot VARCHAR(20)
        CHECK (customer_type_snapshot IS NULL OR customer_type_snapshot IN ('GUEST', 'REGISTERED')),
    ADD COLUMN IF NOT EXISTS pricing_calculated_at_utc TIMESTAMPTZ,
    ADD COLUMN IF NOT EXISTS quote_id UUID REFERENCES pricing_quotes(id) ON DELETE RESTRICT;
CREATE UNIQUE INDEX IF NOT EXISTS uq_gaming_sessions_quote ON gaming_sessions(quote_id) WHERE quote_id IS NOT NULL;

ALTER TABLE session_invoices
    ADD COLUMN IF NOT EXISTS tax_method_snapshot VARCHAR(20)
        CHECK (tax_method_snapshot IS NULL OR tax_method_snapshot IN ('INCLUSIVE', 'EXCLUSIVE'));

-- Allow discounts to be recorded in the session timeline (existing event types are preserved).
ALTER TABLE session_events DROP CONSTRAINT IF EXISTS session_events_event_type_check;
ALTER TABLE session_events ADD CONSTRAINT session_events_event_type_check CHECK (event_type IN (
    'SESSION_CREATED', 'SESSION_PAID', 'SESSION_STARTED', 'SESSION_PAUSED', 'SESSION_RESUMED',
    'EXTENSION_REQUESTED', 'EXTENSION_APPROVED', 'EXTENSION_REJECTED',
    'WARNING_15MIN_ISSUED', 'WARNING_5MIN_ISSUED', 'SESSION_EXPIRED', 'SESSION_TERMINATED', 'SESSION_CANCELLED',
    'CLIENT_DISCONNECTED', 'CLIENT_RECONNECTED', 'STATION_LOCKED', 'STATION_UNLOCKED',
    'DISCOUNT_APPLIED'
));

COMMIT;
