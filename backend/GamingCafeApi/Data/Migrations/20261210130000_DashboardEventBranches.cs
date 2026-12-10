using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261210130000_DashboardEventBranches")]
public sealed class DashboardEventBranches : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE notification_outbox ADD COLUMN branch_ids uuid[];
        ALTER TABLE user_notifications ADD COLUMN branch_ids uuid[];
        ALTER TABLE user_notifications ADD COLUMN admin_only boolean NOT NULL DEFAULT false;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Removing dashboard event scope would discard historical authorization metadata.");
}
