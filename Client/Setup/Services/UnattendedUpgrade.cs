using System.IO;
using System.Text.Json;

namespace GamingCafe.AgentSetup.Services;

/// <summary>
/// The window-less upgrade the Agent starts after it has verified a downloaded package (<c>--unattended-upgrade --result
/// path</c>). It only upgrades an existing, registered installation, at the server address already configured, and it
/// never interrupts a paid session. Install-ClientSuite.ps1 does the work, including the rollback; this class records the
/// outcome in a file the next Agent reads, because the Agent that asked for the update is replaced during it.
/// </summary>
public static class UnattendedUpgrade
{
    public const string Flag = "--unattended-upgrade";
    public const string ResultFlag = "--result";

    public static bool IsRequested(IReadOnlyList<string> args) => args.Any(a => string.Equals(a, Flag, StringComparison.OrdinalIgnoreCase));

    public static string? ResultPathFrom(IReadOnlyList<string> args)
    {
        for (var i = 0; i < args.Count - 1; i++)
            if (string.Equals(args[i], ResultFlag, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    /// <summary>The server the installed Agent already uses; an upgrade never changes it.</summary>
    public static (string Host, int Port)? ReadConfiguredServer(string dataDirectory)
    {
        try
        {
            var path = Path.Combine(dataDirectory, "agent_config.json");
            if (!File.Exists(path)) return null;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (!root.TryGetProperty("ServerHost", out var host) || host.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(host.GetString()))
                return null;
            var port = root.TryGetProperty("ServerPort", out var p) && p.TryGetInt32(out var value) && value is > 0 and < 65536 ? value : 5022;
            return (host.GetString()!, port);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args, string dataDirectory,
        Func<string, int, Task<InstallExecutionResult>>? install = null,
        Func<bool>? isElevated = null)
    {
        var resultPath = ResultPathFrom(args);
        install ??= (host, port) => InstallerService.InstallAndVerifyAsync(host, port);
        isElevated ??= InstallerService.IsElevatedAdministrator;

        if (string.IsNullOrWhiteSpace(resultPath))
            return 2; // Without a result file the requesting Agent could never learn the outcome.

        // Only one upgrade at a time on a PC.
        using var mutex = new Mutex(false, @"Global\GamingCafeClientSetupUnattendedUpgrade");
        bool owned;
        try { owned = mutex.WaitOne(TimeSpan.Zero); } catch (AbandonedMutexException) { owned = true; }
        if (!owned) return Write(resultPath, false, "Another client upgrade is already running on this PC.", null, 3);
        try
        {
            if (!isElevated())
                return Write(resultPath, false, "The unattended upgrade needs administrator rights.", null, 4);
            var server = ReadConfiguredServer(dataDirectory);
            if (server is null)
                return Write(resultPath, false, "This PC has no saved server address, so it is not upgraded unattended. Run the setup on the PC.", null, 5);

            var run = await install(server.Value.Host, server.Value.Port);
            return Write(resultPath, run.Succeeded, run.Summary, ProductVersionOrNull(), run.Succeeded ? 0 : 1);
        }
        catch (Exception ex)
        {
            return Write(resultPath, false, $"The unattended upgrade failed: {ex.Message}", null, 1);
        }
        finally { try { mutex.ReleaseMutex(); } catch (ApplicationException) { } }
    }

    private static string? ProductVersionOrNull() => InstallerService.ProductVersion;

    private static int Write(string path, bool succeeded, string message, string? version, int exitCode)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new
            {
                succeeded, message, installedVersion = version, exitCode, finishedAtUtc = DateTime.UtcNow,
            }));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* nothing more can be done; exit code still tells */ }
        return exitCode;
    }
}
