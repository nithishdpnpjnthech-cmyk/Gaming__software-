using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

/// <summary>
/// One row per behaviour in Documentation/Production/SessionOrderingContract.md section 5. The real-SignalR
/// and PostgreSQL proof lives in Backend/Tests/IntegrationTests; these rows pin the acceptance rule itself so a
/// change to it cannot silently let an older state win.
///
/// Notation: "&lt;deviceRevision&gt; &lt;session&gt;#&lt;sessionRevision&gt; &lt;STATE&gt;", session S1/S2 or "-" for idle.
/// </summary>
public class SessionOrderingContractTests
{
    private static readonly Guid LocalDevice = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid BackendDevice = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid S1 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid S2 = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    private static (long Device, Guid? Session, long Revision, string State) Parse(string text)
    {
        var parts = text.Split(' ');
        var device = long.Parse(parts[0]);
        var sessionParts = parts[1].Split('#');
        Guid? session = sessionParts[0] switch { "S1" => S1, "S2" => S2, "-" => null, _ => throw new ArgumentException(text) };
        return (device, session, long.Parse(sessionParts[1]), parts[2]);
    }

    private static SessionOrderingStore.Snapshot? Record(string? text)
    {
        if (text is null) return null;
        var (device, session, revision, state) = Parse(text);
        return new SessionOrderingStore.Snapshot(1, LocalDevice, BackendDevice, device, session, revision, state);
    }

    private static OrderedSessionSnapshotDto Snapshot(string text)
    {
        var (device, session, revision, state) = Parse(text);
        return new OrderedSessionSnapshotDto
        {
            DeviceId = BackendDevice,
            DeviceRevision = device,
            SessionRevision = revision,
            Session = session is null ? null : new ClientSessionNotificationDto
            {
                DeviceId = BackendDevice, SessionId = session.Value, SessionStatus = state, RemainingSeconds = 600,
            },
        };
    }

    // label, record held by the Agent (null = none), snapshot just received, accepted?
    public static IEnumerable<object?[]> Scenarios() =>
    [
        ["first-snapshot-after-install", null, "12 S1#4 ACTIVE", true],
        ["exact-duplicate", "12 S1#4 ACTIVE", "12 S1#4 ACTIVE", true],
        ["exact-duplicate-idle", "13 -#0 IDLE", "13 -#0 IDLE", true],
        ["exact-duplicate-paused", "12 S1#4 PAUSED", "12 S1#4 PAUSED", true],
        ["newer-state-pause", "12 S1#4 ACTIVE", "13 S1#5 PAUSED", true],
        ["newer-state-resume", "13 S1#5 PAUSED", "14 S1#6 ACTIVE", true],

        // delayed events must not overwrite newer state
        ["delayed-pause-after-resume", "13 S1#5 ACTIVE", "12 S1#4 PAUSED", false],
        ["delayed-resume-after-pause", "12 S1#4 PAUSED", "11 S1#3 ACTIVE", false],
        ["delayed-start-after-completion", "14 -#0 IDLE", "13 S1#4 ACTIVE", false],
        ["delayed-start-at-the-completion-revision", "14 -#0 IDLE", "14 S1#4 ACTIVE", false],

        // extensions are ordered by the same counters
        ["extension-is-newer", "12 S1#4 ACTIVE", "13 S1#5 ACTIVE", true],
        ["extension-delayed-snapshot-from-before-it", "13 S1#5 ACTIVE", "12 S1#4 ACTIVE", false],
        ["extension-same-device-revision-lower-session-revision", "13 S1#5 ACTIVE", "13 S1#4 ACTIVE", false],

        // a transfer bumps both devices; the source reads idle at the higher revision
        ["transfer-away-is-newer", "12 S1#4 ACTIVE", "13 -#0 IDLE", true],
        ["transfer-away-delayed-snapshot-from-before-it", "13 -#0 IDLE", "12 S1#4 ACTIVE", false],
        ["transfer-back-is-newer", "13 -#0 IDLE", "15 S1#6 ACTIVE", true],
        ["transfer-back-with-an-obsolete-session-revision", "15 S1#6 ACTIVE", "16 S1#5 ACTIVE", false],

        // session revision orders only one session; the device revision orders everything else
        ["a-different-session-may-have-a-lower-number", "12 S1#9 ACTIVE", "13 S2#1 ACTIVE", true],

        // conflicting content at one revision is corrupt or forged, never "newer"
        ["same-revision-different-session", "12 S1#4 ACTIVE", "12 S2#1 ACTIVE", false],
        ["same-revision-different-state", "12 S1#4 ACTIVE", "12 S1#4 PAUSED", false],
        ["same-revision-session-vanished", "12 S1#4 ACTIVE", "12 -#0 IDLE", false],
        ["resume-must-bump-the-revision", "12 S1#4 PAUSED", "12 S1#4 ACTIVE", false],
    ];

    [Theory]
    [MemberData(nameof(Scenarios))]
    public void SnapshotAcceptance_FollowsTheContract(string label, string? held, string received, bool accepted)
    {
        AgentWorkerService.IsOrderingCompatible(Record(held), Snapshot(received)).Should().Be(accepted, label);
    }

    [Fact]
    public void ARejectedSnapshotCanNeverBeReplayedIntoAcceptance_ByRepeatingIt()
    {
        var held = Record("13 S1#5 ACTIVE");
        var stale = Snapshot("12 S1#4 PAUSED");

        for (var i = 0; i < 5; i++)
            AgentWorkerService.IsOrderingCompatible(held, stale).Should().BeFalse("rejection must not depend on how often the stale state arrives");
    }

    [Fact]
    public void TheOrderingRuleHasExactlyOneImplementation()
    {
        // An unused, weaker copy of the rule (it let PAUSED become ACTIVE at an unchanged revision) once lived in
        // SessionSyncService. Copies drift; only AgentWorkerService.IsOrderingCompatible may exist.
        var duplicates = typeof(AgentWorkerService).Assembly.GetTypes()
            .Where(t => t != typeof(AgentWorkerService))
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(m => m.Name is "IsOrderingCompatible" or "CanApplyCompletionLock" or "CanRetainTrustedSessionAfterRecoveryError")
            .Select(m => $"{m.DeclaringType!.FullName}.{m.Name}")
            .ToList();

        duplicates.Should().BeEmpty("the session-ordering rules must not be copied into other types");
    }

    private static SessionCompletionLockDto Lock(long deviceRevision, Guid? device = null) => new()
    {
        CommandId = Guid.NewGuid(),
        DeviceId = device ?? BackendDevice,
        SessionId = S1,
        DeviceRevision = deviceRevision,
        CommandType = "LOCK",
    };

    [Fact]
    public void CompletionLock_AppliesOnlyToTheExactRevisionItWasIssuedFor_WithNoSessionOnTheDevice()
    {
        // The session ended at device revision 14 and the device is idle: the lock applies.
        AgentWorkerService.CanApplyCompletionLock(Lock(14), Snapshot("14 -#0 IDLE")).Should().BeTrue();

        // A newer state exists (for example a new session started at 15): the late lock must lose.
        AgentWorkerService.CanApplyCompletionLock(Lock(14), Snapshot("15 S2#1 ACTIVE")).Should().BeFalse();
        AgentWorkerService.CanApplyCompletionLock(Lock(14), Snapshot("15 -#0 IDLE")).Should().BeFalse();

        // Even at the same revision, a session on the device means the PC must not be locked from this command.
        AgentWorkerService.CanApplyCompletionLock(Lock(14), Snapshot("14 S1#4 ACTIVE")).Should().BeFalse();

        // An older snapshot cannot prove the lock is still current.
        AgentWorkerService.CanApplyCompletionLock(Lock(14), Snapshot("13 -#0 IDLE")).Should().BeFalse();
    }

    [Fact]
    public void CompletionLock_IsRefusedForAnotherDevice_AnUnavailableSnapshot_AndMalformedCommands()
    {
        AgentWorkerService.CanApplyCompletionLock(Lock(14, device: Guid.NewGuid()), Snapshot("14 -#0 IDLE")).Should().BeFalse();

        var unavailable = Snapshot("14 -#0 IDLE");
        unavailable.TemporarilyUnavailable = true;
        AgentWorkerService.CanApplyCompletionLock(Lock(14), unavailable).Should().BeFalse("an outage is never evidence that the session ended");

        AgentWorkerService.CanApplyCompletionLock(Lock(0), Snapshot("0 -#0 IDLE")).Should().BeFalse("revision 0 is not a stamp");
        var noSession = new SessionCompletionLockDto { CommandId = Guid.NewGuid(), DeviceId = BackendDevice, SessionId = Guid.Empty, DeviceRevision = 14, CommandType = "LOCK" };
        AgentWorkerService.CanApplyCompletionLock(noSession, Snapshot("14 -#0 IDLE")).Should().BeFalse();
    }

    [Fact]
    public void RecoveryActions_ComeFromTheAuthoritativeStatusOnly()
    {
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "ACTIVE", RemainingSeconds = 5 }).Should().Be("UNLOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "ACTIVE", RemainingSeconds = 0 }).Should().Be("LOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "PAUSED", RemainingSeconds = 300 }).Should().Be("PAUSE");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "COMPLETED", RemainingSeconds = 300 }).Should().Be("LOCK");
        AgentWorkerService.GetRecoveryAction(new ClientSessionNotificationDto { SessionStatus = "CREATED", RemainingSeconds = 300 }).Should().Be("LOCK");
        AgentWorkerService.GetRecoveryAction(null).Should().Be("LOCK");
    }
}
