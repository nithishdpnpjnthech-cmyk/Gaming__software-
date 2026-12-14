using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.Security;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class LockScreenTests
{
    [Theory]
    [InlineData("UNLOCK")]
    [InlineData("RESUME")]
    public void UnlockAndResume_RejectMissingMalformedOrUnentitledSnapshots(string messageType)
    {
        var state = new LockScreenStateMachine();
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = messageType }).Should().BeFalse();
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = messageType, PayloadJson = "{" }).Should().BeFalse();
        foreach (var invalid in new[] {
            new LockScreenTimeSyncPayload { SessionId = Guid.Empty, RemainingSeconds = 60, SessionStatus = "ACTIVE" },
            new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), RemainingSeconds = 0, SessionStatus = "ACTIVE" },
            new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), RemainingSeconds = 60, SessionStatus = "PAUSED" } })
            state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = messageType, PayloadJson = JsonSerializer.Serialize(invalid) }).Should().BeFalse();
        state.UiState.Should().Be(CompanionUiState.Locked);
    }
    [Fact]
    public void BoundedTimerDeadline_DoesNotLoseFractionalSecondsOnEachDuplicate()
    {
        var deadline = 10_500L;
        LockScreenIpcServer.BoundTimerDeadline(deadline, 1_000, 30).Should().Be(deadline);
        LockScreenIpcServer.BoundTimerDeadline(deadline, 1_000, 5).Should().Be(6_000);
        LockScreenIpcServer.BoundTimerDeadline(deadline, 1_000, 0).Should().Be(1_000);
    }
    [Fact]
    public void ProtectedOrdering_BindsIdentityAndRejectsCorruption()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-ordering-");
        try
        {
            var local = Guid.NewGuid(); var device = Guid.NewGuid(); var session = Guid.NewGuid();
            var store = new SessionOrderingStore(directory.FullName);
            var expected = new SessionOrderingStore.Snapshot(1, local, device, 42, session, 7, "ACTIVE");
            store.Save(expected);
            new SessionOrderingStore(directory.FullName).Load(local, device).Should().Be(expected);
            FluentActions.Invoking(() => store.Load(Guid.NewGuid(), device)).Should().Throw<InvalidDataException>();
            FluentActions.Invoking(() => store.Load(local, Guid.NewGuid())).Should().Throw<InvalidDataException>();
            File.WriteAllBytes(Path.Combine(directory.FullName, "session-ordering.bin"), new byte[] { 1, 2, 3 });
            FluentActions.Invoking(() => store.Load(local, device)).Should().Throw<InvalidDataException>();
        }
        finally { directory.Delete(true); }
    }
    [Fact]
    public async Task UiProbe_DistinguishesUnsupportedCompanionFromUnresponsiveDispatcher()
    {
        var pipe = $"gcms-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipe, serviceSession: false);
        using var client = new LockScreenIpcClient(pipe);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnConnectionChanged += value => { if (value) connected.TrySetResult(); };
        client.OnCommandReceived += _ => Task.FromResult(false);
        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        (await server.ProbeUiAsync(TimeSpan.FromSeconds(2))).Should().Be(UiProbeResult.Unsupported);
    }

    [Fact]
    public async Task UiProbe_ReportsTimeoutWhenDispatcherDoesNotComplete()
    {
        var pipe = $"gcms-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipe, serviceSession: false);
        using var client = new LockScreenIpcClient(pipe);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var blocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnConnectionChanged += value => { if (value) connected.TrySetResult(); };
        client.OnCommandReceived += _ => blocked.Task;
        server.Start(); client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        (await server.ProbeUiAsync(TimeSpan.FromMilliseconds(200))).Should().Be(UiProbeResult.TimedOut);
        blocked.TrySetResult(true);
    }
    [Fact]
    public async Task DuplicateTimerSnapshot_DoesNotExtendTrustedEntitlement()
    {
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
            $"gcms-{Guid.NewGuid():N}", serviceSession: false);
        var session = new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), SessionStatus = "ACTIVE", RemainingSeconds = 2, AllocatedDurationMinutes = 10 };
        (await server.TryBroadcastMessageAsync("UNLOCK", session)).Should().BeTrue();
        await Task.Delay(1200);
        await server.TryBroadcastMessageAsync("TIMESYNC", session);
        await Task.Delay(1000);
        (await server.HasTrustedSessionAsync(session.SessionId)).Should().BeFalse();
    }
    [Fact]
    public void DelayedUiTick_ExpiresUsingMonotonicTimeWhileDisconnected()
    {
        long clock = 1000;
        var state = new LockScreenStateMachine(monotonicMilliseconds: () => clock);
        var session = new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), SessionStatus = "ACTIVE", RemainingSeconds = 10 };
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK", PayloadJson = JsonSerializer.Serialize(session) }).Should().BeTrue();
        state.SetConnectionState(false);
        clock += 11000;
        state.TickOneSecond();
        state.UiState.Should().Be(CompanionUiState.Expired);
        state.RemainingSeconds.Should().Be(0);
    }
    [Fact]
    public async Task OfflineTrustedSession_UsesDeadlineAndPreservesPauseWithoutAutoResume()
    {
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
            $"gcms-{Guid.NewGuid():N}", serviceSession: false);
        var id = Guid.NewGuid();
        var session = new LockScreenTimeSyncPayload { SessionId = id, SessionStatus = "ACTIVE", RemainingSeconds = 1 };
        (await server.TryBroadcastMessageAsync("UNLOCK", session)).Should().BeTrue();
        (await server.HasTrustedSessionAsync(id)).Should().BeTrue();
        (await server.HasTrustedSessionAsync(Guid.NewGuid())).Should().BeFalse();
        await Task.Delay(1100);
        (await server.HasTrustedSessionAsync(id)).Should().BeFalse();
        session.SessionStatus = "PAUSED";
        session.RemainingSeconds = 60;
        (await server.TryBroadcastMessageAsync("PAUSE", session)).Should().BeTrue();
        (await server.HasTrustedSessionAsync(id)).Should().BeTrue();
        (await server.TryBroadcastMessageAsync("TIMESYNC", session)).Should().BeFalse();
    }

    [Fact]
    public void SessionRecoveryStore_ProtectsContextAndFailsClosedOnCorruption()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-session-recovery-");
        try
        {
            var store = new SessionRecoveryStore(directory.FullName);
            var session = new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), SessionStatus = "ACTIVE", RemainingSeconds = 120, AllocatedDurationMinutes = 10 };
            store.Save(session);
            var snapshot = new SessionRecoveryStore(directory.FullName).Load();
            snapshot.Should().NotBeNull();
            snapshot!.SessionId.Should().Be(session.SessionId);
            snapshot.RemainingSeconds.Should().Be(120);
            snapshot.EstimatedExpiryUtc.Should().NotBeNull();
            session.SessionStatus = "PAUSED";
            store.Save(session);
            store.Load()!.EstimatedExpiryUtc.Should().BeNull();
            File.WriteAllBytes(Path.Combine(directory.FullName, "session-recovery.bin"), new byte[] { 1, 2, 3 });
            store.Load().Should().BeNull();
        }
        finally { directory.Delete(true); }
    }
    [Fact]
    public void Observation_WithoutCompanion_IsUnknownRatherThanAssumedLocked()
    {
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
            $"GamingCafe_IPC_Test_{Guid.NewGuid():N}", serviceSession: false);
        var observation = server.GetObservation();
        observation.State.Should().Be("UNKNOWN");
        observation.CompanionConnected.Should().BeFalse();
    }
    [Fact]
    public void IpcDtos_SerializeAndDeserializeCorrectly()
    {
        var payload = new LockScreenTimeSyncPayload
        {
            SessionId = Guid.NewGuid(),
            CustomerName = "Alex",
            RemainingSeconds = 1800,
            AllocatedDurationMinutes = 60,
            SessionStatus = "ACTIVE"
        };

        var msg = new LockScreenIpcMessage
        {
            MessageType = "TIMESYNC",
            PayloadJson = JsonSerializer.Serialize(payload),
            TimestampUtc = DateTime.UtcNow
        };

        string wireJson = JsonSerializer.Serialize(msg);
        var restored = JsonSerializer.Deserialize<LockScreenIpcMessage>(wireJson);
        restored.Should().NotBeNull();
        restored!.MessageType.Should().Be("TIMESYNC");

        var restoredPayload = JsonSerializer.Deserialize<LockScreenTimeSyncPayload>(restored.PayloadJson!);
        restoredPayload.Should().NotBeNull();
        restoredPayload!.SessionId.Should().Be(payload.SessionId);
        restoredPayload.CustomerName.Should().Be("Alex");
        restoredPayload.RemainingSeconds.Should().Be(1800);
    }

    [Fact]
    public void ExtensionResult_OnlyUpdatesMatchingSession()
    {
        var state = new LockScreenStateMachine();
        var sessionId = Guid.NewGuid();
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK", PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload { SessionId = sessionId, RemainingSeconds = 60, SessionStatus = "ACTIVE" }) });
        var other = new ExtensionReviewNotificationDto { SessionId = Guid.NewGuid(), Status = "APPROVED" };
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "EXTENSION_RESULT", PayloadJson = JsonSerializer.Serialize(other) }).Should().BeFalse();
        other.SessionId = sessionId;
        other.Status = "REJECTED";
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "EXTENSION_RESULT", PayloadJson = JsonSerializer.Serialize(other) }).Should().BeTrue();
        state.NotificationMessage.Should().Contain("rejected");
    }

    [Fact]
    public void StateMachine_HandlesAllSessionLifecycleTransitions_AndCountdown()
    {
        var sm = new LockScreenStateMachine("PC-01");
        sm.UiState.Should().Be(CompanionUiState.Locked);
        sm.PcName.Should().Be("PC-01");

        // 1. UNLOCK
        var sessionId = Guid.NewGuid();
        var unlockPayload = JsonSerializer.Serialize(new LockScreenTimeSyncPayload
        {
            SessionId = sessionId,
            CustomerName = "Player One",
            RemainingSeconds = 120,
            AllocatedDurationMinutes = 60,
            SessionStatus = "ACTIVE"
        });
        sm.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK", PayloadJson = unlockPayload }).Should().BeTrue();
        sm.UiState.Should().Be(CompanionUiState.Active);
        sm.CustomerName.Should().Be("Player One");
        sm.FormatRemainingTime().Should().Be("00:02:00");

        // 2. Tick 1 second while ACTIVE
        sm.TickOneSecond();
        sm.RemainingSeconds.Should().Be(119);

        // 3. PAUSE (time stops ticking)
        sm.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "PAUSE", PayloadJson = unlockPayload }).Should().BeTrue();
        sm.UiState.Should().Be(CompanionUiState.Paused);
        int pausedSec = sm.RemainingSeconds;
        sm.TickOneSecond();
        sm.RemainingSeconds.Should().Be(pausedSec);

        // 4. RESUME + TIMESYNC to 2s -> Tick to 0 -> EXPIRED
        sm.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "RESUME", PayloadJson = unlockPayload }).Should().BeTrue();
        sm.UiState.Should().Be(CompanionUiState.Active);

        var lowTime = JsonSerializer.Serialize(new LockScreenTimeSyncPayload
        {
            SessionId = sessionId,
            CustomerName = "Player One",
            RemainingSeconds = 1,
            AllocatedDurationMinutes = 60,
            SessionStatus = "ACTIVE"
        });
        sm.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "TIMESYNC", PayloadJson = lowTime }).Should().BeTrue();
        sm.TickOneSecond();
        sm.UiState.Should().Be(CompanionUiState.Expired);
        sm.FormatRemainingTime().Should().Be("00:00:00");

        // 5. Malformed / unknown message safely ignored
        sm.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNKNOWN_CMD", PayloadJson = "{bad" }).Should().BeFalse();
    }

    [Fact]
    public void AdministrativeLock_RejectsTimerUpdatesUntilEntitlementCheckedUnlock()
    {
        var state = new LockScreenStateMachine();
        var session = new LockScreenTimeSyncPayload
        {
            SessionId = Guid.NewGuid(), CustomerName = "Player", RemainingSeconds = 120,
            AllocatedDurationMinutes = 10, SessionStatus = "ACTIVE"
        };

        state.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "LOCK", PayloadJson = "{\"administrativeLock\":true}"
        }).Should().BeTrue();
        state.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "TIMESYNC", PayloadJson = JsonSerializer.Serialize(session)
        }).Should().BeFalse("a routine timer update must not reverse a manual lock");
        state.UiState.Should().Be(CompanionUiState.Locked);

        session.MayClearAdministrativeLock = true;
        state.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "UNLOCK", PayloadJson = JsonSerializer.Serialize(session)
        }).Should().BeTrue();
        state.UiState.Should().Be(CompanionUiState.Active);
    }

    [Fact]
    public void MaintenanceLease_RequiresTrustedConnection_AndRelocksOnDisconnect()
    {
        var state = new LockScreenStateMachine();
        var maintenance = new LockScreenIpcMessage
        {
            MessageType = "MAINTENANCE_MODE",
            PayloadJson = JsonSerializer.Serialize(new MaintenanceState(DateTimeOffset.UtcNow.AddMinutes(1)))
        };

        state.ApplyIpcMessage(maintenance).Should().BeFalse();
        state.UiState.Should().Be(CompanionUiState.Locked);

        state.SetConnectionState(true);
        state.ApplyIpcMessage(maintenance).Should().BeTrue();
        state.UiState.Should().Be(CompanionUiState.Maintenance);
        state.SessionId.Should().BeEmpty();

        state.SetConnectionState(false);
        state.UiState.Should().Be(CompanionUiState.Locked);
        state.MaintenanceExpiresAtUtc.Should().BeNull();
    }

    [Fact]
    public void MaintenanceLease_CannotOverrideAdministrativeLock()
    {
        var state = new LockScreenStateMachine();
        state.SetConnectionState(true);
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "LOCK", PayloadJson = "{\"administrativeLock\":true}" }).Should().BeTrue();
        state.ApplyIpcMessage(new LockScreenIpcMessage {
            MessageType = "MAINTENANCE_MODE",
            PayloadJson = JsonSerializer.Serialize(new MaintenanceState(DateTimeOffset.UtcNow.AddMinutes(1)))
        }).Should().BeFalse();
        state.UiState.Should().Be(CompanionUiState.Locked);
        state.MaintenanceExpiresAtUtc.Should().BeNull();
    }

    [Fact]
    public async Task MaintenanceAuthentication_DoesNotRunUnderAdministrativeLockOrRevokedEnrollment()
    {
        var maintenance = new MaintenanceAccess(Mock.Of<IAgentConfigurationStore>(), Mock.Of<IDeviceIdentityManager>(), NullLogger<MaintenanceAccess>.Instance);
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
            $"gcms-{Guid.NewGuid():N}", serviceSession: false, maintenance: maintenance);
        var handler = typeof(LockScreenIpcServer).GetMethod("HandleIncomingMessageAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var request = new LockScreenIpcMessage { MessageType = "MAINTENANCE_AUTH", PayloadJson = "{" };
        await server.RequestCommandAsync("LOCK", null, TimeSpan.FromMilliseconds(20));
        // Malformed JSON would throw if the authorization path attempted to parse credentials.
        await ((Task)handler.Invoke(server, [request, true])!).WaitAsync(TimeSpan.FromSeconds(2));

        using var revoked = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
            $"gcms-{Guid.NewGuid():N}", serviceSession: false, maintenance: maintenance);
        await revoked.BroadcastMessageAsync(DeviceEnrollmentSnapshot.MessageType,
            new DeviceEnrollmentSnapshot(RegistrationStatuses.Revoked, CredentialStatuses.Revoked, true));
        await ((Task)handler.Invoke(revoked, [request, true])!).WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task MaintenanceAuthentication_DoesNotInterruptTrustedActiveSession()
    {
        var maintenance = new MaintenanceAccess(Mock.Of<IAgentConfigurationStore>(), Mock.Of<IDeviceIdentityManager>(), NullLogger<MaintenanceAccess>.Instance);
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
            $"gcms-{Guid.NewGuid():N}", serviceSession: false, maintenance: maintenance);
        var sessionId = Guid.NewGuid();
        await server.BroadcastMessageAsync("UNLOCK", new LockScreenTimeSyncPayload {
            SessionId = sessionId, SessionStatus = "ACTIVE", RemainingSeconds = 120, AllocatedDurationMinutes = 10 });
        (await server.HasTrustedSessionAsync(sessionId)).Should().BeTrue();
        var handler = typeof(LockScreenIpcServer).GetMethod("HandleIncomingMessageAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        await ((Task)handler.Invoke(server, [new LockScreenIpcMessage { MessageType = "MAINTENANCE_AUTH", PayloadJson = "{" }, true])!)
            .WaitAsync(TimeSpan.FromSeconds(2));
        (await server.HasTrustedSessionAsync(sessionId)).Should().BeTrue();
        maintenance.ExpiresAtUtc.Should().BeNull();
    }

    [Fact]
    public void MaintenanceLease_EnrollmentRevocationRelocksAndRejectsReplay()
    {
        var state = new LockScreenStateMachine();
        state.SetConnectionState(true);
        var lease = new LockScreenIpcMessage { MessageType = "MAINTENANCE_MODE",
            PayloadJson = JsonSerializer.Serialize(new MaintenanceState(DateTimeOffset.UtcNow.AddMinutes(1))) };
        state.ApplyIpcMessage(lease).Should().BeTrue();
        state.ApplyIpcMessage(Enrollment(new DeviceEnrollmentSnapshot(
            RegistrationStatuses.Revoked, CredentialStatuses.Revoked, true))).Should().BeTrue();
        state.UiState.Should().Be(CompanionUiState.Locked);
        state.MaintenanceExpiresAtUtc.Should().BeNull();
        state.ApplyIpcMessage(lease).Should().BeFalse();
    }

    [Fact]
    public void MaintenanceLease_RejectsMalformedAndExpiredStatus()
    {
        var state = new LockScreenStateMachine();
        state.SetConnectionState(true);
        var maintenance = new LockScreenIpcMessage { MessageType = "MAINTENANCE_MODE", PayloadJson = "{" };
        state.ApplyIpcMessage(maintenance).Should().BeFalse();
        maintenance.PayloadJson = JsonSerializer.Serialize(new MaintenanceState(DateTimeOffset.UtcNow.AddSeconds(-1)));
        state.ApplyIpcMessage(maintenance).Should().BeFalse();
        state.UiState.Should().Be(CompanionUiState.Locked);
    }

    [Fact]
    public async Task ApprovalPoll_DroppedConnectionReturnsNoStatus()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(store => store.Config).Returns(new AgentConfig
        {
            ServerPort = ((IPEndPoint)listener.LocalEndpoint).Port
        });
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(5)
        };
        var api = new ApiClient(http, config.Object, NullLogger<ApiClient>.Instance);

        var poll = api.PollApprovalStatusAsync(Guid.NewGuid(), "test-device");
        using (await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5)))
        {
            // Close the connection before responding to the enrollment request.
        }
        listener.Stop();

        (await poll).Should().BeNull();
    }

    [Theory]
    [InlineData(RegistrationStatuses.Pending)]
    [InlineData(RegistrationStatuses.Rejected)]
    [InlineData(RegistrationStatuses.Revoked)]
    public void Enrollment_DenialAndUnavailableStateDoNotUnlock(string status)
    {
        var state = new LockScreenStateMachine();
        state.SetConnectionState(true);
        var denied = new DeviceEnrollmentSnapshot(status, CredentialStatuses.Revoked, true);
        state.ApplyIpcMessage(Enrollment(denied)).Should().BeTrue();
        state.EnrollmentStatusText.Should().Be(status);
        state.ConnectionGuidance.Should().Contain("Contact the counter");

        state.ApplyIpcMessage(Enrollment(denied with { IsAvailable = false })).Should().BeTrue();
        state.EnrollmentStatusText.Should().Be("Unavailable");
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK" }).Should().BeFalse();

        var approved = new DeviceEnrollmentSnapshot(RegistrationStatuses.Approved, CredentialStatuses.Active, true);
        state.ApplyIpcMessage(Enrollment(approved)).Should().BeTrue();
        state.EnrollmentStatusText.Should().Be(RegistrationStatuses.Approved);
        state.UiState.Should().Be(CompanionUiState.Locked);

        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK", PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), RemainingSeconds = 120, SessionStatus = "ACTIVE" }) }).Should().BeTrue();
        state.ApplyIpcMessage(Enrollment(approved with { IsAvailable = false })).Should().BeTrue();
        state.UiState.Should().Be(CompanionUiState.Active);
        state.ApplyIpcMessage(Enrollment(denied)).Should().BeTrue();
        state.UiState.Should().Be(CompanionUiState.Locked);
    }

    private static LockScreenIpcMessage Enrollment(DeviceEnrollmentSnapshot snapshot) => new()
    {
        MessageType = DeviceEnrollmentSnapshot.MessageType,
        PayloadJson = JsonSerializer.Serialize(snapshot)
    };

    [Fact]
    public async Task AgentStartup_BackendUnavailablePublishesDisconnectedAndShutdownClosesPipe()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(store => store.IsConfigured).Returns(true);
        config.SetupGet(store => store.Config).Returns(new AgentConfig
        {
            BackendDeviceId = Guid.NewGuid(),
            ServerPort = ((IPEndPoint)listener.LocalEndpoint).Port
        });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.Setup(manager => manager.InitializeAsync()).Returns(Task.CompletedTask);
        identity.SetupGet(manager => manager.Identity).Returns(new DeviceIdentityData { DeviceCode = "test-device" });
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
        string pipeName = $"GamingCafe_IPC_Test_{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName);
        using var client = new LockScreenIpcClient(pipeName);
        using var worker = new AgentWorkerService(config.Object, identity.Object, new ApiClient(http, config.Object, NullLogger<ApiClient>.Instance),
            Mock.Of<IHardwareMonitor>(), Mock.Of<ICommandExecutor>(), server, NullLogger<AgentWorkerService>.Instance);

        var initial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipeClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnConnectionChanged += connected =>
        {
            if (!connected && disconnected.Task.IsCompletedSuccessfully) pipeClosed.TrySetResult();
        };
        client.OnMessageReceived += message =>
        {
            if (message.MessageType != AgentBackendConnectionSnapshot.MessageType) return;
            var snapshot = JsonSerializer.Deserialize<AgentBackendConnectionSnapshot>(message.PayloadJson!);
            if (snapshot?.State == AgentBackendConnectionState.Unavailable) initial.TrySetResult();
            if (snapshot?.State == AgentBackendConnectionState.Disconnected) disconnected.TrySetResult();
        };

        await worker.StartAsync(CancellationToken.None);
        try
        {
            client.Start();
            await initial.Task.WaitAsync(TimeSpan.FromSeconds(4));
            using (await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(4)))
            {
                // Drop the Agent's approval poll before the backend can reply.
            }
            listener.Stop();
            await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally
        {
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await worker.StopAsync(shutdown.Token);
        }

        await pipeClosed.Task.WaitAsync(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void BackendConnection_IsInformationalAcrossFailureReconnectAndPipeLoss()
    {
        var state = new LockScreenStateMachine();
        state.BackendConnectionState.Should().Be(AgentBackendConnectionState.Unavailable);
        state.SetConnectionState(true);
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connecting)).Should().BeTrue();
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Disconnected)).Should().BeTrue();
        state.BackendConnectionState.Should().Be(AgentBackendConnectionState.Disconnected);
        state.UiState.Should().Be(CompanionUiState.Locked);

        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connected)).Should().BeTrue();
        state.UiState.Should().Be(CompanionUiState.Locked);
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK", PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), RemainingSeconds = 120, SessionStatus = "ACTIVE" }) }).Should().BeTrue();
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Reconnecting)).Should().BeTrue();
        state.BackendConnectionState.Should().Be(AgentBackendConnectionState.Reconnecting);
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connected)).Should().BeTrue();
        state.UiState.Should().Be(CompanionUiState.Active);

        state.SetConnectionState(false);
        state.BackendConnectionState.Should().Be(AgentBackendConnectionState.Unavailable);
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connected)).Should().BeFalse();
        state.SetConnectionState(true);
        state.BackendConnectionState.Should().Be(AgentBackendConnectionState.Unavailable);
        state.ApplyIpcMessage(BackendStatus((AgentBackendConnectionState)999)).Should().BeFalse();
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connected)).Should().BeTrue();
        state.BackendConnectionState.Should().Be(AgentBackendConnectionState.Connected);
        state.UiState.Should().Be(CompanionUiState.Active);

        state.ApplyIpcMessage(Enrollment(new(RegistrationStatuses.Revoked, CredentialStatuses.Revoked, true)));
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connected)).Should().BeTrue();
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK" }).Should().BeFalse();
        state.UiState.Should().Be(CompanionUiState.Locked);
    }

    [Fact]
    public void ConnectionGuidance_ExplainsRecoveryWithoutChangingAccessOrTimer()
    {
        var state = new LockScreenStateMachine();
        state.ConnectionGuidance.Should().Contain("Local Agent").And.Contain("automatically");
        state.SetConnectionState(true);
        state.ConnectionGuidance.Should().Contain("status unavailable");

        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connecting));
        state.ConnectionGuidance.Should().Contain("Connecting");
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connected));
        state.ConnectionGuidance.Should().BeNull();
        state.UiState.Should().Be(CompanionUiState.Locked);

        state.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "UNLOCK",
            PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), RemainingSeconds = 120, SessionStatus = "ACTIVE" })
        });
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Reconnecting));
        state.ConnectionGuidance.Should().Contain("Reconnecting automatically");
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Disconnected));
        state.ConnectionGuidance.Should().Contain("retry automatically");
        state.SetConnectionState(false);
        state.ConnectionGuidance.Should().Contain("Local Agent");
        state.UiState.Should().Be(CompanionUiState.Active);
        state.RemainingSeconds.Should().Be(120);
        state.TickOneSecond();
        state.RemainingSeconds.Should().Be(119);

        state.SetConnectionState(true);
        state.ApplyIpcMessage(BackendStatus(AgentBackendConnectionState.Connected));
        state.ConnectionGuidance.Should().BeNull();
        state.UiState.Should().Be(CompanionUiState.Active);
        state.ApplyIpcMessage(Enrollment(new(RegistrationStatuses.Revoked, CredentialStatuses.Revoked, true)));
        state.SetConnectionState(false);
        state.ConnectionGuidance.Should().Contain("revoked").And.Contain("Contact the counter");
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK" }).Should().BeFalse();
        state.UiState.Should().Be(CompanionUiState.Locked);
    }

    private static LockScreenIpcMessage BackendStatus(AgentBackendConnectionState state) => new()
    {
        MessageType = AgentBackendConnectionSnapshot.MessageType,
        PayloadJson = JsonSerializer.Serialize(new AgentBackendConnectionSnapshot(state))
    };

    [Fact]
    public async Task NamedPipeIpc_Roundtrip_ExtensionRequest_And_ReconnectReplay()
    {
        string pipeName = $"GamingCafe_IPC_Test_{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);

        int? receivedMinutes = null;
        var extTcs = new TaskCompletionSource<int>();
        server.OnExtensionRequested += mins =>
        {
            receivedMinutes = mins;
            extTcs.TrySetResult(mins);
            return Task.CompletedTask;
        };

        var msgTcs = new TaskCompletionSource<LockScreenIpcMessage>();
        var backendTcs = new TaskCompletionSource<LockScreenIpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connTcs = new TaskCompletionSource<bool>();
        client.OnConnectionChanged += connected => { if (connected) connTcs.TrySetResult(true); };
        var enrollmentTcs = new TaskCompletionSource<LockScreenIpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnMessageReceived += msg =>
        {
            if (msg.MessageType == DeviceEnrollmentSnapshot.MessageType) enrollmentTcs.TrySetResult(msg);
            else if (msg.MessageType == AgentBackendConnectionSnapshot.MessageType) backendTcs.TrySetResult(msg);
            else msgTcs.TrySetResult(msg);
        };
        var approved = new DeviceEnrollmentSnapshot(RegistrationStatuses.Approved, CredentialStatuses.Active, true);
        await server.BroadcastMessageAsync(DeviceEnrollmentSnapshot.MessageType, approved);

        // Pre-seed state before client connects to verify state replay on connect!
        await server.BroadcastMessageAsync("UNLOCK", new LockScreenTimeSyncPayload
        {
            SessionId = Guid.NewGuid(),
            CustomerName = "Pipe Tester",
            RemainingSeconds = 600,
            AllocatedDurationMinutes = 10,
            SessionStatus = "ACTIVE"
        });

        var connected = new AgentBackendConnectionSnapshot(AgentBackendConnectionState.Connected);
        await server.BroadcastMessageAsync(AgentBackendConnectionSnapshot.MessageType, connected);
        server.Start();
        client.Start();

        await Task.WhenAny(connTcs.Task, Task.Delay(4000));
        connTcs.Task.IsCompletedSuccessfully.Should().BeTrue("IPC client should connect to server");

        var replayed = await Task.WhenAny(msgTcs.Task, Task.Delay(4000));
        replayed.Should().Be(msgTcs.Task, "Server should replay latest state on client connect");
        (await msgTcs.Task).MessageType.Should().Be("UNLOCK");
        JsonSerializer.Deserialize<DeviceEnrollmentSnapshot>((await enrollmentTcs.Task.WaitAsync(TimeSpan.FromSeconds(4))).PayloadJson!).Should().Be(approved);

        JsonSerializer.Deserialize<AgentBackendConnectionSnapshot>((await backendTcs.Task.WaitAsync(TimeSpan.FromSeconds(4))).PayloadJson!).Should().Be(connected);

        // Client sends EXTENSION_REQUEST
        bool sent = await client.SendExtensionRequestAsync(30);
        sent.Should().BeTrue();

        await Task.WhenAny(extTcs.Task, Task.Delay(4000));
        receivedMinutes.Should().Be(30);

        // Disconnect & reconnect verification
        client.Stop();
        await Task.Delay(300);
        var reconnectTcs = new TaskCompletionSource<LockScreenIpcMessage>();
        using var client2 = new LockScreenIpcClient(pipeName);
        var reconnectEnrollment = new TaskCompletionSource<LockScreenIpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reconnectBackend = new TaskCompletionSource<LockScreenIpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client2.OnConnectionChanged += isConnected => { if (!isConnected) disconnected.TrySetResult(); };
        client2.OnMessageReceived += msg =>
        {
            if (msg.MessageType == DeviceEnrollmentSnapshot.MessageType) reconnectEnrollment.TrySetResult(msg);
            else if (msg.MessageType == AgentBackendConnectionSnapshot.MessageType) reconnectBackend.TrySetResult(msg);
            else reconnectTcs.TrySetResult(msg);
        };
        client2.Start();

        var replayed2 = await Task.WhenAny(reconnectTcs.Task, Task.Delay(4000));
        replayed2.Should().Be(reconnectTcs.Task, "Server should accept reconnected client and replay state");
        JsonSerializer.Deserialize<DeviceEnrollmentSnapshot>((await reconnectEnrollment.Task.WaitAsync(TimeSpan.FromSeconds(4))).PayloadJson!).Should().Be(approved);
        JsonSerializer.Deserialize<AgentBackendConnectionSnapshot>((await reconnectBackend.Task.WaitAsync(TimeSpan.FromSeconds(4))).PayloadJson!).Should().Be(connected);
        server.Stop();
        await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(4));
    }

    [Fact]
    public void InteractiveSessionLauncher_NeverReportsSession0AsRunning()
    {
        var launcher = new InteractiveSessionLauncher(NullLogger<InteractiveSessionLauncher>.Instance);
        launcher.IsCompanionRunningInSession(0).Should().BeFalse();
        launcher.IsCompanionRunningInSession(0xFFFFFFFF).Should().BeFalse();
    }

    [Fact]
    public async Task CommandExecutor_ForwardsLockAndUnlockToIpcServer()
    {
        var mockIpc = new Mock<ILockScreenIpcServer>();
        mockIpc.Setup(s => s.RequestCommandAsync(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, mockIpc.Object);

        var lockAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.Lock,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
        });
        lockAck.Status.Should().Be("UNKNOWN");
        lockAck.ErrorMessage.Should().Contain("physical lock state is unconfirmed");
        mockIpc.Verify(s => s.RequestCommandAsync("LOCK", It.IsAny<object>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);

        var unlockAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.Unlock,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
        });
        unlockAck.Status.Should().Be("UNKNOWN");
        unlockAck.ErrorMessage.Should().Contain("physical unlock state is unconfirmed");
        mockIpc.Verify(s => s.RequestCommandAsync("UNLOCK", It.IsAny<object>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CommandRequest_RequiresCorrelatedLockScreenResult()
    {
        var pipeName = $"GamingCafe_IPC_Test_{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnConnectionChanged += value => { if (value) connected.TrySetResult(true); };
        client.OnCommandReceived += msg => Task.FromResult(msg.MessageType == "LOCK");
        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Client connection notification can precede server acceptance.
        await Task.Delay(100);
        (await server.RequestCommandAsync("LOCK", null, TimeSpan.FromSeconds(2))).Should().BeTrue();
        (await server.RequestCommandAsync("UNLOCK", null, TimeSpan.FromSeconds(2))).Should().BeFalse();
    }

    [Fact]
    public async Task CommandRequestOutcome_PreservesCompanionRejectionReason()
    {
        var pipeName = $"GamingCafe_IPC_Test_{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnConnectionChanged += value => { if (value) connected.TrySetResult(true); };
        client.OnCommandReceived += _ => Task.FromResult(false);
        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var outcome = await server.RequestCommandOutcomeAsync("LOCK", null, TimeSpan.FromSeconds(2));
        outcome.Accepted.Should().BeFalse();
        outcome.Failure.Should().Be(LockScreenCommandFailure.RejectedByCompanion);
        outcome.Detail.Should().Be("LockScreen rejected the requested state transition.");
    }

    [Fact]
    public async Task CommandRequestOutcome_ReturnsCorrelatedFailureWhenObservationCaptureFaults()
    {
        var pipeName = $"GamingCafe_IPC_Test_{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);
        var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnConnectionChanged += value => { if (value) connected.TrySetResult(true); };
        client.OnCommandReceived += _ => Task.FromResult(true);
        client.ObservationProvider = _ => throw new InvalidOperationException("simulated UI observation fault");
        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var outcome = await server.RequestCommandOutcomeAsync("LOCK", null, TimeSpan.FromSeconds(2));

        outcome.Accepted.Should().BeFalse();
        outcome.Failure.Should().Be(LockScreenCommandFailure.RejectedByCompanion);
        outcome.Detail.Should().Be("LockScreen observation fault: InvalidOperationException.");
    }

    [Fact]
    public async Task AdministrativeLock_SurvivesRecoverySnapshot_AndRejectsExpiredEntitlement()
    {
        var pipeName = $"GamingCafe_IPC_Test_{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnConnectionChanged += value => { if (value) connected.TrySetResult(); };
        client.OnCommandReceived += _ => Task.FromResult(true);
        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        var session = new LockScreenTimeSyncPayload { SessionId = Guid.NewGuid(), RemainingSeconds = 1, SessionStatus = "ACTIVE" };
        await server.BroadcastMessageAsync("UNLOCK", session);
        (await server.RequestCommandAsync("LOCK", null, TimeSpan.FromSeconds(2))).Should().BeTrue();
        await server.BroadcastMessageAsync("UNLOCK", session); // reconnect recovery
        await Task.Delay(1200);
        (await server.RequestCommandAsync("UNLOCK", null, TimeSpan.FromSeconds(2))).Should().BeFalse();
    }

    [Fact]
    public void AdministrativeLockStore_RestartRecoveryAndCorruptionFailClosed()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-lock-");
        try
        {
            var store = new AdministrativeLockStore(directory.FullName);
            store.Load().Should().BeFalse();
            store.Save(true);
            new AdministrativeLockStore(directory.FullName).Load().Should().BeTrue();
            store.Save(false);
            new AdministrativeLockStore(directory.FullName).Load().Should().BeFalse();
            File.WriteAllBytes(Path.Combine(directory.FullName, "administrative-lock.bin"), new byte[] { 1, 2, 3 });
            new AdministrativeLockStore(directory.FullName).Load().Should().BeTrue();
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task AdministrativeLock_AgentRestartReplaysLockDespiteActiveSnapshot()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-lock-restart-");
        try
        {
            using (var first = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
                $"gcms-{Guid.NewGuid():N}", serviceSession: false, lockStoreDirectory: directory.FullName))
            {
                first.Start();
                (await first.RequestCommandAsync("LOCK", null, TimeSpan.FromSeconds(1))).Should().BeFalse();
                first.Stop();
            }
            var pipe = $"gcms-{Guid.NewGuid():N}";
            using var restarted = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance,
                pipe, serviceSession: false, lockStoreDirectory: directory.FullName);
            using var client = new LockScreenIpcClient(pipe);
            var received = new TaskCompletionSource<LockScreenIpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            client.OnMessageReceived += msg => received.TrySetResult(msg);
            restarted.Start();
            await restarted.BroadcastMessageAsync("UNLOCK", new LockScreenTimeSyncPayload {
                SessionId = Guid.NewGuid(), RemainingSeconds = 60, SessionStatus = "ACTIVE", MayClearAdministrativeLock = true });
            client.Start();
            var replay = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            replay.MessageType.Should().Be("LOCK");
            replay.PayloadJson.Should().Contain("administrativeLock");
        }
        finally { directory.Delete(true); }
    }
}
