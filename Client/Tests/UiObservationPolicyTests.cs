using GamingCafe.LockScreen.Services;

namespace GamingCafe.Agent.Tests;

public sealed class UiObservationPolicyTests
{
    [Theory]
    [InlineData(CompanionUiState.Locked)]
    [InlineData(CompanionUiState.Paused)]
    [InlineData(CompanionUiState.Expired)]
    public void LockRequiresVisibleLoadedMaximizedTopmostOverlay(CompanionUiState state)
    {
        Assert.Equal("LOCKED", UiObservationPolicy.Evaluate(state, true, true, true, false, true, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(state, false, true, true, false, true, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(state, true, false, true, false, true, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(state, true, true, false, false, true, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(state, true, true, true, false, false, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(state, true, true, true, false, true, false));
    }

    [Fact]
    public void UnlockRequiresHiddenOverlayAndActiveHudState()
    {
        Assert.Equal("UNLOCKED", UiObservationPolicy.Evaluate(CompanionUiState.Active, true, false, false, true, false, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(CompanionUiState.Active, false, false, false, true, false, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(CompanionUiState.Active, true, true, false, true, false, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(CompanionUiState.Active, true, false, true, true, false, true));
        Assert.Equal("UNKNOWN", UiObservationPolicy.Evaluate(CompanionUiState.Maintenance, true, false, false, false, false, true));
    }
}
