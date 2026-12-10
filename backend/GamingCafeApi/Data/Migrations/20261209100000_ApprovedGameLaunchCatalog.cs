using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261209100000_ApprovedGameLaunchCatalog")]
public sealed class ApprovedGameLaunchCatalog : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS executable_path varchar(1024);
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS working_directory varchar(1024);
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS launch_arguments_json text;
        ALTER TABLE device_commands ADD COLUMN IF NOT EXISTS payload_json jsonb;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE device_commands DROP COLUMN IF EXISTS payload_json;
        ALTER TABLE game_devices DROP COLUMN IF EXISTS launch_arguments_json;
        ALTER TABLE game_devices DROP COLUMN IF EXISTS working_directory;
        ALTER TABLE game_devices DROP COLUMN IF EXISTS executable_path;
        """);
}
