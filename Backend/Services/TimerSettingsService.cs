using System.Text.Json;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.SignalR;

namespace GamingCafe.Api.Services;

/// <summary>
/// Gamer PC timer and warning settings (one JSON system setting). Saving them audits the change and tells every connected
/// station to fetch them again ("TimerSettingsChanged"); stations also refresh periodically and keep the last copy offline.
/// </summary>
public sealed class TimerSettingsService(ISystemSettingsRepository settings, ILogRepository? logs = null, IHubContext<AgentHub>? hub = null,
    ILogger<TimerSettingsService>? logger = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<TimerSettingsDto> GetAsync(CancellationToken ct = default)
    {
        var stored = await settings.GetSettingValueAsync(TimerSettingsRules.SettingKey, ct);
        if (string.IsNullOrWhiteSpace(stored)) return new TimerSettingsDto();
        try { return TimerSettingsRules.Normalize(JsonSerializer.Deserialize<TimerSettingsDto>(stored, Json)); }
        catch (JsonException) { return new TimerSettingsDto(); }
    }

    /// <summary>Validates and saves; returns the problem instead of saving when the settings are not acceptable.</summary>
    public async Task<(TimerSettingsDto? Saved, string? Error)> SaveAsync(TimerSettingsDto requested, Guid actorUserId, CancellationToken ct = default)
    {
        var error = TimerSettingsRules.Validate(requested);
        if (error != null) return (null, error);
        var normalized = TimerSettingsRules.Normalize(requested);
        var json = JsonSerializer.Serialize(normalized, Json);
        await settings.SetSettingValueAsync(TimerSettingsRules.SettingKey, json, actorUserId == Guid.Empty ? null : actorUserId, ct);
        if (logs != null)
            await logs.AddAuditLogAsync(new AuditLog
            {
                UserId = actorUserId == Guid.Empty ? null : actorUserId, Action = "TIMER_SETTINGS_UPDATED", TargetType = "SystemSetting",
                Details = json, OccurredAt = DateTime.UtcNow,
            });
        try { if (hub != null) await hub.Clients.Group("AllDevices").SendAsync("TimerSettingsChanged", normalized, ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { logger?.LogWarning(ex, "Stations were not notified of new timer settings; they refresh on their own."); }
        return (normalized, null);
    }
}
