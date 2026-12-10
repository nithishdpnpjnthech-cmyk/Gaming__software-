-- Rollback for Stage 16: Staff refresh tokens and user branch/token-version foundation.
-- SAFETY GUARD: Aborts if active staff refresh tokens exist unless manually cleared first.
BEGIN;
LOCK TABLE staff_refresh_tokens IN ACCESS EXCLUSIVE MODE;
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM staff_refresh_tokens WHERE revoked_at_utc IS NULL AND expires_at_utc > now()) THEN
        RAISE EXCEPTION 'Rollback aborted: active staff_refresh_tokens exist.';
    END IF;
END
$$;

DROP INDEX IF EXISTS idx_staff_refresh_tokens_family;
DROP INDEX IF EXISTS idx_staff_refresh_tokens_user;
DROP TABLE IF EXISTS staff_refresh_tokens;

DROP INDEX IF EXISTS idx_users_branch;
ALTER TABLE users
    DROP COLUMN IF EXISTS token_version,
    DROP COLUMN IF EXISTS branch_id;
COMMIT;
