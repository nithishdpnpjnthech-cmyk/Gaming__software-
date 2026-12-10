using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261209110000_GameCatalogArtwork")]
public sealed class GameCatalogArtwork : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE games ADD COLUMN IF NOT EXISTS artwork_data_uri varchar(1400000);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $rollback$
        BEGIN
            IF EXISTS (SELECT 1 FROM games WHERE artwork_data_uri IS NOT NULL) THEN
                RAISE EXCEPTION 'Cannot roll back game artwork migration while artwork exists.';
            END IF;
        END $rollback$;
        ALTER TABLE games DROP COLUMN IF EXISTS artwork_data_uri;
        """);
}
