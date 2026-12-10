using System.Text;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/reports")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public sealed class ReportsController(GamingCafeDbContext db) : ControllerBase
{
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("branches")]
    public async Task<IActionResult> GetBranches(CancellationToken ct = default)
    {
        var branches = await db.Branches.AsNoTracking()
            .OrderBy(b => b.Name)
            .Select(b => new
            {
                b.Id,
                b.Code,
                b.Name,
                b.TimeZone,
                b.TaxPercent,
                b.TaxInclusive,
                b.IsActive
            })
            .ToListAsync(ct);

        if (branches.Count == 0 && db.AuthorizedBranchIds == null)
        {
            return Ok(new[]
            {
                new
                {
                    Id = Branch.DefaultBranchId,
                    Code = "DEFAULT",
                    Name = "Default",
                    TimeZone = "Asia/Kolkata",
                    TaxPercent = 18.00m,
                    TaxInclusive = true,
                    IsActive = true
                }
            });
        }

        return Ok(branches);
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("summary")]
    public async Task<IActionResult> GetSummary(
        [FromQuery] string range = "week",
        [FromQuery] Guid? branchId = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        CancellationToken ct = default)
    {
        if (branchId.HasValue && db.AuthorizedBranchIds is { } allowed && !allowed.Contains(branchId.Value))
            return Forbid();
        if (!TryResolveWindow(range, fromUtc, toUtc, out var since, out var until, out var days, out var error))
            return BadRequest(new { message = error });

        var paymentsQuery = db.SessionPayments.AsNoTracking()
            .Include(p => p.Session)
            .Where(p => p.PaidAt >= since && p.PaidAt <= until && (p.PaymentStatus == "PAID" || p.PaymentStatus == "REFUNDED"));
        if (branchId.HasValue)
            paymentsQuery = paymentsQuery.Where(p => p.Session != null && EF.Property<Guid>(p.Session, "BranchId") == branchId.Value);

        var payments = await paymentsQuery
            .Select(p => new
            {
                p.PaidAt,
                p.Amount,
                p.PaymentMethod,
                p.PaymentType,
                p.PaymentStatus,
                BranchId = p.Session != null ? EF.Property<Guid>(p.Session, "BranchId") : Branch.DefaultBranchId
            })
            .ToListAsync(ct);

        var confirmedRevenue = payments.Sum(p => p.Amount);

        var sessionsQuery = db.GamingSessions.AsNoTracking().Where(s => s.CreatedAt >= since && s.CreatedAt <= until);
        var activeSessionsQuery = db.GamingSessions.AsNoTracking().Where(s => s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED");
        var devicesQuery = db.Devices.AsNoTracking().Where(d => d.RegistrationStatus == "APPROVED");
        var customersQuery = db.Customers.AsNoTracking();
        var ratesQuery = db.SessionRates.AsNoTracking().Where(r => r.IsActive);
        var packagesQuery = db.SessionPackages.AsNoTracking().Where(p => p.IsActive);
        var invoicesQuery = db.SessionInvoices.AsNoTracking()
            .Include(i => i.Payments)
            .Include(i => i.Session)
            .Where(i => i.CreatedAtUtc >= since && i.CreatedAtUtc <= until && i.InvoiceStatus != "CANCELLED");

        if (branchId.HasValue)
        {
            sessionsQuery = sessionsQuery.Where(s => EF.Property<Guid>(s, "BranchId") == branchId.Value);
            activeSessionsQuery = activeSessionsQuery.Where(s => EF.Property<Guid>(s, "BranchId") == branchId.Value);
            devicesQuery = devicesQuery.Where(d => EF.Property<Guid>(d, "BranchId") == branchId.Value);
            customersQuery = customersQuery.Where(c => EF.Property<Guid>(c, "BranchId") == branchId.Value);
            ratesQuery = ratesQuery.Where(r => EF.Property<Guid>(r, "BranchId") == branchId.Value);
            packagesQuery = packagesQuery.Where(p => EF.Property<Guid>(p, "BranchId") == branchId.Value);
            invoicesQuery = invoicesQuery.Where(i => i.Session != null && EF.Property<Guid>(i.Session, "BranchId") == branchId.Value);
        }

        var totalSessions = await sessionsQuery.CountAsync(ct);
        var activeSessions = await activeSessionsQuery.CountAsync(ct);
        var totalDevices = await devicesQuery.CountAsync(ct);
        var maintenanceDevices = await devicesQuery.CountAsync(d => d.IsMaintenance, ct);
        var totalCustomers = await customersQuery.CountAsync(ct);
        var activeRatesCount = await ratesQuery.CountAsync(ct);
        var activePackagesCount = await packagesQuery.CountAsync(ct);
        var activeStaff = HumanAuthorization.RestrictUserDirectory(db, db.Users.AsNoTracking().Where(u => u.IsActive));
        if (branchId.HasValue)
            activeStaff = activeStaff.Where(u => db.UserBranchAssignments.Any(a => a.UserId == u.Id && a.BranchId == branchId.Value));
        var activeStaffCount = await activeStaff.CountAsync(ct);

        var invoicesInRange = await invoicesQuery
            .Select(i => new InvoiceReportSlice(
                i.Id,
                i.InvoiceStatus,
                i.TotalAmount,
                i.Session != null ? EF.Property<Guid>(i.Session, "BranchId") : Branch.DefaultBranchId,
                i.Payments.Select(p => new InvoicePaymentSlice(p.PaymentType, p.Amount, p.PaymentStatus)).ToList()))
            .ToListAsync(ct);

        var invoicedTotal = invoicesInRange.Sum(i => i.TotalAmount);
        var openInvoices = invoicesInRange.Where(i => i.InvoiceStatus is "ISSUED" or "PARTIALLY_PAID").ToList();
        var openInvoicesCount = openInvoices.Count;
        var paidInvoicesCount = invoicesInRange.Count(i => i.InvoiceStatus == "PAID");
        var outstandingBalanceTotal = invoicesInRange.Sum(CalculateInvoiceOutstanding);

        var paymentMethodBreakdown = payments
            .Where(p => !(p.PaymentType == "ADJUSTMENT" && p.Amount < 0 && p.PaymentStatus == "PAID"))
            .GroupBy(p => p.PaymentMethod)
            .Select(g => new { paymentMethod = g.Key, netAmount = g.Sum(x => x.Amount), count = g.Count() })
            .OrderByDescending(x => x.netAmount)
            .ToList();

        var rateBreakdown = await sessionsQuery
            .GroupBy(s => string.IsNullOrWhiteSpace(s.AppliedRateName) ? s.PricingType : s.AppliedRateName)
            .Select(g => new { rateName = g.Key, sessionCount = g.Count(), totalBilled = g.Sum(x => x.TotalAmount) })
            .OrderByDescending(x => x.sessionCount)
            .Take(10)
            .ToListAsync(ct);

        var dailySeries = Enumerable.Range(0, days)
            .Select(offset => since.Date.AddDays(offset))
            .Select(day => new
            {
                date = day.ToString("yyyy-MM-dd"),
                revenue = payments.Where(p => p.PaidAt.Date == day.Date).Sum(p => p.Amount)
            })
            .ToList();

        var branchLookup = await db.Branches.AsNoTracking()
            .ToDictionaryAsync(b => b.Id, b => new { b.Code, b.Name }, ct);

        var sessionBranchCounts = await sessionsQuery
            .Select(s => new { BranchId = EF.Property<Guid>(s, "BranchId"), s.TotalAmount })
            .ToListAsync(ct);

        var allBranchIds = branchLookup.Keys
            .Concat(payments.Select(p => p.BranchId))
            .Concat(sessionBranchCounts.Select(s => s.BranchId))
            .Concat(invoicesInRange.Select(i => i.BranchId))
            .Distinct()
            .Where(id => !branchId.HasValue || id == branchId.Value)
            .ToList();

        var branchBreakdown = allBranchIds.Select(id =>
        {
            var meta = branchLookup.TryGetValue(id, out var found)
                ? found
                : new { Code = id == Branch.DefaultBranchId ? "DEFAULT" : "BRANCH", Name = id == Branch.DefaultBranchId ? "Default" : id.ToString()[..8] };
            var bInvoices = invoicesInRange.Where(i => i.BranchId == id).ToList();
            return new
            {
                branchId = id,
                branchCode = meta.Code,
                branchName = meta.Name,
                sessionCount = sessionBranchCounts.Count(s => s.BranchId == id),
                confirmedRevenue = payments.Where(p => p.BranchId == id).Sum(p => p.Amount),
                invoicedTotal = bInvoices.Sum(i => i.TotalAmount),
                outstandingBalanceTotal = bInvoices.Sum(CalculateInvoiceOutstanding)
            };
        }).OrderBy(x => x.branchName).ToList();

        var posOrdersQuery = db.PosOrders.AsNoTracking()
            .Include(o => o.Session)
            .Where(o => o.PaymentStatus == "PAID" && o.CreatedAtUtc >= since && o.CreatedAtUtc <= until);
        if (branchId.HasValue)
            posOrdersQuery = posOrdersQuery.Where(o => o.Session != null
                ? EF.Property<Guid>(o.Session, "BranchId") == branchId.Value
                : branchId.Value == Branch.DefaultBranchId);

        var posOrders = await posOrdersQuery.Select(o => new { o.TotalAmount }).ToListAsync(ct);

        return Ok(new
        {
            range,
            branchId,
            sinceUtc = since,
            untilUtc = until,
            confirmedRevenue,
            invoicedTotal,
            outstandingBalanceTotal,
            openInvoicesCount,
            paidInvoicesCount,
            posOrderCount = posOrders.Count,
            posSalesTotal = posOrders.Sum(o => o.TotalAmount),
            totalSessions,
            activeSessions,
            totalDevices,
            maintenanceDevices,
            totalCustomers,
            activeRatesCount,
            activePackagesCount,
            activeStaffCount,
            paymentMethodBreakdown,
            rateBreakdown,
            branchBreakdown,
            dailySeries
        });
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("inventory")]
    public async Task<IActionResult> GetInventoryReport(
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] Guid? categoryId = null,
        [FromQuery] string? movementType = null,
        [FromQuery] int offset = 0,
        [FromQuery] int limit = 50,
        CancellationToken ct = default)
    {
        if (offset < 0 || limit < 1 || limit > 100)
            return BadRequest(new { message = "Invalid pagination." });
        if (!TryResolveWindow("month", fromUtc, toUtc, out var since, out var until, out _, out var error))
            return BadRequest(new { message = error });

        var productsQuery = db.PosProducts.AsNoTracking()
            .Include(p => p.Category)
            .AsQueryable();
        if (categoryId.HasValue)
            productsQuery = productsQuery.Where(p => p.CategoryId == categoryId.Value);

        var products = await productsQuery
            .OrderBy(p => p.StockQuantity)
            .ThenBy(p => p.Name)
            .ToListAsync(ct);

        var movementsQuery = db.PosStockMovements.AsNoTracking()
            .Include(m => m.Product)
            .Include(m => m.RecordedByUser)
            .Where(m => m.OccurredAtUtc >= since && m.OccurredAtUtc <= until);

        if (categoryId.HasValue)
            movementsQuery = movementsQuery.Where(m => m.Product != null && m.Product.CategoryId == categoryId.Value);

        if (!string.IsNullOrWhiteSpace(movementType))
        {
            var normalizedMovement = movementType.Trim().ToUpperInvariant();
            if (normalizedMovement is not ("SALE" or "RESTOCK" or "ADJUSTMENT" or "REVERSAL"))
                return BadRequest(new { message = "Movement type must be SALE, RESTOCK, ADJUSTMENT, or REVERSAL." });
            movementsQuery = movementsQuery.Where(m => m.MovementType == normalizedMovement);
        }

        var movementsTotalCount = await movementsQuery.CountAsync(ct);
        var movements = await movementsQuery
            .OrderByDescending(m => m.OccurredAtUtc)
            .ThenByDescending(m => m.Id)
            .Skip(offset)
            .Take(limit)
            .Select(m => new
            {
                m.Id,
                m.ProductId,
                ProductName = m.Product != null ? m.Product.Name : "Unknown",
                m.MovementType,
                m.QuantityDelta,
                m.ReferenceId,
                m.Reason,
                m.RecordedByUserId,
                RecordedByUsername = m.RecordedByUser != null ? m.RecordedByUser.Username : null,
                m.OccurredAtUtc
            })
            .ToListAsync(ct);

        var periodMovements = await db.PosStockMovements.AsNoTracking()
            .Where(m => m.OccurredAtUtc >= since && m.OccurredAtUtc <= until)
            .Select(m => new { m.MovementType, m.QuantityDelta })
            .ToListAsync(ct);

        var paidOrdersQuery = db.PosOrders.AsNoTracking()
            .Include(o => o.Items)
            .Where(o => o.PaymentStatus == "PAID" && o.CreatedAtUtc >= since && o.CreatedAtUtc <= until);
        var paidOrders = await paidOrdersQuery.ToListAsync(ct);

        var stockRetailValue = decimal.Round(products.Sum(p => p.SellingPrice * Math.Max(0, p.StockQuantity)), 2);

        return Ok(new
        {
            sinceUtc = since,
            untilUtc = until,
            summary = new
            {
                totalSkus = products.Count,
                availableSkus = products.Count(p => p.IsAvailable),
                lowStockSkus = products.Count(p => p.StockQuantity > 0 && p.StockQuantity <= 5),
                outOfStockSkus = products.Count(p => p.StockQuantity <= 0),
                totalUnitsOnHand = products.Sum(p => Math.Max(0, p.StockQuantity)),
                stockRetailValue,
                costValuationAvailable = false,
                valuationBasisNote = "Retail valuation uses SellingPrice x StockQuantity. Cost-basis valuation is unavailable because pos_products does not track unit purchase cost.",
                periodOrdersCount = paidOrders.Count,
                periodSalesRevenue = decimal.Round(paidOrders.Sum(o => o.TotalAmount), 2),
                periodUnitsSold = paidOrders.SelectMany(o => o.Items).Sum(i => i.Quantity),
                periodRestockedUnits = periodMovements.Where(m => m.MovementType == "RESTOCK").Sum(m => m.QuantityDelta),
                periodAdjustedNetUnits = periodMovements.Where(m => m.MovementType is "ADJUSTMENT" or "REVERSAL").Sum(m => m.QuantityDelta)
            },
            products = products.Select(p => new
            {
                productId = p.Id,
                p.Name,
                p.CategoryId,
                categoryName = p.Category?.Name ?? "Uncategorized",
                p.SellingPrice,
                p.StockQuantity,
                stockRetailValue = decimal.Round(p.SellingPrice * Math.Max(0, p.StockQuantity), 2),
                p.IsAvailable,
                lowStock = p.StockQuantity <= 5,
                p.UpdatedAtUtc
            }),
            movementsTotalCount,
            movements
        });
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("notifications")]
    public async Task<IActionResult> GetNotifications(
        [FromQuery] int limit = 50,
        [FromQuery] string? status = null,
        [FromQuery] string? eventType = null,
        CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 200);
        var query = db.NotificationOutbox.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(status))
        {
            var s = status.Trim().ToUpperInvariant();
            query = query.Where(n => n.Status == s);
        }
        if (!string.IsNullOrWhiteSpace(eventType))
        {
            var et = eventType.Trim().ToLowerInvariant();
            query = query.Where(n => n.EventType.ToLower().Contains(et));
        }

        var items = await query
            .OrderByDescending(n => n.CreatedAtUtc)
            .ThenByDescending(n => n.Id)
            .Take(limit)
            .Select(n => new
            {
                n.Id,
                n.EventType,
                n.TargetGroup,
                n.MethodName,
                n.Status,
                n.AttemptCount,
                n.PayloadJson,
                n.MaxAttempts,
                n.FirstFailureAtUtc,
                n.LastAttemptAtUtc,
                NextAttemptAtUtc = n.Status == "PENDING" ? (DateTime?)n.NextAttemptAtUtc : null,
                n.BranchIds,
                LastError = n.LastError == null ? null
                    : n.LastError == "Invalid notification payload." ? "Invalid notification payload."
                    : "Notification delivery failed.",
                n.CreatedAtUtc,
                n.DeliveredAtUtc
            })
            .ToListAsync(ct);

        return Ok(items.Select(n => new
        {
            n.Id, n.EventType, n.TargetGroup, n.MethodName, n.Status, n.AttemptCount, n.MaxAttempts,
            n.FirstFailureAtUtc, n.LastAttemptAtUtc, n.NextAttemptAtUtc, n.BranchIds, n.LastError,
            n.CreatedAtUtc, n.DeliveredAtUtc, RelatedResource = ReadNotificationTarget(n.PayloadJson)
        }));
    }

    private static object? ReadNotificationTarget(string payload)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(payload);
            if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            foreach (var (field, type) in new[] { ("requestId", "SessionExtensionRequest"), ("commandId", "DeviceCommand"),
                         ("invoiceId", "SessionInvoice"), ("walletId", "CustomerWallet"), ("layoutId", "PcLayout"),
                         ("sessionId", "GamingSession"), ("deviceId", "Device") })
            {
                if (json.RootElement.TryGetProperty(field, out var value) &&
                    value.ValueKind == System.Text.Json.JsonValueKind.String && value.TryGetGuid(out var id))
                    return new { type, id };
            }
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("export/sessions.csv")]
    public async Task<IActionResult> ExportSessionsCsv(
        [FromQuery] int days = 30,
        [FromQuery] Guid? branchId = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        CancellationToken ct = default)
    {
        if (branchId.HasValue && db.AuthorizedBranchIds is { } allowed && !allowed.Contains(branchId.Value))
            return Forbid();

        var fallbackRange = days <= 1 ? "day" : days <= 7 ? "week" : "month";
        if (!TryResolveWindow(fallbackRange, fromUtc, toUtc, out var since, out var until, out _, out var error, Math.Clamp(days, 1, 365)))
            return BadRequest(new { message = error });

        var query = db.GamingSessions.AsNoTracking()
            .Include(s => s.Device)
            .Where(s => s.CreatedAt >= since && s.CreatedAt <= until);
        if (branchId.HasValue)
            query = query.Where(s => EF.Property<Guid>(s, "BranchId") == branchId.Value);

        var rows = await query
            .OrderByDescending(s => s.CreatedAt)
            .Take(1000)
            .Select(s => new
            {
                s.Id,
                BranchId = EF.Property<Guid>(s, "BranchId"),
                DeviceCode = s.Device != null ? s.Device.DeviceCode : "",
                s.CustomerName,
                s.SessionStatus,
                s.AllocatedDurationMinutes,
                s.TotalAmount,
                s.PaymentStatus,
                s.CreatedAt
            })
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("SessionId,BranchId,DeviceCode,CustomerName,Status,DurationMinutes,TotalAmount,PaymentStatus,CreatedAtUtc");
        foreach (var s in rows)
        {
            sb.AppendLine($"{s.Id},{s.BranchId},{EscapeCsv(s.DeviceCode)},{EscapeCsv(s.CustomerName ?? "")},{EscapeCsv(s.SessionStatus)},{s.AllocatedDurationMinutes},{s.TotalAmount:F2},{EscapeCsv(s.PaymentStatus)},{s.CreatedAt:O}");
        }

        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"gcms-sessions-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("export/inventory.csv")]
    public async Task<IActionResult> ExportInventoryCsv([FromQuery] Guid? categoryId = null, CancellationToken ct = default)
    {
        var query = db.PosProducts.AsNoTracking()
            .Include(p => p.Category)
            .AsQueryable();
        if (categoryId.HasValue)
            query = query.Where(p => p.CategoryId == categoryId.Value);

        var rows = await query
            .OrderBy(p => p.StockQuantity)
            .ThenBy(p => p.Name)
            .ToListAsync(ct);

        var sb = new StringBuilder();
        sb.AppendLine("ProductId,Name,Category,SellingPrice,StockQuantity,StockRetailValue,IsAvailable,UpdatedAtUtc");
        foreach (var p in rows)
        {
            var retailVal = decimal.Round(p.SellingPrice * Math.Max(0, p.StockQuantity), 2);
            sb.AppendLine($"{p.Id},{EscapeCsv(p.Name)},{EscapeCsv(p.Category?.Name ?? "Uncategorized")},{p.SellingPrice:F2},{p.StockQuantity},{retailVal:F2},{p.IsAvailable},{p.UpdatedAtUtc:O}");
        }

        return File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"gcms-inventory-{DateTime.UtcNow:yyyyMMdd}.csv");
    }

    private sealed record InvoicePaymentSlice(string PaymentType, decimal Amount, string PaymentStatus);
    private sealed record InvoiceReportSlice(Guid Id, string InvoiceStatus, decimal TotalAmount, Guid BranchId, List<InvoicePaymentSlice> Payments);

    private static decimal CalculateInvoiceOutstanding(InvoiceReportSlice invoice)
    {
        var legacyDiscounts = -invoice.Payments
            .Where(p => p.PaymentType == "ADJUSTMENT" && p.Amount < 0 && p.PaymentStatus == "PAID")
            .Sum(p => p.Amount);
        var paid = invoice.Payments
            .Where(p => (p.PaymentStatus == "PAID" || p.PaymentStatus == "REFUNDED") && !(p.PaymentType == "ADJUSTMENT" && p.Amount < 0 && p.PaymentStatus == "PAID"))
            .Sum(p => p.Amount);
        return Math.Max(0m, invoice.TotalAmount - legacyDiscounts - paid);
    }

    private static bool TryResolveWindow(
        string range,
        DateTime? fromUtc,
        DateTime? toUtc,
        out DateTime since,
        out DateTime until,
        out int days,
        out string? error,
        int? customDaysOverride = null)
    {
        error = null;
        var now = DateTime.UtcNow;
        until = toUtc.HasValue ? EnsureEndOfDayIfMidnight(EnsureUtc(toUtc.Value)) : now;

        if (fromUtc.HasValue)
        {
            since = EnsureUtc(fromUtc.Value);
            if (since > until)
            {
                days = 0;
                error = "Start date cannot be later than end date.";
                return false;
            }
            days = Math.Clamp((int)Math.Ceiling((until.Date - since.Date).TotalDays) + 1, 1, 366);
            return true;
        }

        days = customDaysOverride ?? range.ToLowerInvariant() switch
        {
            "day" => 1,
            "month" => 30,
            _ => 7
        };
        since = until.Date.AddDays(-(days - 1));
        return true;
    }

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime EnsureEndOfDayIfMidnight(DateTime value) =>
        value.TimeOfDay == TimeSpan.Zero ? value.Date.AddDays(1).AddTicks(-1) : value;

    private static string EscapeCsv(string value)
    {
        var safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
        return $"\"{safe.Replace("\"", "\"\"")}\"";
    }
}
