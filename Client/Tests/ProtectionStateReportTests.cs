using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;
using GamingCafe.ClientAgent.Security;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// The installer used to say "Kiosk protection is active" because enforcement.json existed, even next to an
/// unreadable credential or in storage with an untrusted ACL. These tests pin the replacement: the Agent
/// reports the state it actually enforces, and the installer believes only a healthy report.
/// </summary>
public class ProtectionStateReportTests
{
    private const string HealthyJson =
        "{\"schema\":1,\"enforced\":true,\"healthy\":true,\"reason\":\"Healthy\",\"credentialReadable\":true,\"recoveryVerified\":true}";

    public static IEnumerable<object[]> EveryReasonEnforcedOrNot() =>
        Enum.GetNames<EnforcementReason>().SelectMany(r => new[] { new object[] { r, true }, new object[] { r, false } });

    [Theory]
    [MemberData(nameof(EveryReasonEnforcedOrNot))]
    public void AgentReport_IsHealthyOnlyForAnEnforcedHealthyDecision(string reasonName, bool enforce)
    {
        var reason = Enum.Parse<EnforcementReason>(reasonName);
        var report = MaintenanceAccess.BuildProtectionStateReport(new EnforcementDecision(enforce, reason), credentialReadable: true, recoveryVerified: true);

        report.Schema.Should().Be(1);
        report.Enforced.Should().Be(enforce);
        report.Reason.Should().Be(reason.ToString());
        report.Healthy.Should().Be(enforce && reason == EnforcementReason.Healthy,
            "an enforced workstation with unusable recovery state is locked down but not 'protected'");
    }

    [Theory]
    [MemberData(nameof(EveryReasonEnforcedOrNot))]
    public void AgentReport_RoundTripsThroughTheInstallersParser(string reasonName, bool enforce)
    {
        var reason = Enum.Parse<EnforcementReason>(reasonName);
        var report = MaintenanceAccess.BuildProtectionStateReport(new EnforcementDecision(enforce, reason), credentialReadable: true, recoveryVerified: false);

        // The Agent may print log noise before its report; the last non-empty line is the report.
        var parsed = InstallerService.ParseProtectionState("startup noise\r\n" + MaintenanceAccess.FormatProtectionState(report) + "\r\n\r\n");

        parsed.Should().NotBeNull();
        parsed!.Enforced.Should().Be(report.Enforced);
        parsed.Healthy.Should().Be(report.Healthy);
        parsed.Reason.Should().Be(report.Reason);
        parsed.CredentialReadable.Should().BeTrue();
        parsed.RecoveryVerified.Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("42")]
    [InlineData("{}")]
    // wrong or missing schema
    [InlineData("{\"schema\":2,\"enforced\":true,\"healthy\":true,\"reason\":\"Healthy\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    [InlineData("{\"enforced\":true,\"healthy\":true,\"reason\":\"Healthy\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    [InlineData("{\"schema\":\"1\",\"enforced\":true,\"healthy\":true,\"reason\":\"Healthy\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    // missing field
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":true,\"reason\":\"Healthy\",\"credentialReadable\":true}")]
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":true,\"credentialReadable\":true,\"recoveryVerified\":true}")]
    // wrong types: only real booleans count
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":\"true\",\"reason\":\"Healthy\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":1,\"reason\":\"Healthy\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":null,\"reason\":\"Healthy\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    // the reason is shown to the operator: identifier-style names only
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":true,\"reason\":\"\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":true,\"reason\":\"Healthy; format c:\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":true,\"reason\":7,\"credentialReadable\":true,\"recoveryVerified\":true}")]
    [InlineData("{\"schema\":1,\"enforced\":true,\"healthy\":true,\"reason\":\"Healthy\\n\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    // contradictory: healthy without being enforced
    [InlineData("{\"schema\":1,\"enforced\":false,\"healthy\":true,\"reason\":\"Healthy\",\"credentialReadable\":true,\"recoveryVerified\":true}")]
    public void InstallerParser_RefusesAnythingButTheExpectedReport(string? output) =>
        InstallerService.ParseProtectionState(output).Should().BeNull();

    [Fact]
    public void InstallerParser_AcceptsTheExpectedHealthyReport()
    {
        var parsed = InstallerService.ParseProtectionState(HealthyJson);

        parsed.Should().Be(new ProtectionState(Enforced: true, Healthy: true, Reason: "Healthy", CredentialReadable: true, RecoveryVerified: true));
    }

    [Fact]
    public void FileExistence_IsNoLongerEvidence_OnlyAHealthyReportMeansActive()
    {
        // No answer from the Agent: nothing may be claimed.
        InstallerService.InterpretProtection(null).Should().Be((false, false, false));

        // Enforced, but the credential cannot be read (what an existing marker next to a damaged credential
        // used to be reported as "active"): not active.
        var damaged = new ProtectionState(Enforced: true, Healthy: false, Reason: "CredentialUnavailable", CredentialReadable: false, RecoveryVerified: false);
        InstallerService.InterpretProtection(damaged).EnforcementEnabled.Should().BeFalse();
        InstallerService.InterpretProtection(damaged).HasCredential.Should().BeFalse();

        // Never enabled: staged, not active.
        var staged = new ProtectionState(Enforced: false, Healthy: false, Reason: "NeverEnabled", CredentialReadable: true, RecoveryVerified: true);
        InstallerService.InterpretProtection(staged).EnforcementEnabled.Should().BeFalse();
        InstallerService.InterpretProtection(staged).RecoveryVerified.Should().BeTrue();

        var healthy = new ProtectionState(Enforced: true, Healthy: true, Reason: "Healthy", CredentialReadable: true, RecoveryVerified: true);
        InstallerService.InterpretProtection(healthy).Should().Be((true, true, true));
    }

    public static IEnumerable<object?[]> WordingCases() =>
    [
        [null, false, "UNVERIFIED"],
        [new ProtectionState(false, false, "NeverEnabled", true, true), false, "STAGED OFF"],
        [new ProtectionState(true, false, "MarkerInvalid", true, true), false, "RECOVERY REQUIRED (MarkerInvalid)"],
        [new ProtectionState(true, false, "StorageUntrusted", false, false), false, "RECOVERY REQUIRED (StorageUntrusted)"],
        [new ProtectionState(true, true, "Healthy", true, true), true, "ACTIVE"],
    ];

    [Theory]
    [MemberData(nameof(WordingCases))]
    public void OperatorWording_SaysActiveOnlyForAHealthyState(ProtectionState? protection, bool expectActive, string expectedFragment)
    {
        var (_, _, enabled) = InstallerService.InterpretProtection(protection);
        var health = new ClientHealthState(true, true, true, true, true, true, enabled, true, "1.0", protection);

        var summary = InstallerService.DescribeProtection(health);
        var outcome = InstallerService.DescribeInstallOutcome(health);

        summary.Should().Contain(expectedFragment);
        (summary == "ACTIVE").Should().Be(expectActive);
        outcome.Contains("Kiosk protection is active", StringComparison.Ordinal).Should().Be(expectActive,
            "the installer may only announce active protection for a healthy report: " + outcome);
        if (!expectActive)
            outcome.Should().NotContainEquivalentOf("protection is active");
    }

    [Fact]
    public void QueryProtectionState_ReadsTheReportOfTheInstalledAgent_AndPassesTheRightArgument()
    {
        using var scope = new TempDir();
        // The fake exits 9 unless it is asked for exactly "--protection-state".
        var agent = scope.FakeAgent("echo " + HealthyJson + "\r\nexit /b 0");

        InstallerService.QueryProtectionState(agent).Should().Be(
            new ProtectionState(true, true, "Healthy", true, true));
    }

    [Theory]
    [InlineData("echo " + HealthyJson + "\r\nexit /b 2", "a failing exit code, even with a valid-looking report")]
    [InlineData("echo " + HealthyJson + "\r\nexit /b 1", "any non-zero exit code")]
    [InlineData("echo this is not a report\r\nexit /b 0", "unparseable output")]
    [InlineData("exit /b 0", "no output at all")]
    public void QueryProtectionState_TreatsAnythingElseAsUnverified(string body, string why)
    {
        using var scope = new TempDir();

        InstallerService.QueryProtectionState(scope.FakeAgent(body)).Should().BeNull(why);
    }

    [Fact]
    public void QueryProtectionState_GivesUpOnAHungAgent_AndKillsIt()
    {
        using var scope = new TempDir();
        var agent = scope.FakeAgent("ping -n 40 127.0.0.1 >nul\r\necho " + HealthyJson + "\r\nexit /b 0");
        var started = Stopwatch.StartNew();

        var result = InstallerService.QueryProtectionState(agent, TimeSpan.FromMilliseconds(1500));

        result.Should().BeNull("a hung Agent must read as unverified, never as active");
        started.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(15), "the installer UI must not freeze behind a hung Agent");
    }

    [Fact]
    public void QueryProtectionState_WithoutAnInstalledAgent_IsUnverified()
    {
        using var scope = new TempDir();

        InstallerService.QueryProtectionState(Path.Combine(scope.Path, "missing", "GamingCafe.ClientAgent.exe")).Should().BeNull();
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("gcms-protection-state-").FullName;

        public string FakeAgent(string body)
        {
            var file = System.IO.Path.Combine(Path, "agent.cmd");
            File.WriteAllText(file, "@echo off\r\nif not \"%~1\"==\"--protection-state\" exit /b 9\r\n" + body + "\r\n");
            return file;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
