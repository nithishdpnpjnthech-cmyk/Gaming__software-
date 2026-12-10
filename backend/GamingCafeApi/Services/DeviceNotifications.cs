using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;

namespace GamingCafe.Api.Services;

internal static class DeviceNotifications
{
    internal static void RecordCommandOutcome(GamingCafeDbContext db, DeviceCommand command, bool deadline, Guid? actorDeviceId = null)
    {
        if (command.CommandStatus is not ("FAILED" or "REJECTED" or "UNSUPPORTED" or "EXPIRED" or "UNKNOWN"))
            return;

        var action = deadline ? "COMMAND_DEADLINE_OUTCOME" : "COMMAND_FAILED";
        db.AuditLogs.Add(new AuditLog
        {
            Action = action, TargetType = "DeviceCommand", TargetId = command.Id,
            Details = JsonSerializer.Serialize(new { actorType = actorDeviceId.HasValue ? "DEVICE" : "SYSTEM",
                actorId = actorDeviceId, outcome = command.CommandStatus, command.DeviceId })
        });
        Enqueue(db, action, "AdminDashboard", "CommandAcknowledged",
            new { commandId = command.Id, deviceId = command.DeviceId, status = command.CommandStatus });
    }

    internal static void EnqueueExtension(GamingCafeDbContext db, SessionExtensionRequest request, string eventType) =>
        Enqueue(db, eventType, "AdminDashboard",
            eventType == "EXTENSION_REQUESTED" ? "ExtensionRequestReceived" : "ExtensionReviewed",
            new { id = request.Id, requestId = request.Id, sessionId = request.SessionId, deviceId = request.DeviceId,
                status = request.RequestStatus, requestStatus = request.RequestStatus,
                additionalMinutes = request.RequestedDurationMinutes, requestedDurationMinutes = request.RequestedDurationMinutes });

    public static void EnqueueStatus(GamingCafeDbContext? db, Device device, bool isOnline, DateTime? lastSeenAt) =>
        Enqueue(db, "DEVICE_STATUS_CHANGED", "AdminDashboard", "DeviceStatusChanged", new
        {
            deviceId = device.Id,
            deviceCode = device.DeviceCode,
            registrationStatus = device.RegistrationStatus,
            isOnline,
            lastSeenAt
        });

    public static void Enqueue(GamingCafeDbContext? db, string eventType, string target, string method, object payload, Guid[]? branchIds = null) =>
        db?.NotificationOutbox.Add(new NotificationOutbox
        {
            EventType = eventType,
            TargetGroup = target,
            MethodName = method,
            BranchIds = branchIds,
            PayloadJson = JsonSerializer.Serialize(payload)
        });
}
