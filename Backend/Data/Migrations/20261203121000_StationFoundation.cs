using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261203121000_StationFoundation")]
public sealed class StationFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        PostgreSqlMigrationSql.ApplyStage(migrationBuilder, ActiveProvider, "07_stations.sql", "stations", """
            EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = current_schema()
                    AND table_name = 'gaming_sessions' AND column_name = 'station_id' AND is_nullable = 'NO')
            AND EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = 'gaming_sessions'::regclass
                        AND conname = 'fk_gaming_sessions_station_branch' AND convalidated)
            AND EXISTS (SELECT 1 FROM pg_constraint WHERE conrelid = 'stations'::regclass
                        AND conname = 'fk_stations_device_branch' AND convalidated)
            AND EXISTS (SELECT 1 FROM pg_index WHERE indexrelid = to_regclass(format('%I.uq_stations_device', current_schema()))
                        AND indisvalid AND indisunique)
            AND EXISTS (SELECT 1 FROM pg_index WHERE indexrelid = to_regclass(format('%I.uq_single_active_session_per_station', current_schema()))
                        AND indisvalid AND indisunique)
            AND (SELECT count(*) FROM pg_trigger WHERE NOT tgisinternal AND tgenabled IN ('O','A')
                 AND ((tgrelid = 'devices'::regclass AND tgname = 'trg_devices_sync_station')
                   OR (tgrelid = 'stations'::regclass AND tgname = 'trg_stations_guard_link')
                   OR (tgrelid = 'gaming_sessions'::regclass AND tgname = 'trg_gaming_sessions_resolve_station'))) = 3
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Use the reviewed station rollback runbook and a verified backup.");
}
