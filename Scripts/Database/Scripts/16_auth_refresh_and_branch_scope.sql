-- Stage 1+: Staff refresh tokens and user branch/token-version foundation.
BEGIN;
SET LOCAL lock_timeout = '5s';

ALTER TABLE users
    ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
        REFERENCES branches(id) ON DELETE RESTRICT,
    ADD COLUMN IF NOT EXISTS token_version integer NOT NULL DEFAULT 1;

CREATE INDEX IF NOT EXISTS idx_users_branch ON users(branch_id);

CREATE TABLE IF NOT EXISTS staff_refresh_tokens (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    token_hash varchar(64) NOT NULL UNIQUE,
    family_id uuid NOT NULL,
    created_at_utc timestamptz NOT NULL DEFAULT now(),
    expires_at_utc timestamptz NOT NULL,
    revoked_at_utc timestamptz NULL,
    replaced_by_token_hash varchar(64) NULL,
    revoke_reason varchar(100) NULL
);

CREATE INDEX IF NOT EXISTS idx_staff_refresh_tokens_user ON staff_refresh_tokens(user_id);
CREATE INDEX IF NOT EXISTS idx_staff_refresh_tokens_family ON staff_refresh_tokens(family_id);

COMMIT;
