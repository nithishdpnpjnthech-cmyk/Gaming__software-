-- Least-privilege runtime role for the GCMS API. Idempotent; safe to re-run after every migration.
--
-- Single source of truth for Scripts/Deployment/Scripts/Grant-ApplicationRole.ps1 AND the role-contract test
-- (Backend/Tests/IntegrationTests/M03/M03LeastPrivilegeRoleTests.cs). Plain SQL only (no psql meta-commands), so both can run it.
--
-- Contract: the caller runs this as the database owner, connected to the target database, after setting
--     SELECT set_config('gcms.app_role', '<role name>', false);
-- The script never changes an existing role's password or attributes. It creates the role only when missing
-- (LOGIN, no superuser/createdb/createrole/replication, no password: set it from the secret store afterwards)
-- and refuses to use a superuser role.
--
-- What the application role gets, and nothing else:
--   CONNECT on this database, USAGE on schema public,
--   SELECT/INSERT/UPDATE/DELETE on all current tables (but only SELECT on "__EFMigrationsHistory") and
--   USAGE/SELECT on all current sequences,
--   the same two grants as DEFAULT PRIVILEGES for objects the owner creates later (so a migration needs no re-grant).
-- It does NOT get: CREATE on the schema or database, ownership, TRUNCATE, REFERENCES, TRIGGER, any DDL, or write
-- access to the migration history.
DO $grant$
DECLARE
    r text := current_setting('gcms.app_role');
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) THEN
        EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION', r);
        RAISE NOTICE 'Created role %; set its password from the secret store (\password %).', r, r;
    END IF;
    IF (SELECT rolsuper FROM pg_roles WHERE rolname = r) THEN
        RAISE EXCEPTION 'Role % is a superuser; refusing to treat it as the least-privilege application role.', r;
    END IF;
    EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), r);
    EXECUTE format('GRANT USAGE ON SCHEMA public TO %I', r);
    EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO %I', r);
    EXECUTE format('GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO %I', r);
    EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I', r);
    EXECUTE format('ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO %I', r);
    -- The application never applies migrations (only the owner does), so it only READS the EF history table.
    IF to_regclass('public."__EFMigrationsHistory"') IS NOT NULL THEN
        EXECUTE format('REVOKE INSERT, UPDATE, DELETE ON TABLE public."__EFMigrationsHistory" FROM %I', r);
    END IF;
END
$grant$;

SELECT 'tables with SELECT: ' || count(*) FILTER (WHERE has_table_privilege(current_setting('gcms.app_role'), c.oid, 'SELECT'))
    || '/' || count(*) FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r';
SELECT 'sequences with USAGE: ' || count(*) FILTER (WHERE has_sequence_privilege(current_setting('gcms.app_role'), c.oid, 'USAGE'))
    || '/' || count(*) FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'S';
