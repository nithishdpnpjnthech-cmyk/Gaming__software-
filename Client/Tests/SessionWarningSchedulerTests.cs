using System;
using System.Linq;
using FluentAssertions;
using GamingCafe.LockScreen.Services;
using Xunit;

namespace GamingCafe.Agent.Tests;

public sealed class SessionWarningSchedulerTests
{
    private static int?[] Run(SessionWarningScheduler s, Guid session, params int[] remaining) =>
        remaining.Select(r => s.Update(session, CompanionUiState.Active, r)).ToArray();

    [Fact]
    public void Default_schedule_warns_once_at_15_10_5_4_3_2_and_1_minutes()
    {
        var s = new SessionWarningScheduler();
        var session = Guid.NewGuid();
        var fired = Enumerable.Range(0, 1000).Select(i => s.Update(session, CompanionUiState.Active, 1000 - i)).Where(m => m != null).ToList();
        fired.Should().Equal(15, 10, 5, 4, 3, 2, 1);
    }

    [Fact]
    public void An_extension_rearms_the_warnings_above_the_new_remaining_time()
    {
        var s = new SessionWarningScheduler();
        var session = Guid.NewGuid();
        Run(s, session, 302, 300, 299).Should().Equal(null, 5, null);
        // +15 minutes: 20 minutes left -> 15, 10 and 5 are announced again when crossed.
        Run(s, session, 1199, 900, 600, 300).Should().Equal(null, 15, 10, 5);
    }

    [Fact]
    public void A_restart_in_the_middle_does_not_replay_old_warnings_and_a_jump_shows_only_the_most_urgent()
    {
        var s = new SessionWarningScheduler();
        var session = Guid.NewGuid();
        s.Update(session, CompanionUiState.Active, 430).Should().BeNull("15, 10 and 5 already passed before the restart");
        s.Update(session, CompanionUiState.Active, 240).Should().Be(4);
        s.Update(session, CompanionUiState.Active, 50).Should().Be(1, "3, 2 and 1 crossed at once: only 1 minute is shown");
        s.Update(session, CompanionUiState.Active, 49).Should().BeNull();
    }

    [Fact]
    public void Paused_locked_or_another_session_shows_nothing_and_admin_schedule_is_used()
    {
        var s = new SessionWarningScheduler();
        s.Configure([30, 2]);
        var session = Guid.NewGuid();
        s.Update(session, CompanionUiState.Paused, 1700).Should().BeNull();
        Run(s, session, 1801, 1800, 600, 300, 121, 120).Should().Equal(null, 30, null, null, null, 2);
        s.Update(Guid.NewGuid(), CompanionUiState.Active, 1801).Should().BeNull("a new session starts clean");
        s.Update(session, CompanionUiState.Locked, 10).Should().BeNull();
    }

    [Theory]
    [InlineData("TopRight", 1904, 16)]
    [InlineData("TopLeft", 16, 16)]
    [InlineData("BottomLeft", 16, 964)]
    [InlineData("BottomRight", 1904, 964)]
    public void Hud_goes_to_the_admin_corner(string corner, double left, double top)
    {
        var (l, t) = HudPlacement.Resolve(corner, (0, 0, 2200, 1080), 280, 100);
        (l, t).Should().Be((left, top));
    }

    [Fact]
    public void A_dragged_hud_stays_inside_the_screen()
    {
        HudPlacement.Resolve("TopRight", (0, 0, 1920, 1040), 300, 100, (1800, -50)).Should().Be((1620, 0));
        HudPlacement.Resolve("TopRight", (0, 0, 1920, 1040), 300, 100, (400, 500)).Should().Be((400, 500));
    }

    [Theory]
    [InlineData("Ctrl+Shift+G", 0x6u, (uint)'G')]
    [InlineData("Alt+F9", 0x1u, 0x78u)]
    [InlineData("Win+Ctrl+5", 0xAu, (uint)'5')]
    public void Shortcuts_translate_to_windows_hotkeys(string shortcut, uint modifiers, uint key)
    {
        GlobalHotkey.TryTranslate(shortcut, out var m, out var k).Should().BeTrue();
        (m, k).Should().Be((modifiers, key));
        GlobalHotkey.TryTranslate("G", out _, out _).Should().BeFalse();
    }
}
