using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using FluentAssertions;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using Moq;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>An in-memory stand-in for the HKLM ledger so no machine state is touched.</summary>
internal sealed class InMemoryLedger : IProtectionLedger
{
    public LedgerState State { get; set; } = LedgerState.Absent;
    public int Records { get; private set; }
    public int Clears { get; private set; }
    public Action? OnRecord { get; set; }
    public Exception? RecordFailure { get; set; }
    public Exception? ClearFailure { get; set; }

    public LedgerState Read() => State;

    public void Record()
    {
        OnRecord?.Invoke();
        if (RecordFailure != null) throw RecordFailure;
        State = LedgerState.Present;
        Records++;
    }

    public void Clear()
    {
        if (ClearFailure != null) throw ClearFailure;
        State = LedgerState.Absent;
        Clears++;
    }
}

/// <summary>
/// AF01 (P0): missing, corrupt, unreadable or untrusted kiosk enforcement state must never
/// silently allow unrestricted access. Every test below creates the actual invalid
/// condition on disk in an isolated directory and evaluates it with the production
/// evaluator; nothing here tests a pure function in isolation.
/// </summary>
public sealed class EnforcementStateTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("gcms-enforcement-");
    private readonly InMemoryLedger _ledger = new();
    private string Store => Path.Combine(_dir.FullName, "maintenance");
    private string Marker => Path.Combine(Store, "enforcement.json");
    private string Credential => Path.Combine(Store, "credential.bin");

    public EnforcementStateTests() => Directory.CreateDirectory(Store);

    public void Dispose()
    {
        // Undo any deny rule a test added, then remove the directory.
        foreach (var file in Directory.EnumerateFiles(_dir.FullName, "*", SearchOption.AllDirectories))
        {
            try
            {
                var info = new FileInfo(file);
                var acl = info.GetAccessControl();
                foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                    if (rule.AccessControlType == AccessControlType.Deny) acl.RemoveAccessRule(rule);
                info.SetAccessControl(acl);
            }
            catch { /* best effort cleanup */ }
        }
        _dir.Delete(true);
    }

    private EnforcementEvaluator Evaluator(Action<string>? validate = null) =>
        new(_dir.FullName, _ledger, validate ?? (_ => { }));

    private static byte[] ValidProtectedCredential()
    {
        var verifier = new byte[49];
        verifier[0] = 1;
        RandomNumberGenerator.Fill(verifier.AsSpan(1));
        try { return ProtectedData.Protect(verifier, null, DataProtectionScope.LocalMachine); }
        finally { CryptographicOperations.ZeroMemory(verifier); }
    }

    private void WriteValidCredential() => File.WriteAllBytes(Credential, ValidProtectedCredential());
    private void WriteValidMarker() => File.WriteAllText(Marker, JsonSerializer.Serialize("enabled"));

    // ---- the one allowed fail-open outcome ---------------------------------------------

    [Fact]
    public void NoMarkerAndNoLedger_IsAStagedWorkstation_AndIsNotEnforced()
    {
        var decision = Evaluator().Evaluate();

        decision.Enforce.Should().BeFalse();
        decision.Reason.Should().Be(EnforcementReason.NeverEnabled);
        decision.RecoveryRequired.Should().BeFalse();
    }

    // ---- healthy -----------------------------------------------------------------------

    [Fact]
    public void ValidMarkerAndCredential_Enforces_AndBackfillsALedgerThatPredatesIt()
    {
        WriteValidCredential();
        WriteValidMarker();
        _ledger.State.Should().Be(LedgerState.Absent, "a workstation protected before the ledger existed has none");

        var decision = Evaluator().Evaluate();

        decision.Should().Be(new EnforcementDecision(true, EnforcementReason.Healthy));
        decision.RecoveryRequired.Should().BeFalse();
        _ledger.State.Should().Be(LedgerState.Present, "healthy state must be brought under the independent ledger");
    }

    [Fact]
    public void Decision_IsPersistedState_NotProcessMemory_SoItSurvivesAnAgentRestart()
    {
        WriteValidCredential();
        WriteValidMarker();
        var before = Evaluator().Evaluate();

        var afterRestart = new EnforcementEvaluator(_dir.FullName, _ledger, _ => { }).Evaluate();

        afterRestart.Should().Be(before);
        afterRestart.Enforce.Should().BeTrue();
    }

    // ---- MISSING state -----------------------------------------------------------------

    [Fact]
    public void MarkerDeleted_WhileTheLedgerRecordsProtection_StillEnforces()
    {
        WriteValidCredential();
        WriteValidMarker();
        Evaluator().Evaluate(); // healthy: ledger recorded
        File.Delete(Marker);

        var decision = Evaluator().Evaluate();

        decision.Enforce.Should().BeTrue("deleting the marker must not open the workstation");
        decision.Reason.Should().Be(EnforcementReason.MarkerMissingLedgerPresent);
        decision.RecoveryRequired.Should().BeTrue();
    }

    [Fact]
    public void WholeMaintenanceDirectoryRemoved_WhileTheLedgerRecordsProtection_StillEnforces()
    {
        WriteValidCredential();
        WriteValidMarker();
        Evaluator().Evaluate();
        Directory.Delete(Store, recursive: true);

        var decision = Evaluator().Evaluate();

        decision.Should().Be(new EnforcementDecision(true, EnforcementReason.MarkerMissingLedgerPresent));
    }

    [Fact]
    public void MarkerMissing_AndLedgerUnreadable_FailsClosedBecauseNeverEnabledCannotBeProven()
    {
        _ledger.State = LedgerState.Unreadable;

        var decision = Evaluator().Evaluate();

        decision.Should().Be(new EnforcementDecision(true, EnforcementReason.LedgerUnreadable));
    }

    // ---- CORRUPT / INVALID state -------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("123")]
    [InlineData("\"disabled\"")]
    [InlineData("\"ENABLED\"")]
    [InlineData("enabled")] // not JSON
    public void UnusableMarkerContent_StillEnforces(string content)
    {
        WriteValidCredential();
        File.WriteAllText(Marker, content);

        var decision = Evaluator().Evaluate();

        decision.Should().Be(new EnforcementDecision(true, EnforcementReason.MarkerInvalid));
        decision.RecoveryRequired.Should().BeTrue();
    }

    [Fact]
    public void BinaryGarbageMarker_StillEnforces()
    {
        WriteValidCredential();
        File.WriteAllBytes(Marker, [0xFF, 0xFE, 0x00, 0x80, 0xDE, 0xAD]);

        Evaluator().Evaluate().Should().Be(new EnforcementDecision(true, EnforcementReason.MarkerInvalid));
    }

    [Fact]
    public void DirectoryOccupyingTheMarkerName_StillEnforces()
    {
        // File.Exists() reports false for a directory, which would have disabled protection.
        WriteValidCredential();
        Directory.CreateDirectory(Marker);

        Evaluator().Evaluate().Should().Be(new EnforcementDecision(true, EnforcementReason.MarkerInvalid));
    }

    [Fact]
    public void UnreadableMarker_StillEnforces()
    {
        WriteValidCredential();
        WriteValidMarker();
        var file = new FileInfo(Marker);
        var me = WindowsIdentity.GetCurrent().User!;
        var deny = new FileSystemAccessRule(me, FileSystemRights.ReadData, AccessControlType.Deny);
        var acl = file.GetAccessControl();
        acl.AddAccessRule(deny);
        file.SetAccessControl(acl);

        var decision = Evaluator().Evaluate();

        decision.Enforce.Should().BeTrue();
        decision.Reason.Should().Be(EnforcementReason.MarkerInvalid);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("garbage")]
    [InlineData("wrong-length")]
    [InlineData("wrong-version")]
    [InlineData("empty")]
    public void MarkerWithMissingOrCorruptCredential_StillEnforces(string condition)
    {
        WriteValidMarker();
        switch (condition)
        {
            case "garbage":
                File.WriteAllBytes(Credential, [0xDE, 0xAD, 0xBE, 0xEF]);
                break;
            case "wrong-length":
                File.WriteAllBytes(Credential, ProtectedData.Protect(new byte[10], null, DataProtectionScope.LocalMachine));
                break;
            case "wrong-version":
                var bytes = new byte[49]; // version byte 0, not 1
                File.WriteAllBytes(Credential, ProtectedData.Protect(bytes, null, DataProtectionScope.LocalMachine));
                break;
            case "empty":
                File.WriteAllBytes(Credential, []);
                break;
        }

        var decision = Evaluator().Evaluate();

        decision.Should().Be(new EnforcementDecision(true, EnforcementReason.CredentialUnavailable));
        decision.RecoveryRequired.Should().BeTrue();
    }

    [Fact]
    public void UntrustedStorageOwnerOrAcl_StillEnforces()
    {
        WriteValidCredential();
        WriteValidMarker();

        var decision = Evaluator(_ => throw new IOException("Maintenance storage has an unexpected access rule."))
            .Evaluate();

        decision.Should().Be(new EnforcementDecision(true, EnforcementReason.StorageUntrusted));
    }

    [Fact]
    public void StorageValidation_RunsOnTheRealProductionValidator_AndAnUntrustedTempDirectoryIsStillEnforced()
    {
        // The unmodified production validator rejects this per-user temp directory
        // (its owner/ACL are not SYSTEM/Administrators). That must enforce, not open.
        WriteValidCredential();
        WriteValidMarker();
        var security = _dir.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.Read, AccessControlType.Allow));
        _dir.SetAccessControl(security);
        var production = new EnforcementEvaluator(_dir.FullName, _ledger, MaintenanceAccess.ValidateSetupStorageAt);

        var decision = production.Evaluate();

        decision.Enforce.Should().BeTrue();
        decision.Reason.Should().Be(EnforcementReason.StorageUntrusted);
    }

    // ---- the deliberate, authorized way out -------------------------------------------

    [Fact]
    public void DeliberateDisable_RemovesMarkersAndLedger_SoStagingBecomesPossibleAgain()
    {
        WriteValidCredential();
        WriteValidMarker();
        File.WriteAllText(Path.Combine(Store, "recovery-test.json"), "\"x\"");
        File.WriteAllText(Path.Combine(Store, "setup-companion.json"), "\"x\"");
        Evaluator().Evaluate();

        MaintenanceAccess.DisableEnforcementAt(_dir.FullName, _ledger);

        File.Exists(Marker).Should().BeFalse();
        File.Exists(Path.Combine(Store, "recovery-test.json")).Should().BeFalse();
        File.Exists(Path.Combine(Store, "setup-companion.json")).Should().BeFalse();
        _ledger.Clears.Should().Be(1);
        Evaluator().Evaluate().Should().Be(new EnforcementDecision(false, EnforcementReason.NeverEnabled));
        File.Exists(Credential).Should().BeTrue("disabling enforcement must not destroy the recovery credential");
    }

    [Fact]
    public void DeliberateDisable_CanRemoveADirectoryThatIsSquattingOnTheMarkerName()
    {
        Directory.CreateDirectory(Path.Combine(Marker, "child"));
        _ledger.State = LedgerState.Present;

        MaintenanceAccess.DisableEnforcementAt(_dir.FullName, _ledger);

        Directory.Exists(Marker).Should().BeFalse();
        Evaluator().Evaluate().Reason.Should().Be(EnforcementReason.NeverEnabled);
    }

    [Fact]
    public void DisableThatFailsPartWay_LeavesProtectionOn()
    {
        WriteValidCredential();
        WriteValidMarker();
        Evaluator().Evaluate();
        _ledger.ClearFailure = new IOException("registry unavailable");

        Action disable = () => MaintenanceAccess.DisableEnforcementAt(_dir.FullName, _ledger);

        disable.Should().Throw<IOException>();
        // markers are gone but the ledger still records protection => still enforced
        Evaluator().Evaluate().Should().Be(new EnforcementDecision(true, EnforcementReason.MarkerMissingLedgerPresent));
    }

    // ---- enabling ----------------------------------------------------------------------

    [Fact]
    public void EnablingFromSetup_RecordsTheLedgerBeforeTheMarkerExists()
    {
        MaintenanceAccess.ProvisionPasswordAt(_dir.FullName, "Setup-Valid-Maintenance-Pass-123").Should().BeTrue();
        var access = NewAccess();
        access.Authenticate("Setup-Valid-Maintenance-Pass-123").Should().NotBeNull();
        access.End("MANUAL_RELOCK");
        bool? markerExistedWhenRecorded = null;
        _ledger.OnRecord = () => markerExistedWhenRecorded = File.Exists(Marker);

        MaintenanceAccess.EnableEnforcementFromSetupAt(_dir.FullName, _ledger).Should().BeTrue();

        markerExistedWhenRecorded.Should().BeFalse("whenever the marker exists the ledger must already exist");
        File.Exists(Marker).Should().BeTrue();
        _ledger.State.Should().Be(LedgerState.Present);
    }

    [Fact]
    public void EnablingFromSetup_WhenTheLedgerCannotBeWritten_DoesNotCreateAHalfProtectedState()
    {
        MaintenanceAccess.ProvisionPasswordAt(_dir.FullName, "Setup-Valid-Maintenance-Pass-123").Should().BeTrue();
        var access = NewAccess();
        access.Authenticate("Setup-Valid-Maintenance-Pass-123").Should().NotBeNull();
        access.End("MANUAL_RELOCK");
        _ledger.RecordFailure = new UnauthorizedAccessException("registry write denied");

        Action enable = () => MaintenanceAccess.EnableEnforcementFromSetupAt(_dir.FullName, _ledger);

        enable.Should().Throw<UnauthorizedAccessException>();
        File.Exists(Marker).Should().BeFalse();
    }

    private MaintenanceAccess NewAccess()
    {
        var config = new Mock<IAgentConfigurationStore>();
        config.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = Guid.NewGuid(), MaintenanceTimeoutMinutes = 5 });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = Guid.NewGuid(), DeviceCode = "PC-ENFORCE" });
        return new MaintenanceAccess(config.Object, identity.Object, NullLogger<MaintenanceAccess>.Instance,
            _dir.FullName, () => { Directory.CreateDirectory(Store); Directory.CreateDirectory(Path.Combine(Store, "outbox")); });
    }

    // ---- repair of untrusted storage --------------------------------------------------

    [Fact]
    public void Repair_QuarantinesExposedCredentialMaterial_ButNeverTouchesProtectionMarkersOrAuditEvidence()
    {
        WriteValidCredential();
        WriteValidMarker();
        File.WriteAllText(Path.Combine(Store, "recovery-test.json"), "\"fingerprint\"");
        File.WriteAllText(Path.Combine(Store, "throttle.json"), "{}");
        File.WriteAllText(Path.Combine(Store, "setup-companion.json"), "\"x\"");
        Directory.CreateDirectory(Path.Combine(Store, "outbox"));
        File.WriteAllText(Path.Combine(Store, "outbox", "evt.json"), "{}");
        var secured = new List<string>();

        var moved = MaintenanceAccess.RepairStorageAt(_dir.FullName, secured.Add, _ => { });

        moved.Should().BeEquivalentTo(new[] { "credential.bin", "recovery-test.json", "throttle.json" });
        secured.Should().ContainSingle().Which.Should().Be(Store);
        File.Exists(Credential).Should().BeFalse();
        Directory.EnumerateFiles(Path.Combine(Store, "quarantine"), "credential.bin", SearchOption.AllDirectories)
            .Should().ContainSingle("the exposed credential is quarantined, not destroyed");
        File.Exists(Marker).Should().BeTrue("repair must never turn protection off");
        File.Exists(Path.Combine(Store, "setup-companion.json")).Should().BeTrue();
        File.Exists(Path.Combine(Store, "outbox", "evt.json")).Should().BeTrue("audit evidence is preserved");
    }

    [Fact]
    public void Repair_LeavesTheWorkstationEnforced_ButWithoutAUsableCredentialUntilAdminReprovisions()
    {
        WriteValidCredential();
        WriteValidMarker();
        MaintenanceAccess.RepairStorageAt(_dir.FullName, _ => { }, _ => { });

        var decision = Evaluator().Evaluate();

        decision.Should().Be(new EnforcementDecision(true, EnforcementReason.CredentialUnavailable),
            "an untrusted credential must not authenticate anyone, and the desktop must stay locked");
    }

    [Fact]
    public void Repair_ThatCannotValidateTheResult_QuarantinesNothing()
    {
        WriteValidCredential();
        WriteValidMarker();

        Action repair = () => MaintenanceAccess.RepairStorageAt(_dir.FullName, _ => { },
            _ => throw new IOException("Maintenance storage must have a trusted owner."));

        repair.Should().Throw<IOException>();
        File.Exists(Credential).Should().BeTrue();
        Directory.Exists(Path.Combine(Store, "quarantine")).Should().BeFalse();
    }

    [Fact]
    public void Repair_SecuresTheDataDirectoryRootFirst_BecauseTheRootIsValidatedToo()
    {
        // Regression: the validator checks the GamingCafe data directory itself, but the repair only secured maintenance\,
        // so a parent owned by an interactive user failed validation again immediately after "repair".
        WriteValidCredential();
        var order = new List<string>();

        MaintenanceAccess.RepairStorageAt(_dir.FullName, path => order.Add("tree:" + path), path => order.Add("validate:" + path),
            path => order.Add("root:" + path));

        order.Should().Equal("root:" + _dir.FullName, "tree:" + Store, "validate:" + _dir.FullName);
    }

    [Fact]
    public void ValidationFailure_NamesTheDirectoryAndTheOffendingPrincipal()
    {
        var security = _dir.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.WorldSid, null),
            FileSystemRights.Read, AccessControlType.Allow));
        _dir.SetAccessControl(security);

        Action validate = () => MaintenanceAccess.ValidateSetupStorageAt(_dir.FullName);

        // The per-user temp directory fails either on its owner or on an extra allow rule; both messages must say where.
        validate.Should().Throw<IOException>()
            .Which.Message.Should().Contain(_dir.FullName).And.Contain("--repair-maintenance-storage");
    }

    [Fact]
    public void ValidationFailure_ForAnUntrustedAllowRule_NamesTheSid()
    {
        var security = new DirectorySecurity();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
            FileSystemRights.Write, AccessControlType.Allow));

        Action validate = () => MaintenanceAccess.ValidateDirectorySecurity(@"C:\ProgramData\GamingCafe", security);

        validate.Should().Throw<IOException>().Which.Message.Should()
            .Contain(@"C:\ProgramData\GamingCafe").And.Contain("S-1-5-32-545").And.Contain("unexpected access rule");
    }

    [Fact]
    public void Repair_IsIdempotent()
    {
        WriteValidCredential();
        MaintenanceAccess.RepairStorageAt(_dir.FullName, _ => { }, _ => { }).Should().ContainSingle();

        MaintenanceAccess.RepairStorageAt(_dir.FullName, _ => { }, _ => { }).Should().BeEmpty();
    }

    // ---- the registry-backed ledger ----------------------------------------------------

    [Fact]
    public void RegistryLedger_RoundTrips_AndTreatsAnyPresentValueAsEnabled()
    {
        var subKey = $@"Software\GamingCafe-Tests\{Guid.NewGuid():N}";
        var ledger = new RegistryProtectionLedger(RegistryHive.CurrentUser, subKey);
        try
        {
            ledger.Read().Should().Be(LedgerState.Absent);

            ledger.Record();
            ledger.Read().Should().Be(LedgerState.Present);
            ledger.Record(); // idempotent
            ledger.Read().Should().Be(LedgerState.Present);

            ledger.Clear();
            ledger.Read().Should().Be(LedgerState.Absent);
            ledger.Clear(); // clearing an absent ledger is not an error

            // Tampering with the value's type or data must not read as "never enabled".
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            using (var key = root.CreateSubKey(subKey, writable: true))
                key.SetValue(RegistryProtectionLedger.ValueName, "0", RegistryValueKind.String);
            ledger.Read().Should().Be(LedgerState.Present);
        }
        finally
        {
            ledger.DeleteKeyForTests();
        }
    }
}
