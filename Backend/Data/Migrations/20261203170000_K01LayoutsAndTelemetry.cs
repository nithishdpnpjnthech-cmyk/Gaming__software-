using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261203170000_K01LayoutsAndTelemetry")]
public sealed class K01LayoutsAndTelemetry : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql(PostgreSqlMigrationSql.Load("GamingCafe.Api.Database.Migrations.06_maintenance_access.sql"));
        migration.Sql("""
            ALTER TABLE devices ADD COLUMN maintenance_until_utc timestamptz;
            ALTER TABLE device_status ADD COLUMN observation_epoch varchar(128);
            CREATE TABLE device_telemetry (
                device_id uuid PRIMARY KEY REFERENCES devices(id) ON DELETE CASCADE,
                received_at_utc timestamptz NOT NULL,
                payload jsonb NOT NULL
            );
            CREATE TABLE pc_layouts (
                id uuid PRIMARY KEY,
                name varchar(100) NOT NULL CHECK (btrim(name) <> ''),
                revision bigint NOT NULL CHECK (revision > 0),
                updated_at_utc timestamptz NOT NULL
            );
            CREATE TABLE pc_stations (
                id uuid PRIMARY KEY,
                layout_id uuid NOT NULL REFERENCES pc_layouts(id) ON DELETE CASCADE,
                name varchar(100) NOT NULL CHECK (btrim(name) <> ''),
                x numeric NOT NULL CHECK (x BETWEEN 0 AND 100000),
                y numeric NOT NULL CHECK (y BETWEEN 0 AND 100000),
                width numeric NOT NULL CHECK (width BETWEEN 0.01 AND 100000),
                height numeric NOT NULL CHECK (height BETWEEN 0.01 AND 100000),
                device_id uuid REFERENCES devices(id) ON DELETE RESTRICT,
                UNIQUE (layout_id, name),
                UNIQUE (device_id)
            );
            """);
    }

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TABLE pc_stations;
        DROP TABLE pc_layouts;
        DROP TABLE device_telemetry;
        ALTER TABLE device_status DROP COLUMN observation_epoch;
        ALTER TABLE devices DROP COLUMN maintenance_until_utc;
        """);
}
