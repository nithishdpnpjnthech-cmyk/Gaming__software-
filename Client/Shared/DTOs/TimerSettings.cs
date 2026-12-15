using System;
using System.Collections.Generic;
using System.Linq;

namespace GamingCafe.Shared.DTOs;

/// <summary>
/// Gamer PC timer and warning settings, chosen by the Admin and synchronised to every station (Agent → Lock Screen).
/// Stored as one JSON system setting (<see cref="TimerSettingsRules.SettingKey"/>).
/// </summary>
public sealed class TimerSettingsDto
{
    /// <summary>Minutes before the end at which a warning popup appears (each once per session; re-armed after an extension).</summary>
    public List<int> WarningMinutes { get; set; } = [15, 10, 5, 4, 3, 2, 1];
    /// <summary>How long a warning popup stays on screen.</summary>
    public int WarningDisplaySeconds { get; set; } = 8;
    /// <summary>Show the floating timer automatically when gaming starts.</summary>
    public bool HudAutoShow { get; set; } = true;
    /// <summary>Start the floating timer in its expanded form.</summary>
    public bool HudStartExpanded { get; set; }
    /// <summary>Keyboard shortcut that shows or hides the floating timer, e.g. "Ctrl+Shift+G".</summary>
    public string HudShortcut { get; set; } = "Ctrl+Shift+G";
    /// <summary>Default corner: TopRight, TopLeft, BottomRight or BottomLeft (a player may drag it elsewhere).</summary>
    public string HudPosition { get; set; } = "TopRight";
    /// <summary>Opacity of the floating timer, 0.4 to 1.</summary>
    public double HudOpacity { get; set; } = 0.94;
}

public static class TimerSettingsRules
{
    public const string SettingKey = "timer.settings";
    public static readonly string[] Positions = ["TopRight", "TopLeft", "BottomRight", "BottomLeft"];
    private static readonly string[] Modifiers = ["Ctrl", "Alt", "Shift", "Win"];

    /// <summary>Returns the first problem, or null when the settings are acceptable.</summary>
    public static string? Validate(TimerSettingsDto? settings)
    {
        if (settings is null) return "Settings are required.";
        if (settings.WarningMinutes is null || settings.WarningMinutes.Count > 12) return "Choose at most 12 warning times.";
        if (settings.WarningMinutes.Any(m => m is < 1 or > 120)) return "Warning times must be between 1 and 120 minutes.";
        if (settings.WarningMinutes.Distinct().Count() != settings.WarningMinutes.Count) return "Warning times must not repeat.";
        if (settings.WarningDisplaySeconds is < 3 or > 60) return "Warnings must stay on screen for 3 to 60 seconds.";
        if (!Positions.Contains(settings.HudPosition, StringComparer.Ordinal)) return "Position must be TopRight, TopLeft, BottomRight or BottomLeft.";
        if (double.IsNaN(settings.HudOpacity) || settings.HudOpacity is < 0.4 or > 1.0) return "Opacity must be between 0.4 and 1.";
        if (!TryParseShortcut(settings.HudShortcut, out _, out _)) return "The shortcut must be one or more of Ctrl, Alt, Shift or Win plus a letter, digit or F1-F12 (for example Ctrl+Shift+G).";
        return null;
    }

    /// <summary>A copy that is always usable: invalid values fall back to the defaults, warnings sorted from the earliest.</summary>
    public static TimerSettingsDto Normalize(TimerSettingsDto? settings)
    {
        var defaults = new TimerSettingsDto();
        if (settings is null) return defaults;
        var minutes = (settings.WarningMinutes ?? []).Where(m => m is >= 1 and <= 120).Distinct().OrderByDescending(m => m).Take(12).ToList();
        return new TimerSettingsDto
        {
            WarningMinutes = settings.WarningMinutes is null ? defaults.WarningMinutes : minutes,
            WarningDisplaySeconds = settings.WarningDisplaySeconds is >= 3 and <= 60 ? settings.WarningDisplaySeconds : defaults.WarningDisplaySeconds,
            HudAutoShow = settings.HudAutoShow,
            HudStartExpanded = settings.HudStartExpanded,
            HudShortcut = TryParseShortcut(settings.HudShortcut, out _, out _) ? settings.HudShortcut.Trim() : defaults.HudShortcut,
            HudPosition = Positions.Contains(settings.HudPosition, StringComparer.Ordinal) ? settings.HudPosition : defaults.HudPosition,
            HudOpacity = !double.IsNaN(settings.HudOpacity) && settings.HudOpacity is >= 0.4 and <= 1.0 ? settings.HudOpacity : defaults.HudOpacity,
        };
    }

    /// <summary>
    /// Parses "Ctrl+Shift+G" into modifier names and the key (A-Z, 0-9 or F1-F12). At least one modifier is required, so a plain
    /// key typed in a game never toggles the timer.
    /// </summary>
    public static bool TryParseShortcut(string? shortcut, out IReadOnlyList<string> modifiers, out string key)
    {
        modifiers = [];
        key = string.Empty;
        if (string.IsNullOrWhiteSpace(shortcut) || shortcut.Length > 40) return false;
        var parts = shortcut.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return false;
        var mods = new List<string>();
        foreach (var part in parts[..^1])
        {
            var match = Modifiers.FirstOrDefault(m => string.Equals(m, part, StringComparison.OrdinalIgnoreCase)
                || (m == "Ctrl" && string.Equals(part, "Control", StringComparison.OrdinalIgnoreCase)));
            if (match is null || mods.Contains(match)) return false;
            mods.Add(match);
        }
        var last = parts[^1].ToUpperInvariant();
        var validKey = last.Length == 1 && char.IsAsciiLetterOrDigit(last[0])
            || last.Length is 2 or 3 && last[0] == 'F' && int.TryParse(last[1..], out var f) && f is >= 1 and <= 12;
        if (!validKey) return false;
        modifiers = mods;
        key = last;
        return true;
    }
}
