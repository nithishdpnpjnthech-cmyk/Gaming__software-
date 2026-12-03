-- Stage 1 rollback. Roll back dependent stages first.
BEGIN;
SET LOCAL lock_timeout = '5s';
LOCK TABLE branches IN SHARE ROW EXCLUSIVE MODE;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM branches WHERE id <> '8d96b9bb-59c0-4ec9-8516-8fd899b79f31') THEN
        RAISE EXCEPTION 'Stage 1 rollback would discard additional branch data';
    END IF;
END;
$$;

ALTER TABLE session_packages DROP COLUMN branch_id;
ALTER TABLE session_rates DROP COLUMN branch_id;
ALTER TABLE gaming_sessions DROP COLUMN branch_id;
ALTER TABLE customers DROP COLUMN branch_id;
ALTER TABLE devices DROP COLUMN branch_id;
DROP TABLE branches;

COMMIT;
