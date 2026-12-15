using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace GamingCafe.IntegrationTests;

/// <summary>
/// AF02 on real PostgreSQL: a transfer is decided from a read of the session. When a pause or an end commits
/// between that read and the transfer's save, the transfer must lose as a whole (HTTP 409 through
/// <see cref="SessionConflictException"/>): the session stays on the source PC in the state the winner wrote, and no
/// side row (transfer, event, audit, desired kiosk state) survives. The in-memory provider cannot prove the
/// rollback because it has no transactions.
/// </summary>
[Collection("Branch and station migrations")]
public sealed class SessionTransferRaceTests
{
    [BranchFoundationFact]
    public Task Postgres_TransferRacingAPause_LosesAsAConflict_AndRollsBackEverything() =>
        RunTransferRaceAsync("PAUSED");

    [BranchFoundationFact]
    public Task Postgres_TransferRacingAnEnd_LosesAsAConflict_AndRollsBackEverything() =>
        RunTransferRaceAsync("COMPLETED");

    private static async Task RunTransferRaceAsync(string winningStatus)
    {
        var config = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(BranchFoundationMigrationTests.ConnectionVariable)!) { Pooling = false };
        // This connection is independent of the suite-wide application connection guard: verify the scratch
        // target before creating or dropping its test schema.
        Assert.Contains(config.Host, new[] { "127.0.0.1", "localhost" });
        Assert.StartsWith("gcms_branch_stage1_test_", config.Database, StringComparison.Ordinal);
        var schema = $"transfer_race_{Guid.NewGuid():N}";
        await using var admin = new NpgsqlConnection(config.ConnectionString);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", admin)) await create.ExecuteNonQueryAsync();
        config.SearchPath = schema;
        try
        {
            var plain = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(config.ConnectionString).Options;
            var race = new RaceBeforeSaveInterceptor();
            var racing = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(config.ConnectionString).AddInterceptors(race).Options;

            var staff = Guid.NewGuid();
            var source = new Device { Id = Guid.NewGuid(), DeviceCode = $"SRC-{Guid.NewGuid():N}"[..16], DisplayName = "Source PC", RegistrationStatus = "APPROVED", DesiredKioskState = "UNLOCKED" };
            var target = new Device { Id = Guid.NewGuid(), DeviceCode = $"DST-{Guid.NewGuid():N}"[..16], DisplayName = "Target PC", RegistrationStatus = "APPROVED", DesiredKioskState = "LOCKED" };
            var session = new GamingSession
            {
                Id = Guid.NewGuid(), DeviceId = source.Id, CustomerName = "Transfer Guest", SessionStatus = "ACTIVE",
                PricingType = "HOURLY", AppliedRateName = "Test", AppliedHourlyRate = 1, AllocatedDurationMinutes = 30,
                GstPercentageSnapshot = 18, TotalAmount = 1, StartTimeUtc = DateTime.UtcNow, EndTimeUtc = DateTime.UtcNow.AddMinutes(30),
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
            };
            await using (var seed = new GamingCafeDbContext(plain))
            {
                await seed.Database.MigrateAsync();
                seed.Users.Add(new User { Id = staff, Username = $"transfer-race-{Guid.NewGuid():N}"[..24], PasswordHash = "test" });
                seed.Devices.AddRange(source, target);
                await seed.SaveChangesAsync();
                // Approving a device provisions its station (uq_stations_device allows exactly one); the transfer needs it.
                Assert.True(await seed.Stations.AnyAsync(s => s.DeviceId == target.Id && s.IsActive), "the destination PC must have an active station");
                seed.GamingSessions.Add(session);
                await seed.SaveChangesAsync();
            }

            var tracker = new DeviceConnectionTracker();
            tracker.Add("destination-connection", target.Id);
            await using var db = new GamingCafeDbContext(racing);
            var arena = new ArenaActionsService(db, new HubContextDouble(allowSends: false), tracker);

            // The competing admin action commits after the transfer read the session and before it saves.
            race.Arm(async () =>
            {
                await using var other = new GamingCafeDbContext(plain);
                var winner = await other.GamingSessions.SingleAsync(s => s.Id == session.Id);
                winner.SessionStatus = winningStatus;
                winner.PausedAtUtc = winningStatus == "PAUSED" ? DateTime.UtcNow : null;
                winner.ActualEndTimeUtc = winningStatus == "COMPLETED" ? DateTime.UtcNow : null;
                winner.UpdatedAt = DateTime.UtcNow;
                await other.SaveChangesAsync();
            });

            await Assert.ThrowsAsync<SessionConflictException>(() => arena.TransferSessionAsync(session.Id, target.Id, "Move", staff));
            Assert.True(race.Fired, "the competing change must really have landed between the read and the save");

            await using var verify = new GamingCafeDbContext(plain);
            var stored = await verify.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
            Assert.Equal(source.Id, stored.DeviceId);
            Assert.Equal(winningStatus, stored.SessionStatus);
            Assert.Equal(0, await verify.SessionTransfers.CountAsync());
            Assert.Equal(0, await verify.SessionEvents.CountAsync(e => e.EventType == "SESSION_TRANSFERRED"));
            Assert.Equal(0, await verify.AuditLogs.CountAsync(a => a.Action == "SESSION_TRANSFERRED"));
            Assert.Equal("UNLOCKED", (await verify.Devices.AsNoTracking().SingleAsync(d => d.Id == source.Id)).DesiredKioskState);
            Assert.Equal("LOCKED", (await verify.Devices.AsNoTracking().SingleAsync(d => d.Id == target.Id)).DesiredKioskState);

            // The transfer was rejected, not poisoned: a retry is judged on the state the winner wrote.
            await using var retryDb = new GamingCafeDbContext(plain);
            var retry = new ArenaActionsService(retryDb, new HubContextDouble(allowSends: true), tracker);
            if (winningStatus == "COMPLETED")
            {
                var error = await Assert.ThrowsAnyAsync<InvalidOperationException>(() => retry.TransferSessionAsync(session.Id, target.Id, "Move", staff));
                Assert.Contains("active or paused", error.Message, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                await retry.TransferSessionAsync(session.Id, target.Id, "Move", staff); // a paused session may move
                await using var after = new GamingCafeDbContext(plain);
                var moved = await after.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id);
                Assert.Equal(target.Id, moved.DeviceId);
                Assert.Equal("PAUSED", moved.SessionStatus);
                Assert.Equal(1, await after.SessionTransfers.CountAsync());
            }
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    /// <summary>Runs an action once, just before the first SaveChanges of the context it is attached to.</summary>
    private sealed class RaceBeforeSaveInterceptor : SaveChangesInterceptor
    {
        private Func<Task>? _race;
        public bool Fired { get; private set; }
        public void Arm(Func<Task> race) => _race = race;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var race = Interlocked.Exchange(ref _race, null);
            if (race != null)
            {
                await race();
                Fired = true;
            }
            return result;
        }
    }

    /// <summary>
    /// With <c>allowSends: false</c> any use fails the test: a transfer that did not commit must not notify either PC.
    /// </summary>
    internal sealed class HubContextDouble(bool allowSends) : IHubContext<AgentHub>
    {
        public IHubClients Clients => allowSends
            ? new QuietClients()
            : throw new Xunit.Sdk.XunitException("No hub notification may be sent for a transfer that did not commit.");
        public IGroupManager Groups => throw new NotSupportedException();

        private sealed class QuietClients : IHubClients
        {
            public IClientProxy All => new QuietProxy();
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => new QuietProxy();
            public IClientProxy Client(string connectionId) => new QuietProxy();
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => new QuietProxy();
            public IClientProxy Group(string groupName) => new QuietProxy();
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => new QuietProxy();
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => new QuietProxy();
            public IClientProxy User(string userId) => new QuietProxy();
            public IClientProxy Users(IReadOnlyList<string> userIds) => new QuietProxy();
        }

        private sealed class QuietProxy : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default) => Task.CompletedTask;
        }
    }
}
