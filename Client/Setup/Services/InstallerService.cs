using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    string? DeployedAgentVersion,
    ProtectionState? Protection = null);

/// <summary>
/// The protection state as reported by the installed Agent (`--protection-state`), i.e. the same evaluation the
/// service enforces. <c>Healthy</c> is narrower than <c>Enforced</c>: an enforced workstation whose credential or
/// storage is unusable is locked down but needs recovery and must not be described as protected.
/// </summary>
public sealed record ProtectionState(
    bool Enforced, bool Healthy, string Reason, bool CredentialReadable, bool RecoveryVerified);

public sealed record InstallExecutionResult(
    bool Succeeded,
    string Summary,
    bool ServiceRunning,
    bool IdentityPreserved,
    ClientHealthState? Health = null);

public sealed record SiteConnection(string ServerHost, int ServerPort, string? CertificateSha256 = null);

public class InstallerService
{
    public const string EmbeddedPayloadResourceName = "GamingCafe.ClientPayload.zip";
    public const string EmbeddedServerTrustResourceName = "GamingCafe.ServerPublicTrust.cer";
    public const string EmbeddedSiteConnectionResourceName = "GamingCafe.SiteConnection.json";
    private static readonly string InstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "Agent");
    private static readonly string LockInstallDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "LockScreen");
    internal static readonly string DataDir = Path.Combine(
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

    public static SiteConnection? ReadEmbeddedSiteConnection()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedSiteConnectionResourceName);
        return stream is null ? null : ParseSiteConnection(stream);
    }

    internal static SiteConnection ParseSiteConnection(Stream stream)
    {
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        // serverCertificateSha256 is optional: the pin the site administrator verified when the installer was built.
        var hasPin = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("serverCertificateSha256", out _);
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != (hasPin ? 3 : 2) ||
            !root.TryGetProperty("serverHost", out var hostValue) || hostValue.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("serverPort", out var portValue) || portValue.ValueKind != JsonValueKind.Number || !portValue.TryGetInt32(out var port))
            throw new InvalidDataException("The embedded site connection configuration is invalid.");
        string? pin = null;
        if (hasPin)
        {
            pin = root.GetProperty("serverCertificateSha256").ValueKind == JsonValueKind.String ? root.GetProperty("serverCertificateSha256").GetString() : null;
            if (pin is null || pin.Length != 64 || !pin.All(Uri.IsHexDigit))
                throw new InvalidDataException("The embedded site certificate fingerprint is invalid.");
            pin = pin.ToUpperInvariant();
        }
        var host = hostValue.GetString();
        if (string.IsNullOrWhiteSpace(host) || host != host.Trim() || host.Length > 253 ||
            Uri.CheckHostName(host) == UriHostNameType.Unknown || port is < 1 or > 65535)
            throw new InvalidDataException("The embedded site server hostname or port is invalid.");
        return new SiteConnection(host, port, pin);
    }

    /// <summary>
    /// The certificate pin that may be used without typing a fingerprint, or null when manual verification is required.
    /// Both conditions must hold: the site installer carries a build-time pin that matches the embedded certificate, and the
    /// installer itself has a valid signature from a publisher this PC already trusts (established independently).
    /// </summary>
    internal static string? ResolveAutomaticTrustPin(SiteConnection? site, X509Certificate2 embedded, bool installerSignatureTrusted)
    {
        if (site?.CertificateSha256 is not { Length: 64 } pin || !installerSignatureTrusted) return null;
        var expected = Convert.FromHexString(pin);
        return CryptographicOperations.FixedTimeEquals(expected, embedded.GetCertHash(HashAlgorithmName.SHA256)) ? pin : null;
    }

    /// <summary>Automatic provisioning of the embedded site certificate. Attempted is false when manual verification is needed.</summary>
    public static (bool Attempted, bool Succeeded, string Message) TryAutomaticEmbeddedTrust(string? serverHost)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedServerTrustResourceName);
        if (stream is null) return (false, false, "No approved server certificate is embedded in this installer.");
        SiteConnection? site;
        try { site = ReadEmbeddedSiteConnection(); }
        catch (Exception ex) when (ex is InvalidDataException or JsonException) { return (false, false, "The embedded site connection is invalid."); }
        if (site?.CertificateSha256 is null) return (false, false, "This installer has no build-time certificate pin; verify the fingerprint manually.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var encoded = memory.ToArray();
        if (X509Certificate2.GetCertContentType(encoded) != X509ContentType.Cert)
            return (false, false, "Only a single public X.509 certificate may be imported.");
        using var cert = X509CertificateLoader.LoadCertificate(encoded);
        var signatureTrusted = InstallerSignature.IsOwnSignatureTrusted(out var signatureReason);
        var pin = ResolveAutomaticTrustPin(site, cert, signatureTrusted);
        if (pin is null)
            return (false, false, signatureTrusted ? "The embedded certificate does not match this installer's approved fingerprint; verify it manually."
                : signatureReason + " Verify the certificate fingerprint manually.");
        var result = InstallPublicTrustCertificate(cert, pin, administratorAuthorized: true, serverHost);
        return (true, result.Succeeded, result.Message);
    }

    public static (bool Succeeded, string Message, string? Thumbprint) InstallEmbeddedPublicTrustCertificate(string? expectedSha256, bool administratorAuthorized, string? serverHost = null)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedServerTrustResourceName);
        if (stream == null)
            return (false, "No approved server trust certificate is embedded in this installer.", null);

        try
        {
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var encoded = memory.ToArray();
            if (X509Certificate2.GetCertContentType(encoded) != X509ContentType.Cert)
                return (false, "Only a single public X.509 certificate may be imported.", null);
            using var cert = X509CertificateLoader.LoadCertificate(encoded);
            return InstallPublicTrustCertificate(cert, expectedSha256, administratorAuthorized, serverHost);
        }
        catch (Exception ex)
        {
            return (false, $"Embedded certificate could not be read: {ex.Message}", null);
        }
    }

    public static (bool Succeeded, string Message, string? Thumbprint) InstallPublicTrustCertificate(string cerPath, string? expectedSha256 = null, bool administratorAuthorized = false, string? serverHost = null)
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
            var encoded = File.ReadAllBytes(cerPath);
            if (X509Certificate2.GetCertContentType(encoded) != X509ContentType.Cert)
                return (false, "Only a single public X.509 certificate may be imported; private key containers are prohibited.", null);
            using var cert = X509CertificateLoader.LoadCertificate(encoded);
            return InstallPublicTrustCertificate(cert, expectedSha256, administratorAuthorized, serverHost);
        }
        catch (Exception ex)
        {
            return (false, $"Certificate import failed: {ex.Message}", null);
        }
    }

    internal static (bool Succeeded, string Message, string? Thumbprint) ValidatePublicTrustCertificate(
        X509Certificate2 cert, string? expectedSha256, bool administratorAuthorized) =>
        GamingCafe.Shared.Security.PublicCertificateTrust.Validate(cert, expectedSha256, administratorAuthorized);

    internal static (bool Succeeded, string Message, string? Thumbprint) ValidateServerTrustCertificate(
        X509Certificate2 cert, string? expectedSha256, bool administratorAuthorized, string? serverHost)
    {
        var validation = ValidatePublicTrustCertificate(cert, expectedSha256, administratorAuthorized);
        if (!validation.Succeeded) return validation;
        if (string.IsNullOrWhiteSpace(serverHost) || Uri.CheckHostName(serverHost) == UriHostNameType.Unknown ||
            !cert.MatchesHostname(serverHost, allowWildcards: false, allowCommonName: false))
            return (false, "The certificate SAN does not match the server hostname or IP.", validation.Thumbprint);
        var ekus = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().ToArray();
        if (ekus.Length != 1 || !ekus[0].EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>()
            .Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1"))
            return (false, "The certificate does not permit Server Authentication.", validation.Thumbprint);
        if (cert.Extensions.OfType<X509BasicConstraintsExtension>().Any(extension => extension.CertificateAuthority))
            return (false, "A certificate authority cannot be installed through the server-certificate workflow.", validation.Thumbprint);
        if (!cert.SubjectName.RawData.AsSpan().SequenceEqual(cert.IssuerName.RawData))
            return (false, "Only an approved self-signed server certificate can be installed as a trust anchor.", validation.Thumbprint);
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(cert);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new System.Security.Cryptography.Oid("1.3.6.1.5.5.7.3.1"));
        if (!chain.Build(cert))
            return (false, "The approved server certificate chain could not be validated.", validation.Thumbprint);
        return validation;
    }

    private static (bool Succeeded, string Message, string? Thumbprint) InstallPublicTrustCertificate(X509Certificate2 cert, string? expectedSha256, bool administratorAuthorized, string? serverHost)
    {
        var validation = ValidateServerTrustCertificate(cert, expectedSha256, administratorAuthorized, serverHost);
        if (!validation.Succeeded) return validation;
        if (!IsElevatedAdministrator())
            return (false, "Installing trusted certificates into LocalMachine\\Root requires elevated Administrator rights.", validation.Thumbprint);

        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        if (store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, validOnly: false).Count > 0)
            return (true, $"Approved public server certificate (SHA-256 {validation.Thumbprint}) is already trusted in LocalMachine\\Root.", validation.Thumbprint);
        store.Add(cert);
        return (true, $"Trusted public server certificate (SHA-256 {validation.Thumbprint}) installed in LocalMachine\\Root.", validation.Thumbprint);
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
            var outcome = DescribeInstallOutcome(health);
            onProgress?.Invoke(outcome);
            return new InstallExecutionResult(true, outcome, true, identityPreserved, health);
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

    internal static void CreateProtectedStagingDirectory(string path)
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

        // File existence is not evidence of protection: a marker can sit next to an unreadable credential or in
        // storage whose owner/ACL is untrusted. Ask the installed Agent, which runs the evaluation the service
        // enforces. No answer means "unverified", never "active".
        var protection = agentOk ? QueryProtectionState(agentExe) : null;
        var (hasCredential, recoveryVerified, enforcementEnabled) = InterpretProtection(protection);
        bool identityPreserved = !hadIdentityBefore || File.Exists(Path.Combine(DataDir, "identity.bin"));

        return new ClientHealthState(
            serviceRunning, agentOk, lockOk, lockRunning,
            hasCredential, recoveryVerified, enforcementEnabled, identityPreserved, version, protection);
    }

    /// <summary>
    /// Runs the installed Agent's read-only <c>--protection-state</c> report. Returns null when the Agent is missing,
    /// not elevated, slow, exits non-zero, or prints anything other than the expected report.
    /// </summary>
    internal static ProtectionState? QueryProtectionState(string agentExe, TimeSpan? timeout = null)
    {
        if (!File.Exists(agentExe)) return null;
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = agentExe,
                Arguments = "--protection-state",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            if (proc == null) return null;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            _ = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit((int)(timeout ?? TimeSpan.FromSeconds(10)).TotalMilliseconds))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            proc.WaitForExit(); // drain the redirected streams
            return proc.ExitCode == 0 ? ParseProtectionState(stdout.GetAwaiter().GetResult()) : null;
        }
        catch
        {
            return null;
        }
    }

    internal static ProtectionState? ParseProtectionState(string? output)
    {
        var line = (output ?? string.Empty).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
        if (line is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out var version) || version != 1 ||
                !TryReadBool(root, "enforced", out var enforced) ||
                !TryReadBool(root, "healthy", out var healthy) ||
                !TryReadBool(root, "credentialReadable", out var credentialReadable) ||
                !TryReadBool(root, "recoveryVerified", out var recoveryVerified) ||
                !root.TryGetProperty("reason", out var reasonElement) || reasonElement.ValueKind != JsonValueKind.String)
                return null;
            var reason = reasonElement.GetString();
            // The reason is shown to the operator: accept only the Agent's identifier-style names.
            // \z, not $: "$" would also accept a trailing newline.
            if (reason is null || !Regex.IsMatch(reason, "^[A-Za-z]{1,40}\\z")) return null;
            if (healthy && !enforced) return null; // contradictory: do not trust any of it
            return new ProtectionState(enforced, healthy, reason, credentialReadable, recoveryVerified);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryReadBool(JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out var element) ||
            element.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        value = element.GetBoolean();
        return true;
    }

    /// <summary>
    /// "Kiosk protection is active" is true only for a healthy report; an unknown or damaged state is never active.
    /// </summary>
    internal static (bool HasCredential, bool RecoveryVerified, bool EnforcementEnabled) InterpretProtection(ProtectionState? protection) =>
        protection is null
            ? (false, false, false)
            : (protection.CredentialReadable, protection.RecoveryVerified, protection.Healthy);

    /// <summary>Operator-facing protection wording that never says "active" for anything but a healthy state.</summary>
    public static string DescribeProtection(ClientHealthState health) => health.Protection switch
    {
        null => "UNVERIFIED (the installed Agent did not report its state)",
        { Healthy: true } => "ACTIVE",
        { Enforced: true } enforced => $"ENFORCED, RECOVERY REQUIRED ({enforced.Reason})",
        _ => "STAGED OFF",
    };

    internal static string DescribeInstallOutcome(ClientHealthState health) => health.Protection switch
    {
        { Healthy: true } =>
            "Installation complete. GamingCafeClientAgent is running and Kiosk protection is active.",
        { Enforced: true } enforced =>
            $"Agent service is running and the workstation stays locked down, but kiosk protection needs recovery ({enforced.Reason}). " +
            "An administrator must repair or re-provision the maintenance credential before this PC is treated as protected.",
        { } =>
            "Agent service is running; LockScreen is staged pending recovery verification. Kiosk protection is NOT active yet.",
        _ =>
            "Agent service is running, but its kiosk protection state could not be verified. Do not treat this PC as protected until it is.",
    };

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
