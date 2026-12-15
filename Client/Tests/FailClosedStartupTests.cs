using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// AF01 (P0): a damaged agent_config.json or device identity used to end or idle the
/// service BEFORE the IPC server and the companion watchdog started, so after a Windows
/// restart the workstation had no LockScreen at all. These tests start the real
/// AgentWorkerService against the actual failure conditions and require that the
/// workstation stays supervised, the service stays alive, and nothing is overwritten.
/// </summary>
[Collection("ProcessExitCode")]
public class FailClosedStartupTests
{
    private sealed class Harness
    {
        public Mock<IAgentConfigurationStore> Config { get; } = new();
        public Mock<IDeviceIdentityManager> Identity { get; } = new();
        public Mock<ILockScreenIpcServer> Ipc { get; } = new();
        public Mock<IInteractiveSessionLauncher> Launcher { get; } = new();
        public Mock<IApiClient> Api { get; } = new(MockBehavior.Strict);
        public TaskCompletionSource Supervised { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<(string Type, string Payload)> Broadcasts { get; } = new();
        public AgentWorkerService Worker { get; }

        public Harness(EnforcementDecision? decision = null)
        {
            Config.SetupGet(c => c.Config).Returns(new AgentConfig());
            Launcher.Setup(l => l.EnsureCompanionRunning()).Returns(() => { Supervised.TrySetResult(); return true; });
            Ipc.Setup(i => i.BroadcastMessageAsync(It.IsAny<string>(), It.IsAny<object?>()))
                .Returns((string type, object? payload) =>
                {
                    lock (Broadcasts) Broadcasts.Add((type, JsonSerializer.Serialize(payload)));
                    return Task.CompletedTask;
                });
            var maintenance = new MaintenanceAccess(Config.Object, Identity.Object, NullLogger<MaintenanceAccess>.Instance);
            Worker = new AgentWorkerService(Config.Object, Identity.Object, Api.Object, Mock.Of<IHardwareMonitor>(),
                Mock.Of<ICommandExecutor>(), Ipc.Object, NullLogger<AgentWorkerService>.Instance, Launcher.Object,
                maintenance: maintenance)
            {
                EnforcementProvider = () => decision ?? new EnforcementDecision(true, EnforcementReason.Healthy),
                SetupCompanionProvider = () => false,
                StagedLaunchProvider = () => false,
                StartupRepairInterval = TimeSpan.FromMilliseconds(40),
            };
        }

        public bool Announced(bool recoveryRequired)
        {
            lock (Broadcasts)
                return Broadcasts.Any(b => b.Type == "RECOVERY_STATUS" && b.Payload.Contains($"\"recoveryRequired\":{(recoveryRequired ? "true" : "false")}"));
        }
    }

    private static async Task<bool> Eventually(Func<bool> condition, int milliseconds = 4000)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (condition()) return true;
            await Task.Delay(20);
        }
        return condition();
    }

    [Fact]
    public async Task CorruptConfiguration_DoesNotFaultTheWorker_AndTheCompanionStaysSupervised()
    {
        var h = new Harness();
        h.Config.Setup(c => c.LoadAsync()).ThrowsAsync(new InvalidOperationException("ProgramData GamingCafe agent_config.json must contain valid Agent settings."));
        var previous = Environment.ExitCode;
        try
        {
            Environment.ExitCode = 0;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            await h.Worker.StartAsync(timeout.Token);
            await h.Supervised.Task.WaitAsync(timeout.Token);

            h.Worker.ExecuteTask!.IsCompleted.Should().BeFalse("a damaged configuration must not end the service");
            Environment.ExitCode.Should().Be(0, "no crash loop: the service is protecting the workstation");
            h.Ipc.Verify(i => i.Start(), Times.Once);
            (await Eventually(() => h.Announced(recoveryRequired: true))).Should().BeTrue("the LockScreen must be told recovery is required");
            h.Identity.Verify(i => i.InitializeAsync(It.IsAny<bool>()), Times.Never, "identity is not touched until the configuration is valid");

            await h.Worker.StopAsync(timeout.Token);
            h.Worker.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
            h.Api.VerifyNoOtherCalls();
        }
        finally { Environment.ExitCode = previous; }
    }

    public static IEnumerable<object[]> IdentityFaults() =>
    [
        [new InvalidDataException("Legacy identity")],
        [new UnauthorizedAccessException("The protected device identity cannot be read.")],
        [new IOException("The identity store is unavailable.")],
    ];

    [Theory]
    [MemberData(nameof(IdentityFaults))]
    public async Task UnusableIdentity_KeepsTheWorkstationSupervisedWithoutContactingTheBackend(Exception fault)
    {
        var h = new Harness();
        h.Config.Setup(c => c.LoadAsync()).Returns(Task.CompletedTask);
        var attempts = 0;
        h.Identity.Setup(i => i.InitializeAsync(true)).Returns(() => { Interlocked.Increment(ref attempts); return Task.FromException(fault); });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await h.Worker.StartAsync(timeout.Token);
        await h.Supervised.Task.WaitAsync(timeout.Token);

        h.Worker.ExecuteTask!.IsCompleted.Should().BeFalse();
        h.Ipc.Verify(i => i.Start(), Times.Once);
        (await Eventually(() => Volatile.Read(ref attempts) >= 3)).Should().BeTrue("the Agent keeps re-checking so a repair needs no manual restart");
        (await Eventually(() => h.Announced(recoveryRequired: true))).Should().BeTrue();
        await h.Worker.StopAsync(timeout.Token);
        h.Worker.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        h.Api.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RepairedConfiguration_LeavesDegradedModeWithoutARestart()
    {
        var h = new Harness();
        var loads = 0;
        h.Config.Setup(c => c.LoadAsync()).Returns(() =>
            Interlocked.Increment(ref loads) <= 2
                ? Task.FromException(new InvalidOperationException("must contain valid Agent settings"))
                : Task.CompletedTask);
        h.Config.SetupGet(c => c.IsConfigured).Returns(false); // the main loop then idles awaiting setup
        h.Identity.Setup(i => i.InitializeAsync(It.IsAny<bool>())).Returns(Task.CompletedTask);
        h.Identity.SetupGet(i => i.Identity).Returns(new DeviceIdentityData { DeviceCode = "PC-TEST" });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await h.Worker.StartAsync(timeout.Token);

        (await Eventually(() => h.Announced(recoveryRequired: true))).Should().BeTrue();
        (await Eventually(() => h.Announced(recoveryRequired: false))).Should().BeTrue("the recovery notice is withdrawn once the file is repaired");
        h.Worker.ExecuteTask!.IsCompleted.Should().BeFalse();
        h.Identity.Verify(i => i.InitializeAsync(It.IsAny<bool>()), Times.AtLeastOnce);
        await h.Worker.StopAsync(timeout.Token);
        h.Worker.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task RealCorruptIdentityFile_IsPreservedByteForByte_WhileTheWorkstationStaysLocked()
    {
        var directory = Directory.CreateTempSubdirectory("gcms-failclosed-identity-");
        var path = Path.Combine(directory.FullName, "identity.bin");
        try
        {
            var seed = new DeviceIdentityManager(directory.FullName);
            await seed.InitializeAsync();
            using var other = RSA.Create(2048);
            seed.Identity.PrivateKeyBase64 = Convert.ToBase64String(other.ExportPkcs8PrivateKey()); // key/certificate mismatch
            var corrupted = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(seed.Identity), null, DataProtectionScope.LocalMachine);
            await File.WriteAllBytesAsync(path, corrupted);

            var h = new Harness();
            h.Config.Setup(c => c.LoadAsync()).Returns(Task.CompletedTask);
            h.Config.SetupGet(c => c.Config).Returns(new AgentConfig { BackendDeviceId = Guid.NewGuid() });
            var worker = new AgentWorkerService(h.Config.Object, new DeviceIdentityManager(directory.FullName), h.Api.Object,
                Mock.Of<IHardwareMonitor>(), Mock.Of<ICommandExecutor>(), h.Ipc.Object, NullLogger<AgentWorkerService>.Instance,
                h.Launcher.Object, maintenance: new MaintenanceAccess(h.Config.Object, h.Identity.Object, NullLogger<MaintenanceAccess>.Instance))
            {
                EnforcementProvider = () => new EnforcementDecision(true, EnforcementReason.Healthy),
                SetupCompanionProvider = () => false,
                StagedLaunchProvider = () => false,
                StartupRepairInterval = TimeSpan.FromMilliseconds(40),
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            await worker.StartAsync(timeout.Token);
            await h.Supervised.Task.WaitAsync(timeout.Token);
            await Task.Delay(400, timeout.Token); // several re-check cycles while degraded

            worker.ExecuteTask!.IsCompleted.Should().BeFalse();
            (await File.ReadAllBytesAsync(path)).Should().Equal(corrupted, "an existing identity is never overwritten or regenerated");
            Directory.GetFiles(directory.FullName).Should().ContainSingle();
            await worker.StopAsync(timeout.Token);
            worker.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task IpcServerStartsBeforeConfigurationIsRead_AndCompanionSupervisionRunsDespiteIt()
    {
        // Ordering contract: IPC server, then companion supervision, then configuration/identity.
        var h = new Harness();
        var order = new List<string>();
        h.Ipc.Setup(i => i.Start()).Callback(() => { lock (order) order.Add("ipc"); });
        h.Launcher.Setup(l => l.EnsureCompanionRunning()).Returns(() => { lock (order) order.Add("companion"); h.Supervised.TrySetResult(); return true; });
        h.Config.Setup(c => c.LoadAsync()).Returns(() => { lock (order) order.Add("config"); return Task.FromException(new InvalidOperationException("bad")); });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await h.Worker.StartAsync(timeout.Token);
        await h.Supervised.Task.WaitAsync(timeout.Token);
        await Eventually(() => { lock (order) return order.Contains("config"); });
        await h.Worker.StopAsync(timeout.Token);

        lock (order)
        {
            order.IndexOf("ipc").Should().Be(0, "the pipe must exist before anything that can fail");
            order.Should().Contain("companion").And.Contain("config");
        }
    }

    [Fact]
    public async Task UnrecoverableStartupFailure_StillExitsNonZero_SoServiceRecoveryRestartsTheAgent()
    {
        // The IPC pipe is the one thing the Agent cannot degrade around: without it the
        // companion can never be told anything. That must still fault the service.
        var h = new Harness();
        h.Ipc.Setup(i => i.Start()).Throws(new IOException("The named pipe could not be created."));
        var previous = Environment.ExitCode;
        try
        {
            Environment.ExitCode = 0;
            await h.Worker.StartAsync(CancellationToken.None);
            await FluentActions.Awaiting(() => h.Worker.ExecuteTask!).Should().ThrowAsync<IOException>();
            Environment.ExitCode.Should().Be(1);
        }
        finally { Environment.ExitCode = previous; }
    }

    [Fact]
    public async Task EnforcedButDamagedState_AnnouncesRecoveryRequiredToTheLockScreen()
    {
        // Watchdog path: enforcement stays ON, the persisted state is damaged.
        var h = new Harness(new EnforcementDecision(true, EnforcementReason.MarkerMissingLedgerPresent));
        h.Config.Setup(c => c.LoadAsync()).Returns(Task.CompletedTask);
        h.Config.SetupGet(c => c.IsConfigured).Returns(false);
        h.Identity.Setup(i => i.InitializeAsync(It.IsAny<bool>())).Returns(Task.CompletedTask);
        h.Identity.SetupGet(i => i.Identity).Returns(new DeviceIdentityData { DeviceCode = "PC-TEST" });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await h.Worker.StartAsync(timeout.Token);
        await h.Supervised.Task.WaitAsync(timeout.Token);

        (await Eventually(() => h.Announced(recoveryRequired: true))).Should().BeTrue();
        await h.Worker.StopAsync(timeout.Token);
    }

    [Fact]
    public async Task NotEnforcedStagedWorkstation_IsNotForcedUnderSupervision()
    {
        var h = new Harness(new EnforcementDecision(false, EnforcementReason.NeverEnabled));
        h.Config.Setup(c => c.LoadAsync()).ThrowsAsync(new InvalidOperationException("bad"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await h.Worker.StartAsync(timeout.Token);
        await Task.Delay(250, timeout.Token);
        await h.Worker.StopAsync(timeout.Token);

        h.Launcher.Verify(l => l.EnsureCompanionRunning(), Times.Never,
            "only a workstation with no record of protection may be left open (staged setup)");
    }
}
