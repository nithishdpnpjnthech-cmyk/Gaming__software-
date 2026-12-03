using System;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class LockScreenTests
{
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
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "UNLOCK", PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload { SessionId = sessionId, RemainingSeconds = 60 }) });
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
        sm.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "RESUME" }).Should().BeTrue();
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
        var connTcs = new TaskCompletionSource<bool>();
        client.OnConnectionChanged += connected => { if (connected) connTcs.TrySetResult(true); };
        client.OnMessageReceived += msg => msgTcs.TrySetResult(msg);

        // Pre-seed state before client connects to verify state replay on connect!
        await server.BroadcastMessageAsync("UNLOCK", new LockScreenTimeSyncPayload
        {
            SessionId = Guid.NewGuid(),
            CustomerName = "Pipe Tester",
            RemainingSeconds = 600,
            AllocatedDurationMinutes = 10,
            SessionStatus = "ACTIVE"
        });

        server.Start();
        client.Start();

        await Task.WhenAny(connTcs.Task, Task.Delay(4000));
        connTcs.Task.IsCompletedSuccessfully.Should().BeTrue("IPC client should connect to server");

        var replayed = await Task.WhenAny(msgTcs.Task, Task.Delay(4000));
        replayed.Should().Be(msgTcs.Task, "Server should replay latest state on client connect");
        (await msgTcs.Task).MessageType.Should().Be("UNLOCK");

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
        client2.OnMessageReceived += msg => reconnectTcs.TrySetResult(msg);
        client2.Start();

        var replayed2 = await Task.WhenAny(reconnectTcs.Task, Task.Delay(4000));
        replayed2.Should().Be(reconnectTcs.Task, "Server should accept reconnected client and replay state");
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
        lockAck.Status.Should().Be("SUCCEEDED");
        mockIpc.Verify(s => s.RequestCommandAsync("LOCK", It.IsAny<object>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Once);

        var unlockAck = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.Unlock,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
        });
        unlockAck.Status.Should().Be("SUCCEEDED");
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
}
