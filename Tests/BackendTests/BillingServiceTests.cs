using FluentAssertions;
using GamingCafe.Api.BackgroundServices;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace GamingCafe.Api.Tests;

public class BillingServiceTests
{
    [Fact]
    public async Task ReceiptService_OnlyShowsBalanceForOpenInvoices()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "COMPLETED" };
        db.Devices.Add(new Device { Id = session.DeviceId, DeviceCode = "RECEIPT-BALANCE", DisplayName = "Receipt test PC" });
        var statuses = new[] { "ISSUED", "PARTIALLY_PAID", "PAID", "REFUNDED", "CANCELLED" };
        var invoices = statuses.Select((status, i) => new SessionInvoice
        {
            Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = $"BALANCE-{i}", TotalAmount = 100m, InvoiceStatus = status
        }).ToArray();
        db.GamingSessions.Add(session);
        db.SessionInvoices.AddRange(invoices);
        db.SessionPayments.AddRange(
            new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invoices[1].Id, SessionId = session.Id, Amount = 40m, PaymentStatus = "PAID", PaymentMethod = "CASH" },
            new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invoices[2].Id, SessionId = session.Id, Amount = 100m, PaymentStatus = "PAID", PaymentMethod = "CASH" },
            new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invoices[3].Id, SessionId = session.Id, Amount = 100m, PaymentStatus = "PAID", PaymentMethod = "CASH" },
            new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invoices[3].Id, SessionId = session.Id, Amount = -100m, PaymentStatus = "REFUNDED", PaymentMethod = "CASH" });
        await db.SaveChangesAsync();
        var service = new ReceiptService(db);
        var balances = new List<decimal>();
        foreach (var invoice in invoices) balances.Add((await service.BuildSessionInvoiceReceiptAsync(invoice.Id))!.BalanceDue);
        balances.Should().Equal(100m, 60m, 0m, 0m, 0m);
    }

    [Fact]
    public async Task ScopedOutbox_DeliversOnlyToTheOwningBranchAndGlobalSuperAdmins()
    {
        var branch = Guid.NewGuid();
        var otherBranch = Guid.NewGuid();
        var hub = new StubHubContext();
        // Keep the same in-memory database across scopes, as the dispatcher creates a new scope.
        var databaseName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<GamingCafeDbContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddSingleton<IHubContext<AgentHub>>(hub);
        await using var provider = services.BuildServiceProvider();
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            DeviceNotifications.EnqueueScoped(db, "DEVICE_STATUS_CHANGED", branch, "DeviceStatusChanged", new { deviceId = Guid.NewGuid() });
            await db.SaveChangesAsync();
            (await db.NotificationOutbox.SingleAsync()).TargetGroup.Should().Be(AdminRealtime.BranchGroup(branch));
        }

        var dispatcher = new NotificationOutboxDispatcher(provider, NullLogger<NotificationOutboxDispatcher>.Instance);
        (await dispatcher.DispatchPendingAsync()).Should().Be(1);
        hub.LastGroups.Should().BeEquivalentTo([AdminRealtime.GlobalGroup, AdminRealtime.BranchGroup(branch)]);
        hub.LastGroups.Should().NotContain(AdminRealtime.BranchGroup(otherBranch));
        (await dispatcher.DispatchPendingAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CashConfirmation_IsExplicitIdempotentAndAudited()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE", PaymentStatus = "PENDING" };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "TEST-1", TotalAmount = 42m, InvoiceStatus = "ISSUED" };
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();
        var service = new BillingService(db);
        var staff = Guid.NewGuid();
        await FluentActions.Invoking(() => service.ConfirmCashAsync(invoice.Id, 41m, "key-1", staff, default)).Should().ThrowAsync<InvalidOperationException>();
        (await db.SessionPayments.CountAsync()).Should().Be(0);
        var payment = await service.ConfirmCashAsync(invoice.Id, 42m, "key-1", staff, default);
        payment.PaymentStatus.Should().Be("PAID");
        payment.RecordedByUserId.Should().Be(staff);
        (await service.ConfirmCashAsync(invoice.Id, 42m, "key-1", staff, default)).Id.Should().Be(payment.Id);
        await FluentActions.Invoking(() => service.ConfirmCashAsync(invoice.Id, 42m, "key-2", staff, default)).Should().ThrowAsync<InvalidOperationException>();
        (await db.SessionPayments.CountAsync()).Should().Be(1);
        (await db.AuditLogs.CountAsync(x => x.Action == "CASH_PAYMENT_CONFIRMED")).Should().Be(1);
        (await db.SessionInvoices.FindAsync(invoice.Id))!.InvoiceStatus.Should().Be("PAID");
    }

    [Fact]
    public async Task FailedPaymentReplay_RequiresTheSameAmountAndReason()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE", PaymentStatus = "PENDING" };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "FAIL-IDEMPOTENCY", TotalAmount = 100m, InvoiceStatus = "ISSUED" };
        db.AddRange(session, invoice);
        await db.SaveChangesAsync();
        var service = new BillingService(db);
        var staff = Guid.NewGuid();

        var first = await service.RecordPaymentFailureAsync(invoice.Id, 50m, "failure-key", "Insufficient cash", staff, default);
        (await service.RecordPaymentFailureAsync(invoice.Id, 50m, "failure-key", "Insufficient cash", staff, default)).Id.Should().Be(first.Id);
        await FluentActions.Invoking(() => service.RecordPaymentFailureAsync(invoice.Id, 60m, "failure-key", "Insufficient cash", staff, default))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => service.RecordPaymentFailureAsync(invoice.Id, 50m, "failure-key", "Different reason", staff, default))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => service.RecordPaymentFailureAsync(invoice.Id, 50m, "long-reason", new string('x', 101), staff, default))
            .Should().ThrowAsync<ArgumentException>();
        (await db.SessionPayments.CountAsync()).Should().Be(1);
        (await db.NotificationOutbox.CountAsync()).Should().Be(1);
        (await db.AuditLogs.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task PartialCashPayment_And_PaymentFailure_UpdateStatusAndOutboxSafely()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE", PaymentStatus = "PENDING" };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "TEST-PARTIAL-1", TotalAmount = 100m, InvoiceStatus = "ISSUED" };
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();

        var service = new BillingService(db);
        var staff = Guid.NewGuid();

        var fail = await service.RecordPaymentFailureAsync(invoice.Id, 100m, "fail-1", "Customer short on cash", staff, default);
        fail.PaymentStatus.Should().Be("FAILED");
        (await db.SessionInvoices.FindAsync(invoice.Id))!.InvoiceStatus.Should().Be("ISSUED");

        var part1 = await service.ConfirmCashAsync(invoice.Id, 40m, "part-1", staff, default, allowPartial: true, reference: "CASH-PART-1");
        part1.PaymentStatus.Should().Be("PAID");
        part1.PaymentReference.Should().Be("CASH-PART-1");
        (await db.SessionInvoices.FindAsync(invoice.Id))!.InvoiceStatus.Should().Be("PARTIALLY_PAID");

        var part2 = await service.ConfirmCashAsync(invoice.Id, 60m, "part-2", staff, default, allowPartial: true, reference: "CASH-PART-2");
        part2.PaymentStatus.Should().Be("PAID");
        part2.PaymentReference.Should().Be("CASH-PART-2");
        (await db.SessionInvoices.FindAsync(invoice.Id))!.InvoiceStatus.Should().Be("PAID");
        (await db.NotificationOutbox.CountAsync()).Should().Be(3);
    }

    [Fact]
    public async Task NotificationOutboxDispatcher_DeliversAndRetriesWithBackoffOnFailure()
    {
        var dbName = Guid.NewGuid().ToString();
        var hubStub = new StubHubContext();
        var services = new ServiceCollection();
        services.AddDbContext<GamingCafeDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddSingleton<IHubContext<AgentHub>>(hubStub);
        await using var provider = services.BuildServiceProvider();

        using (var seedScope = provider.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                Id = Guid.NewGuid(),
                EventType = "PAYMENT_CONFIRMED",
                TargetGroup = "AdminDashboard",
                MethodName = "PaymentConfirmed",
                PayloadJson = "{\"ok\":true}",
                Status = "PENDING",
                MaxAttempts = 2,
                NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(-1)
            });
            await db.SaveChangesAsync();
        }

        var dispatcher = new NotificationOutboxDispatcher(provider, NullLogger<NotificationOutboxDispatcher>.Instance);

        hubStub.ShouldThrow = true;
        int deliveredOnFail = await dispatcher.DispatchPendingAsync();
        deliveredOnFail.Should().Be(0);

        using (var checkScope = provider.CreateScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var item = await db.NotificationOutbox.FirstAsync();
            item.Status.Should().Be("PENDING");
            item.AttemptCount.Should().Be(1);
            item.LastError.Should().Contain("Simulated SignalR failure");
            item.NextAttemptAtUtc.Should().BeAfter(DateTime.UtcNow.AddSeconds(1));
            item.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(-1);
            await db.SaveChangesAsync();
        }

        hubStub.ShouldThrow = false;
        int deliveredOnRetry = await dispatcher.DispatchPendingAsync();
        deliveredOnRetry.Should().Be(1);

        using (var finalScope = provider.CreateScope())
        {
            var db = finalScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var item = await db.NotificationOutbox.FirstAsync();
            item.Status.Should().Be("DELIVERED");
            item.DeliveredAtUtc.Should().NotBeNull();
            item.LastError.Should().BeNull();
        }

        // Duplicate delivery protection: subsequent dispatch cycles must not re-send DELIVERED items
        int sendCallsBeforeDupCheck = hubStub.SendCount;
        int deliveredAgain = await dispatcher.DispatchPendingAsync();
        deliveredAgain.Should().Be(0);
        hubStub.SendCount.Should().Be(sendCallsBeforeDupCheck);

        // Restart recovery: a new dispatcher instance picks up an existing PENDING item from DB
        using (var seedRecoveryScope = provider.CreateScope())
        {
            var db = seedRecoveryScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                Id = Guid.NewGuid(),
                EventType = "PAYMENT_CONFIRMED",
                TargetGroup = "AdminDashboard",
                MethodName = "PaymentConfirmed",
                PayloadJson = "{\"recovered\":true}",
                Status = "PENDING",
                MaxAttempts = 1,
                NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(-1)
            });
            await db.SaveChangesAsync();
        }

        var restartedDispatcher = new NotificationOutboxDispatcher(provider, NullLogger<NotificationOutboxDispatcher>.Instance);
        int recoveredDelivered = await restartedDispatcher.DispatchPendingAsync();
        recoveredDelivered.Should().Be(1);

        // Failed-delivery handling: exhausting MaxAttempts marks item FAILED and stops retrying
        Guid exhaustedId = Guid.NewGuid();
        using (var seedFailScope = provider.CreateScope())
        {
            var db = seedFailScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            db.NotificationOutbox.Add(new NotificationOutbox
            {
                Id = exhaustedId,
                EventType = "PAYMENT_FAILED",
                TargetGroup = "AdminDashboard",
                MethodName = "PaymentFailed",
                PayloadJson = "{\"exhaust\":true}",
                Status = "PENDING",
                MaxAttempts = 1,
                NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(-1)
            });
            await db.SaveChangesAsync();
        }

        hubStub.ShouldThrow = true;
        (await restartedDispatcher.DispatchPendingAsync()).Should().Be(0);

        using (var verifyFailScope = provider.CreateScope())
        {
            var db = verifyFailScope.ServiceProvider.GetRequiredService<GamingCafeDbContext>();
            var exhausted = await db.NotificationOutbox.FirstAsync(x => x.Id == exhaustedId);
            exhausted.Status.Should().Be("FAILED");
            exhausted.AttemptCount.Should().Be(1);
            exhausted.LastError.Should().Contain("Simulated SignalR failure");
        }

        hubStub.ShouldThrow = false;
        int sendCallsBeforeFailedRetry = hubStub.SendCount;
        (await restartedDispatcher.DispatchPendingAsync()).Should().Be(0);
        hubStub.SendCount.Should().Be(sendCallsBeforeFailedRetry);
    }

    [Fact]
    public async Task PaymentFailure_OnPaidOrCancelledInvoice_IsRejected_AndRefundUpdatesSessionStatus()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE", PaymentStatus = "PENDING" };
        var inv1 = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-1", TotalAmount = 60m, InvoiceStatus = "ISSUED" };
        var inv2 = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-2", TotalAmount = 30m, InvoiceStatus = "ISSUED" };
        db.GamingSessions.Add(session);
        db.SessionInvoices.AddRange(inv1, inv2);
        await db.SaveChangesAsync();

        var service = new BillingService(db);
        var staff = Guid.NewGuid();
        await service.ConfirmCashAsync(inv1.Id, 60m, "pay-1", staff, default);

        await FluentActions.Invoking(() => service.RecordPaymentFailureAsync(inv1.Id, 60m, "fail-paid", "Already paid", staff, default))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => service.ConfirmCashRefundAsync(inv1.Id, 30m, "partial-ref", staff, default))
            .Should().ThrowAsync<InvalidOperationException>();

        var refund = await service.ConfirmCashRefundAsync(inv1.Id, 60m, "full-ref", staff, default);
        refund.Amount.Should().Be(-60m);
        refund.PaymentStatus.Should().Be("REFUNDED");
        (await db.SessionInvoices.FindAsync(inv1.Id))!.InvoiceStatus.Should().Be("REFUNDED");
        (await db.GamingSessions.FindAsync(session.Id))!.PaymentStatus.Should().Be("PENDING");

        await FluentActions.Invoking(() => service.ConfirmCashRefundAsync(inv1.Id, 60m, "dup-ref", staff, default))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task PaymentHistory_And_InvoiceFilters_FilterByCustomerSessionStatusSearchAndDate()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);

        var cust1 = new Customer { Id = Guid.NewGuid(), CustomerCode = "C-1", Name = "Alice Gamer" };
        var cust2 = new Customer { Id = Guid.NewGuid(), CustomerCode = "C-2", Name = "Bob Guest" };
        var dev = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-HIST", DisplayName = "History Rig", RegistrationStatus = "APPROVED" };
        var staff = new User { Id = Guid.NewGuid(), Username = "cashier-1", PasswordHash = "x" };
        var s1 = new GamingSession { Id = Guid.NewGuid(), DeviceId = dev.Id, CustomerId = cust1.Id, CustomerName = cust1.Name, SessionStatus = "ACTIVE" };
        var s2 = new GamingSession { Id = Guid.NewGuid(), DeviceId = dev.Id, CustomerId = cust2.Id, CustomerName = cust2.Name, SessionStatus = "ACTIVE" };
        var inv1 = new SessionInvoice { Id = Guid.NewGuid(), SessionId = s1.Id, InvoiceNumber = "INV-HIST-1", TotalAmount = 100m, InvoiceStatus = "ISSUED", CreatedAtUtc = DateTime.UtcNow.AddHours(-2) };
        var inv2 = new SessionInvoice { Id = Guid.NewGuid(), SessionId = s2.Id, InvoiceNumber = "INV-HIST-2", TotalAmount = 50m, InvoiceStatus = "ISSUED", CreatedAtUtc = DateTime.UtcNow.AddDays(-2) };
        db.Customers.AddRange(cust1, cust2);
        db.Devices.Add(dev);
        db.Users.Add(staff);
        db.GamingSessions.AddRange(s1, s2);
        db.SessionInvoices.AddRange(inv1, inv2);
        await db.SaveChangesAsync();

        var service = new BillingService(db);
        await service.ConfirmCashAsync(inv1.Id, 40m, "h-pay-1", staff.Id, default, allowPartial: true);
        await service.ConfirmCashAsync(inv2.Id, 50m, "h-pay-2", staff.Id, default);

        var cust1Invoices = await service.ListInvoicesAsync(0, 50, default, customerId: cust1.Id, status: "PARTIALLY_PAID");
        cust1Invoices.Should().ContainSingle(i => i.Id == inv1.Id);

        var recentPayments = await service.ListPaymentsAsync(0, 50, default, search: "alice", status: "PAID", fromUtc: DateTime.UtcNow.AddHours(-1));
        recentPayments.Should().ContainSingle(p => p.InvoiceId == inv1.Id && p.Amount == 40m);
        recentPayments[0].RecordedByUser!.Username.Should().Be("cashier-1");
    }

    [Fact]
    public async Task InvalidAmounts_And_MismatchedIdempotencyKeys_AreRejected()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE" };
        var inv = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-VAL-1", TotalAmount = 50m, InvoiceStatus = "ISSUED" };
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(inv);
        await db.SaveChangesAsync();

        var service = new BillingService(db);
        var staff = Guid.NewGuid();

        await FluentActions.Invoking(() => service.ConfirmCashAsync(inv.Id, 0m, "k0", staff, default)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => service.ConfirmCashAsync(inv.Id, -10m, "kneg", staff, default)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => service.ConfirmCashAsync(inv.Id, 10.123m, "kdec", staff, default)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => service.ConfirmCashAsync(inv.Id, 51m, "kover", staff, default, allowPartial: true)).Should().ThrowAsync<InvalidOperationException>();

        await service.ConfirmCashAsync(inv.Id, 20m, "reuse-key", staff, default, allowPartial: true);
        await FluentActions.Invoking(() => service.ConfirmCashAsync(inv.Id, 30m, "reuse-key", staff, default, allowPartial: true))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*idempotency key*");
    }

    [Fact]
    public async Task VoidInvoice_And_RefundWithReason_PreserveHistoryAndEnforceGuards()
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new GamingCafeDbContext(options);
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), SessionStatus = "ACTIVE", PaymentStatus = "PENDING" };
        var unpaidInv = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-VOID-1", TotalAmount = 75m, InvoiceStatus = "ISSUED" };
        var paidInv = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-REF-1", TotalAmount = 60m, InvoiceStatus = "ISSUED" };
        db.GamingSessions.Add(session);
        db.SessionInvoices.AddRange(unpaidInv, paidInv);
        await db.SaveChangesAsync();

        var service = new BillingService(db);
        var admin = Guid.NewGuid();
        await service.RecordPaymentFailureAsync(unpaidInv.Id, 75m, "fail-before-void", "Short on cash", admin, default);

        var voided = await service.VoidInvoiceAsync(unpaidInv.Id, "Session entered on wrong PC", admin, default);
        voided.InvoiceStatus.Should().Be("CANCELLED");
        voided.Payments.Should().ContainSingle(p => p.PaymentStatus == "FAILED");
        (await db.AuditLogs.AnyAsync(a => a.Action == "INVOICE_VOIDED" && a.TargetId == unpaidInv.Id)).Should().BeTrue();

        await FluentActions.Invoking(() => service.VoidInvoiceAsync(unpaidInv.Id, "Double void", admin, default))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => service.ConfirmCashAsync(unpaidInv.Id, 75m, "pay-voided", admin, default))
            .Should().ThrowAsync<InvalidOperationException>();

        await service.ConfirmCashAsync(paidInv.Id, 60m, "pay-for-ref", admin, default);
        await FluentActions.Invoking(() => service.VoidInvoiceAsync(paidInv.Id, "Cannot void paid", admin, default))
            .Should().ThrowAsync<InvalidOperationException>();

        var refund = await service.ConfirmCashRefundAsync(paidInv.Id, 60m, "ref-reason-key", admin, default, reason: "Hardware crash", reference: "REF-RCPT-9");
        refund.PaymentReference.Should().Be("REF-RCPT-9");
        (await db.AuditLogs.OrderByDescending(a => a.OccurredAt).FirstAsync(a => a.Action == "CASH_REFUND_CONFIRMED")).Details.Should().Contain("Hardware crash");
    }

    private sealed class StubHubContext : IHubContext<AgentHub>
    {
        public bool ShouldThrow { get; set; }
        public int SendCount { get; private set; }
        public IReadOnlyList<string> LastGroups { get; private set; } = [];
        public IHubClients Clients => new StubHubClients(this);
        public IGroupManager Groups => throw new NotImplementedException();

        private sealed class StubHubClients(StubHubContext owner) : IHubClients
        {
            public IClientProxy Group(string groupName) => new StubClientProxy(owner);
            public IClientProxy All => new StubClientProxy(owner);
            public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => new StubClientProxy(owner);
            public IClientProxy Client(string connectionId) => new StubClientProxy(owner);
            public IClientProxy Clients(IReadOnlyList<string> connectionIds) => new StubClientProxy(owner);
            public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => new StubClientProxy(owner);
            public IClientProxy Groups(IReadOnlyList<string> groupNames) { owner.LastGroups = groupNames.ToArray(); return new StubClientProxy(owner); }
            public IClientProxy User(string userId) => new StubClientProxy(owner);
            public IClientProxy Users(IReadOnlyList<string> userIds) => new StubClientProxy(owner);
        }

        private sealed class StubClientProxy(StubHubContext owner) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                if (owner.ShouldThrow)
                    throw new InvalidOperationException("Simulated SignalR failure");
                owner.SendCount++;
                return Task.CompletedTask;
            }
        }
    }
}
