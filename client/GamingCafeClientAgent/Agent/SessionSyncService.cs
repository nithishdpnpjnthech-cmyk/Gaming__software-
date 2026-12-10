using System;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace GamingCafe.ClientAgent.Agent;

public interface ISessionSyncService
{
    bool ShouldReconcileNotification(Guid? deviceId, ClientSessionNotificationDto? notification);
    string GetRecoveryAction(ClientSessionNotificationDto? session);
}

internal sealed class SessionSyncService : ISessionSyncService
{
    public bool ShouldReconcileNotification(Guid? deviceId, ClientSessionNotificationDto? notification) =>
        deviceId is Guid expected && expected != Guid.Empty && notification != null &&
        notification.DeviceId == expected && notification.SessionId != Guid.Empty;

    public string GetRecoveryAction(ClientSessionNotificationDto? session) =>
        GetRecoveryActionStatic(session);

    internal static bool CanRetainTrustedSessionAfterRecoveryError(Exception ex, HubConnectionState state) =>
        ex is AgentWorkerService.SessionQueryUnavailableException ||
        ex is OperationCanceledException ||
        (state != HubConnectionState.Connected && ex is not HubException and not InvalidDataException and not IOException);

    internal static bool IsOrderingCompatible(SessionOrderingStore.Snapshot? previous, OrderedSessionSnapshotDto current)
    {
        if (previous == null) return true;
        if (current.DeviceRevision < previous.DeviceRevision) return false;
        if (current.DeviceRevision > previous.DeviceRevision) return true;

        var currentSessionId = current.Session?.SessionId;
        var currentState = current.Session?.SessionStatus ?? "IDLE";
        if (current.SessionRevision < previous.SessionRevision) return false;
        if (current.SessionRevision > previous.SessionRevision) return true;
        return currentSessionId == previous.SessionId &&
            (currentState == previous.State || (previous.State == "PAUSED" && currentState == "ACTIVE"));
    }

    internal static bool CanApplyCompletionLock(SessionCompletionLockDto cmd, OrderedSessionSnapshotDto? snapshot)
    {
        if (cmd.CommandId == Guid.Empty || cmd.DeviceId == Guid.Empty || cmd.SessionId == Guid.Empty ||
            snapshot == null || snapshot.TemporarilyUnavailable || snapshot.DeviceId != cmd.DeviceId)
            return false;
        if (snapshot.DeviceRevision > cmd.DeviceRevision)
            return false;
        if (snapshot.DeviceRevision == cmd.DeviceRevision && snapshot.Session != null &&
            (snapshot.Session.SessionId != cmd.SessionId || snapshot.SessionRevision > cmd.SessionRevision))
            return false;
        return snapshot.Session == null || snapshot.Session.SessionId == cmd.SessionId;
    }

    internal static string GetRecoveryActionStatic(ClientSessionNotificationDto? session)
    {
        if (session == null || session.RemainingSeconds <= 0)
            return "LOCK";

        return session.SessionStatus switch
        {
            SessionStatuses.Active => "UNLOCK",
            SessionStatuses.Paused => "PAUSE",
            _ => "LOCK"
        };
    }

    internal static bool ShouldApplySessionEnd(Guid currentSessionId, Guid? expectedDeviceId, ClientSessionEndedNotificationDto? notification) =>
        notification != null &&
        expectedDeviceId is Guid deviceId &&
        deviceId != Guid.Empty &&
        notification.DeviceId == deviceId &&
        notification.SessionId != Guid.Empty &&
        notification.SessionId == currentSessionId;

    internal static bool ShouldApplySessionNotification(Guid currentSessionId, Guid? expectedDeviceId, ClientSessionNotificationDto? notification) =>
        notification != null &&
        expectedDeviceId is Guid deviceId &&
        deviceId != Guid.Empty &&
        notification.DeviceId == deviceId &&
        notification.SessionId != Guid.Empty &&
        (currentSessionId == Guid.Empty || notification.SessionId == currentSessionId);

    internal static bool ShouldReconcileNotificationStatic(Guid? deviceId, ClientSessionNotificationDto? notification) =>
        deviceId is Guid expected && expected != Guid.Empty && notification != null &&
        notification.DeviceId == expected && notification.SessionId != Guid.Empty;
}
