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

