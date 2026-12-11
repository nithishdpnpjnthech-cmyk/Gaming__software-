using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

/// <summary>Local operator bootstrap. There is deliberately no HTTP setup endpoint.</summary>
public static class FirstAdminProvisioner
{
    internal const string Marker = "first_admin_provisioned";

    public static async Task ProvisionAsync(GamingCafeDbContext db, bool authorizedLocalOperator,
        string username, string password, CancellationToken ct = default)
    {
        if (!authorizedLocalOperator) throw new UnauthorizedAccessException("An elevated local operator is required.");
        username = username?.Trim() ?? "";
        if (username.Length is < 3 or > 100 || string.IsNullOrWhiteSpace(password) || password.Length < 12)
            throw new ArgumentException("Username must contain 3-100 characters and password at least 12 characters.");

        // PostgreSQL's transaction-scoped lock serializes competing bootstrap processes.
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        if (db.Database.IsNpgsql())
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(714513320)", ct);
        if (await db.Users.AnyAsync(ct) || await db.SystemSettings.AnyAsync(x => x.SettingKey == Marker, ct))
        {
            db.AuditLogs.Add(new AuditLog
            {
                Action = "FIRST_ADMIN_PROVISION",
                TargetType = "User",
                Details = """{"ActorType":"LOCAL_OPERATOR","Outcome":"DENIED","Reason":"ALREADY_INITIALIZED"}"""
            });
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
            throw new InvalidOperationException("First administrator provisioning is permanently closed for this installation.");
        }

        var role = await db.Roles.SingleOrDefaultAsync(x => x.Code == "SUPER_ADMIN", ct);
        if (role == null)
        {
            role = new Role { Code = "SUPER_ADMIN", Name = "Super Administrator", IsSystemRole = true };
            db.Roles.Add(role);
        }
        var user = new User { Username = username, PasswordHash = BCrypt.Net.BCrypt.HashPassword(password), IsActive = true };
        user.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
        db.Users.Add(user);
        db.SystemSettings.Add(new SystemSetting { SettingKey = Marker, SettingValue = "true" });
        db.AuditLogs.Add(new AuditLog
        {
            Action = "FIRST_ADMIN_PROVISION",
            TargetType = "User",
            TargetId = user.Id,
            Details = """{"ActorType":"LOCAL_OPERATOR","Outcome":"SUCCESS"}"""
        });
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
    }
}
