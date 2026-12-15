using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Commands;

public interface ICommandExecutionExtensions
{
    Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> RefreshConfigurationAsync(CancellationToken ct = default);
    Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> CloseApprovedApplicationAsync(DeviceCommandDto command, CancellationToken ct = default);
    Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> UpdateClientAsync(DeviceCommandDto command, CancellationToken ct = default);
}

public delegate Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> ClientUpdateCoordinatorDelegate(
    string version, string packageUrl, string sha256, DeviceCommandDto command, CancellationToken ct);

public sealed class CommandExecutionExtensions(
    IAgentConfigurationStore configStore,
    IDeviceAuthenticationService authService,
    IApiClient apiClient,
    IGameCatalogStore gameCatalog,
    ILockScreenIpcServer ipcServer,
    ILogger<CommandExecutionExtensions> logger,
    Updates.ClientUpdateCoordinator? updateCoordinator = null) : ICommandExecutionExtensions
{
    private ClientUpdateCoordinatorDelegate? _updateCoordinator = updateCoordinator != null
        ? updateCoordinator.CoordinateUpdateAsync
        : null;

    internal void RegisterUpdateCoordinator(ClientUpdateCoordinatorDelegate coordinator) =>
        _updateCoordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));

    public async Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> RefreshConfigurationAsync(CancellationToken ct = default)
    {
        await configStore.LoadAsync();
        var backendId = configStore.Config.BackendDeviceId;
        if (backendId is null || backendId == Guid.Empty)
            return (false, "FAILED", "Configuration refresh requires an enrolled device.", null);

        if (!await authService.EnsureAuthenticatedAsync(backendId.Value, ct) || string.IsNullOrWhiteSpace(authService.CurrentToken))
            return (false, "FAILED", "Unable to authenticate with server during configuration refresh.", null);

        var games = await apiClient.GetApprovedGamesAsync(authService.CurrentToken, ct);
        if (games == null)
            return (false, "FAILED", apiClient.LastConnectionError ?? "Server rejected or failed game catalog refresh.", null);

        var before = gameCatalog.GetAll().ToDictionary(game => game.GameId, game => JsonSerializer.Serialize(game));
        gameCatalog.Replace(games);
        var after = gameCatalog.GetAll();
        var added = after.Where(game => !before.ContainsKey(game.GameId)).Select(game => game.Title).ToArray();
        var updated = after.Count(game => before.TryGetValue(game.GameId, out var previous) && previous != JsonSerializer.Serialize(game));
        var removed = before.Keys.Except(after.Select(game => game.GameId)).Count();
        await ipcServer.BroadcastMessageAsync("GAME_CATALOG", games);
        await ipcServer.BroadcastMessageAsync("CONFIG_REFRESHED", new
        {
            serverBaseUrl = configStore.Config.ServerBaseUrl,
            displayName = configStore.Config.DisplayName,
            catalogCount = games.Count,
            refreshedAtUtc = DateTime.UtcNow
        });

        logger.LogInformation("Refreshed client configuration and synced {Count} approved game entries.", games.Count);
        var payload = JsonSerializer.Serialize(new
        {
            refreshedAtUtc = DateTime.UtcNow,
            catalogCount = after.Count,
            addedTitles = added.Take(20),
            added = added.Length,
            updated,
            removed,
            displayName = configStore.Config.DisplayName
        });
        return (true, "SUCCEEDED",
            $"Synchronized {after.Count} approved games ({added.Length} added, {removed} removed, {updated} updated).", payload);
    }

    public Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> CloseApprovedApplicationAsync(
        DeviceCommandDto command, CancellationToken ct = default) =>
        gameCatalog.CloseApprovedApplicationAsync(command, ct);

    public async Task<(bool Succeeded, string Status, string? Message, string? ResultPayload)> UpdateClientAsync(
        DeviceCommandDto command, CancellationToken ct = default)
    {
        if (ipcServer.HasActiveCustomerSession)
            return (false, "FAILED", "Client update blocked because a paid customer session is active on this PC.", null);

        if (!TryParseUpdatePayload(command.PayloadJson, out var version, out var packageUrl, out var sha256, out var parseError))
            return (false, "FAILED", parseError, null);

        if (_updateCoordinator == null)
        {
            logger.LogWarning("UPDATE_CLIENT v{Version} deferred: signed update coordinator is not attached.", version);
            return (false, "FAILED", "Signed client update coordinator is not configured on this agent build.", null);
        }

        return await _updateCoordinator(version, packageUrl, sha256, command, ct);
    }

    internal static bool TryParseUpdatePayload(
        string? payloadJson,
        out string version,
        out string packageUrl,
        out string sha256,
        out string error)
    {
        version = string.Empty;
        packageUrl = string.Empty;
        sha256 = string.Empty;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            error = "UPDATE_CLIENT requires JSON payload with version, HTTPS packageUrl, and sha256.";
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(payloadJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "UPDATE_CLIENT payload must be a JSON object.";
                return false;
            }

            version = ReadString(doc.RootElement, "version") ?? string.Empty;
            packageUrl = ReadString(doc.RootElement, "packageUrl") ?? string.Empty;
            sha256 = (ReadString(doc.RootElement, "sha256") ?? string.Empty).Trim().ToUpperInvariant();

            if (string.IsNullOrWhiteSpace(version) || version.Length > 64)
            {
                error = "UPDATE_CLIENT requires a valid target version string.";
                return false;
            }

            if (!Uri.TryCreate(packageUrl, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                error = "UPDATE_CLIENT requires an HTTPS packageUrl; insecure HTTP updates are rejected.";
                return false;
            }

            if (sha256.Length != 64 || !IsHex(sha256))
            {
                error = "UPDATE_CLIENT requires a valid 64-character SHA-256 package digest.";
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            error = "UPDATE_CLIENT payload is not valid JSON.";
            return false;
        }
    }

    private static string? ReadString(JsonElement root, string key)
    {
        foreach (var prop in root.EnumerateObject())
        {
            if (prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && prop.Value.ValueKind == JsonValueKind.String)
                return prop.Value.GetString()?.Trim();
        }
        return null;
    }

    private static bool IsHex(string value)
    {
        foreach (char c in value)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }
}
