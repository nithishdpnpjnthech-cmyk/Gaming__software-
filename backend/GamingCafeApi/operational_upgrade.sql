START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261210120000_BranchEntitlements') THEN
    CREATE TABLE user_branch_assignments (
        user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
        branch_id uuid NOT NULL REFERENCES branches(id) ON DELETE CASCADE,
        PRIMARY KEY (user_id, branch_id)
    );
    CREATE INDEX idx_user_branch_assignments_branch ON user_branch_assignments(branch_id);
    ALTER TABLE audit_logs ADD COLUMN branch_ids uuid[] NOT NULL DEFAULT '{}';
    ALTER TABLE security_events ADD COLUMN branch_ids uuid[] NOT NULL DEFAULT '{}';
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261210120000_BranchEntitlements') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261210120000_BranchEntitlements', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261210130000_DashboardEventBranches') THEN
    ALTER TABLE notification_outbox ADD COLUMN branch_ids uuid[];
    ALTER TABLE user_notifications ADD COLUMN branch_ids uuid[];
    ALTER TABLE user_notifications ADD COLUMN admin_only boolean NOT NULL DEFAULT false;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261210130000_DashboardEventBranches') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261210130000_DashboardEventBranches', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261210140000_OperationalDelivery') THEN
    ALTER TABLE notification_outbox ADD COLUMN first_failure_at_utc timestamptz;
    ALTER TABLE notification_outbox ADD COLUMN last_attempt_at_utc timestamptz;
    CREATE INDEX idx_audit_operational_transitions ON audit_logs (target_type, target_id, action, occurred_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261210140000_OperationalDelivery') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261210140000_OperationalDelivery', '10.0.0');
    END IF;
END $EF$;
COMMIT;

