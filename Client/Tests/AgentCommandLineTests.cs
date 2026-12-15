using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.ClientAgent;
using GamingCafe.ClientAgent.Agent;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// Regression for "running the Agent with --help started another Agent host": a second host shares the device identity,
/// takes over the server-side connection ownership from the service and puts both processes into a heartbeat rejection
/// and reconnection loop. Only an argument-less start (the Service Control Manager) may run the host, and only once.
/// </summary>
public class AgentCommandLineTests
{
    [Fact]
    public void NoArguments_RunsTheHost()
    {
        AgentCommandLine.Parse([]).Kind.Should().Be(AgentCommandLine.Kind.RunHost);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("/?")]
    [InlineData("-?")]
    [InlineData("--HELP")]
    public void HelpSwitches_NeverRunTheHost(string option)
    {
        AgentCommandLine.Parse([option]).Kind.Should().Be(AgentCommandLine.Kind.Help);
    }

    [Fact]
    public void HelpCombinedWithOtherArguments_IsStillHelp()
    {
        AgentCommandLine.Parse(["--check-identity", "--help"]).Kind.Should().Be(AgentCommandLine.Kind.Help);
    }

    [Theory]
    [InlineData("--console")]
    [InlineData("run")]
    [InlineData("--environment")]
    [InlineData("--Check-Identity")] // administrative switches are matched exactly, as before
    public void UnknownArguments_AreRejected_NotRunAsAHost(string option)
    {
        var decision = AgentCommandLine.Parse([option]);
        decision.Kind.Should().Be(AgentCommandLine.Kind.Unknown);
        decision.Switch.Should().Be(option);
    }

    [Fact]
    public void AnAdministrativeSwitchWithExtraArguments_IsRejected()
    {
        AgentCommandLine.Parse(["--check-identity", "extra"]).Kind.Should().Be(AgentCommandLine.Kind.Unknown);
    }

    [Theory]
    [InlineData("--check-identity")]
    [InlineData("--protection-state")]
    [InlineData("--check-recovery-verified")]
    [InlineData("--check-session-guard")]
    [InlineData("--check-maintenance-storage")]
    [InlineData("--repair-maintenance-storage")]
    [InlineData("--provision-maintenance")]
    [InlineData("--provision-maintenance-stdin")]
    [InlineData("--launch-staged-lockscreen")]
    [InlineData("--enable-lockscreen")]
    [InlineData("--enable-lockscreen-setup")]
    [InlineData("--stage-lockscreen")]
    public void EveryDocumentedAdministrativeSwitch_IsRecognised(string option)
    {
        var decision = AgentCommandLine.Parse([option]);
        decision.Kind.Should().Be(AgentCommandLine.Kind.Administrative);
        decision.Switch.Should().Be(option);
    }

    [Fact]
    public void Usage_ListsEveryAdministrativeSwitch()
    {
        using var writer = new StringWriter();
        AgentCommandLine.WriteUsage(writer, "9.9.9");
        var text = writer.ToString();
        text.Should().Contain("9.9.9").And.Contain("--help");
        foreach (var (option, _) in AgentCommandLine.AdministrativeSwitches)
            text.Should().Contain(option);
    }

    [Fact]
    public void SingleInstanceGuard_RefusesASecondHost_AndReleasesOnDispose()
    {
        // Local\ name: the production Global\ name needs SeCreateGlobalPrivilege, which a test runner may not have.
        var name = @"Local\GamingCafe.AgentTest." + Guid.NewGuid().ToString("N");
        using (var first = AgentHostInstanceGuard.Acquire(name))
        {
            first.IsOwner.Should().BeTrue();
            // A mutex is re-entrant on its owning thread, so the competing host is acquired on a dedicated thread
            // (a blocked-on Task may be inlined onto this thread and would wrongly report ownership).
            AcquireOnOtherThread(name).Should().BeFalse("only one Agent host may run on a PC");
        }

        AcquireOnOtherThread(name).Should().BeTrue("the guard is released when the host stops");
    }

    private static bool AcquireOnOtherThread(string name)
    {
        bool owner = false;
        var thread = new System.Threading.Thread(() => { using var guard = AgentHostInstanceGuard.Acquire(name); owner = guard.IsOwner; });
        thread.Start();
        thread.Join();
        return owner;
    }

    [Theory]
    [InlineData("--help", 0)]
    [InlineData("--version", 0)]
    [InlineData("--no-such-option", 2)]
    public async Task TheBuiltAgent_AnswersWithoutStartingAHost(string option, int expectedExit)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "GamingCafe.ClientAgent.exe");
        File.Exists(exe).Should().BeTrue("the Agent executable is copied next to the tests");
        using var process = Process.Start(new ProcessStartInfo(exe, option)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            throw new Xunit.Sdk.XunitException($"'{option}' did not exit: the Agent host was started.");
        }

        process.ExitCode.Should().Be(expectedExit);
        var output = await stdout + await stderr;
        output.Should().NotContain("Starting Gaming Cafe Client Agent host");
        if (option == "--help") output.Should().Contain("--check-session-guard");
        if (option == "--version") output.Trim().Should().Be(AgentWorkerService.AgentVersion);
        if (expectedExit == 2) output.Should().Contain("No Agent was started");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("SUPERSEDED")]
    [InlineData("STALE_SEQUENCE")]
    [InlineData("INVALID")]
    [InlineData("UNAUTHORIZED")]
    [InlineData("SOMETHING_NEW")]
    public void EveryHeartbeatRejection_HasAnOperatorReadableReason(string? status)
    {
        HeartbeatService.DescribeRejection(status).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ASupersededHeartbeat_PointsAtADuplicateAgent()
    {
        HeartbeatService.DescribeRejection("SUPERSEDED").Should().Contain("only one GamingCafe Client Agent");
    }
}
