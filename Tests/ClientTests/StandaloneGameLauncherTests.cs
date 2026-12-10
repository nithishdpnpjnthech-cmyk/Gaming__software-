using System.Diagnostics;
using System.Text.Json;
using GamingCafe.LockScreen.Services;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Agent.Tests;

public sealed class StandaloneGameLauncherTests
{
    private sealed class Catalog(Guid approvedId, string? path) : IApprovedStandaloneGameCatalog
    {
        public string? FindExecutable(Guid id) => id == approvedId ? path : null;
    }

    private static LockScreenStateMachine ActiveSession()
    {
        var state = new LockScreenStateMachine();
        Assert.True(state.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "UNLOCK",
            PayloadJson = JsonSerializer.Serialize(new LockScreenTimeSyncPayload
            {
                SessionId = Guid.NewGuid(), SessionStatus = "ACTIVE", RemainingSeconds = 600, AllocatedDurationMinutes = 10
            })
        }));
        return state;
    }

    [Fact]
    public void ApprovedExecutableStartsWithoutShellOrCallerSuppliedArguments()
    {
        var id = Guid.NewGuid(); ProcessStartInfo? observed = null;
        var launcher = new StandaloneGameLauncher(ActiveSession(), new Catalog(id, @"C:\Games\My Game\game.exe"),
            _ => true, info => { observed = info; return true; });
        Assert.Equal(GameLaunchResult.Started, launcher.Launch(id));
        Assert.NotNull(observed);
        Assert.False(observed.UseShellExecute);
        Assert.Equal(@"C:\Games\My Game\game.exe", observed.FileName);
        Assert.Equal(@"C:\Games\My Game", observed.WorkingDirectory);
        Assert.Empty(observed.ArgumentList);
        Assert.True(string.IsNullOrEmpty(observed.Arguments));
        Assert.True(string.IsNullOrEmpty(observed.Verb));
    }

    [Fact]
    public void RequiresAnActiveSessionAndAnApprovedGame()
    {
        var id = Guid.NewGuid(); var invoked = false;
        var locked = new StandaloneGameLauncher(new LockScreenStateMachine(), new Catalog(id, @"C:\Games\game.exe"), _ => true, _ => { invoked = true; return true; });
        Assert.Equal(GameLaunchResult.NoActiveSession, locked.Launch(id));
        var active = new StandaloneGameLauncher(ActiveSession(), new Catalog(id, @"C:\Games\game.exe"), _ => true, _ => { invoked = true; return true; });
        Assert.Equal(GameLaunchResult.GameNotApproved, active.Launch(Guid.NewGuid()));
        Assert.False(invoked);
    }

    [Fact]
    public void PausingTheSessionPreventsFurtherLaunches()
    {
        var state = ActiveSession();
        var id = Guid.NewGuid();
        var launcher = new StandaloneGameLauncher(state, new Catalog(id, @"C:\Games\game.exe"), _ => true, _ => true);
        Assert.True(state.ApplyIpcMessage(new LockScreenIpcMessage { MessageType = "PAUSE" }));
        Assert.Equal(GameLaunchResult.NoActiveSession, launcher.Launch(id));
    }

    [Theory]
    [InlineData(@"game.exe")]
    [InlineData(@"\\server\share\game.exe")]
    [InlineData(@"C:\Games\script.bat")]
    [InlineData(@"C:\Games\game.exe --argument")]
    public void RejectsUnapprovedExecutableForms(string path)
    {
        var id = Guid.NewGuid();
        var launcher = new StandaloneGameLauncher(ActiveSession(), new Catalog(id, path), _ => true, _ => throw new InvalidOperationException());
        Assert.Equal(GameLaunchResult.InvalidExecutable, launcher.Launch(id));
    }

    [Fact]
    public void MissingFileAndFailedProcessAreReported()
    {
        var id = Guid.NewGuid(); var catalog = new Catalog(id, @"C:\Games\game.exe");
        Assert.Equal(GameLaunchResult.NotInstalled, new StandaloneGameLauncher(ActiveSession(), catalog, _ => false, _ => true).Launch(id));
        Assert.Equal(GameLaunchResult.StartFailed, new StandaloneGameLauncher(ActiveSession(), catalog, _ => true, _ => false).Launch(id));
    }

    [Fact]
    public void SyncedCatalogUsesOnlyApprovedArgumentsAsDiscreteProcessArguments()
    {
        var id = Guid.NewGuid();
        var catalog = new ApprovedStandaloneGameCatalog();
        catalog.Replace([new ApprovedGameLaunchDto
        {
            GameId = id, Title = "Approved local game", ExecutablePath = @"C:\\Games\\game.exe",
            WorkingDirectory = @"C:\\Games", LaunchArguments = ["-windowed", "--profile", "Player One"]
        }]);
        ProcessStartInfo? observed = null;

        var result = new StandaloneGameLauncher(ActiveSession(), catalog, _ => true, info => { observed = info; return true; }).Launch(id);

        Assert.Equal(GameLaunchResult.Started, result);
        Assert.NotNull(observed);
        Assert.Equal(["-windowed", "--profile", "Player One"], observed.ArgumentList);
        Assert.False(observed.UseShellExecute);
    }

    [Fact]
    public void InteractiveLibraryExposesOnlyLocallyValidAuthenticatedCatalogEntries()
    {
        var validId = Guid.NewGuid();
        var invalidId = Guid.NewGuid();
        var catalog = new ApprovedStandaloneGameCatalog();
        catalog.Replace([
            new ApprovedGameLaunchDto { GameId = validId, Title = "Arena Racer", ExecutablePath = @"C:\\Games\\racer.exe" },
            new ApprovedGameLaunchDto { GameId = invalidId, Title = "Network game", ExecutablePath = @"\\\\server\\share\\game.exe" }
        ]);

        var game = Assert.Single(catalog.List());
        Assert.Equal(validId, game.GameId);
        Assert.Equal("Arena Racer", game.Title);
        Assert.Null(catalog.FindLaunch(invalidId));
    }
}
