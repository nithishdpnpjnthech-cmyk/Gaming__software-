-- Stage 1 only. Run after the business session schema.
BEGIN;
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

COMMIT;
