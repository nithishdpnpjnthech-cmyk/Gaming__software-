using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GamingCafe.Api.Services;

/// <summary>One Client Setup package the server will offer to gaming PCs.</summary>
public sealed record ClientUpdatePackage(
    string Version,
    string FileName,
    string Sha256,
    long SizeBytes,
    bool Signed,
    string? SignerSha256,
    string? SignerSubject,
    bool ApprovedSigner,
    DateTime UploadedAtUtc,
    string? UploadedBy)
{
    /// <summary>A gaming PC installs only packages that are signed by a publisher it was told to trust.</summary>
    public bool Eligible => Signed && ApprovedSigner;

    public string? Blocker =>
        !Signed ? "The package is not code-signed, so gaming PCs will refuse it."
        : !ApprovedSigner ? "It is signed by a publisher that is not in this server's approved signer list (ClientUpdates:ApprovedSignerSha256)."
        : null;
}

public interface IClientUpdateCatalog
{
    long MaximumPackageBytes { get; }
    Task<IReadOnlyList<ClientUpdatePackage>> ListAsync(CancellationToken ct);
    Task<ClientUpdatePackage?> GetAsync(string version, CancellationToken ct);
    /// <summary>Stores an uploaded Client Setup. Throws <see cref="ArgumentException"/> for anything that is not a valid package.</summary>
    Task<ClientUpdatePackage> SaveAsync(Stream content, string? uploadedBy, CancellationToken ct);
    Task<bool> DeleteAsync(string version, CancellationToken ct);
    /// <summary>Full path of a stored package's file, or null.</summary>
    string? FilePathOf(string version);
    /// <summary>The https address gaming PCs download a package from. Throws when the server's own address is unknown.</summary>
    string DownloadUrl(string version);
}

/// <summary>
/// Stores Client Setup packages outside the application folder (ProgramData\GamingCafe\ClientUpdates by default) with
/// a record of each one's SHA-256, version and code-signing publisher. The server never trusts a request to name the
/// package, version or hash: they are read from the stored file.
/// </summary>
public sealed partial class ClientUpdateCatalog(IConfiguration configuration, ILogger<ClientUpdateCatalog> logger) : IClientUpdateCatalog
{
    // The gaming PC refuses anything larger (ClientUpdateCoordinator.MaxPackageBytes).
    public long MaximumPackageBytes => 256L * 1024 * 1024;
    private const string PackageFile = "GamingCafe.ClientSetup.exe";
    private const string RecordFile = "package.json";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [GeneratedRegex(@"^\d{1,5}\.\d{1,5}\.\d{1,5}\.\d{1,5}$")]
    private static partial Regex VersionPattern();

    internal string Root => configuration["ClientUpdates:Directory"] is { Length: > 0 } configured
        ? Path.GetFullPath(configured)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe", "ClientUpdates");

    internal IReadOnlyList<string> ApprovedSigners =>
        (configuration.GetSection("ClientUpdates:ApprovedSignerSha256").Get<string[]>() ?? [])
            .Select(NormalizeHash).Where(h => h is not null).Select(h => h!).ToArray();

    public static bool IsValidVersion(string? version) => version is not null && VersionPattern().IsMatch(version);

    public async Task<IReadOnlyList<ClientUpdatePackage>> ListAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Root)) return [];
        var result = new List<ClientUpdatePackage>();
        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            var version = Path.GetFileName(directory);
            if (!IsValidVersion(version)) continue;
            if (await GetAsync(version, ct) is { } package) result.Add(package);
        }
        return result.OrderByDescending(p => Version.Parse(p.Version)).ToList();
    }

    public async Task<ClientUpdatePackage?> GetAsync(string version, CancellationToken ct)
    {
        if (!IsValidVersion(version)) return null;
        var directory = Path.Combine(Root, version);
        var record = Path.Combine(directory, RecordFile);
        var file = Path.Combine(directory, PackageFile);
        if (!File.Exists(record) || !File.Exists(file)) return null;
        try
        {
            await using var stream = File.OpenRead(record);
            var stored = await JsonSerializer.DeserializeAsync<StoredRecord>(stream, Json, ct);
            if (stored is null || stored.Version != version) return null;
            // Approval is judged against today's list, not the list at upload time.
            var approved = stored.Signed && stored.SignerSha256 is { } signer && ApprovedSigners.Contains(signer, StringComparer.Ordinal);
            return new ClientUpdatePackage(stored.Version, PackageFile, stored.Sha256, new FileInfo(file).Length, stored.Signed,
                stored.SignerSha256, stored.SignerSubject, approved, stored.UploadedAtUtc, stored.UploadedBy);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Update package record for {Version} could not be read.", version);
            return null;
        }
    }

    public string? FilePathOf(string version) => IsValidVersion(version) && File.Exists(Path.Combine(Root, version, PackageFile))
        ? Path.Combine(Root, version, PackageFile) : null;

    public async Task<ClientUpdatePackage> SaveAsync(Stream content, string? uploadedBy, CancellationToken ct)
    {
        var incoming = Path.Combine(Root, "incoming");
        Directory.CreateDirectory(incoming);
        var temporary = Path.Combine(incoming, Guid.NewGuid().ToString("N") + ".tmp");
        string sha256;
        try
        {
            using (var hash = SHA256.Create())
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.None))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > MaximumPackageBytes)
                        throw new ArgumentException($"The package is larger than the {MaximumPackageBytes / (1024 * 1024)} MB a gaming PC accepts.");
                    hash.TransformBlock(buffer, 0, read, null, 0);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                hash.TransformFinalBlock([], 0, 0);
                sha256 = Convert.ToHexString(hash.Hash!);
                if (total == 0) throw new ArgumentException("The uploaded file is empty.");
            }

            if (!LooksLikeWindowsProgram(temporary))
                throw new ArgumentException("The file is not a Windows program (GamingCafe.ClientSetup.exe).");
            var version = ReadVersion(temporary)
                ?? throw new ArgumentException("The file has no four-part version number (for example 1.0.2.14), so it cannot be a Client Setup package.");
            var (signed, signerSha256, signerSubject) = ReadSigner(temporary);

            await Gate.WaitAsync(ct);
            try
            {
                var directory = Path.Combine(Root, version);
                if (Directory.Exists(directory) && File.Exists(Path.Combine(directory, RecordFile)))
                    throw new InvalidOperationException($"Version {version} is already on the server. Build a new version number instead of replacing a released one.");
                Directory.CreateDirectory(directory);
                File.Move(temporary, Path.Combine(directory, PackageFile), overwrite: false);
                var stored = new StoredRecord(version, sha256, signed, signerSha256, signerSubject, DateTime.UtcNow, uploadedBy);
                await File.WriteAllTextAsync(Path.Combine(directory, RecordFile), JsonSerializer.Serialize(stored, Json), ct);
            }
            finally { Gate.Release(); }

            return (await GetAsync(version, ct))!;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { }
        }
    }

    public async Task<bool> DeleteAsync(string version, CancellationToken ct)
    {
        if (!IsValidVersion(version)) return false;
        await Gate.WaitAsync(ct);
        try
        {
            var directory = Path.Combine(Root, version);
            if (!Directory.Exists(directory)) return false;
            Directory.Delete(directory, recursive: true);
            return true;
        }
        finally { Gate.Release(); }
    }

    public string DownloadUrl(string version)
    {
        var baseUrl = configuration["ClientUpdates:PublicBaseUrl"];
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            var host = configuration["LanTls:Host"];
            var port = configuration["LanTls:Port"];
            if (!string.IsNullOrWhiteSpace(host)) baseUrl = $"https://{host}{(string.IsNullOrWhiteSpace(port) ? "" : ":" + port)}";
        }
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException(
                "The server's public https address is not configured, so gaming PCs cannot be told where to download from. " +
                "Set GCMS_SERVER_HOST (LAN mode) or ClientUpdates:PublicBaseUrl.");
        if (uri.IsLoopback)
            throw new InvalidOperationException("The server's address is localhost; gaming PCs cannot download from it. Use the LAN address (GCMS_SERVER_HOST).");
        return new Uri(uri, $"/api/client-updates/packages/{version}/download").ToString();
    }

    private static string? NormalizeHash(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Replace(" ", "").Replace(":", "");
        return text.Length == 64 && text.All(Uri.IsHexDigit) ? text.ToUpperInvariant() : null;
    }

    private static bool LooksLikeWindowsProgram(string path)
    {
        using var stream = File.OpenRead(path);
        return stream.Length > 1024 && stream.ReadByte() == 'M' && stream.ReadByte() == 'Z';
    }

    private static string? ReadVersion(string path)
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        var version = $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
        return IsValidVersion(version) && version != "0.0.0.0" ? version : null;
    }

    /// <summary>The publisher named in the file's signature. The gaming PC does the real verification; this only records who signed it.</summary>
    private static (bool Signed, string? Sha256, string? Subject) ReadSigner(string path)
    {
        try
        {
            // CreateFromSignedFile is the only framework call that reads the publisher from an Authenticode signature; the
            // X509CertificateLoader that SYSLIB0057 recommends loads certificate files, not signed programs.
#pragma warning disable SYSLIB0057
            using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return (true, signer.GetCertHashString(HashAlgorithmName.SHA256), signer.Subject);
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
        {
            return (false, null, null);
        }
    }

    private sealed record StoredRecord(string Version, string Sha256, bool Signed, string? SignerSha256, string? SignerSubject,
        DateTime UploadedAtUtc, string? UploadedBy);
}
