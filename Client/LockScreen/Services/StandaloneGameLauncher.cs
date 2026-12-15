using System.Diagnostics;
using System.IO;
using System.Text.Json;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen.Services;

/// <summary>
/// Supplies paths from an administrator-approved local catalog. The caller must
/// provide an authenticated, tamper-resistant catalog; this interface does not
/// itself establish trust and is not yet connected to the client UI.
/// </summary>
public sealed record ApprovedStandaloneGame(string ExecutablePath, string? WorkingDirectory, IReadOnlyList<string> LaunchArguments);

public interface IApprovedStandaloneGameCatalog
{
    string? FindExecutable(Guid gameId);
    ApprovedStandaloneGame? FindLaunch(Guid gameId)
    {
        var executable = FindExecutable(gameId);
        return string.IsNullOrWhiteSpace(executable) ? null : new ApprovedStandaloneGame(executable, null, []);
    }
}

public sealed class ApprovedStandaloneGameCatalog : IApprovedStandaloneGameCatalog
{
    private readonly Dictionary<Guid, ApprovedStandaloneGame> _games = [];
    private readonly Dictionary<Guid, string> _titles = [];
    private readonly Dictionary<Guid, string> _categories = [];
    private readonly Dictionary<Guid, string?> _publishers = [];
    private readonly Dictionary<Guid, string?> _artwork = [];
    private readonly Func<string, bool> _fileExists;

    public ApprovedStandaloneGameCatalog() : this(File.Exists) { }
    public ApprovedStandaloneGameCatalog(Func<string, bool> fileExists) =>
        _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));

    public string? FindExecutable(Guid gameId) => FindLaunch(gameId)?.ExecutablePath;
    public ApprovedStandaloneGame? FindLaunch(Guid gameId) => _games.GetValueOrDefault(gameId);

    /// <summary>Returns only locally-valid records from the device-authenticated catalog.</summary>
    public IReadOnlyList<ApprovedGameLibraryEntry> List() => _games.Keys
        .OrderBy(id => _titles.GetValueOrDefault(id), StringComparer.OrdinalIgnoreCase)
        .Select(id =>
        {
            var game = _games[id];
            bool installed = false;
            try { installed = _fileExists(game.ExecutablePath); } catch { }
            return new ApprovedGameLibraryEntry(
                id,
                _titles.GetValueOrDefault(id) ?? "Approved game",
                _artwork.GetValueOrDefault(id),
                _categories.GetValueOrDefault(id) ?? "General",
                _publishers.GetValueOrDefault(id),
                installed);
        })
        .ToList();

    public void Replace(IEnumerable<ApprovedGameLaunchDto> games)
    {
        _games.Clear();
        _titles.Clear();
        _categories.Clear();
        _publishers.Clear();
        _artwork.Clear();
        foreach (var game in games.Where(x => x.GameId != Guid.Empty && !string.IsNullOrWhiteSpace(x.Title) && IsLocallyValid(x)))
        {
            _games[game.GameId] = new ApprovedStandaloneGame(game.ExecutablePath, game.WorkingDirectory,
                game.LaunchArguments?.ToArray() ?? []);
            _titles[game.GameId] = game.Title.Trim();
            _categories[game.GameId] = string.IsNullOrWhiteSpace(game.Category) ? "General" : game.Category.Trim();
            _publishers[game.GameId] = string.IsNullOrWhiteSpace(game.Publisher) ? null : game.Publisher.Trim();
            _artwork[game.GameId] = game.ArtworkDataUri;
        }
    }

    private static bool IsLocallyValid(ApprovedGameLaunchDto game)
    {
        var path = game.ExecutablePath;
        var workingDirectory = game.WorkingDirectory;
        return !string.IsNullOrWhiteSpace(path) && path.Length <= 1024 &&
            Path.IsPathFullyQualified(path) && !path.StartsWith("\\\\", StringComparison.Ordinal) &&
            !path.AsSpan(2).Contains(':') && string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(workingDirectory) ||
                (Path.IsPathFullyQualified(workingDirectory) && !workingDirectory.StartsWith("\\\\", StringComparison.Ordinal) && !workingDirectory.AsSpan(2).Contains(':'))) &&
            (game.LaunchArguments?.Count ?? 0) <= 32 &&
            !(game.LaunchArguments?.Any(argument => string.IsNullOrWhiteSpace(argument) || argument.Length > 256) ?? false);
    }
}

public sealed record ApprovedGameLibraryEntry(
    Guid GameId,
    string Title,
    string? ArtworkDataUri,
    string Category = "General",
    string? Publisher = null,
    bool IsInstalled = false);

public enum GameLaunchResult { Started, NoActiveSession, GameNotApproved, InvalidExecutable, NotInstalled, StartFailed }

/// <summary>Launches a locally approved executable in the current interactive user's context.</summary>
public sealed class StandaloneGameLauncher
{
    private readonly LockScreenStateMachine _session;
    private readonly IApprovedStandaloneGameCatalog _catalog;
    private readonly Func<string, bool> _exists;
    private readonly Func<ProcessStartInfo, bool> _start;

    public StandaloneGameLauncher(LockScreenStateMachine session, IApprovedStandaloneGameCatalog catalog)
        : this(session, catalog, File.Exists, startInfo =>
        {
            using var process = Process.Start(startInfo);
            return process is not null;
        }) { }

    // Test seams do not confer authority: the catalog must still be protected
    // and the launcher must be called from the interactive client process.
    public StandaloneGameLauncher(LockScreenStateMachine session, IApprovedStandaloneGameCatalog catalog,
        Func<string, bool> exists, Func<ProcessStartInfo, bool> start)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _exists = exists ?? throw new ArgumentNullException(nameof(exists));
        _start = start ?? throw new ArgumentNullException(nameof(start));
    }

    // The server and the dashboard write camelCase names; the default parser matches names exactly.
    private static readonly JsonSerializerOptions PayloadOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>The game named by a remote LAUNCH_GAME command, or null when the payload names none.</summary>
    public static Guid? ReadRequestedGame(string? payloadJson)
    {
        try
        {
            var request = JsonSerializer.Deserialize<LaunchRequest>(payloadJson ?? "", PayloadOptions);
            return request is { GameId: var gameId } && gameId != Guid.Empty ? gameId : null;
        }
        catch (JsonException) { return null; }
    }

    private sealed class LaunchRequest { public Guid GameId { get; set; } }

    public GameLaunchResult Launch(Guid gameId)
    {
        if (_session.UiState != CompanionUiState.Active || _session.SessionId == Guid.Empty || _session.RemainingSeconds <= 0)
            return GameLaunchResult.NoActiveSession;
        if (gameId == Guid.Empty) return GameLaunchResult.GameNotApproved;
        var launch = _catalog.FindLaunch(gameId);
        if (launch is null || string.IsNullOrWhiteSpace(launch.ExecutablePath)) return GameLaunchResult.GameNotApproved;
        try
        {
            var path = launch.ExecutablePath;
            // No shell, command line, URL, relative path, UNC path, or alternate data stream.
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] is not ('\\' or '/') ||
                !Path.IsPathFullyQualified(path) ||
                path.AsSpan(2).Contains(':') ||
                !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
                return GameLaunchResult.InvalidExecutable;
            var fullPath = Path.GetFullPath(path);
            if (!_exists(fullPath)) return GameLaunchResult.NotInstalled;
            var workingDirectory = string.IsNullOrWhiteSpace(launch.WorkingDirectory) ? Path.GetDirectoryName(fullPath)! : launch.WorkingDirectory;
            if (!Path.IsPathFullyQualified(workingDirectory) || workingDirectory.StartsWith("\\\\", StringComparison.Ordinal) || workingDirectory.AsSpan(2).Contains(':'))
                return GameLaunchResult.InvalidExecutable;
            if (launch.LaunchArguments.Count > 32 || launch.LaunchArguments.Any(a => string.IsNullOrWhiteSpace(a) || a.Length > 256))
                return GameLaunchResult.InvalidExecutable;
            var info = new ProcessStartInfo { FileName = fullPath, WorkingDirectory = workingDirectory, UseShellExecute = false };
            foreach (var argument in launch.LaunchArguments) info.ArgumentList.Add(argument);
            return _start(info) ? GameLaunchResult.Started : GameLaunchResult.StartFailed;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return GameLaunchResult.StartFailed;
        }
    }
}
