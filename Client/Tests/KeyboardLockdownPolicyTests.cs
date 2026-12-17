using FluentAssertions;
using GamingCafe.LockScreen.Services;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class KeyboardLockdownPolicyTests
{
    private const uint Tab = 0x09, Esc = 0x1B, Space = 0x20, F4 = 0x73, F12 = 0x7B, LWin = 0x5B, RWin = 0x5C, A = 0x41;

    [Theory]
    [InlineData(LWin, false, false)]
    [InlineData(RWin, false, false)]
    [InlineData(Tab, true, false)]
    [InlineData(Esc, true, false)]
    [InlineData(F4, true, false)]
    [InlineData(Space, true, false)]
    [InlineData(Esc, false, true)]   // Ctrl+Esc, and Ctrl+Shift+Esc (Shift is not part of the decision)
    public void EscapeKeys_AreBlocked(uint key, bool alt, bool ctrl) =>
        KeyboardLockdownPolicy.ShouldBlock(key, alt, ctrl).Should().BeTrue();

    [Theory]
    [InlineData(A, false, false)]    // typing the user id and PIN
    [InlineData(A, true, false)]
    [InlineData(Tab, false, false)]  // Tab alone moves between the fields
    [InlineData(Esc, false, false)]
    [InlineData(F4, false, false)]
    [InlineData(Space, false, false)]
    [InlineData(F12, false, true)]   // staff maintenance shortcuts are F12 based and must keep working
    [InlineData(F12, true, true)]
    public void OrdinaryAndStaffKeys_AreNeverBlocked(uint key, bool alt, bool ctrl) =>
        KeyboardLockdownPolicy.ShouldBlock(key, alt, ctrl).Should().BeFalse();

    [Theory]
    [InlineData(CompanionUiState.Locked, true)]
    [InlineData(CompanionUiState.Expired, true)]
    [InlineData(CompanionUiState.Active, false)]       // a game owns the keyboard during a paid session
    [InlineData(CompanionUiState.Paused, false)]
    [InlineData(CompanionUiState.Maintenance, false)]  // staff are working on the PC
    public void OnlyTheCoveringStates_Enforce(CompanionUiState state, bool expected) =>
        KeyboardLockdownPolicy.IsEnforcing(state).Should().Be(expected);
}
