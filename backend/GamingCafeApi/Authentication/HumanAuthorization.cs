using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Authentication;

internal sealed class BranchAccessDeniedException : Exception { }

public sealed record HumanAuthoritySnapshot(
    Guid UserId,
    string Username,
    long SecurityRevision,
    bool IsActive,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions);

public sealed record HumanValidationResult(
    bool Succeeded,
    HumanAuthoritySnapshot? Authority,
    string? FailureReason);

public sealed record TrackedHumanConnectionIdentity(
    string ConnectionId,
    Guid UserId,
    long ClaimSecurityRevision);

public static class HumanAuthorization
{
    internal static async Task ApplyBranchScopeAsync(GamingCafeDbContext db, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!IsHumanPrincipal(principal) || principal.IsInRole("SUPER_ADMIN"))
            return;

        db.CanReadAdminNotifications = principal.IsInRole("ADMIN");
        db.AuthorizedBranchIds = TryReadClaimIdentity(principal, out var userId, out _)
            ? await GetActiveBranchesAsync(db, userId, ct)
            : [];
    }

    internal static Task<Guid[]> GetActiveBranchesAsync(GamingCafeDbContext db, Guid userId, CancellationToken ct) =>
        db.UserBranchAssignments.Where(a => a.UserId == userId)
            .Join(db.Branches.Where(b => b.IsActive), a => a.BranchId, b => b.Id, (a, b) => b.Id)
            .OrderBy(id => id).ToArrayAsync(ct);

    internal static async Task<bool> CanAdministerUserAsync(GamingCafeDbContext db, Guid targetUserId, CancellationToken ct)
    {
        if (db.AuthorizedBranchIds is not { } allowed)
            return true;

        var branches = await db.UserBranchAssignments.Where(a => a.UserId == targetUserId)
            .Select(a => a.BranchId).ToArrayAsync(ct);
        return branches.Length > 0 && branches.All(allowed.Contains);
    }

    internal static IQueryable<User> RestrictUserDirectory(GamingCafeDbContext db, IQueryable<User> users)
    {
        if (db.AuthorizedBranchIds is not { } allowed)
            return users;

        return users.Where(u => db.UserBranchAssignments.Any(a => a.UserId == u.Id) &&
            !db.UserBranchAssignments.Any(a => a.UserId == u.Id && !allowed.Contains(a.BranchId)));
    }

    public const string SecurityRevisionClaimType = "security_revision";
    private static readonly HashSet<string> DashboardRoles = new(StringComparer.Ordinal)
    {
        "SUPER_ADMIN",
        "ADMIN",
        "STAFF"
    };

    public static bool IsHumanPrincipal(ClaimsPrincipal? principal)
        => principal?.Identity?.IsAuthenticated == true &&
           !DeviceEnrollment.IsDevice(principal) &&
           string.Equals(principal.FindFirstValue("token_type"), "user", StringComparison.Ordinal);

    public static bool TryReadClaimIdentity(ClaimsPrincipal? principal, out Guid userId, out long securityRevision)
    {
        userId = Guid.Empty;
        securityRevision = 0;

        if (principal == null || !IsHumanPrincipal(principal))
            return false;

        var sub = principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? principal.FindFirstValue("sub");
        if (!Guid.TryParse(sub, out userId) || userId == Guid.Empty)
            return false;

        var revRaw = principal.FindFirstValue(SecurityRevisionClaimType);
        return long.TryParse(revRaw, NumberStyles.None, CultureInfo.InvariantCulture, out securityRevision) &&
               securityRevision >= 1L;
    }

    public static bool HasDashboardRole(IReadOnlyList<string> roles)
        => roles.Any(r => DashboardRoles.Contains(r));

    public static async Task<HumanValidationResult> AuthorizePrincipalAsync(
        GamingCafeDbContext db,
        ClaimsPrincipal? principal,
        CancellationToken ct = default)
    {
        if (!TryReadClaimIdentity(principal, out var userId, out var claimRevision))
            return new(false, null, "Invalid human security identity.");

        try
        {
            var record = await db.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new
                {
                    u.Id,
                    u.Username,
                    u.IsActive,
                    u.SecurityRevision,
                    Roles = u.UserRoles
                        .Where(ur => ur.Role != null && !string.IsNullOrEmpty(ur.Role.Code))
                        .Select(ur => ur.Role!.Code)
                        .Distinct()
                        .ToList(),
                    Permissions = u.UserRoles
                        .Where(ur => ur.Role != null)
                        .SelectMany(ur => ur.Role!.RolePermissions)
                        .Where(rp => rp.Permission != null && !string.IsNullOrEmpty(rp.Permission.Code))
                        .Select(rp => rp.Permission!.Code)
                        .Distinct()
                        .ToList()
                })
                .FirstOrDefaultAsync(ct);

            if (record == null || !record.IsActive || record.SecurityRevision != claimRevision)
                return new(false, null, "Human account or security revision is no longer valid.");

            return new(true,
                new HumanAuthoritySnapshot(
                    record.Id,
                    record.Username,
                    record.SecurityRevision,
                    record.IsActive,
                    record.Roles,
                    record.Permissions),
                null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fail closed when authoritative database state cannot be verified.
            return new(false, null, "Human authorization state could not be verified.");
        }
    }

    public static void ApplyAuthoritativeClaims(ClaimsPrincipal principal, HumanAuthoritySnapshot authority)
    {
        foreach (var identity in principal.Identities)
        {
            var roleType = identity.RoleClaimType;
            var toRemove = identity.Claims
                .Where(c => string.Equals(c.Type, roleType, StringComparison.Ordinal) ||
                            string.Equals(c.Type, ClaimTypes.Role, StringComparison.Ordinal) ||
                            string.Equals(c.Type, "role", StringComparison.Ordinal) ||
                            string.Equals(c.Type, "permission", StringComparison.Ordinal))
                .ToList();

            foreach (var claim in toRemove)
                identity.RemoveClaim(claim);

            foreach (var role in authority.Roles)
                identity.AddClaim(new Claim(roleType, role));

            foreach (var permission in authority.Permissions)
                identity.AddClaim(new Claim("permission", permission));
        }
    }

    public static async Task<IReadOnlyList<string>> FindInvalidDashboardConnectionsAsync(
        GamingCafeDbContext db,
        IReadOnlyList<TrackedHumanConnectionIdentity> tracked,
        CancellationToken ct = default)
    {
        if (tracked.Count == 0)
            return [];

        try
        {
            var userIds = tracked.Select(c => c.UserId).Distinct().ToArray();
            var states = await db.Users
                .AsNoTracking()
                .Where(u => userIds.Contains(u.Id) && u.IsActive)
                .Select(u => new
                {
                    u.Id,
                    u.SecurityRevision,
                    HasDashboardRole = u.UserRoles.Any(ur => ur.Role != null &&
                        (ur.Role.Code == "SUPER_ADMIN" || ur.Role.Code == "ADMIN" || ur.Role.Code == "STAFF"))
                })
                .ToDictionaryAsync(u => u.Id, ct);

            var invalid = new List<string>();
            foreach (var item in tracked)
            {
                if (!states.TryGetValue(item.UserId, out var current) ||
                    !current.HasDashboardRole ||
                    current.SecurityRevision != item.ClaimSecurityRevision)
                {
                    invalid.Add(item.ConnectionId);
                }
            }

            return invalid;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Fail closed: withhold protected outbound delivery and revoke tracked connections when DB fails.
            return tracked.Select(c => c.ConnectionId).ToArray();
        }
    }
}
