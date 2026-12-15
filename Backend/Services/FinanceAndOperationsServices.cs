using System.Data;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed class CashDrawerService(GamingCafeDbContext db)
{
    public Task<CashDrawerShift?> GetOpenShiftAsync(CancellationToken ct = default, Guid? branchId = null)
    {
        var query = db.CashDrawerShifts.AsNoTracking()
            .Include(s => s.OpenedByUser)
            .Include(s => s.Movements)
            .Where(s => s.Status == "OPEN");
        if (branchId.HasValue) query = query.Where(s => s.BranchId == branchId.Value);
        return query.FirstOrDefaultAsync(ct);
    }

    public Task<List<CashDrawerShift>> ListShiftsAsync(int limit = 50, CancellationToken ct = default, Guid? branchId = null)
    {
        var query = db.CashDrawerShifts.AsNoTracking()
            .Include(s => s.OpenedByUser)
            .Include(s => s.ClosedByUser)
            .Include(s => s.Movements)
            .AsQueryable();
        if (branchId.HasValue) query = query.Where(s => s.BranchId == branchId.Value);
        return query.OrderByDescending(s => s.OpenedAtUtc)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(ct);
    }

    public async Task<CashDrawerShift> OpenShiftAsync(decimal openingBalance, string? notes, Guid userId, CancellationToken ct = default, Guid? branchId = null)
    {
        var targetBranchId = branchId ?? BranchDefaults.DefaultBranchId;
        if (openingBalance < 0 || decimal.Round(openingBalance, 2) != openingBalance)
            throw new ArgumentException("Opening balance must be nonnegative and have at most two decimal places.");
        if (await db.CashDrawerShifts.AnyAsync(s => s.Status == "OPEN" && s.BranchId == targetBranchId, ct))
            throw new InvalidOperationException("An open cash drawer shift already exists.");

        var now = DateTime.UtcNow;
        var shift = new CashDrawerShift
        {
            Id = Guid.NewGuid(),
            BranchId = targetBranchId,
            OpenedByUserId = userId,
            OpeningBalance = decimal.Round(openingBalance, 2),
            ExpectedClosingCash = decimal.Round(openingBalance, 2),
            Status = "OPEN",
            Notes = notes?.Trim(),
            OpenedAtUtc = now
        };
        db.CashDrawerShifts.Add(shift);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "CASH_SHIFT_OPENED",
            TargetType = "CashDrawerShift",
            TargetId = shift.Id,
            Details = JsonSerializer.Serialize(new { shift.OpeningBalance, shift.Notes }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return shift;
    }

    public async Task<CashDrawerMovement> RecordMovementAsync(Guid shiftId, string movementType, decimal amount, string reason, Guid userId, CancellationToken ct = default)
    {
        var type = (movementType ?? string.Empty).Trim().ToUpperInvariant();
        if (type is not ("ADDITION" or "WITHDRAWAL" or "PAYMENT"))
            throw new ArgumentException("Movement type must be ADDITION, WITHDRAWAL, or PAYMENT.");
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Movement amount must be positive and have at most two decimal places.");
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reason is required.");

        var shift = await db.CashDrawerShifts.FirstOrDefaultAsync(s => s.Id == shiftId, ct)
            ?? throw new KeyNotFoundException("Cash drawer shift not found.");
        if (shift.Status != "OPEN")
            throw new InvalidOperationException("Cannot record movements on a closed cash drawer shift.");

        var now = DateTime.UtcNow;
        var rounded = decimal.Round(amount, 2);
        var movement = new CashDrawerMovement
        {
            Id = Guid.NewGuid(),
            ShiftId = shift.Id,
            MovementType = type,
            Amount = rounded,
            Reason = reason.Trim(),
            RecordedByUserId = userId,
            OccurredAtUtc = now
        };

        shift.ExpectedClosingCash = type == "WITHDRAWAL"
            ? shift.ExpectedClosingCash - rounded
            : shift.ExpectedClosingCash + rounded;

        db.CashDrawerMovements.Add(movement);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = $"CASH_DRAWER_{type}",
            TargetType = "CashDrawerShift",
            TargetId = shift.Id,
            Details = JsonSerializer.Serialize(new { movement.Id, movement.Amount, movement.Reason, shift.ExpectedClosingCash }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return movement;
    }

    public async Task<CashDrawerShift> CloseShiftAsync(Guid shiftId, decimal actualClosingCash, string? notes, Guid userId, CancellationToken ct = default)
    {
        if (actualClosingCash < 0 || decimal.Round(actualClosingCash, 2) != actualClosingCash)
            throw new ArgumentException("Actual closing cash must be nonnegative and have at most two decimal places.");
        var shift = await db.CashDrawerShifts.Include(s => s.Movements).FirstOrDefaultAsync(s => s.Id == shiftId, ct)
            ?? throw new KeyNotFoundException("Cash drawer shift not found.");
        if (shift.Status != "OPEN")
            throw new InvalidOperationException("Cash drawer shift is already closed.");

        var now = DateTime.UtcNow;
        await using var tx = db.Database.IsNpgsql()
            ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
            : null;

        var cashPaymentsDuringShift = await db.SessionPayments
            .Where(p => p.PaymentMethod == "CASH" && p.PaymentStatus == "PAID"
                && p.PaidAt >= shift.OpenedAtUtc && p.PaidAt <= now
                && (p.Session == null || p.Session.BranchId == shift.BranchId))
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var refundsDuringShift = await db.SessionPayments
            .Where(p => p.PaymentMethod == "CASH" && p.PaymentStatus == "REFUNDED"
                && p.PaidAt >= shift.OpenedAtUtc && p.PaidAt <= now
                && (p.Session == null || p.Session.BranchId == shift.BranchId))
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var posCashDuringShift = await db.PosOrders
            .Where(o => o.BranchId == shift.BranchId && o.PaymentMethod == "CASH" && o.PaymentStatus == "PAID"
                && o.CreatedAtUtc >= shift.OpenedAtUtc && o.CreatedAtUtc <= now)
            .SumAsync(o => (decimal?)o.TotalAmount, ct) ?? 0m;
        var posPriorShiftCancelledCash = await db.PosOrders
            .Where(o => o.BranchId == shift.BranchId && o.PaymentMethod == "CASH" && o.PaymentStatus == "CANCELLED"
                && o.CreatedAtUtc < shift.OpenedAtUtc
                && o.CancelledAtUtc != null && o.CancelledAtUtc >= shift.OpenedAtUtc && o.CancelledAtUtc <= now)
            .SumAsync(o => (decimal?)o.TotalAmount, ct) ?? 0m;

        var additions = shift.Movements.Where(m => m.MovementType is "ADDITION" or "PAYMENT").Sum(m => m.Amount);
        var withdrawals = shift.Movements.Where(m => m.MovementType == "WITHDRAWAL").Sum(m => m.Amount);
        var expected = decimal.Round(shift.OpeningBalance + cashPaymentsDuringShift + refundsDuringShift + posCashDuringShift - posPriorShiftCancelledCash + additions - withdrawals, 2);
        var actual = decimal.Round(actualClosingCash, 2);

        shift.ExpectedClosingCash = expected;
        shift.ActualClosingCash = actual;
        shift.Discrepancy = decimal.Round(actual - expected, 2);
        shift.Status = "CLOSED";
        shift.ClosedByUserId = userId;
        shift.ClosedAtUtc = now;
        if (!string.IsNullOrWhiteSpace(notes)) shift.Notes = notes.Trim();

        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "CASH_SHIFT_CLOSED",
            TargetType = "CashDrawerShift",
            TargetId = shift.Id,
            Details = JsonSerializer.Serialize(new { shift.ExpectedClosingCash, shift.ActualClosingCash, shift.Discrepancy, cashPaymentsDuringShift, refundsDuringShift }),
            OccurredAt = now
        });
        try
        {
            await db.SaveChangesAsync(ct);
            if (tx != null) await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            if (tx != null) await tx.RollbackAsync(ct);
            throw new InvalidOperationException("Cash drawer shift changed concurrently; refresh and verify closing status.", ex);
        }
        return shift;
    }

    public async Task<CashDrawerReconciliationDto> GetReconciliationSummaryAsync(Guid? shiftId = null, DateTime? dateUtc = null, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var targetDate = (dateUtc ?? now).ToUniversalTime().Date;
        var dayStart = DateTime.SpecifyKind(targetDate, DateTimeKind.Utc);
        var dayEnd = dayStart.AddDays(1);

        var shift = shiftId.HasValue
            ? await db.CashDrawerShifts.AsNoTracking()
                .Include(s => s.OpenedByUser)
                .Include(s => s.ClosedByUser)
                .Include(s => s.Movements)
                .FirstOrDefaultAsync(s => s.Id == shiftId.Value, ct)
            : await db.CashDrawerShifts.AsNoTracking()
                .Include(s => s.OpenedByUser)
                .Include(s => s.ClosedByUser)
                .Include(s => s.Movements)
                .FirstOrDefaultAsync(s => s.Status == "OPEN", ct);

        CashDrawerShiftReconciliationDto? activeSummary = null;
        if (shift != null)
        {
            var windowEnd = shift.ClosedAtUtc ?? now;
            var cashReceived = await db.SessionPayments.AsNoTracking()
                .Where(p => p.PaymentMethod == "CASH" && p.PaymentStatus == "PAID" && p.PaidAt >= shift.OpenedAtUtc && p.PaidAt <= windowEnd)
                .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
            var netRefunds = await db.SessionPayments.AsNoTracking()
                .Where(p => p.PaymentMethod == "CASH" && p.PaymentStatus == "REFUNDED" && p.PaidAt >= shift.OpenedAtUtc && p.PaidAt <= windowEnd)
                .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
            var cashRefunded = Math.Abs(netRefunds);
            var additions = shift.Movements.Where(m => m.MovementType is "ADDITION" or "PAYMENT").Sum(m => m.Amount);
            var withdrawals = shift.Movements.Where(m => m.MovementType == "WITHDRAWAL").Sum(m => m.Amount);
            var expectedClosing = decimal.Round(shift.OpeningBalance + cashReceived - cashRefunded + additions - withdrawals, 2);

            activeSummary = new CashDrawerShiftReconciliationDto
            {
                ShiftId = shift.Id,
                Status = shift.Status,
                OpenedAtUtc = shift.OpenedAtUtc,
                ClosedAtUtc = shift.ClosedAtUtc,
                OpenedByUsername = shift.OpenedByUser?.Username,
                ClosedByUsername = shift.ClosedByUser?.Username,
                OpeningBalance = shift.OpeningBalance,
                CashReceived = decimal.Round(cashReceived, 2),
                CashRefunded = decimal.Round(cashRefunded, 2),
                Additions = decimal.Round(additions, 2),
                Withdrawals = decimal.Round(withdrawals, 2),
                ExpectedClosingCash = expectedClosing,
                ActualClosingCash = shift.ActualClosingCash,
                Discrepancy = shift.Discrepancy
            };
        }

        var dayShifts = await db.CashDrawerShifts.AsNoTracking()
            .Include(s => s.Movements)
            .Where(s => s.OpenedAtUtc >= dayStart && s.OpenedAtUtc < dayEnd)
            .ToListAsync(ct);

        var dayCashReceived = await db.SessionPayments.AsNoTracking()
            .Where(p => p.PaymentMethod == "CASH" && p.PaymentStatus == "PAID" && p.PaidAt >= dayStart && p.PaidAt < dayEnd)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        var dayCashRefunded = Math.Abs(await db.SessionPayments.AsNoTracking()
            .Where(p => p.PaymentMethod == "CASH" && p.PaymentStatus == "REFUNDED" && p.PaidAt >= dayStart && p.PaidAt < dayEnd)
            .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m);

        var dayAdditions = dayShifts.SelectMany(s => s.Movements).Where(m => m.MovementType is "ADDITION" or "PAYMENT").Sum(m => m.Amount);
        var dayWithdrawals = dayShifts.SelectMany(s => s.Movements).Where(m => m.MovementType == "WITHDRAWAL").Sum(m => m.Amount);
        var dayOpening = dayShifts.Sum(s => s.OpeningBalance);

        return new CashDrawerReconciliationDto
        {
            DateUtc = dayStart,
            ActiveShift = activeSummary,
            ShiftsCount = dayShifts.Count,
            OpenShiftsCount = dayShifts.Count(s => s.Status == "OPEN"),
            ClosedShiftsCount = dayShifts.Count(s => s.Status == "CLOSED"),
            TotalOpeningCash = decimal.Round(dayOpening, 2),
            TotalCashReceived = decimal.Round(dayCashReceived, 2),
            TotalCashRefunded = decimal.Round(dayCashRefunded, 2),
            TotalAdditions = decimal.Round(dayAdditions, 2),
            TotalWithdrawals = decimal.Round(dayWithdrawals, 2),
            ExpectedNetCash = decimal.Round(dayOpening + dayCashReceived - dayCashRefunded + dayAdditions - dayWithdrawals, 2),
            TotalActualClosingCash = decimal.Round(dayShifts.Where(s => s.ActualClosingCash.HasValue).Sum(s => s.ActualClosingCash!.Value), 2),
            TotalDiscrepancy = decimal.Round(dayShifts.Where(s => s.Discrepancy.HasValue).Sum(s => s.Discrepancy!.Value), 2)
        };
    }
}

public sealed class CashDrawerShiftReconciliationDto
{
    public Guid ShiftId { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime OpenedAtUtc { get; set; }
    public DateTime? ClosedAtUtc { get; set; }
    public string? OpenedByUsername { get; set; }
    public string? ClosedByUsername { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal CashReceived { get; set; }
    public decimal CashRefunded { get; set; }
    public decimal Additions { get; set; }
    public decimal Withdrawals { get; set; }
    public decimal ExpectedClosingCash { get; set; }
    public decimal? ActualClosingCash { get; set; }
    public decimal? Discrepancy { get; set; }
}

public sealed class CashDrawerReconciliationDto
{
    public DateTime DateUtc { get; set; }
    public CashDrawerShiftReconciliationDto? ActiveShift { get; set; }
    public int ShiftsCount { get; set; }
    public int OpenShiftsCount { get; set; }
    public int ClosedShiftsCount { get; set; }
    public decimal TotalOpeningCash { get; set; }
    public decimal TotalCashReceived { get; set; }
    public decimal TotalCashRefunded { get; set; }
    public decimal TotalAdditions { get; set; }
    public decimal TotalWithdrawals { get; set; }
    public decimal ExpectedNetCash { get; set; }
    public decimal TotalActualClosingCash { get; set; }
    public decimal TotalDiscrepancy { get; set; }
}

public sealed class ExpenseService(GamingCafeDbContext db)
{
    public Task<List<ExpenseCategory>> ListCategoriesAsync(CancellationToken ct = default) =>
        db.ExpenseCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);

    public async Task<ExpenseCategory> CreateCategoryAsync(string name, Guid userId, CancellationToken ct = default)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) throw new ArgumentException("Category name is required.");
        if (await db.ExpenseCategories.AnyAsync(c => c.Name.ToLower() == trimmed.ToLower(), ct))
            throw new InvalidOperationException("An expense category with this name already exists.");

        var cat = new ExpenseCategory { Id = Guid.NewGuid(), Name = trimmed, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.ExpenseCategories.Add(cat);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "EXPENSE_CATEGORY_CREATED", TargetType = "ExpenseCategory", TargetId = cat.Id, Details = JsonSerializer.Serialize(new { cat.Name }), OccurredAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return cat;
    }

    public async Task<List<Expense>> ListExpensesAsync(DateTime? fromUtc, DateTime? toUtc, CancellationToken ct = default, Guid? branchId = null)
    {
        var query = db.Expenses.AsNoTracking().Include(e => e.Category).Include(e => e.StaffUser).AsQueryable();
        if (branchId.HasValue) query = query.Where(e => e.BranchId == branchId.Value);
        if (fromUtc.HasValue) query = query.Where(e => e.ExpenseDateUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(e => e.ExpenseDateUtc <= toUtc.Value);
        return await query.OrderByDescending(e => e.ExpenseDateUtc).ThenByDescending(e => e.CreatedAtUtc).Take(200).ToListAsync(ct);
    }

    public async Task<Expense> CreateExpenseAsync(Guid categoryId, decimal amount, string description, DateTime expenseDateUtc, Guid staffUserId, CancellationToken ct = default, Guid? branchId = null)
    {
        if (amount <= 0 || decimal.Round(amount, 2) != amount)
            throw new ArgumentException("Expense amount must be positive and have at most two decimal places.");
        if (string.IsNullOrWhiteSpace(description)) throw new ArgumentException("Description is required.");
        var category = await db.ExpenseCategories.FirstOrDefaultAsync(c => c.Id == categoryId && c.IsActive, ct)
            ?? throw new KeyNotFoundException("Expense category not found or inactive.");

        var now = DateTime.UtcNow;
        var expense = new Expense
        {
            Id = Guid.NewGuid(),
            BranchId = branchId ?? BranchDefaults.DefaultBranchId,
            CategoryId = category.Id,
            Amount = decimal.Round(amount, 2),
            Description = description.Trim(),
            ExpenseDateUtc = expenseDateUtc.Kind == DateTimeKind.Utc ? expenseDateUtc : expenseDateUtc.ToUniversalTime(),
            StaffUserId = staffUserId,
            Status = "RECORDED",
            CreatedAtUtc = now
        };
        db.Expenses.Add(expense);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = staffUserId,
            Action = "EXPENSE_RECORDED",
            TargetType = "Expense",
            TargetId = expense.Id,
            Details = JsonSerializer.Serialize(new { expense.Amount, category = category.Name, expense.Description }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return expense;
    }

    public async Task<Expense> ReverseExpenseAsync(Guid expenseId, string reason, Guid userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Reversal reason is required.");
        var expense = await db.Expenses.FirstOrDefaultAsync(e => e.Id == expenseId, ct)
            ?? throw new KeyNotFoundException("Expense not found.");
        if (expense.Status == "REVERSED")
            throw new InvalidOperationException("Expense has already been reversed.");

        var now = DateTime.UtcNow;
        expense.Status = "REVERSED";
        expense.ReversedByUserId = userId;
        expense.ReversalReason = reason.Trim();
        expense.ReversedAtUtc = now;

        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "EXPENSE_REVERSED",
            TargetType = "Expense",
            TargetId = expense.Id,
            Details = JsonSerializer.Serialize(new { expense.Amount, expense.ReversalReason }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return expense;
    }
}

public sealed class OfferService(GamingCafeDbContext db)
{
    public Task<List<Offer>> ListOffersAsync(CancellationToken ct = default) =>
        db.Offers.AsNoTracking().OrderByDescending(o => o.CreatedAtUtc).ToListAsync(ct);

    public async Task<Offer> CreateOfferAsync(string name, string code, string discountType, decimal discountValue, DateTime validFromUtc, DateTime validToUtc, Guid userId, CancellationToken ct = default)
    {
        var type = (discountType ?? string.Empty).Trim().ToUpperInvariant();
        if (type is not ("PERCENTAGE" or "FIXED")) throw new ArgumentException("Discount type must be PERCENTAGE or FIXED.");
        if (discountValue <= 0 || (type == "PERCENTAGE" && discountValue > 100))
            throw new ArgumentException("Discount value is out of valid range.");
        if (validToUtc < validFromUtc) throw new ArgumentException("ValidToUtc must be on or after ValidFromUtc.");
        var cleanCode = (code ?? string.Empty).Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(cleanCode))
            throw new ArgumentException("Offer name and code are required.");
        if (await db.Offers.AnyAsync(o => o.Code == cleanCode, ct))
            throw new InvalidOperationException("An offer with this code already exists.");

        var now = DateTime.UtcNow;
        var offer = new Offer
        {
            Id = Guid.NewGuid(),
            Name = name.Trim(),
            Code = cleanCode,
            DiscountType = type,
            DiscountValue = decimal.Round(discountValue, 2),
            ValidFromUtc = validFromUtc.ToUniversalTime(),
            ValidToUtc = validToUtc.ToUniversalTime(),
            IsActive = true,
            CreatedByUserId = userId,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.Offers.Add(offer);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "OFFER_CREATED", TargetType = "Offer", TargetId = offer.Id, Details = JsonSerializer.Serialize(new { offer.Code, offer.DiscountType, offer.DiscountValue }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return offer;
    }

    public async Task<Offer> SetOfferActiveAsync(Guid offerId, bool isActive, Guid userId, CancellationToken ct = default)
    {
        var offer = await db.Offers.FirstOrDefaultAsync(o => o.Id == offerId, ct)
            ?? throw new KeyNotFoundException("Offer not found.");
        offer.IsActive = isActive;
        offer.UpdatedAtUtc = DateTime.UtcNow;
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = isActive ? "OFFER_ENABLED" : "OFFER_DISABLED", TargetType = "Offer", TargetId = offer.Id, OccurredAt = offer.UpdatedAtUtc });
        await db.SaveChangesAsync(ct);
        return offer;
    }

    public async Task<OfferApplication> ApplyOfferToInvoiceAsync(Guid invoiceId, string code, Guid userId, CancellationToken ct = default)
    {
        var cleanCode = (code ?? string.Empty).Trim().ToUpperInvariant();
        var now = DateTime.UtcNow;
        var offer = await db.Offers.FirstOrDefaultAsync(o => o.Code == cleanCode, ct)
            ?? throw new KeyNotFoundException("Offer code not found.");
        if (!offer.IsActive || now < offer.ValidFromUtc || now > offer.ValidToUtc)
            throw new InvalidOperationException("Offer is not active or outside its validity window.");

        var invoice = await db.SessionInvoices.Include(i => i.Payments).FirstOrDefaultAsync(i => i.Id == invoiceId, ct)
            ?? throw new KeyNotFoundException("Invoice not found.");
        if (invoice.InvoiceStatus != "ISSUED" || invoice.Payments.Any(p => p.PaymentStatus == "PAID"))
            throw new InvalidOperationException("Offers can only be applied to unpaid ISSUED invoices.");
        if (await db.SessionFinalInvoiceLines.AnyAsync(l => l.SourceInvoiceId == invoiceId, ct))
            throw new InvalidOperationException("Offers cannot be applied to an invoice that is part of a finalized session invoice.");
        if (await db.OfferApplications.AnyAsync(a => a.InvoiceId == invoiceId, ct))
            throw new InvalidOperationException("An offer has already been applied to this invoice.");

        decimal rawDiscount = offer.DiscountType == "PERCENTAGE"
            ? decimal.Round(invoice.TotalAmount * (offer.DiscountValue / 100m), 2)
            : decimal.Round(offer.DiscountValue, 2);
        decimal appliedDiscount = Math.Min(invoice.TotalAmount, Math.Max(0m, rawDiscount));

        invoice.DiscountAmount = decimal.Round(invoice.DiscountAmount + appliedDiscount, 2);
        invoice.TotalAmount = decimal.Round(Math.Max(0m, invoice.TotalAmount - appliedDiscount), 2);
        invoice.UpdatedAtUtc = now;

        var application = new OfferApplication
        {
            Id = Guid.NewGuid(),
            OfferId = offer.Id,
            InvoiceId = invoice.Id,
            DiscountAmount = appliedDiscount,
            AppliedByUserId = userId,
            AppliedAtUtc = now
        };
        db.OfferApplications.Add(application);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "OFFER_APPLIED",
            TargetType = "SessionInvoice",
            TargetId = invoice.Id,
            Details = JsonSerializer.Serialize(new { offer.Code, appliedDiscount, newTotal = invoice.TotalAmount }),
            OccurredAt = now
        });
        await db.SaveChangesAsync(ct);
        return application;
    }
}

public sealed class PosService(GamingCafeDbContext db)
{
    public Task<List<PosCategory>> ListCategoriesAsync(CancellationToken ct = default) =>
        db.PosCategories.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);

    public async Task<PosCategory> CreateCategoryAsync(string name, Guid userId, CancellationToken ct = default)
    {
        var trimmed = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed)) throw new ArgumentException("Category name is required.");
        if (await db.PosCategories.AnyAsync(c => c.Name.ToLower() == trimmed.ToLower(), ct))
            throw new InvalidOperationException("Product category already exists.");
        var cat = new PosCategory { Id = Guid.NewGuid(), Name = trimmed, IsActive = true, CreatedAtUtc = DateTime.UtcNow };
        db.PosCategories.Add(cat);
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "POS_CATEGORY_CREATED", TargetType = "PosCategory", TargetId = cat.Id, Details = JsonSerializer.Serialize(new { cat.Name }), OccurredAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
        return cat;
    }

    public Task<List<PosProduct>> ListProductsAsync(CancellationToken ct = default, Guid? branchId = null)
    {
        var query = db.PosProducts.AsNoTracking().Include(p => p.Category).AsQueryable();
        if (branchId.HasValue) query = query.Where(p => p.BranchId == branchId.Value);
        return query.OrderBy(p => p.Name).ToListAsync(ct);
    }

    public async Task<PosProduct> CreateProductAsync(Guid categoryId, string name, decimal sellingPrice, int stockQuantity, bool isAvailable, Guid userId, CancellationToken ct = default, Guid? branchId = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Product name is required.");
        if (sellingPrice < 0) throw new ArgumentException("Selling price cannot be negative.");
        if (stockQuantity < 0) throw new ArgumentException("Stock quantity cannot be negative.");
        if (!await db.PosCategories.AnyAsync(c => c.Id == categoryId, ct))
            throw new KeyNotFoundException("Product category not found.");

        var now = DateTime.UtcNow;
        var product = new PosProduct
        {
            Id = Guid.NewGuid(),
            BranchId = branchId ?? BranchDefaults.DefaultBranchId,
            CategoryId = categoryId,
            Name = name.Trim(),
            SellingPrice = decimal.Round(sellingPrice, 2),
            StockQuantity = stockQuantity,
            IsAvailable = isAvailable,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        db.PosProducts.Add(product);
        if (stockQuantity > 0)
        {
            db.PosStockMovements.Add(new PosStockMovement
            {
                Id = Guid.NewGuid(),
                ProductId = product.Id,
                MovementType = "RESTOCK",
                QuantityDelta = stockQuantity,
                Reason = "Initial stock",
                RecordedByUserId = userId,
                OccurredAtUtc = now
            });
        }
        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "POS_PRODUCT_CREATED", TargetType = "PosProduct", TargetId = product.Id, Details = JsonSerializer.Serialize(new { product.Name, product.SellingPrice, product.StockQuantity }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return product;
    }

    public async Task<PosProduct> UpdateProductAsync(Guid productId, string name, decimal sellingPrice, bool isAvailable, int? restockDelta, string? reason, Guid userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Product name is required.");
        if (sellingPrice < 0) throw new ArgumentException("Selling price cannot be negative.");

        var product = await db.PosProducts.FirstOrDefaultAsync(p => p.Id == productId, ct)
            ?? throw new KeyNotFoundException("Product not found.");
        var now = DateTime.UtcNow;
        product.Name = name.Trim();
        product.SellingPrice = decimal.Round(sellingPrice, 2);
        product.IsAvailable = isAvailable;
        product.UpdatedAtUtc = now;

        if (restockDelta.HasValue && restockDelta.Value != 0)
        {
            int nextQty = product.StockQuantity + restockDelta.Value;
            if (nextQty < 0) throw new InvalidOperationException("Inventory quantity cannot become negative.");
            product.StockQuantity = nextQty;
            db.PosStockMovements.Add(new PosStockMovement
            {
                Id = Guid.NewGuid(),
                ProductId = product.Id,
                MovementType = restockDelta.Value > 0 ? "RESTOCK" : "ADJUSTMENT",
                QuantityDelta = restockDelta.Value,
                Reason = string.IsNullOrWhiteSpace(reason) ? "Manual stock adjustment" : reason.Trim(),
                RecordedByUserId = userId,
                OccurredAtUtc = now
            });
        }

        db.AuditLogs.Add(new AuditLog { UserId = userId, Action = "POS_PRODUCT_UPDATED", TargetType = "PosProduct", TargetId = product.Id, OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return product;
    }

    public Task<List<PosOrder>> ListOrdersAsync(int limit = 50, CancellationToken ct = default, Guid? branchId = null)
    {
        var query = db.PosOrders.AsNoTracking().Include(o => o.Items).Include(o => o.Customer).AsQueryable();
        if (branchId.HasValue) query = query.Where(o => o.BranchId == branchId.Value);
        return query.OrderByDescending(o => o.CreatedAtUtc).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);
    }

    public Task<List<PosStockMovement>> ListStockMovementsAsync(Guid? productId, CancellationToken ct = default, Guid? branchId = null)
    {
        var query = db.PosStockMovements.AsNoTracking().Include(m => m.Product).AsQueryable();
        if (productId.HasValue) query = query.Where(m => m.ProductId == productId.Value);
        if (branchId.HasValue) query = query.Where(m => m.Product != null && m.Product.BranchId == branchId.Value);
        return query.OrderByDescending(m => m.OccurredAtUtc).Take(100).ToListAsync(ct);
    }

    public async Task<PosOrder> CreateOrderAsync(List<(Guid ProductId, int Quantity)> items, string paymentMethod, Guid? customerId, Guid? sessionId, Guid userId, CancellationToken ct = default, Guid? branchId = null)
    {
        if (items == null || items.Count == 0) throw new ArgumentException("At least one order item is required.");
        if (string.IsNullOrWhiteSpace(paymentMethod)) throw new ArgumentException("Payment method is required.");
        var normalizedPaymentMethod = paymentMethod.Trim().ToUpperInvariant();
        if (normalizedPaymentMethod == "WALLET")
            throw new InvalidOperationException("Wallet payments are not available in the current release.");

        var useTx = db.Database.IsRelational();
        await using var tx = useTx ? await db.Database.BeginTransactionAsync(ct) : null;

        var targetBranchId = branchId ?? BranchDefaults.DefaultBranchId;
        var now = DateTime.UtcNow;
        var order = new PosOrder
        {
            Id = Guid.NewGuid(),
            BranchId = targetBranchId,
            OrderNumber = $"POS-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            CustomerId = customerId,
            SessionId = sessionId,
            PaymentMethod = normalizedPaymentMethod,
            PaymentStatus = "PAID",
            CreatedByUserId = userId,
            CreatedAtUtc = now
        };

        decimal total = 0m;
        var stagedLines = new List<(PosProduct Product, int Quantity, decimal LineTotal)>();
        var pendingDemand = new Dictionary<Guid, int>();

        foreach (var (productId, quantity) in items)
        {
            if (quantity <= 0) throw new ArgumentException("Item quantity must be positive.");
            var product = await db.PosProducts.FirstOrDefaultAsync(p => p.Id == productId, ct)
                ?? throw new KeyNotFoundException($"Product {productId} not found.");
            if (branchId.HasValue && product.BranchId != targetBranchId)
                throw new BranchAccessException("Product belongs to a different branch.");
            if (!product.IsAvailable)
                throw new InvalidOperationException($"Product '{product.Name}' is currently unavailable.");

            int requestedTotal = pendingDemand.GetValueOrDefault(product.Id) + quantity;
            if (product.StockQuantity < requestedTotal)
                throw new InvalidOperationException($"Insufficient stock for '{product.Name}' (available: {product.StockQuantity}).");
            pendingDemand[product.Id] = requestedTotal;

            decimal lineTotal = decimal.Round(product.SellingPrice * quantity, 2);
            total += lineTotal;
            stagedLines.Add((product, quantity, lineTotal));
        }

        order.TotalAmount = decimal.Round(total, 2);
        foreach (var (product, quantity, lineTotal) in stagedLines)
        {
            product.StockQuantity -= quantity;
            product.UpdatedAtUtc = now;

            order.Items.Add(new PosOrderItem
            {
                Id = Guid.NewGuid(),
                OrderId = order.Id,
                ProductId = product.Id,
                ProductNameSnapshot = product.Name,
                UnitPriceSnapshot = product.SellingPrice,
                Quantity = quantity,
                LineTotal = lineTotal
            });

            db.PosStockMovements.Add(new PosStockMovement
            {
                Id = Guid.NewGuid(),
                ProductId = product.Id,
                MovementType = "SALE",
                QuantityDelta = -quantity,
                ReferenceId = order.Id,
                Reason = $"Order {order.OrderNumber}",
                RecordedByUserId = userId,
                OccurredAtUtc = now
            });
        }

        db.PosOrders.Add(order);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "POS_ORDER_CREATED",
            TargetType = "PosOrder",
            TargetId = order.Id,
            Details = JsonSerializer.Serialize(new { order.OrderNumber, order.TotalAmount, order.PaymentMethod }),
            OccurredAt = now
        });

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { throw new InvalidOperationException("Stock changed while the order was being saved. Please try again."); }
        if (tx != null) await tx.CommitAsync(ct);
        return order;
    }

    public async Task<PosOrder> CancelOrderAsync(Guid orderId, string reason, Guid userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Cancellation reason is required.");
        var useTx = db.Database.IsRelational();
        await using var tx = useTx ? await db.Database.BeginTransactionAsync(ct) : null;

        var order = await db.PosOrders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == orderId, ct)
            ?? throw new KeyNotFoundException("POS order not found.");
        if (order.PaymentStatus == "CANCELLED")
            throw new InvalidOperationException("POS order is already cancelled.");
        // Gaming-PC food orders were paid from the wallet: only the kitchen cancel returns that money.
        if (order.PaymentMethod == "WALLET")
            throw new InvalidOperationException("Cancel this gaming-PC food order from the Kitchen screen so the wallet is refunded.");

        var now = DateTime.UtcNow;
        foreach (var item in order.Items)
        {
            var product = await db.PosProducts.FirstOrDefaultAsync(p => p.Id == item.ProductId, ct);
            if (product != null)
            {
                product.StockQuantity += item.Quantity;
                product.UpdatedAtUtc = now;
            }
            db.PosStockMovements.Add(new PosStockMovement
            {
                Id = Guid.NewGuid(),
                ProductId = item.ProductId,
                MovementType = "REVERSAL",
                QuantityDelta = item.Quantity,
                ReferenceId = order.Id,
                Reason = $"Cancelled {order.OrderNumber}: {reason.Trim()}",
                RecordedByUserId = userId,
                OccurredAtUtc = now
            });
        }

        order.PaymentStatus = "CANCELLED";
        order.CancelledByUserId = userId;
        order.CancellationReason = reason.Trim();
        order.CancelledAtUtc = now;

        db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "POS_ORDER_CANCELLED",
            TargetType = "PosOrder",
            TargetId = order.Id,
            Details = JsonSerializer.Serialize(new { order.OrderNumber, order.CancellationReason }),
            OccurredAt = now
        });

        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return order;
    }
}
