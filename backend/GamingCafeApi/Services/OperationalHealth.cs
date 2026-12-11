using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

/// <summary>Tracks outage evidence independently of PostgreSQL and reconciles it into the existing audit trail.</summary>
public sealed class OperationalHealth(ILogger<OperationalHealth> logger)
{
    private sealed record Observation(bool Healthy, DateTime ChangedAt, DateTime? UnpersistedFailure);
    private readonly Dictionary<string, Observation> _states = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    internal void Observe(string component, bool healthy)
    {
        lock (_gate)
        {
            _states.TryGetValue(component, out var previous);
            if (previous?.Healthy == healthy) return;
            var now = DateTime.UtcNow;
            _states[component] = new(healthy, now, previous?.UnpersistedFailure ?? (healthy ? null : now));
            if (!healthy)
                logger.LogWarning("Operational component {Component} reported failure.", component);
        }
    }

    internal async Task ProbeAndReconcileAsync(GamingCafeDbContext db, CancellationToken ct)
    {
        bool databaseHealthy;
        try { databaseHealthy = await db.Database.CanConnectAsync(ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { databaseHealthy = false; }
        Observe("Database", databaseHealthy);
        if (!databaseHealthy) return;

        KeyValuePair<string, Observation>[] snapshot;
        lock (_gate) snapshot = _states.ToArray();

        foreach (var (component, state) in snapshot)
        {
            await using var transaction = await DeviceWriteTransaction.BeginAsync(db, $"operational:{component}", ct);
            var prefix = component == "Database" ? "DATABASE_FAILURE" : "SERVICE_FAILURE";
            var opened = prefix + "_OPENED";
            var resolved = prefix + "_RESOLVED";
            var last = await db.AuditLogs.Where(a => a.TargetType == component && (a.Action == opened || a.Action == resolved))
                .OrderByDescending(a => a.Id).Select(a => a.Action).FirstOrDefaultAsync(ct);

            if (last != opened && (!state.Healthy || state.UnpersistedFailure != null))
            {
                Record(opened, "FAILURE", state.UnpersistedFailure ?? state.ChangedAt);
                last = opened;
            }
            if (last == opened && state.Healthy)
                Record(resolved, "RECOVERED", state.ChangedAt);

            if (db.ChangeTracker.HasChanges()) await db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            lock (_gate)
            {
                if (_states[component] == state)
                    _states[component] = state with { UnpersistedFailure = null };
            }

            void Record(string action, string outcome, DateTime atUtc)
            {
                db.AuditLogs.Add(new AuditLog
                {
                    Action = action, TargetType = component, OccurredAt = atUtc,
                    Details = JsonSerializer.Serialize(new { actorType = "SYSTEM", outcome, component })
                });
                DeviceNotifications.Enqueue(db, action, "AdminDashboard", "OperationalAlertChanged",
                    new { component, outcome, timestamp = atUtc }, branchIds: []);
            }
        }
    }
}
