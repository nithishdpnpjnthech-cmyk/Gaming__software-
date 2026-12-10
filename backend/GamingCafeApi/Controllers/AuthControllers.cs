using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using GamingCafe.Api.Data;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;

    public AuthController(IAuthService authService)
    {
        _authService = authService;
    }

    public record LoginRequest(string Username, string Password);

    [EnableRateLimiting("AuthPolicy")]
    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest(new { message = "Username and password are required." });

        var result = await _authService.LoginUserAsync(req.Username, req.Password);
        if (result == null)
            return Unauthorized(new { message = "Invalid credentials or inactive account." });

        return Ok(new
        {
            token = result.Value.Token,
            user = new
            {
                id = result.Value.User.Id,
                username = result.Value.User.Username,
                email = result.Value.User.Email,
                roles = result.Value.Roles,
                permissions = result.Value.Permissions
            }
        });
    }

    [EnableRateLimiting("AuthPolicy")]
    [AllowAnonymous]
    [HttpPost("device/challenge")]
    public async Task<IActionResult> RequestDeviceChallenge([FromBody] DeviceAuthChallengeRequestDto req)
    {
        var challenge = await _authService.CreateDeviceChallengeAsync(req);
        if (challenge == null)
            return Unauthorized(new { message = "Device challenge rejected. Ensure device is approved and active." });

        return Ok(challenge);
    }

    [EnableRateLimiting("AuthPolicy")]
    [AllowAnonymous]
    [HttpPost("device/login")]
    public async Task<IActionResult> DeviceLogin([FromBody] DeviceAuthRequestDto req)
    {
        var result = await _authService.AuthenticateDeviceAsync(req);
        if (result == null)
            return Unauthorized(new { message = "Device authentication failed or revoked." });

        return Ok(result);
    }

    [Authorize]
    [HttpGet("me")]
    public IActionResult GetCurrentUser()
    {
        if (!HumanAuthorization.IsHumanPrincipal(User))
            return Forbid();

        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var name = User.FindFirstValue(ClaimTypes.Name);
        var roles = User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        var perms = User.FindAll("permission").Select(c => c.Value).ToList();

        return Ok(new { id = sub, username = name, roles, permissions = perms });
    }

    [Authorize]
    [EnableRateLimiting("SecurityAdministration")]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromServices] GamingCafeDbContext db)
    {
        if (!HumanAuthorization.TryReadClaimIdentity(User, out var userId, out var revision))
            return Forbid();

        var ct = HttpContext.RequestAborted;
        await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
        {
            var current = await db.Database.SqlQuery<Guid>($"""
                SELECT id FROM users WHERE id = {userId} AND security_revision = {revision} FOR UPDATE
                """).ToListAsync(ct);
            if (current.Count == 0) return NoContent();

            // Reuse the same atomic revision update as the role and permission triggers.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT gcms_bump_users_security_revision(ARRAY[{userId}]::uuid[])", ct);
        }
        else
        {
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId && u.SecurityRevision == revision, ct);
            if (user == null) return NoContent();
            user.SecurityRevision++;
        }

        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "USER_LOGOUT",
            TargetType = "User",
            TargetId = userId,
            Details = JsonSerializer.Serialize(new { ActorType = "HUMAN", Outcome = "SUCCESS" })
        });
        await db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/users")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public class UsersController : ControllerBase
{
    private static readonly HashSet<string> ValidRoleCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUPER_ADMIN",
        "ADMIN",
        "STAFF"
    };

    private readonly GamingCafeDbContext _db;

    public UsersController(GamingCafeDbContext db)
    {
        _db = db;
    }

    private Guid CurrentActorId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : Guid.Empty;
    }

    private bool IsCallerSuperAdmin() => User.IsInRole("SUPER_ADMIN");

    private static List<string> NormalizeRoles(IEnumerable<string>? roles) =>
        (roles ?? [])
        .Where(r => !string.IsNullOrWhiteSpace(r))
        .Select(r => r.Trim().ToUpperInvariant())
        .Distinct(StringComparer.Ordinal)
        .ToList();

    private static bool IsValidEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) || (
            email.Trim().Length <= 100 &&
            System.Text.RegularExpressions.Regex.IsMatch(email.Trim(), @"^[^\s@]+@[^\s@]+\.[^\s@]+$"));

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? search = null,
        [FromQuery] string? role = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 100,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDir = null)
    {
        if (offset < 0 || limit < 1 || limit > 100)
            return BadRequest(new { message = "Invalid pagination bounds." });

        var query = _db.Users.AsNoTracking()
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .AsQueryable();

        query = HumanAuthorization.RestrictUserDirectory(_db, query);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(u => u.Username.ToLower().Contains(term)
                || (u.Email != null && u.Email.ToLower().Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(role))
        {
            var normalizedRole = role.Trim().ToUpperInvariant();
            query = query.Where(u => u.UserRoles.Any(ur => ur.Role != null && ur.Role.Code == normalizedRole));
        }

        if (isActive.HasValue)
            query = query.Where(u => u.IsActive == isActive.Value);

        var totalCount = await query.CountAsync();
        Response?.Headers["X-Total-Count"] = totalCount.ToString();

        var descending = string.Equals(sortDir?.Trim(), "desc", StringComparison.OrdinalIgnoreCase);
        var ordered = (sortBy?.Trim().ToLowerInvariant()) switch
        {
            "email" => descending
                ? query.OrderByDescending(u => u.Email ?? "").ThenBy(u => u.Id)
                : query.OrderBy(u => u.Email ?? "").ThenBy(u => u.Id),
            "created" or "createdat" => descending
                ? query.OrderByDescending(u => u.CreatedAt).ThenBy(u => u.Id)
                : query.OrderBy(u => u.CreatedAt).ThenBy(u => u.Id),
            "status" or "isactive" => descending
                ? query.OrderByDescending(u => u.IsActive).ThenBy(u => u.Username).ThenBy(u => u.Id)
                : query.OrderBy(u => u.IsActive).ThenBy(u => u.Username).ThenBy(u => u.Id),
            _ => descending
                ? query.OrderByDescending(u => u.Username).ThenBy(u => u.Id)
                : query.OrderBy(u => u.Username).ThenBy(u => u.Id),
        };

        var users = await ordered
            .Skip(offset)
            .Take(limit)
            .Select(u => new
            {
                u.Id,
                u.Username,
                u.Email,
                u.IsActive,
                u.CreatedAt,
                u.UpdatedAt,
                Roles = u.UserRoles.Select(ur => ur.Role!.Code).ToList()
            })
            .ToListAsync();

        return Ok(users);
    }

    public record CreateUserRequest(string Username, string? Email, string Password, List<string> Roles);
    public record UpdateUserRequest(string? Email, bool? IsActive, List<string>? Roles);
    public record AssignRolesRequest(List<string> Roles);

    [EnableRateLimiting("SecurityAdministration")]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest req)
    {
        var username = req.Username?.Trim() ?? string.Empty;
        var email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
        var password = req.Password ?? string.Empty;
        if (username.Length < 3 || username.Length > 100 || string.IsNullOrWhiteSpace(password) || password.Length < 8)
            return BadRequest(new { message = "Username (3-100 chars) and password (at least 8 characters) are required." });

        if (!IsValidEmail(email))
            return BadRequest(new { message = "Enter a valid email address." });

        var requestedRoles = NormalizeRoles(req.Roles);
        if (requestedRoles.Count == 0 || requestedRoles.Any(r => !ValidRoleCodes.Contains(r)))
            return BadRequest(new { message = "At least one valid role (SUPER_ADMIN, ADMIN, STAFF) is required." });

        await using var transaction = await BeginUserAdministrationAsync();
        if (transaction != null && !await CanStillAdministerUsersAsync())
            return Forbid();

        if (!IsCallerSuperAdmin() && requestedRoles.Any(r => r is "SUPER_ADMIN" or "ADMIN"))
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only SUPER_ADMIN may assign privileged ADMIN or SUPER_ADMIN roles." });

        if (await _db.Users.AnyAsync(u => u.Username.ToLower() == username.ToLower()))
            return Conflict(new { message = "Username already exists." });

        if (email != null && await _db.Users.AnyAsync(u => u.Email != null && u.Email.ToLower() == email.ToLower()))
            return Conflict(new { message = "Email already exists." });

        var dbRoles = await _db.Roles.Where(r => requestedRoles.Contains(r.Code)).ToListAsync();
        if (dbRoles.Count != requestedRoles.Count)
            return BadRequest(new { message = "One or more selected roles are not provisioned in the system." });

        var now = DateTime.UtcNow;
        var user = new User
        {
            Username = username,
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };

        foreach (var r in dbRoles)
            user.UserRoles.Add(new UserRole { RoleId = r.Id, UserId = user.Id, AssignedAt = now });

        await _db.Users.AddAsync(user);
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = CurrentActorId() == Guid.Empty ? null : CurrentActorId(),
            Action = "USER_CREATED",
            TargetType = "User",
            TargetId = user.Id,
            Details = JsonSerializer.Serialize(new { Roles = requestedRoles, ActorType = "HUMAN", Outcome = "SUCCESS" }),
            OccurredAt = now
        });
        await _db.SaveChangesAsync();

        if (transaction != null) await transaction.CommitAsync(HttpContext.RequestAborted);
        return CreatedAtAction(nameof(GetAll), new { id = user.Id }, new
        {
            user.Id,
            user.Username,
            user.Email,
            user.IsActive,
            user.CreatedAt,
            user.UpdatedAt,
            Roles = requestedRoles
        });
    }

    [EnableRateLimiting("SecurityAdministration")]
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateUserRequest req)
    {
        await using var transaction = await BeginUserAdministrationAsync();
        if (transaction != null && !await CanStillAdministerUsersAsync())
            return Forbid();
        if (!await HumanAuthorization.CanAdministerUserAsync(_db, id, HttpContext.RequestAborted))
            return Forbid();

        var user = await _db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound();

        var existingRoles = user.UserRoles.Select(ur => ur.Role?.Code ?? "").Where(c => !string.IsNullOrEmpty(c)).ToList();
        var callerSuperAdmin = IsCallerSuperAdmin();
        if (!callerSuperAdmin && existingRoles.Any(r => r is "SUPER_ADMIN" or "ADMIN"))
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only SUPER_ADMIN may modify ADMIN or SUPER_ADMIN accounts." });

        if (req.Email != null)
        {
            var cleanEmail = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
            if (!IsValidEmail(cleanEmail))
                return BadRequest(new { message = "Enter a valid email address." });
            if (cleanEmail != null && await _db.Users.AnyAsync(u => u.Id != user.Id && u.Email != null && u.Email.ToLower() == cleanEmail.ToLower()))
                return Conflict(new { message = "Email already exists." });
            user.Email = cleanEmail;
        }

        if (req.Roles != null)
        {
            var requestedRoles = NormalizeRoles(req.Roles);
            if (requestedRoles.Count == 0 || requestedRoles.Any(r => !ValidRoleCodes.Contains(r)))
                return BadRequest(new { message = "At least one valid role (SUPER_ADMIN, ADMIN, STAFF) is required." });
            if (!callerSuperAdmin && requestedRoles.Any(r => r is "SUPER_ADMIN" or "ADMIN"))
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only SUPER_ADMIN may assign privileged ADMIN or SUPER_ADMIN roles." });

            if (user.Id == CurrentActorId() && existingRoles.Any(r => !requestedRoles.Contains(r)))
                return Conflict(new { message = "You cannot demote or remove roles from your own account." });

            if (existingRoles.Contains("SUPER_ADMIN") && !requestedRoles.Contains("SUPER_ADMIN"))
            {
                var otherActiveSuperAdmin = await _db.Users.AnyAsync(u => u.Id != user.Id && u.IsActive &&
                    u.UserRoles.Any(ur => ur.Role != null && ur.Role.Code == "SUPER_ADMIN"));
                if (!otherActiveSuperAdmin)
                    return Conflict(new { message = "Cannot remove SUPER_ADMIN from the last active SUPER_ADMIN account." });
            }

            var dbRoles = await _db.Roles.Where(r => requestedRoles.Contains(r.Code)).ToListAsync();
            if (dbRoles.Count != requestedRoles.Count)
                return BadRequest(new { message = "One or more selected roles are not provisioned in the system." });

            _db.UserRoles.RemoveRange(user.UserRoles);
            user.UserRoles.Clear();
            var assignedAt = DateTime.UtcNow;
            foreach (var r in dbRoles)
                user.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = r.Id, Role = r, AssignedAt = assignedAt });
        }

        if (req.IsActive.HasValue)
        {
            if (!req.IsActive.Value && user.Id == CurrentActorId())
                return Conflict(new { message = "You cannot deactivate your own account." });
            if (!req.IsActive.Value && (user.UserRoles.Any(ur => ur.Role?.Code == "SUPER_ADMIN") || existingRoles.Contains("SUPER_ADMIN")))
            {
                var otherActiveSuperAdmin = await _db.Users.AnyAsync(u => u.Id != user.Id && u.IsActive &&
                    u.UserRoles.Any(ur => ur.Role != null && ur.Role.Code == "SUPER_ADMIN"));
                if (!otherActiveSuperAdmin)
                    return Conflict(new { message = "Cannot deactivate the last active SUPER_ADMIN account." });
            }
            user.IsActive = req.IsActive.Value;
        }

        var now = DateTime.UtcNow;
        user.UpdatedAt = now;
        var updatedRoles = user.UserRoles
            .Select(ur => ur.Role?.Code ?? "")
            .Where(c => !string.IsNullOrEmpty(c))
            .ToList();
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = CurrentActorId() == Guid.Empty ? null : CurrentActorId(),
            Action = "USER_UPDATED",
            TargetType = "User",
            TargetId = user.Id,
            Details = JsonSerializer.Serialize(new { user.IsActive, Roles = updatedRoles, ActorType = "HUMAN", Outcome = "SUCCESS" }),
            OccurredAt = now
        });
        await _db.SaveChangesAsync();
        if (transaction != null) await transaction.CommitAsync(HttpContext.RequestAborted);

        return Ok(new
        {
            user.Id,
            user.Username,
            user.Email,
            user.IsActive,
            user.CreatedAt,
            user.UpdatedAt,
            Roles = updatedRoles
        });
    }

    [EnableRateLimiting("SecurityAdministration")]
    [HttpPut("{id:guid}/roles")]
    public Task<IActionResult> AssignRoles(Guid id, [FromBody] AssignRolesRequest req) =>
        Update(id, new UpdateUserRequest(null, null, req.Roles));

    [EnableRateLimiting("SecurityAdministration")]
    [HttpPut("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] bool isActive)
    {
        await using var transaction = await BeginUserAdministrationAsync();
        if (transaction != null && !await CanStillAdministerUsersAsync())
            return Forbid();
        if (!await HumanAuthorization.CanAdministerUserAsync(_db, id, HttpContext.RequestAborted))
            return Forbid();

        var user = await _db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == id);
        if (user == null) return NotFound();

        var existingRoles = user.UserRoles.Select(ur => ur.Role?.Code ?? "").Where(c => !string.IsNullOrEmpty(c)).ToList();
        if (!IsCallerSuperAdmin() && existingRoles.Any(r => r is "SUPER_ADMIN" or "ADMIN"))
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only SUPER_ADMIN may change status for ADMIN or SUPER_ADMIN accounts." });

        if (!isActive && user.Id == CurrentActorId())
            return Conflict(new { message = "You cannot deactivate your own account." });

        if (!isActive && existingRoles.Contains("SUPER_ADMIN"))
        {
            var otherActiveSuperAdmin = await _db.Users.AnyAsync(u => u.Id != user.Id && u.IsActive &&
                u.UserRoles.Any(ur => ur.Role != null && ur.Role.Code == "SUPER_ADMIN"));
            if (!otherActiveSuperAdmin)
                return Conflict(new { message = "Cannot deactivate the last active SUPER_ADMIN account." });
        }

        var now = DateTime.UtcNow;
        user.IsActive = isActive;
        user.UpdatedAt = now;
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = CurrentActorId() == Guid.Empty ? null : CurrentActorId(),
            Action = "USER_STATUS_UPDATED",
            TargetType = "User",
            TargetId = user.Id,
            Details = JsonSerializer.Serialize(new { user.IsActive, ActorType = "HUMAN", Outcome = "SUCCESS" }),
            OccurredAt = now
        });
        await _db.SaveChangesAsync();
        if (transaction != null) await transaction.CommitAsync(HttpContext.RequestAborted);

        return Ok(new { user.Id, user.IsActive, user.UpdatedAt });
    }

    [Authorize(Roles = "SUPER_ADMIN")]
    [HttpGet("{id:guid}/branches")]
    public async Task<IActionResult> GetBranches(Guid id, System.Threading.CancellationToken ct)
    {
        if (!await _db.Users.AnyAsync(u => u.Id == id, ct)) return NotFound();
        var branches = await _db.UserBranchAssignments.Where(a => a.UserId == id)
            .Select(a => a.BranchId).OrderBy(branchId => branchId).ToListAsync(ct);
        return Ok(branches);
    }

    [Authorize(Roles = "SUPER_ADMIN")]
    [EnableRateLimiting("SecurityAdministration")]
    [HttpPut("{id:guid}/branches")]
    public async Task<IActionResult> ReplaceBranches(Guid id, [FromBody] Guid[] branchIds, System.Threading.CancellationToken ct)
    {
        await using var transaction = await BeginUserAdministrationAsync();
        var authority = await HumanAuthorization.AuthorizePrincipalAsync(_db, User, ct);
        if (!authority.Succeeded || authority.Authority?.Roles.Contains("SUPER_ADMIN") != true)
            return Forbid();
        var user = await _db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user == null) return NotFound();

        var requested = branchIds.Distinct().OrderBy(branchId => branchId).ToArray();
        if (await _db.Branches.CountAsync(b => b.IsActive && requested.Contains(b.Id), ct) != requested.Length)
            return BadRequest(new { message = "One or more branch IDs are invalid." });

        var previous = await _db.UserBranchAssignments.Where(a => a.UserId == id).ToListAsync(ct);
        var previousIds = previous.Select(a => a.BranchId).ToHashSet();
        if (previousIds.SetEquals(requested)) return Ok(requested);

        _db.UserBranchAssignments.RemoveRange(previous.Where(a => !requested.Contains(a.BranchId)));
        _db.UserBranchAssignments.AddRange(requested.Where(branchId => !previousIds.Contains(branchId))
            .Select(branchId => new UserBranchAssignment { UserId = id, BranchId = branchId }));
        if (_db.Database.IsNpgsql())
            await _db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT gcms_bump_users_security_revision(ARRAY[{id}]::uuid[])", ct);
        else
            user.SecurityRevision++;

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = authority.Authority.UserId,
            Action = "USER_BRANCH_ASSIGNMENTS_UPDATED",
            TargetType = "User",
            TargetId = id,
            BranchIds = previousIds.Union(requested).OrderBy(branchId => branchId).ToArray(),
            Details = JsonSerializer.Serialize(new { ActorType = "HUMAN", Outcome = "SUCCESS", Before = previousIds, After = requested })
        });
        await _db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return Ok(requested);
    }

    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction?> BeginUserAdministrationAsync()
    {
        if (!_db.Database.IsNpgsql()) return null;

        var ct = HttpContext.RequestAborted;
        var transaction = await _db.Database.BeginTransactionAsync(ct);
        try
        {
            await _db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(714513320)", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private async Task<bool> CanStillAdministerUsersAsync()
    {
        var validation = await HumanAuthorization.AuthorizePrincipalAsync(_db, User, HttpContext.RequestAborted);
        return validation.Succeeded && validation.Authority is { } authority &&
            authority.Roles.Any(role => role is "SUPER_ADMIN" or "ADMIN");
    }
}

[ApiController]
[Route("api/roles")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public class RolesController : ControllerBase
{
    private readonly GamingCafeDbContext _db;
    public RolesController(GamingCafeDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var roles = await _db.Roles
            .Include(r => r.RolePermissions)
            .ThenInclude(rp => rp.Permission)
            .Select(r => new
            {
                r.Id,
                r.Code,
                r.Name,
                r.IsSystemRole,
                Permissions = r.RolePermissions.Select(rp => rp.Permission!.Code).ToList()
            })
            .ToListAsync();

        return Ok(roles);
    }

    [HttpGet("matrix")]
    public IActionResult GetPermissionMatrix() => Ok(PermissionMatrixCatalog.All);
}

public sealed record PermissionMatrixEntry(
    string Area,
    string Operation,
    string BackendEndpoint,
    bool SuperAdminAllowed,
    bool AdminAllowed,
    bool StaffAllowed,
    string Notes);

public static class PermissionMatrixCatalog
{
    public static readonly IReadOnlyList<PermissionMatrixEntry> All =
    [
        new("Customer Read & History", "List, search customers & view session/invoice history", "GET /api/customers, /api/customers/{id}/sessions", true, true, true, "All active roles can search customers and view history."),
        new("Customer Create & Update", "Create & edit customer profiles (email, phone, active status)", "POST/PUT /api/customers", true, true, false, "Restricted to SUPER_ADMIN & ADMIN; duplicate phone/email rejected on server."),
        new("Staff Management", "List, create, edit & toggle staff accounts", "GET/POST/PUT /api/users, PUT /api/users/{id}/status", true, true, false, "ADMIN may manage STAFF only and cannot modify SUPER_ADMIN or ADMIN accounts."),
        new("Role Assignment", "Assign roles (STAFF / ADMIN / SUPER_ADMIN)", "PUT /api/users/{id}/roles", true, true, false, "ADMIN cannot assign ADMIN or SUPER_ADMIN; self-demotion and last-SUPER_ADMIN blocked."),
        new("Tax Settings", "Update cafe GST % & inclusive/exclusive policy", "PUT /api/settings/billing.*", true, false, false, "Read allowed for all roles; tax configuration writes restricted strictly to SUPER_ADMIN."),
        new("Pricing Rates & Packages", "Create, edit, activate/deactivate rates & packages", "POST/PUT /api/pricing/*", true, true, false, "Read of active catalog allowed for all; catalog mutations require SUPER_ADMIN or ADMIN."),
        new("Business Policies", "Manage cafe LAN/security policies & offers", "PUT /api/settings/{key}, POST/PATCH /api/offers", true, false, false, "Global LAN/security policy writes require SUPER_ADMIN; promotional offers (/api/offers) allow SUPER_ADMIN or ADMIN."),
        new("Audit Logs", "View & filter persisted security/billing audit logs", "GET /api/devices/logs/audit", true, true, false, "Restricted to SUPER_ADMIN & ADMIN; STAFF receives 403."),
        new("Notifications", "Read personal inbox & mark notifications read", "GET/POST /api/notifications/*", true, true, true, "Strictly user-scoped (RecipientUserId isolation); outbox diagnostics (/api/reports/notifications) require ADMIN+."),
        new("Financial Reports", "View revenue, branches, invoice balances & export CSV", "GET /api/reports/summary,branches,export/sessions.csv", true, true, false, "Restricted to SUPER_ADMIN & ADMIN; STAFF receives 403."),
        new("Inventory Reports", "View stock levels, movements, retail value & CSV", "GET /api/reports/inventory,export/inventory.csv", true, true, false, "Restricted to SUPER_ADMIN & ADMIN; retail valuation only (no unit cost column)."),
        new("Wallet Operations", "View wallet/ledger & debit prepaid wallet for invoice", "GET /api/customers/{id}/wallet*, POST /wallet-debits", true, true, true, "Counter wallet lookup & invoice debit allowed for STAFF+; cash top-up & wallet refunds require SUPER_ADMIN or ADMIN."),
        new("Refunds & Voids", "Process cash/wallet refunds & void unpaid invoices", "POST /api/billing/invoices/{id}/*refunds,void", true, true, false, "Requires SUPER_ADMIN or ADMIN and audit reason; STAFF receives 403.")
    ];
}

[ApiController]
[Route("api/permissions")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public class PermissionsController : ControllerBase
{
    private readonly GamingCafeDbContext _db;
    public PermissionsController(GamingCafeDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var permissions = await _db.Permissions
            .OrderBy(p => p.Module)
            .ThenBy(p => p.Action)
            .ToListAsync();

        return Ok(permissions);
    }
}
