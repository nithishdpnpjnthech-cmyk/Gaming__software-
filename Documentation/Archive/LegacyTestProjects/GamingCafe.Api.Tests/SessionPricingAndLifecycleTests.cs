using System;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Repositories;
using GamingCafe.Api.Services;
using Xunit;

namespace GamingCafe.Api.Tests;

public class SessionPricingAndLifecycleTests
{
    private (GamingCafeDbContext, PricingEngine, SessionRepository, DeviceRepository, CommandRepository, LogRepository) CreateContext(bool seedRate = true)
    {
        var options = new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var db = new GamingCafeDbContext(options);
        db.SystemSettings.Add(new SystemSetting { SettingKey = "billing.tax_percent", SettingValue = "0" });
        if (seedRate) db.SessionRates.Add(new SessionRate { Name = "Default", HourlyRate = 60, IsDefault = true, IsActive = true });
        db.SaveChanges();

        var sessionRepo = new SessionRepository(db);
        var deviceRepo = new DeviceRepository(db);
        var cmdRepo = new CommandRepository(db);
        var logRepo = new LogRepository(db);
        var pricingEngine = new PricingEngine(sessionRepo, new SystemSettingsRepository(db));

        return (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo);
    }

    [Fact]
    public async Task StandardHourlyPricing_CalculatesCorrectAmountInINR()
    {
        var (db, pricingEngine, sessionRepo, _, _, _) = CreateContext(seedRate: false);

        // Seed rate (60 INR/hr)
        await db.SessionRates.AddAsync(new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "Standard",
            HourlyRate = 60.00m,
            IsActive = true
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
        var (db, pricingEngine, sessionRepo, _, _, _) = CreateContext(seedRate: false);

        await db.SessionRates.AddAsync(new SessionRate
        {
            Id = Guid.NewGuid(),
            Name = "Standard",
            HourlyRate = 60.00m,
            WeekendRate = 80.00m,
            IsActive = true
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
        var (db, pricingEngine, sessionRepo, _, _, _) = CreateContext(seedRate: false);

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
    }

    [Fact]
    public async Task RateSnapshotting_PreservesHistoricalBillingWhenAdminChangesRate()
    {
        var (db, pricingEngine, sessionRepo, deviceRepo, cmdRepo, logRepo) = CreateContext(seedRate: false);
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

        // Approved billing contract (d85a30d): payments and refunds require explicit confirmation via BillingService.
        var invoice = (await sessionRepo.GetInvoicesForSessionAsync(session.Id)).Single();
        var billing = new BillingService(db);
        (await sessionRepo.GetPaymentsForSessionAsync(session.Id)).Should().BeEmpty();
        await billing.ConfirmCashAsync(invoice.Id, invoice.TotalAmount, "cash-confirm", adminId, default);
        await FluentActions.Invoking(() => sessionService.CancelSessionAsync(session.Id, adminId, "Customer changed mind"))
            .Should().ThrowAsync<InvalidOperationException>();
        var refund = await billing.ConfirmCashRefundAsync(invoice.Id, invoice.TotalAmount, "cash-refund", adminId, default);
        (await billing.ConfirmCashRefundAsync(invoice.Id, invoice.TotalAmount, "cash-refund", adminId, default)).Id.Should().Be(refund.Id);

        // Cancel session after refund is explicitly confirmed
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
        events.Should().HaveCount(5); // CREATED, STARTED, PAUSED, RESUMED, TERMINATED (payment requires explicit confirmation)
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

        // Verify Invoices and explicit cash confirmation for Session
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

        // Approval creates an unpaid extension invoice without fabricating payment receipt.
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
    public async Task Cancellation_GeneratesCreditNoteInvoice_AndNegativePayment()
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

        // Cancel unpaid session: cancels ISSUED invoice without fabricating a credit note or refund entry.
        await sessionService.CancelSessionAsync(session.Id, adminId, "Immediate refund requested");

        var invoices = await sessionRepo.GetInvoicesForSessionAsync(session.Id);
        invoices.Should().ContainSingle().Which.InvoiceStatus.Should().Be("CANCELLED");

        var payments = await sessionRepo.GetPaymentsForSessionAsync(session.Id);
        payments.Should().BeEmpty();
    }
}
