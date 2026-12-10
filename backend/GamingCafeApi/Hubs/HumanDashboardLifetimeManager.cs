using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;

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
    private readonly ConcurrentDictionary<string, byte> _dashboardReady = new(StringComparer.Ordinal);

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
        Unregister(connection.ConnectionId);
        return _inner.OnDisconnectedAsync(connection);
    }

    public void Unregister(string connectionId)
    {
        _humans.TryRemove(connectionId, out _);
        _dashboardReady.TryRemove(connectionId, out _);
    }

    internal Task InitializeDashboardAsync(string connectionId, CancellationToken ct) =>
        DeliverDashboardAsync([], false, AgentHub.ActiveSessionsUpdated, [], ct, initialConnectionId: connectionId);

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
        if (DashboardEvents.TryReadTarget(groupName, out var branches, out var adminOnly))
        {
            await DeliverDashboardAsync(branches, adminOnly, methodName, args, cancellationToken);
            return;
        }

        await _inner.SendGroupAsync(groupName, methodName, args, cancellationToken);
    }

    public override async Task SendGroupExceptAsync(
        string groupName,
        string methodName,
        object?[] args,
        IReadOnlyList<string> excludedConnectionIds,
        CancellationToken cancellationToken = default)
    {
        if (DashboardEvents.TryReadTarget(groupName, out var branches, out var adminOnly))
        {
            await DeliverDashboardAsync(branches, adminOnly, methodName, args, cancellationToken,
                excludedConnectionIds: excludedConnectionIds);
            return;
        }

        await _inner.SendGroupExceptAsync(groupName, methodName, args, excludedConnectionIds, cancellationToken);
    }

    public override async Task SendGroupsAsync(
        IReadOnlyList<string> groupNames,
        string methodName,
        object?[] args,
        CancellationToken cancellationToken = default)
    {
        var ordinaryGroups = new List<string>();
        var branches = new HashSet<Guid>();
        var dashboard = false;
        var superOnly = false;
        var adminOnly = false;
        foreach (var group in groupNames)
        {
            if (!DashboardEvents.TryReadTarget(group, out var groupBranches, out var groupAdminOnly))
            {
                ordinaryGroups.Add(group);
                continue;
            }
            dashboard = true;
            superOnly |= groupBranches.Length == 0;
            adminOnly |= groupAdminOnly;
            branches.UnionWith(groupBranches);
        }
        if (dashboard)
            await DeliverDashboardAsync(superOnly ? [] : branches.ToArray(), adminOnly, methodName, args, cancellationToken);
        if (ordinaryGroups.Count > 0)
            await _inner.SendGroupsAsync(ordinaryGroups, methodName, args, cancellationToken);
    }

    private async Task DeliverDashboardAsync(Guid[] branches, bool adminOnly, string method, object?[] args,
        CancellationToken ct, string? initialConnectionId = null, IReadOnlyList<string>? excludedConnectionIds = null)
    {
        var snapshot = _humans.Values.Where(h =>
            (initialConnectionId == null ? _dashboardReady.ContainsKey(h.ConnectionId) : h.ConnectionId == initialConnectionId) &&
            (excludedConnectionIds == null || !excludedConnectionIds.Contains(h.ConnectionId))).ToArray();
        if (snapshot.Length == 0) return;

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
        await using var transaction = db.Database.IsNpgsql() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (transaction != null)
        {
            // The exclusive counterpart serializes user administration and assignment replacement.
            // Row locks also linearize this send with logout and revision updates.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock_shared(714513320)", ct);
            var users = snapshot.Select(h => h.UserId).Distinct().ToArray();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM users WHERE id = ANY ({users}) ORDER BY id FOR SHARE", ct);
        }

        var isSnapshot = method == AgentHub.ActiveSessionsUpdated;
        var snapshots = new Dictionary<string, object?[]>(StringComparer.Ordinal);
        foreach (var connection in snapshot)
        {
            var principal = connection.Context.User;
            var validation = await HumanAuthorization.AuthorizePrincipalAsync(db, principal, ct);
            if (!validation.Succeeded || validation.Authority == null ||
                !HumanAuthorization.HasDashboardRole(validation.Authority.Roles))
            {
                Unregister(connection.ConnectionId);
                connection.Context.Abort();
                continue;
            }

            var roles = validation.Authority.Roles;
            var isSuper = roles.Contains("SUPER_ADMIN");
            if (adminOnly && !isSuper && !roles.Contains("ADMIN")) continue;
            if (!isSnapshot && !isSuper)
            {
                if (branches.Length == 0) continue;
                var assigned = await db.UserBranchAssignments.Where(a => a.UserId == connection.UserId &&
                    branches.Contains(a.BranchId) && db.Branches.Any(b => b.Id == a.BranchId && b.IsActive))
                    .CountAsync(ct);
                if (assigned != branches.Length) continue;
            }

            object?[] payload = args;
            if (isSnapshot)
            {
                var scopeBranches = isSuper ? null : await HumanAuthorization.GetActiveBranchesAsync(db, connection.UserId, ct);
                var key = scopeBranches == null ? "*" : string.Join(",", scopeBranches);
                if (snapshots.TryGetValue(key, out var cached))
                    payload = cached;
                else
                {
                    await using var snapshotScope = _scopeFactory.CreateAsyncScope();
                    snapshotScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>().AuthorizedBranchIds = scopeBranches;
                    var sessions = snapshotScope.ServiceProvider.GetRequiredService<IGamingSessionService>();
                    payload = [await sessions.GetActiveSessionsAsync(ct)];
                    snapshots.Add(key, payload);
                }
            }

            if (!_humans.TryGetValue(connection.ConnectionId, out var current) || current != connection)
                continue;
            await _inner.SendConnectionAsync(connection.ConnectionId, method, payload, ct);
            if (initialConnectionId != null && _humans.ContainsKey(connection.ConnectionId))
                _dashboardReady.TryAdd(connection.ConnectionId, 0);
        }
        if (transaction != null) await transaction.CommitAsync(ct);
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
                _dashboardReady.TryRemove(invalidId, out _);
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
