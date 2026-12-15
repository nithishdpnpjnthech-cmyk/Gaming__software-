using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.SignalR;
using Moq;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using Xunit;

namespace GamingCafe.Api.Tests;

public class SessionPricingAndLifecycleTests
{
    [Fact]
    public async Task StartSession_RejectsCrossBranchCustomerAndExcludedWalletPayment()
    {
        var (db, pricing, sessions, devices, commands, logs) = CreateContext();
        var device = new Device { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), DeviceCode = "BRANCH-PC", DisplayName = "PC", RegistrationStatus = "APPROVED" };
        var customer = new Customer { Id = Guid.NewGuid(), BranchId = Guid.NewGuid(), Name = "Customer", IsActive = true };
        db.Devices.Add(device);
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        var service = new GamingSessionService(sessions, devices, pricing, logs, new DeviceCommandService(commands, devices, logs));
        var request = new Shared.DTOs.StartSessionRequestDto { DeviceId = device.Id, CustomerId = customer.Id, DurationMinutes = 60, PricingType = "HOURLY" };

        await FluentActions.Invoking(() => service.StartSessionAsync(request, Guid.NewGuid()))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*same branch*");
        request.CustomerId = null;
        request.PaymentMethod = "WALLET";
        await FluentActions.Invoking(() => service.StartSessionAsync(request, Guid.NewGuid()))
            .Should().ThrowAsync<ArgumentException>().WithMessage("*supported payment method*");
        db.GamingSessions.Should().BeEmpty();
    }

    private (GamingCafeDbContext, PricingEngine, SessionRepository, DeviceRepository, CommandRepository, LogRepository) CreateContext(bool seedRate = true)
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new GamingCafeDbContext(options);
        // Test fixture values only (not approved business values). The original engine was tax-inclusive.
        db.SystemSettings.Add(new SystemSetting { SettingKey = "billing.tax_percent", SettingValue = "18" });
        db.SystemSettings.Add(new SystemSetting { SettingKey = BillingSettingKeys.QuoteValidityMinutes, SettingValue = "5" });
        db.SystemSettings.Add(new SystemSetting { SettingKey = "billing.tax_method", SettingValue = "\"INCLUSIVE\"" });
        db.SaveChanges();
        if (seedRate)
        {
            db.SessionRates.Add(new SessionRate { Id = Guid.NewGuid(), Name = "Test rate", HourlyRate = 60m, IsActive = true, IsDefault = true });
            db.SaveChanges();
        }

        var sessionRepo = new SessionRepository(db);
        var deviceRepo = new DeviceRepository(db);
        var cmdRepo = new CommandRepository(db);
        var logRepo = new LogRepository(db);
        var pricingEngine = new PricingEngine(sessionRepo, new SystemSettingsRepository(db));

        return (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo);
    }

    [Fact]
    public async Task Pricing_RequiresConfiguredRateAndValidPackage()
    {
        var (_, pricing, _, _, _, _) = CreateContext(false);
        await FluentActions.Invoking(() => pricing.CalculateSessionPriceAsync("HOURLY", 60))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => pricing.CalculateSessionPriceAsync("PACKAGE", 60, Guid.NewGuid()))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Pricing_UsesConfiguredTaxAndRejectsInvalidConfiguration()
    {
        var (db, pricing, _, _, _, _) = CreateContext();
        var setting = await db.SystemSettings.FindAsync("billing.tax_percent");
        setting!.SettingValue = "5";
        await db.SaveChangesAsync();
        var quote = await pricing.CalculateSessionPriceAsync("HOURLY", 60);
        quote.GstPercentage.Should().Be(5);
        quote.TaxAmount.Should().Be(Math.Round(quote.TotalAmount * 5m / 105m, 2));
        setting.SettingValue = "101";
        await db.SaveChangesAsync();
        await FluentActions.Invoking(() => pricing.CalculateSessionPriceAsync("HOURLY", 60))
            .Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task StandardHourlyPricing_CalculatesCorrectAmountInINR()
    {
        var (db, pricingEngine, sessionRepo, _, _, _) = CreateContext(false);

        // Seed rate (60 INR/hr)
        await db.SessionRates.AddAsync(new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "Standard",
            HourlyRate = 60.00m,
            IsActive = true,
            IsDefault = true
        });
        await db.SaveChangesAsync();

        // 90 minutes = 1.5 hrs = 90 INR
        var result = await pricingEngine.CalculateSessionPriceAsync("HOURLY", 90);

        result.Should().NotBeNull();
        result.BaseAmount.Should().Be(90.00m);
        result.TotalAmount.Should().Be(90.00m);
        result.Currency.Should().Be("INR");
    }

    [Fact]
    public async Task WeekendPricing_AppliesWhenSessionIsOnWeekend()
    {
        var (db, pricingEngine, sessionRepo, _, _, _) = CreateContext(false);

        await db.SessionRates.AddAsync(new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "Standard",
            HourlyRate = 60.00m,
            WeekendRate = 80.00m,
            IsActive = true,
            IsDefault = true
        });
        await db.SaveChangesAsync();

        // Saturday (Weekend)
        var saturday = new DateTime(2026, 11, 28, 14, 0, 0, DateTimeKind.Utc);
        var result = await pricingEngine.CalculateSessionPriceAsync("HOURLY", 60, null, 0, saturday);

        result.RateTypeApplied.Should().Be("WEEKEND");
        result.TotalAmount.Should().Be(80.00m);
    }

    [Fact]
    public async Task PrepaidPackage_AppliesFixedPackageRate()
    {
        var (db, pricingEngine, sessionRepo, _, _, _) = CreateContext(false);

        var pkgId = Guid.NewGuid();
        await db.SessionPackages.AddAsync(new SessionPackage
        {
            Id = pkgId,
            Name = "3 Hours Pro Pass",
            DurationMinutes = 180,
            Price = 150.00m,
            IsActive = true
        });
        await db.SaveChangesAsync();

        var result = await pricingEngine.CalculateSessionPriceAsync("PACKAGE", 180, pkgId);

        result.RateTypeApplied.Should().Be("PACKAGE");
        result.TotalAmount.Should().Be(150.00m);
    }

    [Fact]
    public async Task DuplicateActiveSessionOnSinglePC_IsPrevented()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        // Seed approved PC
        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-001",
            DisplayName = "Gaming Station 1",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.Users.AddAsync(new User
        {
            Id = adminId,
            Username = "admin",
            PasswordHash = "hash",
            IsActive = true
        });
        await db.SaveChangesAsync();

        // Start 1st Session
        var s1 = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "John Doe",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        s1.Should().NotBeNull();
        s1.SessionStatus.Should().Be("ACTIVE");

        // Attempting to start 2nd session on SAME PC while active must throw InvalidOperationException
        Func<Task> act = async () =>
        {
            await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
            {
                DeviceId = deviceId,
                CustomerName = "Jane Smith",
                DurationMinutes = 60,
                PricingType = "HOURLY"
            }, adminId);
        };

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*already has an active or paused session*");
    }

    [Fact]
    public async Task PauseAndResumeSession_ExtendsEndTimeWithoutCustomerLosingTime()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-002",
            DisplayName = "Gaming Station 2",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var session = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Player One",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        var initialEndTime = session.EndTimeUtc;
        initialEndTime.Should().NotBeNull();

        // Pause Session
        var paused = await sessionService.PauseSessionAsync(session.Id, adminId);
        paused.SessionStatus.Should().Be("PAUSED");

        // Fast forward 10 seconds and resume
        var resumed = await sessionService.ResumeSessionAsync(session.Id, adminId);
        resumed.SessionStatus.Should().Be("ACTIVE");
        resumed.EndTimeUtc.Should().NotBeNull();
        resumed.EndTimeUtc!.Value.Should().BeOnOrAfter(initialEndTime!.Value);
    }

    [Fact]
    public async Task RepeatedExtensionRequest_ReturnsThePendingOneInsteadOfCreatingAnother()
    {
        var (db, pricing, sessions, devices, commands, logs) = CreateContext();
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-DUP", DisplayName = "Test", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var service = new GamingSessionService(sessions, devices, pricing, logs, new DeviceCommandService(commands, devices, logs));
        var session = await service.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto { DeviceId = device.Id, CustomerName = "Test", DurationMinutes = 60, PricingType = "HOURLY" }, Guid.NewGuid());

        var first = await service.RequestExtensionAsync(session.Id, 30);
        var again = await service.RequestExtensionAsync(session.Id, 30);
        var different = await service.RequestExtensionAsync(session.Id, 60);

        again.Id.Should().Be(first.Id);
        different.Id.Should().NotBe(first.Id);
        db.SessionExtensionRequests.Count().Should().Be(2);
    }

    [Fact]
    public async Task ExtensionReview_NotifiesOnlyAfterStateIsSaved_AndDeliveryFailureDoesNotUndoIt()
    {
        var (db, pricing, sessions, devices, commands, logs) = CreateContext();
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-NOTIFY", DisplayName = "Test", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var commandService = new DeviceCommandService(commands, devices, logs);
        var setup = new GamingSessionService(sessions, devices, pricing, logs, commandService);
        var admin = Guid.NewGuid();
        var session = await setup.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto { DeviceId = device.Id, CustomerName = "Test", DurationMinutes = 60, PricingType = "HOURLY" }, admin);
        var request = await setup.RequestExtensionAsync(session.Id, 30);
        var proxy = new Mock<IClientProxy>();
        proxy.Setup(x => x.SendCoreAsync("ExtensionReviewed", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                db.SessionExtensionRequests.Single(x => x.Id == request.Id).RequestStatus.Should().Be("APPROVED");
                db.SessionInvoices.Count(x => x.SessionId == session.Id).Should().Be(2);
            }).ThrowsAsync(new IOException("Simulated notification failure"));
        var clients = new Mock<IHubClients>();
        clients.Setup(x => x.Group(It.IsAny<string>())).Returns(proxy.Object);
        var hub = new Mock<IHubContext<AgentHub>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        var service = new GamingSessionService(sessions, devices, pricing, logs, commandService, hub.Object);
        var reviewed = await service.ReviewExtensionRequestAsync(request.Id, new Shared.DTOs.ReviewExtensionRequestDto { Approved = true }, admin);
        reviewed.RequestStatus.Should().Be("APPROVED");
        proxy.Verify(x => x.SendCoreAsync("ExtensionReviewed", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Extend_SendsNewRemainingTimeToThePcRightAway()
    {
        var (db, pricing, sessions, devices, commands, logs) = CreateContext();
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-EXTEND", DisplayName = "Test", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var commandService = new DeviceCommandService(commands, devices, logs);
        var admin = Guid.NewGuid();
        var sent = new System.Collections.Generic.List<(string Group, object? Payload)>();
        var clients = new Mock<IHubClients>();
        clients.Setup(x => x.Group(It.IsAny<string>())).Returns((string group) =>
        {
            var proxy = new Mock<IClientProxy>();
            proxy.Setup(x => x.SendCoreAsync("SessionUpdated", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()))
                .Callback((string _, object?[] args, CancellationToken _) => sent.Add((group, args[0])))
                .Returns(Task.CompletedTask);
            return proxy.Object;
        });
        var hub = new Mock<IHubContext<AgentHub>>();
        hub.Setup(x => x.Clients).Returns(clients.Object);
        var service = new GamingSessionService(sessions, devices, pricing, logs, commandService, hub.Object);
        var session = await service.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto { DeviceId = device.Id, CustomerName = "Test", DurationMinutes = 60, PricingType = "HOURLY" }, admin);

        var extended = await service.ExtendSessionAsync(session.Id, new Shared.DTOs.ExtendSessionRequestDto { AdditionalMinutes = 30 }, admin);

        sent.Should().ContainSingle();
        sent[0].Group.Should().Be($"device_{device.Id}");
        var payload = sent[0].Payload.Should().BeOfType<Shared.DTOs.ClientSessionNotificationDto>().Subject;
        payload.SessionId.Should().Be(session.Id);
        payload.AllocatedDurationMinutes.Should().Be(90);
        payload.RemainingSeconds.Should().Be(extended.RemainingSeconds);
        payload.RemainingSeconds.Should().BeGreaterThan(89 * 60);
    }

    [Fact]
    public async Task ExtensionApproval_WhenSessionEnded_LeavesRequestPendingAndCreatesNoInvoice()
    {
        var (db, pricing, sessions, devices, commands, logs) = CreateContext();
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-FAIL", DisplayName = "Test", RegistrationStatus = "APPROVED" };
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        var service = new GamingSessionService(sessions, devices, pricing, logs, new DeviceCommandService(commands, devices, logs));
        var admin = Guid.NewGuid();
        var session = await service.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto { DeviceId = device.Id, CustomerName = "Test", DurationMinutes = 60, PricingType = "HOURLY" }, admin);
        var request = await service.RequestExtensionAsync(session.Id, 30);
        var stored = await db.GamingSessions.FindAsync(session.Id);
        stored!.SessionStatus = "COMPLETED";
        await db.SaveChangesAsync();
        await FluentActions.Invoking(() => service.ReviewExtensionRequestAsync(request.Id, new Shared.DTOs.ReviewExtensionRequestDto { Approved = true }, admin))
            .Should().ThrowAsync<InvalidOperationException>();
        (await db.SessionExtensionRequests.FindAsync(request.Id))!.RequestStatus.Should().Be("PENDING");
        (await db.SessionInvoices.CountAsync(x => x.SessionId == session.Id)).Should().Be(1);
    }

    [Fact]
    public async Task ExtensionRequestWorkflow_RequestsAndApprovesCorrectly()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-003",
            DisplayName = "Gaming Station 3",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var session = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Racer X",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        // 1. Customer initiates Extension Request (+30m)
        var extReq = await sessionService.RequestExtensionAsync(session.Id, 30);
        extReq.Should().NotBeNull();
        extReq.RequestStatus.Should().Be("PENDING");
        extReq.RequestedDurationMinutes.Should().Be(30);

        // 2. Admin Reviews & Approves
        var reviewed = await sessionService.ReviewExtensionRequestAsync(extReq.Id, new Shared.DTOs.ReviewExtensionRequestDto
        {
            Approved = true,
            PaymentMethod = "CASH"
        }, adminId);

        reviewed.RequestStatus.Should().Be("APPROVED");

        // 3. Verify session duration increased by 30 minutes
        var updatedSession = await sessionService.GetSessionByIdAsync(session.Id);
        updatedSession!.AllocatedDurationMinutes.Should().Be(90);
        await FluentActions.Invoking(() => sessionService.ReviewExtensionRequestAsync(extReq.Id, new Shared.DTOs.ReviewExtensionRequestDto { Approved = true }, adminId))
            .Should().ThrowAsync<InvalidOperationException>();
        (await sessionService.GetSessionByIdAsync(session.Id))!.AllocatedDurationMinutes.Should().Be(90);
    }

    [Fact]
    public async Task RateSnapshotting_PreservesHistoricalBillingWhenAdminChangesRate()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext(false);
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        // 1. Seed rate at 60 INR
        var rate = new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "Standard Rate",
            HourlyRate = 60.00m,
            IsActive = true,
            IsDefault = true
        };
        await db.SessionRates.AddAsync(rate);

        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-004",
            DisplayName = "Gaming Station 4",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        // 2. Start session at 60 INR/hr
        var session = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Alice",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        session.AppliedHourlyRate.Should().Be(60.00m);
        session.AppliedRateName.Should().Be("Standard Rate");

        // 3. Admin modifies the rate card tomorrow to 100 INR/hr
        rate.HourlyRate = 100.00m;
        rate.Name = "Inflated Rate";
        await db.SaveChangesAsync();

        // 4. Historical session must still show 60.00 INR and "Standard Rate"
        var historicalSession = await sessionService.GetSessionByIdAsync(session.Id);
        historicalSession!.AppliedHourlyRate.Should().Be(60.00m);
        historicalSession.AppliedRateName.Should().Be("Standard Rate");
        historicalSession.TotalAmount.Should().Be(60.00m);
    }

    [Fact]
    public async Task TransactionIdempotencyAndRefundSign_ConformsToFinancialLedgerRules()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-005",
            DisplayName = "Gaming Station 5",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var session = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Bob",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        var invoice = (await sessionRepo.GetInvoicesForSessionAsync(session.Id)).Single();
        var billing = new BillingService(db);
        (await sessionRepo.GetPaymentsForSessionAsync(session.Id)).Should().BeEmpty();
        await billing.ConfirmCashAsync(invoice.Id, invoice.TotalAmount, "cash-confirm", adminId, default);
        await FluentActions.Invoking(() => sessionService.CancelSessionAsync(session.Id, adminId)).Should().ThrowAsync<InvalidOperationException>();
        var refund = await billing.ConfirmCashRefundAsync(invoice.Id, invoice.TotalAmount, "cash-refund", adminId, default);
        (await billing.ConfirmCashRefundAsync(invoice.Id, invoice.TotalAmount, "cash-refund", adminId, default)).Id.Should().Be(refund.Id);
        await sessionService.CancelSessionAsync(session.Id, adminId, "Customer changed mind");

        // Inspect transactions
        var transactions = await sessionRepo.GetTransactionsForSessionAsync(session.Id);
        transactions.Should().HaveCount(2);

        var initialTx = transactions[0];
        initialTx.TransactionType.Should().Be("ADJUSTMENT");
        initialTx.Amount.Should().BePositive();
        initialTx.IdempotencyKey.Should().NotBeNullOrWhiteSpace();

        var refundTx = transactions[1];
        refundTx.TransactionType.Should().Be("REFUND");
        refundTx.Amount.Should().BeNegative(); // Strict negative sign for refunds!
        refundTx.IdempotencyKey.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task SessionLifecycleEvents_RecordsChronologicalMilestones()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-006",
            DisplayName = "Gaming Station 6",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var session = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Charlie",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        await sessionService.PauseSessionAsync(session.Id, adminId);
        await sessionService.ResumeSessionAsync(session.Id, adminId);
        await sessionService.EndSessionAsync(session.Id, adminId, "Playtime completed");

        var events = await sessionService.GetSessionEventsAsync(session.Id);
        events.Should().HaveCount(5); // Payment is recorded only after explicit confirmation.
        events[0].EventType.Should().Be("SESSION_CREATED");
        events[1].EventType.Should().Be("SESSION_STARTED");
        events[2].EventType.Should().Be("SESSION_PAUSED");
        events[3].EventType.Should().Be("SESSION_RESUMED");
        events[4].EventType.Should().Be("SESSION_TERMINATED");
    }

    [Fact]
    public async Task InvoiceAndPayment_AreGeneratedAndLinkedOnStartAndExtension()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-007",
            DisplayName = "Gaming Station 7",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        // 1. Start session
        var session = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Gamer 7",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        // Verify Invoices and Payments for Session
        var invoices = await sessionRepo.GetInvoicesForSessionAsync(session.Id);
        invoices.Should().HaveCount(1);
        var inv1 = invoices[0];
        inv1.InvoiceNumber.Should().StartWith("INV-");
        inv1.InvoiceStatus.Should().Be("ISSUED");
        inv1.TotalAmount.Should().Be(session.TotalAmount);
        inv1.Subtotal.Should().Be(session.BaseAmount);
        inv1.TaxAmount.Should().Be(session.TaxAmount);

        var payments = await sessionRepo.GetPaymentsForSessionAsync(session.Id);
        payments.Should().BeEmpty();
        var p1 = await new BillingService(db).ConfirmCashAsync(inv1.Id, inv1.TotalAmount, "initial-cash", adminId, default);
        p1.InvoiceId.Should().Be(inv1.Id);
        p1.PaymentType.Should().Be("ADJUSTMENT");
        p1.Amount.Should().Be(session.TotalAmount);
        p1.PaymentStatus.Should().Be("PAID");
        p1.IdempotencyKey.Should().NotBeNullOrWhiteSpace();

        // 2. Request and approve extension
        var ext = await sessionService.RequestExtensionAsync(session.Id, 30);
        await sessionService.ReviewExtensionRequestAsync(ext.Id, new Shared.DTOs.ReviewExtensionRequestDto
        {
            Approved = true,
            PaymentMethod = "UPI"
        }, adminId);

        // Approval creates an unpaid invoice and must not record receipt of money.
        var updatedInvoices = await sessionRepo.GetInvoicesForSessionAsync(session.Id);
        updatedInvoices.Should().HaveCount(2);

        var extInvoice = updatedInvoices.Find(i => i.Id != inv1.Id);
        extInvoice.Should().NotBeNull();
        extInvoice!.InvoiceNumber.Should().StartWith("INV-");
        extInvoice.InvoiceNumber.Should().NotBe(inv1.InvoiceNumber);
        extInvoice.InvoiceStatus.Should().Be("ISSUED");

        var updatedPayments = await sessionRepo.GetPaymentsForSessionAsync(session.Id);
        updatedPayments.Should().ContainSingle().Which.Id.Should().Be(p1.Id);
        (await sessionService.GetSessionByIdAsync(session.Id))!.PaymentStatus.Should().Be("PARTIALLY_PAID");
    }

    [Fact]
    public async Task CustomerRegistrationAndSessionLinking_WorksCorrectly()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-008",
            DisplayName = "Gaming Station 8",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });

        // 1. Register customer
        var customer = await sessionRepo.CreateCustomerAsync(new Customer
        {
            Id = Guid.NewGuid(),
            CustomerCode = "CUST-001",
            Name = "Vip Gamer",
            Phone = "9876543210",
            Email = "vip@gamingcafe.local",
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow
        });
        customer.Should().NotBeNull();

        // 2. Start session with CustomerId
        var session = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            DurationMinutes = 120,
            PricingType = "HOURLY"
        }, adminId);

        session.CustomerId.Should().Be(customer.Id);

        var loaded = await sessionService.GetSessionByIdAsync(session.Id);
        loaded.Should().NotBeNull();
        loaded!.CustomerId.Should().Be(customer.Id);
    }

    [Fact]
    public async Task Cancellation_OfUnpaidSession_CancelsInvoiceWithoutFakingRefund()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();

        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-009",
            DisplayName = "Gaming Station 9",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var session = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Refund Tester",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        // Cancel
        await sessionService.CancelSessionAsync(session.Id, adminId, "Immediate refund requested");

        var invoices = await sessionRepo.GetInvoicesForSessionAsync(session.Id);
        invoices.Should().ContainSingle().Which.InvoiceStatus.Should().Be("CANCELLED");

        var payments = await sessionRepo.GetPaymentsForSessionAsync(session.Id);
        payments.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var cmdService = new DeviceCommandService(cmdRepo, deviceRepo, logRepo, sessions: sessionRepo);
        var sessionService = new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo, cmdService);

        var deviceId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        await db.Users.AddAsync(new User
        {
            Id = adminId,
            Username = "j03-admin",
            PasswordHash = "hash",
            IsActive = true
        });
        await db.Devices.AddAsync(new Device
        {
            Id = deviceId,
            DeviceCode = "PC-J03",
            DisplayName = "J03 Station",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();

        var active = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = deviceId,
            CustomerName = "Timer Guard",
            DurationMinutes = 60,
            PricingType = "HOURLY"
        }, adminId);

        var lockCmd = await cmdService.DispatchCommandAsync(deviceId, adminId, "LOCK", "Mid-session lock", 300);
        var statusCmd = await cmdService.DispatchCommandAsync(deviceId, adminId, "GET_STATUS", "Status probe", 300);
        lockCmd.Should().NotBeNull();
        statusCmd.Should().NotBeNull();

        // Simulate DISPATCHED -> ACKNOWLEDGED -> FAILED without touching session timers
        lockCmd!.CommandStatus = "DISPATCHED";
        lockCmd.DispatchedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        (await cmdService.AcknowledgeCommandAsync(new Shared.DTOs.CommandAckDto
        {
            CommandId = lockCmd.Id,
            DeviceId = deviceId,
            Status = "ACKNOWLEDGED"
        })).Should().BeTrue();
        (await cmdService.AcknowledgeCommandAsync(new Shared.DTOs.CommandAckDto
        {
            CommandId = lockCmd.Id,
            DeviceId = deviceId,
            Status = "FAILED",
            ErrorMessage = "Lock rejected"
        })).Should().BeTrue();

        var afterActive = (await sessionService.GetSessionByIdAsync(active.Id))!;
        afterActive.SessionStatus.Should().Be("ACTIVE");
        afterActive.EndTimeUtc.Should().Be(active.EndTimeUtc);
        afterActive.AllocatedDurationMinutes.Should().Be(60);

        var paused = await sessionService.PauseSessionAsync(active.Id, adminId);
        await cmdService.DispatchCommandAsync(deviceId, adminId, "UNLOCK", "Paused unlock check", 300);
        var afterPaused = (await sessionService.GetSessionByIdAsync(active.Id))!;
        afterPaused.SessionStatus.Should().Be("PAUSED");
        afterPaused.RemainingSeconds.Should().Be(paused.RemainingSeconds);
        afterPaused.EndTimeUtc.Should().Be(paused.EndTimeUtc);
    }

    [Fact]
    public async Task PricingEngine_SelectsRequestedRateAndIncludesSignedQuoteMetadata()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var vipRate = new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "VIP RTX 4090",
            Description = "Flagship 240Hz station",
            HourlyRate = 150m,
            IsActive = true
        };
        var disabledRate = new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "Retired Rate",
            HourlyRate = 40m,
            IsActive = false
        };
        db.SessionRates.AddRange(vipRate, disabledRate);
        await db.SaveChangesAsync();

        var service = CreateSigningService(db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo);
        var quote = await service.CreateQuoteAsync(new Shared.DTOs.CreateQuoteRequestDto
        {
            PricingType = "HOURLY", DurationMinutes = 60, DiscountAmount = 10m, RateId = vipRate.Id
        }, Guid.Empty);
        quote.QuoteId.Should().NotBeNull();
        quote.AppliedRateName.Should().Be("VIP RTX 4090");
        quote.RateDescription.Should().Be("Flagship 240Hz station");
        quote.BaseAmount.Should().Be(150m);
        quote.DiscountAmount.Should().Be(10m);
        quote.TotalAmount.Should().Be(140m);
        quote.CalculatedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        quote.GstPercentage.Should().Be(18m);
        quote.TaxMethod.Should().Be("INCLUSIVE");

        await FluentActions.Invoking(() => pricingEngine.CalculateSessionPriceAsync("HOURLY", 60, null, 0m, DateTime.UtcNow, default, disabledRate.Id))
            .Should().ThrowAsync<InvalidOperationException>();
        await FluentActions.Invoking(() => pricingEngine.CalculateSessionPriceAsync("HOURLY", 900))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task StartSession_ValidatesSignedQuoteAndRejectsTamperedExpiredOrChangedRates()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext();
        var vipRate = new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "VIP",
            HourlyRate = 120m,
            IsActive = true
        };
        var device = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = "PC-QUOTE-01",
            DisplayName = "Quote Station",
            RegistrationStatus = "APPROVED",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var admin = new User
        {
            Id = Guid.NewGuid(),
            Username = "quote-admin",
            PasswordHash = "hash",
            IsActive = true
        };
        db.SessionRates.Add(vipRate);
        db.Devices.Add(device);
        db.Users.Add(admin);
        (await db.SystemSettings.FindAsync(BillingSettingKeys.QuoteValidityMinutes))!.SettingValue = "15"; // the shared fixture already seeds this key
        await db.SaveChangesAsync();

        var sessionService = CreateSigningService(db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo);
        var quoteRequest = new Shared.DTOs.CreateQuoteRequestDto
        {
            PricingType = "HOURLY", DurationMinutes = 60, RateId = vipRate.Id, DeviceId = device.Id
        };
        var quote = await sessionService.CreateQuoteAsync(quoteRequest, admin.Id);

        await FluentActions.Invoking(() => sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerName = "Quote Tester",
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 60,
            QuoteId = quote.QuoteId
        }, admin.Id)).Should().ThrowAsync<ArgumentException>().WithMessage("*signed session quote is required*");

        await FluentActions.Invoking(() => sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerName = "Quote Tester",
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 60,
            QuoteId = Guid.NewGuid(),
            QuoteReference = quote.QuoteReference
        }, admin.Id)).Should().ThrowAsync<GamingCafe.Api.Interfaces.SessionConflictException>().WithMessage("*Refresh the quote*");

        quote.QuoteId.Should().NotBeNull();

        // Unknown quote id rejected
        await FluentActions.Invoking(() => sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerName = "Quote Tester",
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 60,
            QuoteId = Guid.NewGuid()
        }, admin.Id)).Should().ThrowAsync<KeyNotFoundException>().WithMessage("*Quote not found*");

        // Mismatched duration against persisted quote rejected
        await FluentActions.Invoking(() => sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerName = "Quote Tester",
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 120,
            QuoteId = quote.QuoteId
        }, admin.Id)).Should().ThrowAsync<ArgumentException>();

        // Expired quote rejected cleanly
        var expiredQuote = await sessionService.CreateQuoteAsync(quoteRequest, admin.Id);
        var storedExpiredQuote = await db.PricingQuotes.FindAsync(expiredQuote.QuoteId!.Value);
        storedExpiredQuote!.ExpiresAtUtc = DateTime.UtcNow.AddSeconds(-1);
        await db.SaveChangesAsync();
        await FluentActions.Invoking(() => sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerName = "Quote Tester",
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 60,
            QuoteId = expiredQuote.QuoteId,
            QuoteReference = expiredQuote.QuoteReference
        }, admin.Id)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*expired*");

        // Valid quote succeeds with backend rate and persists invoice
        var started = await sessionService.StartSessionAsync(new Shared.DTOs.StartSessionRequestDto
        {
            DeviceId = device.Id,
            CustomerName = "Quote Tester",
            PricingType = "HOURLY",
            RateId = vipRate.Id,
            DurationMinutes = 60,
            QuoteId = quote.QuoteId,
            QuoteReference = quote.QuoteReference
        }, admin.Id);
        started.TotalAmount.Should().Be(120m);
        (await sessionRepo.GetInvoicesForSessionAsync(started.Id)).Should().ContainSingle(i => i.TotalAmount == 120m && i.InvoiceStatus == "ISSUED");
    }

    private static GamingSessionService CreateSigningService(GamingCafeDbContext db, PricingEngine pricingEngine,
        SessionRepository sessionRepo, DeviceRepository deviceRepo, CommandRepository cmdRepo, LogRepository logRepo)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string?>
            {
                ["Jwt:SecretKey"] = "test-only-shared-quote-fixture-signing-key"
            }).Build();
        return new GamingSessionService(sessionRepo, deviceRepo, pricingEngine, logRepo,
            new DeviceCommandService(cmdRepo, deviceRepo, logRepo, sessions: sessionRepo),
            taxConfig: new TaxConfigurationProvider(new SystemSettingsRepository(db)), configuration: configuration);
    }

    [Fact]
    public async Task BillingController_FiltersBySessionIdAndComputesServerPaidAndRemainingBalance()
    {
        var (db, _, _, _, _, _) = CreateContext();
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-BILL-01", DisplayName = "Billing Rig", RegistrationStatus = "APPROVED" };
        var sessionA = new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            CustomerName = "Billing Player",
            PricingType = "HOURLY",
            AppliedRateName = "VIP RTX",
            AllocatedDurationMinutes = 90,
            SessionStatus = "ACTIVE",
            PaymentStatus = "PENDING"
        };
        var sessionB = new GamingSession { Id = Guid.NewGuid(), DeviceId = device.Id, CustomerName = "Other Player", SessionStatus = "ACTIVE" };
        var invoiceA = new SessionInvoice { Id = Guid.NewGuid(), SessionId = sessionA.Id, InvoiceNumber = "INV-BILL-A", TotalAmount = 150m, InvoiceStatus = "ISSUED" };
        var invoiceB = new SessionInvoice { Id = Guid.NewGuid(), SessionId = sessionB.Id, InvoiceNumber = "INV-BILL-B", TotalAmount = 80m, InvoiceStatus = "ISSUED" };
        db.Devices.Add(device);
        db.GamingSessions.AddRange(sessionA, sessionB);
        db.SessionInvoices.AddRange(invoiceA, invoiceB);
        await db.SaveChangesAsync();

        var billingService = new BillingService(db);
        var staffId = Guid.NewGuid();
        await billingService.ConfirmCashAsync(invoiceA.Id, 60m, "cash-partial-1", staffId, default, allowPartial: true);

        var controller = new GamingCafe.Api.Controllers.BillingController(billingService);
        var actionResult = await controller.List(offset: 0, limit: 50, sessionId: sessionA.Id);
        var ok = actionResult.Should().BeOfType<Microsoft.AspNetCore.Mvc.OkObjectResult>().Subject;
        var json = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(ok.Value!));
        var rows = json.RootElement.EnumerateArray().ToList();
        rows.Should().ContainSingle();
        var row = rows[0];
        row.GetProperty("InvoiceNumber").GetString().Should().Be("INV-BILL-A");
        row.GetProperty("PaidAmount").GetDecimal().Should().Be(60m);
        row.GetProperty("RemainingBalance").GetDecimal().Should().Be(90m);
        row.GetProperty("InvoiceStatus").GetString().Should().Be("PARTIALLY_PAID");
        row.GetProperty("CustomerName").GetString().Should().Be("Billing Player");
        row.GetProperty("DeviceCode").GetString().Should().Be("PC-BILL-01");
        row.GetProperty("AppliedRateName").GetString().Should().Be("VIP RTX");
    }
}
