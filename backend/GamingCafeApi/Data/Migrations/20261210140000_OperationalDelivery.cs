using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261210140000_OperationalDelivery")]
public sealed class OperationalDelivery : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE notification_outbox ADD COLUMN first_failure_at_utc timestamptz;
        ALTER TABLE notification_outbox ADD COLUMN last_attempt_at_utc timestamptz;
        CREATE INDEX idx_audit_operational_transitions ON audit_logs (target_type, target_id, action, occurred_at DESC);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Removing this migration would discard delivery attempt evidence.");
}
