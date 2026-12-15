using System.IO;
using System.Text.Json;
using FluentAssertions;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Agent.Tests;

public class CounterMessageTests
{
    private long _now = 1_000_000;

    private LockScreenStateMachine Screen()
    {
        var screen = new LockScreenStateMachine("PC-MSG", () => _now);
        screen.SetConnectionState(true);
        return screen;
    }

    private static bool Send(LockScreenStateMachine screen, string text, Guid? commandId = null) =>
        screen.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "PLAYER_MESSAGE",
            PayloadJson = JsonSerializer.Serialize(new { commandId, message = text })
        });

    private static void Apply(LockScreenStateMachine screen, string type, object? payload = null) =>
        screen.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = type,
            PayloadJson = payload == null ? null : JsonSerializer.Serialize(payload)
        });

    private static LockScreenTimeSyncPayload Session(string status = "ACTIVE") => new()
    {
        SessionId = Guid.NewGuid(), CustomerName = "Player", RemainingSeconds = 600, SessionStatus = status
    };

    [Fact]
    public void MessageOnALockedStation_SurvivesTheRepeatedStateSync()
    {
        var screen = Screen();
        Send(screen, "Please come to the counter").Should().BeTrue();

        Apply(screen, "LOCK", new { reason = "No active session" });

        screen.CounterMessage.Should().Be("Please come to the counter");
    }

    [Fact]
    public void Message_ExpiresAfterItsDisplayTime_AndCanBeDismissed()
    {
        var screen = Screen();
        Send(screen, "Closing in 30 minutes");
        _now += (long)LockScreenStateMachine.CounterMessageDuration.TotalMilliseconds - 1;
        screen.CounterMessage.Should().NotBeNull();
        _now += 2;
        screen.CounterMessage.Should().BeNull();

        Send(screen, "Second message");
        screen.DismissCounterMessage();
        screen.CounterMessage.Should().BeNull();
    }

    [Fact]
    public void RetriedCommand_DoesNotShowTheSameMessageTwice()
    {
        var screen = Screen();
        var id = Guid.NewGuid();
        Send(screen, "Your order is ready", id);
        var shown = screen.CounterMessageSequence;
        screen.DismissCounterMessage();

        Send(screen, "Your order is ready", id).Should().BeTrue("it was already delivered");

        screen.CounterMessageSequence.Should().Be(shown);
        screen.CounterMessage.Should().BeNull("a dismissed message does not come back on a retry");
    }

    [Fact]
    public void Message_IsNotKeptForTheNextCustomer_WhenASessionEnds()
    {
        var screen = Screen();
        Apply(screen, "UNLOCK", Session());
        Send(screen, "Private note for this player");

        Apply(screen, "LOCK", new { reason = "No active session" });

        screen.CounterMessage.Should().BeNull();
    }

    [Fact]
    public void Message_IsRejected_WhenTheScreenCannotShowIt()
    {
        var screen = Screen();
        Apply(screen, "MAINTENANCE_MODE", new MaintenanceState(DateTimeOffset.UtcNow.AddMinutes(10)));

        Send(screen, "Hello").Should().BeFalse();
    }

    [Fact]
    public void MessageText_IsPlainAndBounded()
    {
        var screen = Screen();
        Send(screen, "<Button/>\r\n" + new string('x', 900));

        screen.CounterMessage.Should().StartWith("<Button/>").And.NotContain("\n");
        screen.CounterMessage!.Length.Should().Be(500);
    }
}

public class KioskFocusPolicyTests
{
    [Fact]
    public void WithoutADialog_TheKioskTakesTheForeground() =>
        KioskFocusPolicy.Decide(dialogOpen: false, foregroundIsOurs: false).Should().Be(KioskFocusAction.ActivateKiosk);

    [Fact]
    public void WhileTypingInAKioskDialog_NothingIsActivated() =>
        // Activating the kiosk window here moved the keyboard from the password box to the button behind it.
        KioskFocusPolicy.Decide(dialogOpen: true, foregroundIsOurs: true).Should().Be(KioskFocusAction.LeaveAlone);

    [Fact]
    public void IfAnotherProgramTakesTheForeground_TheDialogIsBroughtBack() =>
        KioskFocusPolicy.Decide(dialogOpen: true, foregroundIsOurs: false).Should().Be(KioskFocusAction.ActivateDialog);

    [Fact]
    public void TheKioskWindow_UsesTheFocusPolicy()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Client", "LockScreen", "MainWindow.xaml.cs")))
            directory = directory.Parent;
        var source = File.ReadAllText(Path.Combine(directory!.FullName, "Client", "LockScreen", "MainWindow.xaml.cs"));
        var refresh = source[source.IndexOf("private void RefreshUi()", StringComparison.Ordinal)..source.IndexOf("private void HoldForeground()", StringComparison.Ordinal)];

        refresh.Should().Contain("HoldForeground()").And.NotContain("Activate();");
    }
}

public class ExtensionRequestScreenTests
{
    private long _now = 500_000;
    private readonly Guid _session = Guid.NewGuid();

    private LockScreenStateMachine Playing()
    {
        var screen = new LockScreenStateMachine("PC-EXT", () => _now);
        screen.SetConnectionState(true);
        Apply(screen, "UNLOCK", new LockScreenTimeSyncPayload
        {
            SessionId = _session, CustomerName = "Player", RemainingSeconds = 600, SessionStatus = "ACTIVE"
        });
        return screen;
    }

    private static void Apply(LockScreenStateMachine screen, string type, object payload) =>
        screen.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = type, PayloadJson = JsonSerializer.Serialize(payload) });

    private void Result(LockScreenStateMachine screen, string status) =>
        Apply(screen, "EXTENSION_RESULT", new ExtensionReviewNotificationDto { SessionId = _session, Status = status, AdditionalMinutes = 30 });

    [Theory]
    [InlineData("APPROVED", "approved")]
    [InlineData("REJECTED", "rejected")]
    [InlineData("NOT_SENT", "could not be sent")]
    public void TheCounterAnswer_IsAvailableToTheInGameDisplay_AndEndsThePendingState(string status, string text)
    {
        var screen = Playing();
        Result(screen, "REQUESTED");
        screen.ExtensionRequestPending.Should().BeTrue();
        screen.ExtensionNotice.Should().Contain("Waiting for approval");

        Result(screen, status);

        screen.ExtensionRequestPending.Should().BeFalse();
        screen.ExtensionNotice.Should().Contain(text);
    }

    [Fact]
    public void TheNotice_Disappears_ButThePendingRequestIsRemembered()
    {
        var screen = Playing();
        Result(screen, "REQUESTED");

        _now += (long)LockScreenStateMachine.ExtensionNoticeDuration.TotalMilliseconds + 1;

        screen.ExtensionNotice.Should().BeNull();
        screen.ExtensionRequestPending.Should().BeTrue();
    }

    [Fact]
    public void EndingTheSession_ClearsThePendingRequest()
    {
        var screen = Playing();
        Result(screen, "REQUESTED");

        Apply(screen, "LOCK", new { reason = "No active session" });

        screen.ExtensionRequestPending.Should().BeFalse();
    }
}
