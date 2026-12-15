using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed record SaveSessionRateRequest(
    string Name,
    string? Description,
    decimal HourlyRate,
    decimal? WeekendRate,
    decimal? PeakRate,
    int? PeakStartHour,
    int? PeakEndHour,
    decimal? MinimumCharge,
    bool IsActive = true,
    bool IsDefault = false);

public sealed record SaveSessionPackageRequest(
    string Name,
    string? Description,
    int DurationMinutes,
    decimal Price,
    bool IsActive = true,
    int SortOrder = 0);

/// <summary>
/// Administrator management of rates and packages. Changes affect only future quotes and sessions:
/// existing sessions, quotes and invoices keep their own pricing snapshots.
/// </summary>
public sealed class PricingAdminService(GamingCafeDbContext db)
{
    public async Task<SessionRateDto> CreateRateAsync(SaveSessionRateRequest request, Guid adminId, CancellationToken ct)
    {
        ValidateRate(request);
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var rate = new SessionRate();
        if (request.IsDefault) await ClearOtherDefaultsAsync(rate.Id, ct);
        Apply(rate, request);
        db.SessionRates.Add(rate);
        db.AuditLogs.Add(Audit(adminId, "SESSION_RATE_CREATED", "SessionRate", rate.Id, request));
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return ToDto(rate);
    }

    public async Task<SessionRateDto> UpdateRateAsync(Guid id, SaveSessionRateRequest request, Guid adminId, CancellationToken ct)
    {
        ValidateRate(request);
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
        var rate = await db.SessionRates.FirstOrDefaultAsync(r => r.Id == id, ct) ?? throw new KeyNotFoundException("Rate not found.");
        var before = ToDto(rate);
        if (request.IsDefault) await ClearOtherDefaultsAsync(rate.Id, ct);
        Apply(rate, request);
        rate.UpdatedAt = DateTime.UtcNow;
        db.AuditLogs.Add(Audit(adminId, "SESSION_RATE_UPDATED", "SessionRate", rate.Id, new { before, after = request }));
        await db.SaveChangesAsync(ct);
        if (tx != null) await tx.CommitAsync(ct);
        return ToDto(rate);
    }

    public async Task<SessionPackageDto> CreatePackageAsync(SaveSessionPackageRequest request, Guid adminId, CancellationToken ct)
    {
        ValidatePackage(request);
        var package = new SessionPackage();
        Apply(package, request);
        db.SessionPackages.Add(package);
        db.AuditLogs.Add(Audit(adminId, "SESSION_PACKAGE_CREATED", "SessionPackage", package.Id, request));
        await db.SaveChangesAsync(ct);
        return ToDto(package);
    }

    public async Task<SessionPackageDto> UpdatePackageAsync(Guid id, SaveSessionPackageRequest request, Guid adminId, CancellationToken ct)
    {
        ValidatePackage(request);
        var package = await db.SessionPackages.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new KeyNotFoundException("Package not found.");
        var before = ToDto(package);
        Apply(package, request);
        package.UpdatedAt = DateTime.UtcNow;
        db.AuditLogs.Add(Audit(adminId, "SESSION_PACKAGE_UPDATED", "SessionPackage", package.Id, new { before, after = request }));
        await db.SaveChangesAsync(ct);
        return ToDto(package);
    }

    public async Task<List<SessionRateDto>> ListRatesAsync(CancellationToken ct) =>
        (await db.SessionRates.AsNoTracking().OrderBy(r => r.Name).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<List<SessionPackageDto>> ListPackagesAsync(CancellationToken ct) =>
        (await db.SessionPackages.AsNoTracking().OrderBy(p => p.SortOrder).ThenBy(p => p.DurationMinutes).ToListAsync(ct)).Select(ToDto).ToList();

    public static void ValidateRate(SaveSessionRateRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name) || r.Name.Trim().Length > 100) throw new ArgumentException("Rate name is required (at most 100 characters).");
        Money(r.HourlyRate, "Hourly rate", mustBePositive: true);
        if (r.WeekendRate.HasValue) Money(r.WeekendRate.Value, "Weekend rate", mustBePositive: true);
        if (r.PeakRate.HasValue) Money(r.PeakRate.Value, "Peak rate", mustBePositive: true);
        if (r.MinimumCharge.HasValue) Money(r.MinimumCharge.Value, "Minimum charge", mustBePositive: false);
        bool anyPeak = r.PeakRate.HasValue || r.PeakStartHour.HasValue || r.PeakEndHour.HasValue;
        if (anyPeak && (!r.PeakRate.HasValue || !r.PeakStartHour.HasValue || !r.PeakEndHour.HasValue))
            throw new ArgumentException("A peak rate needs the peak rate, peak start hour and peak end hour together.");
        if (r.PeakStartHour is < 0 or > 23 || r.PeakEndHour is < 0 or > 23)
            throw new ArgumentException("Peak hours must be between 0 and 23.");
        if (r.PeakStartHour > r.PeakEndHour)
            throw new ArgumentException("Peak start hour must not be after the peak end hour.");
        if (r.IsDefault && !r.IsActive) throw new ArgumentException("The default rate must be active.");
    }

    public static void ValidatePackage(SaveSessionPackageRequest p)
    {
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Trim().Length > 100) throw new ArgumentException("Package name is required (at most 100 characters).");
        if (p.DurationMinutes < 1) throw new ArgumentException("Package duration must be at least one minute.");
        Money(p.Price, "Package price", mustBePositive: false);
    }

    private static void Money(decimal value, string label, bool mustBePositive)
    {
        if (mustBePositive ? value <= 0 : value < 0) throw new ArgumentException($"{label} must be {(mustBePositive ? "greater than zero" : "zero or more")}.");
        if (decimal.Round(value, 2) != value) throw new ArgumentException($"{label} can have at most two decimal places.");
        if (value > PricingLimits.MaxStorableAmount) throw new ArgumentException($"{label} is too large.");
    }

    private async Task ClearOtherDefaultsAsync(Guid keepId, CancellationToken ct)
    {
        // The database allows only one default rate (unique partial index), so the old default is cleared first.
        var others = await db.SessionRates.Where(r => r.IsDefault && r.Id != keepId).ToListAsync(ct);
        foreach (var other in others)
        {
            other.IsDefault = false;
            other.UpdatedAt = DateTime.UtcNow;
        }
        if (others.Count > 0) await db.SaveChangesAsync(ct);
    }

    private static void Apply(SessionRate rate, SaveSessionRateRequest r)
    {
        rate.Name = r.Name.Trim();
        rate.Description = r.Description;
        rate.HourlyRate = r.HourlyRate;
        rate.WeekendRate = r.WeekendRate;
        rate.PeakRate = r.PeakRate;
        rate.PeakStartHour = r.PeakStartHour;
        rate.PeakEndHour = r.PeakEndHour;
        rate.MinimumCharge = r.MinimumCharge;
        rate.IsActive = r.IsActive;
        rate.IsDefault = r.IsDefault;
    }

    private static void Apply(SessionPackage package, SaveSessionPackageRequest p)
    {
        package.Name = p.Name.Trim();
        package.Description = p.Description;
        package.DurationMinutes = p.DurationMinutes;
        package.Price = p.Price;
        package.IsActive = p.IsActive;
        package.SortOrder = p.SortOrder;
    }

    private static AuditLog Audit(Guid adminId, string action, string targetType, Guid targetId, object details) => new()
    {
        UserId = adminId == Guid.Empty ? null : adminId,
        Action = action,
        TargetType = targetType,
        TargetId = targetId,
        Details = JsonSerializer.Serialize(details),
        OccurredAt = DateTime.UtcNow
    };

    private static SessionRateDto ToDto(SessionRate r) => new()
    {
        Id = r.Id, Name = r.Name, Description = r.Description, HourlyRate = r.HourlyRate, WeekendRate = r.WeekendRate,
        PeakRate = r.PeakRate, PeakStartHour = r.PeakStartHour, PeakEndHour = r.PeakEndHour,
        MinimumCharge = r.MinimumCharge, IsActive = r.IsActive, IsDefault = r.IsDefault
    };

    private static SessionPackageDto ToDto(SessionPackage p) => new()
    {
        Id = p.Id, Name = p.Name, Description = p.Description, DurationMinutes = p.DurationMinutes, Price = p.Price, IsActive = p.IsActive
    };
}
