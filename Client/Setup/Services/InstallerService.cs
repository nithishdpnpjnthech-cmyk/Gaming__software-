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
using System.Threading;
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

    /// <summary>
    /// The product version this setup installs, e.g. 1.0.2.12. Not the AssemblyVersion, which is pinned to x.y.z.0 and so
    /// names every release candidate alike (Client\Directory.Build.props).
    /// </summary>
    internal static string ProductVersion { get; } =
        (typeof(InstallerService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "0.0.0").Split('+')[0];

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

    /// <summary>
    /// Reads the certificate the server presents, WITHOUT trusting it: the validation callback records the certificate and
    /// rejects the connection, so no request is sent and nothing is trusted. The operator then confirms it with the pairing
    /// code shown on the Admin PC (InstallFetchedServerCertificate). This replaces copying a .cer file to each gaming PC.
    /// </summary>
    public static async Task<(X509Certificate2? Certificate, string Message)> FetchServerCertificateAsync(string host, int port, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(host) || Uri.CheckHostName(host.Trim()) == UriHostNameType.Unknown || port is < 1 or > 65535)
            return (null, "Enter a valid server hostname or IP address and port first.");
        host = host.Trim();
        System.Net.IPAddress[] addresses;
        try
        {
            using var dnsTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dnsTimeout.CancelAfter(TimeSpan.FromSeconds(5));
            addresses = await System.Net.Dns.GetHostAddressesAsync(host, dnsTimeout.Token);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException)
        {
            return (null, $"'{host}' could not be resolved. Check the name, or use the server's LAN IP address.");
        }
        // IPv4 first: a name that also resolves to an unreachable IPv6 or virtual address must not stall the check.
        foreach (var address in addresses.OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1))
        {
            X509Certificate2? presented = null;
            try
            {
                using var tcp = new System.Net.Sockets.TcpClient(address.AddressFamily);
                using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                await tcp.ConnectAsync(address, port, connectTimeout.Token);
                using var ssl = new System.Net.Security.SslStream(tcp.GetStream(), false, (_, certificate, _, _) =>
                {
                    if (certificate is not null) presented = new X509Certificate2(certificate);
                    return false; // capture only: this connection is never trusted or used
                });
                using var handshakeTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                handshakeTimeout.CancelAfter(TimeSpan.FromSeconds(6));
                try
                {
                    await ssl.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions { TargetHost = host }, handshakeTimeout.Token);
                }
                catch (System.Security.Authentication.AuthenticationException) { /* expected: the callback rejects every certificate */ }
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or OperationCanceledException or IOException) { }
            if (presented is not null) return (presented, $"Certificate received from {host} ({address}).");
        }
        return (null, $"No HTTPS certificate could be read from {host}:{port}. Check that the server is running and the firewall allows the port.");
    }

    /// <summary>Installs a certificate read by FetchServerCertificateAsync once the operator entered the matching pairing code.</summary>
    public static (bool Succeeded, string Message, string? Thumbprint) InstallFetchedServerCertificate(X509Certificate2 cert, string? pairingCodeOrSha256, string? serverHost)
    {
        if (string.IsNullOrWhiteSpace(pairingCodeOrSha256))
            return (false, "Enter the pairing code shown on the Admin PC (Start-LanGCMS, Certificate Manager or Test-GCMSConfiguration).", null);
        // Entering the code from the Admin PC and choosing Trust is the administrator's authorization.
        return InstallPublicTrustCertificate(cert, pairingCodeOrSha256, administratorAuthorized: true, serverHost);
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

    /// <summary>The script arguments of an install. A signer is pinned only when this installer's own signature is trusted.</summary>
    public static IReadOnlyList<string> BuildInstallArguments(string serverHost, int serverPort, string? trustedSignerSha256)
    {
        var arguments = new List<string>
        {
            "-ServerHost", serverHost, "-ServerPort", serverPort.ToString(System.Globalization.CultureInfo.InvariantCulture), "-MigrateEndpoint",
        };
        if (!string.IsNullOrWhiteSpace(trustedSignerSha256))
        {
            arguments.Add("-TrustedUpdateSignerSha256");
            arguments.Add(trustedSignerSha256);
        }
        return arguments;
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
            if (!IsElevatedAdministrator())
                return new InstallExecutionResult(false, "Run GamingCafe.ClientSetup.exe as an administrator (right-click > Run as administrator).", false, true);
            string scriptPath;

            using var embeddedStream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedPayloadResourceName);
            if (embeddedStream != null)
            {
                // Staged under %ProgramFiles%\GamingCafe, which only administrators can write. The shared ProgramData
                // folder used before can be created (and therefore owned) by a standard user before setup runs.
                tempStagingRoot = Path.Combine(StagingParentDir, Guid.NewGuid().ToString("N"));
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
            var run = await RunInstallerScriptAsync(scriptPath,
                BuildInstallArguments(serverHost, serverPort, InstallerSignature.TrustedOwnSignerSha256()),
                onProgress, InstallerTimeout);
            if (!run.Succeeded)
            {
                return new InstallExecutionResult(
                    false,
                    $"{run.Summary} Setup log: {run.LogPath ?? "(not written)"}",
                    false,
                    !hadIdentityBefore || File.Exists(Path.Combine(DataDir, "identity.bin")));
            }

            var endpointNote = DescribeEndpointMigration(run.Output);
            if (endpointNote is not null) onProgress?.Invoke(endpointNote);
            onProgress?.Invoke("Running post-install Windows Service, LockScreen, and enforcement health checks...");
            bool serviceRunning = await WaitForServiceRunningAsync(TimeSpan.FromSeconds(15));
            bool agentBinaryOk = File.Exists(Path.Combine(InstallDir, "GamingCafe.ClientAgent.exe"));
            bool lockBinaryOk = File.Exists(Path.Combine(LockInstallDir, "GamingCafe.LockScreen.exe"));
            bool identityPreserved = !hadIdentityBefore || File.Exists(Path.Combine(DataDir, "identity.bin"));

            if (!serviceRunning || !agentBinaryOk || !lockBinaryOk || !identityPreserved)
            {
                var failedHealth = ReadClientHealthState(hadIdentityBefore);
                return new InstallExecutionResult(
                    false,
                    $"Health verification failed (Service Running: {serviceRunning}, Agent: {agentBinaryOk}, LockScreen: {lockBinaryOk}, Device identity preserved: {identityPreserved}).",
                    serviceRunning,
                    identityPreserved,
                    failedHealth);
            }

            var health = ReadClientHealthState(hadIdentityBefore);
            var outcome = DescribeInstallOutcome(health) + (endpointNote is null ? string.Empty : " " + endpointNote);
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

    public sealed record ExistingInstallation(bool ServicePresent, Version? InstalledVersion, bool AgentPresent, bool LockScreenPresent,
        bool IdentityPresent);

    /// <summary>Read-only look at this PC before anything is changed.</summary>
    public static ExistingInstallation DetectExistingInstallation()
    {
        var agentExe = Path.Combine(InstallDir, "GamingCafe.ClientAgent.exe");
        Version? installed = null;
        if (File.Exists(agentExe))
        {
            try
            {
                var raw = FileVersionInfo.GetVersionInfo(agentExe).FileVersion;
                if (!string.IsNullOrWhiteSpace(raw)) Version.TryParse(raw.Split(' ', '+')[0], out installed);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        bool servicePresent;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
            servicePresent = key?.GetValue("ImagePath") != null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { servicePresent = false; }
        return new ExistingInstallation(servicePresent, installed, File.Exists(agentExe),
            File.Exists(Path.Combine(LockInstallDir, "GamingCafe.LockScreen.exe")), File.Exists(Path.Combine(DataDir, "identity.bin")));
    }

    /// <summary>
    /// What this setup will do, in the same terms as Install-ClientSuite.ps1 (Get-ClientInstallMode), so the operator knows
    /// before clicking Install whether an existing Agent will be upgraded in place, repaired, or refused as a downgrade.
    /// </summary>
    public static string DescribeInstallPlan(ExistingInstallation existing, Version setupVersion)
    {
        var anything = existing.ServicePresent || existing.AgentPresent || existing.LockScreenPresent;
        var identity = existing.IdentityPresent
            ? " The existing device identity and registration are preserved; no duplicate device is created."
            : string.Empty;
        if (!anything)
            return existing.IdentityPresent
                ? $"Repair: no installed Client was found, but device data exists. Client {setupVersion} will be installed.{identity}"
                : $"Fresh installation of Client {setupVersion}. A new device identity is created and enrolled.";
        if (!existing.ServicePresent || !existing.AgentPresent || !existing.LockScreenPresent || existing.InstalledVersion is null)
            return $"Repair of an incomplete installation (service: {(existing.ServicePresent ? "present" : "missing")}, " +
                $"Agent: {(existing.AgentPresent ? "present" : "missing")}, Lock Screen: {(existing.LockScreenPresent ? "present" : "missing")}). " +
                $"Client {setupVersion} will be installed.{identity}";
        var installed = Normalize(existing.InstalledVersion);
        var target = Normalize(setupVersion);
        if (installed < target)
            return $"Upgrade: Client {installed} is installed and will be upgraded in place to {target}. You do not need to uninstall it first.{identity}";
        if (installed > target)
            return $"A newer Client ({installed}) is already installed than this setup ({target}). Setup will refuse to downgrade it; use the newer setup.";
        return $"Repair: Client {installed} is already installed. Setup will repair it and keep its configuration.{identity}";
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

    /// <summary>Generous upper bound for Install-ClientSuite.ps1 (it waits for service stop/start several times).</summary>
    internal static readonly TimeSpan InstallerTimeout = TimeSpan.FromMinutes(15);

    /// <summary>The installer's endpoint-migration outcome line, if a registered PC was moved to a new server endpoint.</summary>
    internal static string? DescribeEndpointMigration(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var index = raw.IndexOf("ENDPOINT-MIGRATION:", StringComparison.Ordinal);
            if (index < 0) continue;
            var line = raw[index..].Trim();
            return line.StartsWith("ENDPOINT-MIGRATION: OK", StringComparison.Ordinal)
                ? "This PC was moved to the new server endpoint with its existing device identity and approval."
                : "The server endpoint was NOT changed: " + line["ENDPOINT-MIGRATION: FAILED".Length..].Trim(' ', '(', ')', '.') +
                  ". Install the server's verified public certificate (Test HTTPS on step 2) and run setup again.";
        }
        return null;
    }

    internal static readonly string StagingParentDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "SetupStaging");

    internal static readonly string SetupLogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GamingCafe", "SetupLogs");

    internal sealed record ScriptRunResult(bool Succeeded, int ExitCode, string Summary, string? LogPath, string Output);

    /// <summary>
    /// Runs the shared Install-ClientSuite.ps1 exactly as an administrator would from PowerShell, so the wizard and the
    /// script produce the same installation. Both output streams are read concurrently while the script runs. The previous
    /// implementation redirected both but read only standard error, and only after the process exited: once the script's
    /// output filled the pipe buffer, PowerShell blocked on its next write and the wizard waited for an exit that never came.
    /// </summary>
    internal static async Task<ScriptRunResult> RunInstallerScriptAsync(
        string scriptPath, IReadOnlyList<string> scriptArguments, Action<string>? onProgress, TimeSpan timeout,
        string? powershellPath = null, string? logDirectory = null)
    {
        var start = new ProcessStartInfo
        {
            FileName = powershellPath ?? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath })
            start.ArgumentList.Add(argument);
        foreach (var argument in scriptArguments)
            start.ArgumentList.Add(argument);

        var output = new System.Text.StringBuilder();
        var errors = new List<string>();
        var gate = new object();
        void Append(string stream, string? line)
        {
            if (line is null) return;
            lock (gate)
            {
                output.Append('[').Append(stream).Append("] ").AppendLine(line);
                if (stream == "err" && line.Trim().Length > 0) errors.Add(line.Trim());
            }
            if (stream == "out" && IsProgressLine(line)) onProgress?.Invoke(line.Trim());
        }

        using var process = new Process { StartInfo = start, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Append("out", e.Data);
        process.ErrorDataReceived += (_, e) => Append("err", e.Data);
        if (!process.Start())
            return new ScriptRunResult(false, -1, "Could not launch the Windows PowerShell installer process.", null, string.Empty);
        process.StandardInput.Close(); // the script is non-interactive; never wait for console input
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var cancel = new CancellationTokenSource(timeout);
        bool timedOut = false;
        try { await process.WaitForExitAsync(cancel.Token); }
        catch (OperationCanceledException)
        {
            timedOut = true;
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)); } catch (TimeoutException) { }
        }
        // WaitForExitAsync returns after the redirected streams reached end-of-file, so the captured output is complete.

        string text;
        lock (gate) text = output.ToString();
        var exitCode = timedOut ? -1 : process.ExitCode;
        var logPath = WriteSetupLog(logDirectory ?? SetupLogDir, scriptPath, exitCode, timedOut, text);
        if (timedOut)
            return new ScriptRunResult(false, exitCode,
                $"The installer did not finish within {(int)timeout.TotalMinutes} minutes and was stopped. Check the service state before retrying.", logPath, text);
        if (exitCode != 0)
        {
            string reason;
            lock (gate) reason = SummarizeFailure(errors);
            return new ScriptRunResult(false, exitCode,
                string.IsNullOrWhiteSpace(reason)
                    ? $"The installer failed (exit code {exitCode}); the previous installation was restored where possible."
                    : $"Installer failed: {reason}", logPath, text);
        }
        return new ScriptRunResult(true, 0, "Installer completed.", logPath, text);
    }

    private static bool IsProgressLine(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("[OK]", StringComparison.Ordinal) || trimmed.StartsWith("[SKIP]", StringComparison.Ordinal) ||
            trimmed.StartsWith("Installation mode:", StringComparison.Ordinal) ||
            trimmed.StartsWith("Client package version:", StringComparison.Ordinal) ||
            trimmed.StartsWith("Stopping ", StringComparison.Ordinal) || trimmed.StartsWith("WARNING:", StringComparison.Ordinal);
    }

    /// <summary>
    /// The operator-facing reason from Windows PowerShell's error output: the first message line, without the
    /// "At line:..." position, "+ CategoryInfo" decoration or the script path prefix.
    /// </summary>
    internal static string SummarizeFailure(IEnumerable<string> errorLines)
    {
        foreach (var raw in errorLines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('+') || line.StartsWith("At ", StringComparison.Ordinal) ||
                line.StartsWith("~", StringComparison.Ordinal)) continue;
            var separator = line.IndexOf(".ps1 : ", StringComparison.OrdinalIgnoreCase);
            if (separator >= 0) line = line[(separator + ".ps1 : ".Length)..];
            return line.Length > 600 ? line[..600] + "..." : line;
        }
        return string.Empty;
    }

    private static string? WriteSetupLog(string directory, string scriptPath, int exitCode, bool timedOut, string text)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"setup-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            File.WriteAllText(path,
                $"GamingCafe Client setup {ProductVersion}\r\n" +
                $"Started script: {scriptPath}\r\nExit code: {exitCode}{(timedOut ? " (timed out)" : string.Empty)}\r\n\r\n{text}");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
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
        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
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
    /// What every path to "setup complete" must pass, staged or enforced; empty means complete. A stopped service, a missing
    /// component, a lost identity, an unreported state or an unusable credential is a partial installation.
    /// The Lock Screen process is not listed: it needs a signed-in console session, and activation checks it separately.
    /// </summary>
    internal static IReadOnlyList<string> FailedMandatoryChecks(ClientHealthState health)
    {
        var failed = new List<string>();
        if (!health.ServiceRunning) failed.Add($"the {ServiceName} service is not running");
        if (!health.AgentBinaryOk) failed.Add("the Client Agent is not installed");
        if (!health.LockScreenBinaryOk) failed.Add("the Lock Screen is not installed");
        if (!health.IdentityPreserved) failed.Add("the existing device identity (identity.bin) is missing");
        if (health.Protection is not { } protection) failed.Add("the installed Agent did not report its protection state");
        else
        {
            if (!protection.CredentialReadable) failed.Add("no readable maintenance (recovery) password is provisioned");
            if (protection is { Enforced: true, Healthy: false }) failed.Add($"kiosk protection needs recovery ({protection.Reason})");
        }
        return failed;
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

    // Uninstall is performed only by Scripts\Uninstall-ClientSuite.ps1 (session guard, data preserved by default, ledger
    // handled consistently). The former unused UninstallService helper here could delete the shared data folder and
    // swallowed every error, so it was removed.
}
