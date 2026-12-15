using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Agent.Tests;

public sealed class TimerSettingsSyncTests
{
    private sealed class FakeApi : IApiClient
    {
        public TimerSettingsDto? Next;
        public Task<ServerHealthResponseDto?> TestConnectionAsync(string baseUrl, CancellationToken ct = default) => Task.FromResult<ServerHealthResponseDto?>(null);
        public Task<DeviceRegistrationResponseDto?> RegisterDeviceAsync(DeviceRegistrationRequestDto req, CancellationToken ct = default) => Task.FromResult<DeviceRegistrationResponseDto?>(null);
        public Task<DeviceApprovalStatusDto?> PollApprovalStatusAsync(Guid deviceId, string deviceCode, CancellationToken ct = default) => Task.FromResult<DeviceApprovalStatusDto?>(null);
        public Task<DeviceAuthChallengeResponseDto?> RequestChallengeAsync(Guid deviceId, string deviceCode, string thumbprint, CancellationToken ct = default) => Task.FromResult<DeviceAuthChallengeResponseDto?>(null);
        public Task<bool> AcknowledgeCommandAsync(CommandAckDto ack, string token, CancellationToken ct = default) => Task.FromResult(true);
        public Task<List<ApprovedGameLaunchDto>?> GetApprovedGamesAsync(string token, CancellationToken ct = default) => Task.FromResult<List<ApprovedGameLaunchDto>?>(null);
        public Task<DeviceAuthResponseDto?> AuthenticateDeviceAsync(DeviceAuthRequestDto req, CancellationToken ct = default) => Task.FromResult<DeviceAuthResponseDto?>(null);
        public Task<TimerSettingsDto?> GetTimerSettingsAsync(string token, CancellationToken ct = default) => Task.FromResult(Next);
    }

    private static string TempDir() => Directory.CreateTempSubdirectory("gcms-timer-").FullName;

    [Fact]
    public async Task Server_settings_are_saved_published_once_and_survive_a_restart_without_a_connection()
    {
        var dir = TempDir();
        try
        {
            var published = new List<(string Type, object? Payload)>();
            var api = new FakeApi { Next = new TimerSettingsDto { WarningMinutes = [20, 2], HudPosition = "BottomLeft", HudShortcut = "Alt+F9" } };
            var sync = new TimerSettingsSync(api, (t, p) => { published.Add((t, p)); return Task.CompletedTask; }, dir);
            await sync.PublishCachedAsync();                       // nothing saved yet: defaults
            published.Should().ContainSingle().Which.Type.Should().Be("TIMER_SETTINGS");
            await sync.RefreshAsync("device-jwt");
            await sync.RefreshAsync("device-jwt");                 // unchanged: not published again
            published.Should().HaveCount(2);
            ((TimerSettingsDto)published[1].Payload!).WarningMinutes.Should().Equal(20, 2);

            // Agent restarts while the server is unreachable: the saved copy is used.
            var offline = new FakeApi { Next = null };
            var restarted = new List<object?>();
            var again = new TimerSettingsSync(offline, (_, p) => { restarted.Add(p); return Task.CompletedTask; }, dir);
            await again.PublishCachedAsync();
            await again.RefreshAsync("device-jwt");                // fetch fails: last known settings stay
            again.Current.HudPosition.Should().Be("BottomLeft");
            again.Current.HudShortcut.Should().Be("Alt+F9");
            restarted.Should().ContainSingle();
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public async Task A_pushed_change_is_applied_and_a_damaged_file_falls_back_to_defaults()
    {
        var dir = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "timer-settings.json"), "{broken");
            var published = new List<object?>();
            var sync = new TimerSettingsSync(new FakeApi(), (_, p) => { published.Add(p); return Task.CompletedTask; }, dir);
            await sync.PublishCachedAsync();
            sync.Current.WarningMinutes.Should().Equal(15, 10, 5, 4, 3, 2, 1);
            await sync.ApplyAsync(new TimerSettingsDto { HudOpacity = 0.6 });
            sync.Current.HudOpacity.Should().Be(0.6);
            published.Should().HaveCount(2);
            File.ReadAllText(Path.Combine(dir, "timer-settings.json")).Should().Contain("0.6");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
