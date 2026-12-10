using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using GamingCafe.Api.Data;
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
    public record RefreshRequest(string RefreshToken);
    public record LogoutRequest(string? RefreshToken = null);

    [EnableRateLimiting("AuthPolicy")]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest(new { message = "Username and password are required." });

        var result = await _authService.LoginUserWithRefreshAsync(req.Username, req.Password);
        if (result == null)
            return Unauthorized(new { message = "Invalid credentials or inactive account." });

        return Ok(new
        {
            token = result.Token,
            refreshToken = result.RefreshToken,
            accessTokenExpiresAtUtc = result.AccessTokenExpiresAtUtc,
            refreshTokenExpiresAtUtc = result.RefreshTokenExpiresAtUtc,
            user = new
            {
                id = result.User.Id,
                username = result.User.Username,
                email = result.User.Email,
                branchId = result.User.BranchId,
                roles = result.Roles,
                permissions = result.Permissions
            }
        });
    }

    [EnableRateLimiting("AuthPolicy")]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.RefreshToken))
            return BadRequest(new { message = "Refresh token is required." });

        var result = await _authService.RefreshStaffTokenAsync(req.RefreshToken, ct);
        if (result == null)
            return Unauthorized(new { message = "Invalid, expired, or revoked refresh token." });

        return Ok(new
        {
            token = result.Token,
            refreshToken = result.RefreshToken,
            accessTokenExpiresAtUtc = result.AccessTokenExpiresAtUtc,
            refreshTokenExpiresAtUtc = result.RefreshTokenExpiresAtUtc,
            user = new
            {
                id = result.User.Id,
                username = result.User.Username,
                email = result.User.Email,
                branchId = result.User.BranchId,
                roles = result.Roles,
                permissions = result.Permissions
            }
        });
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest? req, CancellationToken ct)
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(sub, out var userId))
            return Unauthorized(new { message = "Invalid user identity." });

        await _authService.LogoutStaffAsync(userId, req?.RefreshToken, ct);
        return Ok(new { message = "Signed out successfully." });
    }

    [EnableRateLimiting("AuthPolicy")]
    [HttpPost("device/challenge")]
    public async Task<IActionResult> RequestDeviceChallenge([FromBody] DeviceAuthChallengeRequestDto req)
    {
        var challenge = await _authService.CreateDeviceChallengeAsync(req);
        if (challenge == null)
            return Unauthorized(new { message = "Device challenge rejected. Ensure device is approved and active." });

        return Ok(challenge);
    }

    [EnableRateLimiting("AuthPolicy")]
    [HttpPost("device/login")]
    public async Task<IActionResult> DeviceLogin([FromBody] DeviceAuthRequestDto req)
    {
        var result = await _authService.AuthenticateDeviceAsync(req);
        if (result == null)
            return Unauthorized(new { message = "Device authentication failed or revoked." });

        return Ok(result);
    }

    [Authorize(Roles = "Device")]
    [HttpPost("device/renew")]
    public async Task<IActionResult> RenewDeviceCredential([FromBody] DeviceCredentialRenewalRequestDto req, CancellationToken ct)
    {
        var claim = User.FindFirstValue("device_id") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        var thumbprintClaim = User.FindFirstValue("thumbprint");
        if (!Guid.TryParse(claim, out var tokenDeviceId) || tokenDeviceId != req.DeviceId ||
            string.IsNullOrWhiteSpace(thumbprintClaim) ||
            !string.Equals(thumbprintClaim, req.CurrentThumbprint, StringComparison.OrdinalIgnoreCase))
            return Forbid();

        var renewed = await _authService.RenewDeviceCredentialAsync(req, ct);
        if (renewed == null)
            return Unauthorized(new { message = "Credential renewal rejected. Verify device status and new key signature." });

        return Ok(renewed);
    }

    [Authorize]
    [HttpGet("me")]
    public IActionResult GetCurrentUser()
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var name = User.FindFirstValue(ClaimTypes.Name);
        var branchId = User.FindFirstValue("branch_id") ?? BranchDefaults.DefaultBranchId.ToString();
        var roles = User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        var perms = User.FindAll("permission").Select(c => c.Value).ToList();

        return Ok(new { id = sub, username = name, branchId, roles, permissions = perms });
    }
}

[ApiController]
[Route("api/users")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public class UsersController : ControllerBase
{
    private static readonly HashSet<string> ValidRoleCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUPER_ADMIN", "ADMIN", "STAFF"
    };
    private readonly GamingCafeDbContext _db;
    private readonly IAuthService _authService;
    private readonly IBranchAccessService _branchAccess;

    public UsersController(
        GamingCafeDbContext db,
        IAuthService authService,
        IBranchAccessService branchAccess)
    {
        _db = db;
        _authService = authService;
        _branchAccess = branchAccess;
    }

    private Guid GetActorUserId()
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(sub, out var id) ? id : Guid.Empty;
    }

    private bool IsCallerSuperAdmin() => User.IsInRole("SUPER_ADMIN");

    private static List<string> NormalizeRoles(IEnumerable<string>? roles) =>
        (roles ?? [])
        .Where(role => !string.IsNullOrWhiteSpace(role))
        .Select(role => role.Trim().ToUpperInvariant())
        .Distinct(StringComparer.Ordinal)
        .ToList();

    private static bool IsValidEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) || (email.Trim().Length <= 100 &&
            System.Text.RegularExpressions.Regex.IsMatch(email.Trim(), @"^[^\s@]+@[^\s@]+\.[^\s@]+$"));

    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? search = null,
        [FromQuery] string? role = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 100,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDir = null,
        CancellationToken ct = default)
    {
        if (offset < 0 || limit < 1 || limit > 100)
            return BadRequest(new { message = "Invalid pagination bounds." });

        var scope = await _branchAccess.ResolveScopeAsync(User, null, ct);
        var query = _db.Users.AsNoTracking()
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .AsQueryable();

        if (scope.FilterBranchId.HasValue)
            query = query.Where(u => u.BranchId == scope.FilterBranchId.Value);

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

        var totalCount = await query.CountAsync(ct);
        Response.Headers["X-Total-Count"] = totalCount.ToString();
        var descending = string.Equals(sortDir?.Trim(), "desc", StringComparison.OrdinalIgnoreCase);
        var ordered = (sortBy?.Trim().ToLowerInvariant()) switch
        {
            "email" => descending ? query.OrderByDescending(u => u.Email ?? "").ThenBy(u => u.Id) : query.OrderBy(u => u.Email ?? "").ThenBy(u => u.Id),
            "created" or "createdat" => descending ? query.OrderByDescending(u => u.CreatedAt).ThenBy(u => u.Id) : query.OrderBy(u => u.CreatedAt).ThenBy(u => u.Id),
            "status" or "isactive" => descending ? query.OrderByDescending(u => u.IsActive).ThenBy(u => u.Username).ThenBy(u => u.Id) : query.OrderBy(u => u.IsActive).ThenBy(u => u.Username).ThenBy(u => u.Id),
            _ => descending ? query.OrderByDescending(u => u.Username).ThenBy(u => u.Id) : query.OrderBy(u => u.Username).ThenBy(u => u.Id)
        };

        var users = await ordered
            .Skip(offset)
            .Take(limit)
            .Select(u => new
            {
                u.Id,
                u.Username,
                u.Email,
                u.BranchId,
                u.IsActive,
                u.TokenVersion,
                u.CreatedAt,
                u.UpdatedAt,
                Roles = u.UserRoles.Select(ur => ur.Role!.Code).ToList()
            })
            .ToListAsync(ct);

        return Ok(users);
    }

    public record CreateUserRequest(string Username, string? Email, string Password, List<string>? Roles, Guid? BranchId = null);
    public record UpdateUserRequest(string? Username, string? Email, string? Password, List<string>? Roles, bool? IsActive, Guid? BranchId = null);
    public record AssignRolesRequest(List<string>? Roles);

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest req, CancellationToken ct = default)
    {
        var username = req.Username?.Trim() ?? string.Empty;
        var email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
        var password = req.Password ?? string.Empty;
        if (username.Length < 3 || username.Length > 100 || password.Length < 8)
            return BadRequest(new { message = "Username (3-100 chars) and password (at least 8 characters) are required." });
        if (!IsValidEmail(email))
            return BadRequest(new { message = "Enter a valid email address." });

        var requestedRoles = NormalizeRoles(req.Roles);
        if (requestedRoles.Count == 0 || requestedRoles.Any(role => !ValidRoleCodes.Contains(role)))
            return BadRequest(new { message = "At least one valid role (SUPER_ADMIN, ADMIN, STAFF) is required." });

        bool callerIsSuperAdmin = IsCallerSuperAdmin();
        if (!callerIsSuperAdmin && requestedRoles.Any(role => role is "SUPER_ADMIN" or "ADMIN"))
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only SUPER_ADMIN may assign privileged ADMIN or SUPER_ADMIN roles." });

        var scope = await _branchAccess.ResolveScopeAsync(User, req.BranchId, ct);
        var targetBranchId = req.BranchId ?? scope.EffectiveBranchId;
        if (!callerIsSuperAdmin && targetBranchId != scope.UserBranchId)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "You can only create staff within your assigned branch." });

        if (targetBranchId != BranchDefaults.DefaultBranchId && !await _db.Branches.AnyAsync(b => b.Id == targetBranchId, ct))
            return BadRequest(new { message = "Specified branch does not exist." });

        if (await _db.Users.AnyAsync(u => u.Username.ToLower() == username.ToLower(), ct))
            return Conflict(new { message = "Username already exists." });

        if (email != null && await _db.Users.AnyAsync(u => u.Email != null && u.Email.ToLower() == email.ToLower(), ct))
            return Conflict(new { message = "Email already exists." });

        var dbRoles = await _db.Roles.Where(r => requestedRoles.Contains(r.Code)).ToListAsync(ct);
        if (dbRoles.Count != requestedRoles.Count)
            return BadRequest(new { message = "One or more specified roles do not exist." });

        var now = DateTime.UtcNow;
        var user = new User
        {
            BranchId = targetBranchId,
            Username = username,
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            IsActive = true,
            TokenVersion = 1,
            CreatedAt = now,
            UpdatedAt = now
        };

        foreach (var r in dbRoles)
        {
            user.UserRoles.Add(new UserRole { RoleId = r.Id, UserId = user.Id, AssignedAt = now });
        }

        await _db.Users.AddAsync(user, ct);
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = GetActorUserId() is var actorId && actorId != Guid.Empty ? actorId : null,
            Action = "USER_CREATED",
            TargetType = "User",
            TargetId = user.Id,
            Details = System.Text.Json.JsonSerializer.Serialize(new { user.Username, user.BranchId, roles = requestedRoles }),
            OccurredAt = now
        });
        await _db.SaveChangesAsync(ct);

        return CreatedAtAction(nameof(GetAll), new { id = user.Id }, new
        {
            user.Id,
            user.Username,
            user.Email,
            user.BranchId,
            user.IsActive,
            Roles = requestedRoles
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateUserRequest req, CancellationToken ct = default)
    {
        var user = await _db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user == null)
            return NotFound(new { message = "Staff user not found." });

        await _branchAccess.EnsureEntityBranchAsync(User, user.BranchId, null, ct);

        bool callerIsSuperAdmin = User.IsInRole("SUPER_ADMIN");
        var actorId = GetActorUserId();
        var currentRoles = user.UserRoles.Select(ur => ur.Role?.Code ?? "").Where(c => !string.IsNullOrEmpty(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var targetIsSuperAdmin = currentRoles.Contains("SUPER_ADMIN", StringComparer.OrdinalIgnoreCase);

        var requestedRoles = NormalizeRoles(req.Roles ?? currentRoles);
        if (requestedRoles.Count == 0 || requestedRoles.Any(role => !ValidRoleCodes.Contains(role)))
            return BadRequest(new { message = "At least one valid role (SUPER_ADMIN, ADMIN, STAFF) is required." });

        bool requestingSuperAdmin = requestedRoles.Contains("SUPER_ADMIN", StringComparer.OrdinalIgnoreCase);
        if (!callerIsSuperAdmin && (currentRoles.Any(role => role is "SUPER_ADMIN" or "ADMIN") ||
            requestedRoles.Any(role => role is "SUPER_ADMIN" or "ADMIN")))
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only SUPER_ADMIN may manage or assign ADMIN or SUPER_ADMIN accounts." });

        bool rolesChanged = !currentRoles.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .SequenceEqual(requestedRoles.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

        if (actorId == id)
        {
            if (rolesChanged || req.IsActive == false)
                return Conflict(new { message = "You cannot modify your own roles or deactivate your own account." });
        }

        if (targetIsSuperAdmin && user.IsActive && (req.IsActive == false || !requestingSuperAdmin))
        {
            bool hasOtherSuperAdmin = await _db.Users.AnyAsync(u =>
                u.Id != id && u.IsActive && u.UserRoles.Any(ur => ur.Role!.Code == "SUPER_ADMIN"), ct);
            if (!hasOtherSuperAdmin)
                return Conflict(new { message = "Cannot demote or deactivate the last active SUPER_ADMIN account." });
        }

        if (req.BranchId.HasValue && req.BranchId.Value != user.BranchId)
        {
            if (!callerIsSuperAdmin)
                return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only SUPER_ADMIN may reassign staff to another branch." });
            if (req.BranchId.Value != BranchDefaults.DefaultBranchId && !await _db.Branches.AnyAsync(b => b.Id == req.BranchId.Value, ct))
                return BadRequest(new { message = "Specified branch does not exist." });
            user.BranchId = req.BranchId.Value;
        }

        if (!string.IsNullOrWhiteSpace(req.Username))
        {
            var nextUsername = req.Username.Trim();
            if (!string.Equals(nextUsername, user.Username, StringComparison.OrdinalIgnoreCase) &&
                await _db.Users.AnyAsync(u => u.Id != id && u.Username.ToLower() == nextUsername.ToLower(), ct))
                return Conflict(new { message = "Username already exists." });
            user.Username = nextUsername;
        }

        if (req.Email != null)
        {
            var nextEmail = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
            if (!IsValidEmail(nextEmail))
                return BadRequest(new { message = "Enter a valid email address." });
            if (nextEmail != null && await _db.Users.AnyAsync(u => u.Id != id && u.Email != null && u.Email.ToLower() == nextEmail.ToLower(), ct))
                return Conflict(new { message = "Email already exists." });
            user.Email = nextEmail;
        }

        if (!string.IsNullOrWhiteSpace(req.Password))
        {
            user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password);
        }

        if (req.IsActive.HasValue)
        {
            user.IsActive = req.IsActive.Value;
        }

        var dbRoles = await _db.Roles.Where(r => requestedRoles.Contains(r.Code)).ToListAsync(ct);
        if (dbRoles.Count != requestedRoles.Count)
            return BadRequest(new { message = "One or more specified roles do not exist." });

        var now = DateTime.UtcNow;
        if (rolesChanged)
        {
            _db.UserRoles.RemoveRange(user.UserRoles);
            user.UserRoles.Clear();
            foreach (var r in dbRoles)
            {
                user.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = r.Id, AssignedAt = now });
            }
        }

        user.UpdatedAt = now;
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = actorId,
            Action = "USER_UPDATED",
            TargetType = "User",
            TargetId = user.Id,
            Details = System.Text.Json.JsonSerializer.Serialize(new
            {
                previousRoles = currentRoles,
                newRoles = requestedRoles,
                user.BranchId,
                user.IsActive,
                passwordReset = !string.IsNullOrWhiteSpace(req.Password)
            }),
            OccurredAt = now
        });
        await _db.SaveChangesAsync(ct);

        await _authService.RevokeUserTokensAsync(user.Id, "STAFF_ACCOUNT_UPDATED", ct);

        return Ok(new
        {
            user.Id,
            user.Username,
            user.Email,
            user.BranchId,
            user.IsActive,
            user.TokenVersion,
            Roles = requestedRoles
        });
    }

    [HttpPut("{id:guid}/roles")]
    public Task<IActionResult> AssignRoles(Guid id, [FromBody] AssignRolesRequest req, CancellationToken ct = default) =>
        Update(id, new UpdateUserRequest(null, null, null, req.Roles, null), ct);

    [HttpPut("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] bool isActive, CancellationToken ct = default)
    {
        var user = await _db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user == null) return NotFound();

        await _branchAccess.EnsureEntityBranchAsync(User, user.BranchId, null, ct);

        var actorId = GetActorUserId();
        bool callerIsSuperAdmin = User.IsInRole("SUPER_ADMIN");
        bool targetIsPrivileged = user.UserRoles.Any(ur => ur.Role?.Code is "SUPER_ADMIN" or "ADMIN");
        bool targetIsSuperAdmin = user.UserRoles.Any(ur => string.Equals(ur.Role?.Code, "SUPER_ADMIN", StringComparison.OrdinalIgnoreCase));
        if (!callerIsSuperAdmin && targetIsPrivileged)
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "Only SUPER_ADMIN may change status of ADMIN or SUPER_ADMIN accounts." });
        if (actorId == id && !isActive)
            return Conflict(new { message = "You cannot deactivate your own account." });
        if (targetIsSuperAdmin && !isActive && user.IsActive)
        {
            bool hasOtherSuperAdmin = await _db.Users.AnyAsync(u =>
                u.Id != id && u.IsActive && u.UserRoles.Any(ur => ur.Role!.Code == "SUPER_ADMIN"), ct);
            if (!hasOtherSuperAdmin)
                return Conflict(new { message = "Cannot deactivate the last active SUPER_ADMIN account." });
        }

        var now = DateTime.UtcNow;
        user.IsActive = isActive;
        user.UpdatedAt = now;
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = actorId,
            Action = "USER_STATUS_UPDATED",
            TargetType = "User",
            TargetId = user.Id,
            Details = System.Text.Json.JsonSerializer.Serialize(new { user.IsActive }),
            OccurredAt = now
        });
        await _db.SaveChangesAsync(ct);

        if (!isActive)
            await _authService.RevokeUserTokensAsync(user.Id, "USER_DEACTIVATED", ct);

        return Ok(new { user.Id, user.IsActive, user.UpdatedAt });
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
