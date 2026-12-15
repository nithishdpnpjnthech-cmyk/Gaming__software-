using System;

namespace GamingCafe.LockScreen.Services;

public enum SessionNotificationMode { Hidden, Warning15Minutes, Warning10Minutes, Countdown }

/// <summary>
/// Presentation policy only. It consumes the companion's already-authoritative
/// remaining time; it never extends a session or controls access.
/// </summary>
public sealed class SessionNotificationPolicy
{
    private readonly long _warningDurationMs;
    private Guid _sessionId;
    private int? _previousSeconds;
    private bool _warned15;
    private bool _warned10;
    private long _warningUntil;
    private SessionNotificationMode _warning;

    public SessionNotificationPolicy(TimeSpan? warningDuration = null)
    {
        var duration = warningDuration ?? TimeSpan.FromSeconds(5);
        if (duration <= TimeSpan.Zero || duration > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(warningDuration));
        _warningDurationMs = (long)duration.TotalMilliseconds;
    }

    public SessionNotificationMode Update(Guid sessionId, CompanionUiState state, int remainingSeconds, long nowMilliseconds)
    {
        if (sessionId == Guid.Empty || state is CompanionUiState.Locked or CompanionUiState.Expired or CompanionUiState.Maintenance)
        {
            Reset();
            return SessionNotificationMode.Hidden;
        }
        if (sessionId != _sessionId)
        {
            Reset();
            _sessionId = sessionId;
        }
        if (state != CompanionUiState.Active || remainingSeconds <= 0)
        {
            _previousSeconds = null;
            _warning = SessionNotificationMode.Hidden;
            return SessionNotificationMode.Hidden;
        }

        var prior = _previousSeconds;
        if (prior.HasValue)
        {
            if (prior <= 900 && remainingSeconds > 900) _warned15 = false;
            if (prior <= 600 && remainingSeconds > 600) _warned10 = false;
        }
        else
        {
            // Pausing clears the previous sample. An extension while paused
            // must still re-arm thresholds above the new remaining time.
            if (remainingSeconds > 900) _warned15 = false;
            if (remainingSeconds > 600) _warned10 = false;
        }
        _previousSeconds = remainingSeconds;

        if (remainingSeconds <= 300)
        {
            _warned15 = _warned10 = true;
            _warning = SessionNotificationMode.Hidden;
            return SessionNotificationMode.Countdown;
        }

        var crossed10 = !_warned10 && (prior > 600 && remainingSeconds <= 600 || prior is null && remainingSeconds == 600);
        var crossed15 = !_warned15 && (prior > 900 && remainingSeconds <= 900 || prior is null && remainingSeconds == 900);
        if (crossed10 || crossed15)
        {
            if (remainingSeconds <= 900) _warned15 = true;
            if (remainingSeconds <= 600) _warned10 = true;
            _warning = crossed10 ? SessionNotificationMode.Warning10Minutes : SessionNotificationMode.Warning15Minutes;
            _warningUntil = nowMilliseconds + _warningDurationMs;
        }
        return _warning != SessionNotificationMode.Hidden && nowMilliseconds < _warningUntil
            ? _warning : SessionNotificationMode.Hidden;
    }

    private void Reset()
    {
        _sessionId = Guid.Empty;
        _previousSeconds = null;
        _warned15 = _warned10 = false;
        _warning = SessionNotificationMode.Hidden;
        _warningUntil = 0;
    }
}
