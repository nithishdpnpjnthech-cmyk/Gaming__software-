using System.Security.Claims;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed class BranchAccessException(string message, int statusCode = StatusCodes.Status403Forbidden)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record BranchScopeResult(
    Guid EffectiveBranchId,
    Guid? FilterBranchId,
    Guid UserBranchId,
    bool IsSuperAdmin,
    bool IsDevice);

public sealed record BranchSummaryDto(
    Guid Id,
    string Code,
    string Name,
    string TimeZone,
    decimal TaxPercent,
    bool TaxInclusive,
    bool IsActive,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    int DeviceCount,
    int StationCount,
    int StaffCount);

public sealed record CreateBranchRequest(
    string Code,
    string Name,
    string TimeZone,
    decimal TaxPercent,
    bool TaxInclusive);

public sealed record UpdateBranchRequest(
    string? Name,
    string? TimeZone,
    decimal? TaxPercent,
    bool? TaxInclusive,
    bool? IsActive);

public interface IBranchAccessService
{
    Task<BranchScopeResult> ResolveScopeAsync(ClaimsPrincipal principal, Guid? explicitBranchId = null, CancellationToken ct = default);
    Task<BranchScopeResult> EnsureEntityBranchAsync(ClaimsPrincipal principal, Guid entityBranchId, Guid? explicitBranchId = null, CancellationToken ct = default);
    Guid? GetHeaderBranchId();
}

public sealed class BranchAccessService(
    GamingCafeDbContext db,
    IHttpContextAccessor? httpContextAccessor = null) : IBranchAccessService
{
    public Guid? GetHeaderBranchId()
    {
        var headers = httpContextAccessor?.HttpContext?.Request.Headers;
        if (headers != null && headers.TryGetValue("X-Branch-Id", out var val) && Guid.TryParse(val.FirstOrDefault(), out var branchId))
            return branchId;
        return null;
    }

    public async Task<BranchScopeResult> ResolveScopeAsync(
        ClaimsPrincipal principal, Guid? explicitBranchId = null, CancellationToken ct = default)
    {
        var requested = explicitBranchId ?? GetHeaderBranchId();

        if (principal.IsInRole("Device") || string.Equals(principal.FindFirst("token_type")?.Value, "device", StringComparison.Ordinal))
        {
            if (!Guid.TryParse(principal.FindFirst("device_id")?.Value, out var deviceId))
                throw new BranchAccessException("Invalid device identity for branch access.", StatusCodes.Status403Forbidden);

            var deviceBranch = await db.Devices.AsNoTracking()
                .Where(d => d.Id == deviceId)
                .Select(d => (Guid?)d.BranchId)
                .FirstOrDefaultAsync(ct) ?? BranchDefaults.DefaultBranchId;

            if (requested.HasValue && requested.Value != deviceBranch)
                throw new BranchAccessException("Device cannot access resources from another branch.", StatusCodes.Status403Forbidden);

            return new BranchScopeResult(deviceBranch, deviceBranch, deviceBranch, IsSuperAdmin: false, IsDevice: true);
        }

        bool isSuperAdmin = principal.IsInRole("SUPER_ADMIN");
        Guid userBranchId = await ResolveUserBranchIdAsync(principal, ct);

        if (!isSuperAdmin)
        {
            if (requested.HasValue && requested.Value != userBranchId)
            {
                var sub = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub") ?? "unknown";
                await RecordCrossBranchDenialAsync(sub, userBranchId, requested.Value, ct);
                throw new BranchAccessException("Cross-branch access is denied for your account.", StatusCodes.Status403Forbidden);
            }

            return new BranchScopeResult(userBranchId, userBranchId, userBranchId, IsSuperAdmin: false, IsDevice: false);
        }

        if (requested.HasValue)
        {
            if (requested.Value != BranchDefaults.DefaultBranchId &&
                !await db.Branches.AsNoTracking().AnyAsync(b => b.Id == requested.Value, ct))
                throw new BranchAccessException("Selected branch does not exist.", StatusCodes.Status400BadRequest);

            return new BranchScopeResult(requested.Value, requested.Value, userBranchId, IsSuperAdmin: true, IsDevice: false);
        }

        return new BranchScopeResult(userBranchId, null, userBranchId, IsSuperAdmin: true, IsDevice: false);
    }

    public async Task<BranchScopeResult> EnsureEntityBranchAsync(
        ClaimsPrincipal principal, Guid entityBranchId, Guid? explicitBranchId = null, CancellationToken ct = default)
    {
        var scope = await ResolveScopeAsync(principal, explicitBranchId, ct);
        if (!scope.IsSuperAdmin && entityBranchId != scope.UserBranchId)
        {
            var sub = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub") ?? "unknown";
            await RecordCrossBranchDenialAsync(sub, scope.UserBranchId, entityBranchId, ct);
            throw new BranchAccessException("Cross-branch access is denied for this resource.", StatusCodes.Status403Forbidden);
        }

        if (scope.IsSuperAdmin && scope.FilterBranchId.HasValue && entityBranchId != scope.FilterBranchId.Value)
            throw new BranchAccessException("Resource belongs to a different branch than the active branch scope.", StatusCodes.Status403Forbidden);

        return scope;
    }

    private async Task<Guid> ResolveUserBranchIdAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var sub = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        if (Guid.TryParse(sub, out var userId))
        {
            var dbBranch = await db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => (Guid?)u.BranchId)
                .FirstOrDefaultAsync(ct);
            if (dbBranch.HasValue)
                return dbBranch.Value;
        }

        if (Guid.TryParse(principal.FindFirstValue("branch_id"), out var claimBranch))
            return claimBranch;

        return BranchDefaults.DefaultBranchId;
    }

    private async Task RecordCrossBranchDenialAsync(string subject, Guid userBranchId, Guid targetBranchId, CancellationToken ct)
    {
        db.SecurityEvents.Add(new SecurityEvent
        {
            EventType = "CROSS_BRANCH_ACCESS_DENIED",
            Outcome = "DENIED",
            Details = $"Subject {subject} bound to branch {userBranchId} attempted cross-branch access to {targetBranchId}.",
            OccurredAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }
}

public interface IBranchManagementService
{
    Task<List<BranchSummaryDto>> GetBranchesAsync(ClaimsPrincipal principal, CancellationToken ct = default);
    Task<BranchSummaryDto?> GetBranchByIdAsync(ClaimsPrincipal principal, Guid id, CancellationToken ct = default);
    Task<BranchSummaryDto> CreateBranchAsync(CreateBranchRequest req, Guid actorUserId, CancellationToken ct = default);
    Task<BranchSummaryDto> UpdateBranchAsync(Guid id, UpdateBranchRequest req, Guid actorUserId, CancellationToken ct = default);
    Task AssignDeviceToBranchAsync(Guid branchId, Guid deviceId, Guid actorUserId, CancellationToken ct = default);
}

public sealed class BranchManagementService(
    GamingCafeDbContext db,
    IBranchAccessService branchAccess) : IBranchManagementService
{
    public async Task<List<BranchSummaryDto>> GetBranchesAsync(ClaimsPrincipal principal, CancellationToken ct = default)
    {
        var scope = await branchAccess.ResolveScopeAsync(principal, null, ct);
        var query = db.Branches.AsNoTracking();
        if (scope.FilterBranchId.HasValue && !scope.IsSuperAdmin)
            query = query.Where(b => b.Id == scope.FilterBranchId.Value);

        var rows = await query.OrderBy(b => b.Name).ToListAsync(ct);
        var deviceCounts = await db.Devices.AsNoTracking().GroupBy(d => d.BranchId).Select(g => new { BranchId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.BranchId, x => x.Count, ct);
        var stationCounts = await db.Stations.AsNoTracking().GroupBy(s => s.BranchId).Select(g => new { BranchId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.BranchId, x => x.Count, ct);
        var staffCounts = await db.Users.AsNoTracking().GroupBy(u => u.BranchId).Select(g => new { BranchId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.BranchId, x => x.Count, ct);

        return rows.Select(b => new BranchSummaryDto(
            b.Id, b.Code, b.Name, b.TimeZone, b.TaxPercent, b.TaxInclusive, b.IsActive, b.CreatedAt, b.UpdatedAt,
            deviceCounts.GetValueOrDefault(b.Id),
            stationCounts.GetValueOrDefault(b.Id),
            staffCounts.GetValueOrDefault(b.Id))).ToList();
    }

    public async Task<BranchSummaryDto?> GetBranchByIdAsync(ClaimsPrincipal principal, Guid id, CancellationToken ct = default)
    {
        await branchAccess.EnsureEntityBranchAsync(principal, id, null, ct);
        var list = await GetBranchesAsync(principal, ct);
        return list.FirstOrDefault(b => b.Id == id);
    }

    public async Task<BranchSummaryDto> CreateBranchAsync(CreateBranchRequest req, Guid actorUserId, CancellationToken ct = default)
    {
        var code = (req.Code ?? string.Empty).Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code) || code.Length > 32 || !System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9_-]+$"))
            throw new ArgumentException("Branch code must be 1-32 uppercase alphanumeric/hyphen/underscore characters.");
        if (string.IsNullOrWhiteSpace(req.Name))
            throw new ArgumentException("Branch name is required.");
        if (string.IsNullOrWhiteSpace(req.TimeZone))
            throw new ArgumentException("Branch time zone is required.");
        if (req.TaxPercent is < 0 or > 100)
            throw new ArgumentException("Branch tax percent must be between 0 and 100.");

        if (await db.Branches.AnyAsync(b => b.Code == code, ct))
            throw new InvalidOperationException($"Branch code '{code}' already exists.");

        var now = DateTime.UtcNow;
        var branch = new Branch
        {
            Id = Guid.NewGuid(),
            Code = code,
            Name = req.Name.Trim(),
            TimeZone = req.TimeZone.Trim(),
            TaxPercent = decimal.Round(req.TaxPercent, 2),
            TaxInclusive = req.TaxInclusive,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        db.Branches.Add(branch);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "BRANCH_CREATED",
            TargetType = "Branch",
            TargetId = branch.Id,
            Details = JsonSerializer.Serialize(new { branch.Code, branch.Name, branch.TimeZone, branch.TaxPercent, branch.TaxInclusive }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);

        return new BranchSummaryDto(branch.Id, branch.Code, branch.Name, branch.TimeZone, branch.TaxPercent, branch.TaxInclusive, branch.IsActive, branch.CreatedAt, branch.UpdatedAt, 0, 0, 0);
    }

    public async Task<BranchSummaryDto> UpdateBranchAsync(Guid id, UpdateBranchRequest req, Guid actorUserId, CancellationToken ct = default)
    {
        var branch = await db.Branches.FirstOrDefaultAsync(b => b.Id == id, ct)
            ?? throw new KeyNotFoundException("Branch not found.");

        if (req.TaxPercent is < 0 or > 100)
            throw new ArgumentException("Tax percent must be between 0 and 100.");
        if (req.Name != null && string.IsNullOrWhiteSpace(req.Name))
            throw new ArgumentException("Branch name cannot be empty.");
        if (req.TimeZone != null && string.IsNullOrWhiteSpace(req.TimeZone))
            throw new ArgumentException("Time zone cannot be empty.");

        if (req.IsActive == false)
        {
            if (branch.Id == BranchDefaults.DefaultBranchId)
                throw new InvalidOperationException("The default branch cannot be deactivated.");
            bool hasActiveSessions = await db.GamingSessions.AnyAsync(s =>
                s.BranchId == id && (s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED"), ct);
            if (hasActiveSessions)
                throw new InvalidOperationException("Cannot deactivate a branch with active or paused gaming sessions.");
        }

        if (req.Name != null) branch.Name = req.Name.Trim();
        if (req.TimeZone != null) branch.TimeZone = req.TimeZone.Trim();
        if (req.TaxPercent.HasValue) branch.TaxPercent = decimal.Round(req.TaxPercent.Value, 2);
        if (req.TaxInclusive.HasValue) branch.TaxInclusive = req.TaxInclusive.Value;
        if (req.IsActive.HasValue) branch.IsActive = req.IsActive.Value;
        branch.UpdatedAt = DateTime.UtcNow;

        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "BRANCH_UPDATED",
            TargetType = "Branch",
            TargetId = branch.Id,
            Details = JsonSerializer.Serialize(new { branch.Name, branch.TimeZone, branch.TaxPercent, branch.TaxInclusive, branch.IsActive }),
            OccurredAt = branch.UpdatedAt
        });
        await db.SaveChangesAsync(ct);

        var devices = await db.Devices.CountAsync(d => d.BranchId == id, ct);
        var stations = await db.Stations.CountAsync(s => s.BranchId == id, ct);
        var staff = await db.Users.CountAsync(u => u.BranchId == id, ct);
        return new BranchSummaryDto(branch.Id, branch.Code, branch.Name, branch.TimeZone, branch.TaxPercent, branch.TaxInclusive, branch.IsActive, branch.CreatedAt, branch.UpdatedAt, devices, stations, staff);
    }

    public async Task AssignDeviceToBranchAsync(Guid branchId, Guid deviceId, Guid actorUserId, CancellationToken ct = default)
    {
        var branch = await db.Branches.FirstOrDefaultAsync(b => b.Id == branchId, ct)
            ?? throw new KeyNotFoundException("Target branch not found.");
        if (!branch.IsActive)
            throw new InvalidOperationException("Cannot assign devices to an inactive branch.");

        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, ct)
            ?? throw new KeyNotFoundException("Device not found.");

        if (device.BranchId == branchId)
            return;

        bool hasBusySession = await db.GamingSessions.AnyAsync(s =>
            s.DeviceId == deviceId && (s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED" || s.SessionStatus == "CREATED"), ct);
        if (hasBusySession)
            throw new InvalidOperationException("End or cancel active sessions on this device before reassigning its branch.");

        var oldBranchId = device.BranchId;
        var now = DateTime.UtcNow;
        device.BranchId = branchId;
        device.UpdatedAt = now;

        // Keep linked station consistent if same branch composite FK allows it.
        var stations = await db.Stations.Where(s => s.DeviceId == deviceId).ToListAsync(ct);
        foreach (var station in stations)
        {
            station.BranchId = branchId;
            station.UpdatedAt = now;
        }

        db.AuditLogs.Add(new AuditLog
        {
            UserId = actorUserId,
            Action = "DEVICE_BRANCH_ASSIGNED",
            TargetType = "Device",
            TargetId = deviceId,
            Details = JsonSerializer.Serialize(new { oldBranchId, newBranchId = branchId }),
            OccurredAt = now
        });

        await db.SaveChangesAsync(ct);
    }
}
