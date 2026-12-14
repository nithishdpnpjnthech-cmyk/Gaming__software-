using System.IO;
using System.Text.Json;
using FluentAssertions;
using GamingCafe.LockScreen.Services;
using GamingCafe.LockScreen.ViewModels;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public class BatchCUiAndKioskTests
{
    [Theory]
    [InlineData(CompanionUiState.Locked, false, false, AgentBackendConnectionState.Unavailable, false, false, false, LockScreenScreenState.Starting)]
    [InlineData(CompanionUiState.Locked, false, true, AgentBackendConnectionState.Unavailable, false, false, false, LockScreenScreenState.ServerDisconnected)]
    [InlineData(CompanionUiState.Locked, true, true, AgentBackendConnectionState.Connected, false, true, false, LockScreenScreenState.Updating)]
    [InlineData(CompanionUiState.Locked, true, true, AgentBackendConnectionState.Connected, false, false, true, LockScreenScreenState.RecoveryRequired)]
    [InlineData(CompanionUiState.Maintenance, true, true, AgentBackendConnectionState.Connected, false, false, false, LockScreenScreenState.Maintenance)]
    [InlineData(CompanionUiState.Paused, true, true, AgentBackendConnectionState.Connected, false, false, false, LockScreenScreenState.Paused)]
    [InlineData(CompanionUiState.Expired, true, true, AgentBackendConnectionState.Connected, false, false, false, LockScreenScreenState.Expired)]
    [InlineData(CompanionUiState.Locked, true, true, AgentBackendConnectionState.Connected, true, false, false, LockScreenScreenState.AdminLock)]
    [InlineData(CompanionUiState.Locked, true, true, AgentBackendConnectionState.Connecting, false, false, false, LockScreenScreenState.Connecting)]
    [InlineData(CompanionUiState.Locked, true, true, AgentBackendConnectionState.Disconnected, false, false, false, LockScreenScreenState.ServerDisconnected)]
    public void DashboardViewModel_ResolvesLockScreenStatesCleanlyWithoutTechnicalDetails(
        CompanionUiState uiState,
        bool ipcConnected,
        bool hadIpcOnce,
        AgentBackendConnectionState backendState,
        bool adminLock,
        bool updating,
        bool recovery,
        LockScreenScreenState expected)
    {
        var approved = new DeviceEnrollmentSnapshot(RegistrationStatuses.Approved, CredentialStatuses.Active, true);
        var presentation = DashboardViewModel.ResolveScreenPresentation(
            uiState, ipcConnected, hadIpcOnce, backendState, approved, adminLock, updating, recovery, "Player One", false);

        presentation.ScreenState.Should().Be(expected);
        presentation.GuidanceText.Should().NotBeNullOrWhiteSpace();
        presentation.GuidanceText.Should().NotContain("Exception");
        presentation.GuidanceText.Should().NotContain("127.0.0.1");
    }

    [Fact]
    public void DashboardViewModel_ResolvesApprovalRevokedGuestAndAvailableStates()
    {
        var pending = new DeviceEnrollmentSnapshot(RegistrationStatuses.Pending, CredentialStatuses.Pending, true);
        DashboardViewModel.ResolveScreenPresentation(
            CompanionUiState.Locked, true, true, AgentBackendConnectionState.Connected, pending, false, false, false, "No Active Session", false)
            .ScreenState.Should().Be(LockScreenScreenState.AwaitingApproval);

        var revoked = new DeviceEnrollmentSnapshot(RegistrationStatuses.Revoked, CredentialStatuses.Revoked, true);
        DashboardViewModel.ResolveScreenPresentation(
            CompanionUiState.Locked, true, true, AgentBackendConnectionState.Connected, revoked, false, false, false, "No Active Session", false)
            .ScreenState.Should().Be(LockScreenScreenState.Revoked);

        var approved = new DeviceEnrollmentSnapshot(RegistrationStatuses.Approved, CredentialStatuses.Active, true);
        DashboardViewModel.ResolveScreenPresentation(
            CompanionUiState.Locked, true, true, AgentBackendConnectionState.Connected, approved, false, false, false, "No Active Session", false)
            .ScreenState.Should().Be(LockScreenScreenState.AvailablePc);

        DashboardViewModel.ResolveScreenPresentation(
            CompanionUiState.Locked, true, true, AgentBackendConnectionState.Connected, approved, false, false, false, "No Active Session", true)
            .ScreenState.Should().Be(LockScreenScreenState.CustomerLogin);

        DashboardViewModel.ResolveScreenPresentation(
            CompanionUiState.Active, true, true, AgentBackendConnectionState.Connected, approved, false, false, false, "Guest #14", false)
            .ScreenState.Should().Be(LockScreenScreenState.GuestSession);
    }

    [Fact]
    public void DashboardViewModel_FiltersSearchCategoryFavoritesRecentAndInstalledStatus()
    {
        var dir = Directory.CreateTempSubdirectory("gcms-prefs-");
        try
        {
            var prefs = new PlayerPreferencesStore(Path.Combine(dir.FullName, "prefs.json"));
            var vm = new DashboardViewModel(prefs);

            var installedId = Guid.NewGuid();
            var missingId = Guid.NewGuid();
            var csId = Guid.NewGuid();
            var catalog = new ApprovedStandaloneGameCatalog(path => path.Contains("valorant.exe", StringComparison.OrdinalIgnoreCase));
            catalog.Replace([
                new ApprovedGameLaunchDto { GameId = installedId, Title = "Valorant", Category = "FPS", Publisher = "Riot", ExecutablePath = @"C:\Games\valorant.exe" },
                new ApprovedGameLaunchDto { GameId = missingId, Title = "Apex Legends", Category = "FPS", Publisher = "EA", ExecutablePath = @"C:\Games\apex.exe" },
                new ApprovedGameLaunchDto { GameId = csId, Title = "Dota 2", Category = "MOBA", Publisher = "Valve", ExecutablePath = @"C:\Games\dota2.exe" }
            ]);

            var entries = catalog.List();
            entries.Should().Contain(e => e.GameId == installedId && e.IsInstalled);
            entries.Should().Contain(e => e.GameId == missingId && !e.IsInstalled);

            vm.BuildCategoryTabs(entries).Should().ContainInOrder("All", "Favorites", "Recent", "FPS", "MOBA");

            vm.ToggleFavorite(csId).Should().BeTrue();
            vm.RecordGameLaunched(missingId);

            vm.SelectedCategory = "Favorites";
            vm.FilterGames(entries).Select(g => g.Title).Should().Equal("Dota 2");

            vm.SelectedCategory = "Recent";
            vm.FilterGames(entries).Select(g => g.Title).Should().Equal("Apex Legends");

            vm.SelectedCategory = "FPS";
            vm.SearchQuery = "valor";
            vm.FilterGames(entries).Select(g => g.Title).Should().Equal("Valorant");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void MultiMonitorOverlayManager_TargetsSecondaryMonitorsOnlyWhenLocked()
    {
        var monitors = new[]
        {
            new DisplayMonitorBounds(@"\\.\DISPLAY1", true, 0, 0, 1920, 1080),
            new DisplayMonitorBounds(@"\\.\DISPLAY2", false, 1920, 0, 1920, 1080),
            new DisplayMonitorBounds(@"\\.\DISPLAY3", false, -1280, 0, 1280, 1024)
        };

        var lockedTargets = MultiMonitorOverlayManager.GetTargetSecondaryMonitors(monitors, requiresLockOverlay: true);
        lockedTargets.Select(m => m.DeviceName).Should().Equal(@"\\.\DISPLAY2", @"\\.\DISPLAY3");

        MultiMonitorOverlayManager.GetTargetSecondaryMonitors(monitors, requiresLockOverlay: false).Should().BeEmpty();
    }

    [Fact]
    public void LockScreenStateMachine_HandlesUpdateAndRecoveryFlags()
    {
        var sm = new LockScreenStateMachine("PC-10");
        sm.SetConnectionState(true);

        sm.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "UPDATE_STATUS",
            PayloadJson = JsonSerializer.Serialize(new { isUpdating = true })
        }).Should().BeTrue();
        sm.IsUpdating.Should().BeTrue();

        sm.ApplyIpcMessage(new LockScreenIpcMessage
        {
            MessageType = "RECOVERY_STATUS",
            PayloadJson = JsonSerializer.Serialize(new { recoveryRequired = true })
        }).Should().BeTrue();
        sm.IsRecoveryRequired.Should().BeTrue();
    }
}
