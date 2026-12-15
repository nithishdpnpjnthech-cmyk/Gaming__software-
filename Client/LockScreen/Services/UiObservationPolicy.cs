namespace GamingCafe.LockScreen.Services;

/// <summary>Reports only the companion window state that can actually be observed.</summary>
public static class UiObservationPolicy
{
    public static string Evaluate(CompanionUiState state, bool loaded, bool windowVisible,
        bool lockPanelVisible, bool hudVisible, bool maximized, bool topmost)
    {
        if (!loaded) return "UNKNOWN";
        if (state is CompanionUiState.Locked or CompanionUiState.Expired or CompanionUiState.Paused)
            return windowVisible && lockPanelVisible && maximized && topmost ? "LOCKED" : "UNKNOWN";
        if (state == CompanionUiState.Active)
            return !windowVisible && !lockPanelVisible && hudVisible ? "UNLOCKED" : "UNKNOWN";
        return "UNKNOWN";
    }
}
