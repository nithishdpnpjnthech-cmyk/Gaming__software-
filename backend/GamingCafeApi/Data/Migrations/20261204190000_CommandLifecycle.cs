using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261204190000_CommandLifecycle")]
public sealed class CommandLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("Command lifecycle migration requires PostgreSQL.");
        migrationBuilder.Sql(PostgreSqlMigrationSql.Load("GamingCafe.Api.Database.Migrations.11_command_lifecycle.sql"));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve command history and lifecycle results when rolling back application binaries.");
}
