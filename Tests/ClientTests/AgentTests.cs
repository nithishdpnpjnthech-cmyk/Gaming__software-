using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Moq;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class AgentTests
{
    [Fact]
    public void RecoveryFailure_ExplicitAuthorizationAndInvalidStateFailClosed()
    {
        AgentWorkerService.CanRetainTrustedSessionAfterRecoveryError(new HubException("Device is not authorized."), HubConnectionState.Connected).Should().BeFalse();
        AgentWorkerService.CanRetainTrustedSessionAfterRecoveryError(new HubException("An unexpected error occurred."), HubConnectionState.Connected).Should().BeFalse();
        AgentWorkerService.CanRetainTrustedSessionAfterRecoveryError(new AgentWorkerService.SessionQueryUnavailableException(), HubConnectionState.Connected).Should().BeTrue();
        AgentWorkerService.CanRetainTrustedSessionAfterRecoveryError(new OperationCanceledException(), HubConnectionState.Connected).Should().BeTrue();
        AgentWorkerService.CanRetainTrustedSessionAfterRecoveryError(new InvalidDataException("corrupt"), HubConnectionState.Disconnected).Should().BeFalse();
        AgentWorkerService.CanRetainTrustedSessionAfterRecoveryError(new IOException("storage"), HubConnectionState.Disconnected).Should().BeFalse();
    }
    [Fact]
    public void OrderedSnapshots_RejectOlderOrConflictingStateAcrossSessions()
    {
        var local = Guid.NewGuid(); var device = Guid.NewGuid(); var session = Guid.NewGuid();
        var previous = new SessionOrderingStore.Snapshot(1, local, device, 12, session, 4, "ACTIVE");
        var current = new OrderedSessionSnapshotDto { DeviceId = device, DeviceRevision = 11, SessionRevision = 4,
            Session = new ClientSessionNotificationDto { DeviceId = device, SessionId = session, SessionStatus = "ACTIVE" } };
        AgentWorkerService.IsOrderingCompatible(previous, current).Should().BeFalse();
        current.DeviceRevision = 12;
        AgentWorkerService.IsOrderingCompatible(previous, current).Should().BeTrue();
        current.Session!.SessionStatus = "PAUSED";
        AgentWorkerService.IsOrderingCompatible(previous, current).Should().BeFalse();
        current.DeviceRevision = 13;
        current.SessionRevision = 3;
        AgentWorkerService.IsOrderingCompatible(previous, current).Should().BeFalse();
        current.Session.SessionId = Guid.NewGuid();
        AgentWorkerService.IsOrderingCompatible(previous, current).Should().BeTrue();
        current.DeviceRevision = 12;
        AgentWorkerService.IsOrderingCompatible(previous, current).Should().BeFalse();
    }
    [Fact]
    public void UiWatchdog_RequiresConsecutiveTimeoutsAndLimitsRestartRate()
    {
        var policy = new UiWatchdogPolicy();
        policy.ShouldRestart(UiProbeResult.TimedOut, 0).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.Unsupported, 1).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 2).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 3).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 4).Should().BeTrue();
        for (var i = 0; i < 5; i++) policy.ShouldRestart(UiProbeResult.TimedOut, 5 + i).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 60_004).Should().BeTrue();
        policy.ShouldRestart(UiProbeResult.TimedOut, 120_004).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 120_005).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 120_006).Should().BeTrue();
        policy.ShouldRestart(UiProbeResult.TimedOut, 180_006).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 180_007).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 180_008).Should().BeFalse();
        policy.ShouldRestart(UiProbeResult.TimedOut, 900_004).Should().BeTrue();
    }
    [Fact]
    public async Task PowerProcessObserver_DistinguishesSchedulingFailureAndUnknown()
    {
        (await PowerProcessObserver.ObserveAsync(_ => Task.FromResult(0), TimeSpan.FromSeconds(1))).Status.Should().Be("SCHEDULED");
        (await PowerProcessObserver.ObserveAsync(_ => Task.FromResult(5), TimeSpan.FromSeconds(1))).Status.Should().Be("FAILED");
        (await PowerProcessObserver.ObserveAsync(async token => { await Task.Delay(1000, token); return 0; }, TimeSpan.FromMilliseconds(10))).Status.Should().Be("UNKNOWN");
    }

    [Theory]
    [InlineData("SLEEP", false)]
    [InlineData("HIBERNATE", true)]
    public async Task Suspend_ReportsUnsupportedFailureAndUnconfirmedOutcome(string type, bool hibernate)
    {
        var native = new Mock<IWindowsSuspend>();
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, suspend: native.Object);
        var command = new DeviceCommandDto { CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CommandType = type, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1) };
        native.Setup(x => x.IsAllowed(hibernate)).Returns(false);
        (await executor.ExecuteCommandAsync(command)).Status.Should().Be("UNSUPPORTED");
        native.Verify(x => x.Suspend(It.IsAny<bool>()), Times.Never);
        native.Setup(x => x.IsAllowed(hibernate)).Returns(true);
        native.Setup(x => x.Suspend(hibernate)).Returns((false, 5));
        var failed = await executor.ExecuteCommandAsync(command);
        failed.Status.Should().Be("FAILED");
        failed.ErrorMessage.Should().Contain("5");
        native.Setup(x => x.Suspend(hibernate)).Returns((true, 0));
        (await executor.ExecuteCommandAsync(command)).Status.Should().Be("UNKNOWN");
    }
    [Fact]
    public void SessionRecovery_OnlyUnlocksForActiveSessionWithTimeRemaining()
    {
        AgentWorkerService.GetRecoveryAction(null).Should().Be("LOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "ACTIVE", RemainingSeconds = 1 }).Should().Be("UNLOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "ACTIVE", RemainingSeconds = 0 }).Should().Be("LOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "PAUSED", RemainingSeconds = 100 }).Should().Be("PAUSE");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "CREATED", RemainingSeconds = 100 }).Should().Be("LOCK");
    }

    [Fact]
    public void SessionEnd_IgnoresOtherSessionOrDevice()
    {
        var device = Guid.NewGuid();
        var current = Guid.NewGuid();
        var notification = new ClientSessionEndedNotificationDto { DeviceId = device, SessionId = current };
        AgentWorkerService.ShouldApplySessionEnd(current, device, notification).Should().BeTrue();
        AgentWorkerService.ShouldApplySessionEnd(Guid.NewGuid(), device, notification).Should().BeFalse();
        AgentWorkerService.ShouldApplySessionEnd(current, Guid.NewGuid(), notification).Should().BeFalse();
        notification.SessionId = Guid.Empty;
        AgentWorkerService.ShouldApplySessionEnd(current, device, notification).Should().BeFalse();
    }

    [Fact]
    public void SessionNotification_IgnoresOtherSessionOrDevice()
    {
        var device = Guid.NewGuid();
        var current = Guid.NewGuid();
        var notification = new ClientSessionNotificationDto { DeviceId = device, SessionId = current, SessionStatus = "ACTIVE" };
        AgentWorkerService.ShouldApplySessionNotification(current, device, notification).Should().BeTrue();
        AgentWorkerService.ShouldApplySessionNotification(Guid.Empty, device, notification).Should().BeTrue();
        AgentWorkerService.ShouldApplySessionNotification(Guid.NewGuid(), device, notification).Should().BeFalse();
        AgentWorkerService.ShouldApplySessionNotification(current, Guid.NewGuid(), notification).Should().BeFalse();
        notification.SessionId = Guid.Empty;
        AgentWorkerService.ShouldApplySessionNotification(current, device, notification).Should().BeFalse();
    }

    [Fact]
    public void UnlockCapableNotifications_RequireConfiguredDeviceAndSessionBeforeReconciliation()
    {
        var device = Guid.NewGuid();
        var notification = new ClientSessionNotificationDto { DeviceId = device, SessionId = Guid.NewGuid() };
        AgentWorkerService.ShouldReconcileNotification(device, notification).Should().BeTrue();
        AgentWorkerService.ShouldReconcileNotification(Guid.NewGuid(), notification).Should().BeFalse();
        AgentWorkerService.ShouldReconcileNotification(null, notification).Should().BeFalse();
        notification.SessionId = Guid.Empty;
        AgentWorkerService.ShouldReconcileNotification(device, notification).Should().BeFalse();
    }

    [Fact]
    public void RecoveryActivationRequiresATestedReadableCurrentCredential()
    {
        var verifier = new byte[49];
        verifier[0] = 1;
        var credential = ProtectedData.Protect(verifier, null, DataProtectionScope.LocalMachine);
        var proof = Convert.ToHexString(SHA256.HashData(credential));
        verifier[1] = 1;
        var rotated = ProtectedData.Protect(verifier, null, DataProtectionScope.LocalMachine);
        var corrupt = new byte[49];

        Assert.True(MaintenanceAccess.MatchesRecoveryTest(credential, proof));
        Assert.False(MaintenanceAccess.MatchesRecoveryTest(credential, null));
        Assert.False(MaintenanceAccess.MatchesRecoveryTest(null, proof));
        Assert.False(MaintenanceAccess.MatchesRecoveryTest(rotated, proof));
        Assert.False(MaintenanceAccess.MatchesRecoveryTest(corrupt, Convert.ToHexString(SHA256.HashData(corrupt))));
    }

    [Fact]
    public void EmergencyCredential_RejectsWrongShortAndCorruptCredentials()
    {
        const string password = "synthetic-maintenance-test-password";
        var verifier = new byte[49];
        verifier[0] = 1;
        RandomNumberGenerator.Fill(verifier.AsSpan(1, 16));
        Rfc2898DeriveBytes.Pbkdf2(password, verifier.AsSpan(1, 16), verifier.AsSpan(17), 600_000, HashAlgorithmName.SHA256);
        var protectedVerifier = ProtectedData.Protect(verifier, null, DataProtectionScope.LocalMachine);
        var verify = typeof(MaintenanceAccess).GetMethod("Verify", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        bool Check(string candidate, byte[] bytes) => (bool)verify.Invoke(null, [candidate, bytes])!;
        Check(password, protectedVerifier).Should().BeTrue();
        Check("incorrect-maintenance-test-password", protectedVerifier).Should().BeFalse();
        Check("short", protectedVerifier).Should().BeFalse();
        Check(password, [1, 2, 3]).Should().BeFalse();
        CryptographicOperations.ZeroMemory(verifier);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid-base64")]
    [InlineData("different-key")]
    public async Task ExistingInvalidIdentityIsPreservedAndCannotSign(string? privateKey)
    {
        var directory = Directory.CreateTempSubdirectory("GamingCafeInvalidIdentity-");
        var path = Path.Combine(directory.FullName, "identity.bin");
        try
        {
            var manager = new DeviceIdentityManager(directory.FullName);
            await manager.InitializeAsync();
            using var other = RSA.Create(2048);
            manager.Identity.PrivateKeyBase64 = privateKey == "different-key"
                ? Convert.ToBase64String(other.ExportPkcs8PrivateKey()) : privateKey;
            var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(manager.Identity), null,
                DataProtectionScope.LocalMachine);
            await File.WriteAllBytesAsync(path, bytes);

            var restarted = new DeviceIdentityManager(directory.FullName);
            await Assert.ThrowsAsync<InvalidDataException>(() => restarted.InitializeAsync());
            Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
            Assert.Throws<InvalidOperationException>(() => restarted.SignChallenge("test"));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    [Fact]
    public async Task InvalidIdentityKeepsWorkerRunningWithoutLaunchingLockScreenOrStartingIpc()
    {
        var config = new Mock<IAgentConfigurationStore>();
        config.Setup(store => store.LoadAsync()).Returns(Task.CompletedTask);
        config.SetupGet(store => store.Config).Returns(new AgentConfig());
        var identity = new Mock<IDeviceIdentityManager>();
        var attempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        identity.Setup(manager => manager.InitializeAsync(true)).Returns(() =>
        {
            attempted.SetResult();
            return Task.FromException(new InvalidDataException("Legacy identity"));
        });
        var api = new Mock<IApiClient>(MockBehavior.Strict);
        var ipc = new Mock<ILockScreenIpcServer>();
        var launcher = new Mock<IInteractiveSessionLauncher>();
        var maintenance = new MaintenanceAccess(config.Object, identity.Object, NullLogger<MaintenanceAccess>.Instance);
        using var worker = new AgentWorkerService(config.Object, identity.Object, api.Object,
            Mock.Of<IHardwareMonitor>(), Mock.Of<ICommandExecutor>(), ipc.Object,
            NullLogger<AgentWorkerService>.Instance, launcher.Object, maintenance: maintenance);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await worker.StartAsync(timeout.Token);
        await attempted.Task.WaitAsync(timeout.Token);
        Assert.False(worker.ExecuteTask!.IsCompleted);
        await worker.StopAsync(timeout.Token);
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
        ipc.Verify(server => server.Start(), Times.Never);
        launcher.Verify(launch => launch.EnsureCompanionRunning(), Times.Never);
        api.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MissingIdentityForAnEnrolledAgentDoesNotCreateAReplacement()
    {
        var directory = Directory.CreateTempSubdirectory("GamingCafeMissingIdentity-");
        try
        {
            var manager = new DeviceIdentityManager(directory.FullName);
            await Assert.ThrowsAsync<InvalidDataException>(() => manager.InitializeAsync(allowNewIdentity: false));
            Assert.Empty(directory.GetFiles());
        }
        finally
        {
            directory.Delete();
        }
    }

    [Fact]
    public async Task DeviceIdentityManager_GeneratesStableDeviceCodeAndX509Certificate()
    {
        var directory = Directory.CreateTempSubdirectory("GamingCafeIdentity-");
        try
        {
            var manager = new DeviceIdentityManager(directory.FullName);
            await manager.InitializeAsync();

            manager.Identity.DeviceCode.Should().StartWith("PC-");
            manager.Identity.CertificateThumbprint.Should().NotBeNullOrEmpty();
            manager.Identity.CertificateSubject.Should().Contain(manager.Identity.DeviceCode);

            var restarted = new DeviceIdentityManager(directory.FullName);
            await restarted.InitializeAsync();
            restarted.Identity.LocalDeviceId.Should().Be(manager.Identity.LocalDeviceId);
            restarted.Identity.CertificateThumbprint.Should().Be(manager.Identity.CertificateThumbprint);

            const string challenge = "TEST_CHALLENGE_NONCE_12345";
            var signature = manager.SignChallenge(challenge);
            signature.Should().NotBeNullOrEmpty();
            restarted.SignChallenge(challenge).Should().Be(signature);
        }
        finally
        {
            File.Delete(Path.Combine(directory.FullName, "identity.bin"));
            directory.Delete();
        }
    }

    [Fact]
    public async Task DeviceIdentity_PersistsBackendRegistrationAndRejectsConflicts()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-identity-");
        try
        {
            var manager = new DeviceIdentityManager(directory.FullName);
            await manager.InitializeAsync();
            var id = Guid.NewGuid();
            await manager.SaveBackendRegistrationAsync(id, "https://cafe.example:5022");
            var restarted = new DeviceIdentityManager(directory.FullName);
            await restarted.InitializeAsync();
            restarted.Identity.BackendDeviceId.Should().Be(id);
            restarted.Identity.BackendServerUrl.Should().Be("https://cafe.example:5022");
            await FluentActions.Invoking(() => restarted.SaveBackendRegistrationAsync(Guid.NewGuid(), "https://cafe.example:5022"))
                .Should().ThrowAsync<InvalidOperationException>();
            var afterFailure = new DeviceIdentityManager(directory.FullName);
            await afterFailure.InitializeAsync();
            afterFailure.Identity.BackendDeviceId.Should().Be(id);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void HardwareMonitor_CollectsRealisticTelemetryMetrics()
    {
        // Arrange
        var monitor = new HardwareMonitor();
        var deviceId = Guid.NewGuid();

        // Act
        var telemetry = monitor.CollectTelemetry(deviceId, "1.0.0");

        // Assert
        telemetry.Should().NotBeNull();
        telemetry.DeviceId.Should().Be(deviceId);
        telemetry.AgentVersion.Should().Be("1.0.0");
        telemetry.PowerState.Should().Be("ON");
        telemetry.CpuUsagePercent.Should().BeNull();
        telemetry.GpuUsagePercent.Should().BeNull();
        if (telemetry.GpuName != null) telemetry.GpuName.Should().NotBeNullOrWhiteSpace();
        telemetry.ActiveWindowsUser.Should().BeNull();
        if (telemetry.RamUsagePercent.HasValue) telemetry.RamUsagePercent.Value.Should().BeInRange(0.0, 100.0);
        if (telemetry.DiskUsagePercent.HasValue) telemetry.DiskUsagePercent.Value.Should().BeInRange(0.0, 100.0);
    }

    [Fact]
    public async Task CommandExecutor_RejectsUnlockWithoutIpcService()
    {
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
        var result = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.Unlock, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1)
        });

        result.Status.Should().Be("FAILED");
    }

    [Fact]
    public async Task CommandExecutor_DoesNotReportUnimplementedSessionCommandAsSuccessful()
    {
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
        var result = await executor.ExecuteCommandAsync(new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.StartSession,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(1)
        });

        result.Status.Should().Be("FAILED");
        result.ErrorMessage.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task CommandExecutor_RejectsUnknownArbitraryCommands()
    {
        // Arrange
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
        var cmd = new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = "EXECUTE_ARBITRARY_POWERSHELL",
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
        };

        // Act
        var ack = await executor.ExecuteCommandAsync(cmd);

        // Assert
        ack.Status.Should().Be("FAILED");
        ack.ErrorMessage.Should().Contain("not permitted");
    }

    [Fact]
    public async Task CommandExecutor_RequiresConnectedAgentForStatusRefresh()
    {
        // Arrange
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
        var cmd = new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.GetStatus,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
        };

        // Act
        var ack = await executor.ExecuteCommandAsync(cmd);

        // Assert
        ack.Status.Should().Be("FAILED");
    }

    [Fact]
    public async Task CommandExecutor_RejectsExpiredCommands()
    {
        // Arrange
        var executor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
        var cmd = new DeviceCommandDto
        {
            CommandId = Guid.NewGuid(),
            DeviceId = Guid.NewGuid(),
            CommandType = CommandTypes.GetStatus,
            ExpiresAtUtc = DateTime.UtcNow.AddMinutes(-5) // Expired in the past!
        };

        // Act
        var ack = await executor.ExecuteCommandAsync(cmd);

        // Assert
        ack.Status.Should().Be("EXPIRED");
        ack.ErrorMessage.Should().Contain("expired");
    }

    [Fact]
    public async Task CommandJournalWithCommandExecutor_ReportsLockSuccessOrFailureAndDeduplicatesReconnect()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-agent-exec-");
        try
        {
            var deviceId = Guid.NewGuid();
            var journal = new CommandJournal(dir.FullName);

            // 1. Failing LOCK when LockScreen IPC is unavailable + reconnect deduplication
            var failDto = new DeviceCommandDto
            {
                CommandId = Guid.NewGuid(), DeviceId = deviceId,
                CommandType = CommandTypes.Lock, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
            };
            var failingExecutor = new CommandExecutor(NullLogger<CommandExecutor>.Instance);
            var executions = 0;
            var failResult = await journal.ExecuteOnceAsync(failDto, async () =>
            {
                Interlocked.Increment(ref executions);
                return await failingExecutor.ExecuteCommandAsync(failDto);
            });
            failResult.Status.Should().Be("FAILED");
            failResult.ErrorMessage.Should().Be("Lock screen communication is unavailable.");
            executions.Should().Be(1);

            var replayFail = await journal.ExecuteOnceAsync(failDto, async () =>
            {
                Interlocked.Increment(ref executions);
                return await failingExecutor.ExecuteCommandAsync(failDto);
            });
            replayFail.Status.Should().Be("FAILED");
            executions.Should().Be(1, "reconnected duplicate delivery must not execute again");

            // 2. Successful LOCK when LockScreen IPC confirms lock
            var ipc = new Mock<ILockScreenIpcServer>();
            ipc.Setup(server => server.RequestCommandAsync("LOCK", It.IsAny<object?>(), It.IsAny<TimeSpan>()))
                .ReturnsAsync(true);
            var successDto = new DeviceCommandDto
            {
                CommandId = Guid.NewGuid(), DeviceId = deviceId,
                CommandType = CommandTypes.Lock, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(2)
            };
            var succeedingExecutor = new CommandExecutor(NullLogger<CommandExecutor>.Instance, ipcServer: ipc.Object);
            var okResult = await journal.ExecuteOnceAsync(successDto, () => succeedingExecutor.ExecuteCommandAsync(successDto));
            okResult.Status.Should().Be("SUCCEEDED");
            ipc.Verify(server => server.RequestCommandAsync("LOCK", It.IsAny<object?>(), It.IsAny<TimeSpan>()), Times.Once);
        }
        finally { dir.Delete(true); }
    }
}
