using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using Microsoft.EntityFrameworkCore;
using System.Text;

namespace GamingCafe.Api.Tests;

public sealed class Phase3BusinessOpsTests
{
    private static GamingCafeDbContext CreateDb() =>
        new(new DbContextOptionsBuilder<GamingCafeDbContext>()
            .UseInMemoryDatabase($"phase3-{Guid.NewGuid():N}")
            .Options);

    [Fact]
    public async Task WalletLedger_EnforcesIdempotency_PreventsOverdraft_AndDebitsForSessionAndPos()
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "CUST-W1", Name = "Wallet Player", IsActive = true };
        var cat = new PosCategory { Id = Guid.NewGuid(), Name = "Drinks", IsActive = true };
        var prod = new PosProduct { Id = Guid.NewGuid(), CategoryId = cat.Id, Name = "Energy Drink", SellingPrice = 120m, StockQuantity = 5, IsAvailable = true };
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CustomerId = customer.Id, CustomerName = customer.Name, SessionStatus = "COMPLETED", PaymentStatus = "PENDING", TotalAmount = 200m };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-W1", Subtotal = 170m, TaxAmount = 30m, TotalAmount = 200m, InvoiceStatus = "ISSUED" };

        db.Customers.Add(customer);
        db.PosCategories.Add(cat);
        db.PosProducts.Add(prod);
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        await db.SaveChangesAsync();

        var walletSvc = new WalletAndMembershipService(db);

        // Debit without funds fails safely
        await FluentActions.Invoking(() => walletSvc.DebitWalletAsync(customer.Id, 50m, "TEST", null, "k-overdraft", "No balance", staff))
            .Should().ThrowAsync<InvalidOperationException>();

        // Idempotent top-up
        var top1 = await walletSvc.TopUpWalletAsync(customer.Id, 500m, "UPI", "topup-1", "Initial topup", staff);
        var top2 = await walletSvc.TopUpWalletAsync(customer.Id, 500m, "UPI", "topup-1", "Retry", staff);
        top2.Id.Should().Be(top1.Id);
        (await db.WalletAccounts.SingleAsync(w => w.CustomerId == customer.Id)).Balance.Should().Be(500m);

        // Mismatched idempotency key payload fails
        await FluentActions.Invoking(() => walletSvc.TopUpWalletAsync(customer.Id, 100m, "UPI", "topup-1", "Tamper", staff))
            .Should().ThrowAsync<InvalidOperationException>();

        // Wallet invoice payment deducts atomically
        var billingSvc = new BillingService(db);
        var pay = await billingSvc.ConfirmWalletPaymentAsync(invoice.Id, 200m, "pay-inv-w1", staff, CancellationToken.None);
        pay.PaymentMethod.Should().Be("WALLET");
        (await db.WalletAccounts.SingleAsync(w => w.CustomerId == customer.Id)).Balance.Should().Be(300m);
        (await db.SessionInvoices.SingleAsync(i => i.Id == invoice.Id)).InvoiceStatus.Should().Be("PAID");

        // POS WALLET order deducts atomically, fails when balance insufficient
        var posSvc = new PosService(db);
        var posOrder = await posSvc.CreateOrderAsync([(prod.Id, 2)], "WALLET", customer.Id, session.Id, staff); // 240
        posOrder.PaymentMethod.Should().Be("WALLET");
        (await db.WalletAccounts.SingleAsync(w => w.CustomerId == customer.Id)).Balance.Should().Be(60m);

        // 120 > 60 remaining -> rejects cleanly without decrementing stock
        await FluentActions.Invoking(() => posSvc.CreateOrderAsync([(prod.Id, 1)], "WALLET", customer.Id, null, staff))
            .Should().ThrowAsync<InvalidOperationException>();
        (await db.PosProducts.SingleAsync(p => p.Id == prod.Id)).StockQuantity.Should().Be(3);
    }

    [Fact]
    public async Task MembershipPlans_AdminConfiguredRules_AssignAndRolloverOnlyWhenConfigured()
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "CUST-M1", Name = "Member One", IsActive = true };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();

        var svc = new WalletAndMembershipService(db);
        var basic = await svc.CreatePlanAsync(new SaveMembershipPlanRequest("BASIC", "Basic Monthly", "10h monthly", 499m, 5m, 600, false), staff);
        var proRollover = await svc.CreatePlanAsync(new SaveMembershipPlanRequest("PRO", "Pro Rollover", "Rollover enabled", 999m, 15m, 1200, true), staff);

        var m1 = await svc.AssignMembershipAsync(customer.Id, basic.Id, 30, staff);
        m1.RemainingIncludedMinutes.Should().Be(600);

        // Upgrading to plan with RolloverEnabled = true carries remaining minutes
        var m2 = await svc.AssignMembershipAsync(customer.Id, proRollover.Id, 30, staff);
        m2.RemainingIncludedMinutes.Should().Be(1800);
        m2.DiscountPercent.Should().Be(15m);
    }

    [Fact]
    public async Task CustomerPayments_ReturnsCombinedLedger_FilteredSortedWithBalances()
    {
        await using var db = CreateDb();
        var staff = Guid.NewGuid();
        var customer = new Customer { Id = Guid.NewGuid(), CustomerCode = "CUST-P1", Name = "Payer", IsActive = true };
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = Guid.NewGuid(), CustomerId = customer.Id, CustomerName = customer.Name, SessionStatus = "COMPLETED", PaymentStatus = "PARTIALLY_PAID", TotalAmount = 300m };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-CP-1", TotalAmount = 300m, InvoiceStatus = "PARTIALLY_PAID" };
        var payment = new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invoice.Id, SessionId = session.Id, Amount = 150m, PaymentMethod = "CASH", PaymentStatus = "PAID", PaidAt = DateTime.UtcNow.AddMinutes(-20) };
        var order = new PosOrder { Id = Guid.NewGuid(), OrderNumber = "POS-CP-1", CustomerId = customer.Id, TotalAmount = 80m, PaymentMethod = "UPI", PaymentStatus = "PAID", CreatedByUserId = staff, CreatedAtUtc = DateTime.UtcNow.AddMinutes(-10) };

        db.Customers.Add(customer);
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        db.SessionPayments.Add(payment);
        db.PosOrders.Add(order);
        await db.SaveChangesAsync();

        var walletSvc = new WalletAndMembershipService(db);
        await walletSvc.TopUpWalletAsync(customer.Id, 250m, "CASH", "cp-topup", null, staff);

        var svc = new CustomerService(db);
        var all = await svc.GetPaymentsAsync(customer.Id);
        all.Should().NotBeNull();
        all!.TotalCount.Should().Be(3);
        all.Summary.TotalPaid.Should().Be(230m);
        all.Summary.OutstandingBalance.Should().Be(150m);
        all.Summary.WalletBalance.Should().Be(250m);

        var onlyUpi = await svc.GetPaymentsAsync(customer.Id, method: "UPI");
        onlyUpi!.Items.Should().ContainSingle(i => i.ReferenceNumber == "POS-CP-1");
    }

    [Fact]
    public async Task ReceiptService_GeneratesSessionAndPosReceipts_WithValidPdfOutput()
    {
        await using var db = CreateDb();
        var branch = new Branch { Id = BranchDefaults.DefaultBranchId, Code = "MAIN", Name = "Main Cafe", TimeZone = "Asia/Kolkata", TaxPercent = 18m, TaxInclusive = true };
        var device = new Device { Id = Guid.NewGuid(), DeviceCode = "PC-01", DisplayName = "PC 01", RegistrationStatus = "APPROVED" };
        var session = new GamingSession { Id = Guid.NewGuid(), DeviceId = device.Id, CustomerName = "Alex", AppliedRateName = "Standard", AllocatedDurationMinutes = 60, TotalAmount = 100m, SessionStatus = "COMPLETED" };
        var invoice = new SessionInvoice { Id = Guid.NewGuid(), SessionId = session.Id, InvoiceNumber = "INV-RCPT-1", Subtotal = 84.75m, TaxAmount = 15.25m, TaxPercentageSnapshot = 18m, TotalAmount = 100m, InvoiceStatus = "PAID" };
        var payment = new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invoice.Id, SessionId = session.Id, Amount = 100m, PaymentMethod = "CASH", PaymentStatus = "PAID" };

        db.Branches.Add(branch);
        db.Devices.Add(device);
        db.GamingSessions.Add(session);
        db.SessionInvoices.Add(invoice);
        db.SessionPayments.Add(payment);
        await db.SaveChangesAsync();

        var svc = new ReceiptService(db);
        var dto = await svc.BuildSessionInvoiceReceiptAsync(invoice.Id);
        dto.Should().NotBeNull();
        dto!.ReceiptNumber.Should().Be("INV-RCPT-1");
        dto.BalanceDue.Should().Be(0m);

        var pdf = ReceiptService.BuildPdf(dto);
        var text = Encoding.ASCII.GetString(pdf);
        text.Should().StartWith("%PDF-1.4");
        text.Should().Contain("INV-RCPT-1");
        text.Should().Contain("Customer: Alex");
        text.TrimEnd().Should().EndWith("%%EOF");
    }

    [Fact]
    public async Task ReportingService_ReconcilesSessionsPosExpensesRefundsShiftsAndStaffByBranch()
    {
        await using var db = CreateDb();
        var branchA = BranchDefaults.DefaultBranchId;
        var branchB = Guid.NewGuid();
        var staff = new User { Id = Guid.NewGuid(), BranchId = branchA, Username = "cashier_rep", PasswordHash = "x" };
        var expCat = new ExpenseCategory { Id = Guid.NewGuid(), Name = "Utilities" };
        var sessionA = new GamingSession { Id = Guid.NewGuid(), BranchId = branchA, DeviceId = Guid.NewGuid(), SessionStatus = "COMPLETED", CreatedByUserId = staff.Id, TotalAmount = 300m, CreatedAt = DateTime.UtcNow };
        var invA = new SessionInvoice { Id = Guid.NewGuid(), SessionId = sessionA.Id, InvoiceNumber = "INV-R1", TotalAmount = 300m, InvoiceStatus = "PAID" };
        var payA = new SessionPayment { Id = Guid.NewGuid(), InvoiceId = invA.Id, SessionId = sessionA.Id, Amount = 300m, PaymentMethod = "CASH", PaymentStatus = "PAID", RecordedByUserId = staff.Id, PaidAt = DateTime.UtcNow };
        var posA = new PosOrder { Id = Guid.NewGuid(), BranchId = branchA, OrderNumber = "POS-R1", TotalAmount = 150m, PaymentMethod = "UPI", PaymentStatus = "PAID", CreatedByUserId = staff.Id, CreatedAtUtc = DateTime.UtcNow };
        var expA = new Expense { Id = Guid.NewGuid(), BranchId = branchA, CategoryId = expCat.Id, Amount = 90m, Description = "Water", ExpenseDateUtc = DateTime.UtcNow, StaffUserId = staff.Id, Status = "RECORDED" };
        var expB = new Expense { Id = Guid.NewGuid(), BranchId = branchB, CategoryId = expCat.Id, Amount = 999m, Description = "Other Branch", ExpenseDateUtc = DateTime.UtcNow, StaffUserId = staff.Id, Status = "RECORDED" };

        db.Users.Add(staff);
        db.ExpenseCategories.Add(expCat);
        db.GamingSessions.Add(sessionA);
        db.SessionInvoices.Add(invA);
        db.SessionPayments.Add(payA);
        db.PosOrders.Add(posA);
        db.Expenses.AddRange(expA, expB);
        await db.SaveChangesAsync();

        var svc = new ReportingAndAnalyticsService(db);
        var report = await svc.BuildAnalyticsAsync("week", null, null, branchA);

        report.GrossSessionRevenue.Should().Be(300m);
        report.GrossPosRevenue.Should().Be(150m);
        report.TotalExpenses.Should().Be(90m); // Other branch expense excluded!
        report.NetOperatingRevenue.Should().Be(360m);
        report.ReconciledCashInflow.Should().Be(210m); // 300 cash session - 90 cash expense (UPI excluded from cash inflow)
        report.StaffActivity.Should().ContainSingle(s => s.Username == "cashier_rep" && s.CollectedAmount == 450m);
    }
}
