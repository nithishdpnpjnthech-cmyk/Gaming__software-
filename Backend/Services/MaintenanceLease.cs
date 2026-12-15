using System.Text.Json;

namespace GamingCafe.Api.Services;

/// <summary>
/// How long the server believes an administrator-requested maintenance lasts. The Agent reports the exact end time of
/// the maintenance its Lock Screen confirmed; without one the standing 30-minute window applies. Maintenance never has
/// no end: a PC whose confirmation was lost stops showing "Maintenance" and stops being refused for sessions on its own.
/// </summary>
internal static class MaintenanceLease
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MinimumDuration = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan MaximumDuration = TimeSpan.FromHours(4);

    public static DateTime ResolveExpiry(string? resultPayload, DateTime nowUtc)
    {
        var earliest = nowUtc + MinimumDuration;
        var latest = nowUtc + MaximumDuration;
        if (!string.IsNullOrWhiteSpace(resultPayload))
        {
            try
            {
                using var document = JsonDocument.Parse(resultPayload);
                if (document.RootElement.ValueKind == JsonValueKind.Object &&
                    document.RootElement.TryGetProperty("expiresAtUtc", out var value) &&
                    value.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(value.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal, out var reported))
                {
                    var utc = reported.UtcDateTime;
                    return utc < earliest ? earliest : utc > latest ? latest : utc;
                }
            }
            catch (JsonException) { /* an unreadable result falls back to the standing window */ }
        }
        return nowUtc + DefaultDuration;
    }
}
