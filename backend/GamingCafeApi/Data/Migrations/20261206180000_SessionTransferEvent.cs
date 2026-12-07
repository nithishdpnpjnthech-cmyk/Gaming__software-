using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261206180000_SessionTransferEvent")]
public sealed class SessionTransferEvent : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("Session transfer events require PostgreSQL.");
        migrationBuilder.Sql(PostgreSqlMigrationSql.Load("GamingCafe.Api.Database.Migrations.15_session_transfer_event.sql"));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve transfer audit events when rolling back binaries.");
}
