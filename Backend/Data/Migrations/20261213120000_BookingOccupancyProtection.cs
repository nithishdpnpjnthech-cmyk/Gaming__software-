using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

/// <summary>
/// Reservation conflict protection at the database level. Additive only: no row is changed or deleted.
/// <list type="bullet">
/// <item>station_bookings.hold_expires_at_utc: a PENDING booking (awaiting payment or confirmation) holds the station only until
/// this time. Existing rows keep NULL, which the application treats as a hold that has not expired (conservative).</item>
/// <item>ck_station_bookings_end_after_start: every booking interval has a positive length.</item>
/// <item>ex_station_bookings_confirmed_no_overlap: two CONFIRMED bookings of the same station can never overlap, whatever
/// code path writes them (half-open intervals [start, end), so back-to-back bookings are allowed). Needs btree_gist (a
/// trusted extension since PostgreSQL 13, so the database owner can enable it).</item>
/// </list>
/// If the existing data already violates a rule, the migration stops with the count and nothing is changed; an administrator
/// resolves the listed conflicts (reschedule or cancel) and runs it again. Bookings are never altered automatically.
/// </summary>
[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261213120000_BookingOccupancyProtection")]
public sealed class BookingOccupancyProtection : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        SET LOCAL lock_timeout = '10s';
        SET LOCAL statement_timeout = '120s';

        ALTER TABLE station_bookings ADD COLUMN IF NOT EXISTS hold_expires_at_utc timestamptz NULL;
        CREATE EXTENSION IF NOT EXISTS btree_gist SCHEMA public;

        DO $occupancy$
        DECLARE
            violations bigint;
        BEGIN
            SELECT count(*) INTO violations FROM station_bookings WHERE end_time_utc <= start_time_utc;
            IF violations > 0 THEN
                RAISE EXCEPTION 'station_bookings has % rows whose end is not after their start; correct them before ck_station_bookings_end_after_start can be added.', violations;
            END IF;

            SELECT count(*) INTO violations
            FROM station_bookings a
            JOIN station_bookings b
              ON a.device_id = b.device_id AND a.id < b.id
             AND a.status = 'CONFIRMED' AND b.status = 'CONFIRMED'
             AND a.start_time_utc < b.end_time_utc AND b.start_time_utc < a.end_time_utc;
            IF violations > 0 THEN
                RAISE EXCEPTION 'station_bookings has % pairs of overlapping CONFIRMED bookings on the same station; reschedule or cancel them before ex_station_bookings_confirmed_no_overlap can be added.', violations;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ck_station_bookings_end_after_start'
                           AND conrelid = 'station_bookings'::regclass) THEN
                ALTER TABLE station_bookings
                    ADD CONSTRAINT ck_station_bookings_end_after_start CHECK (end_time_utc > start_time_utc);
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'ex_station_bookings_confirmed_no_overlap'
                           AND conrelid = 'station_bookings'::regclass) THEN
                ALTER TABLE station_bookings
                    ADD CONSTRAINT ex_station_bookings_confirmed_no_overlap
                    EXCLUDE USING gist (device_id WITH =, tstzrange(start_time_utc, end_time_utc, '[)') WITH &&)
                    WHERE (status = 'CONFIRMED');
            END IF;
        END
        $occupancy$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE station_bookings DROP CONSTRAINT IF EXISTS ex_station_bookings_confirmed_no_overlap;
        ALTER TABLE station_bookings DROP CONSTRAINT IF EXISTS ck_station_bookings_end_after_start;
        ALTER TABLE station_bookings DROP COLUMN IF EXISTS hold_expires_at_utc;
        """);
}
