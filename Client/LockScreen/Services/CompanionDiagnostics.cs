using System;
using System.IO;

namespace GamingCafe.LockScreen.Services;

/// <summary>
/// A small persistent log for the interactive companion (startup, IPC connection changes, failures), so a Lock Screen that
/// does not connect or does not appear can be diagnosed on the PC: %LOCALAPPDATA%\GamingCafe\logs\lockscreen.log of the
/// signed-in user. Repeated identical entries are written once; the file is capped. It never contains secrets.
/// </summary>
internal static class CompanionDiagnostics
{
    private const long MaxBytes = 1_000_000;
    private static readonly object Gate = new();
    private static string? _last;

    // GAMINGCAFE_LOCKSCREEN_LOG redirects the log (used by the automated tests); it is the user's own file either way.
    internal static string LogPath { get; set; } =
        Environment.GetEnvironmentVariable("GAMINGCAFE_LOCKSCREEN_LOG") is { Length: > 0 } overridePath
            ? overridePath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GamingCafe", "logs", "lockscreen.log");

    public static void Record(string category, string message)
    {
        var entry = $"{category}: {message}";
        lock (Gate)
        {
            if (string.Equals(entry, _last, StringComparison.Ordinal)) return;
            _last = entry;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                var file = new FileInfo(LogPath);
                if (file.Exists && file.Length > MaxBytes)
                    File.Move(LogPath, LogPath + ".1", overwrite: true);
                File.AppendAllText(LogPath, $"[{DateTime.UtcNow:o}] {entry}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Diagnostics must never affect the Lock Screen.
            }
        }
    }
}
