using System.Text.Json;
using GamingCafe.Api.BackgroundServices;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace GamingCafe.IntegrationTests;

[CollectionDefinition("Command deadline reconciliation", DisableParallelization = true)]
public sealed class CommandDeadlineReconciliationCollection;

[Collection("Command deadline reconciliation")]
public sealed class CommandDeadlineOutcomeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeadlineAndAcknowledgement_FirstCommitWinsWithoutPartialDeadlineWrites(bool acknowledgementWins)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = deadline.Token;
        var database = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var connection = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), database, hasExpectedDatabaseEnvVar: true));
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(connection.ConnectionString).Options;
        await using var seed = new GamingCafeDbContext(options);
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(seed, database!, connection.Host, connection.Port, connection.Username, ct);

        var expiry = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var device = new Device { DeviceCode = $"R-{Guid.NewGuid():N}"[..18], DisplayName = "Acknowledgement race fixture" };
        var actor = new User { Username = $"race-{Guid.NewGuid():N}", PasswordHash = "unused" };
        var command = new DeviceCommand
        {
            DeviceId = device.Id, RequestedBy = actor.Id, CommandType = "GET_STATUS", CommandStatus = "DISPATCHED",
            RequestedAt = expiry.AddMinutes(-2), DispatchedAt = expiry.AddMinutes(-1), ExpiresAt = expiry
        };
        seed.AddRange(device, actor, command);
        await seed.SaveChangesAsync(ct);

        var barrier = new DeadlineSaveBarrier();
        var sweepOptions = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(connection.ConnectionString)
            .AddInterceptors(barrier).Options;
        await using var sweepDb = new GamingCafeDbContext(sweepOptions);
        var sweep = CommandLifecycleBackgroundService.ReconcileExpiredCommandsAsync(sweepDb, expiry, ct);
        try
        {
            await barrier.Reached.Task.WaitAsync(ct);
            var result = new CommandAckDto
            {
                CommandId = command.Id, DeviceId = device.Id, Status = "SUCCEEDED",
                ExecutedAtUtc = expiry.AddSeconds(-1)
            };
            if (acknowledgementWins)
            {
                Assert.True(await AcknowledgeAsync(result));
                barrier.Release.TrySetResult();
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => sweep);
            }
            else
            {
                barrier.Release.TrySetResult();
                await sweep;
                Assert.False(await AcknowledgeAsync(result));
            }

            Assert.Equal(acknowledgementWins, await AcknowledgeAsync(result));
            result.Status = "FAILED";
            Assert.False(await AcknowledgeAsync(result));
            result.Status = "SUCCEEDED";
            result.DeviceId = Guid.NewGuid();
            Assert.False(await AcknowledgeAsync(result));

            await using var restarted = new GamingCafeDbContext(options);
            await CommandLifecycleBackgroundService.ReconcileExpiredCommandsAsync(restarted, expiry, ct);
            var saved = await restarted.DeviceCommands.AsNoTracking().SingleAsync(row => row.Id == command.Id, ct);
            var expected = acknowledgementWins ? "SUCCEEDED" : "UNKNOWN";
            Assert.Equal(expected, saved.CommandStatus);
            var log = Assert.Single(await restarted.DeviceCommandLogs.Where(row => row.CommandId == command.Id).ToListAsync(ct));
            Assert.Equal(expected, log.EventType);
            var events = await restarted.NotificationOutbox.Where(row => row.EventType == "COMMAND_DEADLINE_OUTCOME").ToListAsync(ct);
            Assert.Equal(acknowledgementWins ? 0 : 1, events.Count(row =>
            {
                using var json = JsonDocument.Parse(row.PayloadJson);
                return json.RootElement.GetProperty("commandId").GetGuid() == command.Id;
            }));
        }
        finally
        {
            barrier.Release.TrySetResult();
            if (!sweep.IsCompleted) await sweep;
            await using var cleanup = new GamingCafeDbContext(options);
            await cleanup.DeviceCommandLogs.Where(row => row.CommandId == command.Id).ExecuteDeleteAsync();
            await cleanup.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM notification_outbox
                WHERE event_type = 'COMMAND_DEADLINE_OUTCOME' AND payload_json ->> 'commandId' = {command.Id.ToString()}
                """);
            await cleanup.DeviceCommands.Where(row => row.Id == command.Id).ExecuteDeleteAsync();
            await cleanup.Devices.Where(row => row.Id == device.Id).ExecuteDeleteAsync();
            await cleanup.Users.Where(row => row.Id == actor.Id).ExecuteDeleteAsync();
        }

        async Task<bool> AcknowledgeAsync(CommandAckDto ack)
        {
            await using var db = new GamingCafeDbContext(options);
            var service = new DeviceCommandService(new CommandRepository(db), new DeviceRepository(db),
                new LogRepository(db));
            return await service.AcknowledgeCommandAsync(ack, ct);
        }
    }

    private sealed class DeadlineSaveBarrier : SaveChangesInterceptor
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Reached.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return result;
        }
    }

    [Fact]
    public async Task Reconciliation_PersistsTruthfulOutcomeAndOneRefreshEvent_AndRollsBackTogether()
    {
        var database = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var connection = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), database, hasExpectedDatabaseEnvVar: true));
        await using var db = new GamingCafeDbContext(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseNpgsql(connection.ConnectionString).Options);
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, database!, connection.Host, connection.Port, connection.Username);
        await using var tx = await db.Database.BeginTransactionAsync();

        var now = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var device = new Device { DeviceCode = $"D-{Guid.NewGuid():N}"[..18], DisplayName = "Deadline fixture" };
        var actor = new User { Username = $"deadline-{Guid.NewGuid():N}", PasswordHash = "unused" };
        DeviceCommand Create(string status, DateTime expires) => new()
        {
            DeviceId = device.Id,
            RequestedBy = actor.Id,
            CommandType = "GET_STATUS",
            CommandStatus = status,
            RequestedAt = now.AddMinutes(-2),
            DispatchedAt = status == "PENDING" ? null : now.AddMinutes(-1),
            ExpiresAt = expires
        };

        var queued = Create("PENDING", now);
        var attempted = Create("DISPATCHED", now);
        var later = Create("PENDING", now.AddMinutes(1));
        var settled = Create("SUCCEEDED", now);
        db.Add(device);
        db.Add(actor);
        db.AddRange(queued, attempted, later, settled);
        await db.SaveChangesAsync();
        await tx.CreateSavepointAsync("before_deadline");

        await CommandLifecycleBackgroundService.ReconcileExpiredCommandsAsync(db, now, default);
        await CommandLifecycleBackgroundService.ReconcileExpiredCommandsAsync(db, now, default);
        await VerifyAsync("EXPIRED", "UNKNOWN", outcomesPersisted: true);

        await tx.RollbackToSavepointAsync("before_deadline");
        db.ChangeTracker.Clear();
        await VerifyAsync("PENDING", "DISPATCHED", outcomesPersisted: false);

        async Task VerifyAsync(string queuedStatus, string attemptedStatus, bool outcomesPersisted)
        {
            var commands = await db.DeviceCommands.AsNoTracking().Where(c => c.DeviceId == device.Id)
                .ToDictionaryAsync(c => c.Id);
            Assert.Equal(queuedStatus, commands[queued.Id].CommandStatus);
            Assert.Equal(attemptedStatus, commands[attempted.Id].CommandStatus);
            Assert.Equal("PENDING", commands[later.Id].CommandStatus);
            Assert.Equal("SUCCEEDED", commands[settled.Id].CommandStatus);
            Assert.Equal(outcomesPersisted ? now : (DateTime?)null, commands[queued.Id].CompletedAt);
            Assert.Equal(outcomesPersisted ? now : (DateTime?)null, commands[attempted.Id].CompletedAt);

            var ids = commands.Keys.ToArray();
            var logs = await db.DeviceCommandLogs.AsNoTracking().Where(log => ids.Contains(log.CommandId))
                .ToDictionaryAsync(log => log.CommandId, log => log.EventType);
            var events = await db.NotificationOutbox.AsNoTracking()
                .Where(row => row.EventType == "COMMAND_DEADLINE_OUTCOME")
                .ToListAsync();
            var eventIds = new List<Guid>();
            foreach (var row in events)
            {
                using var json = JsonDocument.Parse(row.PayloadJson);
                if (json.RootElement.GetProperty("deviceId").GetGuid() != device.Id) continue;
                Assert.Equal($"AdminBranch:{device.BranchId:D}", row.TargetGroup);
                Assert.Equal("CommandAcknowledged", row.MethodName);
                eventIds.Add(json.RootElement.GetProperty("commandId").GetGuid());
            }
            if (outcomesPersisted)
            {
                Assert.Equal(2, logs.Count);
                Assert.Equal("EXPIRED", logs[queued.Id]);
                Assert.Equal("UNKNOWN", logs[attempted.Id]);
                Assert.Equal(new[] { queued.Id, attempted.Id }.Order(), eventIds.Order());
            }
            else
            {
                Assert.Empty(logs);
                Assert.Empty(eventIds);
            }
        }
    }
}
