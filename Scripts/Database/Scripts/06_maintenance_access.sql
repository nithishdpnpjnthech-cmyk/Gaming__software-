BEGIN;

ALTER TABLE device_status ADD COLUMN IF NOT EXISTS maintenance_expires_at_utc timestamptz;

CREATE TABLE IF NOT EXISTS maintenance_audit_events (
    device_id uuid NOT NULL,
    event_id uuid NOT NULL,
    event_type varchar(32) NOT NULL,
    occurred_at timestamptz NOT NULL,
    payload jsonb NOT NULL,
    PRIMARY KEY (device_id, event_id)
);

COMMIT;
