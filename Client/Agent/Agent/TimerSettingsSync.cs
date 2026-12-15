using System.Text.Json;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.Agent;

/// <summary>
/// Keeps the Admin's timer and warning settings on this station: fetched with the device token, refreshed on the server's
/// "TimerSettingsChanged" push, saved to disk so a restart without a connection still uses the last copy, and published to the
/// Lock Screen as TIMER_SETTINGS (the IPC server replays it to a restarted Lock Screen).
/// </summary>
public sealed class TimerSettingsSync(IApiClient api, Func<string, object?, Task> publish, string directory, ILogger? logger = null)
{
    public const string MessageType = "TIMER_SETTINGS";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _path = Path.Combine(directory, "timer-settings.json");
    private string? _lastPublished;

    public TimerSettingsDto Current { get; private set; } = new();

    /// <summary>Publishes the saved copy (or the defaults) so the Lock Screen has settings before the server answers.</summary>
    public async Task PublishCachedAsync()
    {
        try
        {
            if (File.Exists(_path))
                Current = TimerSettingsRules.Normalize(JsonSerializer.Deserialize<TimerSettingsDto>(await File.ReadAllTextAsync(_path), Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger?.LogWarning("Saved timer settings could not be read ({Error}); using defaults.", ex.GetType().Name);
        }
        await PublishAsync(Current);
    }

    public async Task RefreshAsync(string? token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return;
        var fetched = await api.GetTimerSettingsAsync(token, ct);
        if (fetched is null) return; // keep the last known settings
        await ApplyAsync(fetched);
    }

    public async Task ApplyAsync(TimerSettingsDto settings)
    {
        Current = TimerSettingsRules.Normalize(settings);
        try
        {
            Directory.CreateDirectory(directory);
            var temp = _path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(Current, Json));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning("Timer settings could not be saved ({Error}); they still apply until restart.", ex.GetType().Name);
        }
        await PublishAsync(Current);
    }

    private async Task PublishAsync(TimerSettingsDto settings)
    {
        var json = JsonSerializer.Serialize(settings, Json);
        if (json == _lastPublished) return;
        _lastPublished = json;
        await publish(MessageType, settings);
    }
}
