using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.IntegrationTests;

[Collection("Branch and station migrations")]
public sealed class CommandReservationConcurrencyTests
{
    [BranchFoundationFact]
    public async Task Postgres_UnknownPowerOutcomeBlocksSessionUntilDeadline()
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!) { Pooling = false };
        Assert.Contains(config.Host, new[] { "127.0.0.1", "localhost" });
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        var schema = $"power_unknown_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(config.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        config.SearchPath = schema;
        try
        {
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(config.ConnectionString).Options;
            var deviceId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            await using var db = new GamingCafeDbContext(options);
            await db.Database.MigrateAsync();
            db.Users.Add(new User { Id = userId, Username = "unknown-power-admin", PasswordHash = "test" });
            db.Devices.Add(new Device { Id = deviceId, DeviceCode = "UNKNOWN-POWER-PC", DisplayName = "Test PC", RegistrationStatus = "APPROVED" });
            var command = new DeviceCommand { DeviceId = deviceId, RequestedBy = userId, CommandType = "RESTART", CommandStatus = "UNKNOWN", RequestedAt = DateTime.UtcNow.AddMinutes(-2), ExpiresAt = DateTime.UtcNow.AddMinutes(5) };
            db.DeviceCommands.Add(command);
            await db.SaveChangesAsync();
            var session = new GamingSession { DeviceId = deviceId, CustomerName = "Test", SessionStatus = "ACTIVE", PricingType = "HOURLY", AppliedRateName = "Test", AllocatedDurationMinutes = 30 };
            var repo = new SessionRepository(db);
            await Assert.ThrowsAsync<InvalidOperationException>(() => repo.CreateSessionWithPowerCommandGuardAsync(session, new AuditLog { UserId = userId, Action = "SESSION_STARTED" }));
            command.ExpiresAt = DateTime.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
            await repo.CreateSessionWithPowerCommandGuardAsync(session, new AuditLog { UserId = userId, Action = "SESSION_STARTED" });
            Assert.Equal(1, await db.GamingSessions.CountAsync());
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    [BranchFoundationFact]
    public async Task Postgres_ConcurrentSessionStartAndPowerReservation_AllowExactlyOne()
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!)
        {
            Pooling = false
        };
        // This connection is independent of the suite-wide application connection guard.
        // Verify the scratch target before creating or dropping its test schema.
        Assert.Contains(config.Host, new[] { "127.0.0.1", "localhost" });
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        var schema = $"command_reservation_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(config.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        config.SearchPath = schema;
        try
        {
            var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(config.ConnectionString).Options;
            var deviceId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            await using (var seed = new GamingCafeDbContext(options))
            {
                await seed.Database.MigrateAsync();
                seed.Users.Add(new User { Id = userId, Username = "reservation-admin", PasswordHash = "test" });
                seed.Devices.Add(new Device { Id = deviceId, DeviceCode = "RESERVATION-PC", DisplayName = "Reservation PC", RegistrationStatus = "APPROVED" });
                await seed.SaveChangesAsync();
            }

            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<Exception?> ReservePowerAsync()
            {
                await release.Task;
                await using var db = new GamingCafeDbContext(options);
                var command = new DeviceCommand { Id = Guid.NewGuid(), DeviceId = deviceId, RequestedBy = userId,
                    CommandType = "SHUTDOWN", CommandStatus = "PENDING", RequestedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(5) };
                try
                {
                    await new CommandRepository(db).AddPowerCommandReservationAsync(command,
                        new DeviceCommandLog { CommandId = command.Id, EventType = "CREATED", EventTime = DateTime.UtcNow },
                        new AuditLog { UserId = userId, Action = "COMMAND_DISPATCHED", TargetType = "DeviceCommand", TargetId = command.Id }, default);
                    return null;
                }
                catch (Exception ex) { return ex; }
            }
            async Task<Exception?> StartSessionAsync()
            {
                await release.Task;
                await using var db = new GamingCafeDbContext(options);
                var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = deviceId, CustomerName = "Concurrency Guest",
                    SessionStatus = "ACTIVE", PricingType = "HOURLY", AppliedRateName = "Test", AppliedHourlyRate = 1,
                    AllocatedDurationMinutes = 30, GstPercentageSnapshot = 18, TotalAmount = 1, StartTimeUtc = DateTime.UtcNow,
                    EndTimeUtc = DateTime.UtcNow.AddMinutes(30), CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
                try
                {
                    await new SessionRepository(db).CreateSessionWithPowerCommandGuardAsync(session,
                        new AuditLog { UserId = userId, Action = "SESSION_STARTED", TargetType = "GamingSession", TargetId = session.Id }, default);
                    return null;
                }
                catch (Exception ex) { return ex; }
            }

            var power = ReservePowerAsync();
            var sessionStart = StartSessionAsync();
            release.SetResult();
            var outcomes = await Task.WhenAll(power, sessionStart);
            Assert.Single(outcomes, outcome => outcome is null);
            Assert.Single(outcomes, outcome => outcome is InvalidOperationException);
            await using var verify = new GamingCafeDbContext(options);
            Assert.Equal(1, (await verify.GamingSessions.CountAsync()) + (await verify.DeviceCommands.CountAsync()));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
