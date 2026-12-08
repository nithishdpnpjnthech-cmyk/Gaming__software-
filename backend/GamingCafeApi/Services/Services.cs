using System.Security.Cryptography.X509Certificates;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Api.Services;

public interface IAuthService
{
    Task<(string Token, User User, List<string> Roles, List<string> Permissions)?> LoginUserAsync(string username, string password, CancellationToken ct = default);
    Task<DeviceAuthChallengeResponseDto?> CreateDeviceChallengeAsync(DeviceAuthChallengeRequestDto request, CancellationToken ct = default);
    Task<DeviceAuthResponseDto?> AuthenticateDeviceAsync(DeviceAuthRequestDto request, CancellationToken ct = default);
}

public class AuthService : IAuthService
{
    private readonly IUserRepository _userRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly ILogRepository _logRepo;
    private readonly IJwtTokenService _jwtService;
    private readonly TimeProvider _clock;

    // Challenge cache: Key = DeviceId, Value = (Challenge, Expiry)
    private static readonly ConcurrentDictionary<Guid, (string Challenge, string Thumbprint, DateTime Expiry)> _challenges = new();

    public AuthService(
        IUserRepository userRepo,
        IDeviceRepository deviceRepo,
        ILogRepository logRepo,
        IJwtTokenService jwtService,
        TimeProvider? clock = null)
    {
        _userRepo = userRepo;
        _deviceRepo = deviceRepo;
        _logRepo = logRepo;
        _jwtService = jwtService;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<(string Token, User User, List<string> Roles, List<string> Permissions)?> LoginUserAsync(
        string username, string password, CancellationToken ct = default)
    {
        var user = await _userRepo.GetByUsernameAsync(username, ct);
        if (user == null || !user.IsActive)
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                EventType = "USER_LOGIN_FAILED",
                Outcome = "FAILURE",
                Details = $"Failed login attempt for user: {username}"
            }, ct);
            return null;
        }

        bool verified = BCrypt.Net.BCrypt.Verify(password, user.PasswordHash);
        if (!verified)
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                EventType = "USER_LOGIN_INVALID_PASSWORD",
                Outcome = "FAILURE",
                Details = $"Invalid password attempt for user: {username}"
            }, ct);
            return null;
        }

        var roles = user.UserRoles.Select(ur => ur.Role?.Code ?? "").Where(c => !string.IsNullOrEmpty(c)).ToList();
        var permissions = await _userRepo.GetUserPermissionsAsync(user.Id, ct);

        var token = _jwtService.GenerateUserToken(user, roles, permissions);

        await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                EventType = "USER_LOGIN_SUCCESS",
                Outcome = "SUCCESS",
                Details = $"User logged in: {username}"
            }, ct);

        return (token, user, roles, permissions);
    }

    public async Task<DeviceAuthChallengeResponseDto?> CreateDeviceChallengeAsync(DeviceAuthChallengeRequestDto request, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(request.DeviceId, ct);
        if (device == null || device.RegistrationStatus != RegistrationStatuses.Approved
            || !string.Equals(device.DeviceCode, request.DeviceCode, StringComparison.OrdinalIgnoreCase))
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = device?.Id,
                EventType = "DEVICE_CHALLENGE_REJECTED",
                Outcome = "DENIED",
                Details = $"Device {request.DeviceId} not found or not approved (status: {device?.RegistrationStatus ?? "NOT_FOUND"})"
            }, ct);
            return null;
        }

        var credential = await _deviceRepo.GetCredentialByThumbprintAsync(request.CertificateThumbprint, ct);
        if (credential == null || credential.DeviceId != device.Id || credential.CredentialStatus != CredentialStatuses.Active ||
            credential.ExpiresAt <= _clock.GetUtcNow().UtcDateTime)
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = request.DeviceId,
                EventType = "DEVICE_CHALLENGE_INVALID_CREDENTIAL",
                Outcome = "DENIED",
                Details = "The credential is inactive, expired, or bound to a different device."
            }, ct);
            return null;
        }

        byte[] challengeBytes = RandomNumberGenerator.GetBytes(32);
        string challengeHex = Convert.ToHexString(challengeBytes);
        var now = _clock.GetUtcNow().UtcDateTime;
        var expiry = now.AddMinutes(5);
        foreach (var pending in _challenges)
        {
            if (pending.Value.Expiry <= now)
                _challenges.TryRemove(pending);
        }

        _challenges[device.Id] = (challengeHex, credential.CertificateThumbprint, expiry);

        return new DeviceAuthChallengeResponseDto
        {
            Challenge = challengeHex,
            ExpiresAtUtc = expiry
        };
    }

    public async Task<DeviceAuthResponseDto?> AuthenticateDeviceAsync(DeviceAuthRequestDto request, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(request.DeviceId, ct);
        if (device == null || device.RegistrationStatus != RegistrationStatuses.Approved
            || !string.Equals(device.DeviceCode, request.DeviceCode, StringComparison.OrdinalIgnoreCase))
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = device?.Id,
                EventType = "DEVICE_AUTH_REJECTED",
                Outcome = "DENIED",
                Details = $"Device {request.DeviceId} not approved"
            }, ct);
            return null;
        }

        var credential = await _deviceRepo.GetCredentialByThumbprintAsync(request.CertificateThumbprint, ct);
        if (credential == null || credential.DeviceId != device.Id || credential.CredentialStatus != CredentialStatuses.Active)
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = request.DeviceId,
                EventType = "DEVICE_AUTH_REVOKED_OR_INACTIVE",
                Outcome = "DENIED",
                Details = $"Device credential inactive or revoked for {device.DeviceCode}"
            }, ct);
            return null;
        }

        if (credential.ExpiresAt.HasValue && credential.ExpiresAt.Value < DateTime.UtcNow)
        {
            credential.CredentialStatus = CredentialStatuses.Expired;
            await _deviceRepo.UpdateCredentialAsync(credential, ct);

            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = request.DeviceId,
                EventType = "DEVICE_AUTH_EXPIRED",
                Outcome = "DENIED",
                Details = $"Device credential expired for {device.DeviceCode}"
            }, ct);
            return null;
        }

        // Validate Challenge
        if (!_challenges.TryGetValue(device.Id, out var cached) ||
            cached.Expiry <= _clock.GetUtcNow().UtcDateTime ||
            !string.Equals(cached.Thumbprint, credential.CertificateThumbprint, StringComparison.Ordinal) ||
            !string.Equals(cached.Challenge, request.Challenge, StringComparison.Ordinal) ||
            !_challenges.TryRemove(new KeyValuePair<Guid, (string, string, DateTime)>(device.Id, cached)))
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = request.DeviceId,
                EventType = "DEVICE_AUTH_INVALID_CHALLENGE",
                Outcome = "FAILURE",
                Details = "Challenge expired or invalid"
            }, ct);
            return null;
        }

        // Validate Signature
        bool signatureValid = VerifyChallengeSignature(request, credential.CertificateThumbprint);
        if (!signatureValid)
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = request.DeviceId,
                EventType = "DEVICE_AUTH_SIGNATURE_MISMATCH",
                Outcome = "FAILURE",
                Details = $"Cryptographic signature verification failed for device {device.DeviceCode}"
            }, ct);
            return null;
        }

        string token = _jwtService.GenerateDeviceToken(device, credential.CertificateThumbprint);

        await _logRepo.AddSecurityEventAsync(new SecurityEvent
        {
            DeviceId = device.Id,
            EventType = "DEVICE_AUTH_SUCCESS",
            Outcome = "SUCCESS",
            Details = $"Device authenticated successfully: {device.DeviceCode}"
        }, ct);

        return new DeviceAuthResponseDto
        {
            AccessToken = token,
            DeviceId = device.Id,
            DeviceCode = device.DeviceCode,
            ExpiresInSeconds = 3600,
            TokenType = "Bearer"
        };
    }

    private static bool VerifyChallengeSignature(DeviceAuthRequestDto request, string thumbprint)
    {
        if (request.CertificateBase64 is not { Length: > 0 and <= 8192 } ||
            request.ChallengeSignature is not { Length: > 0 and <= 2048 } ||
            thumbprint.Length != 64)
            return false;

        try
        {
            using var cert = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(request.CertificateBase64));
            if (!CryptographicOperations.FixedTimeEquals(cert.GetCertHash(HashAlgorithmName.SHA256),
                    Convert.FromHexString(thumbprint)) ||
                DateTime.UtcNow < cert.NotBefore.ToUniversalTime() ||
                DateTime.UtcNow >= cert.NotAfter.ToUniversalTime())
                return false;

            using var key = cert.GetRSAPublicKey();
            return key is { KeySize: >= 2048 } &&
                key.VerifyData(Encoding.UTF8.GetBytes(request.Challenge), Convert.FromHexString(request.ChallengeSignature),
                    HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return false;
        }
    }
}

public interface IDeviceService
{
    Task<DeviceRegistrationResponseDto> RegisterDeviceAsync(DeviceRegistrationRequestDto request, CancellationToken ct = default);
    Task<DeviceApprovalStatusDto> GetApprovalStatusAsync(Guid deviceId, string deviceCode, CancellationToken ct = default);
    Task<bool> ApproveDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default, int? enrollmentRevision = null);
    Task<bool> RejectDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default, int? enrollmentRevision = null);
    Task<bool> RevokeDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default);
    Task<List<Device>> GetAllDevicesAsync(string? status = null, CancellationToken ct = default);
    Task<Device?> GetDeviceByIdAsync(Guid deviceId, CancellationToken ct = default);
    Task<bool> UpdateDisplayNameAsync(Guid deviceId, string displayName, CancellationToken ct = default);
    Task<bool> SetMaintenanceModeAsync(Guid deviceId, bool isMaintenance, string? reason, Guid adminUserId, CancellationToken ct = default, int? durationMinutes = null);
}

public sealed class DeviceReviewConflictException() : InvalidOperationException("This device is no longer pending review or its enrollment changed. Refresh the queue.");

public class DeviceService : IDeviceService
{
    private readonly AgentConnections? _connections;
    private readonly IHubContext<AgentHub>? _hub;
    private readonly ILogger<DeviceService>? _logger;
    private readonly IDeviceRepository _deviceRepo;
    private readonly ILogRepository _logRepo;

    private readonly GamingCafeDbContext? _db;

    public DeviceService(IDeviceRepository deviceRepo, ILogRepository logRepo, GamingCafeDbContext? db = null,
        AgentConnections? connections = null, IHubContext<AgentHub>? hub = null, ILogger<DeviceService>? logger = null)
    {
        _deviceRepo = deviceRepo;
        _logRepo = logRepo;
        _db = db;
        _connections = connections;
        _hub = hub;
        _logger = logger;
    }

    public async Task<DeviceRegistrationResponseDto> RegisterDeviceAsync(DeviceRegistrationRequestDto request, CancellationToken ct = default)
    {
        var hostname = string.IsNullOrWhiteSpace(request.Hostname) ? null : request.Hostname.Trim();
        var code = request.DeviceCode.ToUpperInvariant();
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, $"registration:{code}", ct);
        if (_db?.Database.CurrentTransaction != null)
        {
            var existingId = await _db.Devices.Where(d => d.DeviceCode.ToUpper() == code)
                .Select(d => (Guid?)d.Id).SingleOrDefaultAsync(ct);
            if (existingId.HasValue)
                await DeviceWriteTransaction.LockAsync(_db, existingId.Value.ToString(), ct);
        }

        var existing = await _deviceRepo.GetByCodeAsync(code, ct);
        if (existing != null)
        {
            var credentialMatches = existing.Credentials.Count == 1 &&
                string.Equals(existing.Credentials.First().CertificateThumbprint, request.CertificateThumbprint,
                    StringComparison.OrdinalIgnoreCase);
            if (!credentialMatches || existing.RegistrationStatus == RegistrationStatuses.Revoked)
                throw new InvalidOperationException("The device code is bound to a different or revoked enrollment.");

            // If already approved, return existing backend ID and status
            if (existing.RegistrationStatus == RegistrationStatuses.Approved)
            {
                return new DeviceRegistrationResponseDto
                {
                    BackendDeviceId = existing.Id,
                    DeviceCode = existing.DeviceCode,
                    RegistrationStatus = existing.RegistrationStatus,
                    Message = "Device already approved."
                };
            }

            // Update registration details if pending or rejected
            existing.DisplayName = request.DisplayName;
            existing.Hostname = hostname ?? existing.Hostname;
            existing.HardwareFingerprintHash = request.HardwareFingerprintHash;
            existing.AgentVersion = request.AgentVersion;
            var resubmitted = existing.RegistrationStatus == RegistrationStatuses.Rejected;
            if (resubmitted)
            {
                existing.EnrollmentRevision = checked(existing.EnrollmentRevision + 1);
                var rejectedCredential = existing.Credentials.First();
                rejectedCredential.CredentialStatus = CredentialStatuses.Pending;
                rejectedCredential.RevokedAt = null;
                existing.RegistrationStatus = RegistrationStatuses.Pending;
                DeviceNotifications.EnqueueStatus(_db, existing, false, existing.Status?.LastSeenAt);
            }
            existing.UpdatedAt = DateTime.UtcNow;

            await _deviceRepo.UpdateAsync(existing, ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            if (resubmitted) await NotifyEnrollmentChangedAsync(existing.Id);

            return new DeviceRegistrationResponseDto
            {
                BackendDeviceId = existing.Id,
                DeviceCode = existing.DeviceCode,
                RegistrationStatus = existing.RegistrationStatus,
                Message = "Registration updated. Pending admin approval."
            };
        }

        // New Device Creation
        var newDevice = new Device
        {
            Id = Guid.NewGuid(),
            DeviceCode = code,
            DisplayName = request.DisplayName,
            Hostname = hostname,
            HardwareFingerprintHash = request.HardwareFingerprintHash,
            AgentVersion = request.AgentVersion,
            RegistrationStatus = RegistrationStatuses.Pending,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            Status = new DeviceStatus
            {
                ReportedPowerState = PowerStates.Unknown,
                UpdatedAt = DateTime.UtcNow
            }
        };

        DeviceNotifications.EnqueueStatus(_db, newDevice, false, null);
        await _deviceRepo.AddAsync(newDevice, ct);

        // Add Credentials
        var credential = new DeviceCredential
        {
            DeviceId = newDevice.Id,
            CertificateThumbprint = request.CertificateThumbprint.ToUpper(),
            CertificateSerialNumber = request.CertificateSerialNumber,
            CertificateSubject = request.CertificateSubject,
            CredentialStatus = CredentialStatuses.Pending,
            CreatedAt = DateTime.UtcNow
        };
        await _deviceRepo.AddCredentialAsync(credential, ct);

        // Add NICs
        if (request.NetworkInterfaces.Count > 0)
        {
            var nics = request.NetworkInterfaces.Select(n => new DeviceNetworkInterface
            {
                DeviceId = newDevice.Id,
                InterfaceName = n.InterfaceName,
                MacAddress = n.MacAddress,
                IpAddress = n.IpAddress,
                SubnetCidr = n.SubnetCidr,
                IsPrimary = n.IsPrimary,
                WolEnabled = n.WolEnabled,
                WolSupported = n.WolSupported,
                LastReportedAt = DateTime.UtcNow
            });
            await _deviceRepo.AddNetworkInterfacesAsync(nics, ct);
        }

        await _logRepo.AddSecurityEventAsync(new SecurityEvent
        {
            DeviceId = newDevice.Id,
            EventType = "DEVICE_REGISTERED",
            Outcome = "SUCCESS",
            Details = $"New device enrollment requested: {newDevice.DeviceCode} ({newDevice.DisplayName})"
        }, ct);

        if (transaction != null) await transaction.CommitAsync(ct);
        await NotifyEnrollmentChangedAsync(newDevice.Id);
        return new DeviceRegistrationResponseDto
        {
            BackendDeviceId = newDevice.Id,
            DeviceCode = newDevice.DeviceCode,
            RegistrationStatus = newDevice.RegistrationStatus,
            Message = "Device registered successfully. Waiting for admin approval."
        };
    }

    public async Task<DeviceApprovalStatusDto> GetApprovalStatusAsync(Guid deviceId, string deviceCode, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null || !string.Equals(device.DeviceCode, deviceCode, StringComparison.OrdinalIgnoreCase))
        {
            return new DeviceApprovalStatusDto
            {
                BackendDeviceId = deviceId,
                DeviceCode = deviceCode,
                RegistrationStatus = "NOT_FOUND",
                Message = "Device not found."
            };
        }

        var activeCred = device.Credentials.FirstOrDefault(c => c.CredentialStatus == CredentialStatuses.Active)
            ?? device.Credentials.FirstOrDefault();

        return new DeviceApprovalStatusDto
        {
            BackendDeviceId = device.Id,
            DeviceCode = device.DeviceCode,
            RegistrationStatus = device.RegistrationStatus,
            CredentialStatus = activeCred?.CredentialStatus ?? CredentialStatuses.Pending,
            ApprovedAt = device.ApprovedAt,
            Message = $"Current status: {device.RegistrationStatus}"
        };
    }

    public async Task<bool> ApproveDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default, int? enrollmentRevision = null)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;
        EnsurePendingReview(device, enrollmentRevision);
        if (device.Credentials.Count != 1)
            throw new DeviceReviewConflictException();
        var credential = device.Credentials.First();
        if (credential.CredentialStatus != CredentialStatuses.Pending)
            throw new DeviceReviewConflictException();

        device.RegistrationStatus = RegistrationStatuses.Approved;
        device.ApprovedBy = adminUserId;
        device.ApprovedAt = DateTime.UtcNow;
        device.UpdatedAt = DateTime.UtcNow;

        credential.CredentialStatus = CredentialStatuses.Active;
        credential.IssuedAt = DateTime.UtcNow;
        credential.ExpiresAt = DateTime.UtcNow.AddYears(1);
        DeviceNotifications.EnqueueStatus(_db, device, false, device.Status?.LastSeenAt);

        await _deviceRepo.SaveEnrollmentReviewAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "DEVICE_APPROVED",
            TargetType = "Device",
            TargetId = device.Id,
            Details = JsonSerializer.Serialize(new { device.DeviceCode, device.DisplayName }),
            OccurredAt = DateTime.UtcNow
        }, new SecurityEvent
        {
            DeviceId = device.Id,
            EventType = "DEVICE_CREDENTIAL_PROVISIONED",
            Outcome = "SUCCESS",
            Details = $"Device {device.DeviceCode} approved by admin {adminUserId}. Credential activated."
        }, ct);

        if (transaction != null) await transaction.CommitAsync(ct);
        await NotifyEnrollmentChangedAsync(deviceId);
        return true;
    }

    public async Task<bool> RejectDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default, int? enrollmentRevision = null)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;
        EnsurePendingReview(device, enrollmentRevision);

        device.RegistrationStatus = RegistrationStatuses.Rejected;
        device.UpdatedAt = DateTime.UtcNow;
        DeviceNotifications.EnqueueStatus(_db, device, false, device.Status?.LastSeenAt);
        foreach (var cred in device.Credentials)
        {
            cred.CredentialStatus = CredentialStatuses.Revoked;
            cred.RevokedAt = device.UpdatedAt;
        }

        await _deviceRepo.SaveEnrollmentReviewAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "DEVICE_REJECTED",
            TargetType = "Device",
            TargetId = device.Id,
            Details = JsonSerializer.Serialize(new { device.DeviceCode }),
            OccurredAt = DateTime.UtcNow
        }, securityEvent: null, ct);

        if (transaction != null) await transaction.CommitAsync(ct);
        _connections?.Disconnect(deviceId);
        await NotifyEnrollmentChangedAsync(deviceId);
        return true;
    }

    private static void EnsurePendingReview(Device device, int? enrollmentRevision)
    {
        // Legacy bodyless callers can review the first attempt. A resubmission always
        // requires an explicit revision because the device ID itself has not changed.
        if (device.RegistrationStatus != RegistrationStatuses.Pending ||
            device.EnrollmentRevision != (enrollmentRevision ?? 1))
            throw new DeviceReviewConflictException();
    }

    public async Task<bool> RevokeDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;
        if (device.RegistrationStatus == RegistrationStatuses.Revoked) return true;

        device.RegistrationStatus = RegistrationStatuses.Revoked;
        device.UpdatedAt = DateTime.UtcNow;
        DeviceNotifications.EnqueueStatus(_db, device, false, device.Status?.LastSeenAt);
        foreach (var cred in device.Credentials)
        {
            cred.CredentialStatus = CredentialStatuses.Revoked;
            cred.RevokedAt = device.UpdatedAt;
        }

        // Save the loaded device and credentials in a single EF transaction.
        await _deviceRepo.UpdateAsync(device, ct);
        _connections?.Disconnect(deviceId);

        await _logRepo.AddAuditLogAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "DEVICE_REVOKED",
            TargetType = "Device",
            TargetId = device.Id,
            Details = JsonSerializer.Serialize(new { device.DeviceCode }),
            OccurredAt = DateTime.UtcNow
        }, ct);

        await _logRepo.AddSecurityEventAsync(new SecurityEvent
        {
            DeviceId = device.Id,
            EventType = "DEVICE_CREDENTIAL_REVOKED",
            Outcome = "DENIED",
            Details = $"Device {device.DeviceCode} credentials revoked by admin {adminUserId}"
        }, ct);

        if (transaction != null) await transaction.CommitAsync(ct);
        await NotifyEnrollmentChangedAsync(deviceId);
        return true;
    }

    private async Task NotifyEnrollmentChangedAsync(Guid deviceId)
    {
        if (_hub is null) return;

        try
        {
            await _hub.Clients.Group("AdminDashboard").SendAsync("DeviceEnrollmentChanged", new { deviceId });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Enrollment notification failed for device {DeviceId}", deviceId);
        }
    }

    public async Task<List<Device>> GetAllDevicesAsync(string? status = null, CancellationToken ct = default)
        => await _deviceRepo.GetAllAsync(status, ct);

    public async Task<Device?> GetDeviceByIdAsync(Guid deviceId, CancellationToken ct = default)
        => await _deviceRepo.GetByIdAsync(deviceId, ct);

    public async Task<bool> UpdateDisplayNameAsync(Guid deviceId, string displayName, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;

        device.DisplayName = displayName;
        device.UpdatedAt = DateTime.UtcNow;
        await _deviceRepo.UpdateAsync(device, ct);
        return true;
    }

    public async Task<bool> SetMaintenanceModeAsync(Guid deviceId, bool isMaintenance, string? reason, Guid adminUserId, CancellationToken ct = default, int? durationMinutes = null)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;

        var now = DateTime.UtcNow;
        var maintenanceReason = isMaintenance
            ? (string.IsNullOrWhiteSpace(reason) ? "Marked for maintenance by administrator" : reason.Trim())
            : null;
        DateTime? expiresAt = isMaintenance && durationMinutes.HasValue ? now.AddMinutes(durationMinutes.Value) : null;
        if (device.IsMaintenance == isMaintenance && device.MaintenanceReason == maintenanceReason && device.MaintenanceUntilUtc == expiresAt)
            return true;

        device.IsMaintenance = isMaintenance;
        device.MaintenanceReason = maintenanceReason;
        device.MaintenanceUntilUtc = expiresAt;
        device.UpdatedAt = now;
        var payload = new { deviceId, isMaintenance, reason = maintenanceReason, expiresAtUtc = expiresAt, timestamp = now };
        DeviceNotifications.Enqueue(_db, "DEVICE_MAINTENANCE_CHANGED", "AdminDashboard", "DeviceMaintenanceChanged", payload);
        DeviceNotifications.Enqueue(_db, "DEVICE_MAINTENANCE_CHANGED", $"device_{deviceId}", "DeviceMaintenanceChanged", payload);
        await _deviceRepo.UpdateAsync(device, ct);

        await _logRepo.AddAuditLogAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = isMaintenance ? "DEVICE_MAINTENANCE_ENABLED" : "DEVICE_MAINTENANCE_DISABLED",
            TargetType = "Device",
            TargetId = device.Id,
            Details = JsonSerializer.Serialize(new { device.DeviceCode, isMaintenance, device.MaintenanceReason }),
            OccurredAt = now
        }, ct);

        if (transaction != null) await transaction.CommitAsync(ct);
        return true;
    }
}

public interface IDeviceCommandService
{
    Task<DeviceCommand?> DispatchCommandAsync(Guid deviceId, Guid requestedBy, string commandType, string? reason, int expirySeconds = 300, CancellationToken ct = default);
    Task<bool> AcknowledgeCommandAsync(CommandAckDto ack, CancellationToken ct = default);
    Task<List<DeviceCommand>> GetCommandsForDeviceAsync(Guid deviceId, int limit = 50, CancellationToken ct = default);
}

public class DeviceCommandService : IDeviceCommandService
{
    private const int CompletionLockMaxAttempts = 5;
    private readonly ISessionRepository? _sessions;
    private readonly ICommandRepository _commandRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly ILogRepository _logRepo;
    private readonly IHubContext<AgentHub>? _hubContext;
    private readonly AgentConnections? _connections;
    private readonly GamingCafeDbContext? _db;
    internal Func<Device, CancellationToken, Task<string?>> WakeSender { get; set; } = SendWakeAsync;

    public DeviceCommandService(
        ICommandRepository commandRepo,
        IDeviceRepository deviceRepo,
        ILogRepository logRepo,
        IHubContext<AgentHub>? hubContext = null, AgentConnections? connections = null,
        ISessionRepository? sessions = null,
        GamingCafeDbContext? db = null)
    {
        _commandRepo = commandRepo;
        _deviceRepo = deviceRepo;
        _logRepo = logRepo;
        _hubContext = hubContext;
        _connections = connections;
        _sessions = sessions;
        _db = db;
    }

    public async Task<DeviceCommand?> DispatchCommandAsync(
        Guid deviceId, Guid requestedBy, string commandType, string? reason, int expirySeconds = 300, CancellationToken ct = default)
    {
        if (requestedBy == Guid.Empty)
            throw new ArgumentException("A valid authenticated administrator is required.");
        if (expirySeconds is < 1 or > 3600)
            throw new ArgumentException("Command expiry must be between 1 and 3600 seconds.");
        if (string.IsNullOrWhiteSpace(commandType) || !CommandTypes.AllowedCommands.Contains(commandType.ToUpperInvariant()))
            throw new ArgumentException($"Command '{commandType}' is not in the allowed command allowlist.");

        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null || device.RegistrationStatus != RegistrationStatuses.Approved)
            throw new InvalidOperationException("Commands can only be dispatched to approved devices.");

        var disruptivePower = commandType.ToUpperInvariant() is "SHUTDOWN" or "RESTART" or "SLEEP" or "HIBERNATE";
        if (disruptivePower && _sessions == null)
            throw new InvalidOperationException("Session state is unavailable; power commands are disabled.");

        var wake = string.Equals(commandType, CommandTypes.Wake, StringComparison.OrdinalIgnoreCase);
        var connectionId = _connections?.Find(deviceId);
        var offline = !wake && (connectionId is null || _hubContext is null);
        var error = wake ? await WakeSender(device, ct) : offline ? "Device offline; command is queued until the agent reconnects." : null;
        var dispatched = !offline && (!wake || error is null);
        var now = DateTime.UtcNow;
        var command = new DeviceCommand
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            RequestedBy = requestedBy,
            CommandType = commandType.ToUpper(),
            // UDP delivery proves only that this server emitted a magic packet;
            // it cannot prove the target PC powered on. Keep it non-terminal
            // until a later device observation/reconnection can be evaluated.
            CommandStatus = wake && error is not null ? "FAILED" : offline ? "PENDING" : "DISPATCHED",
            Reason = reason,
            RequestedAt = now,
            ExpiresAt = now.AddSeconds(expirySeconds),
            DispatchedAt = dispatched ? now : null,
            CompletedAt = wake && error is not null ? now : null,
            ErrorMessage = error ?? (wake ? "Wake-on-LAN magic packet transmitted; awaiting device reconnection." : null)
        };
        var commandLog = new DeviceCommandLog
        {
            CommandId = command.Id,
            // PENDING is a command state, while CREATED is the audited log
            // event for an offline command that has been durably queued.
            EventType = command.CommandStatus == "PENDING" ? "CREATED" : command.CommandStatus,
            Details = command.ErrorMessage ?? $"Dispatched command {command.CommandType} to device {device.DeviceCode}",
            EventTime = DateTime.UtcNow
        };
        var audit = new AuditLog
        {
            UserId = requestedBy,
            Action = command.CommandStatus == "FAILED" ? "COMMAND_DISPATCH_FAILED" : "COMMAND_DISPATCHED",
            TargetType = "DeviceCommand",
            TargetId = command.Id,
            Details = JsonSerializer.Serialize(new { deviceId, commandType, reason }),
            OccurredAt = DateTime.UtcNow
        };
        if (disruptivePower)
            await _commandRepo.AddPowerCommandReservationAsync(command, commandLog, audit, ct);
        else
        {
            await _commandRepo.AddCommandAsync(command, ct);
            await _commandRepo.AddCommandLogAsync(commandLog, ct);
            await _logRepo.AddAuditLogAsync(audit, ct);
        }

        if (!wake && connectionId != null && _hubContext != null)
        {
            await _hubContext.Clients.Client(connectionId).SendAsync("ReceiveCommand", new DeviceCommandDto
            {
                CommandId = command.Id,
                DeviceId = command.DeviceId,
                CommandType = command.CommandType,
                Reason = command.Reason,
                ExpiresAtUtc = command.ExpiresAt
            }, ct);
        }

        return command;
    }

    private static async Task<string?> SendWakeAsync(Device device, CancellationToken ct)
    {
        var nic = device.NetworkInterfaces.Where(nic => nic.WolEnabled && nic.WolSupported != false)
            .OrderByDescending(nic => nic.IsPrimary)
            .FirstOrDefault(nic => PhysicalAddress.TryParse(nic.MacAddress, out var mac) &&
                mac.GetAddressBytes().Length == 6);
        if (nic is null)
            return "No Wake-on-LAN-enabled network interface is configured.";

        var address = PhysicalAddress.Parse(nic.MacAddress).GetAddressBytes();
        var packet = new byte[6 + (16 * address.Length)];
        Array.Fill(packet, (byte)0xff, 0, 6);
        for (var offset = 6; offset < packet.Length; offset += address.Length)
            address.CopyTo(packet, offset);

        try
        {
            using var udp = new UdpClient { EnableBroadcast = true };
            // A configured CIDR gives a directed broadcast on routed LANs;
            // fall back to limited broadcast only when it is unavailable.
            await udp.SendAsync(packet, new IPEndPoint(GetWakeBroadcastAddress(nic), 9), ct);
            return null;
        }
        catch (SocketException)
        {
            return "Wake-on-LAN packet could not be sent.";
        }
    }

    private static IPAddress GetWakeBroadcastAddress(DeviceNetworkInterface nic)
    {
        if (!IPAddress.TryParse(nic.IpAddress, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            return IPAddress.Broadcast;
        var prefix = ParseCidrPrefix(nic.SubnetCidr);
        if (prefix is not int validPrefix || validPrefix is < 0 or > 30) return IPAddress.Broadcast;
        var bytes = ip.GetAddressBytes();
        uint value = ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];
        var mask = uint.MaxValue << (32 - validPrefix);
        var broadcast = (value & mask) | ~mask;
        return new IPAddress(new[] { (byte)(broadcast >> 24), (byte)(broadcast >> 16), (byte)(broadcast >> 8), (byte)broadcast });
    }

    private static int? ParseCidrPrefix(string? cidr)
    {
        var separator = cidr?.LastIndexOf('/') ?? -1;
        return separator >= 0 && int.TryParse(cidr![(separator + 1)..], out var prefix) ? prefix : null;
    }

    public async Task<bool> AcknowledgeCommandAsync(CommandAckDto ack, CancellationToken ct = default)
    {
        if (ack == null || ack.CommandId == Guid.Empty || ack.DeviceId == Guid.Empty) return false;
        var status = ack.Status?.Trim().ToUpperInvariant();
        if (status is not ("SUCCEEDED" or "FAILED" or "EXPIRED" or "SCHEDULED" or "REJECTED" or "UNSUPPORTED" or "UNKNOWN" or "CANCELLED"))
            return false;

        string? normalizedObserved = null;
        if (ack.ObservedKioskState is not null)
        {
            normalizedObserved = ack.ObservedKioskState.Trim().ToUpperInvariant();
            if (!DeviceState.IsValidKioskState(normalizedObserved)) return false;
        }

        // JSONB requires a complete valid JSON value. Truncating an untrusted
        // payload can turn it into invalid JSON and leave a command stuck.
        if (ack.ResultPayload is { } payload)
        {
            if (payload.Length > 16_000) return false;
            try { using var document = JsonDocument.Parse(payload); }
            catch (JsonException) { return false; }
        }

        if (_db != null && _db.Database.IsNpgsql())
            return await AcknowledgeCommandRelationalAsync(ack, status, normalizedObserved, ct);

        var command = await _commandRepo.GetByIdAsync(ack.CommandId, ct);
        if (command == null || command.DeviceId != ack.DeviceId) return false;
        if (status == "SCHEDULED" && command.CommandType is not ("SHUTDOWN" or "RESTART")) return false;
        if (command.CommandType == "WAKE") return false;
        if (!ValidateCorrelation(command, status, normalizedObserved, ack)) return false;
        if (command.CommandStatus == status && command.DispatchedAt.HasValue) return true;
        if (command.CommandStatus != "DISPATCHED") return false;

        var now = DateTime.UtcNow;
        command.CommandStatus = status;
        command.CompletedAt = now;
        command.ErrorMessage = ack.ErrorMessage is { Length: > 1000 } ? ack.ErrorMessage[..1000] : ack.ErrorMessage;
        command.ResultPayload = ack.ResultPayload;

        var applied = await _commandRepo.CompleteCommandAsync(command, new DeviceCommandLog
        {
            CommandId = command.Id,
            EventType = status,
            Details = command.ErrorMessage ?? "Command acknowledged by agent",
            EventTime = now
        }, ct);
        if (!applied)
            return command.CommandStatus == status && command.DispatchedAt.HasValue;

        if (_hubContext is not null)
            await _hubContext.Clients.Group("AdminDashboard")
                .SendAsync("CommandAcknowledged", new { ack.CommandId, ack.DeviceId }, ct);
        return true;
    }

    private async Task<bool> AcknowledgeCommandRelationalAsync(
        CommandAckDto ack, string status, string? normalizedObserved, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var shouldNotifyCommand = false;
        object? kioskChangedPayload = null;
        var result = false;

        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db!, ack.DeviceId.ToString(), ct);
        var command = await _db!.DeviceCommands.FromSqlInterpolated($"""
            SELECT * FROM device_commands WHERE id = {ack.CommandId} FOR UPDATE
            """).SingleOrDefaultAsync(ct);

        if (command == null || command.DeviceId != ack.DeviceId) return false;
        if (status == "SCHEDULED" && command.CommandType is not ("SHUTDOWN" or "RESTART")) return false;
        if (command.CommandType == "WAKE") return false;
        if (!ValidateCorrelation(command, status, normalizedObserved, ack)) return false;

        if (command.CompletionSessionId == null)
        {
            if (command.CommandStatus == status && command.DispatchedAt.HasValue) return true;
            if (command.CommandStatus != "DISPATCHED") return false;

            command.CommandStatus = status;
            command.CompletedAt = now;
            command.ErrorMessage = ack.ErrorMessage is { Length: > 1000 } ? ack.ErrorMessage[..1000] : ack.ErrorMessage;
            command.ResultPayload = ack.ResultPayload;
            _db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id, EventType = status,
                Details = command.ErrorMessage ?? "Command acknowledged by agent", EventTime = now
            });
            await _db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            if (_hubContext is not null)
                await _hubContext.Clients.Group("AdminDashboard")
                    .SendAsync("CommandAcknowledged", new { ack.CommandId, ack.DeviceId }, ct);
            return true;
        }

        // Durable completion-lock path: enforce revision & session occupancy rules atomically.
        var device = await _db.Devices.Include(d => d.Status).SingleAsync(d => d.Id == command.DeviceId, ct);
        var revision = await _db.Database.SqlQuery<long>($"""
            SELECT revision AS "Value" FROM device_session_revisions WHERE device_id = {command.DeviceId}
            """).SingleOrDefaultAsync(ct);
        var occupied = await _db.GamingSessions.AnyAsync(s => s.DeviceId == command.DeviceId &&
            (s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED"), ct);
        var superseded = revision != command.CompletionDeviceRevision || occupied;

        if (command.CommandStatus is "SUCCEEDED" or "FAILED" or "EXPIRED" or "REJECTED" or "UNSUPPORTED" or "UNKNOWN" or "CANCELLED")
        {
            if (command.CommandStatus == status && command.DispatchedAt.HasValue)
                return true;
            if (command.CommandStatus == "CANCELLED" && status == "CANCELLED")
                return true;
            return false;
        }

        if (superseded)
        {
            command.CommandStatus = "CANCELLED";
            command.CompletedAt = now;
            command.ErrorMessage = "Superseded by a newer session or device assignment.";
            command.ResultPayload = ack.ResultPayload ?? JsonSerializer.Serialize(new
            {
                commandId = command.Id,
                sessionId = command.CompletionSessionId,
                deviceRevision = command.CompletionDeviceRevision,
                currentRevision = revision,
                superseded = true,
                observedAtUtc = now
            });
            _db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id, EventType = "CANCELLED",
                Details = command.ErrorMessage, EventTime = now
            });
            shouldNotifyCommand = true;
            result = true;
        }
        else if (command.CommandStatus != "DISPATCHED")
        {
            return false;
        }
        else if (status == "FAILED" && command.CompletionDispatchAttempts < CompletionLockMaxAttempts &&
                 command.ExpiresAt > now && device.RegistrationStatus == RegistrationStatuses.Approved &&
                 !DeviceState.IsInMaintenance(device, now))
        {
            var attempt = Math.Max(1, command.CompletionDispatchAttempts);
            command.CommandStatus = "DISPATCHED";
            command.CompletedAt = null;
            command.CompletionNextAttemptUtc = now.AddSeconds(5 * (1 << (attempt - 1)));
            var rawErr = string.IsNullOrWhiteSpace(ack.ErrorMessage) ? "LockScreen IPC unavailable" : ack.ErrorMessage.Trim();
            var formatted = $"Recoverable lock failure on attempt {attempt}: {rawErr} Retry scheduled.";
            command.ErrorMessage = formatted.Length > 1000 ? formatted[..1000] : formatted;
            command.ResultPayload = ack.ResultPayload ?? JsonSerializer.Serialize(new
            {
                commandId = command.Id,
                sessionId = command.CompletionSessionId,
                deviceRevision = command.CompletionDeviceRevision,
                attempt,
                recoverable = true,
                nextAttemptUtc = command.CompletionNextAttemptUtc,
                observedKioskState = normalizedObserved ?? "UNKNOWN"
            });
            _db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id, EventType = "DISPATCHED",
                Details = command.ErrorMessage, EventTime = now
            });
            var observedForFailure = normalizedObserved is null or "LOCKED" ? "UNKNOWN" : normalizedObserved;
            if (DeviceState.TryApplyObservedKioskState(device, observedForFailure, ack.ObservationEpoch, ack.ObservedAtUtc, now, out var changed) && changed)
            {
                kioskChangedPayload = new
                {
                    deviceId = device.Id,
                    observedKioskState = device.ObservedKioskState,
                    desiredKioskState = device.DesiredKioskState,
                    timestamp = device.KioskStateUpdatedAtUtc
                };
                DeviceNotifications.Enqueue(_db, "KIOSK_STATE_UPDATED", "AdminDashboard", "KioskStateUpdated", kioskChangedPayload);
            }
            shouldNotifyCommand = true;
            result = true;
        }
        else
        {
            var changed = false;
            var observationAccepted = normalizedObserved != null &&
                DeviceState.TryApplyObservedKioskState(device, normalizedObserved, ack.ObservationEpoch, ack.ObservedAtUtc, now, out changed);
            if (status == "SUCCEEDED" && !observationAccepted)
                return false;

            command.CommandStatus = status;
            command.CompletedAt = now;
            command.ErrorMessage = ack.ErrorMessage is { Length: > 1000 } ? ack.ErrorMessage[..1000] : ack.ErrorMessage;
            command.ResultPayload = ack.ResultPayload;
            _db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id, EventType = status,
                Details = command.ErrorMessage ?? $"Completion lock {status} by agent", EventTime = now
            });

            if (observationAccepted && changed)
            {
                kioskChangedPayload = new
                {
                    deviceId = device.Id,
                    observedKioskState = device.ObservedKioskState,
                    desiredKioskState = device.DesiredKioskState,
                    timestamp = device.KioskStateUpdatedAtUtc
                };
                DeviceNotifications.Enqueue(_db, "KIOSK_STATE_UPDATED", "AdminDashboard", "KioskStateUpdated", kioskChangedPayload);
            }

            shouldNotifyCommand = true;
            result = true;
        }

        await _db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        if (shouldNotifyCommand && _hubContext is not null)
            await _hubContext.Clients.Group("AdminDashboard")
                .SendAsync("CommandAcknowledged", new { ack.CommandId, ack.DeviceId }, ct);
        return result;
    }

    private static bool ValidateCorrelation(DeviceCommand command, string status, string? normalizedObserved, CommandAckDto ack)
    {
        if (command.CompletionSessionId is null)
        {
            if (ack.SessionId.HasValue || ack.DeviceRevision.HasValue || status == "CANCELLED")
                return false;
            return true;
        }

        if (ack.SessionId is Guid suppliedSession && (suppliedSession == Guid.Empty || suppliedSession != command.CompletionSessionId.Value))
            return false;
        if (ack.DeviceRevision is long suppliedRev && suppliedRev != command.CompletionDeviceRevision)
            return false;
        if (status == "SUCCEEDED" && normalizedObserved != "LOCKED")
            return false;
        if (status == "SUCCEEDED" && !string.IsNullOrWhiteSpace(ack.ResultPayload))
        {
            try
            {
                using var doc = JsonDocument.Parse(ack.ResultPayload);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return false;

                var properties = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in root.EnumerateObject())
                {
                    if (!properties.Add(property.Name))
                        return false;
                    if (property.Name is "companionConnected" or "overlayVerified" &&
                        property.Value.ValueKind != JsonValueKind.True)
                        return false;
                    if (property.Name == "observedKioskState" &&
                        (property.Value.ValueKind != JsonValueKind.String ||
                         !string.Equals(property.Value.GetString()?.Trim(), "LOCKED", StringComparison.OrdinalIgnoreCase)))
                        return false;
                }
            }
            catch (JsonException) { return false; }
        }
        return true;
    }

    public async Task<List<DeviceCommand>> GetCommandsForDeviceAsync(Guid deviceId, int limit = 50, CancellationToken ct = default)
        => await _commandRepo.GetByDeviceIdAsync(deviceId, limit, ct);
}

public class DashboardSummaryDto
{
    public int TotalDevices { get; set; }
    public int OnlineDevices { get; set; }
    public int OfflineDevices { get; set; }
    public int PendingApprovals { get; set; }
    public int ActiveSessions { get; set; }
    public List<DeviceTelemetrySummaryDto> Devices { get; set; } = new();
    public List<SecurityEventDto> RecentSecurityEvents { get; set; } = new();
}

public class DeviceTelemetrySummaryDto
{
    public bool IsInMaintenance { get; set; }
    public Guid Id { get; set; }
    public string DeviceCode { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string RegistrationStatus { get; set; } = string.Empty;
    public bool IsOnline { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public string? LastIpAddress { get; set; }
    public string? ReportedPowerState { get; set; }
    public string? AgentVersion { get; set; }
}

public class SecurityEventDto
{
    public long Id { get; set; }
    public Guid? DeviceId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string? Details { get; set; }
    public DateTime OccurredAt { get; set; }
}

public interface IDashboardService
{
    Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken ct = default);
}

internal static class DevicePresence
{
    public static async Task<DateTime> GetCutoffAsync(ISystemSettingsRepository settings, CancellationToken ct)
    {
        var value = await settings.GetSettingValueAsync("heartbeat_timeout_seconds", ct);
        var timeout = int.TryParse(value?.Trim('"', ' '), out var seconds) ? seconds : 15;
        return DateTime.UtcNow.AddSeconds(-(double)timeout);
    }

    public static bool IsOnline(Device device, DateTime cutoff) =>
        device.RegistrationStatus == RegistrationStatuses.Approved && device.Status?.LastSeenAt >= cutoff;
}

public class DashboardService : IDashboardService
{
    private readonly IDeviceRepository _deviceRepo;
    private readonly ILogRepository _logRepo;
    private readonly ISystemSettingsRepository _settingsRepo;
    private readonly ISessionRepository _sessionRepo;

    public DashboardService(
        IDeviceRepository deviceRepo,
        ILogRepository logRepo,
        ISystemSettingsRepository settingsRepo,
        ISessionRepository sessionRepo)
    {
        _deviceRepo = deviceRepo;
        _logRepo = logRepo;
        _settingsRepo = settingsRepo;
        _sessionRepo = sessionRepo;
    }

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken ct = default)
    {
        var devices = await _deviceRepo.GetAllAsync(null, ct);

        var timeoutSetting = await _settingsRepo.GetSettingValueAsync(DeviceConnectivity.SettingKey, ct);
        var cutoff = DeviceConnectivity.Cutoff(DateTime.UtcNow, timeoutSetting);

        var deviceSummaries = devices.Select(d =>
        {
            bool isOnline = DeviceConnectivity.IsOnline(d, cutoff);

            return new DeviceTelemetrySummaryDto
            {
                Id = d.Id,
                DeviceCode = d.DeviceCode,
                DisplayName = d.DisplayName,
                RegistrationStatus = d.RegistrationStatus,
                IsOnline = isOnline,
                IsInMaintenance = DeviceState.IsInMaintenance(d, DateTime.UtcNow),
                LastSeenAt = d.Status?.LastSeenAt,
                LastIpAddress = d.Status?.LastIpAddress,
                ReportedPowerState = d.Status?.ReportedPowerState,
                AgentVersion = d.AgentVersion
            };
        }).ToList();

        var recentEvents = await _logRepo.GetSecurityEventsAsync(10, ct);
        var activeSessions = await _sessionRepo.GetActiveSessionsAsync(ct);

        return new DashboardSummaryDto
        {
            TotalDevices = devices.Count,
            OnlineDevices = deviceSummaries.Count(d => d.IsOnline),
            OfflineDevices = deviceSummaries.Count(d => !d.IsOnline && d.RegistrationStatus == RegistrationStatuses.Approved),
            PendingApprovals = devices.Count(d => d.RegistrationStatus == RegistrationStatuses.Pending),
            ActiveSessions = activeSessions.Count,
            Devices = deviceSummaries,
            RecentSecurityEvents = recentEvents.Select(e => new SecurityEventDto
            {
                Id = e.Id,
                DeviceId = e.DeviceId,
                EventType = e.EventType,
                Outcome = e.Outcome,
                Details = e.Details,
                OccurredAt = e.OccurredAt
            }).ToList()
        };
    }
}

// -------------------------------------------------------------
// Gaming Session Management Services
// -------------------------------------------------------------

public interface IPricingEngine
{
    Task<PriceCalculationResultDto> CalculateSessionPriceAsync(
        string pricingType,
        int durationMinutes,
        Guid? packageId = null,
        decimal discountAmount = 0,
        DateTime? calculationTimeUtc = null,
        CancellationToken ct = default,
        Guid? rateId = null);
}

internal static class SessionQuoteSigner
{
    private static readonly byte[] FallbackKey = RandomNumberGenerator.GetBytes(32);

    internal sealed record QuotePayload(
        string PricingType,
        Guid? RateId,
        Guid? PackageId,
        int DurationMinutes,
        decimal DiscountAmount,
        decimal TotalAmount,
        decimal GstPercentage,
        long QuotedAtTicks,
        long ExpiresAtTicks);

    private static byte[] ResolveKey(IConfiguration? configuration)
    {
        var secret = configuration?["Jwt:SecretKey"];
        return !string.IsNullOrWhiteSpace(secret) ? SHA256.HashData(Encoding.UTF8.GetBytes(secret)) : FallbackKey;
    }

    public static string Sign(QuotePayload payload, IConfiguration? configuration)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(payload);
        var mac = HMACSHA256.HashData(ResolveKey(configuration), json);
        return $"GCMS-Q.{Convert.ToBase64String(json)}.{Convert.ToBase64String(mac)}";
    }

    public static bool TryValidate(string? quoteReference, IConfiguration? configuration, out QuotePayload? payload)
    {
        payload = null;
        if (string.IsNullOrWhiteSpace(quoteReference)) return false;
        var parts = quoteReference.Split('.', 3);
        if (parts.Length != 3 || parts[0] != "GCMS-Q") return false;
        try
        {
            var json = Convert.FromBase64String(parts[1]);
            var mac = Convert.FromBase64String(parts[2]);
            var expected = HMACSHA256.HashData(ResolveKey(configuration), json);
            if (!CryptographicOperations.FixedTimeEquals(mac, expected)) return false;
            payload = JsonSerializer.Deserialize<QuotePayload>(json);
            return payload is not null;
        }
        catch
        {
            return false;
        }
    }
}

public class PricingEngine : IPricingEngine
{
    private readonly ISessionRepository _sessionRepo;
    private readonly ISystemSettingsRepository _settingsRepo;
    private readonly IConfiguration? _configuration;

    public PricingEngine(ISessionRepository sessionRepo, ISystemSettingsRepository settingsRepo, IConfiguration? configuration = null)
    {
        _sessionRepo = sessionRepo;
        _settingsRepo = settingsRepo;
        _configuration = configuration;
    }

    public async Task<PriceCalculationResultDto> CalculateSessionPriceAsync(
        string pricingType,
        int durationMinutes,
        Guid? packageId = null,
        decimal discountAmount = 0,
        DateTime? calculationTimeUtc = null,
        CancellationToken ct = default,
        Guid? rateId = null)
    {
        if (durationMinutes <= 0)
            throw new ArgumentException("Duration must be greater than zero.", nameof(durationMinutes));
        if (discountAmount < 0) throw new ArgumentException("Discount cannot be negative.", nameof(discountAmount));

        var taxJson = await _settingsRepo.GetSettingValueAsync("billing.tax_percent", ct);
        // There is deliberately no default rate (06_remove_tax_default.sql): the owner must set it.
        // These messages reach staff in the start-session form, so say where to fix it.
        if (string.IsNullOrWhiteSpace(taxJson))
            throw new InvalidOperationException("The GST rate is not set. An owner must set the tax rate in Settings before sessions can be priced (billing.tax_percent).");
        decimal taxRate;
        try { taxRate = JsonSerializer.Deserialize<decimal>(taxJson); }
        catch (JsonException ex) { throw new InvalidOperationException("The GST rate in Settings must be a number between 0 and 100 (billing.tax_percent).", ex); }
        if (taxRate < 0 || taxRate > 100 || decimal.Round(taxRate, 2) != taxRate)
            throw new InvalidOperationException("The GST rate in Settings must be between 0 and 100 with at most two decimal places (billing.tax_percent).");

        var calcTime = (calculationTimeUtc ?? DateTime.UtcNow).ToUniversalTime();
        var expiresAt = calcTime.AddMinutes(5);
        var taxPolicy = $"Tax inclusive ({taxRate:0.##}%)";

        // Convert UTC to Asia/Kolkata (IST = UTC + 5:30)
        TimeZoneInfo istTz;
        try
        {
            istTz = TimeZoneInfo.FindSystemTimeZoneById("India Standard Time");
        }
        catch
        {
            istTz = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "India Standard Time", "IST");
        }
        DateTime localTime = TimeZoneInfo.ConvertTimeFromUtc(calcTime, istTz);

        if (pricingType.Equals("PACKAGE", StringComparison.OrdinalIgnoreCase) && packageId.HasValue)
        {
            var package = await _sessionRepo.GetPackageByIdAsync(packageId.Value, ct);
            if (package != null && package.IsActive)
            {
                decimal pkgBase = package.Price;
                decimal pkgDiscount = Math.Min(discountAmount, pkgBase);
                decimal pkgTotal = Math.Round(Math.Max(0, pkgBase - pkgDiscount), 2);
                decimal tax = Math.Round(pkgTotal * taxRate / (100m + taxRate), 2);

                return new PriceCalculationResultDto
                {
                    BaseAmount = pkgBase,
                    DiscountAmount = pkgDiscount,
                    AdditionalCharges = 0m,
                    TaxAmount = tax,
                    TotalAmount = pkgTotal,
                    Currency = "INR",
                    RateTypeApplied = "PACKAGE",
                    DurationMinutes = package.DurationMinutes,
                    PackageId = package.Id,
                    PackageName = package.Name,
                    AppliedRateName = $"Package: {package.Name}",
                    RateDescription = package.Description,
                    AppliedHourlyRate = package.DurationMinutes > 0 ? Math.Round(package.Price / (package.DurationMinutes / 60.0m), 2) : package.Price,
                    GstPercentage = taxRate,
                    TaxPolicy = taxPolicy,
                    QuotedAtUtc = calcTime,
                    QuoteExpiresAtUtc = expiresAt,
                    QuoteReference = SessionQuoteSigner.Sign(
                        new("PACKAGE", null, package.Id, package.DurationMinutes, pkgDiscount, pkgTotal, taxRate, calcTime.Ticks, expiresAt.Ticks),
                        _configuration)
                };
            }
            throw new InvalidOperationException("The selected package is unavailable.");
        }

        if (!pricingType.Equals("HOURLY", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("A valid pricing type and package are required.", nameof(pricingType));
        if (durationMinutes > 720)
            throw new ArgumentException("Hourly session duration cannot exceed 720 minutes.", nameof(durationMinutes));

        // Standard, Peak, or Weekend Hourly Pricing
        var rate = rateId.HasValue
            ? await _sessionRepo.GetRateByIdAsync(rateId.Value, ct)
            : await _sessionRepo.GetDefaultRateAsync(ct);
        if (rate == null || !rate.IsActive)
            throw new InvalidOperationException(rateId.HasValue ? "The selected pricing rate is unavailable." : "No default hourly rate is configured.");
        decimal hourlyRate = rate.HourlyRate;
        string rateName = rate.Name;
        string rateType = "STANDARD";

        // Check weekend
        if (localTime.DayOfWeek == DayOfWeek.Saturday || localTime.DayOfWeek == DayOfWeek.Sunday)
        {
            if (rate.WeekendRate.HasValue && rate.WeekendRate.Value > 0)
            {
                hourlyRate = rate.WeekendRate.Value;
                rateType = "WEEKEND";
            }
        }
        else if (rate.PeakRate.HasValue && rate.PeakRate.Value > 0)
        {
            int currentHour = localTime.Hour;
            int peakStart = rate.PeakStartHour ?? 18;
            int peakEnd = rate.PeakEndHour ?? 23;

            if (currentHour >= peakStart && currentHour <= peakEnd)
            {
                hourlyRate = rate.PeakRate.Value;
                rateType = "PEAK";
            }
        }

        decimal hours = (decimal)durationMinutes / 60.0m;
        decimal baseAmount = Math.Round(hours * hourlyRate, 2);
        decimal appliedDiscount = Math.Min(discountAmount, baseAmount);
        decimal finalTotal = Math.Round(Math.Max(0, baseAmount - appliedDiscount), 2);
        decimal gstTax = Math.Round(finalTotal * taxRate / (100m + taxRate), 2);

        return new PriceCalculationResultDto
        {
            BaseAmount = baseAmount,
            DiscountAmount = appliedDiscount,
            AdditionalCharges = 0m,
            TaxAmount = gstTax,
            TotalAmount = finalTotal,
            Currency = "INR",
            RateTypeApplied = rateType,
            DurationMinutes = durationMinutes,
            RateId = rate.Id,
            AppliedRateName = rateName,
            RateDescription = rate.Description,
            AppliedHourlyRate = hourlyRate,
            GstPercentage = taxRate,
            TaxPolicy = taxPolicy,
            QuotedAtUtc = calcTime,
            QuoteExpiresAtUtc = expiresAt,
            QuoteReference = SessionQuoteSigner.Sign(
                new("HOURLY", rate.Id, null, durationMinutes, appliedDiscount, finalTotal, taxRate, calcTime.Ticks, expiresAt.Ticks),
                _configuration)
        };
    }
}

public interface IGamingSessionService
{
    Task<GamingSessionDto> StartSessionAsync(StartSessionRequestDto request, Guid adminUserId, CancellationToken ct = default);
    Task<GamingSessionDto?> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default);
    Task<GamingSessionDto?> GetActiveSessionForDeviceAsync(Guid deviceId, CancellationToken ct = default);
    Task<List<GamingSessionDto>> GetAllSessionsAsync(string? status = null, int limit = 100, CancellationToken ct = default);
    Task<List<GamingSessionDto>> GetActiveSessionsAsync(CancellationToken ct = default);
    Task<GamingSessionDto> PauseSessionAsync(Guid sessionId, Guid adminUserId, CancellationToken ct = default);
    Task<GamingSessionDto> ResumeSessionAsync(Guid sessionId, Guid adminUserId, CancellationToken ct = default);
    Task<GamingSessionDto> ExtendSessionAsync(Guid sessionId, ExtendSessionRequestDto request, Guid adminUserId, CancellationToken ct = default);
    Task<GamingSessionDto> EndSessionAsync(Guid sessionId, Guid adminUserId, string reason = "ADMIN_ENDED", CancellationToken ct = default);
    Task<GamingSessionDto> CancelSessionAsync(Guid sessionId, Guid adminUserId, string reason = "ADMIN_CANCELLED", CancellationToken ct = default);
    Task<GamingSessionDto> ApplyDiscountAsync(Guid sessionId, ApplyDiscountRequestDto request, Guid adminUserId, CancellationToken ct = default);

    Task<List<SessionPackageDto>> GetPackagesAsync(CancellationToken ct = default);
    Task<List<SessionRateDto>> GetRatesAsync(CancellationToken ct = default);
    Task<List<SessionEventDto>> GetSessionEventsAsync(Guid sessionId, CancellationToken ct = default);
    Task<PriceCalculationResultDto> CalculatePriceAsync(string pricingType, int durationMinutes, Guid? packageId = null, decimal discount = 0, CancellationToken ct = default, Guid? rateId = null);

    // Extension Requests
    Task<SessionExtensionRequestDto> RequestExtensionAsync(Guid sessionId, int additionalMinutes, CancellationToken ct = default);
    Task<List<SessionExtensionRequestDto>> GetPendingExtensionRequestsAsync(CancellationToken ct = default);
    Task<SessionExtensionRequestDto> ReviewExtensionRequestAsync(Guid requestId, ReviewExtensionRequestDto review, Guid adminUserId, CancellationToken ct = default);

    Task SyncSessionTimersAsync(CancellationToken ct = default);
}

public class GamingSessionService : IGamingSessionService
{
    private readonly ISessionRepository _sessionRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly IPricingEngine _pricingEngine;
    private readonly IDeviceCommandService _cmdService;
    private readonly IHubContext<AgentHub>? _hubContext;
    private readonly ILogger<GamingSessionService>? _logger;
    private readonly SessionPostCommitActions _postCommit;
    private readonly IConfiguration? _configuration;

    public GamingSessionService(
        ISessionRepository sessionRepo,
        IDeviceRepository deviceRepo,
        IPricingEngine pricingEngine,
        ILogRepository logRepo,
        IDeviceCommandService cmdService,
        IHubContext<AgentHub>? hubContext = null,
        ILogger<GamingSessionService>? logger = null,
        SessionPostCommitActions? postCommit = null,
        IConfiguration? configuration = null)
    {
        _sessionRepo = sessionRepo;
        _deviceRepo = deviceRepo;
        _pricingEngine = pricingEngine;
        _cmdService = cmdService;
        _hubContext = hubContext;
        _logger = logger;
        _postCommit = postCommit ?? new SessionPostCommitActions();
        _configuration = configuration;
    }

    public async Task<GamingSessionDto> StartSessionAsync(StartSessionRequestDto request, Guid adminUserId, CancellationToken ct = default)
    {
        var deviceId = request.DeviceId;
        if (request.StationId is Guid stationId)
        {
            var assignedDevice = await _sessionRepo.GetAssignedDeviceForStationAsync(stationId, ct);
            if (!assignedDevice.HasValue ||
                (deviceId != Guid.Empty && deviceId != assignedDevice.Value))
                throw new InvalidOperationException("Select an active station with the approved device assigned.");
            deviceId = assignedDevice.Value;
        }

        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null || device.RegistrationStatus != RegistrationStatuses.Approved)
            throw new InvalidOperationException("Session can only be started on an approved PC.");
        if (DeviceState.IsInMaintenance(device, DateTime.UtcNow))
            throw new InvalidOperationException($"PC {device.DeviceCode} is under maintenance and cannot start a new session.");

        // Check if there is already an active session on this PC
        var existingActive = await _sessionRepo.GetActiveSessionForDeviceAsync(deviceId, ct);
        if (existingActive != null)
            throw new SessionConflictException($"PC {device.DeviceCode} already has an active or paused session ({existingActive.Id}).");

        var customer = request.CustomerId is Guid customerId
            ? await _sessionRepo.GetCustomerByIdAsync(customerId, ct)
            : null;
        if (request.CustomerId.HasValue && customer?.IsActive != true)
            throw new InvalidOperationException("Select an active customer profile.");

        var paymentMethod = request.PaymentMethod.ToUpperInvariant();
        if (paymentMethod is not ("CASH" or "UPI" or "CARD" or "WALLET" or "SPLIT"))
            throw new ArgumentException("Select a supported payment method.");

        var pricing = await _pricingEngine.CalculateSessionPriceAsync(
            request.PricingType, request.DurationMinutes, request.PackageId, request.DiscountAmount, DateTime.UtcNow, ct, request.RateId);

        if (request.QuoteReference is not null)
        {
            if (string.IsNullOrWhiteSpace(request.QuoteReference) ||
                !SessionQuoteSigner.TryValidate(request.QuoteReference, _configuration, out var quoted) || quoted is null)
                throw new ArgumentException("The session quote is invalid. Generate a new quote before starting.");
            if (quoted.ExpiresAtTicks <= DateTime.UtcNow.Ticks)
                throw new SessionConflictException("The session quote has expired. Generate a fresh quote before starting.");
            var requestedType = request.PricingType.Trim().ToUpperInvariant();
            if (!string.Equals(quoted.PricingType, requestedType, StringComparison.OrdinalIgnoreCase) ||
                quoted.PackageId != request.PackageId ||
                quoted.RateId != pricing.RateId ||
                (request.RateId.HasValue && quoted.RateId != request.RateId) ||
                quoted.DurationMinutes != pricing.DurationMinutes ||
                quoted.DiscountAmount != pricing.DiscountAmount)
            {
                throw new SessionConflictException("Session selections changed after the quote was generated. Refresh the quote before starting.");
            }
            if (quoted.TotalAmount != pricing.TotalAmount || quoted.GstPercentage != pricing.GstPercentage)
            {
                throw new SessionConflictException("Configured pricing or tax changed since the quote was generated. Refresh the quote before starting.");
            }
        }

        int durationMinutes = pricing.DurationMinutes;
        if (durationMinutes < 1 || durationMinutes > int.MaxValue / 60)
            throw new ArgumentException("The session duration is outside the supported range.");
        var nowUtc = DateTime.UtcNow;
        var endUtc = nowUtc.AddMinutes(durationMinutes);

        var session = new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            StationId = request.StationId,
            CustomerId = request.CustomerId,
            CustomerName = customer?.Name ?? request.CustomerName,
            CustomerPhone = customer is null ? request.CustomerPhone : customer.Phone,
            SessionStatus = SessionStatuses.Active,
            PricingType = request.PricingType.ToUpper(),
            RateId = pricing.RateId,
            AppliedRateName = pricing.AppliedRateName,
            AppliedHourlyRate = pricing.AppliedHourlyRate,
            PackageId = request.PackageId,
            PackageNameSnapshot = pricing.PackageName,
            PackageDurationMinutesSnapshot = pricing.DurationMinutes,
            PackagePriceSnapshot = pricing.BaseAmount,
            AllocatedDurationMinutes = durationMinutes,
            ElapsedSeconds = 0,
            StartTimeUtc = nowUtc,
            EndTimeUtc = endUtc,
            BaseAmount = pricing.BaseAmount,
            DiscountAmount = pricing.DiscountAmount,
            GstPercentageSnapshot = pricing.GstPercentage,
            TaxAmount = pricing.TaxAmount,
            TotalAmount = pricing.TotalAmount,
            PaymentStatus = "PENDING",
            PaymentMethod = paymentMethod,
            CreatedByUserId = adminUserId,
            Notes = request.Notes,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };

        // Create Commercial Invoice (Unique Invoice Number)
        var invoice = new SessionInvoice
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            InvoiceNumber = $"INV-{nowUtc:yyyyMMdd}-{session.Id.ToString()[..8].ToUpper()}",
            Subtotal = session.BaseAmount,
            DiscountAmount = session.DiscountAmount,
            TaxAmount = session.TaxAmount,
            TaxPercentageSnapshot = pricing.GstPercentage,
            TotalAmount = session.TotalAmount,
            Currency = "INR",
            InvoiceStatus = "ISSUED",
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        };
        session.Invoices.Add(invoice);

        // Record Lifecycle Events
        session.Events.Add(new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "SESSION_CREATED",
            ElapsedSecondsAtEvent = 0,
            RemainingSecondsAtEvent = durationMinutes * 60,
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { session.Id, device.DeviceCode, session.CustomerName, durationMinutes, session.TotalAmount }),
            OccurredAt = nowUtc
        });

        session.Events.Add(new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "SESSION_STARTED",
            ElapsedSecondsAtEvent = 0,
            RemainingSecondsAtEvent = durationMinutes * 60,
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { endUtc }),
            OccurredAt = nowUtc
        });

        // Audit Log
        device.DesiredKioskState = "UNLOCKED";
        await _sessionRepo.CreateSessionWithPowerCommandGuardAsync(session, new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_STARTED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { session.Id, device.DeviceCode, session.CustomerName, durationMinutes, session.TotalAmount }),
            OccurredAt = nowUtc
        }, ct);

        // Send UNLOCK command and SessionStarted notification to Agent
        await _postCommit.RunOrDeferAsync(async () =>
        {
            try
            {
                await _cmdService.DispatchCommandAsync(device.Id, adminUserId, CommandTypes.Unlock, "Session started", 300, ct);
                if (_hubContext != null)
                {
                    await _hubContext.Clients.Group($"device_{device.Id}").SendAsync("SessionStarted", new ClientSessionNotificationDto
                    {
                        SessionId = session.Id,
                        DeviceId = session.DeviceId,
                        CustomerName = session.CustomerName,
                        SessionStatus = session.SessionStatus,
                        AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                        ElapsedSeconds = 0,
                        RemainingSeconds = durationMinutes * 60,
                        StartTimeUtc = session.StartTimeUtc,
                        EndTimeUtc = session.EndTimeUtc
                    }, ct);
                }
            }
            catch { }
        });

        return MapToDto(session, device.DeviceCode, device.DisplayName);
    }

    public async Task<GamingSessionDto?> GetSessionByIdAsync(Guid sessionId, CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) return null;
        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto?> GetActiveSessionForDeviceAsync(Guid deviceId, CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetActiveSessionForDeviceAsync(deviceId, ct);
        var now = DateTime.UtcNow;
        return session != null && HasPlayableTime(session, now)
            ? MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "", now)
            : null;
    }

    public async Task<List<GamingSessionDto>> GetAllSessionsAsync(string? status = null, int limit = 100, CancellationToken ct = default)
    {
        var sessions = await _sessionRepo.GetAllSessionsAsync(status, limit, ct);
        return sessions.Select(s => MapToDto(s, s.Device?.DeviceCode ?? "", s.Device?.DisplayName ?? "")).ToList();
    }

    public async Task<List<GamingSessionDto>> GetActiveSessionsAsync(CancellationToken ct = default)
    {
        var sessions = await _sessionRepo.GetActiveSessionsAsync(ct);
        var now = DateTime.UtcNow;
        return sessions.Where(s => HasPlayableTime(s, now))
            .Select(s => MapToDto(s, s.Device?.DeviceCode ?? "", s.Device?.DisplayName ?? "", now))
            .ToList();
    }

    public async Task<GamingSessionDto> PauseSessionAsync(Guid sessionId, Guid adminUserId, CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus != SessionStatuses.Active)
            throw new SessionConflictException($"Cannot pause session in {session.SessionStatus} state.");

        var now = DateTime.UtcNow;
        EnsurePlayable(session, now, "pause");
        session.SessionStatus = SessionStatuses.Paused;
        session.PausedAtUtc = now;
        session.UpdatedAt = now;
        if (session.Device != null) session.Device.DesiredKioskState = "LOCKED";
        var remaining = RemainingSeconds(session, now);
        session.ElapsedSeconds = AllocatedSeconds(session) - remaining;

        var sessionEvent = new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "SESSION_PAUSED",
            ElapsedSecondsAtEvent = session.ElapsedSeconds,
            RemainingSecondsAtEvent = remaining,
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { pausedAt = now }),
            OccurredAt = now
        };
        var audit = new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_PAUSED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { pausedAt = now }),
            OccurredAt = now
        };
        await _sessionRepo.SaveLifecycleAsync(session, sessionEvent, audit, ct);

        // Lock Workstation on Pause & notify Agent
        await _postCommit.RunOrDeferAsync(async () =>
        {
            try
            {
                await _cmdService.DispatchCommandAsync(session.DeviceId, adminUserId, CommandTypes.Lock, "Session paused", 300, ct);
                if (_hubContext != null)
                {
                    await _hubContext.Clients.Group($"device_{session.DeviceId}").SendAsync("SessionPaused", new ClientSessionNotificationDto
                    {
                        SessionId = session.Id,
                        DeviceId = session.DeviceId,
                        CustomerName = session.CustomerName,
                        SessionStatus = session.SessionStatus,
                        AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                        ElapsedSeconds = session.ElapsedSeconds,
                        RemainingSeconds = remaining,
                        StartTimeUtc = session.StartTimeUtc,
                        EndTimeUtc = session.EndTimeUtc,
                        PausedAtUtc = session.PausedAtUtc
                    }, ct);
                }
            }
            catch { }
        });

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> ResumeSessionAsync(Guid sessionId, Guid adminUserId, CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus != SessionStatuses.Paused)
            throw new SessionConflictException($"Cannot resume session in {session.SessionStatus} state.");

        var now = DateTime.UtcNow;
        EnsurePlayable(session, now, "resume");
        var pauseDuration = now - session.PausedAtUtc!.Value;
        int pauseDurationSeconds = (int)pauseDuration.TotalSeconds;
        session.TotalPausedSeconds += pauseDurationSeconds;
        session.PausedAtUtc = null;
        session.SessionStatus = SessionStatuses.Active;
        if (session.Device != null) session.Device.DesiredKioskState = "UNLOCKED";
        
        session.EndTimeUtc = session.EndTimeUtc!.Value.Add(pauseDuration);
        session.UpdatedAt = now;
        var remaining = RemainingSeconds(session, now);
        session.ElapsedSeconds = AllocatedSeconds(session) - remaining;

        var sessionEvent = new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "SESSION_RESUMED",
            ElapsedSecondsAtEvent = session.ElapsedSeconds,
            RemainingSecondsAtEvent = remaining,
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { resumedAt = now, pauseDurationSeconds }),
            OccurredAt = now
        };
        var audit = new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_RESUMED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { resumedAt = now, totalPausedSeconds = session.TotalPausedSeconds }),
            OccurredAt = now
        };
        await _sessionRepo.SaveLifecycleAsync(session, sessionEvent, audit, ct);

        // Unlock Workstation & notify Agent
        await _postCommit.RunOrDeferAsync(async () =>
        {
            try
            {
                await _cmdService.DispatchCommandAsync(session.DeviceId, adminUserId, CommandTypes.Unlock, "Session resumed", 300, ct);
                if (_hubContext != null)
                {
                    await _hubContext.Clients.Group($"device_{session.DeviceId}").SendAsync("SessionResumed", new ClientSessionNotificationDto
                    {
                        SessionId = session.Id,
                        DeviceId = session.DeviceId,
                        CustomerName = session.CustomerName,
                        SessionStatus = session.SessionStatus,
                        AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                        ElapsedSeconds = session.ElapsedSeconds,
                        RemainingSeconds = remaining,
                        StartTimeUtc = session.StartTimeUtc,
                        EndTimeUtc = session.EndTimeUtc
                    }, ct);
                }
            }
            catch { }
        });

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> ExtendSessionAsync(Guid sessionId, ExtendSessionRequestDto request, Guid adminUserId, CancellationToken ct = default)
        => await ExtendSessionCoreAsync(sessionId, request, adminUserId, null, ct);

    private async Task<GamingSessionDto> ExtendSessionCoreAsync(Guid sessionId, ExtendSessionRequestDto request, Guid adminUserId, SessionExtensionRequest? extensionRequest, CancellationToken ct)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (extensionRequest != null && (extensionRequest.SessionId != session.Id || extensionRequest.DeviceId != session.DeviceId || extensionRequest.RequestStatus != ExtensionRequestStatuses.Pending))
            throw new InvalidOperationException("Extension request is not pending for this device and session.");
        if (request.AdditionalMinutes < 1 || request.AdditionalMinutes > 480)
            throw new ArgumentException("Extension duration must be between 1 and 480 minutes.");
        if (request.CustomPrice.HasValue)
            throw new InvalidOperationException("Custom extension prices are not supported; configure the hourly rate.");

        var now = DateTime.UtcNow;
        EnsurePlayable(session, now, "extend");
        var pricing = await _pricingEngine.CalculateSessionPriceAsync("HOURLY", request.AdditionalMinutes, null, 0, now, ct);
        decimal price = pricing.TotalAmount;
        if (extensionRequest != null && extensionRequest.CalculatedAmount != price)
            throw new InvalidOperationException("The configured price has changed since the request; obtain a new quote before approval.");

        now = DateTime.UtcNow;
        EnsurePlayable(session, now, "extend");
        if ((long)session.AllocatedDurationMinutes + request.AdditionalMinutes > int.MaxValue / 60)
            throw new ArgumentException("The total session duration is too large.");

        session.AllocatedDurationMinutes += request.AdditionalMinutes;
        session.EndTimeUtc = session.EndTimeUtc!.Value.AddMinutes(request.AdditionalMinutes);
        var remaining = RemainingSeconds(session, now);
        session.ElapsedSeconds = AllocatedSeconds(session) - remaining;
        session.BaseAmount += price;
        session.TotalAmount += price;
        session.TaxAmount += pricing.TaxAmount;
        if (price > 0) session.PaymentStatus = session.PaymentStatus == PaymentStatuses.Paid ? "PARTIALLY_PAID" : "PENDING";
        session.UpdatedAt = now;

        // Create Extension Invoice
        var extInvoice = new SessionInvoice
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            InvoiceNumber = $"INV-{now:yyyyMMdd}-{Guid.NewGuid().ToString()[..8].ToUpper()}",
            Subtotal = price,
            DiscountAmount = 0.00m,
            TaxAmount = pricing.TaxAmount,
            TaxPercentageSnapshot = pricing.GstPercentage,
            TotalAmount = price,
            Currency = "INR",
            InvoiceStatus = "ISSUED",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var sessionEvent = new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "EXTENSION_APPROVED",
            ElapsedSecondsAtEvent = session.ElapsedSeconds,
            RemainingSecondsAtEvent = remaining,
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { additionalMinutes = request.AdditionalMinutes, price }),
            OccurredAt = now
        };

        // Audit Log
        var audit = new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_EXTENDED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { additionalMinutes = request.AdditionalMinutes, price, requestId = extensionRequest?.Id }),
            OccurredAt = now
        };

        if (extensionRequest != null)
        {
            extensionRequest.RequestStatus = ExtensionRequestStatuses.Approved;
            extensionRequest.CalculatedAmount = price;
            extensionRequest.ReviewedByUserId = adminUserId;
            extensionRequest.ReviewedAt = now;
            extensionRequest.AdminNotes = request.Notes;
        }
        await _sessionRepo.SaveExtensionAsync(session, extensionRequest, extInvoice, sessionEvent, audit, ct);

        // Send the new remaining time to the PC now instead of waiting for the next timer tick.
        try
        {
            if (_hubContext != null)
            {
                await _hubContext.Clients.Group($"device_{session.DeviceId}").SendAsync("SessionUpdated", new ClientSessionNotificationDto
                {
                    SessionId = session.Id,
                    DeviceId = session.DeviceId,
                    CustomerName = session.CustomerName,
                    SessionStatus = session.SessionStatus,
                    AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                    ElapsedSeconds = session.ElapsedSeconds,
                    RemainingSeconds = remaining,
                    StartTimeUtc = session.StartTimeUtc,
                    EndTimeUtc = session.EndTimeUtc,
                    PausedAtUtc = session.PausedAtUtc
                }, ct);
            }
        }
        catch { }

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> EndSessionAsync(Guid sessionId, Guid adminUserId, string reason = "ADMIN_ENDED", CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus == SessionStatuses.Completed)
            return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");

        var now = DateTime.UtcNow;
        if (session.SessionStatus is not (SessionStatuses.Active or SessionStatuses.Paused))
            throw new SessionConflictException($"Cannot end a session in {session.SessionStatus} state.");
        CloseSession(session, SessionStatuses.Completed, now);

        var sessionEvent = new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "SESSION_TERMINATED",
            ElapsedSecondsAtEvent = session.ElapsedSeconds,
            RemainingSecondsAtEvent = 0,
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { reason }),
            OccurredAt = now
        };
        var audit = new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_COMPLETED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { reason }),
            OccurredAt = now
        };
        await _sessionRepo.SaveLifecycleAsync(session, sessionEvent, audit, ct);

        // The repository already committed the durable lock intent with completion.
        await _postCommit.RunOrDeferAsync(async () =>
        {
            try
            {
                if (_hubContext != null)
                {
                    await _hubContext.Clients.Group($"device_{session.DeviceId}").SendAsync("SessionEnded", new ClientSessionEndedNotificationDto
                    {
                        SessionId = session.Id,
                        DeviceId = session.DeviceId,
                        Reason = reason,
                        EndedAtUtc = now
                    }, ct);
                }
            }
            catch (Exception ex) { _logger?.LogWarning(ex, "Session {SessionId} ended but its Agent notification failed.", session.Id); }
        });

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> CancelSessionAsync(Guid sessionId, Guid adminUserId, string reason = "ADMIN_CANCELLED", CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus is not (SessionStatuses.Created or SessionStatuses.Active or SessionStatuses.Paused))
            throw new SessionConflictException($"Cannot cancel a session in {session.SessionStatus} state.");
        var netPaid = session.Payments.Where(p => p.PaymentStatus is "PAID" or "REFUNDED").Sum(p => p.Amount);
        if (netPaid != 0)
            throw new SessionConflictException("Confirm any outstanding refund before cancelling this session.");

        var now = DateTime.UtcNow;
        CloseSession(session, SessionStatuses.Cancelled, now);
        session.PaymentStatus = session.Payments.Any(p => p.PaymentStatus == "REFUNDED") ? PaymentStatuses.Refunded : "PENDING";
        var cancelledInvoices = session.Invoices.Where(i => i.InvoiceStatus is "ISSUED" or "PARTIALLY_PAID").ToList();
        foreach (var invoice in cancelledInvoices) { invoice.InvoiceStatus = "CANCELLED"; invoice.UpdatedAtUtc = now; }

        var sessionEvent = new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "SESSION_CANCELLED",
            ElapsedSecondsAtEvent = session.ElapsedSeconds,
            RemainingSecondsAtEvent = 0,
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { reason }),
            OccurredAt = now
        };

        var audit = new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_CANCELLED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { reason }),
            OccurredAt = now
        };
        await _sessionRepo.SaveCancellationAsync(session, cancelledInvoices, sessionEvent, audit, ct);

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> ApplyDiscountAsync(Guid sessionId, ApplyDiscountRequestDto request, Guid adminUserId, CancellationToken ct = default)
    {
        if (request.DiscountAmount <= 0)
            throw new ArgumentException("Discount amount must be positive.");

        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus == SessionStatuses.Cancelled || session.SessionStatus == SessionStatuses.Completed)
            throw new InvalidOperationException("Cannot apply discount to a completed or cancelled session.");
        if (session.DiscountAmount + request.DiscountAmount > session.BaseAmount)
            throw new InvalidOperationException("Total discount cannot exceed base amount.");

        session.DiscountAmount += request.DiscountAmount;
        session.TotalAmount = Math.Max(0, session.BaseAmount - session.DiscountAmount);
        session.TaxAmount = Math.Round(session.TotalAmount * (session.GstPercentageSnapshot / (100.0m + session.GstPercentageSnapshot)), 2);
        session.UpdatedAt = DateTime.UtcNow;

        await _sessionRepo.UpdateSessionAsync(session, ct);

        var latestInvoice = (await _sessionRepo.GetInvoicesForSessionAsync(session.Id, ct)).LastOrDefault();
        if (latestInvoice != null)
        {
            await _sessionRepo.AddPaymentAsync(new SessionPayment
            {
                Id = Guid.NewGuid(),
                InvoiceId = latestInvoice.Id,
                SessionId = session.Id,
                PaymentType = "ADJUSTMENT",
                Amount = -request.DiscountAmount,
                Currency = "INR",
                PaymentMethod = "CASH",
                PaymentStatus = PaymentStatuses.Paid,
                IdempotencyKey = Guid.NewGuid().ToString(),
                RecordedByUserId = adminUserId,
                PaidAt = DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            }, ct);
        }

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<List<SessionPackageDto>> GetPackagesAsync(CancellationToken ct = default)
    {
        var packages = await _sessionRepo.GetActivePackagesAsync(ct);
        return packages.Select(p => new SessionPackageDto
        {
            Id = p.Id,
            Name = p.Name,
            Description = p.Description,
            DurationMinutes = p.DurationMinutes,
            Price = p.Price,
            IsActive = p.IsActive
        }).ToList();
    }

    public async Task<PriceCalculationResultDto> CalculatePriceAsync(string pricingType, int durationMinutes, Guid? packageId = null, decimal discount = 0, CancellationToken ct = default, Guid? rateId = null)
        => await _pricingEngine.CalculateSessionPriceAsync(pricingType, durationMinutes, packageId, discount, DateTime.UtcNow, ct, rateId);

    public async Task<SessionExtensionRequestDto> RequestExtensionAsync(Guid sessionId, int additionalMinutes, CancellationToken ct = default)
    {
        if (additionalMinutes < 1 || additionalMinutes > 480)
            throw new ArgumentException("Extension duration must be between 1 and 480 minutes.");
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        EnsurePlayable(session, DateTime.UtcNow, "request an extension for");

        var pricing = await _pricingEngine.CalculateSessionPriceAsync("HOURLY", additionalMinutes, null, 0, DateTime.UtcNow, ct);

        var now = DateTime.UtcNow;
        EnsurePlayable(session, now, "request an extension for");
        session.UpdatedAt = now;
        var extReq = new SessionExtensionRequest
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            RequestedDurationMinutes = additionalMinutes,
            CalculatedAmount = pricing.TotalAmount,
            RequestStatus = ExtensionRequestStatuses.Pending,
            RequestedAt = now
        };

        await _sessionRepo.AddExtensionRequestAsync(session, extReq, ct);

        return new SessionExtensionRequestDto
        {
            Id = extReq.Id,
            SessionId = extReq.SessionId,
            DeviceId = extReq.DeviceId,
            DeviceCode = session.Device?.DeviceCode ?? "",
            CustomerName = session.CustomerName,
            RequestedDurationMinutes = extReq.RequestedDurationMinutes,
            CalculatedAmount = extReq.CalculatedAmount,
            RequestStatus = extReq.RequestStatus,
            RequestedAt = extReq.RequestedAt
        };
    }

    public async Task<List<SessionExtensionRequestDto>> GetPendingExtensionRequestsAsync(CancellationToken ct = default)
    {
        var requests = await _sessionRepo.GetPendingExtensionRequestsAsync(ct);
        return requests.Select(r => new SessionExtensionRequestDto
        {
            Id = r.Id,
            SessionId = r.SessionId,
            DeviceId = r.DeviceId,
            DeviceCode = r.Device?.DeviceCode ?? "",
            CustomerName = r.Session?.CustomerName ?? "",
            RequestedDurationMinutes = r.RequestedDurationMinutes,
            CalculatedAmount = r.CalculatedAmount,
            RequestStatus = r.RequestStatus,
            AdminNotes = r.AdminNotes,
            RequestedAt = r.RequestedAt,
            ReviewedAt = r.ReviewedAt
        }).ToList();
    }

    public async Task<SessionExtensionRequestDto> ReviewExtensionRequestAsync(Guid requestId, ReviewExtensionRequestDto review, Guid adminUserId, CancellationToken ct = default)
    {
        var req = await _sessionRepo.GetExtensionRequestByIdAsync(requestId, ct);
        if (req == null) throw new KeyNotFoundException("Extension request not found.");
        if (req.RequestStatus != ExtensionRequestStatuses.Pending)
            throw new SessionConflictException("Extension request already reviewed.");

        var now = DateTime.UtcNow;

        if (review.Approved)
        {
            await ExtendSessionCoreAsync(req.SessionId, new ExtendSessionRequestDto
            {
                AdditionalMinutes = req.RequestedDurationMinutes,
                PaymentMethod = review.PaymentMethod,
                Notes = review.AdminNotes
            }, adminUserId, req, ct);
        }
        else
        {
            req.RequestStatus = ExtensionRequestStatuses.Rejected;
            req.ReviewedByUserId = adminUserId;
            req.ReviewedAt = now;
            req.AdminNotes = review.AdminNotes;
            await _sessionRepo.RejectExtensionRequestAsync(req, new AuditLog
            {
                UserId = adminUserId, Action = "EXTENSION_REJECTED", TargetType = "SessionExtensionRequest",
                TargetId = req.Id, Details = JsonSerializer.Serialize(new { req.SessionId, req.DeviceId }), OccurredAt = now
            }, ct);
        }

        if (_hubContext != null && !_sessionRepo.HasActiveTransaction)
        {
            var notification = new ExtensionReviewNotificationDto { RequestId = req.Id, SessionId = req.SessionId,
                DeviceId = req.DeviceId, Status = req.RequestStatus, AdditionalMinutes = req.RequestedDurationMinutes };
            try
            {
                await _hubContext.Clients.Group($"device_{req.DeviceId}").SendAsync("ExtensionReviewed", notification, ct);
                await _hubContext.Clients.Group("AdminDashboard").SendAsync("ExtensionReviewed", notification, ct);
            }
            catch (Exception ex) { _logger?.LogWarning(ex, "Extension review {RequestId} was committed but notification delivery failed.", req.Id); }
        }

        return new SessionExtensionRequestDto
        {
            Id = req.Id,
            SessionId = req.SessionId,
            DeviceId = req.DeviceId,
            DeviceCode = req.Device?.DeviceCode ?? "",
            CustomerName = req.Session?.CustomerName ?? "",
            RequestedDurationMinutes = req.RequestedDurationMinutes,
            CalculatedAmount = req.CalculatedAmount,
            RequestStatus = req.RequestStatus,
            AdminNotes = req.AdminNotes,
            RequestedAt = req.RequestedAt,
            ReviewedAt = req.ReviewedAt
        };
    }

    public async Task SyncSessionTimersAsync(CancellationToken ct = default)
    {
        var activeSessions = await _sessionRepo.GetActiveSessionsAsync(ct);
        var now = DateTime.UtcNow;

        foreach (var session in activeSessions)
        {
            if (session.SessionStatus != SessionStatuses.Active || session.EndTimeUtc is not DateTime deadline || deadline > now)
                continue;

            CloseSession(session, SessionStatuses.Completed, deadline);
            session.UpdatedAt = now;
            var sessionEvent = new SessionEvent
            {
                SessionId = session.Id,
                DeviceId = session.DeviceId,
                EventType = "SESSION_EXPIRED",
                ElapsedSecondsAtEvent = session.ElapsedSeconds,
                RemainingSecondsAtEvent = 0,
                ActorType = "SYSTEM",
                EventData = JsonSerializer.Serialize(new { expiredAt = deadline }),
                OccurredAt = now
            };

            try
            {
                await _sessionRepo.SaveLifecycleAsync(session, sessionEvent, null, ct);
            }
            catch (SessionConflictException)
            {
                // A concurrent operation changed the session. The next poll reads the committed state.
                continue;
            }

            try
            {
                if (_hubContext != null)
                {
                    await _hubContext.Clients.Group($"device_{session.DeviceId}").SendAsync("SessionExpired", new ClientSessionEndedNotificationDto
                    {
                        SessionId = session.Id,
                        DeviceId = session.DeviceId,
                        Reason = "Session duration expired",
                        EndedAtUtc = deadline
                    }, ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger?.LogWarning(ex, "Session {SessionId} expired but its Agent notification failed.", session.Id);
            }
        }
    }

    public async Task<List<SessionEventDto>> GetSessionEventsAsync(Guid sessionId, CancellationToken ct = default)
    {
        var events = await _sessionRepo.GetEventsForSessionAsync(sessionId, ct);
        return events.Select(e => new SessionEventDto
        {
            Id = e.Id,
            SessionId = e.SessionId,
            DeviceId = e.DeviceId,
            EventType = e.EventType,
            ElapsedSecondsAtEvent = e.ElapsedSecondsAtEvent,
            RemainingSecondsAtEvent = e.RemainingSecondsAtEvent,
            ActorType = e.ActorType,
            EventData = e.EventData,
            OccurredAt = e.OccurredAt
        }).ToList();
    }

    public async Task<List<SessionRateDto>> GetRatesAsync(CancellationToken ct = default)
    {
        var rates = await _sessionRepo.GetActiveRatesAsync(ct);
        return rates.Select(r => new SessionRateDto
        {
            Id = r.Id,
            Name = r.Name,
            Description = r.Description,
            HourlyRate = r.HourlyRate,
            WeekendRate = r.WeekendRate,
            PeakRate = r.PeakRate,
            PeakStartHour = r.PeakStartHour,
            PeakEndHour = r.PeakEndHour,
            IsActive = r.IsActive,
            IsDefault = r.IsDefault
        }).ToList();
    }

    private static DateTime? TimerReference(GamingSession session, DateTime now) =>
        session.SessionStatus switch
        {
            SessionStatuses.Active => now,
            SessionStatuses.Paused when session.PausedAtUtc <= now => session.PausedAtUtc,
            _ => null
        };

    private static bool HasPlayableTime(GamingSession session, DateTime now) =>
        session.ActualEndTimeUtc == null && TimerReference(session, now) is DateTime reference &&
        session.EndTimeUtc > reference;

    private static void EnsurePlayable(GamingSession session, DateTime now, string operation)
    {
        if (session.SessionStatus is not (SessionStatuses.Active or SessionStatuses.Paused))
            throw new SessionConflictException($"Cannot {operation} a session in {session.SessionStatus} state.");
        if (!HasPlayableTime(session, now))
            throw new SessionConflictException($"Cannot {operation} this session because it has no recoverable play time.");
    }

    private static int AllocatedSeconds(GamingSession session) =>
        (int)Math.Min(int.MaxValue, (long)session.AllocatedDurationMinutes * 60);

    private static int RemainingSeconds(GamingSession session, DateTime now) =>
        TimerReference(session, now) is DateTime reference && session.EndTimeUtc is DateTime deadline
            ? (int)Math.Clamp(Math.Ceiling((deadline - reference).TotalSeconds), 0, AllocatedSeconds(session))
            : 0;

    private static void CloseSession(GamingSession session, string status, DateTime endedAt)
    {
        if (HasPlayableTime(session, endedAt))
            session.ElapsedSeconds = AllocatedSeconds(session) - RemainingSeconds(session, endedAt);
        else if (session.SessionStatus == SessionStatuses.Active && session.EndTimeUtc <= endedAt)
            session.ElapsedSeconds = AllocatedSeconds(session);

        if (session.SessionStatus == SessionStatuses.Paused && session.PausedAtUtc is DateTime pausedAt && pausedAt <= endedAt)
            session.TotalPausedSeconds += (int)(endedAt - pausedAt).TotalSeconds;

        session.PausedAtUtc = null;
        session.SessionStatus = status;
        session.ActualEndTimeUtc = endedAt;
        session.UpdatedAt = endedAt;
        if (session.Device != null) session.Device.DesiredKioskState = "LOCKED";
    }

    private static GamingSessionDto MapToDto(GamingSession s, string deviceCode, string deviceDisplayName, DateTime? evaluatedAt = null)
    {
        var now = evaluatedAt ?? DateTime.UtcNow;
        var remaining = RemainingSeconds(s, now);
        var elapsed = TimerReference(s, now).HasValue && s.EndTimeUtc.HasValue
            ? AllocatedSeconds(s) - remaining
            : s.ElapsedSeconds;

        return new GamingSessionDto
        {
            Id = s.Id,
            DeviceId = s.DeviceId,
            CustomerId = s.CustomerId,
            DeviceCode = deviceCode,
            DeviceDisplayName = deviceDisplayName,
            CustomerName = s.CustomerName,
            CustomerPhone = s.CustomerPhone,
            SessionStatus = s.SessionStatus,
            PricingType = s.PricingType,
            RateId = s.RateId,
            AppliedRateName = s.AppliedRateName,
            AppliedHourlyRate = s.AppliedHourlyRate,
            PackageId = s.PackageId,
            PackageName = s.PackageNameSnapshot ?? s.Package?.Name,
            AllocatedDurationMinutes = s.AllocatedDurationMinutes,
            ElapsedSeconds = elapsed,
            RemainingSeconds = remaining,
            StartTimeUtc = s.StartTimeUtc,
            EndTimeUtc = s.EndTimeUtc,
            ActualEndTimeUtc = s.ActualEndTimeUtc,
            PausedAtUtc = s.PausedAtUtc,
            TotalPausedSeconds = s.TotalPausedSeconds,
            BaseAmount = s.BaseAmount,
            DiscountAmount = s.DiscountAmount,
            GstPercentage = s.GstPercentageSnapshot,
            TaxAmount = s.TaxAmount,
            TotalAmount = s.TotalAmount,
            PaymentStatus = s.PaymentStatus,
            PaymentMethod = s.PaymentMethod,
            Notes = s.Notes,
            CreatedAt = s.CreatedAt
        };
    }
}
