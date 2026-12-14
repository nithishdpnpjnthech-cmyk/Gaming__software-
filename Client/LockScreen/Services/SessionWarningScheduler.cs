using System;
using System.Collections.Generic;
using System.Linq;

namespace GamingCafe.LockScreen.Services;

/// <summary>
/// Decides when a "N minutes left" warning appears. Each configured threshold fires once per session when the remaining time
/// crosses it; an extension that lifts the remaining time above a threshold re-arms it. After a Lock Screen restart (first sample
/// of a session), thresholds already passed count as shown, so the player does not get a burst of stale warnings. If several
/// thresholds are crossed at once (clock jump, resume), only the most urgent one is shown.
/// </summary>
public sealed class SessionWarningScheduler
{
    private int[] _minutes = [15, 10, 5, 4, 3, 2, 1];
    private readonly HashSet<int> _fired = new();
    private Guid _sessionId;
    private int? _previous;

    public IReadOnlyList<int> Thresholds => _minutes;

    public void Configure(IEnumerable<int>? minutes)
    {
        _minutes = (minutes ?? []).Where(m => m is >= 1 and <= 120).Distinct().OrderByDescending(m => m).ToArray();
        _fired.RemoveWhere(m => !_minutes.Contains(m));
    }

    /// <returns>The threshold (minutes) to announce now, or null.</returns>
    public int? Update(Guid sessionId, CompanionUiState state, int remainingSeconds)
    {
        if (sessionId == Guid.Empty || state is CompanionUiState.Locked or CompanionUiState.Expired or CompanionUiState.Maintenance)
        {
            _sessionId = Guid.Empty; _previous = null; _fired.Clear();
            return null;
        }
        if (sessionId != _sessionId)
        {
            _sessionId = sessionId; _previous = null; _fired.Clear();
        }
        if (state != CompanionUiState.Active || remainingSeconds <= 0)
        {
            _previous = null; // paused: no warnings; the next sample re-evaluates without a burst
            return null;
        }

        // Extension (or a correction from the server): thresholds above the new remaining time are armed again.
        _fired.RemoveWhere(m => remainingSeconds > m * 60);

        var due = _minutes.Where(m => remainingSeconds <= m * 60 && !_fired.Contains(m)).ToList();
        var first = _previous is null;
        _previous = remainingSeconds;
        if (due.Count == 0) return null;
        foreach (var m in due) _fired.Add(m);
        if (first)
        {
            // Started (or restarted) below some thresholds: announce only one that is happening right now (within a minute).
            var current = due.Min();
            return remainingSeconds > (current * 60) - 60 ? current : null;
        }
        return due.Min();
    }
}

/// <summary>Where the floating timer goes: the Admin's corner, or where the player dragged it (kept inside the screen).</summary>
public static class HudPlacement
{
    public const double Margin = 16;

    public static (double Left, double Top) Resolve(string corner, (double Left, double Top, double Right, double Bottom) workArea,
        double width, double height, (double Left, double Top)? dragged = null)
    {
        if (dragged is { } d && !double.IsNaN(d.Left) && !double.IsNaN(d.Top))
            return (Math.Clamp(d.Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - width)),
                    Math.Clamp(d.Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - height)));
        var left = corner is "TopLeft" or "BottomLeft" ? workArea.Left + Margin : workArea.Right - width - Margin;
        var top = corner is "BottomLeft" or "BottomRight" ? workArea.Bottom - height - Margin : workArea.Top + Margin;
        return (left, top);
    }
}
