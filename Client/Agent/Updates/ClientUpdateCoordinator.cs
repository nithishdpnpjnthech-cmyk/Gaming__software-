using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Updates;

public interface IClientUpdateLauncher
{
    Task<(bool Succeeded, string Message)> ExecuteVerifiedInstallerAsync(string installerPath, string version, CancellationToken ct);
}

public sealed class ClientUpdateCoordinator
{
    private const long MaxPackageBytes = 256L * 1024 * 1024;
    private readonly ILockScreenIpcServer _ipcServer;
    private readonly SignedUpdateVerifier _verifier;
    private readonly Func<HttpMessageInvoker> _httpFactory;
    private readonly IClientUpdateLauncher? _launcher;
    private readonly ILogger<ClientUpdateCoordinator> _logger;
    private readonly string _dataDirectory;

    public ClientUpdateCoordinator(
        ILockScreenIpcServer ipcServer,
        ILogger<ClientUpdateCoordinator> logger,
        SignedUpdateVerifier? verifier = null,
        Func<HttpMessageInvoker>? httpFactory = null,
        IClientUpdateLauncher? launcher = null,
        string? dataDirectory = null)
    {
        _ipcServer = ipcServer;
        _logger = logger;
        _verifier = verifier ?? new SignedUpdateVerifier();
        _httpFactory = httpFactory ?? (() => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(3) });
        _launcher = launcher;
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe")
            : dataDirectory;
    }

    public async Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> CoordinateUpdateAsync(
        string version,
        string packageUrl,
        string sha256,
        DeviceCommandDto command,
        CancellationToken ct)
    {
        if (_ipcServer.HasActiveCustomerSession)
            return (false, "FAILED", "Client update blocked because a paid customer session is active on this PC.", null);

        var stagingDir = Path.Combine(_dataDirectory, "updates", "pending");
        Directory.CreateDirectory(stagingDir);
        var stagedPath = Path.Combine(stagingDir, $"GCMS-Client-Setup-{SanitizeVersion(version)}.exe");
        var stateFile = Path.Combine(_dataDirectory, "update-state.json");

        try
        {
            await _ipcServer.BroadcastMessageAsync("UPDATE_STATUS", new { isUpdating = true, version });
            File.WriteAllText(stateFile, JsonSerializer.Serialize(new { version, sha256, startedAtUtc = DateTime.UtcNow }));

            using (var http = _httpFactory())
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, packageUrl);
                using var resp = await http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode)
                    return (false, "FAILED", $"Update download returned HTTP {(int)resp.StatusCode}.", null);

                if (resp.Content.Headers.ContentLength is long len && len > MaxPackageBytes)
                    return (false, "FAILED", "Update package exceeds maximum permitted size.", null);

                await using (var fs = new FileStream(stagedPath, FileMode.Create, FileAccess.Write, FileShare.None))
                await using (var source = await resp.Content.ReadAsStreamAsync(ct))
                {
                    await CopyWithLimitAsync(source, fs, MaxPackageBytes, ct);
                }
            }

            var (valid, verifyMsg) = _verifier.VerifyDownloadedPackage(stagedPath, sha256, requireSignature: true);
            if (!valid)
            {
                TryDelete(stagedPath);
                _logger.LogWarning("Rejected client update v{Version}: {Reason}", version, verifyMsg);
                return (false, "FAILED", verifyMsg, null);
            }

            if (_launcher == null)
            {
                var payload = JsonSerializer.Serialize(new { version, sha256, stagedPath, verified = true });
                return (true, "SUCCEEDED", $"Verified signed client update package v{version} ready for installation.", payload);
            }

            var (execOk, execMessage) = await _launcher.ExecuteVerifiedInstallerAsync(stagedPath, version, ct);
            if (!execOk)
            {
                TryDelete(stagedPath);
                return (false, "FAILED", execMessage, null);
            }

            var resultJson = JsonSerializer.Serialize(new { version, sha256, verified = true, appliedAtUtc = DateTime.UtcNow });
            return (true, "SUCCEEDED", execMessage, resultJson);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            TryDelete(stagedPath);
            _logger.LogWarning(ex, "Client update coordination failed for v{Version}.", version);
            return (false, "FAILED", $"Client update failed: {ex.Message}", null);
        }
        finally
        {
            TryDelete(stateFile);
            await _ipcServer.BroadcastMessageAsync("UPDATE_STATUS", new { isUpdating = false, version });
        }
    }

    private static async Task CopyWithLimitAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("Update download exceeded maximum size.");
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    private static string SanitizeVersion(string version)
    {
        var chars = version.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '.' && chars[i] != '-')
                chars[i] = '_';
        }
        return new string(chars);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
