using System.Security.Cryptography;
using System.Text.Json;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Services;

public sealed record EnrollmentCodeIssued(Guid Id, string Code, string? StationName, DateTime ExpiresAtUtc, int MaxUses);
public sealed record EnrollmentCodeView(Guid Id, string? StationName, DateTime CreatedAtUtc, DateTime ExpiresAtUtc, int MaxUses, int UseCount,
    string Status, DateTime? LastUsedAtUtc, Guid? LastUsedDeviceId);

/// <summary>
/// Admin-issued enrollment codes: a new gaming PC that presents a valid code at registration is approved without a
/// separate manual review. Codes are 60-bit random (Crockford base32, XXXX-XXXX-XXXX), stored only as an HMAC, valid for
/// at most 24 hours, single-use by default, revocable, and audited. Repeated wrong codes from one PC are throttled.
/// This is separate from the LAN certificate verification code, which proves the server's identity, not the PC's.
/// </summary>
public sealed class DeviceEnrollmentService(GamingCafeDbContext db, SecretCodeHasher hasher)
{
    private const string Purpose = "device-enrollment";
    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; // Crockford: no I, L, O, U
    public const int MaxFailuresPer15Minutes = 5;

    public static string NormalizeCode(string? code)
    {
        var chars = (code ?? string.Empty).ToUpperInvariant().Where(char.IsLetterOrDigit)
            .Select(c => c switch { 'O' => '0', 'I' or 'L' => '1', _ => c }).ToArray();
        return new string(chars);
    }

    public static string NewCode()
    {
        Span<char> chars = stackalloc char[12];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        var raw = new string(chars);
        return $"{raw[..4]}-{raw[4..8]}-{raw[8..]}";
    }

    public async Task<EnrollmentCodeIssued> CreateAsync(Guid adminUserId, string? stationName, int validMinutes, int maxUses, CancellationToken ct = default)
    {
        if (validMinutes is < 5 or > 1440) throw new ArgumentException("An enrollment code is valid for 5 minutes to 24 hours.");
        if (maxUses is < 1 or > 20) throw new ArgumentException("An enrollment code can be used 1 to 20 times.");
        var name = string.IsNullOrWhiteSpace(stationName) ? null : stationName.Trim();
        if (name is { Length: > 100 }) throw new ArgumentException("The station name is too long.");
        var code = NewCode();
        var now = DateTime.UtcNow;
        var entity = new DeviceEnrollmentCode
        {
            Id = Guid.NewGuid(), CodeHash = hasher.Hash(Purpose, NormalizeCode(code)), StationName = name, CreatedByUserId = adminUserId,
            CreatedAtUtc = now, ExpiresAtUtc = now.AddMinutes(validMinutes), MaxUses = maxUses,
        };
        db.DeviceEnrollmentCodes.Add(entity);
        db.AuditLogs.Add(new AuditLog { UserId = adminUserId, Action = "DEVICE_ENROLLMENT_CODE_CREATED", TargetType = "DeviceEnrollmentCode", TargetId = entity.Id,
            Details = JsonSerializer.Serialize(new { stationName = name, validMinutes, maxUses }), OccurredAt = now });
        await db.SaveChangesAsync(ct);
        return new EnrollmentCodeIssued(entity.Id, code, name, entity.ExpiresAtUtc, maxUses);
    }

    public async Task<List<EnrollmentCodeView>> ListAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var rows = await db.DeviceEnrollmentCodes.AsNoTracking().OrderByDescending(c => c.CreatedAtUtc).Take(100).ToListAsync(ct);
        return rows.Select(c => new EnrollmentCodeView(c.Id, c.StationName, c.CreatedAtUtc, c.ExpiresAtUtc, c.MaxUses, c.UseCount,
            c.RevokedAtUtc != null ? "REVOKED" : c.UseCount >= c.MaxUses ? "USED" : c.ExpiresAtUtc <= now ? "EXPIRED" : "ACTIVE",
            c.LastUsedAtUtc, c.LastUsedDeviceId)).ToList();
    }

    public async Task<bool> RevokeAsync(Guid id, Guid adminUserId, CancellationToken ct = default)
    {
        var code = await db.DeviceEnrollmentCodes.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (code is null) return false;
        if (code.RevokedAtUtc == null)
        {
            code.RevokedAtUtc = DateTime.UtcNow;
            code.RevokedByUserId = adminUserId;
            db.AuditLogs.Add(new AuditLog { UserId = adminUserId, Action = "DEVICE_ENROLLMENT_CODE_REVOKED", TargetType = "DeviceEnrollmentCode", TargetId = id, OccurredAt = code.RevokedAtUtc.Value });
            await db.SaveChangesAsync(ct);
        }
        return true;
    }

    /// <summary>
    /// Consumes one use of a valid code for this device. Returns the code (issuer, station name) or null when the code is
    /// unknown, expired, used up, revoked, or this PC has failed too often (every failure is recorded as a security event).
    /// </summary>
    public async Task<DeviceEnrollmentCode?> RedeemAsync(string? code, Guid deviceId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var since = now.AddMinutes(-15);
        if (await db.SecurityEvents.CountAsync(e => e.DeviceId == deviceId && e.EventType == "ENROLLMENT_CODE_REJECTED" && e.OccurredAt > since, ct) >= MaxFailuresPer15Minutes)
        {
            await RecordAsync(deviceId, "ENROLLMENT_CODE_REJECTED", "DENIED", "Too many invalid enrollment codes from this PC; throttled.", ct);
            return null;
        }
        var normalized = NormalizeCode(code);
        var entity = normalized.Length == 12
            ? await db.DeviceEnrollmentCodes.FirstOrDefaultAsync(c => c.CodeHash == hasher.Hash(Purpose, normalized), ct)
            : null;
        if (entity is null || entity.RevokedAtUtc != null || entity.ExpiresAtUtc <= now || entity.UseCount >= entity.MaxUses)
        {
            await RecordAsync(deviceId, "ENROLLMENT_CODE_REJECTED", "FAILURE",
                entity is null ? "Unknown enrollment code." : entity.RevokedAtUtc != null ? "Revoked enrollment code." : entity.ExpiresAtUtc <= now ? "Expired enrollment code." : "Enrollment code already used.", ct);
            return null;
        }
        entity.UseCount++;
        entity.LastUsedAtUtc = now;
        entity.LastUsedDeviceId = deviceId;
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            // Another PC used the last remaining use at the same moment (UseCount is a concurrency token).
            db.ChangeTracker.Clear();
            await RecordAsync(deviceId, "ENROLLMENT_CODE_REJECTED", "FAILURE", "Enrollment code used concurrently by another PC.", ct);
            return null;
        }
        await RecordAsync(deviceId, "ENROLLMENT_CODE_ACCEPTED", "SUCCESS", $"Enrollment code {entity.Id} accepted.", ct);
        return entity;
    }

    private async Task RecordAsync(Guid deviceId, string type, string outcome, string details, CancellationToken ct)
    {
        db.SecurityEvents.Add(new SecurityEvent { DeviceId = deviceId, EventType = type, Outcome = outcome, Details = details, OccurredAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);
    }
}
