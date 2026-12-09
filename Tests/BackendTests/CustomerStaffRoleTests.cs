using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Models.DTOs;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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
}

