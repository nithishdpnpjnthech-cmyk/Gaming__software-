using System;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.Agent;

public interface ISessionSyncService
{
    bool ShouldReconcileNotification(Guid? deviceId, ClientSessionNotificationDto? notification);
    string GetRecoveryAction(ClientSessionNotificationDto? session);
}

/// <summary>
/// Notification filter only. The session-ordering rules (<c>IsOrderingCompatible</c>, completion locks, retention
/// of a trusted session after a transport error) have exactly one implementation, in
/// <see cref="AgentWorkerService"/>; see Documentation/Production/SessionOrderingContract.md. An unused, weaker copy
/// of the ordering rule used to live here and was removed so it cannot drift from the enforced one.
/// </summary>
internal sealed class SessionSyncService : ISessionSyncService
{
    public bool ShouldReconcileNotification(Guid? deviceId, ClientSessionNotificationDto? notification) =>
        ShouldReconcileNotificationStatic(deviceId, notification);

    public string GetRecoveryAction(ClientSessionNotificationDto? session) =>
        AgentWorkerService.GetRecoveryAction(session);

    internal static bool ShouldReconcileNotificationStatic(Guid? deviceId, ClientSessionNotificationDto? notification) =>
        deviceId is Guid expected && expected != Guid.Empty && notification != null &&
        notification.DeviceId == expected && notification.SessionId != Guid.Empty;
}
