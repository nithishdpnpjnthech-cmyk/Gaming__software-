using System.Collections.Generic;
using System.Threading.Tasks;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Shared.Contracts;

public interface IAgentHubClient
{
    Task ReceiveCommand(DeviceCommandDto command);
    Task ReceiveSessionCompletionLock(SessionCompletionLockDto command);
    Task RequestHeartbeat();
    Task ForceDisconnect(string reason);
    Task DeviceRevoked(object payload);
    Task DeviceEnrollmentChanged(object payload);
    Task DeviceMaintenanceChanged(object payload);
    Task ExtensionReviewed(ExtensionReviewNotificationDto notification);
    Task PlayerMessage(object payload);
    Task SessionCreated(ClientSessionNotificationDto session);
    Task SessionStarted(ClientSessionNotificationDto session);
    Task SessionUpdated(ClientSessionNotificationDto session);
    Task SessionPaused(ClientSessionNotificationDto session);
    Task SessionResumed(ClientSessionNotificationDto session);
    Task SessionExpired(ClientSessionEndedNotificationDto session);
    Task SessionEnded(ClientSessionEndedNotificationDto session);
}

public interface IAgentHubServer
{
    Task<HeartbeatAckDto> SendHeartbeat(HeartbeatDto heartbeat);
    Task ReportKioskState(string observedState);
    Task<ClientSessionNotificationDto?> GetCurrentSession();
    Task<OrderedSessionSnapshotDto> GetOrderedSessionSnapshot();
    Task ReplayOutstandingCommands();
    Task<bool> AcknowledgeCommand(CommandAckDto ack);
    Task ForwardLogs(List<AgentLogDto> logs);
    Task RequestSessionExtension(ClientExtensionRequestDto request);
}
