using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Commands;

public interface IGameCatalogStore
{
    IReadOnlyList<ApprovedGameLaunchDto> GetAll();
    void Replace(IEnumerable<ApprovedGameLaunchDto>? games);
    ApprovedGameLaunchDto? FindMatch(string? target);
    Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> CloseApprovedApplicationAsync(
        DeviceCommandDto command, CancellationToken ct = default);
}

public interface IApprovedProcessTerminator
{
    Task<IReadOnlyList<int>> CloseByExecutablePathAsync(string fullExecutablePath, CancellationToken ct = default);
}

public sealed class WindowsApprovedProcessTerminator : IApprovedProcessTerminator
{
    public async Task<IReadOnlyList<int>> CloseByExecutablePathAsync(string fullExecutablePath, CancellationToken ct = default)
    {
        var closedPids = new List<int>();
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var mainModulePath = process.MainModule?.FileName;
                    if (string.IsNullOrWhiteSpace(mainModulePath))
                        continue;

                    var normalizedRunning = Path.GetFullPath(mainModulePath);
                    if (!string.Equals(normalizedRunning, fullExecutablePath, StringComparison.OrdinalIgnoreCase))
                        continue;

                    int pid = process.Id;
                    try
                    {
                        if (process.CloseMainWindow())
                        {
                            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                            waitCts.CancelAfter(TimeSpan.FromSeconds(2));
                            try { await process.WaitForExitAsync(waitCts.Token); }
                            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                        }
                    }
                    catch { }

                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);

                    closedPids.Add(pid);
                }
                catch
                {
                    // Skip inaccessible system/protected processes cleanly.
                }
                finally
                {
                    process.Dispose();
                }
            }
        }
        finally
        {
            foreach (var p in processes)
            {
                try { p.Dispose(); } catch { }
            }
        }

        return closedPids;
    }
}

public sealed class GameCatalogStore(
    ILogger<GameCatalogStore> logger,
    IApprovedProcessTerminator? terminator = null) : IGameCatalogStore
{
    private readonly Lock _gate = new();
    private readonly IApprovedProcessTerminator _terminator = terminator ?? new WindowsApprovedProcessTerminator();
    private List<ApprovedGameLaunchDto> _games = [];

    private static readonly string[] ProtectedBinaryPrefixes =
    [
        "gamingcafe",
        "svchost",
        "csrss",
        "winlogon",
        "lsass",
        "services",
        "smss",
        "explorer"
    ];

    public IReadOnlyList<ApprovedGameLaunchDto> GetAll()
    {
        lock (_gate)
            return _games.ToArray();
    }

    public void Replace(IEnumerable<ApprovedGameLaunchDto>? games)
    {
        var filtered = (games ?? [])
            .Where(g => g != null && g.GameId != Guid.Empty && !string.IsNullOrWhiteSpace(g.ExecutablePath))
            .ToList();
        lock (_gate)
            _games = filtered;
    }

    public ApprovedGameLaunchDto? FindMatch(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
            return null;

        var needle = target.Trim();
        lock (_gate)
        {
            if (Guid.TryParse(needle, out var gameId))
            {
                var byId = _games.FirstOrDefault(g => g.GameId == gameId);
                if (byId != null) return byId;
            }

            foreach (var g in _games)
            {
                if (string.Equals(g.ExecutablePath, needle, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(g.Title?.Trim(), needle, StringComparison.OrdinalIgnoreCase))
                    return g;

                var fileName = Path.GetFileName(g.ExecutablePath);
                var stem = Path.GetFileNameWithoutExtension(g.ExecutablePath);
                if (string.Equals(fileName, needle, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(stem, needle, StringComparison.OrdinalIgnoreCase))
                    return g;
            }
        }

        return null;
    }

    public async Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> CloseApprovedApplicationAsync(
        DeviceCommandDto command, CancellationToken ct = default)
    {
        var target = ExtractTarget(command.PayloadJson, command.Reason);
        if (string.IsNullOrWhiteSpace(target))
            return (false, "FAILED", "Specify an approved game or application to close.", null);

        var approved = FindMatch(target);
        if (approved == null)
        {
            logger.LogWarning("Rejected CLOSE_APPROVED_APPLICATION for '{Target}': not present in synced catalog.", target);
            return (false, "FAILED", $"Application '{target}' is not in the approved synced catalog.", null);
        }

        string fullPath;
        try
        {
            if (!Path.IsPathFullyQualified(approved.ExecutablePath) ||
                approved.ExecutablePath.StartsWith(@"\\", StringComparison.Ordinal))
                return (false, "FAILED", "Approved application executable path is invalid.", null);
            fullPath = Path.GetFullPath(approved.ExecutablePath);
        }
        catch (Exception)
        {
            return (false, "FAILED", "Approved application executable path is invalid.", null);
        }

        if (IsProtectedSystemOrClientBinary(fullPath))
        {
            logger.LogWarning("Refused to close protected binary path '{Path}'.", fullPath);
            return (false, "FAILED", "Protected system or GamingCafe client executables cannot be terminated.", null);
        }

        var closedPids = await _terminator.CloseByExecutablePathAsync(fullPath, ct);
        var payload = JsonSerializer.Serialize(new
        {
            gameId = approved.GameId,
            title = approved.Title,
            executablePath = fullPath,
            closedPids,
            closedCount = closedPids.Count
        });

        string message = closedPids.Count > 0
            ? $"Closed {closedPids.Count} running instance(s) of {approved.Title}."
            : $"No running instances of {approved.Title} were found.";
        return (true, "SUCCEEDED", message, payload);
    }

    private static bool IsProtectedSystemOrClientBinary(string fullPath)
    {
        var windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windowsDir) &&
            fullPath.StartsWith(Path.GetFullPath(windowsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
            return true;

        var stem = Path.GetFileNameWithoutExtension(fullPath);
        return ProtectedBinaryPrefixes.Any(p => stem.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ExtractTarget(string? payloadJson, string? reason)
    {
        if (!string.IsNullOrWhiteSpace(payloadJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var key in new[] { "gameId", "executablePath", "processName", "title" })
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (!prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                            var value = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.ToString();
                            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
                        }
                    }
                }
            }
            catch (JsonException) { }
        }
        return string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }
}
