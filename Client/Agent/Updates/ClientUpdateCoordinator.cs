using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Updates;

public interface IClientUpdateLauncher
{
    /// <summary>
    /// Starts the verified installer and waits for it. Installing replaces this Agent, so on a successful install this
    /// does not return: the host is stopped (the token is cancelled) and the new Agent reports the outcome.
    /// </summary>
    Task<(bool Succeeded, string Message)> ExecuteVerifiedInstallerAsync(string installerPath, string version, CancellationToken ct);
}

/// <summary>Seams for the facts a test cannot get from a real PC. Production uses the defaults.</summary>
public sealed class ClientUpdateOptions
{
    public Func<string> CurrentVersion { get; init; } = () => AgentWorkerService.AgentVersion;
    public Func<string, string?> FileVersionReader { get; init; } = path =>
    {
        var info = FileVersionInfo.GetVersionInfo(path);
        return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}.{info.FilePrivatePart}";
    };
    public Func<string, long> FreeSpaceBytes { get; init; } = directory =>
        new DriveInfo(Path.GetPathRoot(Path.GetFullPath(directory))!).AvailableFreeSpace;
    /// <summary>How long to wait for the installer to replace this Agent after it reports it finished.</summary>
    public TimeSpan ReplacementWait { get; init; } = TimeSpan.FromMinutes(5);
    public Func<bool> InstallerStillRunning { get; init; } = () =>
        Process.GetProcesses().Any(p => p.ProcessName.StartsWith("GCMS-Client-Setup", StringComparison.OrdinalIgnoreCase));
    public TimeSpan LockScreenWait { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan ConnectionWait { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan InstallerWait { get; init; } = TimeSpan.FromMinutes(10);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);
}

public sealed class ClientUpdateCoordinator
{
    private const long MaxPackageBytes = 256L * 1024 * 1024;
    // Staged package + extracted payload + snapshot of the old files.
    private const long MinimumFreeBytes = 1L * 1024 * 1024 * 1024;
    private readonly ILockScreenIpcServer _ipcServer;
    private readonly SignedUpdateVerifier _verifier;
    private readonly Func<HttpMessageInvoker> _httpFactory;
    private readonly IClientUpdateLauncher? _launcher;
    private readonly ILogger<ClientUpdateCoordinator> _logger;
    private readonly string _dataDirectory;
    private readonly ClientUpdateStateStore _state;
    private readonly IUpdateProgress? _progress;
    private readonly IDeviceAuthenticationService? _authentication;
    private readonly IHostApplicationLifetime? _lifetime;
    private readonly ClientUpdateOptions _options;

    public ClientUpdateCoordinator(
        ILockScreenIpcServer ipcServer,
        ILogger<ClientUpdateCoordinator> logger,
        SignedUpdateVerifier? verifier = null,
        Func<HttpMessageInvoker>? httpFactory = null,
        IClientUpdateLauncher? launcher = null,
        string? dataDirectory = null,
        ClientUpdateStateStore? stateStore = null,
        IUpdateProgress? progress = null,
        IDeviceAuthenticationService? authentication = null,
        IHostApplicationLifetime? lifetime = null,
        ClientUpdateOptions? options = null)
    {
        _ipcServer = ipcServer;
        _logger = logger;
        _verifier = verifier ?? new SignedUpdateVerifier();
        _httpFactory = httpFactory ?? (() => new HttpClient(Communication.LanConnector.CreateHandler()) { Timeout = TimeSpan.FromMinutes(5) });
        _launcher = launcher;
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe")
            : dataDirectory;
        _state = stateStore ?? new ClientUpdateStateStore(_dataDirectory);
        _progress = progress;
        _authentication = authentication;
        _lifetime = lifetime;
        _options = options ?? new ClientUpdateOptions();
    }

    internal static string ResultPathFor(string dataDirectory) => Path.Combine(dataDirectory, "updates", "install-result.json");

    private static (bool Succeeded, string Status, string? Message, string? ResultPayload) Fail(string message) => (false, "FAILED", message, null);

    public async Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> CoordinateUpdateAsync(
        string version,
        string packageUrl,
        string sha256,
        DeviceCommandDto command,
        CancellationToken ct)
    {
        Task Report(string phase, string? detail = null) => _progress?.ReportAsync(command.CommandId, phase, detail, CancellationToken.None) ?? Task.CompletedTask;

        if (_ipcServer.HasActiveCustomerSession)
            return Fail("Client update blocked because a paid customer session is active on this PC.");
        if (!Version.TryParse(version, out var target))
            return Fail("The update names an invalid version.");
        var current = _options.CurrentVersion();
        if (Version.TryParse(current, out var running) && target <= running)
            return Fail(target == running
                ? $"This PC already runs {running}."
                : $"This PC runs {running}, which is newer than {target}. Downgrades are not installed remotely.");
        if (_state.Load() is { } other && other.CommandId != command.CommandId && DateTime.UtcNow - other.StartedAtUtc < TimeSpan.FromMinutes(30))
            return Fail("Another client update is already in progress on this PC.");

        var stagingDir = Path.Combine(_dataDirectory, "updates", "pending");
        Directory.CreateDirectory(stagingDir);
        var stagedPath = Path.Combine(stagingDir, $"GCMS-Client-Setup-{SanitizeVersion(version)}.exe");
        var handedOff = false;

        try
        {
            if (_options.FreeSpaceBytes(_dataDirectory) < MinimumFreeBytes)
                return Fail($"Not enough free disk space for an update (at least {MinimumFreeBytes / (1024 * 1024)} MB is needed).");
            await _ipcServer.BroadcastMessageAsync("UPDATE_STATUS", new { isUpdating = true, version });
            await Report(UpdatePhases.EligibilityVerified, $"No customer session; this PC runs {current}; target {version}; disk space available.");

            await Report(UpdatePhases.Downloading, "Downloading from the server over HTTPS.");
            using (var http = _httpFactory())
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, packageUrl);
                if (_authentication?.CurrentToken is { Length: > 0 } token)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await http.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                    return Fail($"Update download returned HTTP {(int)response.StatusCode}.");
                if (response.Content.Headers.ContentLength is long length && length > MaxPackageBytes)
                    return Fail("Update package exceeds maximum permitted size.");

                await using (var file = new FileStream(stagedPath, FileMode.Create, FileAccess.Write, FileShare.None))
                await using (var source = await response.Content.ReadAsStreamAsync(ct))
                    await CopyWithLimitAsync(source, file, MaxPackageBytes, ct);
            }
            await Report(UpdatePhases.DownloadCompleted, $"{new FileInfo(stagedPath).Length / 1024 / 1024} MB received.");

            var (valid, verifyMessage) = _verifier.VerifyDownloadedPackage(stagedPath, sha256, requireSignature: true);
            if (!valid)
            {
                TryDelete(stagedPath);
                _logger.LogWarning("Rejected client update v{Version}: {Reason}", version, verifyMessage);
                return Fail(verifyMessage);
            }
            var packageVersion = _options.FileVersionReader(stagedPath);
            if (!Version.TryParse(packageVersion, out var inside) || inside != target)
            {
                TryDelete(stagedPath);
                return Fail($"The package contains version {packageVersion ?? "(none)"}, not the requested {version}.");
            }
            await Report(UpdatePhases.PackageVerified, "SHA-256 matches, the signature is valid and from an approved publisher, and the version is correct.");

            if (_launcher == null)
            {
                TryDelete(stagedPath);
                return Fail("This Agent build cannot install updates. Install the new Client Setup on the PC instead.");
            }
            if (_ipcServer.HasActiveCustomerSession)
            {
                TryDelete(stagedPath);
                return Fail("A customer session started during the download; the update was not installed.");
            }

            _state.Save(new ClientUpdateState(command.CommandId, command.DeviceId, current, version, sha256, stagedPath,
                ResultPathFor(_dataDirectory), DateTime.UtcNow, UpdatePhases.InstallStarted));
            await Report(UpdatePhases.InstallStarted, "Starting the installer. This Agent will restart.");

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime?.ApplicationStopping ?? CancellationToken.None);
            try
            {
                var (installed, message) = await _launcher.ExecuteVerifiedInstallerAsync(stagedPath, version, linked.Token);
                if (!installed)
                {
                    _state.Clear();
                    TryDelete(stagedPath);
                    return Fail(message);
                }
                // The installer says it finished, yet this Agent is still here: wait for the restart it should cause.
                await Task.Delay(_options.ReplacementWait, linked.Token);
                _state.Clear();
                TryDelete(stagedPath);
                return Fail("The installer finished, but this Agent was not replaced. Check the PC.");
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                // The service is stopping because the installer is replacing it. The new Agent reports the outcome.
                handedOff = true;
                throw;
            }
        }
        catch (OperationCanceledException) when (handedOff || ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Includes a download timeout, which is a failure of this update and not a request to stop.
            _state.Clear();
            TryDelete(stagedPath);
            _logger.LogWarning(ex, "Client update coordination failed for v{Version}.", version);
            return Fail($"Client update failed: {ex.Message}");
        }
        finally
        {
            if (!handedOff)
            {
                await _ipcServer.BroadcastMessageAsync("UPDATE_STATUS", new { isUpdating = false, version });
                _ = Report(UpdatePhases.Failed, "The update did not complete.");
            }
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
