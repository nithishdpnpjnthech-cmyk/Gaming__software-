using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GamingCafe.Api.Services;

public sealed record LayoutSummary(Guid Id, string Name, long Revision, DateTime UpdatedAtUtc);
public sealed record StationState(Guid Id, string Name, decimal X, decimal Y, decimal Width, decimal Height,
    Guid? DeviceId, string? DeviceCode, string? RegistrationStatus, bool IsOnline, bool IsMaintenance,
    string? DesiredKioskState, string? ObservedKioskState, string? SessionStatus, bool Available);
public sealed record LayoutDetails(Guid Id, string Name, long Revision, DateTime UpdatedAtUtc, List<StationState> Stations);
public sealed record AvailableLayoutDevice(Guid Id, string DeviceCode, string DisplayName, bool IsOnline);
public sealed record LayoutMutationResult(int Status, Guid? Id = null, string? Code = null)
{
    public static LayoutMutationResult Conflict(string code) => new(409, null, code);
}

/// <summary>Machine-readable reasons a layout write was rejected, so the editor can explain the conflict.</summary>
public static class LayoutConflictCodes
{
    public const string RevisionChanged = "REVISION_CHANGED";
    public const string DuplicateStationName = "DUPLICATE_STATION_NAME";
    public const string StationOverlap = "STATION_OVERLAP";
    public const string StationHasDevice = "STATION_HAS_DEVICE";
    public const string StationAlreadyMapped = "STATION_ALREADY_MAPPED";
    public const string DeviceNotApproved = "DEVICE_NOT_APPROVED";
    public const string DeviceMappedElsewhere = "DEVICE_MAPPED_ELSEWHERE";
    public const string DuplicateMapping = "DUPLICATE_MAPPING";
}

public sealed class LayoutService(GamingCafeDbContext db, LayoutRepository repository)
{
   
    public async Task<LayoutDetails?> GetAsync(Guid id, CancellationToken ct)
    {
        var layout = await repository.Layouts.AsNoTracking()
            .Include(l => l.Stations).ThenInclude(s => s.Device).ThenInclude(d => d!.Status)
            .SingleOrDefaultAsync(l => l.Id == id, ct);
        if (layout == null) return null;

        var cutoff = await CutoffAsync(ct);
        var now = DateTime.UtcNow;
        var devices = layout.Stations.Where(s => s.DeviceId.HasValue).Select(s => s.DeviceId!.Value).ToArray();
        var sessions = await db.GamingSessions.AsNoTracking()
            .Where(s => devices.Contains(s.DeviceId) && (s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED"))
            .GroupBy(s => s.DeviceId)
            .Select(g => new { DeviceId = g.Key, Status = g.OrderByDescending(s => s.CreatedAt)
                .Select(s => s.SessionStatus).First() }).ToDictionaryAsync(s => s.DeviceId, s => s.Status, ct);
        var stations = layout.Stations.OrderBy(s => s.Name).ThenBy(s => s.Id).Select(s =>
        {
            var d = s.Device;
            var online = d != null && DeviceConnectivity.IsOnline(d, cutoff);
            var maintenance = d != null && DeviceState.IsInMaintenance(d, now);
            var session = d != null ? sessions.GetValueOrDefault(d.Id) : null;
            return new StationState(s.Id, s.Name, s.X, s.Y, s.Width, s.Height, s.DeviceId,
                d?.DeviceCode, d?.RegistrationStatus, online, maintenance, d?.DesiredKioskState,
                d?.ObservedKioskState, session, online && !maintenance && session == null);
        }).ToList();
        return new LayoutDetails(id, layout.Name, layout.Revision, layout.UpdatedAtUtc, stations);
    }

    public async Task<List<AvailableLayoutDevice>?> AvailableAsync(Guid layoutId, CancellationToken ct)
    {
        if (!await repository.Layouts.AnyAsync(l => l.Id == layoutId, ct)) return null;
        var cutoff = await CutoffAsync(ct);
        return await db.Devices.AsNoTracking().Where(d => d.RegistrationStatus == RegistrationStatuses.Approved &&
            !repository.Stations.Any(s => s.DeviceId == d.Id))
            .OrderBy(d => d.DeviceCode)
            .Select(d => new AvailableLayoutDevice(d.Id, d.DeviceCode, d.DisplayName,
                d.Status != null && d.Status.LastSeenAt > cutoff)).ToListAsync(ct);
    }

     public Task<List<LayoutSummary>> ListAsync(CancellationToken ct) =>
        repository.Layouts.AsNoTracking().OrderBy(l => l.Name).ThenBy(l => l.Id)
            .Select(l => new LayoutSummary(l.Id, l.Name, l.Revision, l.UpdatedAtUtc)).ToListAsync(ct);


    public async Task<LayoutMutationResult> CreateAsync(string name, Guid actor, CancellationToken ct)
    {
        var layout = new PcLayout { Name = name };
        repository.Add(layout);
        QueueChange(layout, actor, null, null, "LAYOUT_CREATED");
        await db.SaveChangesAsync(ct);
        return new(201, layout.Id);
    }

    public Task<LayoutMutationResult> RenameAsync(Guid layoutId, long revision, string name, Guid actor, CancellationToken ct) =>
        MutateAsync(layoutId, revision, actor, "LAYOUT_RENAMED", null, null, (layout, _, _) =>
        {
            layout.Name = name;
            return Task.FromResult(new LayoutMutationResult(200, layout.Id));
        }, ct);

    public Task<LayoutMutationResult> DeleteAsync(Guid layoutId, long revision, Guid actor, CancellationToken ct) =>
        MutateAsync(layoutId, revision, actor, "LAYOUT_DELETED", null, null, (layout, _, _) =>
        {
            repository.Remove(layout);
            return Task.FromResult(new LayoutMutationResult(204));
        }, ct);

    public Task<LayoutMutationResult> SaveStationAsync(Guid layoutId, Guid? stationId, long revision, string name,
        decimal x, decimal y, decimal width, decimal height, Guid actor, CancellationToken ct) =>
        MutateAsync(layoutId, revision, actor, "STATION_SAVED", stationId, null, (layout, station, _) =>
        {
            if (layout.Stations.Any(other => other.Id != stationId &&
                string.Equals(other.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
                return Task.FromResult(LayoutMutationResult.Conflict(LayoutConflictCodes.DuplicateStationName));
            if (layout.Stations.Any(other => other.Id != stationId &&
                other.X < x + width && x < other.X + other.Width &&
                other.Y < y + height && y < other.Y + other.Height))
                return Task.FromResult(LayoutMutationResult.Conflict(LayoutConflictCodes.StationOverlap));
            if (station == null)
            {
                station = new PcStation { LayoutId = layoutId };
                layout.Stations.Add(station);
                db.Add(station);
            }

            station.Name = name;
            station.X = x;
            station.Y = y;
            station.Width = width;
            station.Height = height;
            return Task.FromResult(new LayoutMutationResult(stationId.HasValue ? 200 : 201, station.Id));
        }, ct);

    public Task<LayoutMutationResult> DeleteStationAsync(Guid layoutId, Guid stationId, long revision, Guid actor, CancellationToken ct) =>
        MutateAsync(layoutId, revision, actor, "STATION_DELETED", stationId, null, (_, station, _) =>
        {
            if (station!.DeviceId != null) return Task.FromResult(LayoutMutationResult.Conflict(LayoutConflictCodes.StationHasDevice));
            repository.Remove(station!);
            return Task.FromResult(new LayoutMutationResult(204));
        }, ct);

    public Task<LayoutMutationResult> MapAsync(Guid layoutId, Guid stationId, long revision, Guid? deviceId,
        Guid? sourceStationId, Guid actor, CancellationToken ct) =>
        MutateAsync(layoutId, revision, actor, "STATION_MAPPING_CHANGED", stationId, deviceId, async (layout, station, token) =>
        {
            if (station!.DeviceId == deviceId && sourceStationId == null) return new(204);
            if (deviceId == null)
            {
                station.DeviceId = null;
                return new(204);
            }

            if (db.Database.IsNpgsql()) await DeviceWriteTransaction.LockAsync(db, deviceId.Value.ToString(), token);
            var registration = await db.Devices.Where(d => d.Id == deviceId)
                .Select(d => d.RegistrationStatus).SingleOrDefaultAsync(token);
            if (registration == null) return new(404);
            if (registration != RegistrationStatuses.Approved) return LayoutMutationResult.Conflict(LayoutConflictCodes.DeviceNotApproved);
            if (station.DeviceId != null) return LayoutMutationResult.Conflict(LayoutConflictCodes.StationAlreadyMapped);

            var source = await repository.Stations.Include(s => s.Device)
                .SingleOrDefaultAsync(s => s.DeviceId == deviceId, token);
            if (source?.Id != sourceStationId) return LayoutMutationResult.Conflict(LayoutConflictCodes.DeviceMappedElsewhere);
            if (source != null)
            {
                source.DeviceId = null;
                if (source.LayoutId != layout.Id)
                {
                    var oldLayout = await repository.Layouts.SingleAsync(l => l.Id == source.LayoutId, token);
                    oldLayout.Revision++;
                    oldLayout.UpdatedAtUtc = DateTime.UtcNow;
                    QueueChange(oldLayout, actor, source.Id, deviceId, "STATION_MAPPING_CHANGED");
                }
                // Release the unique assignment before updating the destination in the same transaction.
                await db.SaveChangesAsync(token);
            }

            station.DeviceId = deviceId;
            return new(204);
        }, ct);

    private async Task<LayoutMutationResult> MutateAsync(Guid layoutId, long revision, Guid actor, string action,
        Guid? stationId, Guid? deviceId, Func<PcLayout, PcStation?, CancellationToken, Task<LayoutMutationResult>> mutate,
        CancellationToken ct)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(db, "pc-layout-writes", ct);
        var layout = await repository.Layouts.Include(l => l.Stations).SingleOrDefaultAsync(l => l.Id == layoutId, ct);
        if (layout == null) return new(404);
        if (layout.Revision != revision) return LayoutMutationResult.Conflict(LayoutConflictCodes.RevisionChanged);
        var station = layout.Stations.SingleOrDefault(s => s.Id == stationId);
        if (stationId.HasValue && station == null) return new(404);

        try
        {
            var result = await mutate(layout, station, ct);
            if (result.Status >= 400) return result;
            layout.Revision++;
            layout.UpdatedAtUtc = DateTime.UtcNow;
            QueueChange(layout, actor, stationId ?? (action == "STATION_SAVED" ? result.Id : null), deviceId, action);
            await db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            return result;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            // The unique indexes are the final guard when two writers race past the checks above.
            return LayoutMutationResult.Conflict(pg.ConstraintName?.Contains("device", StringComparison.OrdinalIgnoreCase) == true
                ? LayoutConflictCodes.DuplicateMapping
                : pg.ConstraintName?.Contains("name", StringComparison.OrdinalIgnoreCase) == true
                    ? LayoutConflictCodes.DuplicateStationName
                    : LayoutConflictCodes.RevisionChanged);
        }
    }

    private async Task<DateTime> CutoffAsync(CancellationToken ct)
    {
        var setting = await db.SystemSettings.AsNoTracking().Where(s => s.SettingKey == DeviceConnectivity.SettingKey)
            .Select(s => s.SettingValue).SingleOrDefaultAsync(ct);
        return DeviceConnectivity.Cutoff(DateTime.UtcNow, setting);
    }

    private void QueueChange(PcLayout layout, Guid actor, Guid? stationId, Guid? deviceId, string action)
    {
        var payload = new { layoutId = layout.Id, stationId, deviceId, layout.Revision, action };
        db.AuditLogs.Add(new AuditLog { UserId = actor, Action = action, TargetType = "PcLayout", TargetId = layout.Id,
            Details = System.Text.Json.JsonSerializer.Serialize(payload) });
        DeviceNotifications.Enqueue(db, "LAYOUT_CHANGED", "AdminDashboard", "LayoutChanged", payload);
    }
}
