using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261207130000_DurableSessionCompletionLock")]
public sealed class DurableSessionCompletionLock : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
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
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve durable session lock intent and command history.");
}
