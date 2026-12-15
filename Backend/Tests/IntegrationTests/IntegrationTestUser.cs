using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.IntegrationTests;

internal static class IntegrationTestUser
{
    public static Task<User> CreateAsync(GamingCafeDbContext db, CancellationToken ct = default) =>
        CreateAsync(db, "ADMIN", ct);

    public static async Task<User> CreateAsync(GamingCafeDbContext db, string roleCode, CancellationToken ct = default)
    {
        var user = new User
        {
            Username = $"integration-{Guid.NewGuid():N}",
            PasswordHash = "test-token-only"
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        await AttachRoleAsync(db, user, roleCode, ct);
        return user;
    }

    public static async Task AttachRoleAsync(GamingCafeDbContext db, User user, string roleCode = "ADMIN", CancellationToken ct = default)
    {
        var role = await db.Roles.FirstOrDefaultAsync(r => r.Code == roleCode, ct);
        if (role is null)
        {
            role = new Role
            {
                Code = roleCode,
                Name = roleCode,
                IsSystemRole = true
            };
            db.Roles.Add(role);
            await db.SaveChangesAsync(ct);
        }

        if (!await db.UserRoles.AnyAsync(ur => ur.UserId == user.Id && ur.RoleId == role.Id, ct))
        {
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
            await db.SaveChangesAsync(ct);
        }

        await db.Entry(user).ReloadAsync(ct);
    }

    /// <summary>
    /// Roles are authoritative from the database, so a token that merely claims a role is not enough:
    /// make the database agree with the role being exercised, then issue the token.
    /// </summary>
    public static async Task<string> TokenAsync(GamingCafeDbContext db, IJwtTokenService jwt, User user, string roleCode)
    {
        user = await db.Users.SingleAsync(u => u.Id == user.Id);
        var current = await db.UserRoles.Where(ur => ur.UserId == user.Id).Include(ur => ur.Role).ToListAsync();
        if (!(current.Count == 1 && current[0].Role?.Code == roleCode))
        {
            db.UserRoles.RemoveRange(current);
            await db.SaveChangesAsync();
            await AttachRoleAsync(db, user, roleCode);
        }
        return jwt.GenerateUserToken(user, [roleCode], []);
    }
}
