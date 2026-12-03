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

        var part1 = await service.ConfirmCashAsync(invoice.Id, 40m, "part-1", staff, default, allowPartial: true);
        part1.PaymentStatus.Should().Be("PAID");
        (await db.SessionInvoices.FindAsync(invoice.Id))!.InvoiceStatus.Should().Be("PARTIALLY_PAID");

        var part2 = await service.ConfirmCashAsync(invoice.Id, 60m, "part-2", staff, default, allowPartial: true);
        part2.PaymentStatus.Should().Be("PAID");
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

    private sealed class StubHubContext : IHubContext<AgentHub>
    {
        public bool ShouldThrow { get; set; }
        public int SendCount { get; private set; }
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
            public IClientProxy Groups(IReadOnlyList<string> groupNames) => new StubClientProxy(owner);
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
