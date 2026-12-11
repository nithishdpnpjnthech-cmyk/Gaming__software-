using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Shared.Security;

namespace GamingCafe.LockScreen.Services;

public sealed record RecoveryConfigSnapshot(
    string ServerHost,
    int ServerPort,
    bool UseHttps,
    string? DisplayName,
    Guid? BackendDeviceId,
    string ConfigPath,
    bool ConfigExists,
    bool ConfigReadable);

public sealed record ConnectionTestResult(
    bool Succeeded,
    string Summary,
    int? StatusCode,
    string? CertificateSubject,
    string? CertificateThumbprint,
    DateTimeOffset? CertificateExpiresUtc,
    long LatencyMs);

public sealed record PublicCertificateInspection(
    bool IsValid,
    string ErrorMessage,
    string? Subject,
    string? Thumbprint,
    DateTime? NotAfterUtc);

public sealed record GameCandidateEntry(
    string Title,
    string ExecutablePath,
    string WorkingDirectory,
    bool AlreadyRegistered);

public sealed record EnrollmentResetResult(
    bool Succeeded,
    string Message,
    string? BackupDirectory);

public sealed class RecoveryCenterService
{
    private static readonly string DefaultDataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");

    private static readonly string[] IgnoredExecutableMarkers =
    [
        "unins", "setup", "install", "redist", "vcredist", "dxsetup",
        "crash", "report", "updater", "update", "launcherhelper",
        "ue4prereq", "ueprereq", "easyanticheat", "battleye", "gamingcafe."
    ];

    private static readonly string[] ExcludedBundleExtensions =
    [
        ".pfx", ".p12", ".key", ".pem", ".kdbx", ".pvk"
    ];

    private static readonly string[] ExcludedBundleFileNames =
    [
        "identity.bin", "command-journal.bin", "session-ordering.bin", "session-recovery.bin"
    ];

    private readonly string _dataDirectory;

    public RecoveryCenterService(string? dataDirectory = null)
    {
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory) ? DefaultDataDirectory : dataDirectory;
    }

    public string DataDirectory => _dataDirectory;
    public string ConfigPath => Path.Combine(_dataDirectory, "agent_config.json");

    public static bool IsElevatedAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public RecoveryConfigSnapshot LoadConfigSummary()
    {
        if (!File.Exists(ConfigPath))
            return new RecoveryConfigSnapshot("127.0.0.1", 5022, true, null, null, ConfigPath, false, false);

        try
        {
            var raw = File.ReadAllText(ConfigPath);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string host = root.TryGetProperty("ServerHost", out var h) && h.ValueKind == JsonValueKind.String
                ? h.GetString() ?? "127.0.0.1"
                : "127.0.0.1";
            int port = root.TryGetProperty("ServerPort", out var p) && p.TryGetInt32(out var pv) ? pv : 5022;
            bool https = !root.TryGetProperty("UseHttps", out var u) || u.ValueKind == JsonValueKind.True;
            string? display = root.TryGetProperty("DisplayName", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString() : null;
            Guid? deviceId = root.TryGetProperty("BackendDeviceId", out var idProp) && idProp.ValueKind == JsonValueKind.String &&
                Guid.TryParse(idProp.GetString(), out var parsedId)
                ? parsedId : null;
            return new RecoveryConfigSnapshot(host, port, https, display, deviceId, ConfigPath, true, true);
        }
        catch
        {
            return new RecoveryConfigSnapshot("127.0.0.1", 5022, true, null, null, ConfigPath, true, false);
        }
    }

    public (bool Succeeded, string Message) UpdateServerEndpoint(string host, int port)
    {
        var trimmedHost = (host ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedHost) || Uri.CheckHostName(trimmedHost) == UriHostNameType.Unknown)
            return (false, "Enter a valid server IP address or DNS hostname.");
        if (port is < 1 or > 65535)
            return (false, "Server port must be between 1 and 65535.");

        try
        {
            Directory.CreateDirectory(_dataDirectory);
            JsonObject obj;
            if (File.Exists(ConfigPath))
            {
                obj = JsonNode.Parse(File.ReadAllText(ConfigPath)) as JsonObject
                    ?? throw new InvalidDataException("Agent configuration JSON root must be an object.");
            }
            else
            {
                obj = new JsonObject();
            }

            obj["ServerHost"] = trimmedHost;
            obj["ServerPort"] = port;
            obj["UseHttps"] = true;

            var json = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            AtomicConfigurationWriter.Write(ConfigPath, json);
            return (true, $"Saved HTTPS endpoint https://{trimmedHost}:{port} cleanly without modifying device identity.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Saving Server configuration requires elevated Windows Administrator permissions.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            return (false, $"Could not update server configuration: {ex.Message}");
        }
    }

    public async Task<(bool Succeeded, string Message)> UpdateServerEndpointVerifiedAsync(
        string host, int port, Func<string, int, Task<ConnectionTestResult>>? testConnection = null)
    {
        var result = await (testConnection is null ? TestServerConnectionAsync(host, port) : testConnection(host, port));
        if (!result.Succeeded) return (false, "Endpoint was not changed. " + result.Summary);
        return UpdateServerEndpoint(host, port);
    }

    public static async Task<ConnectionTestResult> TestServerConnectionAsync(
        string host,
        int port,
        Func<HttpClientHandler, HttpMessageInvoker>? invokerFactory = null,
        CancellationToken ct = default)
    {
        var trimmedHost = (host ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedHost) || Uri.CheckHostName(trimmedHost) == UriHostNameType.Unknown || port is < 1 or > 65535)
            return new ConnectionTestResult(false, "Invalid server host or port.", null, null, null, null, 0);

        string? subject = null;
        string? thumbprint = null;
        DateTimeOffset? expiresUtc = null;
        SslPolicyErrors policyErrors = SslPolicyErrors.None;

        using var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
            {
                policyErrors = errors;
                if (cert is not null)
                {
                    subject = cert.Subject;
                    thumbprint = cert.GetCertHashString();
                    if (DateTimeOffset.TryParse(cert.GetExpirationDateString(), out var exp))
                        expiresUtc = exp.ToUniversalTime();
                }
                return errors == SslPolicyErrors.None;
            }
        };

        using var client = invokerFactory != null
            ? invokerFactory(handler)
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(6) };

        var sw = Stopwatch.StartNew();
        try
        {
            var uri = new UriBuilder(Uri.UriSchemeHttps, trimmedHost, port, "/api/health/ready").Uri;
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await client.SendAsync(req, ct);
            sw.Stop();
            bool ok = response.IsSuccessStatusCode;
            return new ConnectionTestResult(
                ok,
                ok ? $"Connected cleanly over trusted TLS ({(int)response.StatusCode})." : $"Server responded with HTTP {(int)response.StatusCode}.",
                (int)response.StatusCode,
                subject,
                thumbprint,
                expiresUtc,
                sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            string reason = policyErrors != SslPolicyErrors.None
                ? $"TLS certificate validation failed ({policyErrors}). Import the server's public trust certificate or verify the server hostname matches its SAN."
                : $"Could not reach https://{trimmedHost}:{port} ({ex.GetType().Name}). Verify the server is running and port {port} is open.";
            return new ConnectionTestResult(false, reason, null, subject, thumbprint, expiresUtc, sw.ElapsedMilliseconds);
        }
    }

    public static PublicCertificateInspection ValidatePublicCertificateFile(string cerPath)
    {
        if (string.IsNullOrWhiteSpace(cerPath) || !File.Exists(cerPath))
            return new(false, "Select an existing public .cer certificate file.", null, null, null);

        var ext = Path.GetExtension(cerPath);
        if (string.Equals(ext, ".pfx", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".p12", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".key", StringComparison.OrdinalIgnoreCase))
            return new(false, "Private key files (.pfx/.p12/.key) are strictly forbidden on gaming stations. Import only the public .cer certificate.", null, null, null);

        try
        {
            using var cert = X509CertificateLoader.LoadCertificateFromFile(cerPath);
            if (cert.HasPrivateKey)
                return new(false, "Certificate contains a private key and was rejected.", null, null, null);
            return new(true, "Verified public X.509 certificate.", cert.Subject, cert.Thumbprint, cert.NotAfter.ToUniversalTime());
        }
        catch (Exception)
        {
            return new(false, "The selected file is not a valid public X.509 .cer certificate.", null, null, null);
        }
    }

    public static (bool Succeeded, string Message) InstallPublicTrustCertificate(string cerPath, string? expectedSha256 = null, bool administratorAuthorized = false)
    {
        try
        {
            if (!string.Equals(Path.GetExtension(cerPath), ".cer", StringComparison.OrdinalIgnoreCase))
                return (false, "Select a public .cer certificate, not a private key container.");
            var encoded = File.ReadAllBytes(cerPath);
            if (X509Certificate2.GetCertContentType(encoded) != X509ContentType.Cert)
                return (false, "Only a single public X.509 certificate may be imported.");
            using var cert = X509CertificateLoader.LoadCertificate(encoded);
            var validation = PublicCertificateTrust.Validate(cert, expectedSha256, administratorAuthorized);
            if (!validation.Succeeded) return (false, validation.Message);
            if (!IsElevatedAdministrator())
                return (false, "Installing trusted root certificates into LocalMachine\\Root requires an elevated Windows Administrator.");
            using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            if (store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, validOnly: false).Count > 0)
                return (true, $"Approved public trust certificate (SHA-256 {validation.Thumbprint}) is already installed.");
            store.Add(cert);
            return (true, $"Installed public trust certificate (SHA-256 {validation.Thumbprint}) into LocalMachine\\Root.");
        }
        catch (Exception ex)
        {
            return (false, $"Failed to install public trust certificate: {ex.Message}");
        }
    }

    public static IReadOnlyList<GameCandidateEntry> ScanForGameExecutables(
        IEnumerable<string> rootDirectories,
        IReadOnlySet<string>? existingPaths = null,
        int maxDepth = 3)
    {
        var results = new List<GameCandidateEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawRoot in rootDirectories.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            string fullRoot;
            try { fullRoot = Path.GetFullPath(rawRoot); }
            catch { continue; }
            if (!Directory.Exists(fullRoot)) continue;

            ScanDirectory(fullRoot, 0, maxDepth, seenPaths, existingPaths, results);
        }

        return results.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void ScanDirectory(
        string directory,
        int depth,
        int maxDepth,
        HashSet<string> seenPaths,
        IReadOnlySet<string>? existingPaths,
        List<GameCandidateEntry> results)
    {
        if (depth > maxDepth) return;

        try
        {
            foreach (var exe in Directory.EnumerateFiles(directory, "*.exe", SearchOption.TopDirectoryOnly))
            {
                var fullExe = Path.GetFullPath(exe);
                if (!seenPaths.Add(fullExe)) continue;

                var stem = Path.GetFileNameWithoutExtension(fullExe);
                if (string.IsNullOrWhiteSpace(stem) ||
                    IgnoredExecutableMarkers.Any(m => stem.Contains(m, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var dir = Path.GetDirectoryName(fullExe) ?? directory;
                var dirName = Path.GetFileName(dir);
                var title = string.IsNullOrWhiteSpace(dirName) || dirName.Equals("Binaries", StringComparison.OrdinalIgnoreCase)
                    ? stem : dirName;

                bool registered = existingPaths != null && existingPaths.Contains(fullExe);
                results.Add(new GameCandidateEntry(title, fullExe, dir, registered));
                if (results.Count >= 120) return;
            }

            if (depth < maxDepth)
            {
                foreach (var sub in Directory.EnumerateDirectories(directory))
                {
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) != 0)
                        continue;
                    ScanDirectory(sub, depth + 1, maxDepth, seenPaths, existingPaths, results);
                    if (results.Count >= 120) return;
                }
            }
        }
        catch
        {
            // Skip inaccessible subdirectories cleanly.
        }
    }

    public EnrollmentResetResult BackupAndResetEnrollment()
    {
        var identityPath = Path.Combine(_dataDirectory, "identity.bin");
        if (!Directory.Exists(_dataDirectory) || (File.GetAttributes(_dataDirectory) & FileAttributes.ReparsePoint) != 0)
            return new(false, "Protected GamingCafe data directory is unavailable or invalid.", null);

        var backupDir = Path.Combine(_dataDirectory, "reenrollment-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
        try
        {
            Directory.CreateDirectory(backupDir);
            foreach (var sourcePath in new[] { ConfigPath, identityPath })
            {
                if (!File.Exists(sourcePath)) continue;
                var dest = Path.Combine(backupDir, Path.GetFileName(sourcePath));
                var bytes = File.ReadAllBytes(sourcePath);
                File.WriteAllBytes(dest, bytes);
                var expectedHash = Convert.ToHexString(SHA256.HashData(bytes));
                var actualHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(dest)));
                if (!string.Equals(expectedHash, actualHash, StringComparison.Ordinal))
                    return new(false, "Backup integrity check failed; enrollment was not modified.", backupDir);
            }

            if (File.Exists(ConfigPath))
            {
                var obj = JsonNode.Parse(File.ReadAllText(ConfigPath)) as JsonObject
                    ?? throw new InvalidDataException("Invalid agent configuration format.");
                obj["BackendDeviceId"] = null;
                AtomicConfigurationWriter.Write(ConfigPath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }

            if (File.Exists(identityPath))
                File.Delete(identityPath);

            return new(true, "Verified backup created and local identity cleared cleanly. Restart Agent service to register replacement identity.", backupDir);
        }
        catch (UnauthorizedAccessException)
        {
            return new(false, "Re-enrollment reset requires elevated Windows Administrator permissions.", backupDir);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            return new(false, $"Re-enrollment reset failed: {ex.Message}", backupDir);
        }
    }

    public (bool Succeeded, string Message) ClearFailedUpdateState()
    {
        var updateMarker = Path.Combine(_dataDirectory, "update-state.json");
        var stagingDir = Path.Combine(_dataDirectory, "updates", "pending");
        try
        {
            if (File.Exists(updateMarker)) File.Delete(updateMarker);
            if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true);
            return (true, "Cleared staged client update artifacts.");
        }
        catch (Exception ex)
        {
            return (false, $"Could not clear update artifacts: {ex.Message}");
        }
    }

    public (bool Succeeded, string Message) ExportDiagnosticBundle(string destinationZipPath)
    {
        if (string.IsNullOrWhiteSpace(destinationZipPath))
            return (false, "Destination zip path is required.");

        var tempDir = Path.Combine(Path.GetTempPath(), "gcms-diag-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var cfg = LoadConfigSummary();
            var summary = new
            {
                exportedAtUtc = DateTimeOffset.UtcNow,
                machineName = Environment.MachineName,
                osVersion = Environment.OSVersion.VersionString,
                config = new
                {
                    cfg.ServerHost,
                    cfg.ServerPort,
                    cfg.UseHttps,
                    cfg.DisplayName,
                    cfg.BackendDeviceId,
                    cfg.ConfigExists,
                    cfg.ConfigReadable
                },
                serviceStatus = QueryAgentServiceStatus(),
                sanitizedNotice = "Private keys, device identity blobs, tokens, and maintenance credentials are intentionally excluded."
            };
            File.WriteAllText(
                Path.Combine(tempDir, "diagnostics-summary.json"),
                JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }),
                new UTF8Encoding(false));

            var logsDir = Path.Combine(_dataDirectory, "logs");
            if (Directory.Exists(logsDir))
            {
                foreach (var file in Directory.EnumerateFiles(logsDir, "*.log", SearchOption.TopDirectoryOnly).Take(5))
                {
                    var name = Path.GetFileName(file);
                    if (IsSecretArtifact(name)) continue;
                    var tailLines = File.ReadLines(file).TakeLast(200).Select(RedactSensitiveLine);
                    File.WriteAllLines(Path.Combine(tempDir, name), tailLines, new UTF8Encoding(false));
                }
            }

            var outDir = Path.GetDirectoryName(Path.GetFullPath(destinationZipPath));
            if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);
            if (File.Exists(destinationZipPath)) File.Delete(destinationZipPath);
            ZipFile.CreateFromDirectory(tempDir, destinationZipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            return (true, $"Exported sanitized diagnostic bundle to {destinationZipPath}");
        }
        catch (Exception ex)
        {
            return (false, $"Diagnostic export failed: {ex.Message}");
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    internal static bool IsSecretArtifact(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return ExcludedBundleFileNames.Any(n => string.Equals(n, fileName, StringComparison.OrdinalIgnoreCase)) ||
               ExcludedBundleExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }

    private static string RedactSensitiveLine(string line)
    {
        if (line.Contains("Bearer ", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("password", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("signature", StringComparison.OrdinalIgnoreCase))
            return "[REDACTED SENSITIVE LINE]";
        return line;
    }

    public static string QueryAgentServiceStatus()
    {
        try
        {
            using var sc = Process.Start(new ProcessStartInfo
            {
                FileName = "sc.exe",
                Arguments = "query GamingCafeClientAgent",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (sc == null) return "Unknown";
            var output = sc.StandardOutput.ReadToEnd();
            sc.WaitForExit(3000);
            return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ? "RUNNING"
                : output.Contains("STOPPED", StringComparison.OrdinalIgnoreCase) ? "STOPPED"
                : "NOT_INSTALLED";
        }
        catch
        {
            return "Unavailable";
        }
    }
}
