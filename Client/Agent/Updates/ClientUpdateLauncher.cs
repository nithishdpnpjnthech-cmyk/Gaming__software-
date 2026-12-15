using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Updates;

/// <summary>
/// Runs the verified Client Setup without a window (<c>--unattended-upgrade</c>). Setup keeps the device identity,
/// enrollment, trust and configuration, restores the previous files if the installation fails, and writes its result to
/// a file that the next Agent reads.
/// </summary>
public sealed class ClientUpdateLauncher(ILogger<ClientUpdateLauncher> logger, string? dataDirectory = null) : IClientUpdateLauncher
{
    private readonly string _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe")
        : dataDirectory;

    public async Task<(bool Succeeded, string Message)> ExecuteVerifiedInstallerAsync(string installerPath, string version, CancellationToken ct)
    {
        if (!File.Exists(installerPath)) return (false, "The verified installer is no longer on disk.");
        var resultPath = ClientUpdateCoordinator.ResultPathFor(_dataDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);
        try { if (File.Exists(resultPath)) File.Delete(resultPath); } catch (IOException) { }

        var start = new ProcessStartInfo(installerPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(installerPath)!,
        };
        start.ArgumentList.Add("--unattended-upgrade");
        start.ArgumentList.Add("--result");
        start.ArgumentList.Add(resultPath);

        using var process = Process.Start(start);
        if (process is null) return (false, "The installer could not be started.");
        logger.LogInformation("Client update {Version}: installer started (process {ProcessId}).", version, process.Id);
        // Cancelled (not killed) when the service stops: the installer keeps going and replaces this Agent.
        await process.WaitForExitAsync(ct);
        var result = ReadResult(resultPath);
        logger.LogInformation("Client update {Version}: installer exited with code {ExitCode}. {Message}", version, process.ExitCode, result.Message);
        return (process.ExitCode == 0 && result.Succeeded, result.Message);
    }

    internal static (bool Succeeded, string Message) ReadResult(string path)
    {
        try
        {
            if (!File.Exists(path)) return (false, "The installer ended without writing a result.");
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var ok = root.TryGetProperty("succeeded", out var s) && s.ValueKind == JsonValueKind.True;
            var message = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()! : "";
            return (ok, string.IsNullOrWhiteSpace(message) ? (ok ? "Installer completed." : "The installer failed.") : message);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return (false, "The installer's result could not be read.");
        }
    }
}
