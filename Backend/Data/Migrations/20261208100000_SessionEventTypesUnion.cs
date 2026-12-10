using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

/// <summary>
/// Reconciles the session event-type check after merging Dev-manju into Development/review.
/// <c>PricingSnapshotAndQuotes</c> adds DISCOUNT_APPLIED and <c>SessionTransferEvent</c> adds SESSION_TRANSFERRED;
/// each replaces the whole check, so whichever runs last drops the other's type (fresh databases lose
/// DISCOUNT_APPLIED; databases upgraded from Development/review lose SESSION_TRANSFERRED). This migration
/// runs after both on every upgrade path and allows the union. It only widens the check.
/// </summary>
[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261208100000_SessionEventTypesUnion")]
public sealed class SessionEventTypesUnion : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider != "Npgsql.EntityFrameworkCore.PostgreSQL")
            throw new NotSupportedException("The Gaming Cafe schema migration requires PostgreSQL.");
        migrationBuilder.Sql("""
            ALTER TABLE session_events DROP CONSTRAINT IF EXISTS session_events_event_type_check;
            ALTER TABLE session_events ADD CONSTRAINT session_events_event_type_check CHECK (event_type IN (
                'SESSION_CREATED', 'SESSION_PAID', 'SESSION_STARTED', 'SESSION_PAUSED', 'SESSION_RESUMED',
                'EXTENSION_REQUESTED', 'EXTENSION_APPROVED', 'EXTENSION_REJECTED',
                'WARNING_15MIN_ISSUED', 'WARNING_5MIN_ISSUED', 'SESSION_EXPIRED', 'SESSION_TERMINATED',
                'SESSION_CANCELLED', 'CLIENT_DISCONNECTED', 'CLIENT_RECONNECTED', 'STATION_LOCKED',
                'STATION_UNLOCKED', 'SESSION_TRANSFERRED', 'DISCOUNT_APPLIED'
            ));
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Narrowing the event-type check could reject recorded events; restore a verified backup instead.");
}
