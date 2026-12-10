using System.Text.Json;
using System.Text.RegularExpressions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Models.DTOs;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed partial class CustomerService(GamingCafeDbContext db)
{
    [GeneratedRegex(@"^[+\d\s()-]{7,20}$", RegexOptions.Compiled)]
    private static partial Regex PhoneFormatRegex();

    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$", RegexOptions.Compiled)]
    private static partial Regex EmailFormatRegex();

    public async Task<(List<CustomerDto> Items, int TotalCount)> SearchPagedAsync(
        string? search, int offset, int limit, CancellationToken ct, bool? isActive = null,
        string? sortBy = null, string? sortDir = null, Guid? branchId = null)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new ArgumentException("Invalid pagination bounds.");
        var customers = db.Customers.AsNoTracking();
        if (branchId.HasValue) customers = customers.Where(customer => customer.BranchId == branchId.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            customers = customers.Where(customer => customer.Name.ToLower().Contains(term)
                || customer.CustomerCode.ToLower().Contains(term)
                || (customer.Phone != null && customer.Phone.Contains(term))
                || (customer.Email != null && customer.Email.ToLower().Contains(term)));
        }
        if (isActive.HasValue) customers = customers.Where(customer => customer.IsActive == isActive.Value);
        var totalCount = await customers.CountAsync(ct);
        var descending = string.Equals(sortDir, "desc", StringComparison.OrdinalIgnoreCase);
        var ordered = (sortBy?.ToLowerInvariant()) switch
        {
            "code" => descending ? customers.OrderByDescending(customer => customer.CustomerCode).ThenBy(customer => customer.Id) : customers.OrderBy(customer => customer.CustomerCode).ThenBy(customer => customer.Id),
            "created" or "createdat" => descending ? customers.OrderByDescending(customer => customer.CreatedAtUtc).ThenBy(customer => customer.Id) : customers.OrderBy(customer => customer.CreatedAtUtc).ThenBy(customer => customer.Id),
            _ => descending ? customers.OrderByDescending(customer => customer.Name).ThenBy(customer => customer.Id) : customers.OrderBy(customer => customer.Name).ThenBy(customer => customer.Id)
        };
        var items = await ordered.Skip(offset).Take(limit).Select(customer => new CustomerDto
        {
            Id = customer.Id, CustomerCode = customer.CustomerCode, Name = customer.Name, Phone = customer.Phone,
            Email = customer.Email, IsActive = customer.IsActive, CreatedAtUtc = customer.CreatedAtUtc
        }).ToListAsync(ct);
        return (items, totalCount);
    }

    public async Task<List<CustomerDto>> SearchAsync(string? search, int offset, int limit, CancellationToken ct, Guid? branchId = null)
    {
        return (await SearchPagedAsync(search, offset, limit, ct, branchId: branchId)).Items;
    }

    public async Task<CustomerDto?> SaveAsync(Guid? id, SaveCustomerRequest request, Guid actor, CancellationToken ct, Guid? branchId = null)
    {
        var cleanName = request.Name?.Trim() ?? string.Empty;
        var cleanPhone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        var cleanEmail = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        if (cleanName.Length is < 1 or > 100) throw new ArgumentException("Customer name must be 1-100 characters.");
        if (cleanPhone != null && !PhoneFormatRegex().IsMatch(cleanPhone)) throw new ArgumentException("Enter a valid phone number (7-20 characters).");
        if (cleanEmail != null && (cleanEmail.Length > 100 || !EmailFormatRegex().IsMatch(cleanEmail))) throw new ArgumentException("Enter a valid email address.");
        var customer = id.HasValue
            ? await db.Customers.SingleOrDefaultAsync(c => c.Id == id, ct)
            : new Customer { BranchId = branchId ?? BranchDefaults.DefaultBranchId, CustomerCode = $"CUST-{Guid.NewGuid():N}" };
        if (customer == null) return null;

        if (cleanPhone != null && await db.Customers.AsNoTracking().AnyAsync(item => item.Id != customer.Id && item.Phone != null && item.Phone.ToLower() == cleanPhone.ToLower(), ct))
            throw new InvalidOperationException("A customer with this phone number already exists.");
        if (cleanEmail != null && await db.Customers.AsNoTracking().AnyAsync(item => item.Id != customer.Id && item.Email != null && item.Email.ToLower() == cleanEmail.ToLower(), ct))
            throw new InvalidOperationException("A customer with this email address already exists.");

        customer.Name = cleanName;
        customer.Phone = cleanPhone;
        customer.Email = cleanEmail;
        customer.IsActive = request.IsActive;
        customer.UpdatedAtUtc = DateTime.UtcNow;

        if (!id.HasValue) db.Customers.Add(customer);
        db.AuditLogs.Add(new AuditLog
        {
            UserId = actor,
            Action = id.HasValue ? "CUSTOMER_UPDATED" : "CUSTOMER_CREATED",
            TargetType = "Customer",
            TargetId = customer.Id,
            Details = JsonSerializer.Serialize(new { customer.IsActive }),
            OccurredAt = customer.UpdatedAtUtc
        });
        await db.SaveChangesAsync(ct);
        return new CustomerDto
        {
            Id = customer.Id,
            CustomerCode = customer.CustomerCode,
            Name = customer.Name,
            Phone = customer.Phone,
            Email = customer.Email,
            IsActive = customer.IsActive,
            CreatedAtUtc = customer.CreatedAtUtc
        };
    }

    public async Task<List<CustomerSessionDto>?> GetSessionsAsync(Guid id, int offset, int limit, CancellationToken ct)
    {
        var result = await GetSessionsPagedAsync(id, offset, limit, ct);
        return result?.Items;
    }

    public async Task<(List<CustomerSessionDto> Items, int TotalCount)?> GetSessionsPagedAsync(Guid id, int offset, int limit, CancellationToken ct)
    {
        if (offset < 0 || limit is < 1 or > 100) throw new ArgumentException("Invalid pagination bounds.");
        if (!await db.Customers.AnyAsync(customer => customer.Id == id, ct)) return null;
        var sessions = db.GamingSessions.AsNoTracking().Where(session => session.CustomerId == id);
        var totalCount = await sessions.CountAsync(ct);
        var items = await sessions
            .OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id).Skip(offset).Take(limit)
            .Select(s => new CustomerSessionDto(s.Id, s.SessionStatus, s.StartTimeUtc, s.TotalAmount))
            .ToListAsync(ct);
        return (items, totalCount);
    }

    public async Task<CustomerPaymentHistoryResponseDto?> GetPaymentsAsync(
        Guid customerId,
        string? method = null,
        string? status = null,
        string? sort = "date_desc",
        int offset = 0,
        int limit = 25,
        CancellationToken ct = default)
    {
        if (!await db.Customers.AnyAsync(c => c.Id == customerId, ct)) return null;
        if (offset < 0) offset = 0;
        limit = Math.Clamp(limit, 1, 100);

        var sessionInvoices = await db.SessionInvoices.AsNoTracking()
            .Include(i => i.Payments)
            .Where(i => i.Session != null && i.Session.CustomerId == customerId)
            .ToListAsync(ct);

        decimal totalSessionPaid = 0m;
        decimal totalSessionRefunded = 0m;
        decimal outstanding = 0m;
        var items = new List<CustomerPaymentItemDto>();

        foreach (var inv in sessionInvoices)
        {
            var netPaidForInvoice = inv.Payments
                .Where(p => p.PaymentStatus is "PAID" or "REFUNDED")
                .Sum(p => p.Amount);
            if (inv.InvoiceStatus is "ISSUED" or "PARTIALLY_PAID" && inv.TotalAmount > netPaidForInvoice)
                outstanding += decimal.Round(inv.TotalAmount - netPaidForInvoice, 2);

            foreach (var p in inv.Payments)
            {
                if (p.PaymentStatus == "PAID") totalSessionPaid += p.Amount;
                if (p.PaymentStatus == "REFUNDED") totalSessionRefunded += Math.Abs(p.Amount);

                items.Add(new CustomerPaymentItemDto(
                    p.Id,
                    "SESSION",
                    inv.InvoiceNumber,
                    inv.Id,
                    p.SessionId,
                    null,
                    p.Amount,
                    p.Currency,
                    p.PaymentMethod,
                    p.PaymentStatus,
                    p.PaidAt,
                    p.PaymentReference));
            }
        }

        var posOrders = await db.PosOrders.AsNoTracking()
            .Where(o => o.CustomerId == customerId)
            .ToListAsync(ct);
        foreach (var o in posOrders)
        {
            if (o.PaymentStatus == "PAID") totalSessionPaid += o.TotalAmount;
            if (o.PaymentStatus == "CANCELLED") totalSessionRefunded += o.TotalAmount;

            items.Add(new CustomerPaymentItemDto(
                o.Id,
                "POS_ORDER",
                o.OrderNumber,
                null,
                o.SessionId,
                o.Id,
                o.PaymentStatus == "CANCELLED" ? -o.TotalAmount : o.TotalAmount,
                "INR",
                o.PaymentMethod,
                o.PaymentStatus,
                o.CreatedAtUtc,
                o.CancellationReason));
        }

        if (!string.IsNullOrWhiteSpace(method))
        {
            var m = method.Trim().ToUpperInvariant();
            items = items.Where(x => string.Equals(x.PaymentMethod, m, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (!string.IsNullOrWhiteSpace(status))
        {
            var s = status.Trim().ToUpperInvariant();
            items = items.Where(x => string.Equals(x.PaymentStatus, s, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        items = (sort ?? "date_desc").ToLowerInvariant() switch
        {
            "date_asc" => items.OrderBy(x => x.OccurredAtUtc).ThenBy(x => x.Id).ToList(),
            "amount_desc" => items.OrderByDescending(x => x.Amount).ThenByDescending(x => x.OccurredAtUtc).ToList(),
            "amount_asc" => items.OrderBy(x => x.Amount).ThenByDescending(x => x.OccurredAtUtc).ToList(),
            _ => items.OrderByDescending(x => x.OccurredAtUtc).ThenBy(x => x.Id).ToList()
        };

        int totalCount = items.Count;
        var page = items.Skip(offset).Take(limit).ToList();

        return new CustomerPaymentHistoryResponseDto(
            customerId,
            new CustomerPaymentSummaryDto(
                decimal.Round(totalSessionPaid, 2),
                decimal.Round(totalSessionRefunded, 2),
                decimal.Round(outstanding, 2),
                0m,
                null),
            totalCount,
            page);
    }
}
