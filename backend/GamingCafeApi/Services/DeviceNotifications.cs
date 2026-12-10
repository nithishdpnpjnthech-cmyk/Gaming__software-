using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Hubs;

namespace GamingCafe.Api.Services;

internal static class DeviceNotifications
{
    public static void EnqueueStatus(GamingCafeDbContext? db, Device device, bool isOnline, DateTime? lastSeenAt) =>
        EnqueueScoped(db, "DEVICE_STATUS_CHANGED", device.BranchId, "DeviceStatusChanged", new
        {
            deviceId = device.Id,
            deviceCode = device.DeviceCode,
            registrationStatus = device.RegistrationStatus,
            isOnline,
            lastSeenAt
        });

    // A single durable row targets the branch; the dispatcher also sends it
    // to the unrestricted super-admin group without duplicating outbox state.
    public static void EnqueueScoped(GamingCafeDbContext? db, string eventType, Guid branchId, string method, object payload)
    {
        if (branchId == Guid.Empty) throw new ArgumentException("A branch is required for a scoped notification.", nameof(branchId));
        Enqueue(db, eventType, AdminRealtime.BranchGroup(branchId), method, payload);
    }

    public static void Enqueue(GamingCafeDbContext? db, string eventType, string target, string method, object payload) =>
        db?.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = eventType,
            TargetGroup = target,
            MethodName = method,
            PayloadJson = JsonSerializer.Serialize(payload)
        });
}
