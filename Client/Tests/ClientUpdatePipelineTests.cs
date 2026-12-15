using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Updates;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// The remote update from request to verified outcome: nothing reports success until the new Agent proves its version,
/// its service and its Lock Screen, and every refusal leaves the PC on the version it already runs.
/// </summary>
public sealed class ClientUpdatePipelineTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("gcms-update-pipeline-");
    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("signed-installer-payload");
    private static readonly string GoodSha = Convert.ToHexString(SHA256.HashData(Bytes));

    public void Dispose() { try { _dir.Delete(true); } catch (IOException) { } }

    private sealed class PayloadHandler(byte[] bytes, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes) });
        }
    }

    private sealed class RecordingProgress : IUpdateProgress
    {
        public List<string> Phases { get; } = [];
        public bool IsConnected { get; set; } = true;
        public Task ReportAsync(Guid commandId, string phase, string? detail, CancellationToken ct = default) { lock (Phases) Phases.Add(phase); return Task.CompletedTask; }
    }

    private static ClientUpdateOptions Options(string running = "1.0.2.12", string? packageVersion = "1.0.2.14", long freeBytes = 10L << 30) => new()
    {
        CurrentVersion = () => running,
        FileVersionReader = _ => packageVersion,
        FreeSpaceBytes = _ => freeBytes,
        ReplacementWait = TimeSpan.FromMilliseconds(50),
        PollInterval = TimeSpan.FromMilliseconds(10),
        LockScreenWait = TimeSpan.FromMilliseconds(100),
        ConnectionWait = TimeSpan.FromMilliseconds(50),
        InstallerWait = TimeSpan.FromMilliseconds(50),
        InstallerStillRunning = () => false,
    };

    private static Mock<ILockScreenIpcServer> Ipc(bool session = false)
    {
        var ipc = new Mock<ILockScreenIpcServer>();
        ipc.SetupGet(x => x.HasActiveCustomerSession).Returns(session);
        return ipc;
    }

    private static DeviceCommandDto Command() => new()
    {
        CommandId = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CommandType = CommandTypes.UpdateClient, ExpiresAtUtc = DateTime.UtcNow.AddMinutes(25),
    };

    private (ClientUpdateCoordinator Coordinator, ClientUpdateStateStore Store, RecordingProgress Progress, PayloadHandler Http) Build(
        ILockScreenIpcServer ipc, IClientUpdateLauncher? launcher, ClientUpdateOptions options, bool signatureValid = true, byte[]? payload = null,
        IHostApplicationLifetime? lifetime = null)
    {
        var verifier = new Mock<IAuthenticodeVerifier>();
        verifier.Setup(x => x.VerifyFileSignature(It.IsAny<string>())).Returns((signatureValid, signatureValid ? "Trusted" : "Not trusted"));
        var store = new ClientUpdateStateStore(_dir.FullName);
        var progress = new RecordingProgress();
        var http = new PayloadHandler(payload ?? Bytes);
        var coordinator = new ClientUpdateCoordinator(ipc, NullLogger<ClientUpdateCoordinator>.Instance, new SignedUpdateVerifier(verifier.Object),
            () => new HttpMessageInvoker(http), launcher, _dir.FullName, store, progress, null, lifetime, options);
        return (coordinator, store, progress, http);
    }

    private static Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> Run(ClientUpdateCoordinator c, DeviceCommandDto cmd, string sha = "", string version = "1.0.2.14") =>
        c.CoordinateUpdateAsync(version, "https://cafe.local/api/client-updates/packages/" + version + "/download", sha == "" ? GoodSha : sha, cmd, CancellationToken.None);

    [Fact]
    public async Task BadDigest_FailsAndNeverStartsTheInstaller()
    {
        var launcher = new Mock<IClientUpdateLauncher>();
        var t = Build(Ipc().Object, launcher.Object, Options());
        var result = await Run(t.Coordinator, Command(), new string('F', 64));
        result.Status.Should().Be("FAILED");
        launcher.Verify(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        t.Store.Load().Should().BeNull();
    }

    [Fact]
    public async Task UntrustedSignature_FailsEvenWhenTheHashMatches()
    {
        var launcher = new Mock<IClientUpdateLauncher>();
        var t = Build(Ipc().Object, launcher.Object, Options(), signatureValid: false);
        var result = await Run(t.Coordinator, Command());
        result.Status.Should().Be("FAILED");
        result.Message.Should().Contain("Not trusted");
        launcher.Verify(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task NoLauncher_NeverReportsSuccess()
    {
        var t = Build(Ipc().Object, launcher: null, Options());
        var result = await Run(t.Coordinator, Command());
        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("cannot install updates");
    }

    [Fact]
    public async Task ActiveCustomerSession_BlocksBeforeAnyDownload()
    {
        var launcher = new Mock<IClientUpdateLauncher>();
        var t = Build(Ipc(session: true).Object, launcher.Object, Options());
        var result = await Run(t.Coordinator, Command());
        result.Status.Should().Be("FAILED");
        result.Message.Should().Contain("session");
        t.Http.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("1.0.2.14", "1.0.2.14", "already runs")]
    [InlineData("1.0.2.15", "1.0.2.14", "Downgrades")]
    public async Task SameOrOlderVersion_IsRefused(string running, string target, string expected)
    {
        var t = Build(Ipc().Object, new Mock<IClientUpdateLauncher>().Object, Options(running));
        var result = await Run(t.Coordinator, Command(), version: target);
        result.Status.Should().Be("FAILED");
        result.Message.Should().Contain(expected);
        t.Http.Calls.Should().Be(0);
    }

    [Fact]
    public async Task PackageWhoseFileVersionDiffers_IsRefused()
    {
        var launcher = new Mock<IClientUpdateLauncher>();
        var t = Build(Ipc().Object, launcher.Object, Options(packageVersion: "1.0.2.99"));
        var result = await Run(t.Coordinator, Command());
        result.Status.Should().Be("FAILED");
        result.Message.Should().Contain("1.0.2.99");
        launcher.Verify(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task LowDiskSpace_IsRefusedBeforeDownloading()
    {
        var t = Build(Ipc().Object, new Mock<IClientUpdateLauncher>().Object, Options(freeBytes: 10L << 20));
        var result = await Run(t.Coordinator, Command());
        result.Message.Should().Contain("disk space");
        t.Http.Calls.Should().Be(0);
    }

    [Fact]
    public async Task InstallerReportsSuccess_ButAgentIsNotReplaced_IsAFailure()
    {
        var launcher = new Mock<IClientUpdateLauncher>();
        launcher.Setup(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), "1.0.2.14", It.IsAny<CancellationToken>())).ReturnsAsync((true, "ok"));
        var t = Build(Ipc().Object, launcher.Object, Options());
        var result = await Run(t.Coordinator, Command());
        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("not replaced");
        t.Store.Load().Should().BeNull("a finished attempt leaves no pending state");
    }

    [Fact]
    public async Task InstallerFailure_ClearsStateAndReportsTheReason()
    {
        var launcher = new Mock<IClientUpdateLauncher>();
        launcher.Setup(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((false, "Rolled back."));
        var t = Build(Ipc().Object, launcher.Object, Options());
        var result = await Run(t.Coordinator, Command());
        result.Message.Should().Be("Rolled back.");
        t.Store.Load().Should().BeNull();
    }

    [Fact]
    public async Task ServiceStopDuringInstall_KeepsThePendingStateForTheNewAgent()
    {
        using var stopping = new CancellationTokenSource();
        var lifetime = new Mock<IHostApplicationLifetime>();
        lifetime.SetupGet(x => x.ApplicationStopping).Returns(stopping.Token);
        var launcher = new Mock<IClientUpdateLauncher>();
        launcher.Setup(x => x.ExecuteVerifiedInstallerAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns<string, string, CancellationToken>(async (_, _, token) => { stopping.Cancel(); await Task.Delay(Timeout.Infinite, token); return (true, ""); });
        var cmd = Command();
        var t = Build(Ipc().Object, launcher.Object, Options(), lifetime: lifetime.Object);

        var act = () => Run(t.Coordinator, cmd);
        await act.Should().ThrowAsync<OperationCanceledException>();
        t.Store.Load().Should().NotBeNull();
        t.Store.Load()!.CommandId.Should().Be(cmd.CommandId);
        t.Progress.Phases.Should().Contain(UpdatePhases.InstallStarted).And.NotContain(UpdatePhases.Failed);
    }

    // --- After the restart ---------------------------------------------------------------------------------------

    private async Task<(UpdateResumeService Service, CommandJournal Journal, ClientUpdateState State, RecordingProgress Progress)> PendingUpdateAsync(
        ClientUpdateOptions options, Mock<ILockScreenIpcServer> ipc)
    {
        var cmd = Command();
        var journal = new CommandJournal(_dir.FullName);
        await FluentActions.Awaiting(() => journal.ExecuteOnceAsync(cmd, () => throw new OperationCanceledException()))
            .Should().ThrowAsync<OperationCanceledException>();
        var store = new ClientUpdateStateStore(_dir.FullName);
        var staged = Path.Combine(_dir.FullName, "staged.exe");
        File.WriteAllText(staged, "x");
        var state = new ClientUpdateState(cmd.CommandId, cmd.DeviceId, "1.0.2.12", "1.0.2.14", GoodSha, staged,
            ClientUpdateCoordinator.ResultPathFor(_dir.FullName), DateTime.UtcNow, UpdatePhases.InstallStarted);
        store.Save(state);
        var progress = new RecordingProgress();
        return (new UpdateResumeService(store, journal, ipc.Object, progress, NullLogger<UpdateResumeService>.Instance, options), journal, state, progress);
    }

    private static async Task<CommandAckDto?> OutcomeAsync(CommandJournal journal, ClientUpdateState state) =>
        (await journal.GetPendingAcknowledgementsAsync(state.DeviceId)).FirstOrDefault(e => e.CommandId == state.CommandId)?.Result;

    [Fact]
    public async Task NewAgent_ReportsSuccess_OnlyWithVersionServiceAndLockScreenEvidence()
    {
        var ipc = Ipc();
        ipc.Setup(x => x.GetConnectedCompanionProcessId()).Returns(4242);
        var p = await PendingUpdateAsync(Options(running: "1.0.2.14"), ipc);
        p.Service.IsPending(p.State.CommandId).Should().BeTrue("a replayed command must not be run again");

        await p.Service.ResumeAsync(CancellationToken.None);

        var outcome = await OutcomeAsync(p.Journal, p.State);
        outcome.Should().NotBeNull();
        outcome!.Status.Should().Be("SUCCEEDED");
        using var payload = JsonDocument.Parse(outcome.ResultPayload!);
        payload.RootElement.GetProperty("evidence").GetProperty("lockScreenConnected").GetBoolean().Should().BeTrue();
        payload.RootElement.GetProperty("evidence").GetProperty("runningVersion").GetString().Should().Be("1.0.2.14");
        p.Progress.Phases.Should().ContainInOrder(UpdatePhases.AgentReconnected, UpdatePhases.VersionVerified, UpdatePhases.ServiceHealthVerified,
            UpdatePhases.LockScreenVerified, UpdatePhases.Completed);
        new ClientUpdateStateStore(_dir.FullName).Load().Should().BeNull();
        p.Service.IsPending(p.State.CommandId).Should().BeFalse();
        File.Exists(p.State.StagedPath).Should().BeFalse("the staged installer is removed");
    }

    [Fact]
    public async Task NewAgent_ReportsFailure_WhenTheLockScreenNeverReturns()
    {
        var ipc = Ipc();
        ipc.Setup(x => x.GetConnectedCompanionProcessId()).Returns((int?)null);
        var p = await PendingUpdateAsync(Options(running: "1.0.2.14"), ipc);

        await p.Service.ResumeAsync(CancellationToken.None);

        var outcome = await OutcomeAsync(p.Journal, p.State);
        outcome!.Status.Should().Be("FAILED");
        outcome.ErrorMessage.Should().Contain("Lock Screen");
        p.Progress.Phases.Should().NotContain(UpdatePhases.LockScreenVerified);
    }

    [Fact]
    public async Task OldAgent_StillRunning_ReportsFailureWithTheInstallersReason()
    {
        var p = await PendingUpdateAsync(Options(running: "1.0.2.12"), Ipc());
        Directory.CreateDirectory(Path.GetDirectoryName(p.State.ResultPath)!);
        File.WriteAllText(p.State.ResultPath, JsonSerializer.Serialize(new { succeeded = false, message = "Installation was rolled back." }));

        await p.Service.ResumeAsync(CancellationToken.None);

        var outcome = await OutcomeAsync(p.Journal, p.State);
        outcome!.Status.Should().Be("FAILED");
        outcome.ErrorMessage.Should().Contain("still runs 1.0.2.12").And.Contain("rolled back");
    }

    [Fact]
    public async Task ResumeWithoutPendingUpdate_DoesNothing()
    {
        var service = new UpdateResumeService(new ClientUpdateStateStore(_dir.FullName), new CommandJournal(_dir.FullName), Ipc().Object,
            new RecordingProgress(), NullLogger<UpdateResumeService>.Instance, Options());
        service.IsPending(Guid.NewGuid()).Should().BeFalse();
        await service.ResumeAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Journal_ResolvesOnlyAnOpenEntryOfTheSameDevice()
    {
        var cmd = Command();
        var journal = new CommandJournal(_dir.FullName);
        await FluentActions.Awaiting(() => journal.ExecuteOnceAsync(cmd, () => throw new OperationCanceledException())).Should().ThrowAsync<OperationCanceledException>();
        var ack = new CommandAckDto { CommandId = cmd.CommandId, DeviceId = cmd.DeviceId, Status = "SUCCEEDED" };
        (await journal.ResolveInterruptedAsync(cmd.CommandId, Guid.NewGuid(), new CommandAckDto { CommandId = cmd.CommandId, DeviceId = Guid.NewGuid(), Status = "SUCCEEDED" }))
            .Should().BeFalse("another device's identity cannot close it");
        (await journal.ResolveInterruptedAsync(cmd.CommandId, cmd.DeviceId, ack)).Should().BeTrue();
        (await journal.ResolveInterruptedAsync(cmd.CommandId, cmd.DeviceId, new CommandAckDto { CommandId = cmd.CommandId, DeviceId = cmd.DeviceId, Status = "FAILED" }))
            .Should().BeFalse("a recorded result is never overwritten");
    }

    // --- Pieces ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Heartbeat_ReportsTheLaterOfTheLocalAndRemoteMaintenanceExpiry()
    {
        var soon = DateTimeOffset.UtcNow.AddMinutes(5);
        var later = DateTimeOffset.UtcNow.AddMinutes(25);
        HeartbeatService.LatestExpiry(soon, later).Should().Be(later);
        HeartbeatService.LatestExpiry(later, soon).Should().Be(later);
        HeartbeatService.LatestExpiry(null, soon).Should().Be(soon);
        HeartbeatService.LatestExpiry(soon, null).Should().Be(soon);
        HeartbeatService.LatestExpiry(null, null).Should().BeNull();
    }

    [Fact]
    public void LauncherResult_IsReadFromTheInstallersFile()
    {
        var path = Path.Combine(_dir.FullName, "result.json");
        ClientUpdateLauncher.ReadResult(path).Succeeded.Should().BeFalse("no result file means no proven success");
        File.WriteAllText(path, "{\"succeeded\":true,\"message\":\"done\"}");
        ClientUpdateLauncher.ReadResult(path).Should().Be((true, "done"));
        File.WriteAllText(path, "not json");
        ClientUpdateLauncher.ReadResult(path).Succeeded.Should().BeFalse();
    }

    // --- Setup: unattended upgrade ---------------------------------------------------------------------------------

    [Fact]
    public void Unattended_ParsesItsArguments()
    {
        UnattendedUpgrade.IsRequested(["--unattended-upgrade", "--result", "x.json"]).Should().BeTrue();
        UnattendedUpgrade.IsRequested(["--other"]).Should().BeFalse();
        UnattendedUpgrade.ResultPathFrom(["--unattended-upgrade", "--result", "x.json"]).Should().Be("x.json");
        UnattendedUpgrade.ResultPathFrom(["--unattended-upgrade"]).Should().BeNull();
    }

    private async Task<(int Exit, JsonElement Result, bool Installed)> RunUnattendedAsync(string? configJson, bool elevated, bool installSucceeds = true)
    {
        var data = Path.Combine(_dir.FullName, "data-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        if (configJson != null) File.WriteAllText(Path.Combine(data, "agent_config.json"), configJson);
        var result = Path.Combine(data, "updates", "install-result.json");
        var installed = false;
        var exit = await UnattendedUpgrade.RunAsync(["--unattended-upgrade", "--result", result], data,
            (host, port) => { installed = true; host.Should().Be("192.168.1.10"); port.Should().Be(5022);
                return Task.FromResult(new InstallExecutionResult(installSucceeds, installSucceeds ? "Installed." : "Rolled back.", installSucceeds, true)); },
            () => elevated);
        using var doc = JsonDocument.Parse(File.ReadAllText(result));
        return (exit, doc.RootElement.Clone(), installed);
    }

    [Fact]
    public async Task Unattended_UpgradesAtTheConfiguredServer_AndRecordsTheOutcome()
    {
        var r = await RunUnattendedAsync("{\"ServerHost\":\"192.168.1.10\",\"ServerPort\":5022}", elevated: true);
        r.Exit.Should().Be(0);
        r.Installed.Should().BeTrue();
        r.Result.GetProperty("succeeded").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Unattended_RecordsAFailedInstall()
    {
        var r = await RunUnattendedAsync("{\"ServerHost\":\"192.168.1.10\"}", elevated: true, installSucceeds: false);
        r.Exit.Should().Be(1);
        r.Result.GetProperty("message").GetString().Should().Be("Rolled back.");
    }

    [Fact]
    public async Task Unattended_RefusesWithoutAdministratorRights_OrWithoutASavedServer()
    {
        var notAdmin = await RunUnattendedAsync("{\"ServerHost\":\"192.168.1.10\"}", elevated: false);
        notAdmin.Installed.Should().BeFalse();
        notAdmin.Result.GetProperty("succeeded").GetBoolean().Should().BeFalse();
        var noConfig = await RunUnattendedAsync(null, elevated: true);
        noConfig.Installed.Should().BeFalse();
        noConfig.Result.GetProperty("message").GetString().Should().Contain("no saved server");
    }

    [Fact]
    public async Task Unattended_WithoutAResultPath_DoesNothing()
    {
        var exit = await UnattendedUpgrade.RunAsync(["--unattended-upgrade"], _dir.FullName, (_, _) => throw new InvalidOperationException("must not run"), () => true);
        exit.Should().Be(2);
    }

    [Fact]
    public void Install_PinsTheSignerOnlyWhenOneIsProvided()
    {
        InstallerService.BuildInstallArguments("host", 5022, null).Should().NotContain("-TrustedUpdateSignerSha256");
        var pin = new string('A', 64);
        var args = InstallerService.BuildInstallArguments("host", 5022, pin);
        args.Should().ContainInOrder("-TrustedUpdateSignerSha256", pin);
        args.Should().Contain("-MigrateEndpoint");
    }
}
