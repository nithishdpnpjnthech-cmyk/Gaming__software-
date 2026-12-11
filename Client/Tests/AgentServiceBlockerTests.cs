using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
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

/// <summary>DEV-MAN-08: Windows Service startup and recovery blockers found while running the real agent.</summary>
[Collection("ProcessExitCode")]
public class AgentServiceBlockerTests
{
    private static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.IsSystem || new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    // AF01: a corrupt agent_config.json used to be the stimulus here. It is no longer a worker
    // failure: the Agent now degrades to a locked, supervised state instead of crash-looping with
    // no LockScreen (see FailClosedStartupTests). The invariant this test protects - an
    // unrecoverable worker failure exits non-zero so Windows service recovery restarts the Agent -
    // is kept with a stimulus that genuinely cannot be degraded around: the IPC pipe cannot start.
    [Fact]
    public async Task WorkerFailure_SetsNonZeroExitCode_SoServiceRecoveryRestartsTheAgent()
    {
        var config = new Mock<IAgentConfigurationStore>();
        var ipc = new Mock<ILockScreenIpcServer>();
        ipc.Setup(server => server.Start()).Throws(new IOException("The named pipe could not be created."));
        var worker = new AgentWorkerService(config.Object, Mock.Of<IDeviceIdentityManager>(), Mock.Of<IApiClient>(),
            Mock.Of<IHardwareMonitor>(), Mock.Of<ICommandExecutor>(), ipc.Object,
            NullLogger<AgentWorkerService>.Instance);
        var previous = Environment.ExitCode;
        try
        {
            Environment.ExitCode = 0;
            await worker.StartAsync(CancellationToken.None);
            try
            {
                // Bounded on purpose: if a regression lets the worker keep running instead of failing,
                // this test must fail within seconds rather than hang the whole test run.
                await FluentActions.Awaiting(() => worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10)))
                    .Should().ThrowAsync<IOException>();
                Environment.ExitCode.Should().Be(1);
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
            }
        }
        finally
        {
            Environment.ExitCode = previous;
        }
    }

    [Fact]
    public async Task WorkerCancellation_IsACleanStop()
    {
        var config = new Mock<IAgentConfigurationStore>();
        config.Setup(c => c.LoadAsync()).Returns(async () => await Task.Delay(Timeout.Infinite, new CancellationTokenSource(50).Token));
        var worker = new AgentWorkerService(config.Object, Mock.Of<IDeviceIdentityManager>(), Mock.Of<IApiClient>(),
            Mock.Of<IHardwareMonitor>(), Mock.Of<ICommandExecutor>(), Mock.Of<ILockScreenIpcServer>(),
            NullLogger<AgentWorkerService>.Instance);
        var previous = Environment.ExitCode;
        try
        {
            Environment.ExitCode = 0;
            using var stop = new CancellationTokenSource();
            await worker.StartAsync(stop.Token);
            await worker.StopAsync(CancellationToken.None);
            Environment.ExitCode.Should().Be(0);
        }
        finally
        {
            Environment.ExitCode = previous;
        }
    }

    [Fact]
    public async Task UnreadableIdentity_IsReportedAsAccessDenied_AndIsNotReplaced()
    {
        var dir = Directory.CreateTempSubdirectory("GcmsIdentityAcl-");
        var path = Path.Combine(dir.FullName, "identity.bin");
        var original = new DeviceIdentityManager(dir.FullName);
        await original.InitializeAsync();
        var before = await File.ReadAllBytesAsync(path);

        var file = new FileInfo(path);
        var me = WindowsIdentity.GetCurrent().User!;
        var deny = new FileSystemAccessRule(me, FileSystemRights.ReadData, AccessControlType.Deny);
        var acl = file.GetAccessControl();
        acl.AddAccessRule(deny);
        file.SetAccessControl(acl);
        try
        {
            var ex = await FluentActions.Invoking(() => new DeviceIdentityManager(dir.FullName).InitializeAsync())
                .Should().ThrowAsync<UnauthorizedAccessException>();
            ex.Which.Message.Should().Contain("cannot be read");
        }
        finally
        {
            acl = file.GetAccessControl();
            acl.RemoveAccessRule(deny);
            file.SetAccessControl(acl);
        }
        (await File.ReadAllBytesAsync(path)).Should().Equal(before, "the existing identity must never be overwritten");
        dir.Delete(true);
    }

    [Fact]
    public async Task MachineIdentityStore_WithoutSystemOrAdminRights_FailsClearly_WithoutChangingPermissions()
    {
        if (IsElevated()) return; // On an elevated host this would legitimately secure ProgramData; nothing to assert.
        var ex = await FluentActions.Invoking(() => new DeviceIdentityManager().InitializeAsync())
            .Should().ThrowAsync<UnauthorizedAccessException>();
        ex.Which.Message.Should().Contain("must run as the GamingCafeClientAgent Windows Service");
    }
}
