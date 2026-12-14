using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// Lock Screen crash recovery and the customer's extension request.
/// </summary>
public class CompanionRecoveryAndExtensionTests
{
    [Theory]
    [InlineData("PLAYER_MESSAGE")]
    [InlineData("EXTENSION_RESULT")]
    [InlineData("RECOVERY_STATUS")]
    [InlineData("CONFIG_REFRESHED")]
    [InlineData("UPDATE_STATUS")]
    public async Task ACompanionRestartedAfterANotification_StillReceivesTheActiveSession(string notification)
    {
        // Regression: notifications replaced the replayed state, so a Lock Screen that crashed (or was restarted by the
        // watchdog) after a counter message came back locked although the customer's paid session was still running.
        var directory = Directory.CreateTempSubdirectory("gcms-replay-");
        try
        {
            var pipe = $"gcms-replay-{Guid.NewGuid():N}";
            using var server = new LockScreenIpcServer(NullLogger<LockScreenIpcServer>.Instance, pipe, serviceSession: false,
                lockStoreDirectory: directory.FullName);
            // The Agent keeps running (an Agent restart deliberately fails closed); only the companion restarts.
            server.Start();
            var session = Guid.NewGuid();
            await server.BroadcastMessageAsync("UNLOCK", new LockScreenTimeSyncPayload
            {
                SessionId = session, CustomerName = "Player", RemainingSeconds = 900, AllocatedDurationMinutes = 15, SessionStatus = "ACTIVE",
                MayClearAdministrativeLock = true
            });
            await server.BroadcastMessageAsync(notification, new { message = "Counter message", recoveryRequired = false, sessionId = session });

            using var restartedCompanion = new LockScreenIpcClient(pipe);
            var stateReplay = new TaskCompletionSource<LockScreenIpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            restartedCompanion.OnMessageReceived += msg =>
            {
                if (msg.MessageType is "UNLOCK" or "LOCK" or "TIMESYNC" || msg.MessageType == notification) stateReplay.TrySetResult(msg);
            };
            restartedCompanion.Start();

            var replay = await stateReplay.Task.WaitAsync(TimeSpan.FromSeconds(5));
            replay.MessageType.Should().Be("UNLOCK", "the paid session must be restored, not the last notification");
            JsonSerializer.Deserialize<LockScreenTimeSyncPayload>(replay.PayloadJson!)!.SessionId.Should().Be(session);
            server.Stop();
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("PLAYER_MESSAGE", true)]
    [InlineData("EXTENSION_RESULT", true)]
    [InlineData("LOCK", false)]
    [InlineData("UNLOCK", false)]
    [InlineData("TIMESYNC", false)]
    [InlineData("PAUSE", false)]
    public void OnlyNotificationsAreTransient(string type, bool transient)
    {
        LockScreenIpcServer.IsTransientNotification(type).Should().Be(transient);
    }

    private static LockScreenIpcMessage Result(Guid session, string status, int minutes = 30) => new()
    {
        MessageType = "EXTENSION_RESULT",
        PayloadJson = JsonSerializer.Serialize(new ExtensionReviewNotificationDto { SessionId = session, Status = status, AdditionalMinutes = minutes })
    };

    [Fact]
    public void AnExtensionRequestThatCouldNotBeSent_IsShownToTheCustomer_EvenAfterTheSessionEnded()
    {
        var state = new LockScreenStateMachine();
        state.ApplyIpcMessage(Result(Guid.Empty, "NOT_SENT")).Should().BeTrue();
        state.NotificationMessage.Should().Contain("could not be sent").And.Contain("counter");
    }

    [Fact]
    public void ASentExtensionRequest_IsConfirmedForTheCurrentSessionOnly()
    {
        var state = new LockScreenStateMachine();
        var session = Guid.NewGuid();
        state.SetConnectionState(true);
        state.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "UNLOCK",
            PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload
            { SessionId = session, RemainingSeconds = 600, AllocatedDurationMinutes = 10, SessionStatus = "ACTIVE" })
        }).Should().BeTrue();

        state.ApplyIpcMessage(Result(Guid.NewGuid(), "REQUESTED")).Should().BeFalse("another session's result is ignored");
        state.ApplyIpcMessage(Result(session, "REQUESTED", 30)).Should().BeTrue();
        state.NotificationMessage.Should().Contain("+30 min").And.Contain("sent to the counter");
    }
}
