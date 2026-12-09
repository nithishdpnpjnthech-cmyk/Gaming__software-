using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.BackgroundServices;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;

namespace GamingCafe.IntegrationTests;

public sealed class ObservedLockRecoveryTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private User _admin = null!;
    private User _staff = null!;
    private Device _device = null!;
    private string _thumbprint = null!;

    public async Task InitializeAsync()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseEnvironment("Development");
            host.ConfigureServices(services => services.RemoveAll<IHostedService>());
        });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var expected = Environment.GetEnvironmentVariable("GAMINGCAFE_TEST_TARGET_DATABASE");
        var target = new NpgsqlConnectionStringBuilder(DatabaseTargetGuard.ValidateIsolatedTestConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection"), expected, hasExpectedDatabaseEnvVar: true));
        await DatabaseTargetGuard.AssertConnectedDatabaseAsync(db, expected!, target.Host, target.Port, target.Username);

        _admin = new User { Username = $"obs-{Guid.NewGuid():N}", PasswordHash = "unused" };
        _staff = new User { Username = $"obs-staff-{Guid.NewGuid():N}", PasswordHash = "unused" };
        _thumbprint = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _device = new Device
        {
            DeviceCode = $"OBS-{Guid.NewGuid():N}"[..18],
            DisplayName = "Observed lock PC",
            RegistrationStatus = RegistrationStatuses.Approved
        };
        _device.Credentials.Add(new DeviceCredential
        {
            DeviceId = _device.Id,
            CertificateThumbprint = _thumbprint,
            CredentialStatus = CredentialStatuses.Active
        });
        db.AddRange(_admin, _staff, _device);
        await db.SaveChangesAsync();
        await IntegrationTestUser.AttachRoleAsync(db, _admin, "ADMIN");
        await IntegrationTestUser.AttachRoleAsync(db, _staff, "STAFF");
        await scope.ServiceProvider.GetRequiredService<ISystemSettingsRepository>().SetSettingValueAsync("billing.tax_percent", "18");
    }

    [Fact]
    public async Task EndToEnd_ObservedLockAcknowledgement_Idempotency_AdminVisibility_AndBillingIndependence()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = cts.Token;

        var pipeName = $"gcms-e2e-obs-{Guid.NewGuid():N}";
        using var ipcServer = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName);
        using var ipcClient = new SimulatedPipeCompanion(pipeName);
        ipcServer.Start();
        await ipcClient.ConnectAsync(ct);

        await using var agentHub = ConnectHub(DeviceToken(_device, _thumbprint));
        await using var adminHub = ConnectHub(UserToken(_admin, "ADMIN"));
        var adminCommandEvents = new ConcurrentQueue<Guid>();
        var adminKioskEvents = new ConcurrentQueue<string>();
        var lockAckReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var adminCmdSub = adminHub.On<JsonElement>("CommandAcknowledged", payload =>
        {
            if (payload.TryGetProperty("commandId", out var cmdProp))
                adminCommandEvents.Enqueue(cmdProp.GetGuid());
            lockAckReceived.TrySetResult();
        });
        using var adminKioskSub = adminHub.On<JsonElement>("KioskStateUpdated", payload =>
        {
            if (payload.TryGetProperty("observedKioskState", out var stateProp))
                adminKioskEvents.Enqueue(stateProp.GetString() ?? "");
        });

        var lockReceived = new TaskCompletionSource<SessionCompletionLockDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lockSub = agentHub.On<SessionCompletionLockDto>(SessionCompletionLockDispatcher.MethodName, dto =>
        {
            lockReceived.TrySetResult(dto);
        });

        await adminHub.StartAsync(ct);
        await agentHub.StartAsync(ct);
        var hb1 = await agentHub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = _device.Id, ConnectionId = agentHub.ConnectionId!, SequenceNumber = 1
        }, ct);
        Assert.True(hb1.Accepted);

        var session = await StartSessionAsync(_device.Id, ct);
        Assert.Equal("UNLOCKED", await ReadDesiredStateAsync(_device.Id, ct));

        await UseSessionsAsync(s => s.EndSessionAsync(session.Id, _admin.Id, "E2E_END", ct));
        Assert.Equal("LOCKED", await ReadDesiredStateAsync(_device.Id, ct));
        var ledgerBeforeEnd = await ReadLedgerSnapshotAsync(session.Id, ct);

        // Admin sees LOCK_PENDING before dispatch
        using var adminHttp = CreateUserClient(_admin, "ADMIN");
        using var staffHttp = CreateUserClient(_staff, "STAFF");
        using var deviceHttp = CreateDeviceClient(_device, _thumbprint);
        using var anonHttp = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonHttp.GetAsync($"/api/devices/{_device.Id}", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await deviceHttp.GetAsync($"/api/devices/{_device.Id}", ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await staffHttp.GetAsync($"/api/devices/{_device.Id}", ct)).StatusCode);

        using (var pendingDevice = await adminHttp.GetFromJsonAsync<JsonDocument>($"/api/devices/{_device.Id}", ct))
        {
            Assert.Equal("LOCK_PENDING", pendingDevice!.RootElement.GetProperty("lockState").GetString());
        }

        await NewDispatcher().DispatchDueAsync(ct);
        var delivered = await lockReceived.Task.WaitAsync(ct);
        Assert.Equal(session.Id, delivered.SessionId);

        using (var dispatchedDevice = await adminHttp.GetFromJsonAsync<JsonDocument>($"/api/devices/{_device.Id}", ct))
        {
            Assert.Equal("LOCK_DISPATCHED", dispatchedDevice!.RootElement.GetProperty("lockState").GetString());
            Assert.Equal("UNKNOWN", dispatchedDevice.RootElement.GetProperty("observedKioskState").GetString());
        }

        // Companion confirms LOCK via IPC
        var outcome = await ipcServer.RequestCompletionLockAsync("Session completed", TimeSpan.FromSeconds(3), ct);
        Assert.True(outcome.Accepted);
        Assert.Equal("LOCKED", outcome.Observation?.State);

        var ack = new CommandAckDto
        {
            CommandId = delivered.CommandId,
            DeviceId = _device.Id,
            SessionId = session.Id,
            DeviceRevision = delivered.DeviceRevision,
            SessionRevision = delivered.SessionRevision,
            ObservationEpoch = agentHub.ConnectionId,
            ObservedKioskState = "LOCKED",
            ObservedAtUtc = outcome.Observation!.ObservedAtUtc,
            Status = "SUCCEEDED",
            ResultPayload = JsonSerializer.Serialize(new
            {
                commandId = delivered.CommandId,
                sessionId = session.Id,
                deviceRevision = delivered.DeviceRevision,
                observationEpoch = agentHub.ConnectionId,
                observedKioskState = "LOCKED",
                physicalAcceptance = false
            })
        };

        // Reject an observation from a different connection without settling the command.
        ack.ObservationEpoch = "retired-test-connection";
        using (var rejected = await deviceHttp.PostAsJsonAsync("/api/devices/commands/ack", ack, ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        }
        using (var rejectedScope = _factory.Services.CreateScope())
        {
            var rejectedDb = rejectedScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal("DISPATCHED", (await rejectedDb.DeviceCommands.AsNoTracking()
                .SingleAsync(c => c.Id == delivered.CommandId, ct)).CommandStatus);
            Assert.Equal("UNKNOWN", (await rejectedDb.Devices.AsNoTracking()
                .SingleAsync(d => d.Id == _device.Id, ct)).ObservedKioskState);
            Assert.False(await rejectedDb.DeviceCommandLogs.AnyAsync(
                l => l.CommandId == delivered.CommandId && l.EventType == "SUCCEEDED", ct));
        }
        ack.ObservationEpoch = agentHub.ConnectionId;
        await agentHub.InvokeAsync("AcknowledgeCommand", ack, ct);
        await lockAckReceived.Task.WaitAsync(ct);

        // Duplicate ACK (via HTTP) must be idempotent without creating duplicate logs or invoices
        Assert.Equal(HttpStatusCode.OK, (await deviceHttp.PostAsJsonAsync("/api/devices/commands/ack", ack, ct)).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var cmd = await db.DeviceCommands.AsNoTracking().SingleAsync(c => c.Id == delivered.CommandId, ct);
        Assert.Equal("SUCCEEDED", cmd.CommandStatus);
        Assert.Single(db.DeviceCommandLogs, l => l.CommandId == delivered.CommandId && l.EventType == "SUCCEEDED");
        Assert.Equal(ledgerBeforeEnd, await ReadLedgerSnapshotAsync(session.Id, ct));

        using var verifiedDevice = await adminHttp.GetFromJsonAsync<JsonDocument>($"/api/devices/{_device.Id}", ct);
        Assert.Equal("LOCKED", verifiedDevice!.RootElement.GetProperty("lockState").GetString());
        Assert.Equal("LOCKED", verifiedDevice.RootElement.GetProperty("observedKioskState").GetString());
        Assert.Contains(delivered.CommandId, adminCommandEvents);
    }

    [Fact]
    public async Task RecoverableIpcFailure_SchedulesRetry_AndBackendRestartAcceptsDelayedOrReplayedAck()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = cts.Token;

        var session = await StartSessionAsync(_device.Id, ct);
        await UseSessionsAsync(s => s.EndSessionAsync(session.Id, _admin.Id, "RECOVERY_TEST", ct));

        await using var agentHub = ConnectHub(DeviceToken(_device, _thumbprint));
        var delivered = new TaskCompletionSource<SessionCompletionLockDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = agentHub.On<SessionCompletionLockDto>(SessionCompletionLockDispatcher.MethodName, dto =>
        {
            delivered.TrySetResult(dto);
        });
        await agentHub.StartAsync(ct);
        var hb1 = await agentHub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = _device.Id, ConnectionId = agentHub.ConnectionId!, SequenceNumber = 1
        }, ct);
        Assert.True(hb1.Accepted);
        await NewDispatcher().DispatchDueAsync(ct);
        var dto = await delivered.Task.WaitAsync(ct);

        // 1. Companion pipe unavailable -> Agent sends FAILED recoverable ACK
        await agentHub.InvokeAsync("AcknowledgeCommand", new CommandAckDto
        {
            CommandId = dto.CommandId,
            DeviceId = _device.Id,
            SessionId = dto.SessionId,
            DeviceRevision = dto.DeviceRevision,
            ObservationEpoch = agentHub.ConnectionId,
            ObservedKioskState = "UNKNOWN",
            ObservedAtUtc = DateTime.UtcNow,
            Status = "FAILED",
            ErrorMessage = "Named pipe unavailable while companion restarting."
        }, ct);

        using (var adminHttp = CreateUserClient(_admin, "ADMIN"))
        using (var doc = await adminHttp.GetFromJsonAsync<JsonDocument>($"/api/devices/{_device.Id}", ct))
        {
            Assert.Equal("LOCK_FAILED", doc!.RootElement.GetProperty("lockState").GetString());
        }

        // 2. Recreate host (simulates backend restart after recoverable failure before final ACK)
        using var restartedHost = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
            host.ConfigureServices(services => services.RemoveAll<IHostedService>()));
        await using var reconnectedAgent = new HubConnectionBuilder().WithUrl("https://localhost/hubs/agent", options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => restartedHost.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(
                restartedHost.Services.GetRequiredService<IJwtTokenService>().GenerateDeviceToken(_device, _thumbprint));
        }).Build();

        var retryReceived = new TaskCompletionSource<SessionCompletionLockDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub2 = reconnectedAgent.On<SessionCompletionLockDto>(SessionCompletionLockDispatcher.MethodName, cmd2 =>
        {
            retryReceived.TrySetResult(cmd2);
        });
        await reconnectedAgent.StartAsync(ct);
        var hb2 = await reconnectedAgent.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = _device.Id, ConnectionId = reconnectedAgent.ConnectionId!, SequenceNumber = 1
        }, ct);
        Assert.True(hb2.Accepted);
        // OnConnectedAsync automatically brings due completion locks back to immediate due time.
        await restartedHost.Services.GetRequiredService<SessionCompletionLockDispatcher>().DispatchDueAsync(ct);
        var redelivered = await retryReceived.Task.WaitAsync(ct);
        Assert.Equal(dto.CommandId, redelivered.CommandId);

        // 3. Companion returns and confirms observed LOCKED
        await reconnectedAgent.InvokeAsync("AcknowledgeCommand", new CommandAckDto
        {
            CommandId = redelivered.CommandId,
            DeviceId = _device.Id,
            SessionId = redelivered.SessionId,
            DeviceRevision = redelivered.DeviceRevision,
            ObservationEpoch = reconnectedAgent.ConnectionId,
            ObservedKioskState = "LOCKED",
            ObservedAtUtc = DateTime.UtcNow,
            Status = "SUCCEEDED",
            ResultPayload = "{\"observedKioskState\":\"LOCKED\",\"recoveredAfterRestart\":true}"
        }, ct);

        using var scope = restartedHost.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var finalCmd = await db.DeviceCommands.AsNoTracking().SingleAsync(c => c.Id == dto.CommandId, ct);
        Assert.Equal("SUCCEEDED", finalCmd.CommandStatus);
        var updatedDevice = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == _device.Id, ct);
        Assert.Equal("LOCKED", updatedDevice.ObservedKioskState);
    }

    [Fact]
    public async Task NewerSessionStart_SupersedesDelayedOrOutOfOrderLockAck_AndPreservesUnlockedStateAndSingleSession()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = cts.Token;

        var session1 = await StartSessionAsync(_device.Id, ct);
        await UseSessionsAsync(s => s.EndSessionAsync(session1.Id, _admin.Id, ct: ct));

        await using var agentHub = ConnectHub(DeviceToken(_device, _thumbprint));
        var delivered = new TaskCompletionSource<SessionCompletionLockDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var sub = agentHub.On<SessionCompletionLockDto>(SessionCompletionLockDispatcher.MethodName, dto =>
        {
            delivered.TrySetResult(dto);
        });
        await agentHub.StartAsync(ct);
        var hb1 = await agentHub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = _device.Id, ConnectionId = agentHub.ConnectionId!, SequenceNumber = 1
        }, ct);
        Assert.True(hb1.Accepted);
        await NewDispatcher().DispatchDueAsync(ct);
        var lock1 = await delivered.Task.WaitAsync(ct);

        // Newer valid session starts before delayed ACK for session1 arrives!
        var session2 = await StartSessionAsync(_device.Id, ct);
        Assert.Equal("UNLOCKED", await ReadDesiredStateAsync(_device.Id, ct));
        var ledgerBeforeStaleAck = await ReadLedgerSnapshotAsync(session1.Id, ct);

        // Report session2 unlocked observation
        await agentHub.InvokeAsync("ReportKioskState", "UNLOCKED", ct);

        // Delayed ACK for session1 arrives claiming SUCCEEDED LOCKED (exact old revision or mismatching current revision)
        await agentHub.InvokeAsync("AcknowledgeCommand", new CommandAckDto
        {
            CommandId = lock1.CommandId,
            DeviceId = _device.Id,
            SessionId = lock1.SessionId,
            DeviceRevision = lock1.DeviceRevision,
            ObservationEpoch = agentHub.ConnectionId,
            ObservedKioskState = "LOCKED",
            ObservedAtUtc = DateTime.UtcNow.AddSeconds(1),
            Status = "SUCCEEDED"
        }, ct);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var supersededCmd = await db.DeviceCommands.AsNoTracking().SingleAsync(c => c.Id == lock1.CommandId, ct);
        Assert.Equal("CANCELLED", supersededCmd.CommandStatus);
        var deviceState = await db.Devices.AsNoTracking().SingleAsync(d => d.Id == _device.Id, ct);
        Assert.Equal("UNLOCKED", deviceState.DesiredKioskState);
        Assert.Equal("UNLOCKED", deviceState.ObservedKioskState);
        Assert.Equal(session2.Id, (await db.GamingSessions.AsNoTracking().SingleAsync(s => s.DeviceId == _device.Id && s.SessionStatus == "ACTIVE", ct)).Id);
        Assert.Equal(ledgerBeforeStaleAck, await ReadLedgerSnapshotAsync(session1.Id, ct));
    }

    [Fact]
    public async Task SessionTransfer_And_CredentialRevocation_ProtectCommandsAndDesiredState()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = cts.Token;

        var targetThumb = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var targetDevice = new Device
        {
            DeviceCode = $"TRG-{Guid.NewGuid():N}"[..18],
            DisplayName = "Transfer destination PC",
            RegistrationStatus = RegistrationStatuses.Approved
        };
        targetDevice.Credentials.Add(new DeviceCredential
        {
            DeviceId = targetDevice.Id,
            CertificateThumbprint = targetThumb,
            CredentialStatus = CredentialStatuses.Active
        });
        using (var seed = _factory.Services.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            db.Devices.Add(targetDevice);
            await db.SaveChangesAsync(ct);
        }

        await using var targetHub = ConnectHub(DeviceToken(targetDevice, targetThumb));
        await targetHub.StartAsync(ct);
        var targetReady = await targetHub.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = targetDevice.Id, ConnectionId = targetHub.ConnectionId!, SequenceNumber = 1
        }, ct);
        Assert.True(targetReady.Accepted);

        var session = await StartSessionAsync(_device.Id, ct);
        Assert.Equal("UNLOCKED", await ReadDesiredStateAsync(_device.Id, ct));

        using (var scope = _factory.Services.CreateScope())
        {
            var arena = scope.ServiceProvider.GetRequiredService<ArenaActionsService>();
            await arena.TransferSessionAsync(session.Id, targetDevice.Id, "Move player", _admin.Id, ct);
        }

        Assert.Equal("LOCKED", await ReadDesiredStateAsync(_device.Id, ct));
        Assert.Equal("UNLOCKED", await ReadDesiredStateAsync(targetDevice.Id, ct));

        // End session on destination -> queues completion lock for targetDevice, NOT _device
        await UseSessionsAsync(s => s.EndSessionAsync(session.Id, _admin.Id, "TRANSFER_END", ct));
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var completion = await db.DeviceCommands.AsNoTracking().SingleAsync(c => c.CompletionSessionId == session.Id, ct);
            Assert.Equal(targetDevice.Id, completion.DeviceId);
        }

        // Dispatch lock to targetDevice then revoke targetDevice before ACK
        await NewDispatcher().DispatchDueAsync(ct);
        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDeviceService>().RevokeDeviceAsync(targetDevice.Id, _admin.Id, ct);
        }
        using var revokedHttp = CreateDeviceClient(targetDevice, targetThumb);
        var resp = await revokedHttp.PostAsJsonAsync("/api/devices/commands/ack", new CommandAckDto
        {
            CommandId = Guid.NewGuid(), DeviceId = targetDevice.Id, Status = "SUCCEEDED", ObservedKioskState = "LOCKED"
        }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task RetryExhaustion_MaintenancePreservation_AndRealAgentWorkerRecoveryWorkEndToEnd()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = cts.Token;

        // 1. Retry exhaustion reaches UNKNOWN + RETRY_EXHAUSTED with zero financial mutation
        var session = await StartSessionAsync(_device.Id, ct);
        await UseSessionsAsync(s => s.EndSessionAsync(session.Id, _admin.Id, "EXHAUST_TEST", ct));
        var ledgerBefore = await ReadLedgerSnapshotAsync(session.Id, ct);

        await using var agentConn = ConnectHub(DeviceToken(_device, _thumbprint));
        await agentConn.StartAsync(ct);
        await agentConn.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = _device.Id, ConnectionId = agentConn.ConnectionId!, SequenceNumber = 1
        }, ct);

        Guid exhaustedCmdId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var cmd = await db.DeviceCommands.SingleAsync(c => c.CompletionSessionId == session.Id, ct);
            exhaustedCmdId = cmd.Id;
        }

        for (int attempt = 1; attempt <= 5; attempt++)
        {
            using (var scope = _factory.Services.CreateScope())
            {
                await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().DeviceCommands
                    .Where(c => c.Id == exhaustedCmdId)
                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.CompletionNextAttemptUtc, DateTime.UtcNow.AddSeconds(-1)), ct);
            }
            await NewDispatcher().DispatchDueAsync(ct);
            await agentConn.InvokeAsync("AcknowledgeCommand", new CommandAckDto
            {
                CommandId = exhaustedCmdId, DeviceId = _device.Id, SessionId = session.Id,
                Status = "FAILED", ObservedKioskState = "UNKNOWN", ObservedAtUtc = DateTime.UtcNow,
                ErrorMessage = $"IPC failed attempt {attempt}"
            }, ct);
        }

        using (var scope = _factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().DeviceCommands
                .Where(c => c.Id == exhaustedCmdId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.CompletionNextAttemptUtc, DateTime.UtcNow.AddSeconds(-1)), ct);
        }
        await NewDispatcher().DispatchDueAsync(ct);

        using (var adminHttp = CreateUserClient(_admin, "ADMIN"))
        using (var doc = await adminHttp.GetFromJsonAsync<JsonDocument>($"/api/devices/{_device.Id}", ct))
        {
            Assert.Equal("RETRY_EXHAUSTED", doc!.RootElement.GetProperty("lockState").GetString());
        }
        Assert.Equal(ledgerBefore, await ReadLedgerSnapshotAsync(session.Id, ct));

        // 2. Real AgentWorkerService + CommandJournal + SessionOrderingStore end-to-end lock & lost ACK replay
        var agentDir = Directory.CreateTempSubdirectory("gcms-e2e-agent-");
        try
        {
            var pipeName = $"gcms-e2e-worker-{Guid.NewGuid():N}";
            using var ipcServer = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName);
            using var companion = new SimulatedPipeCompanion(pipeName);
            ipcServer.Start();
            await companion.ConnectAsync(ct);

            var localId = Guid.NewGuid();
            var cfg = new Mock<IAgentConfigurationStore>();
            cfg.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = _device.Id });
            var idMgr = new Mock<IDeviceIdentityManager>();
            idMgr.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = localId, DeviceCode = _device.DeviceCode });
            var journal = new CommandJournal(agentDir.FullName);

            using var worker = new AgentWorkerService(
                cfg.Object, idMgr.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
                new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer),
                ipcServer, NullLogger<AgentWorkerService>.Instance,
                commandJournal: journal, orderingStoreDirectory: agentDir.FullName);

            // Set worker internal _hubConnection cleanly for ExecuteCompletionLockAsync
            typeof(AgentWorkerService).GetField("_hubConnection",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(worker, agentConn);

            var session2 = await StartSessionAsync(_device.Id, ct);
            await UseSessionsAsync(s => s.EndSessionAsync(session2.Id, _admin.Id, "AGENT_WORKER_END", ct));
            await NewDispatcher().DispatchDueAsync(ct);

            long lock2Rev;
            Guid lock2Id;
            using (var scope = _factory.Services.CreateScope())
            {
                var c2 = await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().DeviceCommands
                    .AsNoTracking().SingleAsync(c => c.CompletionSessionId == session2.Id, ct);
                lock2Id = c2.Id;
                lock2Rev = c2.CompletionDeviceRevision!.Value;
            }

            var executeMethod = typeof(AgentWorkerService).GetMethod("ExecuteCompletionLockAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var ack = await (Task<CommandAckDto?>)executeMethod.Invoke(worker, [agentConn, new SessionCompletionLockDto
            {
                CommandId = lock2Id, DeviceId = _device.Id, SessionId = session2.Id, DeviceRevision = lock2Rev,
                CommandType = CommandTypes.Lock, Reason = "Session completed", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
            }, ct])!;

            Assert.NotNull(ack);
            Assert.Equal("SUCCEEDED", ack!.Status);
            Assert.Equal("LOCKED", ack.ObservedKioskState);

            // Simulate ACK lost before delivery -> pending in journal, then replayed on reconnect
            Assert.Single(await journal.GetPendingAcknowledgementsAsync(_device.Id));
            var replayMethod = typeof(AgentWorkerService).GetMethod("ReplayPendingAcknowledgementsAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            await (Task)replayMethod.Invoke(worker, [agentConn, ct])!;
            Assert.Empty(await journal.GetPendingAcknowledgementsAsync(_device.Id));

            using var scopeVerify = _factory.Services.CreateScope();
            var dbVerify = scopeVerify.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var savedCmd = await dbVerify.DeviceCommands.AsNoTracking().SingleAsync(c => c.Id == lock2Id, ct);
            Assert.Equal("SUCCEEDED", savedCmd.CommandStatus);
            var savedDevice = await dbVerify.Devices.AsNoTracking().SingleAsync(d => d.Id == _device.Id, ct);
            Assert.Equal("LOCKED", savedDevice.ObservedKioskState);

            // 3. Maintenance mode preserves maintenance state and blocks new completion lock delivery
            await dbVerify.Devices.Where(d => d.Id == _device.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.IsMaintenance, true), ct);
            var snapMaint = await adminHttpGetStateAsync(ct);
            Assert.Equal("MAINTENANCE", snapMaint);
        }
        finally { agentDir.Delete(true); }
    }

    [Fact]
    public async Task ConcurrentSessionStart_DuringInFlightCompletionLockIpc_DeterministicallySupersedesAndRecoversUnlockedSession()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = cts.Token;

        var session1 = await StartSessionAsync(_device.Id, ct);
        await UseSessionsAsync(s => s.EndSessionAsync(session1.Id, _admin.Id, "RACE_END", ct));
        await NewDispatcher().DispatchDueAsync(ct);

        Guid lock1Id;
        long lock1Rev;
        using (var scope = _factory.Services.CreateScope())
        {
            var cmd = await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().DeviceCommands
                .AsNoTracking().SingleAsync(c => c.CompletionSessionId == session1.Id, ct);
            lock1Id = cmd.Id;
            lock1Rev = cmd.CompletionDeviceRevision!.Value;
        }

        await using var agentConn = ConnectHub(DeviceToken(_device, _thumbprint));
        await agentConn.StartAsync(ct);
        await agentConn.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", new HeartbeatDto
        {
            DeviceId = _device.Id, ConnectionId = agentConn.ConnectionId!, SequenceNumber = 1
        }, ct);

        var agentDir = Directory.CreateTempSubdirectory("gcms-race-agent-");
        try
        {
            var pipeName = $"gcms-race-ipc-{Guid.NewGuid():N}";
            var ipcLockEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseIpcLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var ipcServer = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName);
            using var companion = new SimulatedPipeCompanion(pipeName, ipcLockEntered, releaseIpcLock);
            ipcServer.Start();
            await companion.ConnectAsync(ct);

            var localId = Guid.NewGuid();
            var cfg = new Mock<IAgentConfigurationStore>();
            cfg.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = _device.Id });
            var idMgr = new Mock<IDeviceIdentityManager>();
            idMgr.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = localId, DeviceCode = _device.DeviceCode });
            var journal = new CommandJournal(agentDir.FullName);

            using var worker = new AgentWorkerService(
                cfg.Object, idMgr.Object, Mock.Of<IApiClient>(), Mock.Of<IHardwareMonitor>(),
                new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer),
                ipcServer, NullLogger<AgentWorkerService>.Instance,
                commandJournal: journal, orderingStoreDirectory: agentDir.FullName);

            typeof(AgentWorkerService).GetField("_hubConnection",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(worker, agentConn);

            var executeMethod = typeof(AgentWorkerService).GetMethod("ExecuteCompletionLockAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            var lockTask = (Task<CommandAckDto?>)executeMethod.Invoke(worker, [agentConn, new SessionCompletionLockDto
            {
                CommandId = lock1Id, DeviceId = _device.Id, SessionId = session1.Id, DeviceRevision = lock1Rev,
                CommandType = CommandTypes.Lock, Reason = "Session completed", ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
            }, ct])!;

            // Barrier: wait deterministically until completion LOCK reaches the IPC companion.
            await ipcLockEntered.Task.WaitAsync(ct);

            // While completion LOCK IPC is still in flight, start session 2 on backend!
            var session2 = await StartSessionAsync(_device.Id, ct);
            Assert.Equal("UNLOCKED", await ReadDesiredStateAsync(_device.Id, ct));

            // Allow the IPC companion to finish processing the stale LOCK; post-IPC check must detect session2,
            // issue UNLOCK for session2, and report CANCELLED without overriding session2.
            releaseIpcLock.TrySetResult();
            var ack = await lockTask.WaitAsync(ct);

            Assert.NotNull(ack);
            Assert.Equal("CANCELLED", ack!.Status);
            Assert.Contains(companion.Messages, m => m.MessageType == "LOCK");
            await companion.UnlockApplied.Task.WaitAsync(ct);
            Assert.Equal(new[] { "LOCK", "UNLOCK" }, companion.AppliedTransitions.ToArray());
            Assert.Contains(companion.Messages, m => m.MessageType == "UNLOCK" && m.PayloadJson != null && m.PayloadJson.Contains(session2.Id.ToString()));

            await agentConn.InvokeAsync("AcknowledgeCommand", ack, ct);
            await agentConn.InvokeAsync("ReportKioskState", "UNLOCKED", ct);

            using var verifyScope = _factory.Services.CreateScope();
            var dbVerify = verifyScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            Assert.Equal("CANCELLED", (await dbVerify.DeviceCommands.AsNoTracking().SingleAsync(c => c.Id == lock1Id, ct)).CommandStatus);
            Assert.Equal("UNLOCKED", (await dbVerify.Devices.AsNoTracking().SingleAsync(d => d.Id == _device.Id, ct)).DesiredKioskState);
            Assert.Equal("UNLOCKED", (await dbVerify.Devices.AsNoTracking().SingleAsync(d => d.Id == _device.Id, ct)).ObservedKioskState);
        }
        finally { agentDir.Delete(true); }
    }

    private async Task<string?> adminHttpGetStateAsync(CancellationToken ct)
    {
        using var adminHttp = CreateUserClient(_admin, "ADMIN");
        using var doc = await adminHttp.GetFromJsonAsync<JsonDocument>($"/api/devices/{_device.Id}", ct);
        return doc!.RootElement.GetProperty("lockState").GetString();
    }

    private HubConnection ConnectHub(string token) => new HubConnectionBuilder()
        .WithUrl("https://localhost/hubs/agent", options =>
        {
            options.Transports = HttpTransportType.LongPolling;
            options.HttpMessageHandlerFactory = _ => _factory.Server.CreateHandler();
            options.AccessTokenProvider = () => Task.FromResult<string?>(token);
        }).Build();

    private string DeviceToken(Device device, string thumb) =>
        _factory.Services.GetRequiredService<IJwtTokenService>().GenerateDeviceToken(device, thumb);

    private string UserToken(User user, string role) =>
        _factory.Services.GetRequiredService<IJwtTokenService>().GenerateUserToken(user, [role], []);

    private HttpClient CreateUserClient(User user, string role)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", UserToken(user, role));
        return c;
    }

    private HttpClient CreateDeviceClient(Device device, string thumb)
    {
        var c = _factory.CreateClient();
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", DeviceToken(device, thumb));
        return c;
    }

    private async Task<T> UseSessionsAsync<T>(Func<IGamingSessionService, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<IGamingSessionService>());
    }

    private Task<GamingSessionDto> StartSessionAsync(Guid deviceId, CancellationToken ct) =>
        UseSessionsAsync(s => s.StartSessionAsync(new StartSessionRequestDto
        {
            DeviceId = deviceId, CustomerName = "Observed test player", DurationMinutes = 30
        }, _admin.Id, ct));

    private async Task<string> ReadDesiredStateAsync(Guid deviceId, CancellationToken ct)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().Devices
            .Where(d => d.Id == deviceId).Select(d => d.DesiredKioskState).SingleAsync(ct);
    }

    private async Task<string> ReadLedgerSnapshotAsync(Guid sessionId, CancellationToken ct)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        var baseLedger = await db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'invoices', (SELECT jsonb_agg(to_jsonb(i) ORDER BY id) FROM session_invoices i WHERE session_id = {sessionId}),
                'payments', (SELECT jsonb_agg(to_jsonb(p) ORDER BY id) FROM session_payments p WHERE session_id = {sessionId}),
                'ledger', (SELECT jsonb_agg(to_jsonb(t) ORDER BY id) FROM session_transactions t WHERE session_id = {sessionId})
            )::text AS "Value"
            """).SingleAsync(ct);

        var hasFinalizations = await db.Database.SqlQuery<string?>(
            $"SELECT to_regclass('public.session_invoice_finalizations')::text AS \"Value\"").SingleAsync(ct);
        if (hasFinalizations is null) return baseLedger;

        var finalizations = await db.Database.SqlQuery<string>($"""
            SELECT COALESCE((SELECT jsonb_agg(to_jsonb(f) ORDER BY id)::text FROM session_invoice_finalizations f WHERE session_id = {sessionId}), 'null') AS "Value"
            """).SingleAsync(ct);
        return $"{baseLedger}|finalizations={finalizations}";
    }

    private SessionCompletionLockDispatcher NewDispatcher() => new(
        _factory.Services.GetRequiredService<IServiceScopeFactory>(),
        _factory.Services.GetRequiredService<AgentConnections>(),
        _factory.Services.GetRequiredService<Microsoft.AspNetCore.SignalR.IHubContext<AgentHub>>(),
        NullLogger<SessionCompletionLockDispatcher>.Instance);

    private sealed class SimulatedPipeCompanion(
        string pipeName,
        TaskCompletionSource? onLockEntered = null,
        TaskCompletionSource? releaseLock = null) : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private NamedPipeClientStream? _pipe;
        public System.Collections.Concurrent.ConcurrentQueue<LockScreenIpcMessage> Messages { get; } = new();
        public System.Collections.Concurrent.ConcurrentQueue<string> AppliedTransitions { get; } = new();
        public TaskCompletionSource UnlockApplied { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task ConnectAsync(CancellationToken ct)
        {
            _pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await _pipe.ConnectAsync(5000, ct);
            var writer = new StreamWriter(_pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
            var reader = new StreamReader(_pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_cts.IsCancellationRequested && _pipe.IsConnected)
                    {
                        var line = await reader.ReadLineAsync(_cts.Token);
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var msg = JsonSerializer.Deserialize<LockScreenIpcMessage>(line);
                        if (msg == null) continue;
                        Messages.Enqueue(msg);
                        if (msg.MessageType == "UNLOCK")
                        {
                            AppliedTransitions.Enqueue("UNLOCK");
                            UnlockApplied.TrySetResult();
                        }
                        if (msg.CorrelationId is Guid id)
                        {
                            if (msg.MessageType == "LOCK" && onLockEntered != null && releaseLock != null)
                            {
                                onLockEntered.TrySetResult();
                                await releaseLock.Task.WaitAsync(_cts.Token);
                            }
                            if (msg.MessageType == "LOCK")
                                AppliedTransitions.Enqueue("LOCK");
                            var obsState = msg.MessageType == "UNLOCK" ? "UNLOCKED" : "LOCKED";
                            var reply = new LockScreenIpcMessage
                            {
                                MessageType = "COMMAND_RESULT",
                                CorrelationId = id,
                                Succeeded = true,
                                Observation = new LockScreenObservationSnapshot(obsState, false, true, DateTime.UtcNow, true, "SIMULATED_IPC_COMPANION")
                            };
                            await writer.WriteLineAsync(JsonSerializer.Serialize(reply));
                        }
                    }
                }
                catch { }
            }, _cts.Token);
            await Task.Delay(50, ct);
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _pipe?.Dispose(); } catch { }
            _cts.Dispose();
        }
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();
}
