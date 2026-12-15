using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using FluentAssertions;
using GamingCafe.ClientAgent.Security;
using GamingCafe.ClientAgent.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// The protected maintenance folders on a real NTFS disk. rc11 and earlier rejected every folder they had just created
/// ("is a link or junction"): a DirectoryInfo that had looked at the path before it existed kept answering "nothing here",
/// with every attribute bit set, after the ACL-aware Create.
/// </summary>
public sealed class MaintenanceStorageDirectoryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gcms-storage-").FullName;

    public void Dispose()
    {
        // Links first, so deleting the tree can never follow one out of it.
        foreach (var entry in Directory.EnumerateDirectories(_root, "*", new EnumerationOptions
                 { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }).ToArray())
            if (Directory.Exists(entry) && (File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                Directory.Delete(entry);
        Directory.Delete(_root, recursive: true);
    }

    private string At(params string[] parts) => Path.Combine([_root, .. parts]);

    /// <summary>Same shape as the product ACL, but owned by the test user so no elevation is needed.</summary>
    private static DirectorySecurity OwnSecurity()
    {
        var me = WindowsIdentity.GetCurrent().User!;
        var security = new DirectorySecurity();
        security.SetOwner(me);
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    private static void Ensure(string path) => MaintenanceAccess.EnsurePrivateDirectory(path, OwnSecurity, (_, _) => { });

    private static void Validate(DirectoryInfo directory)
    {
        var method = typeof(MaintenanceAccess).GetMethod("ValidateDirectory", BindingFlags.Static | BindingFlags.NonPublic,
            [typeof(DirectoryInfo)])!;
        try { method.Invoke(null, [directory]); }
        catch (TargetInvocationException ex) { throw ex.InnerException!; }
    }

    private static void Junction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        process.WaitForExit();
        process.ExitCode.Should().Be(0, "the test needs a real junction");
        (File.GetAttributes(link) & FileAttributes.ReparsePoint).Should().NotBe(0);
    }

    [Fact]
    public void ADirectoryThatWasJustCreated_IsAccepted()
    {
        var path = At("maintenance");
        Action create = () => Ensure(path);
        create.Should().NotThrow("rc11 failed here on every first installation");
        Directory.Exists(path).Should().BeTrue();
        create.Should().NotThrow("and an existing directory stays accepted");
    }

    [Fact]
    public void ADirectoryInfoThatLookedBeforeTheDirectoryExisted_IsReadAgainFromDisk()
    {
        var directory = new DirectoryInfo(At("maintenance"));
        directory.Exists.Should().BeFalse();
        directory.Create(OwnSecurity());

        Action validate = () => Validate(directory);
        // Owned by the test user, so the production owner rule must be what rejects it - not an imaginary link.
        validate.Should().Throw<IOException>().Which.Message.Should().Contain("trusted owner").And.NotContain("junction");
    }

    [Fact]
    public void AnExistingDirectoryMarkedNotContentIndexed_IsAccepted()
    {
        var path = Directory.CreateDirectory(At("maintenance")).FullName;
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.NotContentIndexed);
        Action check = () => Ensure(path);
        check.Should().NotThrow();
    }

    [Fact]
    public void AMissingDirectory_IsReportedAsMissing_NotAsALink()
    {
        Action validate = () => Validate(new DirectoryInfo(At("nowhere")));
        validate.Should().Throw<IOException>().Which.Message.Should().Contain("does not exist").And.NotContain("junction");
    }

    [Fact]
    public void AMissingDataDirectory_FailsSetupValidation_AndCreatesNothing()
    {
        Action validate = () => MaintenanceAccess.ValidateSetupStorageAt(At("no-parent", "GamingCafe"));
        validate.Should().Throw<IOException>().Which.Message.Should().Contain("does not exist");
        Directory.Exists(At("no-parent")).Should().BeFalse();
    }

    [Fact]
    public void AFileWhereTheDirectoryShouldBe_IsRejected()
    {
        File.WriteAllText(At("maintenance"), "not a directory");
        Action validate = () => Validate(new DirectoryInfo(At("maintenance")));
        validate.Should().Throw<IOException>().Which.Message.Should().Contain("not a directory");
    }

    [Fact]
    public void AJunction_IsRejected_EvenWhenItsTargetHasGone()
    {
        var target = Directory.CreateDirectory(At("target")).FullName;
        Junction(At("maintenance"), target);
        Action check = () => Ensure(At("maintenance"));
        check.Should().Throw<IOException>().Which.Message.Should().Contain("link or junction");

        Directory.Delete(target);
        check.Should().Throw<IOException>().Which.Message.Should().Contain("link or junction");
    }

    [SymbolicLinkFact]
    public void ASymbolicLink_IsRejected()
    {
        Directory.CreateSymbolicLink(At("maintenance"), Directory.CreateDirectory(At("target")).FullName);
        Action check = () => Ensure(At("maintenance"));
        check.Should().Throw<IOException>().Which.Message.Should().Contain("link or junction");
    }

    [Fact]
    public void RepairingStorage_NeverWritesThroughALinkedMaintenanceDirectory()
    {
        var data = Directory.CreateDirectory(At("GamingCafe")).FullName;
        var elsewhere = Directory.CreateDirectory(At("elsewhere")).FullName;
        Junction(Path.Combine(data, "maintenance"), elsewhere);

        Action repair = () => MaintenanceAccess.RepairStorageAt(data, _ => { }, _ => { });

        repair.Should().Throw<IOException>().Which.Message.Should().Contain("link or junction");
        Directory.EnumerateFileSystemEntries(elsewhere).Should().BeEmpty("nothing may be created in the link's target");
    }

    /// <summary>
    /// The order PC2 goes through: folders that do not exist yet, the recovery password, the first audit record, a repair.
    /// Folders come from the production creation code; only the ACL is the test user's own.
    /// </summary>
    [Fact]
    public void FreshFolders_TakeTheFirstPasswordAndAuditRecord_AndTheDeviceIdentityIsLeftAlone()
    {
        var data = Directory.CreateDirectory(At("GamingCafe")).FullName;
        var identityFile = Path.Combine(data, "identity.bin");
        File.WriteAllBytes(identityFile, [1, 2, 3, 4]);
        void Storage()
        {
            Ensure(Path.Combine(data, "maintenance"));
            Ensure(Path.Combine(data, "maintenance", "outbox"));
        }

        Storage();
        MaintenanceAccess.ProvisionPasswordAt(data, "Setup-Valid-Maintenance-Pass-123").Should().BeTrue();
        var access = Access(data, Storage);
        access.Authenticate("wrong-maintenance-password").Should().BeNull();
        access.PendingEvents().Should().ContainSingle(e => e.EventType == "AUTH_FAILURE");
        MaintenanceAccess.RepairStorageAt(data, _ => { }, _ => Storage());

        File.ReadAllBytes(identityFile).Should().Equal([1, 2, 3, 4]);
    }

    private static MaintenanceAccess Access(string data, Action storage)
    {
        var configuration = new Mock<IAgentConfigurationStore>();
        configuration.SetupGet(x => x.Config).Returns(new AgentConfig { BackendDeviceId = Guid.NewGuid(), MaintenanceTimeoutMinutes = 1 });
        var identity = new Mock<IDeviceIdentityManager>();
        identity.SetupGet(x => x.Identity).Returns(new DeviceIdentityData { LocalDeviceId = Guid.NewGuid(), DeviceCode = "TEST" });
        return new MaintenanceAccess(configuration.Object, identity.Object, NullLogger<MaintenanceAccess>.Instance, data, storage);
    }

    [Fact]
    public void TheDefaultRules_StillRejectADirectoryOwnedByAnOrdinaryUser()
    {
        var path = At("maintenance");
        new DirectoryInfo(path).Create(OwnSecurity());
        Action check = () => MaintenanceAccess.EnsurePrivateDirectory(path);
        check.Should().Throw<IOException>().Which.Message.Should().Contain("trusted owner");
    }

    // ---- the real, unmodified rules (owner Administrators): these need an elevated test run ----------------------------

    private string ProtectedDataDirectory()
    {
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var security = new DirectorySecurity();
        security.SetOwner(admins);
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { admins, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var path = At("GamingCafe");
        new DirectoryInfo(path).Create(security);
        return path;
    }

    [ElevatedFact]
    public void FirstTimeSetup_CreatesBothProtectedFolders_AndKeepsTheDeviceIdentity()
    {
        var data = ProtectedDataDirectory();
        var identity = Path.Combine(data, "identity.bin");
        File.WriteAllBytes(identity, [1, 2, 3, 4]);

        Action setup = () => MaintenanceAccess.ValidateSetupStorageAt(data);

        setup.Should().NotThrow();
        Directory.Exists(Path.Combine(data, "maintenance", "outbox")).Should().BeTrue();
        setup.Should().NotThrow("a repair runs the same check again");
        File.ReadAllBytes(identity).Should().Equal([1, 2, 3, 4]);
    }

    [ElevatedFact]
    public void FirstTimeProvisioningAndTheAuditOutbox_WorkOnFreshStorage()
    {
        var data = ProtectedDataDirectory();
        MaintenanceAccess.ValidateSetupStorageAt(data);
        MaintenanceAccess.ProvisionPasswordAt(data, "Setup-Valid-Maintenance-Pass-123").Should().BeTrue();

        var access = Access(data, () => MaintenanceAccess.ValidateSetupStorageAt(data));

        access.Authenticate("wrong-maintenance-password").Should().BeNull();
        access.PendingEvents().Should().ContainSingle(e => e.EventType == "AUTH_FAILURE");
    }

    [ElevatedFact]
    public void RepairingRealStorage_RefusesALinkInsideIt_AndLeavesTheTargetAlone()
    {
        var data = ProtectedDataDirectory();
        MaintenanceAccess.ValidateSetupStorageAt(data);
        var elsewhere = Directory.CreateDirectory(At("elsewhere")).FullName;
        var before = new DirectoryInfo(elsewhere).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.All & ~AccessControlSections.Audit);
        Junction(Path.Combine(data, "maintenance", "linked"), elsewhere);

        Action secure = () => MaintenanceAccess.SecureTree(Path.Combine(data, "maintenance"));

        secure.Should().Throw<IOException>().Which.Message.Should().Contain("link");
        new DirectoryInfo(elsewhere).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.All & ~AccessControlSections.Audit)
            .Should().Be(before);
    }
}

internal sealed class ElevatedFactAttribute : FactAttribute
{
    public ElevatedFactAttribute()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            Skip = "Needs an elevated administrator prompt.";
    }
}

internal sealed class SymbolicLinkFactAttribute : FactAttribute
{
    public SymbolicLinkFactAttribute()
    {
        var probe = Path.Combine(Path.GetTempPath(), "gcms-symlink-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateSymbolicLink(probe, Path.GetTempPath());
            Directory.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Skip = "Creating symbolic links needs elevation or Windows developer mode.";
        }
    }
}
