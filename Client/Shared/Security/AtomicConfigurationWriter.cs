using System;
using System.IO;
using System.Security.AccessControl;
using System.Text;

namespace GamingCafe.Shared.Security;

public static class AtomicConfigurationWriter
{
    public static void Write(string path, string contents)
    {
        var destination = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(destination) ?? throw new IOException("Configuration directory is missing.");
        if (!Directory.Exists(directory) || Directory.Exists(destination))
            throw new IOException("Configuration path is not a regular file in an existing directory.");
        if (File.Exists(destination) && (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Configuration path must not be a reparse point.");

        var temporary = Path.Combine(directory, $".gcms-config-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
                writer.Write(contents);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            if (OperatingSystem.IsWindows() && File.Exists(destination))
            {
                const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner | AccessControlSections.Group;
                var security = FileSystemAclExtensions.GetAccessControl(new FileInfo(destination), sections);
                var expected = security.GetSecurityDescriptorSddlForm(sections);
                var staged = FileSystemAclExtensions.GetAccessControl(new FileInfo(temporary), sections).GetSecurityDescriptorSddlForm(sections);
                if (!string.Equals(expected, staged, StringComparison.Ordinal))
                {
                    var stagedSecurity = new FileSecurity();
                    stagedSecurity.SetSecurityDescriptorSddlForm(expected, AccessControlSections.Access);
                    FileSystemAclExtensions.SetAccessControl(new FileInfo(temporary), stagedSecurity);
                    staged = FileSystemAclExtensions.GetAccessControl(new FileInfo(temporary), sections).GetSecurityDescriptorSddlForm(sections);
                }
                if (!string.Equals(expected, staged, StringComparison.Ordinal))
                    throw new IOException("Unable to preserve the client configuration security descriptor.");
                File.Move(temporary, destination, overwrite: true);
            }
            else
            {
                File.Move(temporary, destination, overwrite: true);
            }
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
