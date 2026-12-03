-- Phase 1 & Phase 2 Additive Migration: Durable Notification Outbox + Device Maintenance & Kiosk State
-- Safe and idempotent; preserves all existing 17 infrastructure tables and data.

BEGIN;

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

COMMIT;
