START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207120000_SessionOperationIdempotency') THEN
    CREATE TABLE session_operations (
        caller_id uuid NOT NULL,
        operation character varying(16) NOT NULL,
        idempotency_key character varying(128) NOT NULL,
        request_fingerprint character varying(64) NOT NULL,
        status_code integer NOT NULL,
        response_body text NOT NULL,
        created_at_utc timestamp with time zone NOT NULL,
        CONSTRAINT pk_session_operations PRIMARY KEY (caller_id, operation, idempotency_key)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207120000_SessionOperationIdempotency') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261207120000_SessionOperationIdempotency', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207130000_DurableSessionCompletionLock') THEN
    ALTER TABLE device_commands
        ALTER COLUMN requested_by DROP NOT NULL,
        ADD COLUMN completion_session_id uuid REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
        ADD COLUMN completion_device_revision bigint,
        ADD COLUMN completion_dispatch_attempts integer NOT NULL DEFAULT 0,
        ADD COLUMN completion_next_attempt_utc timestamptz,
        ADD CONSTRAINT ck_device_commands_completion_lock CHECK (
            (completion_session_id IS NULL AND requested_by IS NOT NULL
                AND completion_device_revision IS NULL AND completion_next_attempt_utc IS NULL
                AND completion_dispatch_attempts = 0)
            OR (completion_session_id IS NOT NULL AND command_type = 'LOCK'
                AND completion_device_revision IS NOT NULL AND completion_device_revision >= 0
                AND completion_next_attempt_utc IS NOT NULL AND completion_dispatch_attempts BETWEEN 0 AND 5)
        );
    CREATE UNIQUE INDEX uq_device_commands_completion_session
        ON device_commands(completion_session_id);
    CREATE INDEX idx_device_commands_completion_due
        ON device_commands(completion_next_attempt_utc)
        WHERE completion_session_id IS NOT NULL AND command_status IN ('PENDING', 'DISPATCHED');
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207130000_DurableSessionCompletionLock') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261207130000_DurableSessionCompletionLock', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207140000_SessionInvoiceFinalization') THEN
    CREATE TABLE session_invoice_finalizations (
        id uuid PRIMARY KEY,
        session_id uuid NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
        session_event_id bigint NOT NULL REFERENCES session_events(id) ON DELETE RESTRICT,
        terminal_status varchar(30) NOT NULL CHECK (terminal_status IN ('COMPLETED', 'CANCELLED')),
        reason text NOT NULL,
        completed_at_utc timestamptz NOT NULL,
        finalized_at_utc timestamptz NOT NULL,
        billing_policy varchar(64) NOT NULL,
        invoice_ids uuid[] NOT NULL,
        actor_user_id uuid,
        correlation_id uuid NOT NULL,
        CONSTRAINT uq_session_invoice_finalizations_session UNIQUE (session_id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261207140000_SessionInvoiceFinalization') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261207140000_SessionInvoiceFinalization', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261208100000_AuthRefreshAndBranchScope') THEN
    DO $gcms_stage$
    BEGIN
        IF to_regclass(format('%I.staff_refresh_tokens', current_schema())) IS NULL THEN
            EXECUTE $gcms_script$
            -- Stage 1+: Staff refresh tokens and user branch/token-version foundation.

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

            $gcms_script$;
        ELSIF NOT ((SELECT count(*) FROM information_schema.columns
     WHERE table_schema = current_schema()
       AND table_name = 'users'
       AND is_nullable = 'NO'
       AND column_name IN ('branch_id', 'token_version')) = 2
    AND (SELECT count(*) FROM pg_indexes
         WHERE schemaname = current_schema()
           AND indexname IN ('idx_users_branch', 'idx_staff_refresh_tokens_user', 'idx_staff_refresh_tokens_family')) = 3) THEN
            RAISE EXCEPTION 'Incomplete existing schema for 16_auth_refresh_and_branch_scope.sql. Reconcile it before running migrations.';
        END IF;
    END
    $gcms_stage$;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261208100000_AuthRefreshAndBranchScope') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261208100000_AuthRefreshAndBranchScope', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261208101000_BranchScopeBusinessModules') THEN
    SET LOCAL lock_timeout = '5s';

    ALTER TABLE cash_drawer_shifts
        ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX IF NOT EXISTS idx_cash_drawer_shifts_branch ON cash_drawer_shifts(branch_id);

    DROP INDEX IF EXISTS ux_cash_drawer_shifts_single_open;
    CREATE UNIQUE INDEX ux_cash_drawer_shifts_single_open
        ON cash_drawer_shifts(branch_id, status) WHERE status = 'OPEN';

    ALTER TABLE expenses
        ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX IF NOT EXISTS idx_expenses_branch ON expenses(branch_id);

    ALTER TABLE pos_products
        ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX IF NOT EXISTS idx_pos_products_branch ON pos_products(branch_id);

    ALTER TABLE pos_orders
        ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX IF NOT EXISTS idx_pos_orders_branch ON pos_orders(branch_id);

    ALTER TABLE station_bookings
        ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
            REFERENCES branches(id) ON DELETE RESTRICT;
    CREATE INDEX IF NOT EXISTS idx_station_bookings_branch ON station_bookings(branch_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261208101000_BranchScopeBusinessModules') THEN
    INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
    VALUES ('20261208101000_BranchScopeBusinessModules', '10.0.0');
    END IF;
END $EF$;
COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261209100000_ApprovedGameLaunchCatalog') THEN
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS executable_path varchar(1024);
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS working_directory varchar(1024);
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS launch_arguments_json text;
        ALTER TABLE device_commands ADD COLUMN IF NOT EXISTS payload_json jsonb;
        INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
        VALUES ('20261209100000_ApprovedGameLaunchCatalog', '10.0.0');
    END IF;
END $EF$;

COMMIT;

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261209110000_GameCatalogArtwork') THEN
        ALTER TABLE games ADD COLUMN IF NOT EXISTS artwork_data_uri varchar(1400000);
        INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
        VALUES ('20261209110000_GameCatalogArtwork', '10.0.0');
    END IF;
END $EF$;

COMMIT;
