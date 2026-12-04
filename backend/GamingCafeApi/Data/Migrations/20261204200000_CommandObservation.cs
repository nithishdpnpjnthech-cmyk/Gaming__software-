using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261204200000_CommandObservation")]
public sealed class CommandObservation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("Command observation migration requires PostgreSQL.");
        migrationBuilder.Sql(PostgreSqlMigrationSql.Load("GamingCafe.Api.Database.Migrations.12_command_observation.sql"));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve recorded device observations when rolling back application binaries.");
}
