using System;
using System.Linq;
using GamingCafe.Api.Models;

namespace GamingCafe.Api.Data;

/// <summary>
/// Mirrors Database/Seeds/02_seeds.sql for the in-memory database, so local runs
/// without PostgreSQL still have roles, permissions and the default admin account.
/// </summary>
public static class InMemoryDevSeeder
{
    private static readonly Guid SuperAdminRoleId = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid AdminRoleId = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid StaffRoleId = Guid.Parse("00000000-0000-0000-0000-000000000003");
    private static readonly Guid AdminUserId = Guid.Parse("00000000-0000-0000-0000-000000000100");

    // BCrypt hash for 'Admin@12345' (same value as 02_seeds.sql).
    private const string AdminPasswordHash = "$2a$11$O2Gq5cXD4ndnr2WxIprdTuxaDwUTuX2wEx5stjmUvg3tSrgxvgmQq";

    private static readonly (string Code, string Module, string Action, string Description)[] PermissionRows =
    {
        ("users:read", "Users", "read", "View users list and details"),
        ("users:write", "Users", "write", "Create and edit users"),
        ("users:delete", "Users", "delete", "Deactivate or remove users"),
        ("roles:read", "Roles", "read", "View roles and permissions"),
        ("roles:write", "Roles", "write", "Manage roles and assignments"),
        ("devices:read", "Devices", "read", "View devices and live status"),
        ("devices:approve", "Devices", "approve", "Approve pending gaming PCs"),
        ("devices:reject", "Devices", "reject", "Reject device enrollment"),
        ("devices:revoke", "Devices", "revoke", "Revoke device credentials"),
        ("commands:dispatch", "Commands", "dispatch", "Send remote commands to PCs"),
        ("commands:read", "Commands", "read", "View command history and logs"),
        ("logs:read", "Logs", "read", "View audit, security, and agent logs"),
        ("settings:read", "Settings", "read", "View system settings"),
        ("settings:write", "Settings", "write", "Modify system settings"),
        ("dashboard:read", "Dashboard", "read", "View real-time dashboard telemetry"),
    };

    public static void Seed(GamingCafeDbContext db)
    {
        if (!db.Branches.Any(b => b.Id == Branch.DefaultBranchId))
        {
            db.Branches.Add(new Branch { Id = Branch.DefaultBranchId, Code = "DEFAULT", Name = "Default" });
            db.SaveChanges();
        }

        if (db.Users.Any())
            return;

        db.Roles.AddRange(
            new Role { Id = SuperAdminRoleId, Code = "SUPER_ADMIN", Name = "Super Administrator", IsSystemRole = true },
            new Role { Id = AdminRoleId, Code = "ADMIN", Name = "Administrator", IsSystemRole = true },
            new Role { Id = StaffRoleId, Code = "STAFF", Name = "Staff Member", IsSystemRole = true });

        var permissions = PermissionRows.Select((p, i) => new Permission
        {
            Id = Guid.Parse($"10000000-0000-0000-0000-{i + 1:D12}"),
            Code = p.Code,
            Module = p.Module,
            Action = p.Action,
            Description = p.Description,
        }).ToList();
        db.Permissions.AddRange(permissions);

        foreach (var p in permissions)
        {
            db.RolePermissions.Add(new RolePermission { RoleId = SuperAdminRoleId, PermissionId = p.Id });
            if (p.Code is not ("settings:write" or "users:delete"))
                db.RolePermissions.Add(new RolePermission { RoleId = AdminRoleId, PermissionId = p.Id });
            if (p.Action == "read")
                db.RolePermissions.Add(new RolePermission { RoleId = StaffRoleId, PermissionId = p.Id });
        }

        db.Users.Add(new User
        {
            Id = AdminUserId,
            Username = "admin",
            Email = "admin@gamingcafe.lan",
            PasswordHash = AdminPasswordHash,
            IsActive = true,
        });
        db.UserRoles.Add(new UserRole { UserId = AdminUserId, RoleId = SuperAdminRoleId });

        db.SaveChanges();
    }
}
