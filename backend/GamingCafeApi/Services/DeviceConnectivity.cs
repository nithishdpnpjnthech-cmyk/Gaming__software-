using System.Linq.Expressions;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;

namespace GamingCafe.Api.Services;

internal static class DeviceConnectivity
{
    public const string SettingKey = "heartbeat_timeout_seconds";
    public const int DefaultTimeoutSeconds = 15;

    public static DateTime Cutoff(DateTime utcNow, string? setting) =>
        utcNow.AddSeconds(-(int.TryParse(setting?.Trim('"', ' '), out var seconds) &&
            seconds is >= 10 and <= 3600 ? seconds : DefaultTimeoutSeconds));

    public static bool IsOnline(Device device, DateTime cutoff) =>
        device.RegistrationStatus == RegistrationStatuses.Approved && device.Status?.LastSeenAt > cutoff;

    public static Expression<Func<Device, bool>> TimedOut(DateTime cutoff) =>
        device => device.RegistrationStatus == RegistrationStatuses.Approved &&
            device.Status != null && device.Status.LastSeenAt != null && device.Status.LastSeenAt <= cutoff;
}
