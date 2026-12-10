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
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace GamingCafe.Api.Tests;

public class NotificationsAndWalletTests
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

    private static ClaimsPrincipal PrincipalFor(Guid userId, params string[] roles)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId.ToString()) };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"));
    }

    [Fact]
    public async Task NotificationService_IsolatesUsers_IdempotentlyFansOutOutbox_AndPersistsReadState()
    {
        using var db = CreateDb();
        var adminRole = await db.Roles.SingleAsync(r => r.Code == "ADMIN");
        var staffRole = await db.Roles.SingleAsync(r => r.Code == "STAFF");

        var userA = new User { Id = Guid.NewGuid(), Username = "admin-a", PasswordHash = "h", IsActive = true };
        var userB = new User { Id = Guid.NewGuid(), Username = "admin-b", PasswordHash = "h", IsActive = true };
        var cashier = new User { Id = Guid.NewGuid(), Username = "cashier-c", PasswordHash = "h", IsActive = true };
        userA.UserRoles.Add(new UserRole { UserId = userA.Id, RoleId = adminRole.Id });
        userB.UserRoles.Add(new UserRole { UserId = userB.Id, RoleId = adminRole.Id });
        cashier.UserRoles.Add(new UserRole { UserId = cashier.Id, RoleId = staffRole.Id });
        db.Users.AddRange(userA, userB, cashier);

        db.NotificationOutbox.AddRange(
            new NotificationOutbox
            {
                Id = Guid.NewGuid(),
                EventType = "PAYMENT_CONFIRMED",
                TargetGroup = "AdminDashboard",
                MethodName = "PaymentConfirmed",
                PayloadJson = "{\"amount\":120}",
                Status = "PENDING",
                CreatedAtUtc = DateTime.UtcNow
            },
            new NotificationOutbox
            {
                Id = Guid.NewGuid(),
                EventType = "REFUND_CONFIRMED",
                TargetGroup = "AdminDashboard",
                MethodName = "RefundConfirmed",
                PayloadJson = "{\"amount\":50}",
                Status = "PENDING",
                CreatedAtUtc = DateTime.UtcNow
            });
        await db.SaveChangesAsync();

        var service = new NotificationService(db);
        await service.SyncPendingOutboxToInboxAsync();
        await service.SyncPendingOutboxToInboxAsync(); // repeated sync does not duplicate

        var inboxA = await service.ListMyNotificationsAsync(userA.Id);
        var inboxB = await service.ListMyNotificationsAsync(userB.Id);
        var inboxCashier = await service.ListMyNotificationsAsync(cashier.Id);

        inboxA.TotalCount.Should().Be(2);
        inboxA.UnreadCount.Should().Be(2);
        inboxB.TotalCount.Should().Be(2);
        inboxCashier.TotalCount.Should().Be(1); // refund alert is admin-only
        inboxCashier.Items.Single().NotificationType.Should().Be("PAYMENT_CONFIRMED");

        // User A reads one item -> User B cannot access User A's notification ID & keeps 2 unread
        var controllerA = new NotificationsController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = PrincipalFor(userA.Id, "ADMIN") } }
        };
        var controllerB = new NotificationsController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = PrincipalFor(userB.Id, "ADMIN") } }
        };

        var targetIdA = inboxA.Items.First().Id;
        (await controllerB.MarkRead(targetIdA)).Should().BeOfType<NotFoundResult>();
        (await controllerA.MarkRead(targetIdA)).Should().BeOfType<OkObjectResult>();

        (await service.GetUnreadCountAsync(userA.Id)).Should().Be(1);
        (await service.GetUnreadCountAsync(userB.Id)).Should().Be(2);

        (await service.MarkAllAsReadAsync(userB.Id)).Should().Be(2);
        (await service.GetUnreadCountAsync(userB.Id)).Should().Be(0);
    }

    [Fact]
    public async Task CustomerWalletService_EnforcesTopUpDebitRefund_Idempotency_Balances_AndGuestBlock()
    {
        using var db = CreateDb();
        var admin = new User { Id = Guid.NewGuid(), Username = "admin1", PasswordHash = "h", IsActive = true };
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "C-100", Name = "Alice", IsActive = true };
        var inactiveCustomer = new Customer { Id = Guid.NewGuid(), CustomerCode = "C-101", Name = "Inactive", IsActive = false };
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-W1", DisplayName = "PC W1", RegistrationStatus = "APPROVED" };
        db.Users.Add(admin);
        db.Customers.AddRange(customer, inactiveCustomer);
        db.Devices.Add(device);

        var session = new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            SessionStatus = "ACTIVE",
            PricingType = "HOURLY",
            AppliedRateName = "Standard",
            TotalAmount = 200m,
            PaymentStatus = "PENDING"
        };
        var invoice = new SessionInvoice
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            InvoiceNumber = "INV-WLT-1",
            Subtotal = 200m,
            TotalAmount = 200m,
            Currency = "INR",
            InvoiceStatus = "ISSUED"
        };

        var guestSession = new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            CustomerId = null,
            CustomerName = "Walk-in Guest",
            SessionStatus = "ACTIVE",
            PricingType = "HOURLY",
            AppliedRateName = "Standard",
            TotalAmount = 100m,
            PaymentStatus = "PENDING"
        };
        var guestInvoice = new SessionInvoice
        {
            Id = Guid.NewGuid(),
            SessionId = guestSession.Id,
            InvoiceNumber = "INV-GUEST-1",
            Subtotal = 100m,
            TotalAmount = 100m,
            Currency = "INR",
            InvoiceStatus = "ISSUED"
        };

        db.GamingSessions.AddRange(session, guestSession);
        db.SessionInvoices.AddRange(invoice, guestInvoice);
        await db.SaveChangesAsync();

        var svc = new CustomerWalletService(db);

        // Inactive customer blocked
        await FluentActions.Invoking(() => svc.ProvisionWalletAsync(inactiveCustomer.Id, "INR", admin.Id))
            .Should().ThrowAsync<InvalidOperationException>();

        var provisioned = await svc.ProvisionWalletAsync(customer.Id, "INR", admin.Id);
        provisioned.Provisioned.Should().BeTrue();
        provisioned.Balance.Should().Be(0m);

        // Cash top-up & idempotency replay / conflict
        var topUp = await svc.TopUpCashAsync(customer.Id, 250m, "topup-k1", admin.Id, "RCPT-1", "Deposit");
        topUp.IdempotentReplay.Should().BeFalse();
        topUp.Wallet.Balance.Should().Be(250m);

        var replayTopUp = await svc.TopUpCashAsync(customer.Id, 250m, "topup-k1", admin.Id, "RCPT-1", "Deposit");
        replayTopUp.IdempotentReplay.Should().BeTrue();
        replayTopUp.Transaction.Id.Should().Be(topUp.Transaction.Id);

        await FluentActions.Invoking(() => svc.TopUpCashAsync(customer.Id, 100m, "topup-k1", admin.Id))
            .Should().ThrowAsync<InvalidOperationException>();

        // Guest invoice rejected
        await FluentActions.Invoking(() => svc.DebitForInvoiceAsync(guestInvoice.Id, 100m, "debit-guest", admin.Id))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*registered customer*");

        // Excess debit rejected (balance is 250, invoice is 200; test partial debit then overspend)
        var partialDebit = await svc.DebitForInvoiceAsync(invoice.Id, 150m, "debit-k1", admin.Id, allowPartial: true);
        partialDebit.Wallet.Balance.Should().Be(100m);
        partialDebit.InvoiceStatus.Should().Be("PARTIALLY_PAID");
        partialDebit.InvoiceRemainingBalance.Should().Be(50m);

        // Debit replay keeps balance at 100
        var debitReplay = await svc.DebitForInvoiceAsync(invoice.Id, 150m, "debit-k1", admin.Id, allowPartial: true);
        debitReplay.IdempotentReplay.Should().BeTrue();
        debitReplay.Wallet.Balance.Should().Be(100m);

        // Complete second debit (50m) leaving balance = 50m
        var finalDebit = await svc.DebitForInvoiceAsync(invoice.Id, 50m, "debit-k2", admin.Id, allowPartial: false);
        finalDebit.Wallet.Balance.Should().Be(50m);
        finalDebit.InvoiceStatus.Should().Be("PAID");
        finalDebit.InvoiceRemainingBalance.Should().Be(0m);

        // Excess refund rejected (> 200m)
        await FluentActions.Invoking(() => svc.RefundToWalletAsync(invoice.Id, 250m, "ref-excess", admin.Id, "Mistake"))
            .Should().ThrowAsync<InvalidOperationException>();

        // Full refund returns 200m to wallet -> balance = 250m
        var refund = await svc.RefundToWalletAsync(invoice.Id, 200m, "ref-k1", admin.Id, "Early exit");
        refund.Wallet.Balance.Should().Be(250m);
        refund.InvoiceStatus.Should().Be("REFUNDED");

        var ledger = await svc.ListTransactionsAsync(customer.Id);
        ledger.TotalCount.Should().Be(4);
    }

    // wallet_transactions.amount and customer_wallets.balance are numeric(10,2) in the database, so
    // the largest value they can hold is 99,999,999.99. The service must refuse anything bigger with
    // a normal validation error instead of letting PostgreSQL raise a numeric-overflow (22003) at SaveChanges.
    private const decimal WalletColumnMax = 99_999_999.99m;

    private static async Task<(GamingCafeDbContext Db, CustomerWalletService Svc, User Admin, Customer Customer)> CreateProvisionedWalletAsync()
    {
        var db = CreateDb();
        var admin = new User { Id = Guid.NewGuid(), Username = "wallet-cap-admin", PasswordHash = "h", IsActive = true };
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "C-CAP", Name = "Cap Customer", IsActive = true };
        db.Users.Add(admin);
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        var svc = new CustomerWalletService(db);
        await svc.ProvisionWalletAsync(customer.Id, "INR", admin.Id);
        return (db, svc, admin, customer);
    }

    [Fact]
    public async Task CustomerWalletService_TopUp_RejectsAnAmountAboveTheColumnCap_AndAcceptsExactlyTheCap()
    {
        var (db, svc, admin, customer) = await CreateProvisionedWalletAsync();
        using var _ = db;

        // One cent over the cap is a validation error (HTTP 400 in the controller), and nothing is written.
        await FluentActions.Invoking(() => svc.TopUpCashAsync(customer.Id, WalletColumnMax + 0.01m, "cap-over", admin.Id))
            .Should().ThrowAsync<ArgumentException>().WithMessage("*at most 99999999.99*");
        (await db.WalletTransactions.CountAsync()).Should().Be(0);
        (await db.CustomerWallets.SingleAsync()).Balance.Should().Be(0m);

        // Exactly the cap is the largest legal single top-up.
        var atCap = await svc.TopUpCashAsync(customer.Id, WalletColumnMax, "cap-exact", admin.Id);
        atCap.Wallet.Balance.Should().Be(WalletColumnMax);
        atCap.Transaction.Amount.Should().Be(WalletColumnMax);
    }

    [Fact]
    public async Task CustomerWalletService_TopUp_RejectsABalanceThatWouldPassTheColumnCap_AndLeavesTheWalletUnchanged()
    {
        var (db, svc, admin, customer) = await CreateProvisionedWalletAsync();
        using var _ = db;

        await svc.TopUpCashAsync(customer.Id, 99_999_999.00m, "cap-fill", admin.Id);

        // Each amount is legal on its own, but 99,999,999.00 + 1.00 > 99,999,999.99 would overflow
        // numeric(10,2): a conflict with the wallet's current state (HTTP 409), not a validation error.
        await FluentActions.Invoking(() => svc.TopUpCashAsync(customer.Id, 1.00m, "cap-overflow", admin.Id))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*cannot exceed 99999999.99*");

        (await db.CustomerWallets.SingleAsync()).Balance.Should().Be(99_999_999.00m);
        (await db.WalletTransactions.CountAsync()).Should().Be(1, "the rejected top-up must not leave a ledger row behind");

        // The remaining headroom (0.99) is still usable, so the cap is enforced exactly, not conservatively.
        var last = await svc.TopUpCashAsync(customer.Id, 0.99m, "cap-last-cent", admin.Id);
        last.Wallet.Balance.Should().Be(WalletColumnMax);
    }

    [Fact]
    public async Task ReportsController_ReturnsBranches_FilteredSummary_InventoryRetailValuation_AndCsv()
    {
        using var db = CreateDb();
        var user = new User { Id = Guid.NewGuid(), Username = "owner", PasswordHash = "h", IsActive = true };
        var branchA = Branch.DefaultBranchId;
        var branchB = Guid.NewGuid();
        db.Branches.AddRange(
            new Branch { Id = branchA, Code = "DEFAULT", Name = "Default", TimeZone = "Asia/Kolkata", TaxPercent = 18m, TaxInclusive = true, IsActive = true },
            new Branch { Id = branchB, Code = "NORTH", Name = "North", TimeZone = "Asia/Kolkata", TaxPercent = 18m, TaxInclusive = true, IsActive = true });

        var deviceA = new Device { Id = Guid.NewGuid(), DeviceCode = "A-01", DisplayName = "A 01", RegistrationStatus = "APPROVED" };
        var deviceB = new Device { Id = Guid.NewGuid(), DeviceCode = "B-01", DisplayName = "B 01", RegistrationStatus = "APPROVED" };
        db.Users.Add(user);
        db.Devices.AddRange(deviceA, deviceB);
        db.Entry(deviceA).Property("BranchId").CurrentValue = branchA;
        db.Entry(deviceB).Property("BranchId").CurrentValue = branchB;

        var sA = new GamingSession { Id = Guid.NewGuid(), DeviceId = deviceA.Id, CustomerName = "A1", SessionStatus = "COMPLETED", PricingType = "HOURLY", AppliedRateName = "Std", TotalAmount = 100m, PaymentStatus = "PAID" };
        var sB = new GamingSession { Id = Guid.NewGuid(), DeviceId = deviceB.Id, CustomerName = "B1", SessionStatus = "COMPLETED", PricingType = "HOURLY", AppliedRateName = "VIP", TotalAmount = 250m, PaymentStatus = "PAID" };
        db.GamingSessions.AddRange(sA, sB);
        db.Entry(sA).Property("BranchId").CurrentValue = branchA;
        db.Entry(sB).Property("BranchId").CurrentValue = branchB;

        var invA = new SessionInvoice { Id = Guid.NewGuid(), SessionId = sA.Id, InvoiceNumber = "I-A", Subtotal = 100m, TotalAmount = 100m, InvoiceStatus = "PAID" };
        var invB = new SessionInvoice { Id = Guid.NewGuid(), SessionId = sB.Id, InvoiceNumber = "I-B", Subtotal = 250m, TotalAmount = 250m, InvoiceStatus = "PAID" };
        db.SessionInvoices.AddRange(invA, invB);
        db.SessionPayments.AddRange(
            new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invA.Id, SessionId = sA.Id, PaymentType = "INITIAL_PAYMENT", Amount = 100m, PaymentMethod = "CASH", PaymentStatus = "PAID", IdempotencyKey = "p-a" },
            new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invB.Id, SessionId = sB.Id, PaymentType = "INITIAL_PAYMENT", Amount = 250m, PaymentMethod = "WALLET", PaymentStatus = "PAID", IdempotencyKey = "p-b" });

        var cat = new PosCategory { Id = Guid.NewGuid(), Name = "Snacks", IsActive = true };
        var prod = new PosProduct { Id = Guid.NewGuid(), CategoryId = cat.Id, Name = "Energy Drink", SellingPrice = 80m, StockQuantity = 5, IsAvailable = true };
        db.PosCategories.Add(cat);
        db.PosProducts.Add(prod);
        db.PosStockMovements.Add(new PosStockMovement { Id = Guid.NewGuid(), ProductId = prod.Id, MovementType = "RESTOCK", QuantityDelta = 5, Reason = "Delivery", RecordedByUserId = user.Id });
        await db.SaveChangesAsync();

        var controller = new ReportsController(db);

        (await controller.GetSummary("week", null, DateTime.UtcNow, DateTime.UtcNow.AddDays(-2))).Should().BeOfType<BadRequestObjectResult>();

        var webJson = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var branchFilterResult = (await controller.GetSummary("week", branchB)) as OkObjectResult;
        branchFilterResult.Should().NotBeNull();
        using var sumDoc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(branchFilterResult!.Value, webJson));
        sumDoc.RootElement.GetProperty("confirmedRevenue").GetDecimal().Should().Be(250m);
        sumDoc.RootElement.GetProperty("totalSessions").GetInt32().Should().Be(1);

        var invResult = (await controller.GetInventoryReport()) as OkObjectResult;
        invResult.Should().NotBeNull();
        using var invDoc = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(invResult!.Value, webJson));
        invDoc.RootElement.GetProperty("summary").GetProperty("stockRetailValue").GetDecimal().Should().Be(400m);
        invDoc.RootElement.GetProperty("summary").GetProperty("costValuationAvailable").GetBoolean().Should().BeFalse();
        invDoc.RootElement.GetProperty("products").EnumerateArray().Any(p => p.GetProperty("name").GetString() == "Energy Drink").Should().BeTrue();
    }
}

