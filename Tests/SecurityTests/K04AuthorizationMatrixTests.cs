using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.Api.Controllers;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GamingCafe.SecurityTests;

public class K04AuthorizationMatrixTests
{
    private static string? GetEffectiveRoles(Type controllerType, string methodName)
    {
        var method = controllerType.GetMethods().First(m => m.Name == methodName);
        var methodAuth = method.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>().FirstOrDefault();
        if (methodAuth != null && !string.IsNullOrWhiteSpace(methodAuth.Roles))
            return methodAuth.Roles;
        var classAuth = controllerType.GetCustomAttributes(typeof(AuthorizeAttribute), true).Cast<AuthorizeAttribute>().FirstOrDefault();
        return classAuth?.Roles;
    }

    [Fact]
    public void K04_BackendAuthorizeAttributes_ProtectPrivilegedEndpointsAgainstStaffBypass()
    {
        // Admin-only controllers/actions
        GetEffectiveRoles(typeof(UsersController), nameof(UsersController.GetAll)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(RolesController), nameof(RolesController.GetAll)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(RolesController), nameof(RolesController.GetPermissionMatrix)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(PricingAdminController), nameof(PricingAdminController.CreateRate)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(ReportsController), nameof(ReportsController.GetSummary)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(ReportsController), nameof(ReportsController.GetBranches)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(ReportsController), nameof(ReportsController.GetInventoryReport)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(ReportsController), nameof(ReportsController.GetNotifications)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(BillingController), nameof(BillingController.ConfirmCashRefund)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(BillingController), nameof(BillingController.VoidInvoice)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(WalletController), nameof(WalletController.ProvisionWallet)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(WalletController), nameof(WalletController.TopUpCash)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(WalletController), nameof(WalletController.RefundToWallet)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(CustomerController), nameof(CustomerController.Create)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(CustomerController), nameof(CustomerController.Update)).Should().Be("SUPER_ADMIN,ADMIN");

        // Operational STAFF+ actions
        GetEffectiveRoles(typeof(NotificationsController), nameof(NotificationsController.List)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(WalletController), nameof(WalletController.GetWallet)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(WalletController), nameof(WalletController.DebitForInvoice)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(CustomerController), nameof(CustomerController.Search)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
    }

    [Fact]
    public void K04_PermissionMatrixCatalog_CoversAllRequiredAreas()
    {
        var matrix = PermissionMatrixCatalog.All;
        matrix.Select(m => m.Area).Should().Contain(new[]
        {
            "Customer Read & History",
            "Customer Create & Update",
            "Staff Management",
            "Role Assignment",
            "Tax Settings",
            "Pricing Rates & Packages",
            "Business Policies",
            "Audit Logs",
            "Notifications",
            "Financial Reports",
            "Inventory Reports",
            "Wallet Operations",
            "Refunds & Voids"
        });

        matrix.Single(m => m.Area == "Financial Reports").StaffAllowed.Should().BeFalse();
        matrix.Single(m => m.Area == "Inventory Reports").StaffAllowed.Should().BeFalse();
        matrix.Single(m => m.Area == "Audit Logs").StaffAllowed.Should().BeFalse();
        matrix.Single(m => m.Area == "Tax Settings").StaffAllowed.Should().BeFalse();
        matrix.Single(m => m.Area == "Refunds & Voids").StaffAllowed.Should().BeFalse();
    }

    [Fact]
    public async Task Security_UserNotifications_CannotBeReadOrModifiedCrossUser()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var db = new GamingCafeDbContext(options);

        var alice = new User { Id = Guid.NewGuid(), Username = "alice", PasswordHash = "h", IsActive = true };
        var bob = new User { Id = Guid.NewGuid(), Username = "bob", PasswordHash = "h", IsActive = true };
        db.Users.AddRange(alice, bob);
        var aliceNotif = new UserNotification
        {
            Id = Guid.NewGuid(),
            RecipientUserId = alice.Id,
            Title = "Private alert",
            Message = "For Alice only",
            NotificationType = "WALLET_TOP_UP",
            Status = "UNREAD",
            IsRead = false
        };
        db.UserNotifications.Add(aliceNotif);
        await db.SaveChangesAsync();

        var service = new NotificationService(db);
        var bobController = new NotificationsController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, bob.Id.ToString()), new Claim(ClaimTypes.Role, "STAFF") },
                        "Test"))
                }
            }
        };

        var bobList = ((OkObjectResult)await bobController.List()).Value as NotificationInboxPageDto;
        bobList!.Items.Should().BeEmpty();

        (await bobController.MarkRead(aliceNotif.Id)).Should().BeOfType<NotFoundResult>();
        await bobController.MarkAllRead();

        db.ChangeTracker.Clear();
        var untouched = await db.UserNotifications.AsNoTracking().SingleAsync(n => n.Id == aliceNotif.Id);
        untouched.IsRead.Should().BeFalse();
    }
}

