using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using GamingCafe.Api.Data;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;

namespace GamingCafe.Api.Repositories;

public class UserRepository : IUserRepository
{
    private readonly GamingCafeDbContext _db;
    public UserRepository(GamingCafeDbContext db) => _db = db;

    public async Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == id, ct);

    public async Task<User?> GetByUsernameAsync(string username, CancellationToken ct = default)
        => await _db.Users
            .AsNoTracking()
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Username.ToLower() == username.ToLower(), ct);

    public async Task<List<User>> GetAllAsync(CancellationToken ct = default)
        => await _db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .OrderBy(u => u.Username)
            .ToListAsync(ct);

    public async Task AddAsync(User user, CancellationToken ct = default)
    {
        await _db.Users.AddAsync(user, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(User user, CancellationToken ct = default)
    {
        if (!_db.Database.IsNpgsql())
        {
            var wasActive = await _db.Users.AsNoTracking()
                .Where(u => u.Id == user.Id)
                .Select(u => (bool?)u.IsActive)
                .FirstOrDefaultAsync(ct);
            if (wasActive.HasValue && wasActive.Value != user.IsActive)
                user.SecurityRevision++;
        }

        user.UpdatedAt = DateTime.UtcNow;
        _db.Users.Update(user);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(User user, CancellationToken ct = default)
    {
        _db.Users.Remove(user);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<string>> GetUserPermissionsAsync(Guid userId, CancellationToken ct = default)
    {
        var roleIds = await _db.UserRoles
            .Where(ur => ur.UserId == userId)
            .Select(ur => ur.RoleId)
            .ToListAsync(ct);

        return await _db.RolePermissions
            .Where(rp => roleIds.Contains(rp.RoleId))
            .Select(rp => rp.Permission!.Code)
            .Distinct()
            .ToListAsync(ct);
    }
}

public class DeviceRepository : IDeviceRepository
{
    private readonly GamingCafeDbContext _db;
    public DeviceRepository(GamingCafeDbContext db) => _db = db;

    public Task<bool> HasActiveCredentialAsync(Guid id, string thumbprint, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return _db.Devices.AnyAsync(device => device.Id == id &&
            device.RegistrationStatus == RegistrationStatuses.Approved &&
            device.Credentials.Any(credential => credential.CertificateThumbprint == thumbprint &&
                credential.CredentialStatus == CredentialStatuses.Active &&
                (credential.ExpiresAt == null || credential.ExpiresAt > now)), ct);
    }

    public async Task<Device?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.Devices
            .Include(d => d.Status)
            .Include(d => d.Credentials)
            .Include(d => d.NetworkInterfaces)
            .Include(d => d.ApprovedByUser)
            .FirstOrDefaultAsync(d => d.Id == id, ct);

    public async Task<Device?> GetByCodeAsync(string deviceCode, CancellationToken ct = default)
        => await _db.Devices
            .Include(d => d.Status)
            .Include(d => d.Credentials)
            .Include(d => d.NetworkInterfaces)
            .FirstOrDefaultAsync(d => d.DeviceCode.ToUpper() == deviceCode.ToUpper(), ct);

    public async Task<List<Device>> GetAllAsync(string? status = null, CancellationToken ct = default)
    {
        var query = _db.Devices
            .Include(d => d.Status)
            .Include(d => d.Credentials)
            .Include(d => d.NetworkInterfaces)
            .Include(d => d.ApprovedByUser)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(d => d.RegistrationStatus == status.ToUpper());
        }

        return await query.OrderByDescending(d => d.CreatedAt).ToListAsync(ct);
    }

    public async Task AddAsync(Device device, CancellationToken ct = default)
    {
        await _db.Devices.AddAsync(device, ct);
        if (device.Status != null)
        {
            await _db.DeviceStatuses.AddAsync(device.Status, ct);
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task UpdateAsync(Device device, CancellationToken ct = default)
    {
        device.UpdatedAt = DateTime.UtcNow;
        if (_db.Entry(device).State == EntityState.Detached)
            _db.Devices.Update(device);
        await _db.SaveChangesAsync(ct);
    }

    public async Task SaveEnrollmentReviewAsync(AuditLog auditLog, SecurityEvent? securityEvent, CancellationToken ct = default)
    {
        // GetByIdAsync tracks the device and its credentials in this context.
        // Save the review, including the audit records, in one EF transaction.
        _db.AuditLogs.Add(auditLog);
        if (securityEvent is not null)
            _db.SecurityEvents.Add(securityEvent);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<DeviceCredential?> GetCredentialByThumbprintAsync(string thumbprint, CancellationToken ct = default)
        => await _db.DeviceCredentials
            .Include(c => c.Device)
            .FirstOrDefaultAsync(c => c.CertificateThumbprint.ToUpper() == thumbprint.ToUpper(), ct);

    public async Task<DeviceCredential?> GetActiveCredentialByDeviceIdAsync(Guid deviceId, CancellationToken ct = default)
        => await _db.DeviceCredentials
            .Where(c => c.DeviceId == deviceId && c.CredentialStatus == "ACTIVE")
            .OrderByDescending(c => c.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public async Task AddCredentialAsync(DeviceCredential credential, CancellationToken ct = default)
    {
        await _db.DeviceCredentials.AddAsync(credential, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task UpdateCredentialAsync(DeviceCredential credential, CancellationToken ct = default)
    {
        _db.DeviceCredentials.Update(credential);
        await _db.SaveChangesAsync(ct);
    }

    public async Task UpdateDeviceStatusAsync(DeviceStatus status, CancellationToken ct = default)
    {
        status.UpdatedAt = DateTime.UtcNow;
        var existing = await _db.DeviceStatuses.FindAsync([status.DeviceId], ct);
        if (existing == null)
        {
            await _db.DeviceStatuses.AddAsync(status, ct);
        }
        else
        {
            var powerStateChanged = !string.Equals(existing.ReportedPowerState, status.ReportedPowerState,
                StringComparison.Ordinal);
            existing.LastSeenAt = status.LastSeenAt;
            existing.LastIpAddress = status.LastIpAddress;
            existing.ReportedPowerState = status.ReportedPowerState;
            existing.MaintenanceExpiresAtUtc = status.MaintenanceExpiresAtUtc;
            // A heartbeat refreshes liveness, not the time at which the device's power
            // state changed. Rewriting this on every heartbeat makes the dashboard imply
            // that a device changed state every few seconds.
            if (powerStateChanged)
                existing.LastStatusChangeAt = status.LastStatusChangeAt ?? DateTime.UtcNow;
            existing.UpdatedAt = DateTime.UtcNow;
            _db.DeviceStatuses.Update(existing);
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task AddHeartbeatAsync(DeviceHeartbeat heartbeat, CancellationToken ct = default)
    {
        await _db.DeviceHeartbeats.AddAsync(heartbeat, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task AddConnectionLogAsync(DeviceConnectionLog log, CancellationToken ct = default)
    {
        await _db.DeviceConnectionLogs.AddAsync(log, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task AddNetworkInterfacesAsync(IEnumerable<DeviceNetworkInterface> nics, CancellationToken ct = default)
    {
        // The macaddr column treats 02-00-..., 02:00:... and 0200... as the same address, so compare
        // in the canonical form the column reads back as. Otherwise a NIC stored at registration is
        // missed and re-inserted, the unique (device_id, mac_address) key fails and the whole
        // heartbeat is rejected. Malformed MACs are dropped instead of failing the heartbeat.
        var reported = nics
            .Where(n => n.DeviceId != Guid.Empty)
            .Select(n => (Nic: n, Mac: MacAddressFormat.Normalize(n.MacAddress)))
            .Where(x => x.Mac != null)
            .Select(x => { x.Nic.MacAddress = x.Mac!; return x.Nic; })
            .GroupBy(n => (n.DeviceId, n.MacAddress), new DeviceNicKeyComparer())
            .Select(group => group.Last())
            .ToList();
        if (reported.Count == 0)
            return;

        var deviceIds = reported.Select(n => n.DeviceId).Distinct().ToArray();
        var existingByKey = (await _db.DeviceNetworkInterfaces
                .Where(n => deviceIds.Contains(n.DeviceId))
                .ToListAsync(ct))
            .GroupBy(n => (n.DeviceId, MacAddressFormat.Normalize(n.MacAddress) ?? n.MacAddress), new DeviceNicKeyComparer())
            .ToDictionary(group => group.Key, group => group.First(), new DeviceNicKeyComparer());

        var primaryChanged = false;
        foreach (var deviceNics in reported.GroupBy(n => n.DeviceId))
        {
            var primary = deviceNics.FirstOrDefault(n => n.IsPrimary);
            if (primary == null)
                continue;

            foreach (var nic in deviceNics)
                nic.IsPrimary = nic == primary;

            var previous = existingByKey.Values.FirstOrDefault(n => n.DeviceId == primary.DeviceId && n.IsPrimary);
            if (previous != null && !string.Equals(previous.MacAddress, primary.MacAddress, StringComparison.OrdinalIgnoreCase))
            {
                previous.IsPrimary = false;
                primaryChanged = true;
            }
        }

        // PostgreSQL checks the partial unique index at each statement.
        if (primaryChanged)
            await _db.SaveChangesAsync(ct);

        foreach (var nic in reported)
        {
            existingByKey.TryGetValue((nic.DeviceId, nic.MacAddress), out var existing);

            if (existing != null)
            {
                existing.IpAddress = nic.IpAddress;
                existing.SubnetCidr = nic.SubnetCidr;
                existing.InterfaceName = nic.InterfaceName;
                existing.IsPrimary = nic.IsPrimary;
                existing.WolEnabled = nic.WolEnabled;
                existing.WolSupported = nic.WolSupported;
                existing.LastReportedAt = nic.LastReportedAt ?? DateTime.UtcNow;
            }
            else
            {
                await _db.DeviceNetworkInterfaces.AddAsync(nic, ct);
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    private static string NormalizeMac(string value) =>
        System.Net.NetworkInformation.PhysicalAddress.TryParse(value.Trim().ToUpperInvariant(), out var mac)
            ? string.Join(":", mac.GetAddressBytes().Select(b => b.ToString("X2")))
            : value.Trim();

    private sealed class DeviceNicKeyComparer : IEqualityComparer<(Guid DeviceId, string MacAddress)>
    {
        public bool Equals((Guid DeviceId, string MacAddress) x, (Guid DeviceId, string MacAddress) y) =>
            x.DeviceId == y.DeviceId && string.Equals(x.MacAddress, y.MacAddress, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((Guid DeviceId, string MacAddress) key) =>
            HashCode.Combine(key.DeviceId, StringComparer.OrdinalIgnoreCase.GetHashCode(key.MacAddress));
    }
}

/// <summary>Canonical MAC address text, matching how the PostgreSQL macaddr column is read back.</summary>
public static class MacAddressFormat
{
    /// <summary>Returns "AA:BB:CC:DD:EE:FF" for any common 6-byte format, or null if it is not a MAC address.</summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var hex = new string(value.Trim().Where(c => c is not (':' or '-' or '.')).ToArray());
        if (hex.Length != 12 || !hex.All(Uri.IsHexDigit))
            return null;
        return string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2).ToUpperInvariant()));
    }
}

public class CommandRepository : ICommandRepository
{
    private readonly GamingCafeDbContext _db;
    public CommandRepository(GamingCafeDbContext db) => _db = db;

    public async Task<DeviceCommand?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.DeviceCommands
            .Include(c => c.Device)
            .Include(c => c.RequestedByUser)
            .Include(c => c.CommandLogs)
            .FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<List<DeviceCommand>> GetByDeviceIdAsync(Guid deviceId, int limit = 50, CancellationToken ct = default)
        => await _db.DeviceCommands
            .Include(c => c.RequestedByUser)
            .Include(c => c.CommandLogs.Where(log => log.EventType == "ACKNOWLEDGED" && log.Details == DeviceCommandLog.AgentReceipt))
            .Where(c => c.DeviceId == deviceId)
            .OrderByDescending(c => c.RequestedAt)
            .Take(limit)
            .ToListAsync(ct);

    public async Task<List<DeviceCommand>> GetPendingCommandsForDeviceAsync(Guid deviceId, CancellationToken ct = default)
        => await _db.DeviceCommands
            .Where(c => c.DeviceId == deviceId && c.CompletionSessionId == null && c.CommandStatus == "PENDING" && c.ExpiresAt > DateTime.UtcNow)
            .OrderBy(c => c.RequestedAt)
            .ToListAsync(ct);

    public async Task<List<DeviceCommand>> GetUnresolvedCommandsForDeviceAsync(Guid deviceId, CancellationToken ct = default)
        => await _db.DeviceCommands
            .Where(c => c.DeviceId == deviceId && c.CompletionSessionId == null && c.CommandType != "WAKE" &&
                (c.CommandStatus == "PENDING" || c.CommandStatus == "DISPATCHED" ||
                 (c.CommandStatus == "ACKNOWLEDGED" && c.CompletedAt == null &&
                  c.CommandLogs.Any(log => log.EventType == "ACKNOWLEDGED" && log.Details == DeviceCommandLog.AgentReceipt))) &&
                c.ExpiresAt > DateTime.UtcNow)
            .OrderBy(c => c.RequestedAt)
            .ToListAsync(ct);

    public async Task AddCommandAsync(DeviceCommand command, CancellationToken ct = default)
    {
        await _db.DeviceCommands.AddAsync(command, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task AddPowerCommandReservationAsync(DeviceCommand command, DeviceCommandLog log, AuditLog auditLog, CancellationToken ct = default)
    {
        // A PostgreSQL transaction-scoped advisory lock serializes the two
        // competing business operations (start a paid session / reserve a
        // disruptive power command) without holding a process-local lock.
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, $"session-power:{command.DeviceId}", ct);
        var now = DateTime.UtcNow;
        await ExpireReservationsAsync(command.DeviceId, now, ct);
        var sessionExists = await _db.GamingSessions.AnyAsync(session => session.DeviceId == command.DeviceId &&
            (session.SessionStatus == "CREATED" || session.SessionStatus == "ACTIVE" || session.SessionStatus == "PAUSED"), ct);
        if (sessionExists)
            throw new InvalidOperationException("Power commands are disabled while a session is active or reserved.");

        var activePowerReservation = await _db.DeviceCommands.AnyAsync(existing => existing.DeviceId == command.DeviceId &&
            (existing.CommandType == "SHUTDOWN" || existing.CommandType == "RESTART" || existing.CommandType == "SLEEP" || existing.CommandType == "HIBERNATE") &&
            existing.ExpiresAt > now &&
            (existing.CommandStatus == "PENDING" || existing.CommandStatus == "DISPATCHED" || existing.CommandStatus == "ACKNOWLEDGED" || existing.CommandStatus == "SCHEDULED"), ct);
        if (activePowerReservation)
            throw new InvalidOperationException("A disruptive power command is already pending or in progress for this device.");

        _db.DeviceCommands.Add(command);
        _db.DeviceCommandLogs.Add(log);
        _db.AuditLogs.Add(auditLog);
        await _db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
    }

    public async Task<GamingCafe.Shared.DTOs.MaintenanceLeaseDto> AcquireMaintenanceLeaseAsync(
        Guid deviceId, Guid adminUserId, string purpose, int durationMinutes, CancellationToken ct = default)
    {
        if (adminUserId == Guid.Empty)
            throw new ArgumentException("A valid authenticated administrator is required.");
        if (string.IsNullOrWhiteSpace(purpose) || purpose.Trim().Length > 200)
            throw new ArgumentException("Maintenance lease purpose must be between 1 and 200 characters.");
        if (durationMinutes is < 1 or > 240)
            throw new ArgumentException("Maintenance lease duration must be between 1 and 240 minutes.");

        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, $"session-power:{deviceId}", ct);
        var now = DateTime.UtcNow;
        await ExpireReservationsAsync(deviceId, now, ct);

        var device = await _db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, ct)
            ?? throw new KeyNotFoundException("Target device was not found.");
        if (!string.Equals(device.RegistrationStatus, "APPROVED", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Maintenance lease requires an approved device.");

        var sessionExists = await _db.GamingSessions.AnyAsync(session => session.DeviceId == deviceId &&
            (session.SessionStatus == "CREATED" || session.SessionStatus == "ACTIVE" || session.SessionStatus == "PAUSED"), ct);
        if (sessionExists)
            throw new InvalidOperationException("Maintenance lease blocked because a gaming session is active, paused, or reserved.");

        var activePowerReservation = await _db.DeviceCommands.AnyAsync(existing => existing.DeviceId == deviceId &&
            (existing.CommandType == "SHUTDOWN" || existing.CommandType == "RESTART" || existing.CommandType == "SLEEP" || existing.CommandType == "HIBERNATE") &&
            existing.ExpiresAt > now &&
            (existing.CommandStatus == "PENDING" || existing.CommandStatus == "DISPATCHED" || existing.CommandStatus == "ACKNOWLEDGED" || existing.CommandStatus == "SCHEDULED"), ct);
        if (activePowerReservation)
            throw new InvalidOperationException("Cannot acquire maintenance lease while a disruptive power command is pending.");

        var trimmedPurpose = purpose.Trim();
        var expiresAt = now.AddMinutes(durationMinutes);
        var leaseId = Guid.NewGuid();

        var existingLeases = await _db.DeviceCommands
            .Where(c => c.DeviceId == deviceId && c.CommandType == "ENTER_MAINTENANCE" && c.CommandStatus == "SCHEDULED" && c.ExpiresAt > now)
            .ToListAsync(ct);
        foreach (var prev in existingLeases)
        {
            prev.CommandStatus = "CANCELLED";
            prev.CompletedAt = now;
            prev.ErrorMessage = "Superseded by renewed maintenance lease.";
        }

        var leaseCommand = new DeviceCommand
        {
            Id = leaseId,
            DeviceId = deviceId,
            RequestedBy = adminUserId,
            CommandType = "ENTER_MAINTENANCE",
            CommandStatus = "SCHEDULED",
            Reason = trimmedPurpose,
            RequestedAt = now,
            DispatchedAt = now,
            ExpiresAt = expiresAt,
            PayloadJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                leaseId,
                purpose = trimmedPurpose,
                expiresAtUtc = expiresAt
            })
        };

        device.IsMaintenance = true;
        device.MaintenanceReason = trimmedPurpose;
        device.MaintenanceUntilUtc = expiresAt;
        device.UpdatedAt = now;

        _db.DeviceCommands.Add(leaseCommand);
        _db.DeviceCommandLogs.Add(new DeviceCommandLog
        {
            CommandId = leaseId,
            EventType = "SCHEDULED",
            Details = $"Maintenance lease acquired: {trimmedPurpose}",
            EventTime = now
        });
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminUserId,
            Action = "MAINTENANCE_LEASE_ACQUIRED",
            TargetType = "Device",
            TargetId = deviceId,
            Details = System.Text.Json.JsonSerializer.Serialize(new { leaseId, purpose = trimmedPurpose, expiresAtUtc = expiresAt }),
            OccurredAt = now
        });

        await _db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return new GamingCafe.Shared.DTOs.MaintenanceLeaseDto(leaseId, deviceId, trimmedPurpose, expiresAt);
    }

    public async Task<bool> ReleaseMaintenanceLeaseAsync(Guid deviceId, Guid? leaseId, Guid adminUserId, CancellationToken ct = default)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, $"session-power:{deviceId}", ct);
        var now = DateTime.UtcNow;
        var device = await _db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, ct);
        if (device == null) return false;

        var query = _db.DeviceCommands.Where(c =>
            c.DeviceId == deviceId &&
            c.CommandType == "ENTER_MAINTENANCE" &&
            c.CommandStatus == "SCHEDULED");
        if (leaseId is Guid id && id != Guid.Empty)
            query = query.Where(c => c.Id == id);

        var leases = await query.ToListAsync(ct);
        foreach (var lease in leases)
        {
            lease.CommandStatus = "SUCCEEDED";
            lease.CompletedAt = now;
            _db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = lease.Id,
                EventType = "SUCCEEDED",
                Details = "Maintenance lease released cleanly.",
                EventTime = now
            });
        }

        device.IsMaintenance = false;
        device.MaintenanceReason = null;
        device.MaintenanceUntilUtc = null;
        device.UpdatedAt = now;

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminUserId,
            Action = "MAINTENANCE_LEASE_RELEASED",
            TargetType = "Device",
            TargetId = deviceId,
            Details = System.Text.Json.JsonSerializer.Serialize(new { leaseId, releasedCount = leases.Count }),
            OccurredAt = now
        });

        await _db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        return true;
    }

    private Task ExpireReservationsAsync(Guid deviceId, DateTime now, CancellationToken ct) =>
        ExpireDeviceReservationsAsync(_db, deviceId, now, ct);

    internal static async Task ExpireDeviceReservationsAsync(GamingCafeDbContext db, Guid deviceId, DateTime now, CancellationToken ct)
    {
        var reservations = await db.DeviceCommands.Where(command => command.DeviceId == deviceId &&
            command.ExpiresAt <= now && command.CompletedAt == null && (command.CommandStatus == "PENDING" || command.CommandStatus == "DISPATCHED" || command.CommandStatus == "ACKNOWLEDGED" || command.CommandStatus == "SCHEDULED"))
            .ToListAsync(ct);
        foreach (var reservation in reservations)
        {
            var neverDispatched = reservation.CommandStatus == "PENDING";
            var isLease = reservation.CommandType == "ENTER_MAINTENANCE" && reservation.CommandStatus == "SCHEDULED";
            reservation.CommandStatus = neverDispatched || isLease ? "EXPIRED" : "UNKNOWN";
            reservation.CompletedAt = now;
            reservation.ErrorMessage = isLease
                ? "Maintenance lease duration expired."
                : neverDispatched
                    ? "Command expired before dispatch."
                    : "Command was dispatched but its execution outcome was not confirmed before the deadline.";
            db.DeviceCommandLogs.Add(new DeviceCommandLog { CommandId = reservation.Id, EventType = reservation.CommandStatus,
                Details = reservation.ErrorMessage, EventTime = now });
        }

        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, ct);
        if (device != null && device.IsMaintenance && device.MaintenanceUntilUtc <= now)
        {
            device.IsMaintenance = false;
            device.MaintenanceReason = null;
            device.MaintenanceUntilUtc = null;
            device.UpdatedAt = now;
        }
    }

    public async Task<bool> MarkDispatchedAsync(DeviceCommand command, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (command.CommandStatus != "PENDING" || command.ExpiresAt <= now) return false;
        command.CommandStatus = "DISPATCHED";
        command.DispatchedAt = now;
        return await CompleteCommandAsync(command, new DeviceCommandLog
        {
            CommandId = command.Id,
            EventType = "DISPATCHED",
            Details = "Dispatch attempted for a pending command on reconnect",
            EventTime = command.DispatchedAt.Value
        }, ct);
    }

    public async Task<bool> CompleteCommandAsync(DeviceCommand command, DeviceCommandLog log, CancellationToken ct = default)
    {
        _db.DeviceCommandLogs.Add(log);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.Entry(log).State = EntityState.Detached;
            await _db.Entry(command).ReloadAsync(ct);
            return false;
        }
    }

    public async Task AddCommandLogAsync(DeviceCommandLog log, CancellationToken ct = default)
    {
        await _db.DeviceCommandLogs.AddAsync(log, ct);
        await _db.SaveChangesAsync(ct);
    }
}

public class LogRepository : ILogRepository
{
    private readonly GamingCafeDbContext _db;
    public LogRepository(GamingCafeDbContext db) => _db = db;

    public async Task AddAuditLogAsync(AuditLog log, CancellationToken ct = default)
    {
        await _db.AuditLogs.AddAsync(log, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<AuditLog>> GetAuditLogsAsync(int limit = 100, CancellationToken ct = default)
        => await QueryAuditLogsAsync(0, limit, null, null, null, null, null, ct);

    public async Task<List<AuditLog>> QueryAuditLogsAsync(
        int offset,
        int limit,
        string? action,
        string? targetType,
        string? search,
        DateTime? fromUtc,
        DateTime? toUtc,
        CancellationToken ct = default)
    {
        var query = _db.AuditLogs.AsNoTracking().Include(a => a.User).AsQueryable();
        if (!string.IsNullOrWhiteSpace(action))
        {
            var normalizedAction = action.Trim().ToLowerInvariant();
            query = query.Where(a => a.Action.ToLower().Contains(normalizedAction));
        }
        if (!string.IsNullOrWhiteSpace(targetType))
        {
            var normalizedTarget = targetType.Trim().ToLowerInvariant();
            query = query.Where(a => a.TargetType != null && a.TargetType.ToLower() == normalizedTarget);
        }
        if (!string.IsNullOrWhiteSpace(search) && !_db.Database.IsNpgsql())
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(a =>
                a.Action.ToLower().Contains(term) ||
                (a.TargetType != null && a.TargetType.ToLower().Contains(term)) ||
                (a.Details != null && a.Details.ToLower().Contains(term)) ||
                (a.User != null && a.User.Username.ToLower().Contains(term)));
        }
        if (fromUtc.HasValue)
        {
            var f = fromUtc.Value.Kind == DateTimeKind.Utc ? fromUtc.Value : fromUtc.Value.ToUniversalTime();
            query = query.Where(a => a.OccurredAt >= f);
        }
        if (toUtc.HasValue)
        {
            var t = toUtc.Value.Kind == DateTimeKind.Utc ? toUtc.Value : toUtc.Value.ToUniversalTime();
            query = query.Where(a => a.OccurredAt <= t);
        }

        var ordered = query
            .OrderByDescending(a => a.OccurredAt)
            .ThenByDescending(a => a.Id);

        if (!string.IsNullOrWhiteSpace(search) && _db.Database.IsNpgsql())
        {
            // AuditLog.Details is jsonb on PostgreSQL, where lower(jsonb) is unsupported; filter in memory after indexed SQL filters.
            var term = search.Trim();
            var candidates = await ordered
                .Take(Math.Max(2000, offset + limit))
                .ToListAsync(ct);
            return candidates
                .Where(a =>
                    a.Action.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    (a.TargetType != null && a.TargetType.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (a.Details != null && a.Details.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (a.User != null && a.User.Username.Contains(term, StringComparison.OrdinalIgnoreCase)))
                .Skip(offset)
                .Take(limit)
                .ToList();
        }

        return await ordered
            .Skip(offset)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task AddSecurityEventAsync(SecurityEvent securityEvent, CancellationToken ct = default)
    {
        await _db.SecurityEvents.AddAsync(securityEvent, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<SecurityEvent>> GetSecurityEventsAsync(int limit = 100, CancellationToken ct = default, Guid? branchId = null)
        => await _db.SecurityEvents
            .Include(s => s.Device)
            .Where(s => !branchId.HasValue || (s.Device != null && s.Device.BranchId == branchId.Value))
            .OrderByDescending(s => s.OccurredAt)
            .Take(limit)
            .ToListAsync(ct);

    public async Task AddAgentLogsAsync(IEnumerable<AgentLog> logs, CancellationToken ct = default)
    {
        await _db.AgentLogs.AddRangeAsync(logs, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<AgentLog>> GetAgentLogsByDeviceIdAsync(Guid deviceId, int limit = 100, CancellationToken ct = default)
        => await _db.AgentLogs
            .Where(a => a.DeviceId == deviceId)
            .OrderByDescending(a => a.OccurredAt)
            .Take(limit)
            .ToListAsync(ct);
}

public class SystemSettingsRepository : ISystemSettingsRepository
{
    private readonly GamingCafeDbContext _db;
    public SystemSettingsRepository(GamingCafeDbContext db) => _db = db;

    public async Task<string?> GetSettingValueAsync(string key, CancellationToken ct = default)
    {
        var setting = await _db.SystemSettings.FindAsync([key], ct);
        return setting?.SettingValue;
    }

    public async Task SetSettingValueAsync(string key, string jsonValue, Guid? updatedBy = null, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        if (_db.Database.IsNpgsql())
        {
            await _db.Database.ExecuteSqlRawAsync("""
                INSERT INTO system_settings (setting_key, setting_value, updated_by, updated_at)
                VALUES ({0}, CAST({1} AS jsonb), {2}, {3})
                ON CONFLICT (setting_key) DO UPDATE SET
                    setting_value = EXCLUDED.setting_value,
                    updated_by = EXCLUDED.updated_by,
                    updated_at = EXCLUDED.updated_at
                """, [key, jsonValue, new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid, Value = (object?)updatedBy ?? DBNull.Value }, now], ct);
            var tracked = _db.ChangeTracker.Entries<SystemSetting>()
                .FirstOrDefault(e => e.Entity.SettingKey == key);
            if (tracked != null)
            {
                tracked.Entity.SettingValue = jsonValue;
                tracked.Entity.UpdatedBy = updatedBy;
                tracked.Entity.UpdatedAt = now;
                tracked.State = EntityState.Unchanged;
            }
            return;
        }

        var existing = await _db.SystemSettings.FindAsync([key], ct);
        if (existing == null)
        {
            var added = await _db.SystemSettings.AddAsync(new SystemSetting
            {
                SettingKey = key,
                SettingValue = jsonValue,
                UpdatedBy = updatedBy,
                UpdatedAt = now
            }, ct);
            try
            {
                await _db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Another writer inserted the same key first: drop our insert and update the row it created.
                added.State = EntityState.Detached;
                existing = await _db.SystemSettings.FindAsync([key], ct)
                    ?? throw new InvalidOperationException($"Setting '{key}' could not be saved.", ex);
            }
        }
        existing.SettingValue = jsonValue;
        existing.UpdatedBy = updatedBy;
        existing.UpdatedAt = now;
        _db.SystemSettings.Update(existing);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<Dictionary<string, string>> GetAllSettingsAsync(CancellationToken ct = default)
        => await _db.SystemSettings
            .ToDictionaryAsync(s => s.SettingKey, s => s.SettingValue, ct);
}

public class SessionRepository : ISessionRepository
{
    private readonly GamingCafeDbContext _db;
    public SessionRepository(GamingCafeDbContext db) => _db = db;
    public bool HasActiveTransaction => _db.Database.CurrentTransaction != null;

    public async Task<GamingSession?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.GamingSessions
            .Include(s => s.Device)
            .Include(s => s.Package)
            .Include(s => s.CreatedByUser)
            .Include(s => s.ExtensionRequests)
            .Include(s => s.Transactions)
            .Include(s => s.Invoices)
            .Include(s => s.Payments)
            .FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<GamingSession?> GetActiveSessionForDeviceAsync(Guid deviceId, CancellationToken ct = default)
        => await _db.GamingSessions
            .AsNoTracking()
            .Include(s => s.Device)
            .Include(s => s.Package)
            .Include(s => s.CreatedByUser)
            .FirstOrDefaultAsync(s => s.DeviceId == deviceId && (s.SessionStatus == "CREATED" || s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED"), ct);

    public async Task<List<GamingSession>> GetAllSessionsAsync(string? status = null, int limit = 100, CancellationToken ct = default)
    {
        var query = _db.GamingSessions
            .Include(s => s.Device)
            .Include(s => s.Package)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            query = query.Where(s => s.SessionStatus == status.ToUpper());
        }

        return await query
            .OrderByDescending(s => s.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<List<GamingSession>> GetActiveSessionsAsync(CancellationToken ct = default)
        => await _db.GamingSessions
            .Include(s => s.Device)
            .Include(s => s.Package)
            .Where(s => s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED")
            .ToListAsync(ct);

    public Task<Guid?> GetAssignedDeviceForStationAsync(Guid stationId, CancellationToken ct = default)
        => _db.Stations.Where(station => station.Id == stationId && station.IsActive)
            .Select(station => station.DeviceId).SingleOrDefaultAsync(ct);

    public async Task CreateSessionAsync(GamingSession session, AuditLog auditLog, CancellationToken ct = default)
    {
        await SaveSessionAsync(session, auditLog, ct);
    }

    public async Task CreateSessionWithPowerCommandGuardAsync(GamingSession session, AuditLog auditLog, CancellationToken ct = default)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, $"session-power:{session.DeviceId}", ct);
        var now = DateTime.UtcNow;
        await CommandRepository.ExpireDeviceReservationsAsync(_db, session.DeviceId, now, ct);
        var reservation = await _db.DeviceCommands.AnyAsync(command => command.DeviceId == session.DeviceId &&
            command.ExpiresAt > now &&
            (((command.CommandType == "SHUTDOWN" || command.CommandType == "RESTART" || command.CommandType == "SLEEP" || command.CommandType == "HIBERNATE") &&
              (command.CommandStatus == "PENDING" || command.CommandStatus == "DISPATCHED" || command.CommandStatus == "ACKNOWLEDGED" ||
               command.CommandStatus == "SCHEDULED" || command.CommandStatus == "UNKNOWN")) ||
             (command.CommandType == "ENTER_MAINTENANCE" && command.CommandStatus == "SCHEDULED")), ct);
        if (reservation)
            throw new InvalidOperationException("A disruptive power command or active maintenance lease is reserved for this PC; wait for its completion before starting a session.");
        // Reservations: serialized with bookings and extensions of this station, checked before anything is written.
        await GamingCafe.Api.Services.StationOccupancyGuard.LockAsync(_db, session.DeviceId, ct);
        await GamingCafe.Api.Services.StationOccupancyGuard.EnsureSessionFitsAsync(_db, session.DeviceId, session.CustomerId,
            session.StartTimeUtc ?? now, session.EndTimeUtc ?? now, ct);
        await SaveSessionAsync(session, auditLog, ct);
        if (transaction != null) await transaction.CommitAsync(ct);
    }

    private async Task SaveSessionAsync(GamingSession session, AuditLog auditLog, CancellationToken ct)
    {
        _db.GamingSessions.Add(session);
        _db.AuditLogs.Add(auditLog);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException("The quote was used by another session at the same time. Create a new quote.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "uq_single_active_session_per_device" or "uq_single_active_session_per_station"
        })
        {
            throw new SessionConflictException("This PC or station already has an active or paused session.", ex);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.CheckViolation,
            ConstraintName: "ck_gaming_sessions_current_station"
        })
        {
            throw new InvalidOperationException("Select an active station with the approved device assigned.", ex);
        }
    }

    public async Task SaveDiscountAsync(GamingSession session, SessionInvoice invoice, SessionEvent sessionEvent, AuditLog audit, CancellationToken ct = default)
    {
        _db.Entry(session).State = EntityState.Modified;
        _db.Entry(invoice).State = EntityState.Modified;
        _db.SessionEvents.Add(sessionEvent);
        _db.AuditLogs.Add(audit);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException ex) { throw new InvalidOperationException("The session or invoice changed (for example a payment was recorded); refresh and retry the discount.", ex); }
    }

    public async Task AddQuoteAsync(PricingQuote quote, CancellationToken ct = default)
    {
        _db.PricingQuotes.Add(quote);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<PricingQuote?> GetQuoteByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.PricingQuotes.FirstOrDefaultAsync(q => q.Id == id, ct);

    public async Task UpdateSessionAsync(GamingSession session, CancellationToken ct = default)
    {
        _db.GamingSessions.Update(session);
        await _db.SaveChangesAsync(ct);
    }

    public async Task SaveLifecycleAsync(GamingSession session, SessionEvent sessionEvent, AuditLog? audit, CancellationToken ct = default)
    {
        // Resuming moves the end later by the pause length: it must not run into a booking made while the session was paused.
        await using var occupancy = sessionEvent.EventType == "SESSION_RESUMED"
            ? await DeviceWriteTransaction.BeginAsync(_db, GamingCafe.Api.Services.StationOccupancyGuard.LockKey(session.DeviceId), ct)
            : null;
        if (sessionEvent.EventType == "SESSION_RESUMED")
        {
            try { await GamingCafe.Api.Services.StationOccupancyGuard.EnsureExtendedEndFitsAsync(_db, session, DateTime.UtcNow, ct); }
            catch (SessionConflictException ex)
            {
                throw new SessionConflictException("The session cannot resume here: " + ex.Message.Replace("The extension was rejected and nothing was charged.", "Transfer the session to another station or reschedule the booking."), ex);
            }
        }
        _db.SessionEvents.Add(sessionEvent);
        if (audit != null) _db.AuditLogs.Add(audit);

        try { await SaveLifecycleChangesAsync(session, sessionEvent, ct); }
        catch (DbUpdateConcurrencyException ex)
        {
            // Remove this failed write so a timer batch can continue with other sessions.
            _db.Entry(sessionEvent).State = EntityState.Detached;
            if (audit != null) _db.Entry(audit).State = EntityState.Detached;
            _db.Entry(session).State = EntityState.Detached;
            throw new SessionConflictException("The session changed. Refresh its state and retry.", ex);
        }
        if (occupancy != null) await occupancy.CommitAsync(ct);
    }

    public async Task SaveExtensionAsync(GamingSession session, SessionExtensionRequest? request, SessionInvoice invoice, SessionEvent sessionEvent, AuditLog audit, CancellationToken ct = default)
    {
        // Serialized with bookings of this station: the new end is re-checked under the lock, before anything is charged.
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, GamingCafe.Api.Services.StationOccupancyGuard.LockKey(session.DeviceId), ct);
        await GamingCafe.Api.Services.StationOccupancyGuard.EnsureExtendedEndFitsAsync(_db, session, DateTime.UtcNow, ct);
        _db.Entry(session).State = EntityState.Modified;
        if (request != null) _db.Entry(request).State = EntityState.Modified;
        _db.SessionInvoices.Add(invoice);
        _db.SessionEvents.Add(sessionEvent);
        _db.AuditLogs.Add(audit);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException ex) { throw new SessionConflictException("The session or extension request changed; refresh and retry.", ex); }
        if (transaction != null) await transaction.CommitAsync(ct);
    }

    public async Task SaveCancellationAsync(GamingSession session, IReadOnlyCollection<SessionInvoice> invoices, SessionEvent sessionEvent, AuditLog audit, CancellationToken ct = default)
    {
        _db.Entry(session).State = EntityState.Modified;
        foreach (var invoice in invoices) _db.Entry(invoice).State = EntityState.Modified;
        _db.SessionEvents.Add(sessionEvent);
        _db.AuditLogs.Add(audit);
        try { await SaveLifecycleChangesAsync(session, sessionEvent, ct); }
        catch (DbUpdateConcurrencyException ex) { throw new SessionConflictException("Session or billing changed; refresh and retry cancellation.", ex); }
    }

    /// <summary>
    /// M02: composes the session's single final invoice in the completion transaction, so the completion
    /// record, the final invoice and its lines commit or roll back together. A session that fails a
    /// billing validation still completes; the reasons are audited and the final invoice can be created
    /// later through the finalization API once the data is corrected.
    /// </summary>
    private async Task AddFinalInvoiceAsync(GamingSession session, SessionInvoiceFinalization finalization, DateTime now, CancellationToken ct)
    {
        var invoices = await _db.SessionInvoices.AsNoTracking().Where(i => i.SessionId == session.Id).ToListAsync(ct);
        var composition = GamingCafe.Api.Services.FinalInvoiceComposer.Compose(
            session, finalization, invoices, now, finalization.ActorUserId, SessionFinalInvoice.SourceSessionCompletion);
        if (composition.Invoice is { } finalInvoice)
        {
            _db.SessionFinalInvoices.Add(finalInvoice);
            return;
        }
        // System action: the actor goes into the details, so the audit row can never block completion.
        _db.AuditLogs.Add(new AuditLog
        {
            Action = "FINAL_INVOICE_DEFERRED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { actorUserId = finalization.ActorUserId, reasons = composition.Errors }),
            OccurredAt = now
        });
    }

    private async Task SaveLifecycleChangesAsync(GamingSession session, SessionEvent sessionEvent, CancellationToken ct)
    {
        var reason = sessionEvent.EventType switch
        {
            "SESSION_TERMINATED" => "Session completed",
            "SESSION_CANCELLED" => "Session cancelled",
            "SESSION_EXPIRED" => "Session duration expired",
            _ => null
        };
        if (reason is null)
        {
            await _db.SaveChangesAsync(ct);
            return;
        }

        // Keyed HTTP requests already own a transaction. The completed session
        // update also locks the device watermark until this transaction commits.
        var postgres = _db.Database.IsNpgsql();
        await using var transaction = postgres && _db.Database.CurrentTransaction is null
            ? await _db.Database.BeginTransactionAsync(ct) : null;
        await _db.SaveChangesAsync(ct);
        var revision = postgres
            ? await _db.Database.SqlQuery<long>($"""
                SELECT revision AS "Value" FROM device_session_revisions WHERE device_id = {session.DeviceId}
                """).SingleAsync(ct)
            : 0;
        var now = DateTime.UtcNow;
        var command = new DeviceCommand
        {
            DeviceId = session.DeviceId,
            RequestedBy = sessionEvent.TriggeredByUserId ?? session.CreatedByUserId,
            CommandType = "LOCK",
            CommandStatus = "PENDING",
            Reason = reason,
            RequestedAt = now,
            ExpiresAt = now.AddHours(24),
            ErrorMessage = "Waiting for an eligible Agent connection.",
            CompletionSessionId = session.Id,
            CompletionDeviceRevision = revision,
            CompletionNextAttemptUtc = now
        };
        command.CommandLogs.Add(new DeviceCommandLog
        {
            CommandId = command.Id, EventType = "CREATED", Details = "Session completion lock queued.", EventTime = now
        });
        _db.DeviceCommands.Add(command);
        // The terminal write already owns the session row. Invoice issuance
        // through an extension also updates that row, so membership is stable
        // here without locking invoices or reading mutable settlement totals.
        var invoiceIds = await _db.SessionInvoices.Where(invoice => invoice.SessionId == session.Id)
            .OrderBy(invoice => invoice.Id).Select(invoice => invoice.Id).ToArrayAsync(ct);
        var completionReason = reason;
        if (sessionEvent.EventType is "SESSION_TERMINATED" or "SESSION_CANCELLED" &&
            sessionEvent.EventData is { } payload)
        {
            using var details = JsonDocument.Parse(payload);
            if (details.RootElement.TryGetProperty("reason", out var value) && value.ValueKind == JsonValueKind.String)
                completionReason = value.GetString() ?? reason;
        }
        var finalization = new SessionInvoiceFinalization
        {
            SessionId = session.Id,
            SessionEventId = sessionEvent.Id,
            TerminalStatus = session.SessionStatus,
            Reason = completionReason,
            CompletedAtUtc = session.ActualEndTimeUtc!.Value,
            FinalizedAtUtc = now,
            InvoiceIds = invoiceIds,
            ActorUserId = sessionEvent.TriggeredByUserId,
            CorrelationId = command.Id
        };
        _db.Set<SessionInvoiceFinalization>().Add(finalization);
        if (session.SessionStatus == SessionStatuses.Completed)
            await AddFinalInvoiceAsync(session, finalization, now, ct);
        await _db.SaveChangesAsync(ct);
        if (transaction is not null)
            await transaction.CommitAsync(ct);
    }

    public async Task<List<SessionPackage>> GetActivePackagesAsync(CancellationToken ct = default)
        => await _db.SessionPackages.Where(p => p.IsActive).OrderBy(p => p.DurationMinutes).ToListAsync(ct);

    public async Task<SessionPackage?> GetPackageByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.SessionPackages.FirstOrDefaultAsync(p => p.Id == id, ct);

    /// <summary>Only the rate explicitly marked as default is used; there is no fallback to another rate.</summary>
    public async Task<SessionRate?> GetDefaultRateAsync(CancellationToken ct = default)
        => await _db.SessionRates.FirstOrDefaultAsync(r => r.IsDefault && r.IsActive, ct);

    public async Task<SessionRate?> GetRateByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.SessionRates.FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<List<SessionRate>> GetActiveRatesAsync(CancellationToken ct = default)
        => await _db.SessionRates.Where(r => r.IsActive).OrderBy(r => r.Name).ToListAsync(ct);

    public async Task<SessionExtensionRequest?> GetExtensionRequestByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.SessionExtensionRequests
            .Include(e => e.Session)
            .Include(e => e.Device)
            .FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task<List<SessionExtensionRequest>> GetPendingExtensionRequestsAsync(CancellationToken ct = default)
        => await _db.SessionExtensionRequests
            .Include(e => e.Session)
            .Include(e => e.Device)
            .Where(e => e.RequestStatus == "PENDING")
            .OrderByDescending(e => e.RequestedAt)
            .ToListAsync(ct);

    public async Task AddExtensionRequestAsync(GamingSession session, SessionExtensionRequest request, CancellationToken ct = default)
    {
        // A request that could never be approved (a reservation follows) is refused at once instead of waiting for staff.
        // Approval re-checks under the lock (SaveExtensionAsync), so a booking made in between still wins.
        var limit = await GamingCafe.Api.Services.StationOccupancyGuard.GetExtensionLimitAsync(_db, session, DateTime.UtcNow, ct);
        if (request.RequestedDurationMinutes > limit.MaxAdditionalMinutes)
            throw new SessionConflictException(limit.Restriction ?? "This session cannot be extended by that much.");
        // Persist the request with the session's optimistic concurrency check.
        _db.Entry(session).Property(s => s.UpdatedAt).IsModified = true;
        _db.SessionExtensionRequests.Add(request);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException ex) { throw new SessionConflictException("The session changed before the extension was requested.", ex); }
    }

    public async Task UpdateExtensionRequestAsync(SessionExtensionRequest request, CancellationToken ct = default)
    {
        _db.SessionExtensionRequests.Update(request);
        await _db.SaveChangesAsync(ct);
    }

    public async Task RejectExtensionRequestAsync(SessionExtensionRequest request, AuditLog audit, CancellationToken ct = default)
    {
        _db.Entry(request).State = EntityState.Modified;
        _db.AuditLogs.Add(audit);
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException ex) { throw new SessionConflictException("The extension request was already reviewed.", ex); }
    }

    public async Task AddTransactionAsync(SessionTransaction transaction, CancellationToken ct = default)
    {
        if (!_db.Database.IsRelational())
        {
            await _db.SessionTransactions.AddAsync(transaction, ct);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task<List<SessionTransaction>> GetTransactionsForSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        if (_db.Database.IsRelational())
        {
            return await _db.SessionTransactions
                .AsNoTracking()
                .Where(t => t.SessionId == sessionId)
                .OrderBy(t => t.CreatedAt)
                .ToListAsync(ct);
        }

        return await _db.SessionPayments
            .Where(p => p.SessionId == sessionId)
            .OrderBy(p => p.CreatedAt)
            .Select(p => new SessionTransaction
            {
                Id = p.Id,
                SessionId = p.SessionId,
                TransactionType = p.PaymentType,
                Amount = p.Amount,
                Currency = p.Currency,
                PaymentStatus = p.PaymentStatus,
                PaymentMethod = p.PaymentMethod,
                ReferenceId = p.PaymentReference,
                IdempotencyKey = p.IdempotencyKey,
                ProcessedByUserId = p.RecordedByUserId,
                CreatedAt = p.CreatedAt
            })
            .ToListAsync(ct);
    }

    public async Task<SessionTransaction?> GetTransactionByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
        => await _db.SessionTransactions
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.IdempotencyKey == idempotencyKey, ct);

    public async Task RecordSessionEventAsync(SessionEvent sessionEvent, CancellationToken ct = default)
    {
        await _db.SessionEvents.AddAsync(sessionEvent, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<List<SessionEvent>> GetEventsForSessionAsync(Guid sessionId, CancellationToken ct = default)
        => await _db.SessionEvents
            .Where(e => e.SessionId == sessionId)
            .OrderBy(e => e.OccurredAt)
            .ThenBy(e => e.Id)
            .ToListAsync(ct);

    public async Task<SessionInvoice> CreateInvoiceAsync(SessionInvoice invoice, CancellationToken ct = default)
    {
        await _db.SessionInvoices.AddAsync(invoice, ct);
        await _db.SaveChangesAsync(ct);
        return invoice;
    }

    public async Task<SessionInvoice?> GetInvoiceByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.SessionInvoices
            .Include(i => i.Payments)
            .FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<List<SessionInvoice>> GetInvoicesForSessionAsync(Guid sessionId, CancellationToken ct = default)
        => await _db.SessionInvoices
            .Include(i => i.Payments)
            .Where(i => i.SessionId == sessionId)
            .OrderBy(i => i.CreatedAtUtc)
            .ToListAsync(ct);

    public async Task UpdateInvoiceAsync(SessionInvoice invoice, CancellationToken ct = default)
    {
        _db.SessionInvoices.Update(invoice);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<SessionPayment> AddPaymentAsync(SessionPayment payment, CancellationToken ct = default)
    {
        await _db.SessionPayments.AddAsync(payment, ct);
        await _db.SaveChangesAsync(ct);
        return payment;
    }

    public async Task<List<SessionPayment>> GetPaymentsForInvoiceAsync(Guid invoiceId, CancellationToken ct = default)
        => await _db.SessionPayments
            .Where(p => p.InvoiceId == invoiceId)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

    public async Task<List<SessionPayment>> GetPaymentsForSessionAsync(Guid sessionId, CancellationToken ct = default)
        => await _db.SessionPayments
            .Where(p => p.SessionId == sessionId)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

    public async Task<SessionPayment?> GetPaymentByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default)
        => await _db.SessionPayments
            .FirstOrDefaultAsync(p => p.IdempotencyKey == idempotencyKey, ct);

    public async Task<Customer?> GetCustomerByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.Customers
            .FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<Customer?> GetCustomerByPhoneAsync(string phone, CancellationToken ct = default)
        => await _db.Customers
            .FirstOrDefaultAsync(c => c.Phone == phone, ct);

    public async Task<Customer> CreateCustomerAsync(Customer customer, CancellationToken ct = default)
    {
        await _db.Customers.AddAsync(customer, ct);
        await _db.SaveChangesAsync(ct);
        return customer;
    }
}
