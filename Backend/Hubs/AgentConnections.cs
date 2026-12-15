using System;
using System.Collections.Concurrent;
using System.Linq;
using Microsoft.AspNetCore.SignalR;

namespace GamingCafe.Api.Hubs;

public sealed class AgentConnections
{
    private readonly ConcurrentDictionary<string, (Guid DeviceId, HubCallerContext Context, bool Authorized)> _connections = new();

    public void Add(Guid deviceId, HubCallerContext context)
        => _connections[context.ConnectionId] = (deviceId, context, false);

    public bool Authorize(string connectionId) => _connections.TryGetValue(connectionId, out var connection) &&
        _connections.TryUpdate(connectionId, (connection.DeviceId, connection.Context, true), connection);

    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);

    public string? Find(Guid deviceId) => _connections.Values
        .FirstOrDefault(connection => connection.DeviceId == deviceId && connection.Authorized &&
            !connection.Context.ConnectionAborted.IsCancellationRequested).Context?.ConnectionId;

    internal Guid[] ConnectedDeviceIds() => _connections.Values
        .Where(connection => connection.Authorized && !connection.Context.ConnectionAborted.IsCancellationRequested)
        .Select(connection => connection.DeviceId).Distinct().ToArray();

    public void Disconnect(Guid deviceId)
    {
        foreach (var connection in _connections)
        {
            if (connection.Value.DeviceId == deviceId &&
                _connections.TryRemove(connection.Key, out var active))
                active.Context.Abort();
        }
    }
}
