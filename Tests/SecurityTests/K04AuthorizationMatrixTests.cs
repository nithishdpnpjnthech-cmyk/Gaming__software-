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
        GetEffectiveRoles(typeof(SystemSettingsController), nameof(SystemSettingsController.SetSetting)).Should().Be("SUPER_ADMIN");
        GetEffectiveRoles(typeof(DeviceLogsController), nameof(DeviceLogsController.GetAuditLogs)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(ReportsController), nameof(ReportsController.ExportSessionsCsv)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(ReportsController), nameof(ReportsController.ExportInventoryCsv)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.CreateOffer)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.ToggleOffer)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.CreatePosCategory)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.CreatePosProduct)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.UpdatePosProduct)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.CancelPosOrder)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(DeviceApprovalController), nameof(DeviceApprovalController.Approve)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(DeviceApprovalController), nameof(DeviceApprovalController.Reject)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(DeviceApprovalController), nameof(DeviceApprovalController.Revoke)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(SessionsController), nameof(SessionsController.StartSession)).Should().Be("SUPER_ADMIN,ADMIN");
        GetEffectiveRoles(typeof(SessionsController), nameof(SessionsController.CreateQuote)).Should().Be("SUPER_ADMIN,ADMIN");

        // Operational STAFF+ actions
        GetEffectiveRoles(typeof(NotificationsController), nameof(NotificationsController.List)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(WalletController), nameof(WalletController.GetWallet)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(WalletController), nameof(WalletController.DebitForInvoice)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(CustomerController), nameof(CustomerController.Search)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.QuotePosOrder)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.CreatePosOrder)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
        GetEffectiveRoles(typeof(BusinessModulesController), nameof(BusinessModulesController.ListPosOrders)).Should().Be("SUPER_ADMIN,ADMIN,STAFF");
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
        matrix.Single(m => m.Area == "Tax Settings").AdminAllowed.Should().BeFalse();
        matrix.Single(m => m.Area == "Business Policies").AdminAllowed.Should().BeFalse();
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

    [Fact]
    public async Task Security_SelfDemotion_PrivilegeEscalation_AndFrozenWallet_AreBlocked()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        using var db = new GamingCafeDbContext(options);

        var superRole = new Role { Id = Guid.NewGuid(), Code = "SUPER_ADMIN", Name = "Owner", IsSystemRole = true };
        var adminRole = new Role { Id = Guid.NewGuid(), Code = "ADMIN", Name = "Manager", IsSystemRole = true };
        var staffRole = new Role { Id = Guid.NewGuid(), Code = "STAFF", Name = "Cashier", IsSystemRole = true };
        db.Roles.AddRange(superRole, adminRole, staffRole);

        var owner1 = new User { Id = Guid.NewGuid(), Username = "owner1", PasswordHash = "h", IsActive = true };
        var owner2 = new User { Id = Guid.NewGuid(), Username = "owner2", PasswordHash = "h", IsActive = true };
        var mgr = new User { Id = Guid.NewGuid(), Username = "mgr", PasswordHash = "h", IsActive = true };
        var cashier = new User { Id = Guid.NewGuid(), Username = "cashier", PasswordHash = "h", IsActive = true };
        owner1.UserRoles.Add(new UserRole { UserId = owner1.Id, RoleId = superRole.Id });
        owner2.UserRoles.Add(new UserRole { UserId = owner2.Id, RoleId = superRole.Id });
        mgr.UserRoles.Add(new UserRole { UserId = mgr.Id, RoleId = adminRole.Id });
        cashier.UserRoles.Add(new UserRole { UserId = cashier.Id, RoleId = staffRole.Id });
        db.Users.AddRange(owner1, owner2, mgr, cashier);

        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "C-FRZ", Name = "Frozen User", IsActive = true };
        var wallet = new CustomerWallet { Id = Guid.NewGuid(), CustomerId = customer.Id, Currency = "INR", Balance = 200m, Status = "FROZEN" };
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-SEC", DisplayName = "PC Sec", RegistrationStatus = "APPROVED" };
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = device.Id, CustomerId = customer.Id, CustomerName = customer.Name, SessionStatus = "ACTIVE", PricingType = "HOURLY", AppliedRateName = "Std", AllocatedDurationMinutes = 60, TotalAmount = 100m, PaymentStatus = "PENDING" };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-SEC-1", Subtotal = 100m, TotalAmount = 100m, Currency = "INR", InvoiceStatus = "ISSUED" };
        db.Customers.Add(customer);
        db.CustomerWallets.Add(wallet);
        db.Devices.Add(device);
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();

        UsersController ControllerFor(Guid actorId, params string[] roles) => new(db)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(ClaimTypes.NameIdentifier, actorId.ToString()) }
                        .Concat(roles.Select(r => new Claim(ClaimTypes.Role, r))),
                        "Test"))
                }
            }
        };

        // 1. SUPER_ADMIN self-demotion is blocked even when another SUPER_ADMIN exists
        var ownerCtrl = ControllerFor(owner1.Id, "SUPER_ADMIN");
        (await ownerCtrl.AssignRoles(owner1.Id, new UsersController.AssignRolesRequest(["ADMIN"])))
            .Should().BeOfType<ConflictObjectResult>();

        // 2. ADMIN cannot escalate staff to ADMIN/SUPER_ADMIN or modify ADMIN/SUPER_ADMIN accounts
        var mgrCtrl = ControllerFor(mgr.Id, "ADMIN");
        var escal = await mgrCtrl.AssignRoles(cashier.Id, new UsersController.AssignRolesRequest(["ADMIN"]));
        (escal as ObjectResult)!.StatusCode.Should().Be(403);
        var editOwner = await mgrCtrl.UpdateStatus(owner1.Id, false);
        (editOwner as ObjectResult)!.StatusCode.Should().Be(403);

        // 3. Frozen wallet blocks top-ups and invoice debits
        var walletSvc = new CustomerWalletService(db);
        await FluentActions.Invoking(() => walletSvc.TopUpCashAsync(customer.Id, 50m, "frz-topup", owner1.Id))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*frozen*");
        await FluentActions.Invoking(() => walletSvc.DebitForInvoiceAsync(invoice.Id, 50m, "frz-debit", owner1.Id, allowPartial: true))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*frozen*");
    }
}

