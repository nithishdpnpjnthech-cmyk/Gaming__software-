namespace GamingCafe.ClientAgent.LockScreen;

// A timeout is evidence of an unresponsive dispatcher, not proof of lock state.
internal sealed class UiWatchdogPolicy
{
    private int _timeouts;
    private readonly Queue<long> _restarts = new();

    internal bool ShouldRestart(UiProbeResult result, long nowMilliseconds)
    {
        if (result != UiProbeResult.TimedOut) { _timeouts = 0; return false; }
        if (++_timeouts < 3) return false;
        while (_restarts.Count > 0 && nowMilliseconds - _restarts.Peek() >= 900_000) _restarts.Dequeue();
        if (_restarts.Count >= 3 || (_restarts.Count > 0 && nowMilliseconds - _restarts.Last() < 60_000)) return false;
        _timeouts = 0;
        _restarts.Enqueue(nowMilliseconds);
        return true;
    }
}
