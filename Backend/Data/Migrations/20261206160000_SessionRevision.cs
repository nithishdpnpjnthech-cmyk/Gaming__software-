using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261206160000_SessionRevision")]
public sealed class SessionRevision : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("Session revision migration requires PostgreSQL.");
        migrationBuilder.Sql(PostgreSqlMigrationSql.Load("GamingCafe.Api.Database.Migrations.13_session_revision.sql"));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve session ordering metadata when rolling back application binaries.");
}
