using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Threading.Tasks;

namespace GamingCafe.AgentSetup.Services;

public sealed record ClientHealthState(
    bool ServiceRunning,
    bool AgentBinaryOk,
    bool LockScreenBinaryOk,
    bool LockScreenRunning,
    bool HasMaintenanceCredential,
    bool RecoveryVerified,
    bool EnforcementEnabled,
    bool IdentityPreserved,
    string? DeployedAgentVersion);

public sealed record InstallExecutionResult(
    bool Succeeded,
    string Summary,
    bool ServiceRunning,
    bool IdentityPreserved,
    ClientHealthState? Health = null);

public class InstallerService
{
    public const string EmbeddedPayloadResourceName = "GamingCafe.ClientPayload.zip";
    public const string EmbeddedServerTrustResourceName = "GamingCafe.ServerPublicTrust.cer";
    private static readonly string InstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "Agent");
    private static readonly string LockInstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "LockScreen");
    private static readonly string DataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
    public const string ServiceName = "GamingCafeClientAgent";

    public static bool HasEmbeddedPayload()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPayloadResourceName);
        return stream != null;
    }

    public static bool HasEmbeddedServerTrustCertificate()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedServerTrustResourceName);
        return stream != null;
    }

    public static (bool Succeeded, string Message, string? Thumbprint) InstallEmbeddedPublicTrustCertificate()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedServerTrustResourceName);
        if (stream == null)
            return (false, "No approved server trust certificate is embedded in this installer.", null);

        try
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            using var cert = X509CertificateLoader.LoadCertificate(memory.ToArray());
            return InstallPublicTrustCertificate(cert);
        }
        catch (Exception ex)
        {
            return (false, $"Embedded certificate could not be read: {ex.Message}", null);
        }
    }

    public static (bool Succeeded, string Message, string? Thumbprint) InstallPublicTrustCertificate(string cerPath)
    {
        if (string.IsNullOrWhiteSpace(cerPath) || !File.Exists(cerPath))
            return (false, "Select an existing public .cer certificate file.", null);

        var ext = Path.GetExtension(cerPath);
        if (string.Equals(ext, ".pfx", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".p12", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".key", StringComparison.OrdinalIgnoreCase))
            return (false, "Private key files (.pfx/.p12/.key) are rejected. Use only the public .cer trust file.", null);

        try
        {
            using var cert = X509CertificateLoader.LoadCertificateFromFile(cerPath);
            return InstallPublicTrustCertificate(cert);
        }
        catch (Exception ex)
        {
            return (false, $"Certificate import failed: {ex.Message}", null);
        }
    }

    private static (bool Succeeded, string Message, string? Thumbprint) InstallPublicTrustCertificate(X509Certificate2 cert)
    {
        if (cert.HasPrivateKey)
            return (false, "Certificates containing a private key are prohibited on gaming stations.", null);
        if (!IsElevatedAdministrator())
            return (false, "Installing trusted certificates into LocalMachine\\Root requires elevated Administrator rights.", cert.Thumbprint);

        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        if (store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, validOnly: false).Count > 0)
            return (true, $"Approved public server certificate ({cert.Thumbprint}) is already trusted in LocalMachine\\Root.", cert.Thumbprint);
        store.Add(cert);
        return (true, $"Trusted public server certificate ({cert.Thumbprint}) installed in LocalMachine\\Root.", cert.Thumbprint);
    }

    public static bool IsElevatedAdministrator()
    {
        try
        {
            using var current = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(current).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> InstallAndStartServiceAsync(string serverHost, int serverPort) =>
        (await InstallAndVerifyAsync(serverHost, serverPort)).Succeeded;

    public static async Task<InstallExecutionResult> InstallAndVerifyAsync(
        string serverHost,
        int serverPort,
        Action<string>? onProgress = null)
    {
        string? tempStagingRoot = null;
        bool hadIdentityBefore = File.Exists(Path.Combine(DataDir, "identity.bin"));

        try
        {
            onProgress?.Invoke("Preparing GamingCafe Client Suite installer payload...");
            string scriptPath;

            using var embeddedStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPayloadResourceName);
            if (embeddedStream != null)
            {
                tempStagingRoot = Path.Combine(DataDir, "setup-staging-" + Guid.NewGuid().ToString("N"));
                CreateProtectedStagingDirectory(tempStagingRoot);
                ExtractZipSafely(embeddedStream, tempStagingRoot);
                scriptPath = Path.Combine(tempStagingRoot, "Scripts", "Install-ClientSuite.ps1");
            }
            else
            {
                scriptPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Scripts", "Install-ClientSuite.ps1"));
            }

            if (!File.Exists(scriptPath))
                return new InstallExecutionResult(false, "Client Suite installation script was not found.", false, true);

            onProgress?.Invoke("Deploying binaries, hardening directory ACLs, and configuring service...");
            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = !IsElevatedAdministrator(),
                Verb = IsElevatedAdministrator() ? string.Empty : "runas",
                CreateNoWindow = IsElevatedAdministrator(),
                RedirectStandardOutput = IsElevatedAdministrator(),
                RedirectStandardError = IsElevatedAdministrator()
            };
            foreach (string argument in new[]
                     {
                         "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", scriptPath,
                         "-ServerHost", serverHost,
                         "-ServerPort", serverPort.ToString(System.Globalization.CultureInfo.InvariantCulture)
                     })
            {
                start.ArgumentList.Add(argument);
            }

            using var installer = Process.Start(start);
            if (installer == null)
                return new InstallExecutionResult(false, "Could not launch Windows PowerShell installer process.", false, true);

            await installer.WaitForExitAsync();
            if (installer.ExitCode != 0)
            {
                string detail = IsElevatedAdministrator() ? (await installer.StandardError.ReadToEndAsync()).Trim() : string.Empty;
                return new InstallExecutionResult(
                    false,
                    string.IsNullOrWhiteSpace(detail)
                        ? $"Installer exited with code {installer.ExitCode}; any partial changes were rolled back cleanly."
                        : $"Installer failed and rolled back: {detail}",
                    false,
                    !hadIdentityBefore || File.Exists(Path.Combine(DataDir, "identity.bin")));
            }

            onProgress?.Invoke("Running post-install Windows Service, LockScreen, and enforcement health checks...");
            bool serviceRunning = await WaitForServiceRunningAsync(TimeSpan.FromSeconds(15));
            bool agentBinaryOk = File.Exists(Path.Combine(InstallDir, "GamingCafe.ClientAgent.exe"));
            bool lockBinaryOk = File.Exists(Path.Combine(LockInstallDir, "GamingCafe.LockScreen.exe"));
            bool identityPreserved = !hadIdentityBefore || File.Exists(Path.Combine(DataDir, "identity.bin"));

            if (!serviceRunning || !agentBinaryOk || !lockBinaryOk)
            {
                var failedHealth = ReadClientHealthState(hadIdentityBefore);
                return new InstallExecutionResult(
                    false,
                    $"Health verification failed (Service Running: {serviceRunning}, Agent: {agentBinaryOk}, LockScreen: {lockBinaryOk}).",
                    serviceRunning,
                    identityPreserved,
                    failedHealth);
            }

            var health = ReadClientHealthState(hadIdentityBefore);
            onProgress?.Invoke(health.EnforcementEnabled
                ? "Client Suite installed and persistent LockScreen enforcement is active."
                : "Client Suite installed cleanly; complete recovery verification to activate kiosk protection.");
            return new InstallExecutionResult(
                true,
                health.EnforcementEnabled
                    ? "Installation complete. GamingCafeClientAgent is running and Kiosk protection is active."
                    : "Agent service is running; LockScreen is staged pending recovery verification.",
                true,
                identityPreserved,
                health);
        }
        catch (Exception ex)
        {
            return new InstallExecutionResult(
                false,
                $"Installation failed: {ex.Message}",
                false,
                !hadIdentityBefore || File.Exists(Path.Combine(DataDir, "identity.bin")));
        }
        finally
        {
            if (tempStagingRoot != null && Directory.Exists(tempStagingRoot))
            {
                try { Directory.Delete(tempStagingRoot, recursive: true); } catch { }
            }
        }
    }

    internal static void ExtractZipSafely(Stream zipStream, string destinationDirectory)
    {
        var fullRoot = Path.GetFullPath(destinationDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/'))
            {
                var dirTarget = Path.GetFullPath(Path.Combine(fullRoot, entry.FullName));
                if (!dirTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Blocked archive directory path traversal.");
                Directory.CreateDirectory(dirTarget);
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(fullRoot, entry.FullName));
            if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Blocked archive file path traversal.");
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void CreateProtectedStagingDirectory(string path)
    {
        Directory.CreateDirectory(DataDir);
        if (!IsElevatedAdministrator())
        {
            Directory.CreateDirectory(path);
            return;
        }

        var security = new DirectorySecurity();
        var adminSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var systemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        security.SetOwner(adminSid);
        security.SetAccessRuleProtection(true, false);
        foreach (var sid in new[] { adminSid, systemSid })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None, AccessControlType.Allow));
        }
        new DirectoryInfo(path).Create(security);
    }

    public static ClientHealthState ReadClientHealthState(bool hadIdentityBefore = false)
    {
        string agentExe = Path.Combine(InstallDir, "GamingCafe.ClientAgent.exe");
        string lockExe = Path.Combine(LockInstallDir, "GamingCafe.LockScreen.exe");
        string maintDir = Path.Combine(DataDir, "maintenance");
        bool serviceRunning = QueryServiceRunning();
        bool agentOk = File.Exists(agentExe);
        bool lockOk = File.Exists(lockExe);
        string? version = null;
        if (agentOk)
        {
            try
            {
                version = FileVersionInfo.GetVersionInfo(agentExe).ProductVersion?.Split('+')[0];
            }
            catch { }
        }

        bool lockRunning = false;
        try
        {
            foreach (var proc in Process.GetProcessesByName("GamingCafe.LockScreen"))
            {
                using (proc)
                {
                    if (!proc.HasExited && proc.SessionId != 0 &&
                        string.Equals(proc.MainModule?.FileName, lockExe, StringComparison.OrdinalIgnoreCase))
                    {
                        lockRunning = true;
                        break;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // A protected or exiting process is not acceptable evidence that
            // this install's companion is healthy.
            lockRunning = false;
        }

        bool hasCredential = File.Exists(Path.Combine(maintDir, "credential.bin"));
        bool recoveryVerified = File.Exists(Path.Combine(maintDir, "recovery-test.json"));
        bool enforcementEnabled = File.Exists(Path.Combine(maintDir, "enforcement.json"));
        bool identityPreserved = !hadIdentityBefore || File.Exists(Path.Combine(DataDir, "identity.bin"));

        return new ClientHealthState(
            serviceRunning, agentOk, lockOk, lockRunning,
            hasCredential, recoveryVerified, enforcementEnabled, identityPreserved, version);
    }

    public static async Task<(bool Succeeded, string Message)> ProvisionMaintenancePasswordAsync(string password)
    {
        if (string.IsNullOrEmpty(password) || password.Length is < 16 or > 128)
            return (false, "Maintenance password must contain between 16 and 128 characters.");
        string agentExe = Path.Combine(InstallDir, "GamingCafe.ClientAgent.exe");
        if (!File.Exists(agentExe))
            return (false, "Installed Client Agent executable was not found.");
        if (!IsElevatedAdministrator())
            return (false, "Provisioning the maintenance password requires elevated Administrator rights.");

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = agentExe,
                Arguments = "--provision-maintenance-stdin",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardError = true
            });
            if (proc == null) return (false, "Could not invoke Client Agent maintenance provisioning.");
            await proc.StandardInput.WriteLineAsync(password);
            await proc.StandardInput.FlushAsync();
            proc.StandardInput.Close();
            await proc.WaitForExitAsync();
            string err = (await proc.StandardError.ReadToEndAsync()).Trim();
            return proc.ExitCode == 0
                ? (true, "Offline maintenance recovery password provisioned cleanly.")
                : (false, string.IsNullOrWhiteSpace(err) ? "Could not provision maintenance password." : err);
        }
        catch (Exception ex)
        {
            return (false, $"Provisioning failed: {ex.Message}");
        }
    }

    public static async Task<(bool Succeeded, string Message)> RequestStagedLockScreenLaunchAsync() =>
        await RunAgentMaintenanceCommandAsync("--launch-staged-lockscreen", "Staged LockScreen launch requested from Agent service.");

    public static async Task<(bool Succeeded, string Message)> EnableVerifiedLockScreenAsync() =>
        await RunAgentMaintenanceCommandAsync("--enable-lockscreen-setup", "Persistent LockScreen enforcement activated.");

    private static async Task<(bool Succeeded, string Message)> RunAgentMaintenanceCommandAsync(string args, string successMessage)
    {
        string agentExe = Path.Combine(InstallDir, "GamingCafe.ClientAgent.exe");
        if (!File.Exists(agentExe))
            return (false, "Installed Client Agent executable was not found.");
        if (!IsElevatedAdministrator())
            return (false, "Administrator privileges are required for this operation.");

        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = agentExe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc == null) return (false, "Could not launch Client Agent helper.");
            await proc.WaitForExitAsync();
            string err = (await proc.StandardError.ReadToEndAsync()).Trim();
            return proc.ExitCode == 0
                ? (true, successMessage)
                : (false, string.IsNullOrWhiteSpace(err) ? $"Agent command '{args}' returned code {proc.ExitCode}." : err);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static async Task<bool> WaitForServiceRunningAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow <= deadline)
        {
            if (QueryServiceRunning()) return true;
            await Task.Delay(500);
        }
        return false;
    }

    private static bool QueryServiceRunning()
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = $"query \"{ServiceName}\"",
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc == null) return false;
            var output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void UninstallService(bool retainData = true)
    {
        try
        {
            RunProcess("sc.exe", $"stop \"{ServiceName}\"");
            RunProcess("sc.exe", $"delete \"{ServiceName}\"");
            RunProcess("netsh.exe", "advfirewall firewall delete rule name=\"Gaming Cafe Client Agent\"");

            if (Directory.Exists(InstallDir))
                Directory.Delete(InstallDir, true);

            if (!retainData && Directory.Exists(DataDir))
                Directory.Delete(DataDir, true);
        }
        catch { }
    }

    private static void RunProcess(string fileName, string args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
        }
        catch { }
    }
}
