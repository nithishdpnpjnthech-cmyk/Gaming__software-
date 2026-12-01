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

    [EnableRateLimiting("AuthPolicy")]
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

    [Authorize]
    [HttpGet("me")]
    public IActionResult GetCurrentUser()
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var name = User.FindFirstValue(ClaimTypes.Name);
        var roles = User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        var perms = User.FindAll("permission").Select(c => c.Value).ToList();

        return Ok(new { id = sub, username = name, roles, permissions = perms });
    }
}

[ApiController]
[Route("api/users")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public class UsersController : ControllerBase
{
    private readonly GamingCafeDbContext _db;

    public UsersController(GamingCafeDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var users = await _db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .OrderBy(u => u.Username)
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

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest(new { message = "Username and password are required." });

        if (await _db.Users.AnyAsync(u => u.Username.ToLower() == req.Username.ToLower()))
            return Conflict(new { message = "Username already exists." });

        var user = new User
        {
            Username = req.Username,
            Email = req.Email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        if (req.Roles != null && req.Roles.Count > 0)
        {
            var dbRoles = await _db.Roles.Where(r => req.Roles.Contains(r.Code)).ToListAsync();
            foreach (var r in dbRoles)
            {
                user.UserRoles.Add(new UserRole { RoleId = r.Id, UserId = user.Id });
            }
        }

        await _db.Users.AddAsync(user);
        await _db.SaveChangesAsync();

        return CreatedAtAction(nameof(GetAll), new { id = user.Id }, new { user.Id, user.Username });
    }

    [HttpPut("{id:guid}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, [FromBody] bool isActive)
    {
        var user = await _db.Users.FindAsync(id);
        if (user == null) return NotFound();

        user.IsActive = isActive;
        user.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        return Ok(new { user.Id, user.IsActive });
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
