using System.Collections.Concurrent;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Xunit;

namespace GamingCafe.Api.Tests;

public sealed class TimerSettingsTests
{
    private sealed class MemorySettings : ISystemSettingsRepository
    {
        public readonly ConcurrentDictionary<string, string> Values = new();
        public Task<string?> GetSettingValueAsync(string key, CancellationToken ct = default) => Task.FromResult(Values.TryGetValue(key, out var v) ? v : null);
        public Task SetSettingValueAsync(string key, string jsonValue, Guid? updatedBy = null, CancellationToken ct = default) { Values[key] = jsonValue; return Task.CompletedTask; }
        public Task<Dictionary<string, string>> GetAllSettingsAsync(CancellationToken ct = default) => Task.FromResult(Values.ToDictionary());
    }

    [Fact]
    public void Defaults_WarnAt_15_10_5_4_3_2_1_Minutes_WithCtrlShiftG()
    {
        var d = new TimerSettingsDto();
        Assert.Equal([15, 10, 5, 4, 3, 2, 1], d.WarningMinutes);
        Assert.Equal("Ctrl+Shift+G", d.HudShortcut);
        Assert.Null(TimerSettingsRules.Validate(d));
    }

    [Theory]
    [InlineData("Ctrl+Shift+G", true)]
    [InlineData("control+alt+f9", true)]
    [InlineData("Win+5", true)]
    [InlineData("G", false)]               // a bare key would fire while typing in a game
    [InlineData("Ctrl+Ctrl+G", false)]
    [InlineData("Ctrl+Shift+Enter", false)]
    [InlineData("Ctrl+F13", false)]
    [InlineData("", false)]
    public void Shortcut_NeedsAModifierAndASimpleKey(string shortcut, bool valid) =>
        Assert.Equal(valid, TimerSettingsRules.TryParseShortcut(shortcut, out _, out _));

    [Fact]
    public void Validation_RejectsOutOfRangeOrRepeatedValues()
    {
        Assert.NotNull(TimerSettingsRules.Validate(new TimerSettingsDto { WarningMinutes = [0] }));
        Assert.NotNull(TimerSettingsRules.Validate(new TimerSettingsDto { WarningMinutes = [5, 5] }));
        Assert.NotNull(TimerSettingsRules.Validate(new TimerSettingsDto { WarningDisplaySeconds = 2 }));
        Assert.NotNull(TimerSettingsRules.Validate(new TimerSettingsDto { HudOpacity = 0.2 }));
        Assert.NotNull(TimerSettingsRules.Validate(new TimerSettingsDto { HudPosition = "Middle" }));
        Assert.Null(TimerSettingsRules.Validate(new TimerSettingsDto { WarningMinutes = [] })); // warnings may be switched off
    }

    [Fact]
    public async Task Saving_ValidSettings_StoresANormalizedCopy_AndInvalidOnesAreRefusedUnchanged()
    {
        var store = new MemorySettings();
        var service = new TimerSettingsService(store);
        var (saved, error) = await service.SaveAsync(new TimerSettingsDto { WarningMinutes = [2, 30, 10], HudPosition = "BottomLeft", HudOpacity = 0.7, HudShortcut = "Alt+F9" }, Guid.NewGuid());
        Assert.Null(error);
        Assert.Equal([30, 10, 2], saved!.WarningMinutes); // earliest first
        var read = await service.GetAsync();
        Assert.Equal(("BottomLeft", 0.7, "Alt+F9"), (read.HudPosition, read.HudOpacity, read.HudShortcut));

        var (refused, problem) = await service.SaveAsync(new TimerSettingsDto { HudShortcut = "G" }, Guid.NewGuid());
        Assert.Null(refused);
        Assert.Contains("shortcut", problem);
        Assert.Equal("Alt+F9", (await service.GetAsync()).HudShortcut);
    }

    [Fact]
    public async Task A_DamagedStoredValue_FallsBackToSafeDefaults()
    {
        var store = new MemorySettings();
        store.Values[TimerSettingsRules.SettingKey] = "{not json";
        Assert.Equal(new TimerSettingsDto().WarningMinutes, (await new TimerSettingsService(store).GetAsync()).WarningMinutes);
        store.Values[TimerSettingsRules.SettingKey] = """{"warningMinutes":[500,5],"hudOpacity":3,"hudShortcut":"Q"}""";
        var normalized = await new TimerSettingsService(store).GetAsync();
        Assert.Equal([5], normalized.WarningMinutes);
        Assert.Equal(0.94, normalized.HudOpacity);
        Assert.Equal("Ctrl+Shift+G", normalized.HudShortcut);
    }
}
