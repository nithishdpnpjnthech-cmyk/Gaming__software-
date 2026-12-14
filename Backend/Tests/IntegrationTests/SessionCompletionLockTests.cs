using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.BackgroundServices;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class SessionCompletionLockTests : IAsyncLifetime
{
    private readonly Mock<IHubContext<AgentHub>> _hub = new();
    private readonly ConcurrentQueue<SessionCompletionLockDto> _deliveries = new();
    private readonly List<string> _connections = [];
    private readonly Mock<DbTransactionInterceptor> _claimInterceptor = new() { CallBase = true };
    private WebApplicationFactory<Program> _factory = null!;
    private User _admin = null!;
    private Device _device = null!;
    private bool _failSend;

    public async Task InitializeAsync()
    {
        var proxy = new Mock<ISingleClientProxy>();
        proxy.Setup(p => p.SendCoreAsync(It.IsAny<string>(), It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Returns<string, object?[], CancellationToken>((name, args, _) =>
            {
                if (name != SessionCompletionLockDispatcher.MethodName) return Task.CompletedTask;
                _deliveries.Enqueue(Assert.IsType<SessionCompletionLockDto>(Assert.Single(args)));
                return _failSend ? Task.FromException(new IOException("Synthetic send failure")) : Task.CompletedTask;
            });
        var clients = new Mock<IHubClients>();
        clients.Setup(c => c.Group(It.IsAny<string>())).Returns(proxy.Object);
        clients.Setup(c => c.Client(It.IsAny<string>())).Returns(proxy.Object);
        _hub.SetupGet(h => h.Clients).Returns(clients.Object);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.ConfigureServices(services =>
            {
                services.RemoveAll<IHostedService>();
                services.AddSingleton(_hub.Object);
                services.ConfigureDbContext<GamingCafeDbContext>(options => options.AddInterceptors(_claimInterceptor.Object));
            });
        });
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var target = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, expected!, target.Host, target.Port, target.Username);
        _admin = new User { Username = $"lock-{Guid.NewGuid():N}", PasswordHash = "unused" };
        _device = new Device { DeviceCode = $"LK-{Guid.NewGuid():N}"[..18], DisplayName = "Lock retry PC", RegistrationStatus = "APPROVED" };
        db.AddRange(_admin, _device);
        await db.SaveChangesAsync();
        await IntegrationTestUser.AttachRoleAsync(db, _admin, "ADMIN");
        await scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>().SetSettingValueAsync("billing.tax_percent", "18");
        await scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>().SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
    }

    [Fact]
    public async Task OfflineAndFailedDispatchSurviveWorkerRecreationAndReplaySameCommandId()
    {
        var session = await StartAsync();
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        await NewDispatcher().DispatchDueAsync(default);
        var offline = await ReadCommandAsync(session.Id);
        Assert.Equal("PENDING", offline.CommandStatus);
        Assert.Equal(0, offline.CompletionDispatchAttempts);
        Assert.Empty(_deliveries);
        Assert.Equal("UNKNOWN", await ReadObservedAsync());

        var connectionId = await ConnectAsync(ready: false);
        await MakeDueAsync(offline.Id);
        await NewDispatcher().DispatchDueAsync(default);
        Assert.Empty(_deliveries);
        Assert.Equal(0, (await ReadCommandAsync(session.Id)).CompletionDispatchAttempts);
        Assert.True(_factory.Services.GetRequiredService<DeviceConnectionTracker>().Add(connectionId, _device.Id));
        _failSend = true;
        await MakeDueAsync(offline.Id);
        await Task.WhenAll(NewDispatcher().DispatchDueAsync(default), NewDispatcher().DispatchDueAsync(default));
        var failed = await ReadCommandAsync(session.Id);
        Assert.Equal(1, failed.CompletionDispatchAttempts);
        Assert.Contains("retry", failed.ErrorMessage);
        Assert.True(failed.CompletionNextAttemptUtc > failed.DispatchedAt);
        Assert.Equal(offline.Id, Assert.Single(_deliveries).CommandId);

        _failSend = false;
        await MakeDueAsync(offline.Id);
        await NewDispatcher().DispatchDueAsync(default);
        Assert.Equal(2, (await ReadCommandAsync(session.Id)).CompletionDispatchAttempts);
        Assert.All(_deliveries, delivery => Assert.Equal(offline.Id, delivery.CommandId));

        using var scope = _factory.Services.CreateScope();
        var commandService = scope.ServiceProvider.GetRequiredService<IDeviceCommandService>();
        Assert.True(await commandService.AcknowledgeCommandAsync(new CommandAckDto
        {
            CommandId = offline.Id, DeviceId = _device.Id, Status = "UNKNOWN", ErrorMessage = "Physical state unconfirmed."
        }));
        Assert.Equal("UNKNOWN", (await ReadCommandAsync(session.Id)).CommandStatus);
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var finalization = await db.Set<SessionInvoiceFinalization>().SingleAsync(f => f.SessionId == session.Id);
        Assert.Equal(offline.Id, finalization.CorrelationId);
        Assert.Equal(1, await db.SessionInvoices.CountAsync(i => i.SessionId == session.Id));
        Assert.Equal(0, await db.SessionPayments.CountAsync(p => p.SessionId == session.Id));
        Assert.Equal(1, await db.SessionEvents.CountAsync(e => e.SessionId == session.Id && e.EventType == "SESSION_TERMINATED"));
        Assert.Equal("UNKNOWN", await ReadObservedAsync());
    }

    [Fact]
    public async Task ObservedSuccessRequiresCurrentEvidenceAndRollsBackWithItsTransaction()
    {
        var session = await StartAsync();
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        var epoch = await ConnectAsync();
        await NewDispatcher().DispatchDueAsync(default);
        var delivered = Assert.Single(_deliveries);
        var ack = new CommandAckDto
        {
            CommandId = delivered.CommandId, DeviceId = _device.Id, SessionId = session.Id,
            DeviceRevision = delivered.DeviceRevision, SessionRevision = delivered.SessionRevision,
            Status = "SUCCEEDED", ObservedKioskState = "LOCKED", ObservationEpoch = epoch,
            ObservedAtUtc = DateTime.UtcNow
        };

        async Task<bool> AcceptAsync()
        {
            using var scope = _factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<IDeviceCommandService>().AcknowledgeCommandAsync(ack);
        }

        ack.ObservationEpoch = "retired-generation";
        Assert.False(await AcceptAsync());
        ack.ObservationEpoch = epoch;
        ack.SessionRevision = delivered.SessionRevision + 1;
        Assert.False(await AcceptAsync());
        ack.SessionRevision = delivered.SessionRevision;
        var observedAt = ack.ObservedAtUtc;
        ack.ObservedAtUtc = null;
        Assert.False(await AcceptAsync());
        ack.ObservedAtUtc = observedAt;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            Assert.True(await scope.ServiceProvider.GetRequiredService<IDeviceCommandService>().AcknowledgeCommandAsync(ack));
            Assert.Equal("SUCCEEDED", (await db.DeviceCommands.AsNoTracking().SingleAsync(c => c.Id == delivered.CommandId)).CommandStatus);
            await transaction.RollbackAsync();
        }

        Assert.Equal("DISPATCHED", (await ReadCommandAsync(session.Id)).CommandStatus);
        Assert.Equal("UNKNOWN", await ReadObservedAsync());
        Assert.All(await Task.WhenAll(AcceptAsync(), AcceptAsync()), accepted => Assert.True(accepted));
        ack.Status = "FAILED";
        Assert.False(await AcceptAsync());
        Assert.Equal("LOCKED", await ReadObservedAsync());

        using var verificationScope = _factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Equal(1, await verificationDb.DeviceCommandLogs.CountAsync(l => l.CommandId == delivered.CommandId && l.EventType == "SUCCEEDED"));
        var observations = await verificationDb.NotificationOutbox.Where(n => n.MethodName == "KioskStateUpdated")
            .Select(n => n.PayloadJson).ToListAsync();
        Assert.Single(observations, payload => payload.Contains(_device.Id.ToString(), StringComparison.Ordinal));
        Assert.Equal(1, await verificationDb.Set<SessionInvoiceFinalization>().CountAsync(f => f.SessionId == session.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KnownUnsentClaimDoesNotConsumeTransportAttempt(bool replaceGeneration)
    {
        var session = await StartAsync();
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        var original = await ReadCommandAsync(session.Id);
        var generation = await ConnectAsync();
        var tracker = _factory.Services.GetRequiredService<DeviceConnectionTracker>();
        var remainingChanges = 0;

        _claimInterceptor
            .Setup(i => i.TransactionCommittedAsync(It.IsAny<DbTransaction>(), It.IsAny<TransactionEndEventData>(),
                It.IsAny<CancellationToken>()))
            .Returns<DbTransaction, TransactionEndEventData, CancellationToken>(async (_, data, _) =>
            {
                if (remainingChanges == 0 || data.Context?.ChangeTracker.Entries<DeviceCommand>()
                        .Any(e => e.Entity.Id == original.Id && e.Entity.CommandStatus == "DISPATCHED") != true)
                    return;

                remainingChanges--;
                Assert.True(tracker.Remove(generation, out _));
                if (replaceGeneration)
                    generation = await ConnectAsync();
            });

        for (var skip = 0; skip < 6; skip++)
        {
            await MakeDueAsync(original.Id);
            remainingChanges = 1;
            var beforeDispatch = DateTime.UtcNow;
            await NewDispatcher().DispatchDueAsync(default);

            Assert.Equal(0, remainingChanges);
            Assert.Empty(_deliveries);
            var skipped = await ReadCommandAsync(session.Id);
            Assert.Equal(0, skipped.CompletionDispatchAttempts);
            Assert.Equal("PENDING", skipped.CommandStatus);
            Assert.Null(skipped.DispatchedAt);
            Assert.Contains("skipped", skipped.ErrorMessage);
            Assert.Equal(original.ExpiresAt, skipped.ExpiresAt);
            Assert.True(skipped.CompletionNextAttemptUtc > beforeDispatch);
            if (!replaceGeneration)
                Assert.True(tracker.Add(generation, _device.Id));
        }

        await MakeDueAsync(original.Id);
        await Task.WhenAll(NewDispatcher().DispatchDueAsync(default), NewDispatcher().DispatchDueAsync(default));
        Assert.Equal(original.Id, Assert.Single(_deliveries).CommandId);
        Assert.Equal(1, (await ReadCommandAsync(session.Id)).CompletionDispatchAttempts);
    }

    [Theory]
    [InlineData("acknowledgement")]
    [InlineData("newer-attempt")]
    [InlineData("supersession")]
    [InlineData("maintenance")]
    public async Task KnownUnsentClaimPreservesConcurrentChanges(string change)
    {
        var session = await StartAsync();
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        var original = await ReadCommandAsync(session.Id);
        var generation = await ConnectAsync();
        var changeApplied = false;

        _claimInterceptor
            .Setup(i => i.TransactionCommittedAsync(It.IsAny<DbTransaction>(), It.IsAny<TransactionEndEventData>(),
                It.IsAny<CancellationToken>()))
            .Returns<DbTransaction, TransactionEndEventData, CancellationToken>(async (_, data, ct) =>
            {
                if (changeApplied || data.Context?.ChangeTracker.Entries<DeviceCommand>()
                        .Any(e => e.Entity.Id == original.Id && e.Entity.CommandStatus == "DISPATCHED") != true)
                    return;

                changeApplied = true;
                using var scope = _factory.Services.CreateScope();
                switch (change)
                {
                    case "acknowledgement":
                        var service = scope.ServiceProvider.GetRequiredService<IDeviceCommandService>();
                        Assert.True(await service.AcknowledgeCommandAsync(new CommandAckDto
                        {
                            CommandId = original.Id, DeviceId = _device.Id, Status = "SUCCEEDED",
                            ObservedKioskState = "LOCKED", ObservationEpoch = generation, ObservedAtUtc = DateTime.UtcNow
                        }, ct));
                        break;
                    case "newer-attempt":
                        await MakeDueAsync(original.Id);
                        await NewDispatcher().DispatchDueAsync(ct);
                        break;
                    case "supersession":
                        var newer = await StartAsync();
                        Assert.NotEqual(session.Id, newer.Id);
                        break;
                    case "maintenance":
                        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
                        await db.Devices.Where(d => d.Id == _device.Id)
                            .ExecuteUpdateAsync(set => set.SetProperty(d => d.IsMaintenance, true), ct);
                        break;
                }
            });

        await NewDispatcher().DispatchDueAsync(default);

        Assert.True(changeApplied);
        var current = await ReadCommandAsync(session.Id);
        if (change == "newer-attempt")
        {
            Assert.Equal(original.Id, Assert.Single(_deliveries).CommandId);
            Assert.Equal("DISPATCHED", current.CommandStatus);
            Assert.Equal(2, current.CompletionDispatchAttempts);
            return;
        }

        Assert.Empty(_deliveries);
        if (change == "acknowledgement")
        {
            Assert.Equal("SUCCEEDED", current.CommandStatus);
            Assert.Equal(1, current.CompletionDispatchAttempts);
            Assert.Equal("LOCKED", await ReadObservedAsync());
            return;
        }

        if (change == "maintenance")
            Assert.Equal(0, current.CompletionDispatchAttempts);
        await MakeDueAsync(original.Id);
        await NewDispatcher().DispatchDueAsync(default);
        var settled = await ReadCommandAsync(session.Id);
        Assert.Equal(change == "maintenance" ? "REJECTED" : "CANCELLED", settled.CommandStatus);
        Assert.Empty(_deliveries);
    }

    [Fact]
    public async Task RecreatedRealtimeHostDeliversCompletionLockAfterAgentConnects()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = timeout.Token;
        var thumbprint = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        using (var seed = _factory.Services.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            db.DeviceCredentials.Add(new DeviceCredential { DeviceId = _device.Id, CertificateThumbprint = thumbprint, CredentialStatus = "ACTIVE" });
            await db.SaveChangesAsync(ct);
        }
        var session = await StartAsync();
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id, ct: ct));
        var pending = await ReadCommandAsync(session.Id);
        Assert.Equal("PENDING", pending.CommandStatus);

        using var secondHost = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            host.ConfigureServices(services => services.RemoveAll<IHostedService>()));
        var tokens = secondHost.Services.GetRequiredService<IJwtTokenService>();
        await using var agent = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => secondHost.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(tokens.GenerateDeviceToken(_device, thumbprint));
        }).Build();
        var scopedMessage = new TaskCompletionSource<SessionCompletionLockDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = agent.On<SessionCompletionLockDto>(SessionCompletionLockDispatcher.MethodName,
            command => { scopedMessage.TrySetResult(command); });
        var legacyLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var legacy = agent.On<DeviceCommandDto>("ReceiveCommand", command =>
        {
            if (command.CommandId == pending.Id) legacyLock.TrySetResult();
        });
        await agent.StartAsync(ct);
        var idle = await agent.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", ct);
        await agent.InvokeAsync("ReplayOutstandingCommands", ct);
        await secondHost.Services.GetRequiredService<SessionCompletionLockDispatcher>().DispatchDueAsync(ct);
        var delivered = await scopedMessage.Task.WaitAsync(ct);
        Assert.Equal(pending.Id, delivered.CommandId);
        Assert.Equal(session.Id, delivered.SessionId);
        Assert.Equal(idle.DeviceRevision, delivered.DeviceRevision);
        Assert.Null(idle.Session);
        Assert.False(legacyLock.Task.IsCompleted);
        await agent.InvokeAsync("AcknowledgeCommand", new CommandAckDto
        {
            CommandId = delivered.CommandId, DeviceId = _device.Id,
            Status = "UNKNOWN", ErrorMessage = "Test harness did not observe a physical workstation."
        }, ct);
        Assert.Equal("UNKNOWN", (await ReadCommandAsync(session.Id)).CommandStatus);
    }

    [Fact]
    public async Task SupersededLockIsNotSentEvenAfterTheNewerSessionEnds()
    {
        var first = await StartAsync();
        await UseSessions(s => s.EndSessionAsync(first.Id, _admin.Id));
        var old = await ReadCommandAsync(first.Id);
        var newer = await StartAsync();
        await UseSessions(s => s.CancelSessionAsync(newer.Id, _admin.Id));
        var current = await ReadCommandAsync(newer.Id);
        Assert.True(current.CompletionDeviceRevision > old.CompletionDeviceRevision);
        await ConnectAsync();
        await NewDispatcher().DispatchDueAsync(default);
        Assert.Equal("CANCELLED", (await ReadCommandAsync(first.Id)).CommandStatus);
        Assert.DoesNotContain(_deliveries, command => command.CommandId == old.Id);
        Assert.Contains(_deliveries, command => command.CommandId == current.Id);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        Assert.Equal("CANCELLED", (await db.SessionInvoices.SingleAsync(i => i.SessionId == newer.Id)).InvoiceStatus);
        var repo = scope.ServiceProvider.GetRequiredService<ICommandRepository>();
        Assert.DoesNotContain(await repo.GetPendingCommandsForDeviceAsync(_device.Id), c => c.Id == current.Id);
        Assert.DoesNotContain(await repo.GetUnresolvedCommandsForDeviceAsync(_device.Id), c => c.Id == current.Id);
    }

    [Fact]
    public async Task CompetingExpiryEndAndCancellationFinalizeOnceAndExhaustionIsVisible()
    {
        var session = await StartAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var deadline = DateTime.UtcNow.AddMinutes(-1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE gaming_sessions SET start_time_utc = {deadline.AddHours(-1)}, end_time_utc = {deadline},
                created_by_user_id = NULL WHERE id = {session.Id}
            """);
        await Task.WhenAll(
            UseSessions(async s => { await s.SyncSessionTimersAsync(); return true; }),
            UseSessions(async s =>
            {
                try { await s.EndSessionAsync(session.Id, _admin.Id); }
                catch (SessionConflictException) { }
                return true;
            }),
            UseSessions(async s =>
            {
                try { await s.CancelSessionAsync(session.Id, _admin.Id); }
                catch (SessionConflictException) { }
                return true;
            }));
        var command = await ReadCommandAsync(session.Id);
        var terminal = await db.SessionEvents.SingleAsync(e => e.SessionId == session.Id &&
            (e.EventType == "SESSION_TERMINATED" || e.EventType == "SESSION_EXPIRED" || e.EventType == "SESSION_CANCELLED"));
        var finalization = await db.Set<SessionInvoiceFinalization>().SingleAsync(f => f.SessionId == session.Id);
        Assert.Equal(terminal.Id, finalization.SessionEventId);
        Assert.Equal(command.Id, finalization.CorrelationId);
        Assert.Equal(1, await db.SessionInvoices.CountAsync(i => i.SessionId == session.Id));
        await ConnectAsync();
        _failSend = true;
        for (var i = 0; i < 6; i++)
        {
            await MakeDueAsync(command.Id);
            await NewDispatcher().DispatchDueAsync(default);
        }
        var exhausted = await ReadCommandAsync(session.Id);
        Assert.Equal(5, exhausted.CompletionDispatchAttempts);
        Assert.Equal("UNKNOWN", exhausted.CommandStatus);
        Assert.Contains("exhausted", exhausted.ErrorMessage);
        Assert.Equal(5, _deliveries.Count);
        Assert.True(await db.NotificationOutbox.AnyAsync(outcome => outcome.EventType == "SESSION_COMPLETION_LOCK_OUTCOME" &&
            outcome.TargetGroup.StartsWith("AdminBranch:")));
    }

    [Fact]
    public async Task NaturalExpiryWithoutActorQueuesLockAndMaintenancePreventsDelivery()
    {
        var session = await StartAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var deadline = DateTime.UtcNow.AddMinutes(-1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE gaming_sessions SET start_time_utc = {deadline.AddHours(-1)}, end_time_utc = {deadline},
                created_by_user_id = NULL WHERE id = {session.Id}
            """);
        await UseSessions(async service => { await service.SyncSessionTimersAsync(); return true; });
        var queued = await ReadCommandAsync(session.Id);
        Assert.Null(queued.RequestedBy);
        Assert.Equal("PENDING", queued.CommandStatus);
        var completed = await db.GamingSessions.SingleAsync(s => s.Id == session.Id);
        Assert.Equal("COMPLETED", completed.SessionStatus);
        Assert.InRange((deadline - completed.ActualEndTimeUtc!.Value).Ticks, 0, 9);
        var finalization = await db.Set<SessionInvoiceFinalization>().SingleAsync(f => f.SessionId == session.Id);
        Assert.Null(finalization.ActorUserId);
        Assert.Equal("Session duration expired", finalization.Reason);
        Assert.Equal(completed.ActualEndTimeUtc, finalization.CompletedAtUtc);
        Assert.True(finalization.FinalizedAtUtc > finalization.CompletedAtUtc);
        await db.Devices.Where(d => d.Id == _device.Id).ExecuteUpdateAsync(set => set.SetProperty(d => d.IsMaintenance, true));
        await ConnectAsync();
        await NewDispatcher().DispatchDueAsync(default);
        var rejected = await ReadCommandAsync(session.Id);
        Assert.Equal("REJECTED", rejected.CommandStatus);
        Assert.Equal(0, rejected.CompletionDispatchAttempts);
        Assert.Empty(_deliveries);
    }

    [Fact]
    public async Task FailedIntentInsertRollsBackCommercialCancellation()
    {
        var session = await StartAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        // Reject inserts only for this synthetic fixture. PostgreSQL rolls back
        // the previously written session, invoices, events and audit together.
        var constraint = $"reject_task5_{Guid.NewGuid():N}";
        var create = $"ALTER TABLE device_commands ADD CONSTRAINT {constraint} CHECK (completion_session_id IS DISTINCT FROM '{session.Id:D}')";
        var drop = $"ALTER TABLE device_commands DROP CONSTRAINT {constraint}";
        await db.Database.ExecuteSqlRawAsync(create);
        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => UseSessions(s => s.CancelSessionAsync(session.Id, _admin.Id)));
            Assert.Equal("ACTIVE", (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == session.Id)).SessionStatus);
            Assert.Equal("ISSUED", (await db.SessionInvoices.SingleAsync(i => i.SessionId == session.Id)).InvoiceStatus);
            Assert.False(await db.SessionEvents.AnyAsync(e => e.SessionId == session.Id && e.EventType == "SESSION_CANCELLED"));
            Assert.False(await db.AuditLogs.AnyAsync(a => a.TargetId == session.Id && a.Action == "SESSION_CANCELLED"));
            Assert.False(await db.DeviceCommands.AnyAsync(c => c.CompletionSessionId == session.Id));
            Assert.False(await db.Set<SessionInvoiceFinalization>().AnyAsync(f => f.SessionId == session.Id));
        }
        finally { await db.Database.ExecuteSqlRawAsync(drop); }
        await UseSessions(s => s.CancelSessionAsync(session.Id, _admin.Id));
        Assert.Equal("PENDING", (await ReadCommandAsync(session.Id)).CommandStatus);
    }

    [Theory]
    [InlineData("ISSUED")]
    [InlineData("PARTIALLY_PAID")]
    [InlineData("PAID")]
    public async Task EarlyEndPreservesStartAndExtensionInvoicesAndConfirmedLedger(string status)
    {
        var session = await StartAsync();
        await UseSessions(s => s.ExtendSessionAsync(session.Id, new ExtendSessionRequestDto { AdditionalMinutes = 30 }, _admin.Id));
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
        var first = await db.SessionInvoices.AsNoTracking().Where(i => i.SessionId == session.Id)
            .OrderBy(i => i.CreatedAtUtc).FirstAsync();
        if (status != "ISSUED")
        {
            var amount = status == "PAID" ? first.TotalAmount : 1m;
            await billing.ConfirmCashAsync(first.Id, amount, Guid.NewGuid().ToString(), _admin.Id, default, allowPartial: true);
            await Assert.ThrowsAsync<SessionConflictException>(() => UseSessions(s => s.CancelSessionAsync(session.Id, _admin.Id)));
            Assert.False(await db.Set<SessionInvoiceFinalization>().AnyAsync(f => f.SessionId == session.Id));
        }
        var before = await ReadLedgerAsync(db, session.Id);
        var ended = await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id, "EARLY_TEST_END"));
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        Assert.True(ended.ActualEndTimeUtc < ended.EndTimeUtc);
        Assert.Equal(before, await ReadLedgerAsync(db, session.Id));
        Assert.Equal(status, await db.SessionInvoices.Where(i => i.Id == first.Id).Select(i => i.InvoiceStatus).SingleAsync());
        var finalization = await db.Set<SessionInvoiceFinalization>().SingleAsync(f => f.SessionId == session.Id);
        Assert.Equal("EARLY_TEST_END", finalization.Reason);
        Assert.Equal("COMPLETED", finalization.TerminalStatus);
        Assert.Equal(_admin.Id, finalization.ActorUserId);
        Assert.Equal(2, finalization.InvoiceIds.Length);
        var eventIds = await db.SessionEvents.Where(e => e.SessionId == session.Id && e.EventType == "SESSION_TERMINATED")
            .Select(e => e.Id).ToArrayAsync();
        Assert.Equal(finalization.SessionEventId, Assert.Single(eventIds));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompletionCanRaceAuthorizedCashSettlementWithoutRepeatingIt(bool refund)
    {
        var session = await StartAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == session.Id);
        if (refund)
            await scope.ServiceProvider.GetRequiredService<BillingService>()
                .ConfirmCashAsync(invoice.Id, invoice.TotalAmount, Guid.NewGuid().ToString(), _admin.Id, default);
        var key = Guid.NewGuid().ToString();
        async Task<SessionPayment> SettleAsync()
        {
            using var attempt = _factory.Services.CreateScope();
            var service = attempt.ServiceProvider.GetRequiredService<BillingService>();
            return refund
                ? await service.ConfirmCashRefundAsync(invoice.Id, invoice.TotalAmount, key, _admin.Id, default)
                : await service.ConfirmCashAsync(invoice.Id, invoice.TotalAmount, key, _admin.Id, default);
        }
        async Task EndAsync() => await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        var outcomes = await Task.WhenAll(Record.ExceptionAsync(EndAsync), Record.ExceptionAsync(() => SettleAsync()));
        Assert.True(outcomes[0] is null or SessionConflictException);
        Assert.True(outcomes[1] is null or InvalidOperationException);
        await EndAsync();
        var payment = await SettleAsync();
        Assert.Equal(payment.Id, (await SettleAsync()).Id);
        Assert.Equal(refund ? -invoice.TotalAmount : invoice.TotalAmount, payment.Amount);
        Assert.Equal(1, await db.Set<SessionInvoiceFinalization>().CountAsync(f => f.SessionId == session.Id));
        Assert.Equal(invoice.TotalAmount, await db.SessionInvoices.Where(i => i.Id == invoice.Id).Select(i => i.TotalAmount).SingleAsync());
        Assert.Equal(refund ? 2 : 1, await db.SessionTransactions.CountAsync(p => p.SessionId == session.Id));
        Assert.Equal(refund ? "REFUNDED" : "PAID", await db.SessionInvoices.Where(i => i.Id == invoice.Id).Select(i => i.InvoiceStatus).SingleAsync());
    }

    private static Task<string> ReadLedgerAsync(GamingCafeDbContext db, Guid session) => db.Database.SqlQuery<string>($"""
        SELECT jsonb_build_object(
            'invoices', (SELECT jsonb_agg(to_jsonb(i) ORDER BY id) FROM session_invoices i WHERE session_id = {session}),
            'payments', (SELECT jsonb_agg(to_jsonb(p) ORDER BY id) FROM session_payments p WHERE session_id = {session}),
            'ledger', (SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM session_transactions t WHERE session_id = {session})
        )::text AS "Value"
        """).SingleAsync();

    [Fact]
    public async Task CloseoutNeverGrantsPaymentOrRefundAuthorization()
    {
        var session = await StartAsync();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var invoice = await db.SessionInvoices.AsNoTracking().SingleAsync(i => i.SessionId == session.Id);
        await scope.ServiceProvider.GetRequiredService<BillingService>()
            .ConfirmCashAsync(invoice.Id, invoice.TotalAmount, Guid.NewGuid().ToString(), _admin.Id, default);
        await UseSessions(s => s.EndSessionAsync(session.Id, _admin.Id));
        var ledger = await ReadLedgerAsync(db, session.Id);
        using var anonymous = _factory.CreateClient();
        using var staff = _factory.CreateClient();
        var jwt = _factory.Services.GetRequiredService<IJwtTokenService>();
        var staffUser = await IntegrationTestUser.CreateAsync(db, "STAFF");
        staff.DefaultRequestHeaders.Authorization = new("Bearer", jwt.GenerateUserToken(staffUser, ["STAFF"], []));
        var body = new { amount = invoice.TotalAmount, idempotencyKey = Guid.NewGuid().ToString() };
        using var noPayment = await anonymous.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/cash-confirmations", body);
        using var noRefund = await staff.PostAsJsonAsync($"/api/billing/invoices/{invoice.Id}/cash-refunds", body);
        Assert.Equal(HttpStatusCode.Unauthorized, noPayment.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, noRefund.StatusCode);
        Assert.Equal(ledger, await ReadLedgerAsync(db, session.Id));
        Assert.Equal(1, await db.Set<SessionInvoiceFinalization>().CountAsync(f => f.SessionId == session.Id));
    }

    private async Task<string> ConnectAsync(bool ready = true)
    {
        var id = Guid.NewGuid().ToString();
        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.ConnectionId).Returns(id);
        var connections = _factory.Services.GetRequiredService<AgentConnections>();
        connections.Add(_device.Id, context.Object);
        Assert.True(connections.Authorize(id));
        _connections.Add(id);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var status = await db.DeviceStatuses.FindAsync(_device.Id);
        if (status is null)
        {
            status = new DeviceStatus { DeviceId = _device.Id };
            db.DeviceStatuses.Add(status);
        }
        status.ObservationEpoch = id;
        await db.SaveChangesAsync();
        if (ready)
            Assert.True(_factory.Services.GetRequiredService<DeviceConnectionTracker>().Add(id, _device.Id));
        return id;
    }

    private SessionCompletionLockDispatcher NewDispatcher() => new(
        _factory.Services.GetRequiredService<IServiceScopeFactory>(), _factory.Services.GetRequiredService<AgentConnections>(),
        _hub.Object, NullLogger<SessionCompletionLockDispatcher>.Instance);

    private Task<GamingSessionDto> StartAsync() => UseSessions(s => s.StartSessionAsync(
        new StartSessionRequestDto { DeviceId = _device.Id, CustomerName = "Lock intent fixture", DurationMinutes = 60 }, _admin.Id));

    private async Task<T> UseSessions<T>(Func<IGamingSessionService, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<IGamingSessionService>());
    }

    private async Task<DeviceCommand> ReadCommandAsync(Guid session)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().DeviceCommands.AsNoTracking()
            .SingleAsync(c => c.CompletionSessionId == session);
    }

    private async Task MakeDueAsync(Guid id)
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().DeviceCommands.Where(c => c.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.CompletionNextAttemptUtc, DateTime.UtcNow.AddSeconds(-1)));
    }

    private async Task<string> ReadObservedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().Devices.Where(d => d.Id == _device.Id)
            .Select(d => d.ObservedKioskState).SingleAsync();
    }

    public async Task DisposeAsync()
    {
        var connections = _factory.Services.GetRequiredService<AgentConnections>();
        foreach (var id in _connections) connections.Remove(id);
        await _factory.DisposeAsync();
    }
}
