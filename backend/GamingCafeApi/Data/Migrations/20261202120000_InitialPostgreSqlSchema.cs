using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using GamingCafe.Api.Data;

#nullable disable

namespace GamingCafe.Api.Data.Migrations;

/// <summary>
/// Canonical clean-install schema. The SQL is embedded so migration bundles do not depend on
/// a working-directory Database folder. It intentionally contains no administrator credentials.
/// </summary>
[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261202120000_InitialPostgreSqlSchema")]
public partial class InitialPostgreSqlSchema : Migration
{
    private static readonly string[] Scripts =
    [
        "GamingCafe.Api.Database.Migrations.01_schema.sql",
        "GamingCafe.Api.Database.Migrations.03_roles_permissions.sql",
        "GamingCafe.Api.Database.Migrations.04_business_session_schema.sql",
        "GamingCafe.Api.Database.Migrations.05_command_types_patch.sql",
        "GamingCafe.Api.Database.Migrations.06_remove_tax_default.sql",
        "GamingCafe.Api.Database.Migrations.07_invoice_tax_snapshot.sql",
        "GamingCafe.Api.Database.Migrations.08_notification_outbox_and_maintenance.sql"
    ];

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("The Gaming Cafe production schema migration requires PostgreSQL.");
        foreach (var script in Scripts)
            migrationBuilder.Sql(PostgreSqlMigrationSql.Load(script));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Initial production schema rollback is intentionally disabled. Restore a verified backup instead.");
}
