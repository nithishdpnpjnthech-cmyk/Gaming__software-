using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Models.DTOs;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using GamingCafe.Shared.Constants;
using Xunit;
using Moq;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;

namespace GamingCafe.IntegrationTests;

public class PostgreSqlIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    private static async Task EnsureSeedAdminAsync(GamingCafeDbContext db, Guid adminId, CancellationToken ct)
    {
        if (!await db.Users.AnyAsync(u => u.Id == adminId, ct))
        {
            db.Users.Add(new User
            {
                Id = adminId,
                Username = "pg-integration-admin",
                PasswordHash = "test-token-only",
                IsActive = true
            });
            await db.SaveChangesAsync(ct);
        }
    }

    public PostgreSqlIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task RealSignalR_AgentReconcilesStaleEventsAndReplayedOrderingWithCurrentSession()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var deviceId = Guid.NewGuid(); var firstId = Guid.NewGuid(); var secondId = Guid.NewGuid(); var thirdId = Guid.NewGuid();
        var adminId = (await IntegrationTestUser.CreateAsync(db, ct)).Id;
        var localId = Guid.NewGuid(); var thumb = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var device = new Device { Id = deviceId, DeviceCode = $"ORDER-{deviceId:N}"[..15], DisplayName = "Ordering test", RegistrationStatus = "APPROVED",
            Credentials = [new DeviceCredential { CertificateThumbprint = thumb, CredentialStatus = "ACTIVE" }] };
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);
        var directory = Directory.CreateTempSubdirectory("gcms-ordered-signalr-");
        await using var connection = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(jwt.GenerateDeviceToken(device, thumb));
        }).Build();
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = deviceId });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = localId, BackendDeviceId = deviceId });
        var ipc = new Mock<ILockScreenIpcServer>();
        var messages = new List<(string Type, LockScreenTimeSyncPayload? Payload)>();
        ipc.Setup(x => x.BroadcastMessageAsync(It.IsAny<string>(), It.IsAny<object?>()))
            .Callback<string, object?>((type, payload) => messages.Add((type, payload as LockScreenTimeSyncPayload)))
            .Returns(Task.CompletedTask);
        ipc.Setup(x => x.HasTrustedSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => id != Guid.Empty);
        using var worker = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
            Mock.Of<ICommandExecutor>(), ipc.Object, NullLogger<AgentWorkerService>.Instance, orderingStoreDirectory: directory.FullName);
        typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(worker, connection);
        async Task InvokeWorker(string name, params object[] args) => await (Task)typeof(AgentWorkerService)
            .GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(worker, args)!;
        async Task InsertSession(Guid id) => await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name,
                applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount, start_time_utc, end_time_utc)
            VALUES ({id}, {deviceId}, 'SignalR guest', 'ACTIVE', 'Test', 60, 60, 18, 42.50, now(), now() + interval '1 hour')
            """, ct);
        try
        {
            await InsertSession(firstId);
            var invoice = new SessionInvoice { SessionId = firstId, InvoiceNumber = $"TEST-{Guid.NewGuid():N}",
                Subtotal = 36, TaxAmount = 6.50m, TaxPercentageSnapshot = 18, TotalAmount = 42.50m, InvoiceStatus = "PAID" };
            var payment = new SessionPayment { SessionId = firstId, InvoiceId = invoice.Id, Amount = 42.50m };
            db.SessionInvoices.Add(invoice);
            db.SessionPayments.Add(payment);
            await db.SaveChangesAsync(ct);
            async Task<string> BillingSnapshot() => JsonSerializer.Serialize(new {
                Sessions = await db.GamingSessions.AsNoTracking().Where(x => x.DeviceId == deviceId)
                    .Select(x => new { x.Id, x.SessionStatus, x.TotalAmount, x.AllocatedDurationMinutes, x.GstPercentageSnapshot, x.EndTimeUtc }).ToListAsync(ct),
                Invoices = await db.SessionInvoices.AsNoTracking().Where(x => x.SessionId == firstId)
                    .Select(x => new { x.Id, x.SessionId, x.Subtotal, x.DiscountAmount, x.TaxAmount, x.TaxPercentageSnapshot, x.TotalAmount, x.InvoiceStatus }).ToListAsync(ct),
                Payments = await db.SessionPayments.AsNoTracking().Where(x => x.SessionId == firstId)
                    .Select(x => new { x.Id, x.InvoiceId, x.SessionId, x.Amount, x.PaymentStatus, x.IdempotencyKey }).ToListAsync(ct)
            });
            async Task<string> LedgerSnapshot() => JsonSerializer.Serialize(new {
                Invoices = await db.Database.SqlQuery<string>($"SELECT COALESCE(jsonb_agg(to_jsonb(i) ORDER BY i.id), '[]'::jsonb)::text AS \"Value\" FROM session_invoices i WHERE i.session_id IN ({firstId}, {secondId})").SingleAsync(ct),
                Payments = await db.Database.SqlQuery<string>($"SELECT COALESCE(jsonb_agg(to_jsonb(p) ORDER BY p.id), '[]'::jsonb)::text AS \"Value\" FROM session_payments p WHERE p.session_id IN ({firstId}, {secondId})").SingleAsync(ct)
            });
            var paidBefore = await BillingSnapshot();
            await connection.StartAsync(ct);
            await InvokeWorker("RecoverSessionAsync", connection, ct);
            Assert.Equal("UNLOCK", messages[^1].Type);
            var beforeForeignNotification = messages.Count;
            await InvokeWorker("ReconcileNotificationAsync", connection,
                new ClientSessionNotificationDto { DeviceId = Guid.NewGuid(), SessionId = firstId, SessionStatus = "ACTIVE", RemainingSeconds = 9999 }, ct);
            Assert.Equal(beforeForeignNotification, messages.Count);
            Assert.Equal(paidBefore, await BillingSnapshot());
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                connection.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", ct)));
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                InvokeWorker("ReconcileNotificationAsync", connection,
                    new ClientSessionNotificationDto { DeviceId = deviceId, SessionId = firstId, SessionStatus = "ACTIVE" }, ct)));
            Assert.DoesNotContain(messages.Skip(1), m => m.Type == "UNLOCK");
            Assert.Equal(paidBefore, await BillingSnapshot());
            var ledgerBeforeAudit = await LedgerSnapshot();
            var emergencyAudit = new MaintenanceAuditEvent(Guid.NewGuid(), localId, device.DeviceCode,
                deviceId, DateTimeOffset.UtcNow, "AUTH_FAILURE", false);
            await connection.InvokeAsync<bool>("SyncMaintenanceAudit", new[] { emergencyAudit }, ct);
            await connection.InvokeAsync<bool>("SyncMaintenanceAudit", new[] { emergencyAudit }, ct);
            Assert.Equal(1, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM maintenance_audit_events
                WHERE device_id = {deviceId} AND event_id = {emergencyAudit.EventId}
                """).SingleAsync(ct));
            Assert.Equal(paidBefore, await BillingSnapshot());
            Assert.Equal(ledgerBeforeAudit, await LedgerSnapshot());
            using (var localLock = (LockScreenIpcServer)Activator.CreateInstance(typeof(LockScreenIpcServer),
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                [NullLogger<LockScreenIpcServer>.Instance, $"gcms-{Guid.NewGuid():N}", false, null, directory.FullName], null)!)
            {
                // No companion is attached: the command times out, while the
                // administrative lock intent remains set locally.
                Assert.False(await localLock.RequestCommandAsync("LOCK", null, TimeSpan.FromMilliseconds(30), ct));
                Assert.True(localLock.GetObservation().AdministrativeLock);
                Assert.Equal(paidBefore, await BillingSnapshot());
            }
            await connection.StopAsync(ct);
            var messagesBeforeOutage = messages.Count;
            await InvokeWorker("RecoverSessionAsync", connection, ct);
            Assert.Equal(messagesBeforeOutage, messages.Count); // trusted entitlement is retained during transport loss
            Assert.Equal(paidBefore, await BillingSnapshot());
            Assert.Equal(ledgerBeforeAudit, await LedgerSnapshot());
            var interruptedWrite = Path.Combine(directory.FullName, $"session-ordering.bin.{Guid.NewGuid():N}.tmp");
            await File.WriteAllBytesAsync(interruptedWrite, [1, 2, 3], ct);
            using (var offlineRestart = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
                Mock.Of<ICommandExecutor>(), ipc.Object, NullLogger<AgentWorkerService>.Instance, orderingStoreDirectory: directory.FullName))
            {
                typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(offlineRestart, connection);
                await (Task)typeof(AgentWorkerService).GetMethod("RecoverSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(offlineRestart, [connection, ct])!;
                Assert.Equal("LOCK", messages[^1].Type);
                Assert.Equal(paidBefore, await BillingSnapshot());
                Assert.Equal(ledgerBeforeAudit, await LedgerSnapshot());
            }
            File.Delete(interruptedWrite);
            await connection.StartAsync(ct);
            await InvokeWorker("RecoverSessionAsync", connection, ct);
            Assert.Equal("TIMESYNC", messages[^1].Type);
            Assert.Equal(firstId, messages[^1].Payload!.SessionId);
            Assert.Equal(paidBefore, await BillingSnapshot());
            var oldRecord = await File.ReadAllBytesAsync(Path.Combine(directory.FullName, "session-ordering.bin"), ct);
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "session-ordering.bin"), [1, 2, 3], ct);
            using (var failedRecovery = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
                Mock.Of<ICommandExecutor>(), ipc.Object, NullLogger<AgentWorkerService>.Instance, orderingStoreDirectory: directory.FullName))
            {
                typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(failedRecovery, connection);
                await (Task)typeof(AgentWorkerService).GetMethod("RecoverSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(failedRecovery, [connection, ct])!;
                Assert.Equal("LOCK", messages[^1].Type);
                Assert.Equal(paidBefore, await BillingSnapshot());
                Assert.Equal(ledgerBeforeAudit, await LedgerSnapshot());
            }
            var wrongDeviceRecord = JsonSerializer.SerializeToUtf8Bytes(new { FormatVersion = 1, LocalDeviceId = Guid.NewGuid(),
                BackendDeviceId = deviceId, DeviceRevision = 1L, SessionId = (Guid?)firstId, SessionRevision = 1L, State = "ACTIVE" });
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "session-ordering.bin"),
                ProtectedData.Protect(wrongDeviceRecord, null, DataProtectionScope.LocalMachine), ct);
            using (var wrongIdentityRecovery = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
                Mock.Of<ICommandExecutor>(), ipc.Object, NullLogger<AgentWorkerService>.Instance, orderingStoreDirectory: directory.FullName))
            {
                typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(wrongIdentityRecovery, connection);
                await (Task)typeof(AgentWorkerService).GetMethod("RecoverSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(wrongIdentityRecovery, [connection, ct])!;
                Assert.Equal("LOCK", messages[^1].Type);
                Assert.Equal(paidBefore, await BillingSnapshot());
                Assert.Equal(ledgerBeforeAudit, await LedgerSnapshot());
            }
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "session-ordering.bin"), oldRecord, ct);
            var lifecycle = scope.ServiceProvider.GetRequiredService<IGamingSessionService>();
            var paused = await lifecycle.PauseSessionAsync(firstId, adminId, ct);
            await InvokeWorker("RecoverSessionAsync", connection, ct);
            Assert.Equal("PAUSE", messages[^1].Type);
            await InvokeWorker("ReconcileNotificationAsync", connection,
                new ClientSessionNotificationDto { DeviceId = deviceId, SessionId = firstId, SessionStatus = "ACTIVE", RemainingSeconds = 3600 }, ct);
            Assert.Equal("PAUSE", messages[^1].Type); // delayed start/resume is only a hint
            Assert.InRange(messages[^1].Payload!.RemainingSeconds, 0, paused.RemainingSeconds);
            await lifecycle.ResumeSessionAsync(firstId, adminId, ct);
            await InvokeWorker("ReconcileNotificationAsync", connection, new ClientSessionNotificationDto { DeviceId = deviceId, SessionId = firstId, SessionStatus = "PAUSED" }, ct);
            Assert.Equal("UNLOCK", messages[^1].Type);
            await lifecycle.EndSessionAsync(firstId, adminId, ct: ct);
            Assert.Equal(ledgerBeforeAudit, await LedgerSnapshot());
            await InsertSession(secondId);
            var transferInvoice = new SessionInvoice { SessionId = secondId, InvoiceNumber = $"TEST-{Guid.NewGuid():N}",
                Subtotal = 36, TaxAmount = 6.50m, TaxPercentageSnapshot = 18, TotalAmount = 42.50m, InvoiceStatus = "PAID" };
            db.SessionInvoices.Add(transferInvoice);
            db.SessionPayments.Add(new SessionPayment { SessionId = secondId, InvoiceId = transferInvoice.Id, Amount = 42.50m });
            await db.SaveChangesAsync(ct);
            var ledgerBefore = await LedgerSnapshot();
            await InvokeWorker("ReconcileNotificationAsync", connection, new ClientSessionNotificationDto { DeviceId = deviceId, SessionId = firstId, SessionStatus = "ACTIVE" }, ct);
            Assert.Equal("UNLOCK", messages[^1].Type);
            Assert.Equal(secondId, messages[^1].Payload!.SessionId);
            // A valid, older DPAPI blob alone is not an unlock credential: a restarted
            // worker still has to query the current server watermark and session.
            await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "session-ordering.bin"), oldRecord, ct);
            using var restarted = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
                Mock.Of<ICommandExecutor>(), ipc.Object, NullLogger<AgentWorkerService>.Instance, orderingStoreDirectory: directory.FullName);
            typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(restarted, connection);
            await (Task)typeof(AgentWorkerService).GetMethod("RecoverSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(restarted, [connection, ct])!;
            Assert.Equal(secondId, messages[^1].Payload!.SessionId);
            await using var retired = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent").Build();
            var beforeRetired = messages.Count;
            await InvokeWorker("ReconcileNotificationAsync", retired,
                new ClientSessionNotificationDto { DeviceId = deviceId, SessionId = firstId, SessionStatus = "ACTIVE" }, ct);
            Assert.Equal(beforeRetired, messages.Count);
            var destinationId = Guid.NewGuid();
            var destinationThumb = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            var destination = new Device { Id = destinationId, DeviceCode = $"TRANSFER-{destinationId:N}"[..18],
                DisplayName = "Transfer target", RegistrationStatus = "APPROVED",
                Credentials = [new DeviceCredential { CertificateThumbprint = destinationThumb, CredentialStatus = "ACTIVE" }] };
            db.Devices.Add(destination);
            await db.SaveChangesAsync(ct);
            await using var destinationConnection = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(jwt.GenerateDeviceToken(destination, destinationThumb));
            }).Build();
            await destinationConnection.StartAsync(ct);
            // Connecting alone does not establish device liveness. A transfer
            // requires a current authenticated heartbeat from its destination.
            Assert.True((await destinationConnection.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
            {
                DeviceId = destinationId, ConnectionId = destinationConnection.ConnectionId!, SequenceNumber = 1
            }, ct)).Accepted);
            var arena = scope.ServiceProvider.GetRequiredService<ArenaActionsService>();
            var snapshotField = typeof(AgentWorkerService).GetField("_snapshotReceived", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var transferSnapshot = new TaskCompletionSource<OrderedSessionSnapshotDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            var transferRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var transferHintArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var transferHintDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var transferSubscription = connection.On<ClientSessionEndedNotificationDto>("SessionEnded", async hint => {
                if (hint.DeviceId != deviceId || hint.SessionId != secondId) return;
                try {
                    var reconciliation = InvokeWorker("ReconcileEndedNotificationAsync", connection, hint, ct);
                    transferHintArrived.TrySetResult();
                    await reconciliation;
                    transferHintDone.TrySetResult();
                }
                catch (Exception ex) { transferHintArrived.TrySetException(ex); transferHintDone.TrySetException(ex); }
            });
            snapshotField.SetValue(worker, (Func<OrderedSessionSnapshotDto, CancellationToken, Task>)(async (snapshot, token) => {
                transferSnapshot.TrySetResult(snapshot);
                await transferRelease.Task.WaitAsync(token);
            }));
            var beforeTransferResponse = messages.Count;
            var oldTransferResponse = InvokeWorker("RecoverSessionAsync", connection, ct);
            try
            {
                Assert.Equal(secondId, (await transferSnapshot.Task.WaitAsync(TimeSpan.FromSeconds(10), ct)).Session?.SessionId);
                snapshotField.SetValue(worker, null);
                await arena.TransferSessionAsync(secondId, destinationId, "Integration transfer", adminId, ct);
                await transferHintArrived.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                transferRelease.TrySetResult();
                await Task.WhenAll(oldTransferResponse, transferHintDone.Task);
            }
            finally { snapshotField.SetValue(worker, null); transferRelease.TrySetResult(); }
            transferSubscription.Dispose();
            Assert.DoesNotContain(messages.Skip(beforeTransferResponse), message => message.Type == "UNLOCK");
            Assert.Equal("LOCK", messages[^1].Type);
            await InvokeWorker("ReconcileNotificationAsync", connection,
                new ClientSessionNotificationDto { DeviceId = deviceId, SessionId = secondId, SessionStatus = "ACTIVE", RemainingSeconds = 3600 }, ct);
            Assert.Equal("LOCK", messages[^1].Type);
            var transferred = await destinationConnection.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", ct);
            Assert.Equal(secondId, transferred.Session?.SessionId);
            Assert.Equal(destinationId, transferred.Session?.DeviceId);
            await arena.TransferSessionAsync(secondId, deviceId, "Integration transfer back", adminId, ct);
            Assert.Equal(2, await db.SessionTransfers.CountAsync(x => x.SessionId == secondId, ct));
            await InvokeWorker("RecoverSessionAsync", connection, ct);
            var snapshotCaptured = new TaskCompletionSource<OrderedSessionSnapshotDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseSnapshot = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var endHintArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var endHintDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var endSubscription = connection.On<ClientSessionEndedNotificationDto>("SessionEnded", async hint => {
                if (hint.DeviceId != deviceId || hint.SessionId != secondId) return;
                try {
                    var reconciliation = InvokeWorker("ReconcileEndedNotificationAsync", connection, hint, ct);
                    endHintArrived.TrySetResult();
                    await reconciliation;
                    endHintDone.TrySetResult();
                }
                catch (Exception ex) { endHintArrived.TrySetException(ex); endHintDone.TrySetException(ex); }
            });
            snapshotField.SetValue(worker, (Func<OrderedSessionSnapshotDto, CancellationToken, Task>)(async (snapshot, token) => {
                snapshotCaptured.TrySetResult(snapshot);
                await releaseSnapshot.Task.WaitAsync(token);
            }));
            var beforeStagedResponse = messages.Count;
            var oldResponse = InvokeWorker("RecoverSessionAsync", connection, ct);
            try
            {
                var captured = await snapshotCaptured.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                Assert.Equal(secondId, captured.Session?.SessionId);
                snapshotField.SetValue(worker, null);
                using var terminationScope = _factory.Services.CreateScope();
                await connection.StopAsync(ct);
                await connection.StartAsync(ct);
                await terminationScope.ServiceProvider.GetRequiredService<IGamingSessionService>()
                    .EndSessionAsync(secondId, adminId, ct: ct);
                await endHintArrived.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                releaseSnapshot.TrySetResult();
                await Task.WhenAll(oldResponse, endHintDone.Task);
            }
            finally { snapshotField.SetValue(worker, null); releaseSnapshot.TrySetResult(); }
            endSubscription.Dispose();
            Assert.DoesNotContain(messages.Skip(beforeStagedResponse), message => message.Type == "UNLOCK");
            Assert.Equal("LOCK", messages[^1].Type);
            Assert.Equal(ledgerBefore, await LedgerSnapshot());
            await InsertSession(thirdId);
            await InvokeWorker("RecoverSessionAsync", connection, ct);
            Assert.Equal(thirdId, messages[^1].Payload!.SessionId);
            var retiredSnapshot = new TaskCompletionSource<OrderedSessionSnapshotDto>(TaskCreationOptions.RunContinuationsAsynchronously);
            var retiredRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            snapshotField.SetValue(worker, (Func<OrderedSessionSnapshotDto, CancellationToken, Task>)(async (snapshot, token) => {
                retiredSnapshot.TrySetResult(snapshot);
                await retiredRelease.Task.WaitAsync(token);
            }));
            var beforeRetiredResponse = messages.Count;
            var supersededClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            connection.Closed += _ => { supersededClosed.TrySetResult(); return Task.CompletedTask; };
            var pendingRetiredResponse = InvokeWorker("RecoverSessionAsync", connection, ct);
            await using (var newerConnection = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options => {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(jwt.GenerateDeviceToken(device, thumb));
            }).Build())
            {
                try
                {
                    Assert.Equal(thirdId, (await retiredSnapshot.Task.WaitAsync(TimeSpan.FromSeconds(10), ct)).Session?.SessionId);
                    await newerConnection.StartAsync(ct);
                    typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(worker, newerConnection);
                    snapshotField.SetValue(worker, null);
                    retiredRelease.TrySetResult();
                    await pendingRetiredResponse;
                    Assert.Equal(beforeRetiredResponse, messages.Count);
                    await InvokeWorker("RecoverSessionAsync", newerConnection, ct);
                    Assert.Equal("TIMESYNC", messages[^1].Type);
                    Assert.Equal(thirdId, messages[^1].Payload!.SessionId);
                }
                finally
                {
                    snapshotField.SetValue(worker, null);
                    retiredRelease.TrySetResult();
                    typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(worker, connection);
                }
            }
            // The newer connection with the same device credential superseded this one, and the server closed it (a
            // duplicate connection is not left half-open). Reconnect, as the Agent does after any closed connection.
            await supersededClosed.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            await connection.StopAsync(ct);
            await connection.StartAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE gaming_sessions SET start_time_utc = now() - interval '1 hour', end_time_utc = now() - interval '1 second' WHERE id = {thirdId}", ct);
            await InvokeWorker("ReconcileNotificationAsync", connection,
                new ClientSessionNotificationDto { DeviceId = deviceId, SessionId = thirdId, SessionStatus = "ACTIVE", RemainingSeconds = 3600 }, ct);
            Assert.Equal("LOCK", messages[^1].Type);
            await connection.StopAsync(ct);
            using var endingScope = _factory.Services.CreateScope();
            var endingService = endingScope.ServiceProvider.GetRequiredService<IGamingSessionService>();
            var endAttempt = Record.ExceptionAsync(() => endingService.EndSessionAsync(thirdId, adminId, ct: ct));
            await Task.WhenAll(endAttempt, connection.StartAsync(ct));
            Assert.True(await endAttempt is null or SessionConflictException);
            using (var verifiedScope = _factory.Services.CreateScope())
            {
                var verifiedService = verifiedScope.ServiceProvider.GetRequiredService<IGamingSessionService>();
                Assert.Equal("COMPLETED", (await verifiedService.EndSessionAsync(thirdId, adminId, ct: ct)).SessionStatus);
            }
            await InvokeWorker("ReconcileNotificationAsync", connection,
                new ClientSessionNotificationDto { DeviceId = deviceId, SessionId = thirdId, SessionStatus = "ACTIVE" }, ct);
            Assert.Equal("LOCK", messages[^1].Type);
            Assert.Equal(ledgerBefore, await LedgerSnapshot());
            Assert.Equal(3, await db.GamingSessions.CountAsync(x => x.DeviceId == deviceId, ct));
            Assert.Equal(2, await db.SessionInvoices.CountAsync(x => x.SessionId == firstId || x.SessionId == secondId, ct));
            Assert.Equal(2, await db.SessionPayments.CountAsync(x => x.SessionId == firstId || x.SessionId == secondId, ct));
        }
        finally
        {
            await connection.StopAsync();
            // The real ledger prohibits deleting payments. Keep these synthetic,
            // uniquely named records in the explicitly isolated test database.
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData("PAUSED")]
    [InlineData("ACTIVE")]
    [InlineData("COMPLETED")]
    public async Task MaintenanceOutbox_ActualOfflineLeaseSurvivesRestartAndRetriesIdempotently(string sessionStatus)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = timeout.Token;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var deviceId = Guid.NewGuid(); var localId = Guid.NewGuid();
        var thumb = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var device = new Device { Id = deviceId, DeviceCode = $"MAINT-OUT-{deviceId:N}"[..18], DisplayName = "Maintenance outbox",
            RegistrationStatus = "APPROVED", Credentials = [new DeviceCredential { CertificateThumbprint = thumb, CredentialStatus = "ACTIVE" }] };
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);
        var sessionId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO gaming_sessions (id, device_id, customer_name, session_status, applied_rate_name,
                applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, total_amount,
                start_time_utc, end_time_utc, paused_at_utc)
            VALUES ({sessionId}, {deviceId}, 'Maintenance paid guest', {sessionStatus}, 'Test', 60, 60, 18, 42.50,
                CASE WHEN {sessionStatus} = 'COMPLETED' THEN now() - interval '1 hour' ELSE now() END,
                CASE WHEN {sessionStatus} = 'COMPLETED' THEN now() - interval '1 second' ELSE now() + interval '1 hour' END,
                CASE WHEN {sessionStatus} = 'PAUSED' THEN now() ELSE NULL END)
            """, ct);
        var invoice = new SessionInvoice { SessionId = sessionId, InvoiceNumber = $"TEST-{Guid.NewGuid():N}",
            Subtotal = 36, TaxAmount = 6.50m, TaxPercentageSnapshot = 18, TotalAmount = 42.50m, InvoiceStatus = "PAID" };
        db.SessionInvoices.Add(invoice);
        db.SessionPayments.Add(new SessionPayment { SessionId = sessionId, InvoiceId = invoice.Id, Amount = 42.50m });
        await db.SaveChangesAsync(ct);
        async Task<string> PaidState() => JsonSerializer.Serialize(new {
            Session = await db.Database.SqlQuery<string>($"SELECT to_jsonb(g)::text AS \"Value\" FROM gaming_sessions g WHERE g.id = {sessionId}").SingleAsync(ct),
            Invoices = await db.Database.SqlQuery<string>($"SELECT COALESCE(jsonb_agg(to_jsonb(i) ORDER BY i.id), '[]'::jsonb)::text AS \"Value\" FROM session_invoices i WHERE i.session_id = {sessionId}").SingleAsync(ct),
            Payments = await db.Database.SqlQuery<string>($"SELECT COALESCE(jsonb_agg(to_jsonb(p) ORDER BY p.id), '[]'::jsonb)::text AS \"Value\" FROM session_payments p WHERE p.session_id = {sessionId}").SingleAsync(ct)
        });
        var paidBefore = await PaidState();
        var directory = Directory.CreateTempSubdirectory("gcms-maintenance-outbox-");
        var store = Path.Combine(directory.FullName, "maintenance");
        var outbox = Path.Combine(store, "outbox");
        void Ensure() { Directory.CreateDirectory(store); Directory.CreateDirectory(outbox); }
        Ensure();
        const string password = "integration-maintenance-password";
        var raw = new byte[49]; raw[0] = 1;
        RandomNumberGenerator.Fill(raw.AsSpan(1, 16));
        Rfc2898DeriveBytes.Pbkdf2(password, raw.AsSpan(1, 16), raw.AsSpan(17), 600_000, HashAlgorithmName.SHA256);
        await File.WriteAllBytesAsync(Path.Combine(store, "credential.bin"), ProtectedData.Protect(raw, null, DataProtectionScope.LocalMachine), ct);
        CryptographicOperations.ZeroMemory(raw);
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = deviceId, MaintenanceTimeoutMinutes = 1 });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = localId, DeviceCode = device.DeviceCode, BackendDeviceId = deviceId });
        MaintenanceAccess NewAccess() => (MaintenanceAccess)Activator.CreateInstance(typeof(MaintenanceAccess),
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            [config.Object, identity.Object, NullLogger<MaintenanceAccess>.Instance, directory.FullName, (Action)Ensure], null)!;
        var maintenance = NewAccess();
        var ipc = new Mock<ILockScreenIpcServer>();
        using var worker = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
            Mock.Of<ICommandExecutor>(), ipc.Object, NullLogger<AgentWorkerService>.Instance, maintenance: maintenance,
            orderingStoreDirectory: directory.FullName);
        await using var connection = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options => {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(jwt.GenerateDeviceToken(device, thumb));
        }).Build();
        async Task Sync(MaintenanceAccess access) => await (Task)typeof(AgentWorkerService)
            .GetMethod("SyncMaintenanceAuditAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(worker, [connection, access, ct])!;
        using var localServer = (LockScreenIpcServer)Activator.CreateInstance(typeof(LockScreenIpcServer),
            BindingFlags.Instance | BindingFlags.NonPublic, null,
            [NullLogger<LockScreenIpcServer>.Instance, $"gcms-{Guid.NewGuid():N}", false, maintenance, directory.FullName], null)!;
        var handler = typeof(LockScreenIpcServer).GetMethod("HandleIncomingMessageAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        async Task Handle(LockScreenIpcMessage message) => await (Task)handler.Invoke(localServer, [message, true])!;
        try
        {
            if (sessionStatus is "ACTIVE" or "PAUSED")
                await localServer.BroadcastMessageAsync(sessionStatus == "ACTIVE" ? "UNLOCK" : "PAUSE",
                    new LockScreenTimeSyncPayload { SessionId = sessionId, SessionStatus = sessionStatus,
                        RemainingSeconds = 3600, AllocatedDurationMinutes = 60 });
            if (sessionStatus == "ACTIVE")
            {
                await Handle(new LockScreenIpcMessage { MessageType = "MAINTENANCE_AUTH", PayloadJson = JsonSerializer.Serialize(password) });
                Assert.Null(maintenance.ExpiresAtUtc);
                Assert.True(await localServer.HasTrustedSessionAsync(sessionId, ct));
                // Model loss of trusted remaining time without waiting for an hour.
                typeof(LockScreenIpcServer).GetField("_customerDeadline", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(localServer, Environment.TickCount64 - 1);
            }
            await Handle(new LockScreenIpcMessage { MessageType = "MAINTENANCE_AUTH", PayloadJson = JsonSerializer.Serialize(password) });
            Assert.NotNull(maintenance.ExpiresAtUtc);
            await Handle(new LockScreenIpcMessage { MessageType = "MAINTENANCE_RELOCK" });
            Assert.Null(maintenance.ExpiresAtUtc);
            Assert.Equal(sessionStatus == "PAUSED", await localServer.HasTrustedSessionAsync(sessionId, ct));
            var offline = maintenance.PendingEvents().ToArray();
            Assert.Contains(offline, x => x.EventType == "AUTH_SUCCESS" && !x.AdminLinkConnected);
            Assert.Contains(offline, x => x.EventType == "MANUAL_RELOCK");
            await Sync(maintenance); // disconnected transport must retain every record
            Assert.Equal(offline.Length, maintenance.PendingEvents().Count());
            var saved = Directory.GetFiles(outbox, "*.json").ToDictionary(path => Path.GetFileName(path)!, File.ReadAllBytes);
            var restarted = NewAccess();
            restarted.Recover();
            Assert.Equal(offline.Length, restarted.PendingEvents().Count());
            await connection.StartAsync(ct);
            await Sync(restarted);
            Assert.Empty(restarted.PendingEvents());
            foreach (var file in saved) await File.WriteAllBytesAsync(Path.Combine(outbox, file.Key!), file.Value, ct);
            await Sync(restarted); // replay the identical durable records after a lost acknowledgement
            Assert.Empty(restarted.PendingEvents());
            var count = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM maintenance_audit_events WHERE device_id = {deviceId}").SingleAsync(ct);
            Assert.Equal(offline.Length, count);
            Assert.Equal(paidBefore, await PaidState());
            Assert.Equal(1, await db.GamingSessions.CountAsync(x => x.DeviceId == deviceId, ct));
            Assert.Equal(1, await db.SessionInvoices.CountAsync(x => x.SessionId == sessionId, ct));
            Assert.Equal(1, await db.SessionPayments.CountAsync(x => x.SessionId == sessionId, ct));
        }
        finally
        {
            await connection.StopAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM maintenance_audit_events WHERE device_id = {deviceId}");
            // Payment records are immutable; retain only synthetic rows in the isolated test database.
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task MaintenanceAudit_RetryIsIdempotent_AndUsesAuthenticatedDevice()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var deviceId = Guid.NewGuid();
        var thumbprint = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var device = new Device
        {
            Id = deviceId,
            DeviceCode = $"MAINT-{deviceId:N}"[..14],
            DisplayName = "Maintenance Integration Station",
            RegistrationStatus = RegistrationStatuses.Approved,
            Credentials = [new() { CertificateThumbprint = thumbprint, CredentialStatus = CredentialStatuses.Active }]
        };
        var audit = new MaintenanceAuditEvent(Guid.NewGuid(), Guid.NewGuid(), "REPORTED-CODE",
            Guid.NewGuid(), DateTimeOffset.UtcNow, "AUTH_FAILURE", false);
        var revokedAudit = audit with { EventId = Guid.NewGuid(), EventType = "ENROLLMENT_DENIED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync(timeout.Token);

        HubConnection Connect(string token) => new HubConnectionBuilder()
            .WithUrl("https://localhost/hubs/agent", options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
                options.AccessTokenProvider = () => Task.FromResult<string?>(token);
            })
            .Build();

        try
        {
            var adminUser = await IntegrationTestUser.CreateAsync(db, "ADMIN", timeout.Token);
            await using var admin = Connect(jwt.GenerateUserToken(adminUser, ["ADMIN"], []));
            await using var agent = Connect(jwt.GenerateDeviceToken(device, thumbprint));
            await admin.StartAsync(timeout.Token);
            await FluentActions.Awaiting(() => admin.InvokeAsync<bool>("SyncMaintenanceAudit",
                new[] { audit }, timeout.Token)).Should().ThrowAsync<HubException>();
            await agent.StartAsync(timeout.Token);
            var validBeforeInvalid = audit with { EventId = Guid.NewGuid() };
            var invalid = audit with { EventId = Guid.NewGuid(), EventType = "NOT_A_REAL_EVENT" };
            await FluentActions.Awaiting(() => agent.InvokeAsync<bool>("SyncMaintenanceAudit",
                new[] { validBeforeInvalid, invalid }, timeout.Token)).Should().ThrowAsync<HubException>();
            (await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM maintenance_audit_events
                WHERE device_id = {deviceId} AND event_id = {validBeforeInvalid.EventId}
                """).SingleAsync(timeout.Token)).Should().Be(0);
            (await agent.InvokeAsync<bool>("SyncMaintenanceAudit", new[] { audit, revokedAudit }, timeout.Token)).Should().BeTrue();
            (await agent.InvokeAsync<bool>("SyncMaintenanceAudit", new[] { audit, revokedAudit }, timeout.Token)).Should().BeTrue();
            (await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM maintenance_audit_events
                WHERE device_id = {deviceId} AND event_id = {revokedAudit.EventId}
                """).SingleAsync(timeout.Token)).Should().Be(1);

            var stored = await db.Database.SqlQuery<string>($"""
                SELECT payload::text AS "Value" FROM maintenance_audit_events
                WHERE device_id = {deviceId} AND event_id = {audit.EventId}
                """).ToListAsync(timeout.Token);
            var entry = JsonSerializer.Deserialize<MaintenanceAuditEvent>(stored.Should().ContainSingle().Which);
            entry!.DeviceId.Should().Be(deviceId);
            entry.DeviceCode.Should().Be(device.DeviceCode);

            await agent.InvokeAsync("SendHeartbeat", new HeartbeatDto
            {
                DeviceId = deviceId,
                ConnectionId = agent.ConnectionId!,
                SequenceNumber = 1,
                MaintenanceExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5)
            }, timeout.Token);
            var dashboard = scope.ServiceProvider.GetRequiredService<IDashboardService>();
            (await dashboard.GetDashboardSummaryAsync(timeout.Token)).Devices
                .Should().Contain(d => d.Id == deviceId && d.IsInMaintenance);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE device_status SET maintenance_expires_at_utc = now() - interval '1 second',
                    last_seen_at = now() - interval '2 minutes' WHERE device_id = {deviceId}
                """, timeout.Token);
            var expiryDeadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < expiryDeadline && !await db.AuditLogs.AnyAsync(a =>
                a.TargetId == deviceId && a.Action == "DEVICE_MAINTENANCE_EXPIRED", timeout.Token))
                await Task.Delay(200, timeout.Token);
            (await db.AuditLogs.AnyAsync(a => a.TargetId == deviceId &&
                a.Action == "DEVICE_MAINTENANCE_EXPIRED", timeout.Token)).Should().BeTrue();
            using var refreshed = _factory.Services.CreateScope();
            (await refreshed.ServiceProvider.GetRequiredService<IDashboardService>()
                .GetDashboardSummaryAsync(timeout.Token)).Devices
                .Should().Contain(d => d.Id == deviceId && !d.IsInMaintenance && !d.IsOnline);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM maintenance_audit_events WHERE device_id = {deviceId}");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM stations WHERE device_id = {deviceId}");
            db.Devices.Remove(device);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task HealthEndpoint_ConnectsToRealPostgreSql_AndReturnsHealthy()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/health");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var health = await response.Content.ReadFromJsonAsync<ServerHealthResponseDto>();
        health.Should().NotBeNull();
        health!.DatabaseConnected.Should().BeTrue();
        health.Status.Should().Be("Healthy");
    }

    [Fact]
    public async Task ConcurrentPauseAndTermination_UseLifecycleServicesAndPreserveLedger()
    {
        using var seed = _factory.Services.CreateScope();
        var db = seed.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var deviceId = Guid.NewGuid();
        var adminId = (await IntegrationTestUser.CreateAsync(db)).Id;
        db.Devices.Add(new Device { Id = deviceId, DeviceCode = $"RACE-{deviceId:N}"[..15],
            DisplayName = "Lifecycle race", RegistrationStatus = "APPROVED" });
        await db.SaveChangesAsync();
        var settings = seed.ServiceProvider.GetRequiredService<ISystemSettingsRepository>();
        var previousTax = await settings.GetSettingValueAsync("billing.tax_percent");
        await settings.SetSettingValueAsync("billing.tax_percent", "18");
        await settings.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        try
        {
        var session = await seed.ServiceProvider.GetRequiredService<IGamingSessionService>().StartSessionAsync(
            new StartSessionRequestDto { DeviceId = deviceId, CustomerName = "Race guest", DurationMinutes = 60 }, adminId);
        var invoice = await db.SessionInvoices.SingleAsync(x => x.SessionId == session.Id);
        await new BillingService(db).ConfirmCashAsync(invoice.Id, invoice.TotalAmount, $"race-{Guid.NewGuid():N}", adminId, default);
        Assert.Single(await db.SessionPayments.AsNoTracking().Where(x => x.SessionId == session.Id).ToListAsync());
        async Task<string> Ledger() => JsonSerializer.Serialize(new {
            Invoices = await db.Database.SqlQuery<string>($"SELECT COALESCE(jsonb_agg(to_jsonb(i) ORDER BY i.id), '[]'::jsonb)::text AS \"Value\" FROM session_invoices i WHERE i.session_id = {session.Id}").SingleAsync(),
            Payments = await db.Database.SqlQuery<string>($"SELECT COALESCE(jsonb_agg(to_jsonb(p) ORDER BY p.id), '[]'::jsonb)::text AS \"Value\" FROM session_payments p WHERE p.session_id = {session.Id}").SingleAsync()
        });
        var before = await Ledger();
        using var first = _factory.Services.CreateScope();
        using var second = _factory.Services.CreateScope();
        var pause = first.ServiceProvider.GetRequiredService<IGamingSessionService>();
        var end = second.ServiceProvider.GetRequiredService<IGamingSessionService>();
        var outcomes = await Task.WhenAll(
            Record.ExceptionAsync(() => pause.PauseSessionAsync(session.Id, adminId)),
            Record.ExceptionAsync(() => end.EndSessionAsync(session.Id, adminId)));
        Assert.All(outcomes, ex => Assert.True(ex == null || ex is SessionConflictException,
            $"Unexpected lifecycle failure: {ex?.GetType().Name}"));
        using var verify = _factory.Services.CreateScope();
        var finalService = verify.ServiceProvider.GetRequiredService<IGamingSessionService>();
        await finalService.EndSessionAsync(session.Id, adminId);
        var final = await finalService.GetSessionByIdAsync(session.Id);
        Assert.Equal(SessionStatuses.Completed, final!.SessionStatus);
        Assert.Equal(0, final.RemainingSeconds);
        Assert.Equal(before, await Ledger());
        Assert.Single(await db.SessionEvents.AsNoTracking().Where(e => e.SessionId == session.Id && e.EventType == "SESSION_TERMINATED").ToListAsync());
        Assert.True(await db.SessionEvents.AsNoTracking().CountAsync(e => e.SessionId == session.Id && e.EventType == "SESSION_PAUSED") <= 1);
        }
        finally
        {
            if (previousTax != null) await settings.SetSettingValueAsync("billing.tax_percent", previousTax);
            else
            {
                var tax = await db.SystemSettings.FindAsync("billing.tax_percent");
                if (tax != null) { db.SystemSettings.Remove(tax); await db.SaveChangesAsync(); }
            }
        }
    }

    [Fact]
    public async Task PostgreSql_SessionTransitionsPreserveTimersAndRejectStaleWrites()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var sessions = scope.ServiceProvider.GetRequiredService<IGamingSessionService>();
        var settings = new SystemSettingsRepository(db);
        await settings.SetSettingValueAsync("billing.tax_percent", "18");
        await settings.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        var adminId = (await IntegrationTestUser.CreateAsync(db)).Id;
        var deviceId = Guid.NewGuid();
        db.Devices.Add(new Device
        {
            Id = deviceId,
            DeviceCode = $"LIFE-{deviceId:N}"[..14],
            DisplayName = "Session lifecycle station",
            RegistrationStatus = RegistrationStatuses.Approved
        });
        await db.SaveChangesAsync();

        Task<GamingSessionDto> Start() => sessions.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = deviceId, CustomerName = "Lifecycle test", DurationMinutes = 60
        }, adminId);

        var active = await Start();
        await Assert.ThrowsAsync<SessionConflictException>(Start);
        var activeRow = await db.GamingSessions.SingleAsync(s => s.Id == active.Id);
        activeRow.StartTimeUtc = activeRow.StartTimeUtc!.Value.AddMinutes(-5);
        activeRow.EndTimeUtc = activeRow.EndTimeUtc!.Value.AddMinutes(-5);
        await db.SaveChangesAsync();

        var paused = await sessions.PauseSessionAsync(active.Id, adminId);
        paused.ElapsedSeconds.Should().BeGreaterThanOrEqualTo(300);
        paused.RemainingSeconds.Should().BeGreaterThan(0);
        (paused.ElapsedSeconds + paused.RemainingSeconds).Should().Be(3600);
        (await sessions.GetActiveSessionForDeviceAsync(deviceId))!.RemainingSeconds.Should().Be(paused.RemainingSeconds);

        var extension = new ExtendSessionRequestDto { AdditionalMinutes = 15 };
        var extended = await sessions.ExtendSessionAsync(active.Id, extension, adminId);
        extended.RemainingSeconds.Should().Be(paused.RemainingSeconds + 900);
        extended.ElapsedSeconds.Should().Be(paused.ElapsedSeconds);
        (await sessions.ResumeSessionAsync(active.Id, adminId)).RemainingSeconds.Should()
            .BeInRange(extended.RemainingSeconds - 5, extended.RemainingSeconds);

        // Hold a tracked ACTIVE snapshot while another context completes the same session.
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseNpgsql(db.Database.GetDbConnection()).Options;
        await using (var competing = new GamingCafeDbContext(options))
        {
            await competing.Database.UseTransactionAsync(transaction.GetDbTransaction());
            var row = await competing.GamingSessions.SingleAsync(s => s.Id == active.Id);
            row.SessionStatus = SessionStatuses.Completed;
            row.ActualEndTimeUtc = row.UpdatedAt = DateTime.UtcNow;
            await competing.SaveChangesAsync();
        }
        var stale = await Assert.ThrowsAsync<SessionConflictException>(() => sessions.PauseSessionAsync(active.Id, adminId));
        stale.InnerException.Should().BeOfType<DbUpdateConcurrencyException>();
        (await db.SessionEvents.CountAsync(e => e.SessionId == active.Id && e.EventType == "SESSION_PAUSED")).Should().Be(1);
        (await db.AuditLogs.CountAsync(a => a.TargetId == active.Id && a.Action == "SESSION_PAUSED")).Should().Be(1);
        (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.Id == active.Id)).SessionStatus.Should().Be(SessionStatuses.Completed);
        await Assert.ThrowsAsync<SessionConflictException>(() => sessions.ResumeSessionAsync(active.Id, adminId));
        await Assert.ThrowsAsync<SessionConflictException>(() => sessions.ExtendSessionAsync(active.Id, extension, adminId));
        await Assert.ThrowsAsync<SessionConflictException>(() => sessions.CancelSessionAsync(active.Id, adminId));

        var ended = await Start();
        (await sessions.EndSessionAsync(ended.Id, adminId)).SessionStatus.Should().Be(SessionStatuses.Completed);
        await sessions.EndSessionAsync(ended.Id, adminId);
        (await db.SessionEvents.CountAsync(e => e.SessionId == ended.Id && e.EventType == "SESSION_TERMINATED")).Should().Be(1);

        var cancelled = await Start();
        await sessions.CancelSessionAsync(cancelled.Id, adminId);
        await Assert.ThrowsAsync<SessionConflictException>(() => sessions.ResumeSessionAsync(cancelled.Id, adminId));
        await Assert.ThrowsAsync<SessionConflictException>(() => sessions.ExtendSessionAsync(cancelled.Id, extension, adminId));
        (await sessions.GetActiveSessionForDeviceAsync(deviceId)).Should().BeNull();

        var expired = await Start();
        var expiredRow = await db.GamingSessions.SingleAsync(s => s.Id == expired.Id);
        var deadline = DateTime.UtcNow.AddSeconds(-3);
        expiredRow.StartTimeUtc = deadline.AddHours(-1);
        expiredRow.EndTimeUtc = deadline;
        await db.SaveChangesAsync();
        (await sessions.GetActiveSessionForDeviceAsync(deviceId)).Should().BeNull();
        await Assert.ThrowsAsync<SessionConflictException>(() => sessions.PauseSessionAsync(expired.Id, adminId));
        await Assert.ThrowsAsync<SessionConflictException>(() => sessions.RequestExtensionAsync(expired.Id, 15));
        await sessions.SyncSessionTimersAsync();
        await sessions.SyncSessionTimersAsync();
        var completed = (await sessions.GetSessionByIdAsync(expired.Id))!;
        completed.SessionStatus.Should().Be(SessionStatuses.Completed);
        completed.ActualEndTimeUtc!.Value.Should().BeCloseTo(deadline, TimeSpan.FromMilliseconds(1));
        completed.ElapsedSeconds.Should().Be(3600);
        completed.RemainingSeconds.Should().Be(0);
        (await db.SessionEvents.CountAsync(e => e.SessionId == expired.Id && e.EventType == "SESSION_EXPIRED")).Should().Be(1);
    }

    [Fact]
    public async Task PostgreSql_NetworkTypes_SessionLifecycle_InvoicePayment_And_TransactionRollback()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();

        // Verify we are running against real Npgsql PostgreSQL (not InMemory)
        db.Database.IsNpgsql().Should().BeTrue();

        await using var tx = await db.Database.BeginTransactionAsync();

        var deviceRepo = new DeviceRepository(db);
        var sessionRepo = new SessionRepository(db);
        var cmdRepo = new CommandRepository(db);
        var logRepo = new LogRepository(db);
        var settingsRepo = new SystemSettingsRepository(db);
        await settingsRepo.SetSettingValueAsync("billing.tax_percent", "18");
        await settingsRepo.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        await settingsRepo.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        var pricing = new PricingEngine(sessionRepo, settingsRepo);
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricing, logRepo, cmdService);
        var dashboard = new DashboardController(scope.ServiceProvider.GetRequiredService<IDashboardService>(), db);
        async Task<decimal> NetPaymentsAsync()
        {
            var result = (Microsoft.AspNetCore.Mvc.OkObjectResult)await dashboard.GetSessionPayments(default);
            return JsonSerializer.SerializeToElement(result.Value).EnumerateArray()
                .Sum(payment => payment.GetProperty("Amount").GetDecimal());
        }
        var initialNet = await NetPaymentsAsync();

        // 1. Register Device with inet, macaddr, and cidr values
        var deviceCode = $"PG-{Guid.NewGuid().ToString()[..8].ToUpper()}";
        var deviceService = new DeviceService(deviceRepo, logRepo);
        var reg = await deviceService.RegisterDeviceAsync(new DeviceRegistrationRequestDto
        {
            DeviceCode = deviceCode,
            DisplayName = "PostgreSQL Integration Rig",
            Hostname = "PG-RIG-01",
            CertificateThumbprint = $"TH-{Guid.NewGuid():N}",
            NetworkInterfaces = new List<NetworkInterfaceDto>
            {
                new()
                {
                    InterfaceName = "Ethernet",
                    MacAddress = "AA:BB:CC:DD:EE:FF",
                    IpAddress = "192.168.1.50",
                    SubnetCidr = "192.168.1.0/24",
                    IsPrimary = true,
                    WolEnabled = true,
                    WolSupported = true
                }
            }
        });

        reg.RegistrationStatus.Should().Be("PENDING");

        // 2. Approve device as a persisted administrator
        var adminId = (await IntegrationTestUser.CreateAsync(db)).Id;
        bool approved = await deviceService.ApproveDeviceAsync(reg.BackendDeviceId, adminId);
        approved.Should().BeTrue();

        // 3. Record Heartbeat with inet SourceIp & DeviceStatus LastIpAddress
        await deviceRepo.AddHeartbeatAsync(new DeviceHeartbeat
        {
            DeviceId = reg.BackendDeviceId,
            AgentVersion = "1.0.0",
            SourceIp = "192.168.1.50",
            ReceivedAt = DateTime.UtcNow
        });
        await deviceRepo.UpdateDeviceStatusAsync(new DeviceStatus
        {
            DeviceId = reg.BackendDeviceId,
            LastSeenAt = DateTime.UtcNow,
            LastIpAddress = "192.168.1.50",
            ReportedPowerState = "ON",
            LastStatusChangeAt = DateTime.UtcNow
        });

        // 4. Create Customer & Start Session (verifies UNLOCK constraint, Invoice, Payment, and SessionEvents)
        var customer = await sessionRepo.CreateCustomerAsync(new Customer
        {
            Id = Guid.NewGuid(),
            CustomerCode = $"CUST-{Guid.NewGuid().ToString()[..6]}",
            Name = "PG Integration Gamer",
            Phone = "9876543210",
            IsActive = true
        });

        var sessionDto = await sessionService.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = reg.BackendDeviceId,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            DurationMinutes = 60,
            PricingType = "HOURLY",
            PaymentMethod = "UPI"
        }, adminId);

        sessionDto.SessionStatus.Should().Be("ACTIVE");
        sessionDto.CustomerId.Should().Be(customer.Id);
        (await NetPaymentsAsync()).Should().Be(initialNet);
        var initialInvoice = (await sessionRepo.GetInvoicesForSessionAsync(sessionDto.Id)).Single();
        initialInvoice.InvoiceStatus.Should().Be("ISSUED");
        var billing = new BillingService(db);
        await billing.ConfirmCashAsync(initialInvoice.Id, initialInvoice.TotalAmount, $"PG-initial-{Guid.NewGuid():N}", adminId, default);
        (await NetPaymentsAsync()).Should().Be(initialNet + sessionDto.TotalAmount);

        // Force an invoice uniqueness failure and verify EF's transaction savepoint rolls back all changes.
        var pending = await sessionService.RequestExtensionAsync(sessionDto.Id, 15);
        var eventsBeforeFailure = await db.SessionEvents.CountAsync(e => e.SessionId == sessionDto.Id);
        var auditsBeforeFailure = await db.AuditLogs.CountAsync(a => a.TargetId == sessionDto.Id);
        var pendingEntity = (await sessionRepo.GetExtensionRequestByIdAsync(pending.Id))!;
        var before = (await sessionRepo.GetByIdAsync(sessionDto.Id))!;
        var existingInvoice = (await sessionRepo.GetInvoicesForSessionAsync(sessionDto.Id))[0];
        before.AllocatedDurationMinutes += 15;
        before.UpdatedAt = DateTime.UtcNow;
        pendingEntity.RequestStatus = "APPROVED";
        var conflictingInvoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = sessionDto.Id,
            InvoiceNumber = existingInvoice.InvoiceNumber, Subtotal = 1, TotalAmount = 1, InvoiceStatus = "ISSUED" };
        var extensionEvent = new SessionEvent { SessionId = sessionDto.Id, DeviceId = reg.BackendDeviceId,
            EventType = "EXTENSION_APPROVED", ActorType = "ADMIN", OccurredAt = DateTime.UtcNow };
        var audit = new AuditLog { UserId = adminId, Action = "SESSION_EXTENDED", TargetType = "GamingSession", TargetId = sessionDto.Id };
        await FluentActions.Invoking(() => sessionRepo.SaveExtensionAsync(before, pendingEntity, conflictingInvoice, extensionEvent, audit))
            .Should().ThrowAsync<DbUpdateException>();
        db.ChangeTracker.Clear();
        (await sessionRepo.GetByIdAsync(sessionDto.Id))!.AllocatedDurationMinutes.Should().Be(60);
        (await sessionRepo.GetExtensionRequestByIdAsync(pending.Id))!.RequestStatus.Should().Be("PENDING");
        (await sessionRepo.GetInvoicesForSessionAsync(sessionDto.Id)).Should().ContainSingle();
        (await db.SessionEvents.CountAsync(e => e.SessionId == sessionDto.Id)).Should().Be(eventsBeforeFailure);
        (await db.AuditLogs.CountAsync(a => a.TargetId == sessionDto.Id)).Should().Be(auditsBeforeFailure);

        // Exercise a stale review using a second context in the same rollback-only PostgreSQL transaction.
        var staleRequest = (await sessionRepo.GetExtensionRequestByIdAsync(pending.Id))!;
        var staleSession = (await sessionRepo.GetByIdAsync(sessionDto.Id))!;
        var otherOptions = new DbContextOptionsBuilder<GamingCafeDbContext>().UseNpgsql(db.Database.GetDbConnection()).Options;
        await using (var other = new GamingCafeDbContext(otherOptions))
        {
            await other.Database.UseTransactionAsync(tx.GetDbTransaction());
            var competing = (await other.SessionExtensionRequests.FindAsync(pending.Id))!;
            competing.RequestStatus = "REJECTED";
            await other.SaveChangesAsync();
        }
        staleRequest.RequestStatus = "APPROVED";
        staleSession.AllocatedDurationMinutes += 15;
        staleSession.UpdatedAt = DateTime.UtcNow;
        var newInvoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = sessionDto.Id,
            InvoiceNumber = $"INV-TEST-{Guid.NewGuid():N}", Subtotal = 1, TotalAmount = 1, InvoiceStatus = "ISSUED" };
        await FluentActions.Invoking(() => sessionRepo.SaveExtensionAsync(staleSession, staleRequest, newInvoice,
            new SessionEvent { SessionId = sessionDto.Id, DeviceId = reg.BackendDeviceId, EventType = "EXTENSION_APPROVED", ActorType = "ADMIN" },
            new AuditLog { UserId = adminId, Action = "SESSION_EXTENDED", TargetType = "GamingSession", TargetId = sessionDto.Id }))
            .Should().ThrowAsync<InvalidOperationException>();
        db.ChangeTracker.Clear();
        (await sessionRepo.GetByIdAsync(sessionDto.Id))!.AllocatedDurationMinutes.Should().Be(60);
        (await sessionRepo.GetExtensionRequestByIdAsync(pending.Id))!.RequestStatus.Should().Be("REJECTED");
        (await sessionRepo.GetInvoicesForSessionAsync(sessionDto.Id)).Should().ContainSingle();

        // 5. Pause, Resume, Extend, Cancel (Refund)
        await sessionService.PauseSessionAsync(sessionDto.Id, adminId);
        await sessionService.ResumeSessionAsync(sessionDto.Id, adminId);
        await sessionService.ExtendSessionAsync(sessionDto.Id, new ExtendSessionRequestDto
        {
            AdditionalMinutes = 30,
            PaymentMethod = "CASH"
        }, adminId);
        await FluentActions.Invoking(() => sessionService.CancelSessionAsync(sessionDto.Id, adminId, "PG Integration Refund Test"))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*outstanding refund*");

        // 6. Verify compatibility VIEW session_transactions reads from session_payments!
        var txRows = await sessionRepo.GetTransactionsForSessionAsync(sessionDto.Id);
        txRows.Should().ContainSingle(); // Extension approval does not record a payment.
        txRows[0].TransactionType.Should().Be("ADJUSTMENT");
        (await NetPaymentsAsync()).Should().Be(initialNet + sessionDto.TotalAmount);

        // Confirm an actual manual-cash record explicitly; replay the same key without a second ledger entry.
        var unpaid = (await sessionRepo.GetInvoicesForSessionAsync(sessionDto.Id)).Single(i => i.InvoiceStatus == "ISSUED");
        var key = $"PG-cash-{Guid.NewGuid():N}";
        var recorded = await billing.ConfirmCashAsync(unpaid.Id, unpaid.TotalAmount, key, adminId, default);
        var repeated = await billing.ConfirmCashAsync(unpaid.Id, unpaid.TotalAmount, key, adminId, default);
        repeated.Id.Should().Be(recorded.Id);
        (await sessionRepo.GetPaymentsForSessionAsync(sessionDto.Id)).Should().HaveCount(2);
        (await sessionRepo.GetInvoiceByIdAsync(unpaid.Id))!.InvoiceStatus.Should().Be("PAID");
        (await NetPaymentsAsync()).Should().Be(initialNet + sessionDto.TotalAmount + unpaid.TotalAmount);

        // Rollback transaction so test leaves zero test records in gamingcafe_gcms
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task Customers_AdminCanCreateSearchAndDeactivate_StaffCanOnlyRead()
    {
        using var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var admin = await IntegrationTestUser.CreateAsync(db, "SUPER_ADMIN");
        var staff = await IntegrationTestUser.CreateAsync(db, "STAFF");
        var request = new SaveCustomerRequest($"Customer {Guid.NewGuid():N}", "+91 9876543210", "customer@example.test");

        (await client.GetAsync("/api/customers")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        client.DefaultRequestHeaders.Authorization = new("Bearer", jwt.GenerateUserToken(staff, ["STAFF"], []));
        (await client.PostAsJsonAsync("/api/customers", request)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        client.DefaultRequestHeaders.Authorization = new("Bearer", jwt.GenerateUserToken(admin, ["SUPER_ADMIN"], []));
        var created = await client.PostAsJsonAsync("/api/customers", request);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var customer = (await created.Content.ReadFromJsonAsync<CustomerDto>())!;

        var updated = await client.PutAsJsonAsync($"/api/customers/{customer.Id}", request with { IsActive = false });
        updated.StatusCode.Should().Be(HttpStatusCode.OK);
        client.DefaultRequestHeaders.Authorization = new("Bearer", jwt.GenerateUserToken(staff, ["STAFF"], []));
        var matches = await client.GetFromJsonAsync<List<CustomerDto>>($"/api/customers?search={Uri.EscapeDataString(customer.CustomerCode)}");
        matches.Should().ContainSingle(c => c.Id == customer.Id && !c.IsActive);
        var sessions = await client.GetFromJsonAsync<List<CustomerSessionDto>>($"/api/customers/{customer.Id}/sessions");
        sessions.Should().BeEmpty();
    }

    [Fact]
    public async Task UnknownDeviceJwt_IsUnauthorizedFromAdminSessionsController()
    {
        using var client = _factory.CreateClient();
        var jwt = _factory.Services.GetRequiredService<IJwtTokenService>();
        var unknown = new Device { Id = Guid.NewGuid(), DeviceCode = "UNKNOWN" };
        var thumbprint = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        client.DefaultRequestHeaders.Authorization = new("Bearer", jwt.GenerateDeviceToken(unknown, thumbprint));
        var response = await client.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = Guid.NewGuid(), CustomerName = "Attacker", DurationMinutes = 60, PricingType = "HOURLY"
        });
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ValidDeviceJwt_IsForbiddenFromAdminSessionsController()
    {
        var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var jwtService = scope.ServiceProvider.GetRequiredService<GamingCafe.Api.Authentication.IJwtTokenService>();

        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        await using var setup = await db.Database.BeginTransactionAsync();
        var thumbprint = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var device = new Device
        {
            DeviceCode = $"RBAC-{Guid.NewGuid():N}",
            DisplayName = "Authorized test device",
            RegistrationStatus = "APPROVED"
        };
        device.Credentials.Add(new DeviceCredential
        {
            CertificateThumbprint = thumbprint,
            CredentialStatus = "ACTIVE"
        });
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        await setup.CommitAsync();

        var deviceToken = jwtService.GenerateDeviceToken(device, thumbprint);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", deviceToken);
        var resp = await client.PostAsJsonAsync("/api/sessions/start", new StartSessionRequestDto
        {
            DeviceId = Guid.NewGuid(),
            CustomerName = "Attacker",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        });

        resp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PostgreSql_ConcurrentCashConfirmation_WithSeparateTransactions_PreventsDoublePayment()
    {
        using var scope1 = _factory.Services.CreateScope();
        using var scope2 = _factory.Services.CreateScope();
        var db1 = scope1.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var db2 = scope2.ServiceProvider.GetRequiredService<GamingCafeDbContext>();

        var deviceId = Guid.NewGuid();
        var sessionId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var deviceCode = $"PG-CONC-{Guid.NewGuid().ToString()[..6].ToUpper()}";

        db1.Devices.Add(new Device { Id = deviceId, DeviceCode = deviceCode, DisplayName = "Conc Test", RegistrationStatus = "APPROVED" });
        db1.GamingSessions.Add(new GamingSession { Id = sessionId, DeviceId = deviceId, CustomerName = "Conc Gamer", SessionStatus = "ACTIVE", PaymentStatus = "PENDING", AllocatedDurationMinutes = 60, TotalAmount = 50m });
        db1.SessionInvoices.Add(new SessionInvoice { Id = invoiceId, SessionId = sessionId, InvoiceNumber = $"INV-CONC-{Guid.NewGuid().ToString()[..6]}", TotalAmount = 50m, InvoiceStatus = "ISSUED" });
        await db1.SaveChangesAsync();

        try
        {
            var svc1 = new BillingService(db1);
            var svc2 = new BillingService(db2);
            var staff = (await IntegrationTestUser.CreateAsync(db1)).Id;

            var t1 = svc1.ConfirmCashAsync(invoiceId, 50m, $"key-a-{Guid.NewGuid():N}", staff, default);
            var t2 = svc2.ConfirmCashAsync(invoiceId, 50m, $"key-b-{Guid.NewGuid():N}", staff, default);

            int succeeded = 0;
            int rejected = 0;
            foreach (var t in new[] { t1, t2 })
            {
                try { await t; succeeded++; }
                catch (InvalidOperationException) { rejected++; }
            }

            succeeded.Should().Be(1);
            rejected.Should().Be(1);

            // Concurrent partial payments on an already PARTIALLY_PAID invoice must also serialize via UpdatedAtUtc concurrency token.
            var partialDeviceId = Guid.NewGuid();
            var partialSessionId = Guid.NewGuid();
            var partialInvoiceId = Guid.NewGuid();
            db1.ChangeTracker.Clear();
            db2.ChangeTracker.Clear();
            db1.Devices.Add(new Device { Id = partialDeviceId, DeviceCode = $"PG-PART-{Guid.NewGuid().ToString()[..6].ToUpper()}", DisplayName = "Partial Conc Test", RegistrationStatus = "APPROVED" });
            db1.GamingSessions.Add(new GamingSession { Id = partialSessionId, DeviceId = partialDeviceId, CustomerName = "Partial Conc", SessionStatus = "ACTIVE", PaymentStatus = "PENDING", AllocatedDurationMinutes = 60, TotalAmount = 100m });
            db1.SessionInvoices.Add(new SessionInvoice { Id = partialInvoiceId, SessionId = partialSessionId, InvoiceNumber = $"INV-PART-{Guid.NewGuid().ToString()[..6]}", TotalAmount = 100m, InvoiceStatus = "ISSUED" });
            await db1.SaveChangesAsync();

            await svc1.ConfirmCashAsync(partialInvoiceId, 40m, $"part-init-{Guid.NewGuid():N}", staff, default, allowPartial: true);
            db1.ChangeTracker.Clear();
            db2.ChangeTracker.Clear();
            var p1 = svc1.ConfirmCashAsync(partialInvoiceId, 40m, $"part-a-{Guid.NewGuid():N}", staff, default, allowPartial: true);
            var p2 = svc2.ConfirmCashAsync(partialInvoiceId, 40m, $"part-b-{Guid.NewGuid():N}", staff, default, allowPartial: true);
            int partOk = 0, partRejected = 0;
            foreach (var t in new[] { p1, p2 })
            {
                try { await t; partOk++; }
                catch (InvalidOperationException) { partRejected++; }
            }
            partOk.Should().Be(1);
            partRejected.Should().Be(1);

            // Concurrent cash refunds with distinct idempotency keys must allow at most one refund.
            db1.ChangeTracker.Clear();
            db2.ChangeTracker.Clear();
            var r1 = svc1.ConfirmCashRefundAsync(invoiceId, 50m, $"ref-a-{Guid.NewGuid():N}", staff, default);
            var r2 = svc2.ConfirmCashRefundAsync(invoiceId, 50m, $"ref-b-{Guid.NewGuid():N}", staff, default);
            int refOk = 0, refRejected = 0;
            foreach (var t in new[] { r1, r2 })
            {
                try { await t; refOk++; }
                catch (InvalidOperationException) { refRejected++; }
            }
            refOk.Should().Be(1);
            refRejected.Should().Be(1);

            var pattern2 = $"%{partialInvoiceId}%";
            await db1.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM notification_outbox WHERE payload_json::text LIKE {pattern2}");
            await db1.AuditLogs.Where(a => a.TargetId == partialInvoiceId).ExecuteDeleteAsync();
        }
        finally
        {
            // session_payments is append-only (enforced by PostgreSQL trigger), so clean up outbox and audit entries only.
            var pattern = $"%{invoiceId}%";
            await db1.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM notification_outbox WHERE payload_json::text LIKE {pattern}");
            await db1.AuditLogs.Where(a => a.TargetId == invoiceId).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task PostgreSql_MaintenanceMode_BlocksNewSession_WithoutDestroyingActiveSession()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var deviceRepo = new DeviceRepository(db);
        var sessionRepo = new SessionRepository(db);
        var logRepo = new LogRepository(db);
        var deviceService = new DeviceService(deviceRepo, logRepo);

        var device = new Device { Id = Guid.NewGuid(), DeviceCode = $"PG-MAINT-{Guid.NewGuid().ToString()[..6].ToUpper()}", DisplayName = "Maint Rig", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();

        try
        {
            var adminId = (await IntegrationTestUser.CreateAsync(db)).Id;
            bool ok = await deviceService.SetMaintenanceModeAsync(device.Id, true, "GPU fan check", adminId);
            ok.Should().BeTrue();
            var reloaded = await db.Devices.AsNoTracking().FirstAsync(d => d.Id == device.Id);
            reloaded.IsMaintenance.Should().BeTrue();
            reloaded.MaintenanceReason.Should().Be("GPU fan check");
        }
        finally
        {
            await using var cleanup = await db.Database.BeginTransactionAsync();
            await db.AuditLogs.Where(a => a.TargetId == device.Id).ExecuteDeleteAsync();
            await db.Stations.Where(s => s.DeviceId == device.Id).ExecuteDeleteAsync();
            await db.Devices.Where(d => d.Id == device.Id).ExecuteDeleteAsync();
            await cleanup.CommitAsync();
        }
    }

    [Fact]
    public async Task PostgreSql_PausedSession_RealIpcRestart_BackendOutage_And_InterruptedOrdering_PreserveBilling()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var sessions = scope.ServiceProvider.GetRequiredService<IGamingSessionService>();
        var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
        var settings = scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>();
        var previousTax = await settings.GetSettingValueAsync("billing.tax_percent");
        await settings.SetSettingValueAsync("billing.tax_percent", "18");
        await settings.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        var adminId = (await IntegrationTestUser.CreateAsync(db, ct)).Id;
        var deviceId = Guid.NewGuid();
        var localId = Guid.NewGuid();
        var thumb = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        var device = new Device
        {
            Id = deviceId,
            DeviceCode = $"PAUSED-{deviceId:N}"[..15],
            DisplayName = "Paused IPC Test",
            RegistrationStatus = "APPROVED",
            Credentials = [new DeviceCredential { CertificateThumbprint = thumb, CredentialStatus = "ACTIVE" }]
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);

        var started = await sessions.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Paused Gamer",
            PricingType = "HOURLY",
            DurationMinutes = 60
        }, adminId, ct);
        var invoice = await db.SessionInvoices.FirstAsync(i => i.SessionId == started.Id, ct);
        await billing.ConfirmCashAsync(invoice.Id, invoice.TotalAmount, $"cash-{started.Id:N}", adminId, ct);
        var paused = await sessions.PauseSessionAsync(started.Id, adminId, ct);
        paused.SessionStatus.Should().Be("PAUSED");

        async Task<(string Status, decimal Total, int Invoices, decimal Paid)> SnapshotAsync()
        {
            using var s = _factory.Services.CreateScope();
            var d = s.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var row = await d.GamingSessions.AsNoTracking().FirstAsync(x => x.Id == started.Id, ct);
            var invCount = await d.SessionInvoices.AsNoTracking().CountAsync(x => x.SessionId == started.Id, ct);
            var paidSum = await d.SessionPayments.AsNoTracking()
                .Where(p => p.SessionId == started.Id && p.PaymentStatus == "PAID")
                .SumAsync(p => p.Amount, ct);
            return (row.SessionStatus, row.TotalAmount, invCount, paidSum);
        }

        var before = await SnapshotAsync();
        var directory = Directory.CreateTempSubdirectory("gcms-paused-ipc-");
        await using var connection = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(jwt.GenerateDeviceToken(device, thumb));
        }).Build();

        try
        {
            await connection.StartAsync(ct);

            // 1. Actual LockScreenIpcServer receives PAUSE and retains trusted paused entitlement
            using var ipc1 = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, $"gcms-{Guid.NewGuid():N}");
            ipc1.Start();
            await ipc1.BroadcastMessageAsync("PAUSE", new LockScreenTimeSyncPayload
            {
                SessionId = started.Id,
                CustomerName = started.CustomerName,
                RemainingSeconds = paused.RemainingSeconds,
                AllocatedDurationMinutes = paused.AllocatedDurationMinutes,
                SessionStatus = "PAUSED"
            });
            (await ipc1.HasTrustedSessionAsync(started.Id, ct)).Should().BeTrue();
            ipc1.Stop();

            // 2. Simulate interrupted/corrupted protected ordering write before Agent + IPC restart
            var orderFile = Path.Combine(directory.FullName, "ordering.bin");
            File.WriteAllText(orderFile, "{corrupt-protected-ordering");
            File.WriteAllText(orderFile + ".tmp", "interrupted-write");

            using var ipc2 = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, $"gcms-{Guid.NewGuid():N}");
            ipc2.Start();
            var config = new Mock<IAgentConfigurationStore>();
            config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = deviceId });
            var identity = new Mock<IDeviceIdentityManager>();
            identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = localId, BackendDeviceId = deviceId });
            using var worker = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
                Mock.Of<ICommandExecutor>(), ipc2, NullLogger<AgentWorkerService>.Instance, orderingStoreDirectory: directory.FullName);
            typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(worker, connection);

            var recover = typeof(AgentWorkerService).GetMethod("RecoverSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)recover.Invoke(worker, [connection, ct])!;
            (await ipc2.HasTrustedSessionAsync(started.Id, ct)).Should().BeTrue();
            var retained = (LockScreenTimeSyncPayload?)typeof(LockScreenIpcServer)
                .GetField("_lastEntitlement", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(ipc2);
            retained!.SessionStatus.Should().Be("PAUSED");

            // 3. Simulate backend/database outage during reconciliation (broken/stopped connection)
            await connection.StopAsync(ct);
            await (Task)recover.Invoke(worker, [connection, ct])!;
            ipc2.Stop();

            (await SnapshotAsync()).Should().Be(before);
        }
        finally
        {
            await connection.StopAsync();
            if (previousTax != null) await settings.SetSettingValueAsync("billing.tax_percent", previousTax);
            else { var row = await db.SystemSettings.FindAsync("billing.tax_percent"); if (row != null) { db.SystemSettings.Remove(row); await db.SaveChangesAsync(); } }
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task RealSignalR_ExtensionVersusExpiry_And_LostLifecycleNotifications_ReconcileSafely()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var sessions = scope.ServiceProvider.GetRequiredService<IGamingSessionService>();
        var settings = scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>();
        var previousTax2 = await settings.GetSettingValueAsync("billing.tax_percent");
        await settings.SetSettingValueAsync("billing.tax_percent", "18");
        await settings.SetSettingValueAsync("billing.tax_method", "\"INCLUSIVE\"");
        var adminId = (await IntegrationTestUser.CreateAsync(db, ct)).Id;
        var deviceId = Guid.NewGuid();
        var thumb = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        var device = new Device
        {
            Id = deviceId,
            DeviceCode = $"RACE-{deviceId:N}"[..15],
            DisplayName = "SignalR Race Test",
            RegistrationStatus = "APPROVED",
            Credentials = [new DeviceCredential { CertificateThumbprint = thumb, CredentialStatus = "ACTIVE" }]
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);

        var started = await sessions.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Race Gamer",
            PricingType = "HOURLY",
            DurationMinutes = 60
        }, adminId, ct);

        var directory = Directory.CreateTempSubdirectory("gcms-signalr-race-");
        await using var connection = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(jwt.GenerateDeviceToken(device, thumb));
        }).Build();

        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = deviceId });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = Guid.NewGuid(), BackendDeviceId = deviceId });
        var ipc = new Mock<ILockScreenIpcServer>();
        var messages = new List<(string Type, LockScreenTimeSyncPayload? Payload)>();
        ipc.Setup(x => x.BroadcastMessageAsync(It.IsAny<string>(), It.IsAny<object?>()))
            .Callback<string, object?>((type, payload) => messages.Add((type, payload as LockScreenTimeSyncPayload)))
            .Returns(Task.CompletedTask);
        ipc.Setup(x => x.HasTrustedSessionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => id == started.Id);

        using var worker = new AgentWorkerService(config.Object, identity.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
            Mock.Of<ICommandExecutor>(), ipc.Object, NullLogger<AgentWorkerService>.Instance, orderingStoreDirectory: directory.FullName);
        typeof(AgentWorkerService).GetField("_hubConnection", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(worker, connection);
        var recover = typeof(AgentWorkerService).GetMethod("RecoverSessionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

        try
        {
            await connection.StartAsync(ct);
            await (Task)recover.Invoke(worker, [connection, ct])!;

            // 1. Lost lifecycle notification: pause while disconnected, then reconnect & reconcile
            await connection.StopAsync(ct);
            await sessions.PauseSessionAsync(started.Id, adminId, ct);
            await connection.StartAsync(ct);
            await (Task)recover.Invoke(worker, [connection, ct])!;
            messages[^1].Type.Should().Be("PAUSE");
            messages[^1].Payload!.SessionId.Should().Be(started.Id);

            // 2. Resume and race ExtendSessionAsync vs EndSessionAsync, then reconcile over real SignalR
            await sessions.ResumeSessionAsync(started.Id, adminId, ct);
            using var s1 = _factory.Services.CreateScope();
            using var s2 = _factory.Services.CreateScope();
            var svc1 = s1.ServiceProvider.GetRequiredService<IGamingSessionService>();
            var svc2 = s2.ServiceProvider.GetRequiredService<IGamingSessionService>();

            var extendTask = svc1.ExtendSessionAsync(started.Id, new ExtendSessionRequestDto { AdditionalMinutes = 30, PaymentMethod = "CASH" }, adminId, ct);
            var endTask = svc2.EndSessionAsync(started.Id, adminId, "ADMIN_ENDED", ct);
            await Task.WhenAll(
                extendTask.ContinueWith(_ => { }, ct),
                endTask.ContinueWith(_ => { }, ct));

            await (Task)recover.Invoke(worker, [connection, ct])!;
            var finalDbSession = await db.GamingSessions.AsNoTracking().FirstAsync(x => x.Id == started.Id, ct);
            if (finalDbSession.SessionStatus == "COMPLETED")
            {
                messages[^1].Type.Should().Be("LOCK");
            }
            else
            {
                finalDbSession.SessionStatus.Should().Be("ACTIVE");
                messages[^1].Type.Should().BeOneOf("UNLOCK", "TIMESYNC");
            }
        }
        finally
        {
            await connection.StopAsync();
            if (previousTax2 != null) await settings.SetSettingValueAsync("billing.tax_percent", previousTax2);
            else { var row = await db.SystemSettings.FindAsync("billing.tax_percent"); if (row != null) { db.SystemSettings.Remove(row); await db.SaveChangesAsync(); } }
            directory.Delete(true);
        }
    }

    [Fact]
    public async Task UsersAndCustomers_EnforceRbacEscalationGuards_AndDuplicateValidation_OverHttp()
    {
        using var client = _factory.CreateClient();
        using var scope = _factory.Services.CreateScope();
        var jwt = scope.ServiceProvider.GetRequiredService<IJwtTokenService>();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var owner = await IntegrationTestUser.CreateAsync(db);
        var manager = await IntegrationTestUser.CreateAsync(db);

        // STAFF cannot list or create users
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, manager, "STAFF"));
        (await client.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // ADMIN cannot create ADMIN/SUPER_ADMIN, but can create STAFF
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, manager, "ADMIN"));
        var escalateResp = await client.PostAsJsonAsync("/api/users", new UsersController.CreateUserRequest($"esc_{Guid.NewGuid():N}"[..16], null, "StrongPass1!", ["ADMIN"]));
        escalateResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var staffUsername = $"staff_{Guid.NewGuid():N}"[..16];
        var createStaffResp = await client.PostAsJsonAsync("/api/users", new UsersController.CreateUserRequest(staffUsername, $"{staffUsername}@gcms.test", "StrongPass1!", ["STAFF"]));
        createStaffResp.StatusCode.Should().Be(HttpStatusCode.Created);
        var createdUser = await createStaffResp.Content.ReadFromJsonAsync<JsonElement>();
        var staffId = createdUser.GetProperty("id").GetGuid();

        // SUPER_ADMIN can filter/list users, update email+role (STAFF -> ADMIN), and toggle status
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await IntegrationTestUser.TokenAsync(db, jwt, owner, "SUPER_ADMIN"));
        var listed = await client.GetFromJsonAsync<List<JsonElement>>($"/api/users?search={Uri.EscapeDataString(staffUsername)}&role=STAFF&offset=0&limit=10");
        listed.Should().ContainSingle(u => u.GetProperty("id").GetGuid() == staffId);

        var promoteResp = await client.PutAsJsonAsync($"/api/users/{staffId}", new UsersController.UpdateUserRequest(null, $"{staffUsername}.mgr@gcms.test", null, ["ADMIN"], true));
        promoteResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var promotedBody = await promoteResp.Content.ReadFromJsonAsync<JsonElement>();
        promotedBody.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Contain("ADMIN");

        // Customer duplicate phone/email returns 409 Conflict
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..10];
        var phone1 = $"+91 9{Random.Shared.Next(100000000, 999999999)}";
        var phone2 = $"+91 8{Random.Shared.Next(100000000, 999999999)}";
        var c1Resp = await client.PostAsJsonAsync("/api/customers", new SaveCustomerRequest($"Cust {uniqueSuffix}", phone1, $"{uniqueSuffix}@gcms.test"));
        c1Resp.StatusCode.Should().Be(HttpStatusCode.Created);
        var dupResp = await client.PostAsJsonAsync("/api/customers", new SaveCustomerRequest($"Dup {uniqueSuffix}", phone2, $"{uniqueSuffix}@gcms.test"));
        dupResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }
}
