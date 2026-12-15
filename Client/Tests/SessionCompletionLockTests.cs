using GamingCafe.ClientAgent.Agent;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class SessionCompletionLockTests
{
    [Theory]
    [InlineData(7, false, false, true)]
    [InlineData(6, false, false, false)]
    [InlineData(8, false, false, false)]
    [InlineData(7, true, false, false)]
    [InlineData(7, false, true, false)]
    public void CompletionLockRequiresExactIdleRevision(long revision, bool active, bool unavailable, bool expected)
    {
        var command = new SessionCompletionLockDto
        {
            DeviceId = Guid.NewGuid(), SessionId = Guid.NewGuid(), DeviceRevision = 7
        };
        var snapshot = new OrderedSessionSnapshotDto
        {
            DeviceId = command.DeviceId, DeviceRevision = revision, TemporarilyUnavailable = unavailable,
            Session = active ? new ClientSessionNotificationDto { SessionId = Guid.NewGuid() } : null
        };
        Assert.Equal(expected, AgentWorkerService.CanApplyCompletionLock(command, snapshot));
        snapshot.DeviceId = Guid.NewGuid();
        Assert.False(AgentWorkerService.CanApplyCompletionLock(command, snapshot));
    }
}
