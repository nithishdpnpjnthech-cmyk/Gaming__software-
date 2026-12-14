using GamingCafe.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed record FinanceMethodTotalDto(string Method, decimal SessionAmount, decimal PosAmount, decimal WalletTopUpAmount, decimal TotalAmount);

public sealed record ExpenseCategorySummaryDto(string Category, decimal Amount, int Count);

public sealed record ShiftReportSummaryDto(
    Guid ShiftId,
    string Status,
    string OpenedBy,
    DateTime OpenedAtUtc,
    DateTime? ClosedAtUtc,
    decimal OpeningBalance,
    decimal ExpectedClosingCash,
    decimal? ActualClosingCash,
    decimal? Discrepancy);

public sealed record DailyFinancePointDto(
    string Date,
    decimal SessionRevenue,
    decimal PosRevenue,
    decimal WalletTopUps,
    decimal Expenses,
    decimal Refunds,
    decimal NetCashFlow,
    int SessionsCount);

public sealed record CustomerAnalyticsDto(
    int TotalCustomers,
    int ActiveCustomers,
    int RepeatCustomersInPeriod,
    int ActiveMemberships,
    decimal TotalWalletLiability,
    List<CustomerSpendSummaryDto> TopCustomers,
    List<MembershipDistributionDto> MembershipTiers);

public sealed record CustomerSpendSummaryDto(Guid CustomerId, string Name, int SessionCount, decimal TotalSpend, decimal WalletBalance, string? TierName);

public sealed record MembershipDistributionDto(string PlanName, int ActiveCount, decimal MonthlyPrice);

public sealed record StaffActivityItemDto(Guid UserId, string Username, int SessionsStarted, int PaymentsRecorded, int PosOrdersCreated, int AuditEventsCount, decimal CollectedAmount);

public sealed record UnifiedAnalyticsReportDto(
    string Range,
    Guid? BranchId,
    DateTime FromUtc,
    DateTime ToUtc,
    decimal GrossSessionRevenue,
    decimal GrossPosRevenue,
    decimal WalletTopUpRevenue,
    decimal TotalRefundsAndCancellations,
    decimal TotalExpenses,
    decimal NetOperatingRevenue,
    decimal ReconciledCashInflow,
    int TotalSessions,
    int CompletedSessions,
    List<FinanceMethodTotalDto> PaymentMethods,
    List<ExpenseCategorySummaryDto> ExpensesByCategory,
    List<ShiftReportSummaryDto> CashDrawerShifts,
    List<DailyFinancePointDto> Series,
    CustomerAnalyticsDto CustomerAnalytics,
    List<StaffActivityItemDto> StaffActivity);

public sealed class ReportingAndAnalyticsService(GamingCafeDbContext db)
{
    public async Task<UnifiedAnalyticsReportDto> BuildAnalyticsAsync(
        string range,
        DateTime? fromUtc,
        DateTime? toUtc,
        Guid? branchId,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var days = (range ?? "week").ToLowerInvariant() switch
        {
            "day" => 1,
            "month" => 30,
            _ => 7
        };
        var start = fromUtc?.ToUniversalTime().Date ?? now.Date.AddDays(-(days - 1));
        var end = toUtc?.ToUniversalTime().Date.AddDays(1).AddTicks(-1) ?? now;
        if (end < start) (start, end) = (end.Date, start.Date.AddDays(1).AddTicks(-1));

        var sessionPayments = await db.SessionPayments.AsNoTracking()
            .Include(p => p.Session)
            .Where(p => p.PaidAt >= start && p.PaidAt <= end
                && (p.PaymentStatus == "PAID" || p.PaymentStatus == "REFUNDED")
                // A legacy discount row (negative PAID adjustment) lowers what an invoice owes; it is not money taken.
                && !(p.PaymentType == "ADJUSTMENT" && p.Amount < 0 && p.PaymentStatus == "PAID")
                && (!branchId.HasValue || (p.Session != null && p.Session.BranchId == branchId.Value)))
            .ToListAsync(ct);

        var posOrders = await db.PosOrders.AsNoTracking()
            .Where(o => (!branchId.HasValue || o.BranchId == branchId.Value)
                && ((o.CreatedAtUtc >= start && o.CreatedAtUtc <= end)
                    || (o.CancelledAtUtc != null && o.CancelledAtUtc >= start && o.CancelledAtUtc <= end)))
            .ToListAsync(ct);

        var expenses = await db.Expenses.AsNoTracking()
            .Include(e => e.Category)
            .Where(e => e.Status == "RECORDED"
                && e.ExpenseDateUtc >= start && e.ExpenseDateUtc <= end
                && (!branchId.HasValue || e.BranchId == branchId.Value))
            .ToListAsync(ct);

        var sessions = await db.GamingSessions.AsNoTracking()
            .Where(s => s.CreatedAt >= start && s.CreatedAt <= end
                && (!branchId.HasValue || s.BranchId == branchId.Value))
            .ToListAsync(ct);

        var shifts = await db.CashDrawerShifts.AsNoTracking()
            .Include(s => s.OpenedByUser)
            .Where(s => (!branchId.HasValue || s.BranchId == branchId.Value)
                && s.OpenedAtUtc <= end && (s.ClosedAtUtc == null || s.ClosedAtUtc >= start))
            .OrderByDescending(s => s.OpenedAtUtc)
            .Take(30)
            .ToListAsync(ct);

        decimal grossSessionRevenue = sessionPayments.Where(p => p.PaymentStatus == "PAID").Sum(p => p.Amount);
        decimal sessionRefunds = sessionPayments.Where(p => p.PaymentStatus == "REFUNDED").Sum(p => Math.Abs(p.Amount));

        decimal grossPosRevenue = posOrders.Where(o => o.PaymentStatus == "PAID" && o.CreatedAtUtc >= start && o.CreatedAtUtc <= end).Sum(o => o.TotalAmount);
        decimal posCancelled = posOrders.Where(o => o.PaymentStatus == "CANCELLED" && o.CancelledAtUtc >= start && o.CancelledAtUtc <= end).Sum(o => o.TotalAmount);

        const decimal walletTopUpTotal = 0m;
        decimal expenseTotal = expenses.Sum(e => e.Amount);
        decimal totalRefunds = decimal.Round(sessionRefunds + posCancelled, 2);

        // Net cash collected reconciles CASH sessions + CASH POS + CASH wallet top-ups minus cash refunds & expenses
        decimal cashSessionNet = sessionPayments.Where(p => p.PaymentMethod == "CASH").Sum(p => p.Amount);
        decimal cashPosIn = posOrders.Where(o => o.PaymentMethod == "CASH" && o.PaymentStatus == "PAID" && o.CreatedAtUtc >= start && o.CreatedAtUtc <= end).Sum(o => o.TotalAmount);
        decimal cashPosPriorCancelled = posOrders.Where(o => o.PaymentMethod == "CASH" && o.PaymentStatus == "CANCELLED" && o.CreatedAtUtc < start && o.CancelledAtUtc >= start && o.CancelledAtUtc <= end).Sum(o => o.TotalAmount);
        const decimal cashWalletIn = 0m;
        decimal reconciledCash = decimal.Round(cashSessionNet + cashPosIn - cashPosPriorCancelled + cashWalletIn - expenseTotal, 2);

        decimal netOperating = decimal.Round(grossSessionRevenue + grossPosRevenue - totalRefunds - expenseTotal, 2);

        var methods = new[] { "CASH", "UPI", "CARD", "WALLET" }.Select(method =>
        {
            var sAmt = sessionPayments.Where(p => p.PaymentMethod == method).Sum(p => p.Amount);
            var pAmt = posOrders.Where(o => o.PaymentMethod == method && o.PaymentStatus == "PAID" && o.CreatedAtUtc >= start && o.CreatedAtUtc <= end).Sum(o => o.TotalAmount);
            const decimal wAmt = 0m;
            return new FinanceMethodTotalDto(method, decimal.Round(sAmt, 2), decimal.Round(pAmt, 2), decimal.Round(wAmt, 2), decimal.Round(sAmt + pAmt + wAmt, 2));
        }).ToList();

        var expenseByCat = expenses
            .GroupBy(e => e.Category?.Name ?? "Uncategorized")
            .Select(g => new ExpenseCategorySummaryDto(g.Key, decimal.Round(g.Sum(x => x.Amount), 2), g.Count()))
            .OrderByDescending(x => x.Amount)
            .ToList();

        var shiftDtos = shifts.Select(s => new ShiftReportSummaryDto(
            s.Id, s.Status, s.OpenedByUser?.Username ?? "Unknown", s.OpenedAtUtc, s.ClosedAtUtc,
            s.OpeningBalance, s.ExpectedClosingCash, s.ActualClosingCash, s.Discrepancy)).ToList();

        int daySpan = Math.Max(1, (int)(end.Date - start.Date).TotalDays + 1);
        var series = Enumerable.Range(0, daySpan).Select(offset =>
        {
            var d = start.Date.AddDays(offset);
            var sr = sessionPayments.Where(p => p.PaymentStatus == "PAID" && p.PaidAt.Date == d).Sum(p => p.Amount);
            var pr = posOrders.Where(o => o.PaymentStatus == "PAID" && o.CreatedAtUtc.Date == d).Sum(o => o.TotalAmount);
            const decimal wt = 0m;
            var ex = expenses.Where(e => e.ExpenseDateUtc.Date == d).Sum(e => e.Amount);
            var rf = sessionPayments.Where(p => p.PaymentStatus == "REFUNDED" && p.PaidAt.Date == d).Sum(p => Math.Abs(p.Amount))
                + posOrders.Where(o => o.PaymentStatus == "CANCELLED" && o.CancelledAtUtc?.Date == d).Sum(o => o.TotalAmount);
            var cnt = sessions.Count(s => s.CreatedAt.Date == d);
            return new DailyFinancePointDto(
                d.ToString("yyyy-MM-dd"),
                decimal.Round(sr, 2),
                decimal.Round(pr, 2),
                decimal.Round(wt, 2),
                decimal.Round(ex, 2),
                decimal.Round(rf, 2),
                decimal.Round(sr + pr - rf - ex, 2),
                cnt);
        }).ToList();

        var customerAnalytics = await BuildCustomerAnalyticsAsync(sessions, branchId, ct);
        var staffActivity = await BuildStaffActivityAsync(sessions, sessionPayments, posOrders, start, end, branchId, ct);

        return new UnifiedAnalyticsReportDto(
            range ?? "week",
            branchId,
            start,
            end,
            decimal.Round(grossSessionRevenue, 2),
            decimal.Round(grossPosRevenue, 2),
            decimal.Round(walletTopUpTotal, 2),
            totalRefunds,
            decimal.Round(expenseTotal, 2),
            netOperating,
            reconciledCash,
            sessions.Count,
            sessions.Count(s => s.SessionStatus == "COMPLETED"),
            methods,
            expenseByCat,
            shiftDtos,
            series,
            customerAnalytics,
            staffActivity);
    }

    private async Task<CustomerAnalyticsDto> BuildCustomerAnalyticsAsync(
        List<Models.GamingSession> windowSessions,
        Guid? branchId,
        CancellationToken ct)
    {
        var customers = await db.Customers.AsNoTracking()
            .Where(c => !branchId.HasValue || c.BranchId == branchId.Value)
            .ToListAsync(ct);

        var repeatCount = windowSessions
            .Where(s => s.CustomerId.HasValue)
            .GroupBy(s => s.CustomerId!.Value)
            .Count(g => g.Count() >= 2);

        var topCustomers = windowSessions
            .Where(s => s.CustomerId.HasValue)
            .GroupBy(s => s.CustomerId!.Value)
            .Select(g =>
            {
                var c = customers.FirstOrDefault(x => x.Id == g.Key);
                return new CustomerSpendSummaryDto(
                    g.Key,
                    c?.Name ?? g.First().CustomerName,
                    g.Count(),
                    decimal.Round(g.Sum(s => s.TotalAmount), 2),
                    0m,
                    null);
            })
            .OrderByDescending(x => x.TotalSpend)
            .Take(10)
            .ToList();

        var tierDist = new List<MembershipDistributionDto>();

        return new CustomerAnalyticsDto(
            customers.Count,
            customers.Count(c => c.IsActive),
            repeatCount,
            0,
            0m,
            topCustomers,
            tierDist);
    }

    private async Task<List<StaffActivityItemDto>> BuildStaffActivityAsync(
        List<Models.GamingSession> sessions,
        List<Models.SessionPayment> payments,
        List<Models.PosOrder> orders,
        DateTime start,
        DateTime end,
        Guid? branchId,
        CancellationToken ct)
    {
        var staffUsers = await db.Users.AsNoTracking()
            .Where(u => !branchId.HasValue || u.BranchId == branchId.Value)
            .Select(u => new { u.Id, u.Username })
            .ToListAsync(ct);

        var userIds = staffUsers.Select(u => u.Id).ToHashSet();
        var auditCounts = await db.AuditLogs.AsNoTracking()
            .Where(a => a.OccurredAt >= start && a.OccurredAt <= end && a.UserId.HasValue && userIds.Contains(a.UserId.Value))
            .GroupBy(a => a.UserId!.Value)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count, ct);

        return staffUsers.Select(u =>
        {
            var sStarted = sessions.Count(s => s.CreatedByUserId == u.Id);
            var uPayments = payments.Where(p => p.RecordedByUserId == u.Id).ToList();
            var uOrders = orders.Where(o => o.CreatedByUserId == u.Id && o.PaymentStatus == "PAID" && o.CreatedAtUtc >= start && o.CreatedAtUtc <= end).ToList();
            var collected = uPayments.Where(p => p.PaymentStatus == "PAID").Sum(p => p.Amount) + uOrders.Sum(o => o.TotalAmount);
            return new StaffActivityItemDto(
                u.Id,
                u.Username,
                sStarted,
                uPayments.Count,
                uOrders.Count,
                auditCounts.GetValueOrDefault(u.Id),
                decimal.Round(collected, 2));
        })
        .Where(x => x.SessionsStarted > 0 || x.PaymentsRecorded > 0 || x.PosOrdersCreated > 0 || x.AuditEventsCount > 0)
        .OrderByDescending(x => x.CollectedAmount)
        .ThenByDescending(x => x.AuditEventsCount)
        .ToList();
    }
}
