namespace GamingCafe.Api.Hubs;

/// <summary>
/// Tracks SignalR connection ownership for this process only. Availability is deliberately
/// derived from persisted heartbeats, so a process restart or a second server does not mark
/// a device offline merely because this cache is empty.
/// </summary>
public sealed class DeviceConnectionTracker
{
    // The two indexes are changed under one gate. ConcurrentDictionary alone makes each
    // individual operation safe, but cannot make a connection-to-device index and its
    // reverse device-to-connections index an atomic unit.
    private readonly object _gate = new();
    private readonly Dictionary<string, Guid> _connections = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, HashSet<string>> _deviceConnections = [];
    private readonly Dictionary<string, Action> _abort = new(StringComparer.Ordinal);

    public bool Add(string connectionId, Guid deviceId, Action? abort = null)
    {
        if (string.IsNullOrWhiteSpace(connectionId) || deviceId == Guid.Empty)
            return false;

        lock (_gate)
        {
            if (!_connections.TryAdd(connectionId, deviceId))
                return false;

            if (!_deviceConnections.TryGetValue(deviceId, out var ids))
                _deviceConnections.Add(deviceId, ids = new HashSet<string>(StringComparer.Ordinal));
            ids.Add(connectionId);
            if (abort != null)
                _abort.Add(connectionId, abort);
            return true;
        }
    }

    public bool Remove(string connectionId, out Guid deviceId)
    {
        lock (_gate)
        {
            if (!_connections.Remove(connectionId, out deviceId))
                return false;
            _abort.Remove(connectionId);

            // This should always exist because Add updates both indexes while holding the
            // same gate. Keeping the conditional makes removal safe even if a future
            // maintenance operation encounters a partially restored cache.
            if (_deviceConnections.TryGetValue(deviceId, out var ids))
            {
                ids.Remove(connectionId);
                if (ids.Count == 0)
                    _deviceConnections.Remove(deviceId);
            }
            return true;
        }
    }

    public int Count { get { lock (_gate) return _connections.Count; } }

    public int CountForDevice(Guid deviceId)
    {
        lock (_gate)
            return _deviceConnections.TryGetValue(deviceId, out var ids) ? ids.Count : 0;
    }

    public IReadOnlyList<string> GetConnectionIds(Guid deviceId) =>
        GetConnectionIdsSnapshot(deviceId);

    public void AbortDevice(Guid deviceId)
    {
        Action[] callbacks;
        lock (_gate)
        {
            if (!_deviceConnections.TryGetValue(deviceId, out var ids))
                return;
            callbacks = ids.Where(_abort.ContainsKey).Select(id => _abort[id]).ToArray();
        }

        foreach (var abort in callbacks)
            abort();
    }

    /// <summary>
    /// Aborts every tracked connection of <paramref name="deviceId"/> except <paramref name="keepConnectionId"/> and returns
    /// how many were aborted. Entries stay tracked until their own disconnect handler removes them.
    /// </summary>
    public int AbortOthers(Guid deviceId, string keepConnectionId)
    {
        Action[] callbacks;
        lock (_gate)
        {
            if (!_deviceConnections.TryGetValue(deviceId, out var ids))
                return 0;
            callbacks = ids.Where(id => !string.Equals(id, keepConnectionId, StringComparison.Ordinal) && _abort.ContainsKey(id))
                .Select(id => _abort[id]).ToArray();
        }

        foreach (var abort in callbacks)
            abort();
        return callbacks.Length;
    }

    private IReadOnlyList<string> GetConnectionIdsSnapshot(Guid deviceId)
    {
        lock (_gate)
            return _deviceConnections.TryGetValue(deviceId, out var ids)
                ? ids.Order(StringComparer.Ordinal).ToArray()
                : [];
    }
}
