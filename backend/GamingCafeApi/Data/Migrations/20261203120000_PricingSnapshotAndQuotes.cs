using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using GamingCafe.Api.Data;

#nullable disable

namespace GamingCafe.Api.Data.Migrations;

/// <summary>Adds immutable pricing snapshots, binding quotes and an optional per-rate minimum charge (additive only).</summary>
[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261203120000_PricingSnapshotAndQuotes")]
public partial class PricingSnapshotAndQuotes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("The Gaming Cafe schema migration requires PostgreSQL.");
        migrationBuilder.Sql(PostgreSqlMigrationSql.Load("GamingCafe.Api.Database.Migrations.09_pricing_snapshot_and_quotes.sql"));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Rollback is intentionally disabled. Restore a verified backup instead.");
}
