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
        string? search,
        int offset,
        int limit,
        CancellationToken ct,
        bool? isActive = null,
        string? sortBy = null,
        string? sortDir = null)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new ArgumentException("Invalid pagination bounds.");

        var customers = db.Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            customers = customers.Where(c => c.Name.ToLower().Contains(term)
                || c.CustomerCode.ToLower().Contains(term)
                || (c.Phone != null && c.Phone.ToLower().Contains(term))
                || (c.Email != null && c.Email.ToLower().Contains(term)));
        }

        if (isActive.HasValue)
            customers = customers.Where(c => c.IsActive == isActive.Value);

        var totalCount = await customers.CountAsync(ct);

        var descending = string.Equals(sortDir?.Trim(), "desc", StringComparison.OrdinalIgnoreCase);
        var ordered = (sortBy?.Trim().ToLowerInvariant()) switch
        {
            "code" or "customercode" => descending
                ? customers.OrderByDescending(c => c.CustomerCode).ThenBy(c => c.Id)
                : customers.OrderBy(c => c.CustomerCode).ThenBy(c => c.Id),
            "created" or "createdat" or "createdatutc" => descending
                ? customers.OrderByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id)
                : customers.OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Id),
            "status" or "isactive" => descending
                ? customers.OrderByDescending(c => c.IsActive).ThenBy(c => c.Name).ThenBy(c => c.Id)
                : customers.OrderBy(c => c.IsActive).ThenBy(c => c.Name).ThenBy(c => c.Id),
            _ => descending
                ? customers.OrderByDescending(c => c.Name).ThenBy(c => c.Id)
                : customers.OrderBy(c => c.Name).ThenBy(c => c.Id),
        };

        var items = await ordered.Skip(offset).Take(limit)
            .Select(c => new CustomerDto
            {
                Id = c.Id,
                CustomerCode = c.CustomerCode,
                Name = c.Name,
                Phone = c.Phone,
                Email = c.Email,
                IsActive = c.IsActive,
                CreatedAtUtc = c.CreatedAtUtc
            })
            .ToListAsync(ct);

        return (items, totalCount);
    }

    public async Task<List<CustomerDto>> SearchAsync(
        string? search,
        int offset,
        int limit,
        CancellationToken ct,
        bool? isActive = null,
        string? sortBy = null,
        string? sortDir = null)
        => (await SearchPagedAsync(search, offset, limit, ct, isActive, sortBy, sortDir)).Items;

    public async Task<CustomerDto?> SaveAsync(Guid? id, SaveCustomerRequest request, Guid actor, CancellationToken ct)
    {
        var cleanName = request.Name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(cleanName))
            throw new ArgumentException("Customer name is required.");
        if (cleanName.Length > 100)
            throw new ArgumentException("Customer name must not exceed 100 characters.");

        var cleanPhone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        var cleanEmail = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();

        if (cleanPhone != null && !PhoneFormatRegex().IsMatch(cleanPhone))
            throw new ArgumentException("Enter a valid phone number (7-20 characters).");
        if (cleanEmail != null && (cleanEmail.Length > 100 || !EmailFormatRegex().IsMatch(cleanEmail)))
            throw new ArgumentException("Enter a valid email address.");

        var customer = id.HasValue
            ? await db.Customers.SingleOrDefaultAsync(c => c.Id == id, ct)
            : new Customer { CustomerCode = $"CUST-{Guid.NewGuid():N}" };
        if (customer == null) return null;

        if (cleanPhone != null)
        {
            var normalizedPhone = cleanPhone.ToLowerInvariant();
            var phoneExists = await db.Customers.AsNoTracking()
                .AnyAsync(c => c.Id != customer.Id && c.Phone != null && c.Phone.ToLower() == normalizedPhone, ct);
            if (phoneExists)
                throw new InvalidOperationException("A customer with this phone number already exists.");
        }

        if (cleanEmail != null)
        {
            var normalizedEmail = cleanEmail.ToLowerInvariant();
            var emailExists = await db.Customers.AsNoTracking()
                .AnyAsync(c => c.Id != customer.Id && c.Email != null && c.Email.ToLower() == normalizedEmail, ct);
            if (emailExists)
                throw new InvalidOperationException("A customer with this email address already exists.");
        }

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
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            throw new InvalidOperationException("Customer record conflicts with an existing customer.", ex);
        }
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

    public async Task<(List<CustomerSessionDto> Items, int TotalCount)?> GetSessionsPagedAsync(Guid id, int offset, int limit, CancellationToken ct)
    {
        if (offset < 0 || limit is < 1 or > 100)
            throw new ArgumentException("Invalid pagination bounds.");
        if (!await db.Customers.AnyAsync(c => c.Id == id, ct)) return null;

        var query = db.GamingSessions.AsNoTracking().Where(s => s.CustomerId == id);
        var totalCount = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(s => s.CreatedAt).ThenBy(s => s.Id).Skip(offset).Take(limit)
            .Select(s => new CustomerSessionDto(s.Id, s.SessionStatus, s.StartTimeUtc, s.TotalAmount))
            .ToListAsync(ct);
        return (items, totalCount);
    }

    public async Task<List<CustomerSessionDto>?> GetSessionsAsync(Guid id, int offset, int limit, CancellationToken ct)
        => (await GetSessionsPagedAsync(id, offset, limit, ct))?.Items;
}
