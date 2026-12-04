using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;

namespace GamingCafe.Api.Services;

internal static class DeviceNotifications
{
    public static void EnqueueStatus(GamingCafeDbContext? db, Device device, bool isOnline, DateTime? lastSeenAt) =>
        Enqueue(db, "DEVICE_STATUS_CHANGED", "AdminDashboard", "DeviceStatusChanged", new
        {
            deviceId = device.Id,
            deviceCode = device.DeviceCode,
            registrationStatus = device.RegistrationStatus,
            isOnline,
            lastSeenAt
        });

    public static void Enqueue(GamingCafeDbContext? db, string eventType, string target, string method, object payload) =>
        db?.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = eventType,
            TargetGroup = target,
            MethodName = method,
            PayloadJson = JsonSerializer.Serialize(payload)
        });
}
