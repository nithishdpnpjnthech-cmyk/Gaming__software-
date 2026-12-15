using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// Every command an administrator can dispatch must be storable in the real PostgreSQL schema, and the Agent's receipt
/// and result must be accepted for it. The in-memory provider ignores check constraints, so only a migrated database
/// can prove this.
/// </summary>
public sealed class RemoteCommandStorageTests
{
    [Fact]
    public async Task EveryDispatchableCommandCanBeSentReceivedAndCompleted()
    {
        var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var settings = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
        Assert.True(settings.Host is "localhost" or "127.0.0.1" or "::1");
        var databaseName = DatabaseTargetGuard.ValidateTargetDatabaseName($"gcms_commandtype_test_{Guid.NewGuid():N}");
        var isolated = new NpgsqlConnectionStringBuilder(settings.ConnectionString) { Database = databaseName, Pooling = false };
        await using var provisioning = new NpgsqlConnection(settings.ConnectionString);
        await provisioning.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE DATABASE {databaseName} TEMPLATE template0", provisioning) { CommandTimeout = 120 })
            await create.ExecuteNonQueryAsync();
        try
        {
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(isolated.ConnectionString).Options;
            await using (var migrate = new GamingCafeDbContext(options)) { migrate.Database.SetCommandTimeout(120); await migrate.Database.MigrateAsync(); }
            using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            {
                host.UseEnvironment("Development");
                host.UseSetting("ConnectionStrings:DefaultConnection", isolated.ConnectionString);
                host.ConfigureServices(services => services.RemoveAll<IHostedService>());
            });

            var failures = new List<string>();
            foreach (var commandType in CommandTypes.AllowedCommands)
            {
                // A fresh PC per command, so one queued command never blocks the next as a conflict.
                using var scope = factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                var admin = await IntegrationTestUser.CreateAsync(db);
                var pc = new Device { DeviceCode = $"RC-{Guid.NewGuid():N}"[..16], DisplayName = commandType, RegistrationStatus = "APPROVED" };
                db.Devices.Add(pc);
                await db.SaveChangesAsync();
                var payload = commandType switch
                {
                    CommandTypes.PlayerMessage => "{\"message\":\"Your order is ready\"}",
                    CommandTypes.CloseApprovedApplication => "{\"processName\":\"game.exe\"}",
                    CommandTypes.LaunchGame => $"{{\"gameId\":\"{Guid.NewGuid()}\"}}",
                    _ => null
                };
                try
                {
                    var commands = scope.ServiceProvider.GetRequiredService<IDeviceCommandService>();
                    if (commandType == CommandTypes.UpdateClient)
                    {
                        // An update names a stored, signed release; with none stored, the server must refuse it
                        // (ClientUpdateTests cover the accepted path), and must never accept a typed address.
                        await Assert.ThrowsAsync<ArgumentException>(() => commands.DispatchCommandAsync(
                            pc.Id, admin.Id, commandType, "storage check", 120, default, "{\"version\":\"1.2.0\",\"packageUrl\":\"https://cafe.local/setup.exe\"}"));
                        continue;
                    }
                    var command = await commands.DispatchCommandAsync(pc.Id, admin.Id, commandType, "storage check", 120, default, payload);
                    Assert.NotNull(command);
                    if (commandType == CommandTypes.Wake) continue; // a magic packet has no agent to answer it

                    // The PC was offline, so mark the command as sent, then answer it the way the Agent does.
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE device_commands SET command_status = 'DISPATCHED', dispatched_at = now() WHERE id = {command.Id}");
                    db.ChangeTracker.Clear();
                    foreach (var status in new[] { "ACKNOWLEDGED", "SUCCEEDED" })
                        if (!await commands.AcknowledgeCommandAsync(new CommandAckDto
                            { CommandId = command.Id, DeviceId = pc.Id, Status = status, ExecutedAtUtc = DateTime.UtcNow }))
                            failures.Add($"{commandType}: the server refused {status}");
                }
                catch (DbUpdateException ex)
                {
                    failures.Add($"{commandType}: {(ex.InnerException as PostgresException)?.ConstraintName ?? ex.Message}");
                }
            }

            Assert.Empty(failures);
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS {databaseName} WITH (FORCE)", provisioning) { CommandTimeout = 120 };
            await drop.ExecuteNonQueryAsync();
        }
    }
}
