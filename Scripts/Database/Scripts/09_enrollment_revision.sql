BEGIN;
SET LOCAL lock_timeout = '5s';

ALTER TABLE devices ADD COLUMN enrollment_revision integer NOT NULL DEFAULT 1
    CHECK (enrollment_revision > 0);

-- Pre-upgrade pending attempts have no reliable revision history. Require explicit
-- confirmation against the new queue before allowing another review of those rows.
UPDATE devices SET enrollment_revision = 2
WHERE registration_status = 'PENDING';

COMMIT;
