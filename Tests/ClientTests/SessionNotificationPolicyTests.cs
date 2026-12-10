using FluentAssertions;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;
using System.Text.Json;

namespace GamingCafe.Agent.Tests;

public sealed class SessionNotificationPolicyTests
{
    [Fact]
    public void ThresholdCrossings_AreTemporaryUntilFiveMinuteCountdown()
    {
        var policy = new SessionNotificationPolicy();
        var session = Guid.NewGuid();
        policy.Update(session, CompanionUiState.Active, 901, 0).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 900, 1_000).Should().Be(SessionNotificationMode.Warning15Minutes);
        policy.Update(session, CompanionUiState.Active, 899, 5_999).Should().Be(SessionNotificationMode.Warning15Minutes);
        policy.Update(session, CompanionUiState.Active, 898, 6_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 601, 7_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 599, 8_000).Should().Be(SessionNotificationMode.Warning10Minutes);
        policy.Update(session, CompanionUiState.Active, 598, 13_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 300, 14_000).Should().Be(SessionNotificationMode.Countdown);
        policy.Update(session, CompanionUiState.Active, 1, 900_000).Should().Be(SessionNotificationMode.Countdown);
        policy.Update(session, CompanionUiState.Expired, 0, 901_000).Should().Be(SessionNotificationMode.Hidden);
    }

    [Fact]
    public void ReconnectDuplicateSnapshotsAndLargeTimeJumps_DoNotRepeatWarnings()
    {
        var policy = new SessionNotificationPolicy();
        var session = Guid.NewGuid();
        policy.Update(session, CompanionUiState.Active, 250, 0).Should().Be(SessionNotificationMode.Countdown);
        policy.Update(session, CompanionUiState.Active, 250, 1_000).Should().Be(SessionNotificationMode.Countdown);
        policy.Update(session, CompanionUiState.Active, 950, 2_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 590, 3_000).Should().Be(SessionNotificationMode.Warning10Minutes);
        policy.Update(session, CompanionUiState.Active, 590, 8_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 589, 9_000).Should().Be(SessionNotificationMode.Hidden);
    }

    [Fact]
    public void PauseResumeAndExtensions_RearmOnlyCrossedThresholds()
    {
        var policy = new SessionNotificationPolicy();
        var session = Guid.NewGuid();
        policy.Update(session, CompanionUiState.Active, 901, 0);
        policy.Update(session, CompanionUiState.Active, 900, 1_000).Should().Be(SessionNotificationMode.Warning15Minutes);
        policy.Update(session, CompanionUiState.Paused, 895, 2_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 895, 3_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 950, 4_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 900, 5_000).Should().Be(SessionNotificationMode.Warning15Minutes);
        policy.Update(session, CompanionUiState.Active, 299, 6_000).Should().Be(SessionNotificationMode.Countdown);
        policy.Update(session, CompanionUiState.Paused, 299, 7_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 700, 8_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(session, CompanionUiState.Active, 600, 9_000).Should().Be(SessionNotificationMode.Warning10Minutes);
    }

    [Fact]
    public void NewSessionAndConfigurableDuration_AreIndependent()
    {
        var policy = new SessionNotificationPolicy(TimeSpan.FromSeconds(2));
        var first = Guid.NewGuid();
        policy.Update(first, CompanionUiState.Active, 900, 0).Should().Be(SessionNotificationMode.Warning15Minutes);
        policy.Update(first, CompanionUiState.Active, 899, 2_000).Should().Be(SessionNotificationMode.Hidden);
        policy.Update(Guid.NewGuid(), CompanionUiState.Active, 900, 3_000).Should().Be(SessionNotificationMode.Warning15Minutes);
        FluentActions.Invoking(() => new SessionNotificationPolicy(TimeSpan.Zero)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void RealCompanionSnapshots_DrivePresentationWithoutGrantingEntitlement()
    {
        long clock = 0;
        var state = new LockScreenStateMachine(monotonicMilliseconds: () => clock);
        var policy = new SessionNotificationPolicy();
        var id = Guid.NewGuid();
        LockScreenIpcMessage Message(string type, int remaining, string status) => new()
        {
            MessageType = type,
            PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload
            {
                SessionId = id, RemainingSeconds = remaining, SessionStatus = status,
                AllocatedDurationMinutes = 30
            })
        };
        SessionNotificationMode Present() => policy.Update(id, state.UiState, state.RemainingSeconds, clock);

        state.ApplyIpcMessage(Message("UNLOCK", 901, "ACTIVE")).Should().BeTrue();
        Present().Should().Be(SessionNotificationMode.Hidden);
        clock = 1_000;
        state.TickOneSecond();
        Present().Should().Be(SessionNotificationMode.Warning15Minutes);
        state.ApplyIpcMessage(Message("PAUSE", 900, "PAUSED")).Should().BeTrue();
        Present().Should().Be(SessionNotificationMode.Hidden);
        state.ApplyIpcMessage(Message("RESUME", 299, "ACTIVE")).Should().BeTrue();
        Present().Should().Be(SessionNotificationMode.Countdown);
        state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "LOCK" }).Should().BeTrue();
        Present().Should().Be(SessionNotificationMode.Hidden);
        state.UiState.Should().Be(CompanionUiState.Locked);
    }
}
