using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GamingCafe.Api.Hubs;

public sealed class HumanDashboardLifetimeManager : HubLifetimeManager<AgentHub>
{
    internal const string DashboardGroupName = "AdminDashboard";

    private sealed record TrackedHumanConnection(
        string ConnectionId,
        Guid UserId,
        long ClaimSecurityRevision,
        HubConnectionContext Context);

    private readonly DefaultHubLifetimeManager<AgentHub> _inner;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<HumanDashboardLifetimeManager> _logger;
    private readonly ConcurrentDictionary<string, TrackedHumanConnection> _humans = new(StringComparer.Ordinal);

    public HumanDashboardLifetimeManager(
        ILogger<DefaultHubLifetimeManager<AgentHub>> innerLogger,
        IServiceScopeFactory scopeFactory,
        ILogger<HumanDashboardLifetimeManager> logger)
    {
        _inner = new DefaultHubLifetimeManager<AgentHub>(innerLogger);
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public int ActiveHumanConnectionCount => _humans.Count;

    public override Task OnConnectedAsync(HubConnectionContext connection)
    {
        if (HumanAuthorization.TryReadClaimIdentity(connection.User, out var userId, out var claimRevision))
        {
            _humans[connection.ConnectionId] = new TrackedHumanConnection(
                connection.ConnectionId,
                userId,
                claimRevision,
                connection);
        }

        return _inner.OnConnectedAsync(connection);
    }

    public override Task OnDisconnectedAsync(HubConnectionContext connection)
    {
        _humans.TryRemove(connection.ConnectionId, out _);
        return _inner.OnDisconnectedAsync(connection);
    }

    public void Unregister(string connectionId) => _humans.TryRemove(connectionId, out _);

    public Task<int> RevalidateActiveHumansAsync(CancellationToken ct = default)
        => RevokeInvalidHumansAsync(ct);

    public override Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        => _inner.AddToGroupAsync(connectionId, groupName, cancellationToken);

    public override Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        => _inner.RemoveFromGroupAsync(connectionId, groupName, cancellationToken);

    public override async Task SendAllAsync(string methodName, object?[] args, CancellationToken cancellationToken = default)
    {
        await RevokeInvalidHumansAsync(cancellationToken);
        await _inner.SendAllAsync(methodName, args, cancellationToken);
    }

    public override async Task SendAllExceptAsync(
        string methodName,
        object?[] args,
        IReadOnlyList<string> excludedConnectionIds,
        CancellationToken cancellationToken = default)
    {
        await RevokeInvalidHumansAsync(cancellationToken);
        await _inner.SendAllExceptAsync(methodName, args, excludedConnectionIds, cancellationToken);
    }

    public override async Task SendConnectionAsync(
        string connectionId,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default)
    {
        if (_humans.ContainsKey(connectionId))
        {
            await RevokeInvalidHumansAsync(cancellationToken, onlyConnectionId: connectionId);
            if (!_humans.ContainsKey(connectionId))
                return;
        }

        await _inner.SendConnectionAsync(connectionId, methodName, args, cancellationToken);
    }

    public override async Task SendConnectionsAsync(
        IReadOnlyList<string> connectionIds,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default)
    {
        var targetedHumans = connectionIds.Where(id => _humans.ContainsKey(id)).ToArray();
        if (targetedHumans.Length > 0)
            await RevokeInvalidHumansAsync(cancellationToken, targetConnectionIds: targetedHumans);

        var filtered = connectionIds.Where(id => !targetedHumans.Contains(id, StringComparer.Ordinal) || _humans.ContainsKey(id)).ToArray();
        if (filtered.Length == 0)
            return;

        await _inner.SendConnectionsAsync(filtered, methodName, args, cancellationToken);
    }

    public override async Task SendGroupAsync(
        string groupName,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(groupName, DashboardGroupName, StringComparison.Ordinal))
            await RevokeInvalidHumansAsync(cancellationToken);

        await _inner.SendGroupAsync(groupName, methodName, args, cancellationToken);
    }

    public override async Task SendGroupExceptAsync(
        string groupName,
        string methodName,
        object?[] args,
        IReadOnlyList<string> excludedConnectionIds,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(groupName, DashboardGroupName, StringComparison.Ordinal))
            await RevokeInvalidHumansAsync(cancellationToken);

        await _inner.SendGroupExceptAsync(groupName, methodName, args, excludedConnectionIds, cancellationToken);
    }

    public override async Task SendGroupsAsync(
        IReadOnlyList<string> groupNames,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default)
    {
        if (groupNames.Contains(DashboardGroupName, StringComparer.Ordinal))
            await RevokeInvalidHumansAsync(cancellationToken);

        await _inner.SendGroupsAsync(groupNames, methodName, args, cancellationToken);
    }

    public override async Task SendUserAsync(
        string userId,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default)
    {
        if (Guid.TryParse(userId, out var parsed))
        {
            var matching = _humans.Values.Where(h => h.UserId == parsed).Select(h => h.ConnectionId).ToArray();
            if (matching.Length > 0)
            {
                await RevokeInvalidHumansAsync(cancellationToken, targetConnectionIds: matching);
                if (!_humans.Values.Any(h => h.UserId == parsed))
                    return;
            }
        }

        await _inner.SendUserAsync(userId, methodName, args, cancellationToken);
    }

    public override async Task SendUsersAsync(
        IReadOnlyList<string> userIds,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default)
    {
        var parsedIds = new HashSet<Guid>();
        foreach (var raw in userIds)
            if (Guid.TryParse(raw, out var gid))
                parsedIds.Add(gid);

        if (parsedIds.Count > 0)
        {
            var matching = _humans.Values.Where(h => parsedIds.Contains(h.UserId)).Select(h => h.ConnectionId).ToArray();
            if (matching.Length > 0)
                await RevokeInvalidHumansAsync(cancellationToken, targetConnectionIds: matching);
        }

        await _inner.SendUsersAsync(userIds, methodName, args, cancellationToken);
    }

    private async Task<int> RevokeInvalidHumansAsync(
        CancellationToken ct,
        string? onlyConnectionId = null,
        IReadOnlyList<string>? targetConnectionIds = null)
    {
        List<TrackedHumanConnection> snapshot;
        if (onlyConnectionId != null)
        {
            snapshot = _humans.TryGetValue(onlyConnectionId, out var single) ? [single] : [];
        }
        else if (targetConnectionIds != null)
        {
            snapshot = new List<TrackedHumanConnection>(targetConnectionIds.Count);
            foreach (var cid in targetConnectionIds)
                if (_humans.TryGetValue(cid, out var item))
                    snapshot.Add(item);
        }
        else
        {
            snapshot = _humans.Values.ToList();
        }

        if (snapshot.Count == 0)
            return 0;

        IReadOnlyList<string> invalidIds;
        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var identities = snapshot
                .Select(c => new TrackedHumanConnectionIdentity(c.ConnectionId, c.UserId, c.ClaimSecurityRevision))
                .ToArray();
            invalidIds = await HumanAuthorization.FindInvalidDashboardConnectionsAsync(db, identities, ct);
        }

        int revoked = 0;
        foreach (var invalidId in invalidIds)
        {
            if (_humans.TryRemove(invalidId, out var target))
            {
                revoked++;
                try
                {
                    await _inner.RemoveFromGroupAsync(invalidId, DashboardGroupName, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("Dashboard group removal skipped for connection {ConnectionId} ({ErrorType}).", invalidId, ex.GetType().Name);
                }

                try
                {
                    target.Context.Abort();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug("Abort failed for connection {ConnectionId} ({ErrorType}).", invalidId, ex.GetType().Name);
                }
            }
        }

        return revoked;
    }
}
