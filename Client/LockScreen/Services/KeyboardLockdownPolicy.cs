namespace GamingCafe.LockScreen.Services;

/// <summary>
/// Which keys the lock screen swallows while it is covering the desktop. Pure so it can be tested; the low-level
/// hook that applies it lives in <see cref="KeyboardLockdownHook"/>.
/// <para>
/// Only the combinations that would let a customer leave or hide the lock screen are blocked: the Windows keys
/// (Start, Win+anything), Alt+Tab, Alt+Esc, Ctrl+Esc (also covers Ctrl+Shift+Esc), Alt+F4 and Alt+Space (window menu).
/// Typing, the staff maintenance shortcuts (F12 based) and the Ctrl+Alt+Del screen are not touched: Ctrl+Alt+Del is
/// handled by Windows itself and is limited by the kiosk policy values instead.
/// </para>
/// </summary>
public static class KeyboardLockdownPolicy
{
    private const uint VkTab = 0x09;
    private const uint VkEscape = 0x1B;
    private const uint VkSpace = 0x20;
    private const uint VkF4 = 0x73;
    private const uint VkLWin = 0x5B;
    private const uint VkRWin = 0x5C;

    /// <summary>The screen covers the desktop only while locked or expired. During a session, a game owns the keyboard.</summary>
    public static bool IsEnforcing(CompanionUiState state) => state is CompanionUiState.Locked or CompanionUiState.Expired;

    public static bool ShouldBlock(uint virtualKey, bool altDown, bool ctrlDown)
    {
        if (virtualKey is VkLWin or VkRWin) return true;
        if (altDown && (virtualKey is VkTab or VkEscape or VkF4 or VkSpace)) return true;
        if (ctrlDown && virtualKey == VkEscape) return true;
        return false;
    }
}
