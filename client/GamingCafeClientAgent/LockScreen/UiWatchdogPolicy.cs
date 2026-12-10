namespace GamingCafe.ClientAgent.LockScreen;

// A timeout is evidence of an unresponsive dispatcher, not proof of lock state.
internal sealed class UiWatchdogPolicy
{
    private int _timeouts;
    private int _disconnected;
    private readonly Queue<long> _restarts = new();

    internal bool ShouldRestart(UiProbeResult result, long nowMilliseconds)
    {
        if (result == UiProbeResult.TimedOut)
        {
            _disconnected = 0;
            if (++_timeouts < 3) return false;
        }
        else if (result == UiProbeResult.Disconnected)
        {
            _timeouts = 0;
            // Give a newly launched companion time to connect before replacing
            // it. A continuously disconnected installed process cannot keep
            // the customer desktop protected and must be recovered.
            if (++_disconnected < 3) return false;
        }
        else
        {
            _timeouts = 0;
            _disconnected = 0;
            return false;
        }
        while (_restarts.Count > 0 && nowMilliseconds - _restarts.Peek() >= 900_000) _restarts.Dequeue();
        if (_restarts.Count >= 3 || (_restarts.Count > 0 && nowMilliseconds - _restarts.Last() < 60_000)) return false;
        _timeouts = 0;
        _disconnected = 0;
        _restarts.Enqueue(nowMilliseconds);
        return true;
    }
}
