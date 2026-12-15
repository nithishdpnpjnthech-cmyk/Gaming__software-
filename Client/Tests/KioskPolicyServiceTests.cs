using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.AgentSetup.Services;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// R03.05: activating the restrictive Windows policy used to be a manual PowerShell step. The wizard now does it, but only
/// with explicit administrator authorization and a healthy, recovery-verified Agent, it judges success from the machine
/// state rather than an exit code, and it rolls back what it could not finish. These tests run the real orchestration
/// against a fake machine (registry values, restore record, script runner); they never touch Windows policy.
/// </summary>
public class KioskPolicyServiceTests
{
    private static readonly ProtectionState Healthy = new(Enforced: true, Healthy: true, Reason: "Healthy", CredentialReadable: true, RecoveryVerified: true);

    /// <summary>A stand-in for the registry, the restore record and the PowerShell script.</summary>
    private sealed class FakeMachine
    {
        public readonly Dictionary<string, int> Values = new();
        public bool Backup;
        public readonly List<string[]> Runs = new();

        public static string Key((string SubKey, string Name) v) => v.SubKey + "|" + v.Name;

        public KioskPolicyStatus Status() =>
            KioskPolicyService.ReadStatus((sub, name) => Values.TryGetValue(sub + "|" + name, out var v) ? v : null, () => Backup);

        public Func<KioskPolicyStatus> Reader => Status;

        public Func<string[], Task<ScriptRun>> Runner(Func<FakeMachine, string[], ScriptRun> behaviour) =>
            args => { Runs.Add(args); return Task.FromResult(behaviour(this, args)); };

        /// <summary>What Apply-LockScreenHardening.ps1 does on success: record the previous state, set the five values.</summary>
        public void ApplyAll()
        {
            Backup = true;
            foreach (var v in KioskPolicyService.ManagedValues) Values[Key(v)] = 1;
        }

        /// <summary>What -Revert does: forget the record and put back the values that existed before (none unless seeded).</summary>
        public void Revert(IReadOnlyDictionary<string, int> previous)
        {
            Backup = false;
            foreach (var v in KioskPolicyService.ManagedValues) Values.Remove(Key(v));
            foreach (var p in previous) Values[p.Key] = p.Value;
        }
    }

    private static Func<FakeMachine, string[], ScriptRun> HonestScript(IReadOnlyDictionary<string, int>? previous = null) =>
        (machine, args) =>
        {
            if (args.Length == 0) { machine.ApplyAll(); return new ScriptRun(0, "[OK] Applied"); }
            if (args.SequenceEqual(new[] { "-Revert" })) { machine.Revert(previous ?? new Dictionary<string, int>()); return new ScriptRun(0, "[OK] Restored"); }
            if (args.SequenceEqual(new[] { "-Revert", "-ForceRemove" })) { machine.Revert(new Dictionary<string, int>()); return new ScriptRun(0, "[OK] Removed"); }
            return new ScriptRun(2, "unexpected arguments");
        };

    // ---- the script and the service must manage the same five values --------------------------------------------------------

    [Fact]
    public void ManagedValues_MatchTheValuesTheScriptOwns()
    {
        string root = FindRepoRoot();
        string script = File.ReadAllText(Path.Combine(root, "Scripts", "Deployment", "Scripts", KioskPolicyService.ScriptFileName));

        // @{ Path = $hklmSystemPolicies; Name = "DisableTaskMgr" }
        var inScript = Regex.Matches(script, @"@\{\s*Path\s*=\s*\$hkl(?<hive>mSystemPolicies|mExplorerPolicies)\s*;\s*Name\s*=\s*""(?<name>[A-Za-z]+)""\s*\}")
            .Select(m => (m.Groups["hive"].Value == "mSystemPolicies" ? "System" : "Explorer") + "|" + m.Groups["name"].Value)
            .OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var inService = KioskPolicyService.ManagedValues
            .Select(v => (v.SubKey.EndsWith("\\System", StringComparison.Ordinal) ? "System" : "Explorer") + "|" + v.Name)
            .OrderBy(x => x, StringComparer.Ordinal).ToArray();

        inScript.Should().HaveCount(5);
        inService.Should().Equal(inScript, "the wizard verifies exactly the values the script writes");
        KioskPolicyService.ManagedValues.Should().OnlyContain(v => v.SubKey.StartsWith(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\"));
    }

    // ---- refusals happen before anything runs --------------------------------------------------------------------------------

    public static IEnumerable<object?[]> Refusals()
    {
        yield return new object?[] { false, Healthy, "not authorized" };
        yield return new object?[] { true, null, "did not report" };
        yield return new object?[] { true, new ProtectionState(true, false, "CredentialUnreadable", false, false), "not healthy" };
        yield return new object?[] { true, new ProtectionState(false, false, "Absent", true, true), "not healthy" };
        yield return new object?[] { true, new ProtectionState(true, true, "Healthy", true, false), "recovery has not been verified" };
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Apply_RefusesWithoutAuthorizationOrVerifiedRecovery_AndRunsNothing(bool authorized, ProtectionState? protection, string expectedPhrase)
    {
        var machine = new FakeMachine();
        var result = await KioskPolicyService.ApplyAsync(authorized, protection, machine.Reader, machine.Runner(HonestScript()));

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("Nothing was changed").And.Contain(expectedPhrase);
        machine.Runs.Should().BeEmpty("a refusal must not even start the script");
        machine.Status().AnyApplied.Should().BeFalse();
    }

    // ---- success ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Apply_WhenAuthorizedAndRecoveryVerified_AppliesAndVerifiesFromTheMachineState()
    {
        var machine = new FakeMachine();
        var result = await KioskPolicyService.ApplyAsync(true, Healthy, machine.Reader, machine.Runner(HonestScript()));

        result.Succeeded.Should().BeTrue(result.Message);
        result.Status!.FullyApplied.Should().BeTrue();
        machine.Runs.Should().ContainSingle().Which.Should().BeEmpty("applying is the script's default action");
        KioskPolicyService.Describe(machine.Status()).Should().StartWith("APPLIED");
    }

    [Fact]
    public async Task Apply_WhenAlreadyApplied_IsIdempotentAndDoesNotRunTheScript()
    {
        var machine = new FakeMachine();
        machine.ApplyAll();
        var result = await KioskPolicyService.ApplyAsync(true, Healthy, machine.Reader, machine.Runner(HonestScript()));

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Contain("already applied");
        machine.Runs.Should().BeEmpty();
    }

    // ---- failure and rollback --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Apply_WhenTheScriptRefusesBeforeWriting_ReportsItAndChangesNothing()
    {
        var machine = new FakeMachine();
        var script = machine.Runner((_, args) => new ScriptRun(1,
            "Refusing to apply restrictive Windows policy: authorized recovery has not been verified on this PC.\r\nAt C:\\secret\\path\\script.ps1:90 char:9\r\n+ throw ..."));

        var result = await KioskPolicyService.ApplyAsync(true, Healthy, machine.Reader, script);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("Refusing to apply").And.Contain("Nothing was changed");
        result.Message.Should().NotContain("C:\\secret\\path", "the PowerShell stack trace is not shown to the operator");
        machine.Runs.Should().ContainSingle("there is nothing to roll back, so no revert is attempted");
    }

    [Fact]
    public async Task Apply_WhenTheScriptDiesHalfwayThrough_RollsBackFromItsRecord()
    {
        var machine = new FakeMachine();
        var script = machine.Runner((m, args) =>
        {
            if (args.Length == 0)
            {
                m.Backup = true; // the script records the previous state first...
                m.Values[FakeMachine.Key(KioskPolicyService.ManagedValues[0])] = 1; // ...then writes some values...
                m.Values[FakeMachine.Key(KioskPolicyService.ManagedValues[1])] = 1;
                return new ScriptRun(1, "Set-ItemProperty : Access denied"); // ...and fails
            }
            return HonestScript()(m, args);
        });

        var result = await KioskPolicyService.ApplyAsync(true, Healthy, machine.Reader, script);

        result.Succeeded.Should().BeFalse();
        result.RolledBack.Should().BeTrue();
        result.Message.Should().Contain("rolled back");
        machine.Runs.Select(r => string.Join(' ', r)).Should().Equal("", "-Revert");
        machine.Status().AnyApplied.Should().BeFalse("the machine is back to its previous state");
    }

    [Fact]
    public async Task Apply_WhenTheScriptSaysSuccessButThePolicyIsIncomplete_IsNotTrusted_AndIsRolledBack()
    {
        var machine = new FakeMachine();
        var script = machine.Runner((m, args) =>
        {
            if (args.Length == 0)
            {
                m.Backup = true;
                m.Values[FakeMachine.Key(KioskPolicyService.ManagedValues[0])] = 1; // only one of five took effect
                return new ScriptRun(0, "[OK] Applied");
            }
            return HonestScript()(m, args);
        });

        var result = await KioskPolicyService.ApplyAsync(true, Healthy, machine.Reader, script);

        result.Succeeded.Should().BeFalse("exit code 0 is not evidence that the policy is in force");
        result.RolledBack.Should().BeTrue();
        result.Message.Should().Contain("1 of 5");
        machine.Status().AnyApplied.Should().BeFalse();
    }

    [Fact]
    public async Task Apply_RollbackRestoresAPolicyThatExistedBeforeGamingCafe()
    {
        var machine = new FakeMachine();
        var taskMgr = FakeMachine.Key(KioskPolicyService.ManagedValues[0]);
        machine.Values[taskMgr] = 1; // an administrator had already disabled Task Manager before GamingCafe
        var previous = new Dictionary<string, int> { [taskMgr] = 1 };
        var script = machine.Runner((m, args) =>
        {
            if (args.Length == 0) { m.Backup = true; m.Values[FakeMachine.Key(KioskPolicyService.ManagedValues[2])] = 1; return new ScriptRun(1, "disk full"); }
            return HonestScript(previous)(m, args);
        });

        var result = await KioskPolicyService.ApplyAsync(true, Healthy, machine.Reader, script);

        result.RolledBack.Should().BeTrue("the revert put back exactly the values that were there before");
        machine.Values.Should().ContainKey(taskMgr).WhoseValue.Should().Be(1);
        machine.Status().EnabledCount.Should().Be(1);
        machine.Status().BackupPresent.Should().BeFalse();
    }

    [Fact]
    public async Task Apply_WhenTheRollbackFails_SaysSo_AndOffersTheScopedForceRemove()
    {
        var machine = new FakeMachine();
        var script = machine.Runner((m, args) =>
        {
            if (args.Length == 0) { m.ApplyAll(); m.Values.Remove(FakeMachine.Key(KioskPolicyService.ManagedValues[4])); return new ScriptRun(1, "NoLogoff could not be set"); }
            return new ScriptRun(1, "The GamingCafe LockScreen policy backup cannot be read");
        });

        var result = await KioskPolicyService.ApplyAsync(true, Healthy, machine.Reader, script);

        result.Succeeded.Should().BeFalse();
        result.RolledBack.Should().BeFalse();
        result.CanForceRemove.Should().BeTrue();
        result.Message.Should().Contain("rollback also failed").And.Contain("only the five GamingCafe values");
        machine.Status().AnyApplied.Should().BeTrue("the truthful state is reported, not a hoped-for one");
    }

    [Fact]
    public async Task Apply_WhenTheRunnerThrows_IsAFailureNotACrash()
    {
        var machine = new FakeMachine();
        Task<ScriptRun> Throwing(string[] _) => throw new InvalidOperationException("powershell.exe missing");

        var result = await KioskPolicyService.ApplyAsync(true, Healthy, machine.Reader, Throwing);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("powershell.exe missing").And.Contain("Nothing was changed");
    }

    // ---- reverting ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Revert_WhenNothingIsApplied_SucceedsWithoutRunningTheScript()
    {
        var machine = new FakeMachine();
        var result = await KioskPolicyService.RevertAsync(false, machine.Reader, machine.Runner(HonestScript()));

        result.Succeeded.Should().BeTrue();
        machine.Runs.Should().BeEmpty();
    }

    [Fact]
    public async Task Revert_RestoresFromTheRecord()
    {
        var machine = new FakeMachine();
        machine.ApplyAll();
        var result = await KioskPolicyService.RevertAsync(false, machine.Reader, machine.Runner(HonestScript()));

        result.Succeeded.Should().BeTrue(result.Message);
        machine.Runs.Should().ContainSingle().Which.Should().Equal("-Revert");
        machine.Status().AnyApplied.Should().BeFalse();
    }

    [Fact]
    public async Task Revert_WhenTheScriptSaysOkButTheRecordIsStillThere_IsNotTrusted()
    {
        var machine = new FakeMachine();
        machine.ApplyAll();
        var script = machine.Runner((_, _) => new ScriptRun(0, "[OK] Restored")); // claims success, changes nothing

        var result = await KioskPolicyService.RevertAsync(false, machine.Reader, script);

        result.Succeeded.Should().BeFalse("an exit code is not evidence that the policy was restored");
        result.CanForceRemove.Should().BeTrue();
        machine.Status().FullyApplied.Should().BeTrue("the truthful state is still reported");
    }

    [Fact]
    public async Task Revert_WithoutARecord_FailsSafely_AndOffersForceRemoveOnlyAsASeparateStep()
    {
        var machine = new FakeMachine();
        machine.ApplyAll();
        machine.Backup = false; // the restore record is gone
        var script = machine.Runner((m, args) => args.SequenceEqual(new[] { "-Revert" })
            ? new ScriptRun(1, "No GamingCafe LockScreen policy backup exists. Refusing to remove policies that may pre-date this installation.")
            : HonestScript()(m, args));

        var first = await KioskPolicyService.RevertAsync(false, machine.Reader, script);
        first.Succeeded.Should().BeFalse();
        first.CanForceRemove.Should().BeTrue();
        machine.Status().EnabledCount.Should().Be(5, "the safe revert refused, so nothing was removed");

        var forced = await KioskPolicyService.RevertAsync(true, machine.Reader, script);
        forced.Succeeded.Should().BeTrue(forced.Message);
        machine.Runs.Last().Should().Equal("-Revert", "-ForceRemove");
        machine.Status().EnabledCount.Should().Be(0);
    }

    // ---- state wording and parsing -----------------------------------------------------------------------------------------------

    [Fact]
    public void ReadStatus_TreatsUnreadableValuesAsNotInForce()
    {
        var status = KioskPolicyService.ReadStatus((_, _) => throw new UnauthorizedAccessException(), () => throw new IOException());

        status.EnabledCount.Should().Be(0);
        status.BackupPresent.Should().BeFalse();
        status.ManagedCount.Should().Be(5);
    }

    [Fact]
    public void Describe_NeverSaysAppliedForAPartialOrUnrecordedPolicy()
    {
        KioskPolicyService.Describe(new KioskPolicyStatus(0, 5, false)).Should().Be("NOT APPLIED");
        KioskPolicyService.Describe(new KioskPolicyStatus(5, 5, true)).Should().StartWith("APPLIED");
        KioskPolicyService.Describe(new KioskPolicyStatus(5, 5, false)).Should().StartWith("PARTIAL").And.Contain("restore record missing");
        KioskPolicyService.Describe(new KioskPolicyStatus(3, 5, true)).Should().StartWith("PARTIAL");
    }

    [Fact]
    public void FirstLine_KeepsTheMessageAndDropsTheStackTrace()
    {
        KioskPolicyService.FirstLine("\r\n  Refusing to apply.\r\nAt C:\\x\\y.ps1:1 char:1").Should().Be("Refusing to apply.");
        KioskPolicyService.FirstLine(null).Should().Be("no details were reported");
        KioskPolicyService.FirstLine(new string('x', 500)).Should().HaveLength(303);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "GamingCafe.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root (GamingCafe.slnx) not found.");
    }
}
