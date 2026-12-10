namespace GamingCafe.Api.Hubs;

/// <summary>Tracks local dashboard connections so revoked user tokens cannot keep receiving events.</summary>
public sealed class AdminConnectionTracker
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (Guid UserId, Action Abort)> _connections = new(StringComparer.Ordinal);

    public bool Add(string connectionId, Guid userId, Action abort)
    {
        if (string.IsNullOrWhiteSpace(connectionId) || userId == Guid.Empty) return false;
        lock (_gate) return _connections.TryAdd(connectionId, (userId, abort));
    }

    public void Remove(string connectionId)
    {
        lock (_gate) _connections.Remove(connectionId);
    }

    public void AbortUser(Guid userId)
    {
        Action[] callbacks;
        lock (_gate) callbacks = _connections.Values.Where(c => c.UserId == userId).Select(c => c.Abort).ToArray();
        foreach (var abort in callbacks) abort();
    }
}
