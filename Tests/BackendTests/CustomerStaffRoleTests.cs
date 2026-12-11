using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Models.DTOs;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace GamingCafe.Api.Tests;

public class CustomerStaffRoleTests
{
    private static GamingCafeDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new GamingCafeDbContext(options);
        db.Roles.AddRange(
            new Role { Id = Guid.NewGuid(), Code = "SUPER_ADMIN", Name = "Owner", IsSystemRole = true },
            new Role { Id = Guid.NewGuid(), Code = "ADMIN", Name = "Manager", IsSystemRole = true },
            new Role { Id = Guid.NewGuid(), Code = "STAFF", Name = "Cashier", IsSystemRole = true }
        );
        db.SaveChanges();
        return db;
    }

    private static UsersController CreateUsersController(GamingCafeDbContext db, Guid actorId, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, actorId.ToString()) };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new UsersController(db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
                }
            }
        };
    }

    [Fact]
    public async Task CustomerService_ValidatesRequiredName_AndRejectsDuplicatePhoneOrEmail()
    {
        using var db = CreateDb();
        var svc = new CustomerService(db);

        await FluentActions.Invoking(() => svc.SaveAsync(null, new SaveCustomerRequest("   ", null, null), Guid.NewGuid(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();

        var first = await svc.SaveAsync(null, new SaveCustomerRequest("Alice", "+91 9876543210", "Alice@Cafe.test"), Guid.NewGuid(), CancellationToken.None);
        first!.CustomerCode.Should().StartWith("CUST-");

        await FluentActions.Invoking(() => svc.SaveAsync(null, new SaveCustomerRequest("Bob", "+91 9876543210", "bob@cafe.test"), Guid.NewGuid(), CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();

        await FluentActions.Invoking(() => svc.SaveAsync(null, new SaveCustomerRequest("Bob", "+91 9876500000", "alice@cafe.test"), Guid.NewGuid(), CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>();

        // Updating the same record keeps its own phone/email cleanly
        var updated = await svc.SaveAsync(first.Id, new SaveCustomerRequest("Alice Updated", "+91 9876543210", "alice@cafe.test", false), Guid.NewGuid(), CancellationToken.None);
        updated.Should().NotBeNull();
        updated!.Name.Should().Be("Alice Updated");
        updated!.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task UsersController_EnforcesRoleEscalationGuards_AndLastSuperAdminProtection()
    {
        using var db = CreateDb();
        var superRole = await db.Roles.SingleAsync(r => r.Code == "SUPER_ADMIN");
        var adminRole = await db.Roles.SingleAsync(r => r.Code == "ADMIN");
        var staffRole = await db.Roles.SingleAsync(r => r.Code == "STAFF");

        var owner = new User { Id = Guid.NewGuid(), Username = "owner1", Email = "owner@cafe.test", PasswordHash = "hash", IsActive = true };
        var manager = new User { Id = Guid.NewGuid(), Username = "mgr1", Email = "mgr@cafe.test", PasswordHash = "hash", IsActive = true };
        owner.UserRoles.Add(new UserRole { UserId = owner.Id, RoleId = superRole.Id });
        manager.UserRoles.Add(new UserRole { UserId = manager.Id, RoleId = adminRole.Id });
        db.Users.AddRange(owner, manager);
        await db.SaveChangesAsync();

        typeof(UsersController).GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Should().ContainSingle(a => a.Roles == "SUPER_ADMIN,ADMIN");

        var adminCtrl = CreateUsersController(db, manager.Id, "ADMIN");
        // ADMIN cannot create ADMIN or SUPER_ADMIN
        var escalate = await adminCtrl.Create(new UsersController.CreateUserRequest("escalated", "e@cafe.test", "StrongPass1!", ["ADMIN"]));
        (escalate as ObjectResult)!.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // ADMIN can create STAFF
        var createdStaff = await adminCtrl.Create(new UsersController.CreateUserRequest("cashier1", "c1@cafe.test", "StrongPass1!", ["STAFF"]));
        (createdStaff as ObjectResult)!.StatusCode.Should().Be(StatusCodes.Status201Created);
        var cashier = await db.Users.Include(u => u.UserRoles).SingleAsync(u => u.Username == "cashier1");

        // ADMIN cannot edit SUPER_ADMIN or promote STAFF to ADMIN
        var editOwner = await adminCtrl.Update(owner.Id, new UsersController.UpdateUserRequest("hack@cafe.test", null, null));
        (editOwner as ObjectResult)!.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        var promoteByAdmin = await adminCtrl.AssignRoles(cashier.Id, new UsersController.AssignRolesRequest(["ADMIN"]));
        (promoteByAdmin as ObjectResult)!.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        // SUPER_ADMIN can promote STAFF -> ADMIN, and cannot deactivate self or remove last SUPER_ADMIN
        var ownerCtrl = CreateUsersController(db, owner.Id, "SUPER_ADMIN");
        var promoted = await ownerCtrl.AssignRoles(cashier.Id, new UsersController.AssignRolesRequest(["ADMIN"]));
        (promoted as OkObjectResult).Should().NotBeNull();

        var selfDeactivate = await ownerCtrl.UpdateStatus(owner.Id, false);
        (selfDeactivate as ConflictObjectResult).Should().NotBeNull();

        var demoteLastSuper = await ownerCtrl.AssignRoles(owner.Id, new UsersController.AssignRolesRequest(["ADMIN"]));
        (demoteLastSuper as ConflictObjectResult).Should().NotBeNull();

        // Invalid role and short password rejected
        var badPwd = await ownerCtrl.Create(new UsersController.CreateUserRequest("short", "s@cafe.test", "123", ["STAFF"]));
        (badPwd as BadRequestObjectResult).Should().NotBeNull();

        var badRole = await ownerCtrl.Create(new UsersController.CreateUserRequest("badrole", "b@cafe.test", "StrongPass1!", ["UNKNOWN"]));
        (badRole as BadRequestObjectResult).Should().NotBeNull();

        (await db.AuditLogs.CountAsync(a => a.Action == "USER_CREATED" || a.Action == "USER_UPDATED")).Should().BeGreaterThanOrEqualTo(2);
    }

    [Fact]
    public async Task SystemSettings_DeviceLogs_And_Reports_EnforcePoliciesAuditAndK04Rbac()
    {
        using var db = CreateDb();
        var actor = new User { Id = Guid.NewGuid(), Username = "owner", PasswordHash = "hash", IsActive = true };
        db.Users.Add(actor);
        db.AuditLogs.AddRange(
            new AuditLog { UserId = actor.Id, Action = "SESSION_RATE_CREATED", TargetType = "SessionRate", Details = "{\"Name\":\"VIP\"}", OccurredAt = DateTime.UtcNow.AddMinutes(-2) },
            new AuditLog { UserId = actor.Id, Action = "CUSTOMER_CREATED", TargetType = "Customer", Details = "{\"Name\":\"Alice\"}", OccurredAt = DateTime.UtcNow.AddMinutes(-1) });
        await db.SaveChangesAsync();

        var settingsRepo = new SystemSettingsRepository(db);
        var taxConfig = new TaxConfigurationProvider(settingsRepo);
        var logRepo = new LogRepository(db);
        var services = new ServiceCollection().AddSingleton<ILogRepository>(logRepo).BuildServiceProvider();

        var settingsCtrl = new SystemSettingsController(settingsRepo, taxConfig)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    RequestServices = services,
                    User = new ClaimsPrincipal(new ClaimsIdentity([
                        new Claim(ClaimTypes.NameIdentifier, actor.Id.ToString()),
                        new Claim(ClaimTypes.Role, "SUPER_ADMIN")
                    ], "Test"))
                }
            }
        };

        (await settingsCtrl.SetSetting("max_pending_devices", "0")).Should().BeOfType<BadRequestObjectResult>();
        (await settingsCtrl.SetSetting("max_pending_devices", "40")).Should().BeOfType<OkObjectResult>();

        var logsCtrl = new DeviceLogsController(logRepo);
        (await logsCtrl.GetAuditLogs(limit: 500)).Should().BeOfType<BadRequestObjectResult>();
        var filtered = await logsCtrl.GetAuditLogs(limit: 10, offset: 0, targetType: "SystemSetting", search: "max_pending_devices");
        var ok = filtered.Should().BeOfType<OkObjectResult>().Subject;
        var rows = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(ok.Value!)).RootElement;
        rows.GetArrayLength().Should().Be(1);
        rows[0].GetProperty("Action").GetString().Should().Be("SYSTEM_SETTING_UPDATED");

        typeof(ReportsController).GetMethod(nameof(ReportsController.GetSummary))!
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Should().ContainSingle(a => a.Roles == "SUPER_ADMIN,ADMIN");
        typeof(ReportsController).GetMethod(nameof(ReportsController.ExportSessionsCsv))!
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .Cast<AuthorizeAttribute>()
            .Should().ContainSingle(a => a.Roles == "SUPER_ADMIN,ADMIN");
    }

    [Fact]
    public async Task CustomerService_AndUsersController_SupportFormatValidation_ServerPagination_Filtering_AndSorting()
    {
        using var db = CreateDb();
        var svc = new CustomerService(db);

        await FluentActions.Invoking(() => svc.SaveAsync(null, new SaveCustomerRequest("Bad Phone", "12", null), Guid.NewGuid(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => svc.SaveAsync(null, new SaveCustomerRequest("Bad Email", null, "not-an-email"), Guid.NewGuid(), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();

        var actor = Guid.NewGuid();
        var c1 = await svc.SaveAsync(null, new SaveCustomerRequest("Alpha Player", "+91 9000000001", "alpha@cafe.test", true), actor, CancellationToken.None);
        var c2 = await svc.SaveAsync(null, new SaveCustomerRequest("Bravo Player", "+91 9000000002", "bravo@cafe.test", true), actor, CancellationToken.None);
        var c3 = await svc.SaveAsync(null, new SaveCustomerRequest("Charlie Player", "+91 9000000003", "charlie@cafe.test", false), actor, CancellationToken.None);
        var c4 = await svc.SaveAsync(null, new SaveCustomerRequest("Delta Player", "+91 9000000004", "delta@cafe.test", true), actor, CancellationToken.None);

        var (page1, total1) = await svc.SearchPagedAsync("Player", 0, 2, CancellationToken.None, isActive: true, sortBy: "name", sortDir: "desc");
        var (page2, total2) = await svc.SearchPagedAsync("Player", 2, 2, CancellationToken.None, isActive: true, sortBy: "name", sortDir: "desc");
        total1.Should().Be(3);
        total2.Should().Be(3);
        page1.Select(c => c.Id).Should().Equal(c4!.Id, c2!.Id);
        page2.Select(c => c.Id).Should().Equal(c1!.Id);

        var (inactiveOnly, inactiveTotal) = await svc.SearchPagedAsync(null, 0, 10, CancellationToken.None, isActive: false);
        inactiveTotal.Should().Be(1);
        inactiveOnly.Should().ContainSingle(c => c.Id == c3!.Id);

        var staffRole = await db.Roles.SingleAsync(r => r.Code == "STAFF");
        var ownerId = Guid.NewGuid();
        var u1 = new User { Id = Guid.NewGuid(), Username = "cashier_b", Email = "b@cafe.test", PasswordHash = "hash", IsActive = true, CreatedAt = DateTime.UtcNow.AddMinutes(-2) };
        var u2 = new User { Id = Guid.NewGuid(), Username = "cashier_a", Email = "a@cafe.test", PasswordHash = "hash", IsActive = true, CreatedAt = DateTime.UtcNow.AddMinutes(-1) };
        var u3 = new User { Id = Guid.NewGuid(), Username = "cashier_off", Email = "off@cafe.test", PasswordHash = "hash", IsActive = false, CreatedAt = DateTime.UtcNow };
        u1.UserRoles.Add(new UserRole { UserId = u1.Id, RoleId = staffRole.Id });
        u2.UserRoles.Add(new UserRole { UserId = u2.Id, RoleId = staffRole.Id });
        u3.UserRoles.Add(new UserRole { UserId = u3.Id, RoleId = staffRole.Id });
        db.Users.AddRange(u1, u2, u3);
        await db.SaveChangesAsync();

        var ownerCtrl = CreateUsersController(db, ownerId, "SUPER_ADMIN");
        var pagedRes = await ownerCtrl.GetAll(role: "STAFF", isActive: true, offset: 0, limit: 1, sortBy: "username", sortDir: "asc");
        var okPaged = pagedRes.Should().BeOfType<OkObjectResult>().Subject;
        ownerCtrl.Response.Headers["X-Total-Count"].ToString().Should().Be("2");
        var firstPageJson = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(okPaged.Value!)).RootElement;
        firstPageJson.GetArrayLength().Should().Be(1);
        firstPageJson[0].GetProperty("Username").GetString().Should().Be("cashier_a");
    }

    [Fact]
    public void MembershipPlansContract_RemainsAbsentUntilApproved()
    {
        var apiAssembly = typeof(UsersController).Assembly;
        var membershipControllers = apiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && t.Name.Contains("Membership", StringComparison.OrdinalIgnoreCase))
            .ToList();
        membershipControllers.Should().BeEmpty();

        var customerProps = typeof(Customer).GetProperties().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        customerProps.Should().NotContain(["MembershipPlanId", "MembershipTier", "LoyaltyPoints"]);
    }
}

