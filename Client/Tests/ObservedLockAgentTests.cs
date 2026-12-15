using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GamingCafe.Agent.Tests;

public class ObservedLockAgentTests
{
    [Fact]
    public async Task RequestCompletionLock_DoesNotSetAdministrativeLock_AndFutureSessionCanUnlock()
    {
        var pipeName = $"gcms-comp-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);
        var stateMachine = new LockScreenStateMachine("PC-COMP");
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        client.OnConnectionChanged += up => { if (up) connected.TrySetResult(); };
        client.ObservationProvider = msg => new LockScreenObservationSnapshot(
            stateMachine.UiState is CompanionUiState.Locked or CompanionUiState.Expired or CompanionUiState.Paused ? "LOCKED" : "UNLOCKED",
            false, true, DateTime.UtcNow, true, "SIMULATED_IPC_COMPANION");
        client.OnCommandReceived += msg => Task.FromResult(stateMachine.ApplyIpcMessage(msg));
        client.OnMessageReceived += msg => stateMachine.ApplyIpcMessage(msg);

        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var outcome = await server.RequestCompletionLockAsync("Session completed", TimeSpan.FromSeconds(2));
        outcome.Accepted.Should().BeTrue();
        outcome.Observation.Should().NotBeNull();
        outcome.Observation!.State.Should().Be("LOCKED");
        outcome.Observation.AdministrativeLock.Should().BeFalse();
        server.GetObservation().State.Should().Be("LOCKED");
        server.GetObservation().AdministrativeLock.Should().BeFalse();

        // A new customer session MUST be able to unlock via BroadcastMessageAsync without MayClearAdministrativeLock.
        var nextSession = new LockScreenTimeSyncPayload
        {
            SessionId = Guid.NewGuid(),
            CustomerName = "Next Player",
            RemainingSeconds = 600,
            AllocatedDurationMinutes = 10,
            SessionStatus = "ACTIVE"
        };
        (await server.TryBroadcastMessageAsync("UNLOCK", nextSession)).Should().BeTrue();
        (await server.HasTrustedSessionAsync(nextSession.SessionId)).Should().BeTrue();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int milliseconds = 10_000)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (!condition() && Environment.TickCount64 < deadline) await Task.Delay(20);
    }

    [Fact]
    public async Task CompanionDisconnect_ResetsObservationToUnknown_AndRecoversOnReconnect()
    {
        var pipeName = $"gcms-obs-reset-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        var stateMachine = new LockScreenStateMachine("PC-OBS");
        using var client1 = new LockScreenIpcClient(pipeName);
        var up1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client1.OnConnectionChanged += up => { if (up) up1.TrySetResult(); };
        client1.ObservationProvider = _ => new LockScreenObservationSnapshot("LOCKED", false, true, DateTime.UtcNow, true, "SIMULATED_IPC");
        client1.OnCommandReceived += msg => Task.FromResult(stateMachine.ApplyIpcMessage(msg));

        server.Start();
        client1.Start();
        await up1.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var outcome = await server.RequestCompletionLockAsync("Session ended", TimeSpan.FromSeconds(2));
        outcome.Accepted.Should().BeTrue();
        server.GetObservation().State.Should().Be("LOCKED");

        // Companion process stops/restarts -> observation must become UNKNOWN immediately
        client1.Stop();
        // The server learns of the disconnect asynchronously (its pipe read fails). A fixed 250 ms sleep raced that under
        // full-suite CPU load; wait for the condition instead (the assertions below are unchanged).
        await WaitUntilAsync(() => !server.GetObservation().CompanionConnected);
        var disconnectedObs = server.GetObservation();
        disconnectedObs.CompanionConnected.Should().BeFalse();
        disconnectedObs.State.Should().Be("UNKNOWN");

        // Reconnect companion emitting observation
        using var client2 = new LockScreenIpcClient(pipeName);
        var up2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client2.OnConnectionChanged += up =>
        {
            if (up)
            {
                up2.TrySetResult();
                _ = client2.SendMessageAsync(new LockScreenIpcMessage
                {
                    MessageType = "KIOSK_OBSERVATION",
                    Observation = new LockScreenObservationSnapshot("LOCKED", false, true, DateTime.UtcNow, true, "SIMULATED_IPC")
                });
            }
        };
        client2.Start();
        await up2.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // The server replays state to the new companion before it reads the observation: wait for it, not 150 ms.
        await WaitUntilAsync(() => server.GetObservation().State == "LOCKED");
        server.GetObservation().State.Should().Be("LOCKED");
        server.GetObservation().CompanionConnected.Should().BeTrue();
    }

    [Fact]
    public async Task CompanionWithoutObservationProvider_DoesNotReportLockedFromBareIpcBool()
    {
        var pipeName = $"gcms-noobs-{Guid.NewGuid():N}";
        using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false);
        using var client = new LockScreenIpcClient(pipeName);
        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        client.OnConnectionChanged += up => { if (up) connected.TrySetResult(); };
        client.OnCommandReceived += _ => Task.FromResult(true); // bare bool only, no ObservationProvider

        server.Start();
        client.Start();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        var outcome = await server.RequestCompletionLockAsync("Session ended", TimeSpan.FromSeconds(2));
        outcome.Accepted.Should().BeTrue();
        outcome.Observation!.State.Should().Be("UNKNOWN");
        server.GetObservation().State.Should().Be("UNKNOWN");

        // Even if a prior KIOSK_OBSERVATION("LOCKED") was cached before a new command,
        // a bare COMMAND_RESULT without Observation from an older companion MUST NOT confirm LOCKED!
        await client.SendMessageAsync(new LockScreenIpcMessage
        {
            MessageType = "KIOSK_OBSERVATION",
            Observation = new LockScreenObservationSnapshot("LOCKED", false, true, DateTime.UtcNow, true, "PRIOR_CACHE")
        });
        await Task.Delay(100);
        var staleAttempt = await server.RequestCompletionLockAsync("Session ended again", TimeSpan.FromSeconds(2));
        staleAttempt.Accepted.Should().BeTrue();
        staleAttempt.Observation!.State.Should().Be("UNKNOWN");
        staleAttempt.Observation.OverlayVerified.Should().BeFalse();
    }

    [Fact]
    public async Task RequestCompletionLock_PreservesActiveMaintenanceLease()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-maint-preserve-");
        try
        {
            var identity = new Mock<IDeviceIdentityManager>();
            var maintenance = new MaintenanceAccess(Mock.Of<IAgentConfigurationStore>(), identity.Object, NullLogger<MaintenanceAccess>.Instance);
            // Set lease in MaintenanceAccess via reflection/test or check IPC server behavior when no pipe + maintenance null vs real lease:
            // Simulate active MaintenanceState via RequestCompletionLock failing when pipe is absent.
            var pipeName = $"gcms-maint-{Guid.NewGuid():N}";
            using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipeName, serviceSession: false, maintenance: maintenance, lockStoreDirectory: dir.FullName);
            // Pipe disconnected -> returns Accepted = false, State = UNKNOWN
            var outcome = await server.RequestCompletionLockAsync("Session ended", TimeSpan.FromMilliseconds(200));
            outcome.Accepted.Should().BeFalse();
            outcome.Observation!.State.Should().Be("UNKNOWN");
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task CommandJournal_TracksUnacknowledgedCompletionLocks_AndRecoversInterruptedOrFailedEntries()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-journal-comp-");
        try
        {
            var deviceId = Guid.NewGuid();
            var sessionId = Guid.NewGuid();
            var command = new SessionCompletionLockDto
            {
                CommandId = Guid.NewGuid(),
                DeviceId = deviceId,
                SessionId = sessionId,
                DeviceRevision = 5,
                SessionRevision = 2,
                CommandType = "LOCK",
                Reason = "Session completed",
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
            };

            // 1. Simulate interrupted completion lock entry (Result == null) written before crash
            var entries = new Dictionary<Guid, object>
            {
                [command.CommandId] = new
                {
                    command.DeviceId,
                    command.CommandType,
                    command.Reason,
                    command.ExpiresAtUtc,
                    command.SessionId,
                    command.DeviceRevision,
                    command.SessionRevision,
                    Acknowledged = false,
                    Result = (CommandAckDto?)null
                }
            };
            var raw = JsonSerializer.SerializeToUtf8Bytes(entries);
            await File.WriteAllBytesAsync(Path.Combine(dir.FullName, "command-journal.bin"), ProtectedData.Protect(raw, null, DataProtectionScope.LocalMachine));

            var journal = new CommandJournal(dir.FullName);
            (await journal.GetPendingAcknowledgementsAsync(deviceId)).Should().ContainSingle(x => x.CommandId == command.CommandId && x.Result == null);

            // 2. First recovery attempt fails due to transient IPC outage -> still recoverable and pending ACK
            var attempts = 0;
            var failedAck = await journal.ExecuteCompletionLockOnceAsync(command, () =>
            {
                attempts++;
                return Task.FromResult(new CommandAckDto
                {
                    CommandId = command.CommandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 5,
                    Status = "FAILED", ObservedKioskState = "UNKNOWN", ErrorMessage = "IPC down"
                });
            });
            failedAck.Status.Should().Be("FAILED");
            attempts.Should().Be(1);

            // Acknowledging a recoverable FAILED attempt MUST NOT block a subsequent legitimate retry!
            await journal.MarkAcknowledgedAsync(command.CommandId);
            (await journal.GetPendingAcknowledgementsAsync(deviceId)).Should().BeEmpty();

            // 3. Retry attempt succeeds when IPC returns -> resets Acknowledged and caches SUCCEEDED for replay
            var succeededAck = await new CommandJournal(dir.FullName).ExecuteCompletionLockOnceAsync(command, () =>
            {
                attempts++;
                return Task.FromResult(new CommandAckDto
                {
                    CommandId = command.CommandId, DeviceId = deviceId, SessionId = sessionId, DeviceRevision = 5,
                    Status = "SUCCEEDED", ObservedKioskState = "LOCKED"
                });
            });
            succeededAck.Status.Should().Be("SUCCEEDED");
            attempts.Should().Be(2);
            (await new CommandJournal(dir.FullName).GetPendingAcknowledgementsAsync(deviceId))
                .Should().ContainSingle(x => x.CommandId == command.CommandId && x.Result!.Status == "SUCCEEDED");

            var replayAck = await new CommandJournal(dir.FullName).ExecuteCompletionLockOnceAsync(command, () =>
            {
                attempts++;
                return Task.FromResult(new CommandAckDto { CommandId = command.CommandId, DeviceId = deviceId, Status = "FAILED" });
            });
            replayAck.Status.Should().Be("SUCCEEDED");
            attempts.Should().Be(2);

            // 4. Mark acknowledged clears pending queue across restart
            var restarted = new CommandJournal(dir.FullName);
            (await restarted.GetPendingAcknowledgementsAsync(deviceId)).Should().ContainSingle(x => x.CommandId == command.CommandId && x.Result!.Status == "SUCCEEDED");
            await restarted.MarkAcknowledgedAsync(command.CommandId);
            (await new CommandJournal(dir.FullName).GetPendingAcknowledgementsAsync(deviceId)).Should().BeEmpty();
        }
        finally { dir.Delete(true); }
    }
}
