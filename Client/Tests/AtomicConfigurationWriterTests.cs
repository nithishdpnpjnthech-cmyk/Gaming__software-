using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using GamingCafe.AgentSetup.Services;

namespace GamingCafe.ClientTests;

public sealed class AtomicConfigurationWriterTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"gcms-setup-config-{Guid.NewGuid():N}");
    private string ConfigPath => Path.Combine(_directory, "agent_config.json");

    public AtomicConfigurationWriterTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public void WritesAndReplacesExistingConfigWithoutChangingItsSecurityDescriptor()
    {
        AtomicConfigurationWriter.Write(ConfigPath, "original identity");
        var before = FileSystemAclExtensions.GetAccessControl(new FileInfo(ConfigPath))
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group);

        AtomicConfigurationWriter.Write(ConfigPath, "updated endpoint with same identity");

        Assert.Equal("updated endpoint with same identity", File.ReadAllText(ConfigPath));
        Assert.Equal(before, FileSystemAclExtensions.GetAccessControl(new FileInfo(ConfigPath))
            .GetSecurityDescriptorSddlForm(AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group));
        Assert.Empty(Directory.GetFiles(_directory, ".gcms-config-*.tmp"));
    }

    [Fact]
    public void ReplacementPreservesAnExplicitProtectedAcl()
    {
        File.WriteAllText(ConfigPath, "original");
        var security = FileSystemAclExtensions.GetAccessControl(new FileInfo(ConfigPath));
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
        FileSystemAclExtensions.SetAccessControl(new FileInfo(ConfigPath), security);
        const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group;
        var before = FileSystemAclExtensions.GetAccessControl(new FileInfo(ConfigPath), sections).GetSecurityDescriptorSddlForm(sections);

        AtomicConfigurationWriter.Write(ConfigPath, "updated");

        Assert.Equal(before, FileSystemAclExtensions.GetAccessControl(new FileInfo(ConfigPath), sections).GetSecurityDescriptorSddlForm(sections));
        Assert.Equal("updated", File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void LockedExistingConfigRemainsIntactWhenReplacementFails()
    {
        File.WriteAllText(ConfigPath, "valid prior configuration");
        using (new FileStream(ConfigPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Record.Exception(() => AtomicConfigurationWriter.Write(ConfigPath, "new configuration"));
            Assert.True(error is IOException or UnauthorizedAccessException, $"Unexpected result: {error}");
        }

        Assert.Equal("valid prior configuration", File.ReadAllText(ConfigPath));
        Assert.Empty(Directory.GetFiles(_directory, ".gcms-config-*.tmp"));
    }

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(_directory)) File.Delete(file);
        Directory.Delete(_directory);
    }
}
