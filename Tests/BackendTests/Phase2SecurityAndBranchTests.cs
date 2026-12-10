using System.Security.Claims;
using FluentAssertions;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GamingCafe.Api.Tests;

public sealed class Phase2SecurityAndBranchTests
{
    [Fact]
    public async Task AuditFeed_IsAvailableOnlyToUnscopedSuperAdministrator()
    {
        await using var db = CreateDb();
        var branch = Guid.NewGuid();
        var admin = new User { Id = Guid.NewGuid(), BranchId = branch, Username = "audit-admin", PasswordHash = "x", IsActive = true };
        var owner = new User { Id = Guid.NewGuid(), BranchId = branch, Username = "audit-owner", PasswordHash = "x", IsActive = true };
        db.Users.AddRange(admin, owner);
        db.AuditLogs.Add(new AuditLog { Action = "AUDIT_TEST", TargetType = "System", OccurredAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var context = new DefaultHttpContext { User = BuildPrincipal(admin.Id, admin.Username, branch, "ADMIN") };
        var access = new BranchAccessService(db, new HttpContextAccessor { HttpContext = context });
        var controller = new DeviceLogsController(new LogRepository(db), db, access)
        {
            ControllerContext = new ControllerContext { HttpContext = context }
        };
        (await controller.GetAuditLogs()).Should().BeOfType<ForbidResult>();

        context.User = BuildPrincipal(owner.Id, owner.Username, branch, "SUPER_ADMIN");
        (await controller.GetAuditLogs()).Should().BeOfType<OkObjectResult>();
        context.Request.Headers["X-Branch-Id"] = BranchDefaults.DefaultBranchId.ToString();
        (await controller.GetAuditLogs()).Should().BeOfType<ForbidResult>();
    }

    private static IConfiguration CreateJwtConfig() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:SecretKey"] = "GamingCafePhase2TestSecretKey_Minimum32Bytes!",
            ["Jwt:Issuer"] = "GamingCafeTest",
            ["Jwt:Audience"] = "GamingCafeTestClients",
            ["Jwt:UserTokenExpiryMinutes"] = "15",
            ["Jwt:RefreshTokenExpiryDays"] = "7",
            ["Jwt:DeviceTokenExpiryMinutes"] = "60"
        }).Build();

    private static GamingCafeDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase($"phase2-{Guid.NewGuid():N}")
            .Options);

    private static ClaimsPrincipal BuildPrincipal(Guid userId, string username, Guid branchId, params string[] roles)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("sub", userId.ToString()),
            new(ClaimTypes.Name, username),
            new("branch_id", branchId.ToString()),
            new("token_type", "user")
        };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset UtcNowValue { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => UtcNowValue;
    }

    [Fact]
    public async Task StaffRefreshToken_RotatesCleanly_DetectsReuse_AndRevokesFamilyAndTokenVersion()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var role = new Role { Id = Guid.NewGuid(), Code = "ADMIN", Name = "Admin" };
        var perm = new Permission { Id = Guid.NewGuid(), Code = "devices:read", Module = "devices", Action = "read" };
        var user = new User
        {
            Id = Guid.NewGuid(),
            BranchId = BranchDefaults.DefaultBranchId,
            Username = "op_refresh",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("StrongPass!123"),
            IsActive = true,
            TokenVersion = 1
        };
        db.Roles.Add(role);
        db.Permissions.Add(perm);
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionId = perm.Id });
        db.Users.Add(user);
        db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
        await db.SaveChangesAsync();

        var jwt = new JwtTokenService(CreateJwtConfig());
        var auth = new AuthService(new UserRepository(db), new DeviceRepository(db), new LogRepository(db), jwt, db, clock);

        var session1 = await auth.LoginUserWithRefreshAsync("op_refresh", "StrongPass!123");
        session1.Should().NotBeNull();
        session1!.RefreshToken.Should().NotBeNullOrWhiteSpace();

        // Normal rotation issues new tokens and marks first token rotated
        var session2 = await auth.RefreshStaffTokenAsync(session1.RefreshToken);
        session2.Should().NotBeNull();
        session2!.RefreshToken.Should().NotBe(session1.RefreshToken);
        session2.Token.Should().NotBeNullOrWhiteSpace();

        // Replaying old session1 refresh token triggers reuse detection & invalidates family + increments TokenVersion
        var replay = await auth.RefreshStaffTokenAsync(session1.RefreshToken);
        replay.Should().BeNull();

        (await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).TokenVersion.Should().BeGreaterThan(1);
        (await db.SecurityEvents.AnyAsync(e => e.EventType == "REFRESH_TOKEN_REUSE")).Should().BeTrue();

        // Even session2 token is now unusable because entire token family was revoked on reuse detection
        var afterReuse = await auth.RefreshStaffTokenAsync(session2.RefreshToken);
        afterReuse.Should().BeNull();
    }

    [Fact]
    public async Task StaffRefreshToken_RejectsExpiredAndLogoutRevokedTokens()
    {
        await using var db = CreateDb();
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var role = new Role { Id = Guid.NewGuid(), Code = "STAFF", Name = "Staff" };
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = "cashier_exp",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("Pass!123456"),
            IsActive = true
        };
        db.Roles.Add(role);
        db.Users.Add(user);
        db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
        await db.SaveChangesAsync();

        var jwt = new JwtTokenService(CreateJwtConfig());
        var auth = new AuthService(new UserRepository(db), new DeviceRepository(db), new LogRepository(db), jwt, db, clock);

        var loginA = await auth.LoginUserWithRefreshAsync("cashier_exp", "Pass!123456");
        loginA.Should().NotBeNull();
        await auth.LogoutStaffAsync(user.Id, loginA!.RefreshToken);
        (await auth.RefreshStaffTokenAsync(loginA.RefreshToken)).Should().BeNull();

        var loginB = await auth.LoginUserWithRefreshAsync("cashier_exp", "Pass!123456");
        loginB.Should().NotBeNull();
        clock.UtcNowValue = clock.UtcNowValue.AddDays(8);
        (await auth.RefreshStaffTokenAsync(loginB!.RefreshToken)).Should().BeNull();
    }

    [Fact]
    public async Task UsersController_EnforcesRoleHierarchy_SelfProtection_LastSuperAdmin_AndTokenVersionBump()
    {
        await using var db = CreateDb();
        var rSuper = new Role { Id = Guid.NewGuid(), Code = "SUPER_ADMIN", Name = "Super Admin" };
        var rAdmin = new Role { Id = Guid.NewGuid(), Code = "ADMIN", Name = "Admin" };
        var rStaff = new Role { Id = Guid.NewGuid(), Code = "STAFF", Name = "Staff" };
        db.Roles.AddRange(rSuper, rAdmin, rStaff);

        var superUser = new User { Id = Guid.NewGuid(), Username = "owner", PasswordHash = "x", IsActive = true, TokenVersion = 1 };
        var adminUser = new User { Id = Guid.NewGuid(), Username = "manager", PasswordHash = "x", IsActive = true, TokenVersion = 1 };
        var staffUser = new User { Id = Guid.NewGuid(), Username = "cashier", PasswordHash = "x", IsActive = true, TokenVersion = 1 };
        db.Users.AddRange(superUser, adminUser, staffUser);
        db.UserRoles.AddRange(
            new UserRole { UserId = superUser.Id, RoleId = rSuper.Id },
            new UserRole { UserId = adminUser.Id, RoleId = rAdmin.Id },
            new UserRole { UserId = staffUser.Id, RoleId = rStaff.Id });
        await db.SaveChangesAsync();

        var jwt = new JwtTokenService(CreateJwtConfig());
        var auth = new AuthService(new UserRepository(db), new DeviceRepository(db), new LogRepository(db), jwt, db);
        var branchAccess = new BranchAccessService(db);

        var asAdmin = new UsersController(db, auth, branchAccess)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = BuildPrincipal(adminUser.Id, "manager", BranchDefaults.DefaultBranchId, "ADMIN") } }
        };

        // ADMIN cannot create or escalate anyone to SUPER_ADMIN
        var createSuper = await asAdmin.Create(new UsersController.CreateUserRequest("rogue", null, "Pass12345!", ["SUPER_ADMIN"]), CancellationToken.None);
        createSuper.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);

        var editSuper = await asAdmin.Update(superUser.Id, new UsersController.UpdateUserRequest("owner", null, null, ["STAFF"], true), CancellationToken.None);
        editSuper.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);

        // Self-deactivation and self role modification blocked
        var selfDeactivate = await asAdmin.UpdateStatus(adminUser.Id, false, CancellationToken.None);
        // An ADMIN targeting an ADMIN account (including itself) is refused by the privileged-target rule before the self-check.
        selfDeactivate.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(403);

        var asSuper = new UsersController(db, auth, branchAccess)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = BuildPrincipal(superUser.Id, "owner", BranchDefaults.DefaultBranchId, "SUPER_ADMIN") } }
        };

        // Last active SUPER_ADMIN cannot be demoted or deactivated
        var demoteLastSuper = await asSuper.Update(superUser.Id, new UsersController.UpdateUserRequest("owner", null, null, ["ADMIN"], true), CancellationToken.None);
        demoteLastSuper.Should().BeOfType<ConflictObjectResult>(); // also self! Check non-self last super admin:
        var otherSuperDemote = new UsersController(db, auth, branchAccess)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = BuildPrincipal(Guid.NewGuid(), "sys", BranchDefaults.DefaultBranchId, "SUPER_ADMIN") } }
        };
        var lastSuperConflict = await otherSuperDemote.UpdateStatus(superUser.Id, false, CancellationToken.None);
        lastSuperConflict.Should().BeOfType<ConflictObjectResult>();

        // Reassigning staff role bumps TokenVersion and records audit log
        var promoteStaff = await asSuper.Update(staffUser.Id, new UsersController.UpdateUserRequest("cashier", "cashier@cafe.lan", null, ["ADMIN"], true), CancellationToken.None);
        promoteStaff.Should().BeOfType<OkObjectResult>();

        var updatedStaff = await db.Users.Include(u => u.UserRoles).ThenInclude(ur => ur.Role).SingleAsync(u => u.Id == staffUser.Id);
        updatedStaff.TokenVersion.Should().Be(2);
        updatedStaff.UserRoles.Select(ur => ur.Role!.Code).Should().ContainSingle("ADMIN");
        (await db.AuditLogs.AnyAsync(a => a.TargetId == staffUser.Id && a.Action == "USER_UPDATED")).Should().BeTrue();
    }

    [Fact]
    public async Task BranchAccessService_And_BranchesController_EnforceStrictCrossBranchIsolation()
    {
        await using var db = CreateDb();
        var branchA = new Branch { Id = BranchDefaults.DefaultBranchId, Code = "MAIN", Name = "Main Branch", TimeZone = "Asia/Kolkata", TaxPercent = 18m, TaxInclusive = true, IsActive = true };
        var branchB = new Branch { Id = Guid.NewGuid(), Code = "SOUTH", Name = "South Branch", TimeZone = "Asia/Kolkata", TaxPercent = 18m, TaxInclusive = true, IsActive = true };
        var adminA = new User { Id = Guid.NewGuid(), BranchId = branchA.Id, Username = "admin_a", PasswordHash = "x", IsActive = true };
        var deviceB = new Device { Id = Guid.NewGuid(), BranchId = branchB.Id, DeviceCode = "SOUTH-PC-01", DisplayName = "South PC 1", RegistrationStatus = RegistrationStatuses.Approved };
        db.Branches.AddRange(branchA, branchB);
        db.Users.Add(adminA);
        db.Devices.Add(deviceB);
        await db.SaveChangesAsync();

        var httpCtx = new DefaultHttpContext { User = BuildPrincipal(adminA.Id, "admin_a", branchA.Id, "ADMIN") };
        httpCtx.Request.Headers["X-Branch-Id"] = branchB.Id.ToString();
        var branchAccess = new BranchAccessService(db, new HttpContextAccessor { HttpContext = httpCtx });

        // Branch A ADMIN sending X-Branch-Id of Branch B is strictly rejected and logged
        await FluentActions.Invoking(() => branchAccess.ResolveScopeAsync(httpCtx.User))
            .Should().ThrowAsync<BranchAccessException>()
            .Where(ex => ex.StatusCode == StatusCodes.Status403Forbidden);

        (await db.SecurityEvents.AnyAsync(e => e.EventType == "CROSS_BRANCH_ACCESS_DENIED")).Should().BeTrue();

        // Direct access by Branch A ADMIN to Branch B device without header also rejected
        httpCtx.Request.Headers.Remove("X-Branch-Id");
        await FluentActions.Invoking(() => branchAccess.EnsureEntityBranchAsync(httpCtx.User, deviceB.BranchId))
            .Should().ThrowAsync<BranchAccessException>();

        // SUPER_ADMIN can inspect Branch B explicitly and list/create branches cleanly
        var superPrincipal = BuildPrincipal(Guid.NewGuid(), "owner", branchA.Id, "SUPER_ADMIN");
        var scopeB = await branchAccess.ResolveScopeAsync(superPrincipal, branchB.Id);
        scopeB.EffectiveBranchId.Should().Be(branchB.Id);
        scopeB.FilterBranchId.Should().Be(branchB.Id);

        var branchSvc = new BranchManagementService(db, branchAccess);
        var created = await branchSvc.CreateBranchAsync(new CreateBranchRequest("WEST", "West Wing", "Asia/Kolkata", 18m, true), Guid.NewGuid());
        created.Code.Should().Be("WEST");
    }
}
