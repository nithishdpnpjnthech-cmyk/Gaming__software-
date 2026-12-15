using GamingCafe.Api.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GamingCafe.Api.Data.Migrations;

/// <summary>
/// The device_commands type check still listed only the original commands, so PostgreSQL rejected every command added
/// later (launch game, player message, maintenance, refresh configuration, close application, update client) and the
/// administrator saw a server error. This widens the list and leaves existing rows untouched. The former session
/// lifecycle names stay accepted because older history rows may carry them.
/// </summary>
[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261215090000_RemoteCommandTypes")]
public sealed class RemoteCommandTypes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE device_commands DROP CONSTRAINT IF EXISTS device_commands_command_type_check;
            ALTER TABLE device_commands ADD CONSTRAINT device_commands_command_type_check
                CHECK (command_type IN (
                    'WAKE', 'SHUTDOWN', 'RESTART', 'SLEEP', 'HIBERNATE', 'LOCK', 'UNLOCK', 'GET_STATUS',
                    'LAUNCH_GAME', 'PLAYER_MESSAGE', 'ENTER_MAINTENANCE', 'EXIT_MAINTENANCE',
                    'REFRESH_CONFIGURATION', 'CLOSE_APPROVED_APPLICATION', 'UPDATE_CLIENT',
                    'START_SESSION', 'PAUSE_SESSION', 'RESUME_SESSION', 'END_SESSION', 'UPDATE_SESSION_TIMER'
                ));
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve command history when rolling back application binaries.");
}
