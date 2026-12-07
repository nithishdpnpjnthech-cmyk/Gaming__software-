using System.Security.Cryptography.X509Certificates;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using GamingCafe.Api.Authentication;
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
        if (credential == null || credential.DeviceId != device.Id || credential.CredentialStatus != CredentialStatuses.Active)
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = request.DeviceId,
                EventType = "DEVICE_CHALLENGE_INVALID_CREDENTIAL",
                Outcome = "DENIED",
                Details = $"Credential for thumbprint {request.CertificateThumbprint} not active or mismatched"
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
    Task<bool> ApproveDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default);
    Task<bool> RejectDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default);
    Task<bool> RevokeDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default);
    Task<List<Device>> GetAllDevicesAsync(string? status = null, CancellationToken ct = default);
    Task<Device?> GetDeviceByIdAsync(Guid deviceId, CancellationToken ct = default);
    Task<bool> UpdateDisplayNameAsync(Guid deviceId, string displayName, CancellationToken ct = default);
    Task<bool> SetMaintenanceModeAsync(Guid deviceId, bool isMaintenance, string? reason, Guid adminUserId, CancellationToken ct = default);
}

public class DeviceService : IDeviceService
{
    private readonly IDeviceRepository _deviceRepo;
    private readonly ILogRepository _logRepo;

    public DeviceService(IDeviceRepository deviceRepo, ILogRepository logRepo)
    {
        _deviceRepo = deviceRepo;
        _logRepo = logRepo;
    }

    public async Task<DeviceRegistrationResponseDto> RegisterDeviceAsync(DeviceRegistrationRequestDto request, CancellationToken ct = default)
    {
        var existing = await _deviceRepo.GetByCodeAsync(request.DeviceCode, ct);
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
            existing.Hostname = request.Hostname;
            existing.HardwareFingerprintHash = request.HardwareFingerprintHash;
            existing.AgentVersion = request.AgentVersion;
            if (existing.RegistrationStatus == RegistrationStatuses.Rejected)
            {
                var rejectedCredential = existing.Credentials.First();
                rejectedCredential.CredentialStatus = CredentialStatuses.Pending;
                rejectedCredential.RevokedAt = null;
            }
            existing.RegistrationStatus = RegistrationStatuses.Pending;
            existing.UpdatedAt = DateTime.UtcNow;

            await _deviceRepo.UpdateAsync(existing, ct);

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
            DeviceCode = request.DeviceCode.ToUpper(),
            DisplayName = request.DisplayName,
            Hostname = request.Hostname,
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

    public async Task<bool> ApproveDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;
        if (device.RegistrationStatus == RegistrationStatuses.Approved)
            return true;
        if (device.RegistrationStatus != RegistrationStatuses.Pending || device.Credentials.Count != 1)
            return false;
        var credential = device.Credentials.First();
        if (credential.CredentialStatus != CredentialStatuses.Pending)
            return false;

        device.RegistrationStatus = RegistrationStatuses.Approved;
        device.ApprovedBy = adminUserId;
        device.ApprovedAt = DateTime.UtcNow;
        device.UpdatedAt = DateTime.UtcNow;

        credential.CredentialStatus = CredentialStatuses.Active;
        credential.IssuedAt = DateTime.UtcNow;
        credential.ExpiresAt = DateTime.UtcNow.AddYears(1);
        await _deviceRepo.UpdateAsync(device, ct);

        await _logRepo.AddAuditLogAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "DEVICE_APPROVED",
            TargetType = "Device",
            TargetId = device.Id,
            Details = JsonSerializer.Serialize(new { device.DeviceCode, device.DisplayName }),
            OccurredAt = DateTime.UtcNow
        }, ct);

        await _logRepo.AddSecurityEventAsync(new SecurityEvent
        {
            DeviceId = device.Id,
            EventType = "DEVICE_CREDENTIAL_PROVISIONED",
            Outcome = "SUCCESS",
            Details = $"Device {device.DeviceCode} approved by admin {adminUserId}. Credential activated."
        }, ct);

        return true;
    }

    public async Task<bool> RejectDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;

        device.RegistrationStatus = RegistrationStatuses.Rejected;
        device.UpdatedAt = DateTime.UtcNow;
        await _deviceRepo.UpdateAsync(device, ct);

        foreach (var cred in device.Credentials)
        {
            cred.CredentialStatus = CredentialStatuses.Revoked;
            cred.RevokedAt = DateTime.UtcNow;
            await _deviceRepo.UpdateCredentialAsync(cred, ct);
        }

        await _logRepo.AddAuditLogAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "DEVICE_REJECTED",
            TargetType = "Device",
            TargetId = device.Id,
            Details = JsonSerializer.Serialize(new { device.DeviceCode }),
            OccurredAt = DateTime.UtcNow
        }, ct);

        return true;
    }

    public async Task<bool> RevokeDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;

        device.RegistrationStatus = RegistrationStatuses.Revoked;
        device.UpdatedAt = DateTime.UtcNow;
        await _deviceRepo.UpdateAsync(device, ct);

        foreach (var cred in device.Credentials)
        {
            cred.CredentialStatus = CredentialStatuses.Revoked;
            cred.RevokedAt = DateTime.UtcNow;
            await _deviceRepo.UpdateCredentialAsync(cred, ct);
        }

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

        return true;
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

    public async Task<bool> SetMaintenanceModeAsync(Guid deviceId, bool isMaintenance, string? reason, Guid adminUserId, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;

        var now = DateTime.UtcNow;
        device.IsMaintenance = isMaintenance;
        device.MaintenanceReason = isMaintenance ? (string.IsNullOrWhiteSpace(reason) ? "Marked for maintenance by administrator" : reason.Trim()) : null;
        device.UpdatedAt = now;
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
    private readonly ICommandRepository _commandRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly ILogRepository _logRepo;
    private readonly IHubContext<AgentHub>? _hubContext;
    private readonly IWakeOnLanSender? _wakeOnLan;

    public DeviceCommandService(
        ICommandRepository commandRepo,
        IDeviceRepository deviceRepo,
        ILogRepository logRepo,
        IHubContext<AgentHub>? hubContext = null,
        IWakeOnLanSender? wakeOnLan = null)
    {
        _commandRepo = commandRepo;
        _deviceRepo = deviceRepo;
        _logRepo = logRepo;
        _hubContext = hubContext;
        _wakeOnLan = wakeOnLan;
    }

    public async Task<DeviceCommand?> DispatchCommandAsync(
        Guid deviceId, Guid requestedBy, string commandType, string? reason, int expirySeconds = 300, CancellationToken ct = default)
    {
        if (!CommandTypes.AllowedCommands.Contains(commandType.ToUpper()))
            throw new ArgumentException($"Command '{commandType}' is not in the allowed command allowlist.");

        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null || device.RegistrationStatus != RegistrationStatuses.Approved)
            throw new InvalidOperationException("Commands can only be dispatched to approved devices.");

        var command = new DeviceCommand
        {
            Id = Guid.NewGuid(),
            DeviceId = deviceId,
            RequestedBy = requestedBy,
            CommandType = commandType.ToUpper(),
            CommandStatus = "DISPATCHED",
            Reason = reason,
            RequestedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddSeconds(expirySeconds),
            DispatchedAt = DateTime.UtcNow
        };

        await _commandRepo.AddCommandAsync(command, ct);

        await _commandRepo.AddCommandLogAsync(new DeviceCommandLog
        {
            CommandId = command.Id,
            EventType = "DISPATCHED",
            Details = $"Dispatched command {command.CommandType} to device {device.DeviceCode}",
            EventTime = DateTime.UtcNow
        }, ct);

        await _logRepo.AddAuditLogAsync(new AuditLog
        {
            UserId = requestedBy,
            Action = "COMMAND_DISPATCHED",
            TargetType = "DeviceCommand",
            TargetId = command.Id,
            Details = JsonSerializer.Serialize(new { deviceId, commandType, reason }),
            OccurredAt = DateTime.UtcNow
        }, ct);

        // A sleeping or powered-off PC cannot receive SignalR messages, so the server sends the
        // magic packet itself and records the outcome. "Sent" does not prove the PC woke up:
        // the PC's own heartbeat (Online status) is the confirmation.
        if (command.CommandType == CommandTypes.Wake)
        {
            await CompleteWakeAsync(command, device, ct);
            return command;
        }

        if (_hubContext != null)
        {
            await _hubContext.Clients.Group($"device_{deviceId}").SendAsync("ReceiveCommand", new DeviceCommandDto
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

    private async Task CompleteWakeAsync(DeviceCommand command, Device device, CancellationToken ct)
    {
        var targets = device.NetworkInterfaces
            .Where(n => WakeOnLanPacket.ParseMac(n.MacAddress) != null)
            .OrderByDescending(n => n.IsPrimary)
            .Select(n => new WakeOnLanTarget(n.MacAddress, n.SubnetCidr))
            .ToList();

        string? error = null;
        int sent = 0;
        if (targets.Count == 0)
            error = "No valid MAC address is on record for this device. The agent reports it at enrollment.";
        else if (_wakeOnLan == null)
            error = "Wake-on-LAN sending is not configured on this server.";
        else
        {
            try { sent = await _wakeOnLan.SendAsync(targets, ct); }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ObjectDisposedException)
            { error = "The server could not send the Wake-on-LAN packet."; }
            if (error == null && sent == 0) error = "The server could not send the Wake-on-LAN packet.";
        }

        command.CommandStatus = error == null ? "SUCCEEDED" : "FAILED";
        command.CompletedAt = DateTime.UtcNow;
        command.ErrorMessage = error;
        await _commandRepo.UpdateCommandAsync(command, ct);
        await _commandRepo.AddCommandLogAsync(new DeviceCommandLog
        {
            CommandId = command.Id,
            EventType = command.CommandStatus,
            Details = error ?? $"Magic packet sent by the server for {sent} network interface(s). The PC shows Online once its agent reconnects.",
            EventTime = DateTime.UtcNow
        }, ct);
    }

    public async Task<bool> AcknowledgeCommandAsync(CommandAckDto ack, CancellationToken ct = default)
    {
        var status = ack.Status?.ToUpperInvariant();
        if (status is not ("SUCCEEDED" or "FAILED" or "EXPIRED")) return false;
        var command = await _commandRepo.GetByIdAsync(ack.CommandId, ct);
        if (command == null || command.DeviceId != ack.DeviceId) return false;
        if (command.CommandStatus is "SUCCEEDED" or "FAILED" or "EXPIRED" or "CANCELLED")
            return command.CommandStatus == status;
        if (command.CommandStatus is not ("PENDING" or "DISPATCHED" or "ACKNOWLEDGED")) return false;

        command.CommandStatus = status;
        command.CompletedAt = DateTime.UtcNow;
        command.ErrorMessage = ack.ErrorMessage;

        try { await _commandRepo.UpdateCommandAsync(command, ct); }
        catch (DbUpdateConcurrencyException) { return false; }

        await _commandRepo.AddCommandLogAsync(new DeviceCommandLog
        {
            CommandId = command.Id,
            EventType = status,
            Details = ack.ErrorMessage ?? "Command acknowledged by agent",
            EventTime = DateTime.UtcNow
        }, ct);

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

        int timeoutSeconds = 15;
        var timeoutSetting = await _settingsRepo.GetSettingValueAsync("heartbeat_timeout_seconds", ct);
        if (!string.IsNullOrEmpty(timeoutSetting))
        {
            if (int.TryParse(timeoutSetting.Trim('"', ' '), out var s))
                timeoutSeconds = s;
        }

        var cutoff = DateTime.UtcNow.AddSeconds(-timeoutSeconds);

        var deviceSummaries = devices.Select(d =>
        {
            bool isOnline = d.RegistrationStatus == RegistrationStatuses.Approved &&
                            d.Status?.LastSeenAt.HasValue == true &&
                            d.Status.LastSeenAt.Value >= cutoff;

            return new DeviceTelemetrySummaryDto
            {
                Id = d.Id,
                DeviceCode = d.DeviceCode,
                DisplayName = d.DisplayName,
                RegistrationStatus = d.RegistrationStatus,
                IsOnline = isOnline,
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
        CancellationToken ct = default);

    /// <summary>Prices an extension from the session's immutable snapshot, never from current settings.</summary>
    Task<PriceCalculationResultDto> CalculateExtensionPriceAsync(
        GamingSession session,
        int additionalMinutes,
        DateTime? calculationTimeUtc = null,
        CancellationToken ct = default);
}

/// <summary>Deterministic money arithmetic shared by quotes, sessions, extensions and invoices.</summary>
public static class PricingCalculator
{
    /// <summary>Existing system behaviour made explicit: two decimals, midpoint to even. Pending business approval.</summary>
    public const string RoundingRule = "MIDPOINT_TO_EVEN_2DP";

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.ToEven);

    public static decimal HourlyBase(int minutes, decimal hourlyRate) => Round(minutes / 60.0m * hourlyRate);

    /// <summary>Returns tax and payable total for an amount that is already net of discount.</summary>
    public static (decimal Tax, decimal Total) ApplyTax(decimal amountAfterDiscount, decimal taxPercent, string taxMethod)
    {
        if (amountAfterDiscount < 0) throw new ArgumentException("Amount after discount cannot be negative.");
        var net = Round(amountAfterDiscount);
        return taxMethod switch
        {
            TaxMethods.Inclusive => (Round(net * taxPercent / (100m + taxPercent)), net),
            TaxMethods.Exclusive => (Round(net * taxPercent / 100m), net + Round(net * taxPercent / 100m)),
            _ => throw new PricingConfigurationException(BillingSettingKeys.TaxMethod, $"Unsupported tax method '{taxMethod}'.")
        };
    }
}

public class PricingEngine : IPricingEngine
{
    private static readonly TimeZoneInfo CafeTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
    private readonly ISessionRepository _sessionRepo;
    private readonly ITaxConfigurationProvider _taxConfig;

    public PricingEngine(ISessionRepository sessionRepo, ISystemSettingsRepository settingsRepo)
        : this(sessionRepo, new TaxConfigurationProvider(settingsRepo)) { }

    public PricingEngine(ISessionRepository sessionRepo, ITaxConfigurationProvider taxConfig)
    {
        _sessionRepo = sessionRepo;
        _taxConfig = taxConfig;
    }

    public async Task<PriceCalculationResultDto> CalculateSessionPriceAsync(
        string pricingType,
        int durationMinutes,
        Guid? packageId = null,
        decimal discountAmount = 0,
        DateTime? calculationTimeUtc = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pricingType))
            throw new ArgumentException("A pricing type (HOURLY or PACKAGE) is required.", nameof(pricingType));
        if (durationMinutes <= 0)
            throw new ArgumentException("Duration must be greater than zero.", nameof(durationMinutes));
        ValidateMoneyInput(discountAmount, "Discount", nameof(discountAmount));

        var tax = await _taxConfig.GetRequiredAsync(ct);
        var calcTime = NormalizeUtc(calculationTimeUtc ?? DateTime.UtcNow);

        if (pricingType.Equals("PACKAGE", StringComparison.OrdinalIgnoreCase))
        {
            if (!packageId.HasValue)
                throw new ArgumentException("A package is required for PACKAGE pricing.", nameof(packageId));
            var package = await _sessionRepo.GetPackageByIdAsync(packageId.Value, ct);
            if (package == null || !package.IsActive)
                throw new InvalidOperationException("The selected package is unavailable.");
            if (package.DurationMinutes <= 0 || package.Price < 0)
                throw new PricingConfigurationException("session_packages", $"Package '{package.Name}' has an invalid duration or price.");

            // Extensions of package sessions are charged at the hourly rate in force when the package started.
            var defaultRate = await _sessionRepo.GetDefaultRateAsync(ct);
            decimal? extensionRate = defaultRate == null ? null : SelectHourlyRate(defaultRate, calcTime).Rate;

            var result = Build(package.Price, discountAmount, tax, calcTime);
            result.RateTypeApplied = "PACKAGE";
            result.DurationMinutes = package.DurationMinutes;
            result.PackageId = package.Id;
            result.PackageName = package.Name;
            result.AppliedRateName = $"Package: {package.Name}";
            result.AppliedHourlyRate = PricingCalculator.Round(package.Price / (package.DurationMinutes / 60.0m));
            result.ExtensionHourlyRate = extensionRate;
            return result;
        }

        if (!pricingType.Equals("HOURLY", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Pricing type must be HOURLY or PACKAGE.", nameof(pricingType));

        var rate = await _sessionRepo.GetDefaultRateAsync(ct)
            ?? throw new PricingConfigurationException("session_rates", "No active default hourly rate is configured. An administrator must mark one active rate as the default.");
        var (hourlyRate, rateType) = SelectHourlyRate(rate, calcTime);

        decimal baseAmount = PricingCalculator.HourlyBase(durationMinutes, hourlyRate);
        bool minimumApplied = false;
        if (rate.MinimumCharge.HasValue && baseAmount < rate.MinimumCharge.Value)
        {
            baseAmount = rate.MinimumCharge.Value;
            minimumApplied = true;
        }

        var hourly = Build(baseAmount, discountAmount, tax, calcTime);
        hourly.RateTypeApplied = rateType;
        hourly.DurationMinutes = durationMinutes;
        hourly.RateId = rate.Id;
        hourly.AppliedRateName = rate.Name;
        hourly.AppliedHourlyRate = hourlyRate;
        hourly.MinimumCharge = rate.MinimumCharge;
        hourly.MinimumChargeApplied = minimumApplied;
        hourly.ExtensionHourlyRate = hourlyRate;
        return hourly;
    }

    public async Task<PriceCalculationResultDto> CalculateExtensionPriceAsync(
        GamingSession session,
        int additionalMinutes,
        DateTime? calculationTimeUtc = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (additionalMinutes <= 0)
            throw new ArgumentException("Extension duration must be greater than zero.", nameof(additionalMinutes));
        var calcTime = NormalizeUtc(calculationTimeUtc ?? DateTime.UtcNow);

        // Sessions created before snapshots existed were all priced tax-inclusive by the previous engine.
        var tax = new TaxConfiguration(session.GstPercentageSnapshot, session.TaxMethodSnapshot ?? TaxMethods.Inclusive);

        decimal hourlyRate;
        string rateName;
        if (session.ExtensionHourlyRateSnapshot.HasValue)
        {
            hourlyRate = session.ExtensionHourlyRateSnapshot.Value;
            rateName = session.AppliedRateName;
        }
        else if (session.PricingType.Equals("HOURLY", StringComparison.OrdinalIgnoreCase))
        {
            hourlyRate = session.AppliedHourlyRate;
            rateName = session.AppliedRateName;
        }
        else
        {
            // Legacy package session with no recorded extension rate: the only rate on record is the current one.
            var rate = await _sessionRepo.GetDefaultRateAsync(ct)
                ?? throw new PricingConfigurationException("session_rates", "This package session has no recorded extension rate and no active default hourly rate is configured.");
            hourlyRate = SelectHourlyRate(rate, calcTime).Rate;
            rateName = rate.Name;
        }

        var result = Build(PricingCalculator.HourlyBase(additionalMinutes, hourlyRate), 0, tax, calcTime);
        result.RateTypeApplied = "EXTENSION";
        result.DurationMinutes = additionalMinutes;
        result.RateId = session.RateId;
        result.AppliedRateName = rateName;
        result.AppliedHourlyRate = hourlyRate;
        result.ExtensionHourlyRate = hourlyRate;
        return result;
    }

    private static PriceCalculationResultDto Build(decimal baseAmount, decimal discountAmount, TaxConfiguration tax, DateTime calcTime)
    {
        baseAmount = PricingCalculator.Round(baseAmount);
        if (discountAmount > baseAmount)
            throw new ArgumentException(FormattableString.Invariant($"Discount ({discountAmount:0.00}) cannot exceed the price before tax ({baseAmount:0.00})."), nameof(discountAmount));
        var (taxAmount, total) = PricingCalculator.ApplyTax(baseAmount - discountAmount, tax.TaxPercent, tax.TaxMethod);
        if (total > PricingLimits.MaxStorableAmount || baseAmount > PricingLimits.MaxStorableAmount)
            throw new ArgumentException("The calculated amount is too large. Reduce the duration.");
        return new PriceCalculationResultDto
        {
            BaseAmount = baseAmount,
            DiscountAmount = discountAmount,
            TaxAmount = taxAmount,
            TotalAmount = total,
            Currency = "INR",
            GstPercentage = tax.TaxPercent,
            TaxMethod = tax.TaxMethod,
            RoundingRule = PricingCalculator.RoundingRule,
            CalculatedAtUtc = calcTime
        };
    }

    /// <summary>Selects the rate for the calculation time in the cafe time zone (weekend first, then peak; unchanged behaviour).</summary>
    private static (decimal Rate, string RateType) SelectHourlyRate(SessionRate rate, DateTime calcTimeUtc)
    {
        if (rate.HourlyRate <= 0)
            throw new PricingConfigurationException("session_rates", $"Rate '{rate.Name}' must have an hourly rate greater than zero.");
        if (rate.PeakRate.HasValue && (!rate.PeakStartHour.HasValue || !rate.PeakEndHour.HasValue))
            throw new PricingConfigurationException("session_rates", $"Rate '{rate.Name}' has a peak rate but no peak start/end hour. Set both hours or remove the peak rate.");

        var local = TimeZoneInfo.ConvertTimeFromUtc(calcTimeUtc, CafeTimeZone);
        if (local.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            if (rate.WeekendRate is > 0) return (rate.WeekendRate.Value, "WEEKEND");
        }
        else if (rate.PeakRate is > 0 && local.Hour >= rate.PeakStartHour!.Value && local.Hour <= rate.PeakEndHour!.Value)
        {
            return (rate.PeakRate.Value, "PEAK");
        }
        return (rate.HourlyRate, "STANDARD");
    }

    private static void ValidateMoneyInput(decimal value, string label, string paramName)
    {
        if (value < 0) throw new ArgumentException($"{label} cannot be negative.", paramName);
        if (decimal.Round(value, 2) != value) throw new ArgumentException($"{label} can have at most two decimal places.", paramName);
    }

    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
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
    Task<PriceCalculationResultDto> CalculatePriceAsync(string pricingType, int durationMinutes, Guid? packageId = null, decimal discount = 0, CancellationToken ct = default);
    Task<PriceCalculationResultDto> CreateQuoteAsync(CreateQuoteRequestDto request, Guid adminUserId, CancellationToken ct = default);
    Task<PriceCalculationResultDto?> GetQuoteAsync(Guid quoteId, CancellationToken ct = default);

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
    private readonly ILogRepository _logRepo;
    private readonly IDeviceCommandService _cmdService;
    private readonly IHubContext<AgentHub>? _hubContext;
    private readonly ILogger<GamingSessionService>? _logger;
    private readonly ITaxConfigurationProvider? _taxConfigProvider;
    private ITaxConfigurationProvider _taxConfig => _taxConfigProvider
        ?? throw new InvalidOperationException("Binding quotes are not available: no tax configuration provider is registered.");

    public GamingSessionService(
        ISessionRepository sessionRepo,
        IDeviceRepository deviceRepo,
        IPricingEngine pricingEngine,
        ILogRepository logRepo,
        IDeviceCommandService cmdService,
        IHubContext<AgentHub>? hubContext = null,
        ILogger<GamingSessionService>? logger = null,
        ITaxConfigurationProvider? taxConfig = null)
    {
        _taxConfigProvider = taxConfig;
        _sessionRepo = sessionRepo;
        _deviceRepo = deviceRepo;
        _pricingEngine = pricingEngine;
        _logRepo = logRepo;
        _cmdService = cmdService;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<GamingSessionDto> StartSessionAsync(StartSessionRequestDto request, Guid adminUserId, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(request.DeviceId, ct);
        if (device == null || device.RegistrationStatus != RegistrationStatuses.Approved)
            throw new InvalidOperationException("Session can only be started on an approved PC.");
        if (device.IsMaintenance)
            throw new InvalidOperationException($"PC {device.DeviceCode} is under maintenance and cannot start a new session.");

        // Check if there is already an active session on this PC
        var existingActive = await _sessionRepo.GetActiveSessionForDeviceAsync(request.DeviceId, ct);
        if (existingActive != null)
            throw new InvalidOperationException($"PC {device.DeviceCode} already has an active or paused session ({existingActive.Id}).");

        var customer = request.CustomerId is Guid customerId
            ? await _sessionRepo.GetCustomerByIdAsync(customerId, ct)
            : null;
        if (request.CustomerId.HasValue && customer?.IsActive != true)
            throw new InvalidOperationException("Select an active customer profile.");

        var nowUtc = DateTime.UtcNow;
        PricingQuote? quote = null;
        PriceCalculationResultDto pricing;
        if (request.QuoteId is Guid quoteId)
        {
            quote = await _sessionRepo.GetQuoteByIdAsync(quoteId, ct) ?? throw new KeyNotFoundException("Quote not found.");
            if (quote.QuoteStatus != QuoteStatuses.Issued)
                throw new InvalidOperationException("This quote has already been used. Create a new quote.");
            if (quote.ExpiresAtUtc <= nowUtc)
                throw new InvalidOperationException("This quote has expired. Create a new quote.");
            bool matches = string.Equals(quote.PricingType, request.PricingType, StringComparison.OrdinalIgnoreCase)
                && quote.PackageId == request.PackageId
                && quote.DiscountAmount == request.DiscountAmount
                && quote.CustomerId == request.CustomerId
                && (quote.PricingType == "PACKAGE" || quote.DurationMinutes == request.DurationMinutes);
            if (!matches)
                throw new ArgumentException("The session details do not match the quote. Create a new quote for these details.");
            pricing = QuoteToPricing(quote);
        }
        else
        {
            pricing = await _pricingEngine.CalculateSessionPriceAsync(
                request.PricingType, request.DurationMinutes, request.PackageId, request.DiscountAmount, nowUtc, ct);
        }
        var customerType = request.CustomerId.HasValue ? CustomerTypes.Registered : CustomerTypes.Guest;

        int durationMinutes = pricing.DurationMinutes;
        var endUtc = nowUtc.AddMinutes(durationMinutes);

        var session = new GamingSession
        {
            Id = Guid.NewGuid(),
            DeviceId = request.DeviceId,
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
            TaxMethodSnapshot = pricing.TaxMethod,
            RateTypeSnapshot = pricing.RateTypeApplied,
            RoundingRuleSnapshot = pricing.RoundingRule,
            MinimumChargeSnapshot = pricing.MinimumCharge,
            ExtensionHourlyRateSnapshot = pricing.ExtensionHourlyRate,
            CustomerTypeSnapshot = customerType,
            PricingCalculatedAtUtc = pricing.CalculatedAtUtc,
            QuoteId = quote?.Id,
            PaymentStatus = "PENDING",
            PaymentMethod = request.PaymentMethod.ToUpper(),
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
            TaxMethodSnapshot = pricing.TaxMethod,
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

        if (quote != null)
        {
            quote.QuoteStatus = QuoteStatuses.Consumed;
            quote.ConsumedBySessionId = session.Id;
            quote.ConsumedAtUtc = nowUtc;
        }

        // Audit Log
        await _sessionRepo.CreateSessionAsync(session, new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_STARTED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { session.Id, device.DeviceCode, session.CustomerName, durationMinutes, session.TotalAmount }),
            OccurredAt = nowUtc
        }, ct);

        // Send UNLOCK command and SessionStarted notification to Agent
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
        if (session == null) return null;
        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<List<GamingSessionDto>> GetAllSessionsAsync(string? status = null, int limit = 100, CancellationToken ct = default)
    {
        var sessions = await _sessionRepo.GetAllSessionsAsync(status, limit, ct);
        return sessions.Select(s => MapToDto(s, s.Device?.DeviceCode ?? "", s.Device?.DisplayName ?? "")).ToList();
    }

    public async Task<List<GamingSessionDto>> GetActiveSessionsAsync(CancellationToken ct = default)
    {
        var sessions = await _sessionRepo.GetActiveSessionsAsync(ct);
        return sessions.Select(s => MapToDto(s, s.Device?.DeviceCode ?? "", s.Device?.DisplayName ?? "")).ToList();
    }

    public async Task<GamingSessionDto> PauseSessionAsync(Guid sessionId, Guid adminUserId, CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus != SessionStatuses.Active)
            throw new InvalidOperationException($"Cannot pause session in {session.SessionStatus} state.");

        var now = DateTime.UtcNow;
        session.SessionStatus = SessionStatuses.Paused;
        session.PausedAtUtc = now;
        session.UpdatedAt = now;

        await _sessionRepo.UpdateSessionAsync(session, ct);

        // Record Lifecycle Event
        await _sessionRepo.RecordSessionEventAsync(new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "SESSION_PAUSED",
            ElapsedSecondsAtEvent = session.ElapsedSeconds,
            RemainingSecondsAtEvent = Math.Max(0, (int)((session.EndTimeUtc ?? now) - now).TotalSeconds),
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { pausedAt = now }),
            OccurredAt = now
        }, ct);

        // Audit Log
        await _logRepo.AddAuditLogAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_PAUSED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { pausedAt = now }),
            OccurredAt = now
        }, ct);

        // Lock Workstation on Pause & notify Agent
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
                    RemainingSeconds = Math.Max(0, (int)((session.EndTimeUtc ?? now) - now).TotalSeconds),
                    StartTimeUtc = session.StartTimeUtc,
                    EndTimeUtc = session.EndTimeUtc,
                    PausedAtUtc = session.PausedAtUtc
                }, ct);
            }
        }
        catch { }

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> ResumeSessionAsync(Guid sessionId, Guid adminUserId, CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus != SessionStatuses.Paused)
            throw new InvalidOperationException($"Cannot resume session in {session.SessionStatus} state.");

        var now = DateTime.UtcNow;
        int pauseDurationSeconds = session.PausedAtUtc.HasValue ? (int)(now - session.PausedAtUtc.Value).TotalSeconds : 0;
        session.TotalPausedSeconds += pauseDurationSeconds;
        session.PausedAtUtc = null;
        session.SessionStatus = SessionStatuses.Active;
        
        // Extend EndTimeUtc by the paused duration so customer doesn't lose paid time!
        if (session.EndTimeUtc.HasValue)
        {
            session.EndTimeUtc = session.EndTimeUtc.Value.AddSeconds(pauseDurationSeconds);
        }
        session.UpdatedAt = now;

        await _sessionRepo.UpdateSessionAsync(session, ct);

        // Record Lifecycle Event
        await _sessionRepo.RecordSessionEventAsync(new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "SESSION_RESUMED",
            ElapsedSecondsAtEvent = session.ElapsedSeconds,
            RemainingSecondsAtEvent = Math.Max(0, (int)((session.EndTimeUtc ?? now) - now).TotalSeconds),
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { resumedAt = now, pauseDurationSeconds }),
            OccurredAt = now
        }, ct);

        // Audit Log
        await _logRepo.AddAuditLogAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_RESUMED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { resumedAt = now, totalPausedSeconds = session.TotalPausedSeconds }),
            OccurredAt = now
        }, ct);

        // Unlock Workstation & notify Agent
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
                    RemainingSeconds = Math.Max(0, (int)((session.EndTimeUtc ?? now) - now).TotalSeconds),
                    StartTimeUtc = session.StartTimeUtc,
                    EndTimeUtc = session.EndTimeUtc
                }, ct);
            }
        }
        catch { }

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> ExtendSessionAsync(Guid sessionId, ExtendSessionRequestDto request, Guid adminUserId, CancellationToken ct = default)
        => await ExtendSessionCoreAsync(sessionId, request, adminUserId, null, ct);

    private async Task<GamingSessionDto> ExtendSessionCoreAsync(Guid sessionId, ExtendSessionRequestDto request, Guid adminUserId, SessionExtensionRequest? extensionRequest, CancellationToken ct)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus != SessionStatuses.Active && session.SessionStatus != SessionStatuses.Paused)
            throw new InvalidOperationException("Can only extend active or paused sessions.");
        if (extensionRequest != null && (extensionRequest.SessionId != session.Id || extensionRequest.DeviceId != session.DeviceId || extensionRequest.RequestStatus != ExtensionRequestStatuses.Pending))
            throw new InvalidOperationException("Extension request is not pending for this device and session.");
        if (request.AdditionalMinutes < 1 || request.AdditionalMinutes > 480)
            throw new ArgumentException("Extension duration must be between 1 and 480 minutes.");
        if (request.CustomPrice.HasValue)
            throw new InvalidOperationException("Custom extension prices are not supported; configure the hourly rate.");

        var now = DateTime.UtcNow;
        if (session.SessionStatus == SessionStatuses.Active && (!session.EndTimeUtc.HasValue || session.EndTimeUtc.Value <= now))
            throw new InvalidOperationException("An expired session cannot be extended.");
        var pricing = await _pricingEngine.CalculateExtensionPriceAsync(session, request.AdditionalMinutes, now, ct);
        decimal price = pricing.TotalAmount;
        if (extensionRequest != null && extensionRequest.CalculatedAmount != price)
            throw new InvalidOperationException("The configured price has changed since the request; obtain a new quote before approval.");

        session.AllocatedDurationMinutes += request.AdditionalMinutes;
        if (session.EndTimeUtc.HasValue)
        {
            session.EndTimeUtc = session.EndTimeUtc.Value.AddMinutes(request.AdditionalMinutes);
        }
        session.BaseAmount += pricing.BaseAmount;
        session.TotalAmount += pricing.TotalAmount;
        session.TaxAmount += pricing.TaxAmount;
        if (price > 0) session.PaymentStatus = session.PaymentStatus == PaymentStatuses.Paid ? "PARTIALLY_PAID" : "PENDING";
        session.UpdatedAt = now;

        // Create Extension Invoice
        var extInvoice = new SessionInvoice
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            InvoiceNumber = $"INV-{now:yyyyMMdd}-{Guid.NewGuid().ToString()[..8].ToUpper()}",
            Subtotal = pricing.BaseAmount,
            DiscountAmount = 0.00m,
            TaxAmount = pricing.TaxAmount,
            TaxPercentageSnapshot = pricing.GstPercentage,
            TaxMethodSnapshot = pricing.TaxMethod,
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
            RemainingSecondsAtEvent = Math.Max(0, (int)((session.EndTimeUtc ?? now) - now).TotalSeconds),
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

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> EndSessionAsync(Guid sessionId, Guid adminUserId, string reason = "ADMIN_ENDED", CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus == SessionStatuses.Completed || session.SessionStatus == SessionStatuses.Cancelled)
            return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");

        var now = DateTime.UtcNow;
        session.SessionStatus = SessionStatuses.Completed;
        session.ActualEndTimeUtc = now;
        session.UpdatedAt = now;

        await _sessionRepo.UpdateSessionAsync(session, ct);

        // Record Lifecycle Event
        await _sessionRepo.RecordSessionEventAsync(new SessionEvent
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
        }, ct);

        // Audit Log
        await _logRepo.AddAuditLogAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_COMPLETED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { reason }),
            OccurredAt = now
        }, ct);

        // Lock station upon completion & notify Agent
        try
        {
            await _cmdService.DispatchCommandAsync(session.DeviceId, adminUserId, CommandTypes.Lock, "Session completed", 300, ct);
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
        catch { }

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> CancelSessionAsync(Guid sessionId, Guid adminUserId, string reason = "ADMIN_CANCELLED", CancellationToken ct = default)
    {
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus == SessionStatuses.Cancelled)
            throw new InvalidOperationException("Session is already cancelled.");
        var netPaid = session.Payments.Where(p => p.PaymentStatus is "PAID" or "REFUNDED").Sum(p => p.Amount);
        if (netPaid != 0)
            throw new InvalidOperationException("Confirm any outstanding refund before cancelling this session.");

        var now = DateTime.UtcNow;
        session.SessionStatus = SessionStatuses.Cancelled;
        session.ActualEndTimeUtc = now;
        session.PaymentStatus = session.Payments.Any(p => p.PaymentStatus == "REFUNDED") ? PaymentStatuses.Refunded : "PENDING";
        session.UpdatedAt = now;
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

        // Lock station
        try
        {
            await _cmdService.DispatchCommandAsync(session.DeviceId, adminUserId, CommandTypes.Lock, "Session cancelled", 300, ct);
        }
        catch { }

        return MapToDto(session, session.Device?.DeviceCode ?? "", session.Device?.DisplayName ?? "");
    }

    public async Task<GamingSessionDto> ApplyDiscountAsync(Guid sessionId, ApplyDiscountRequestDto request, Guid adminUserId, CancellationToken ct = default)
    {
        if (request.DiscountAmount <= 0)
            throw new ArgumentException("Discount amount must be positive.");
        if (decimal.Round(request.DiscountAmount, 2) != request.DiscountAmount)
            throw new ArgumentException("Discount amount can have at most two decimal places.");

        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus == SessionStatuses.Cancelled || session.SessionStatus == SessionStatuses.Completed)
            throw new InvalidOperationException("Cannot apply discount to a completed or cancelled session.");

        // A discount reduces what is still owed: it is applied to the latest unpaid invoice and recalculated
        // with that invoice's own tax snapshot. It is never recorded as a payment.
        var invoice = session.Invoices
            .Where(i => i.InvoiceStatus == "ISSUED")
            .OrderByDescending(i => i.CreatedAtUtc)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("There is no unpaid invoice to discount. A discount after payment must be handled as a refund.");
        if (!invoice.TaxPercentageSnapshot.HasValue)
            throw new InvalidOperationException("This invoice has no recorded tax rate, so it cannot be recalculated for a discount.");

        var newDiscount = invoice.DiscountAmount + request.DiscountAmount;
        if (newDiscount > invoice.Subtotal)
            throw new InvalidOperationException(FormattableString.Invariant($"Total discount cannot exceed the invoice amount before tax ({invoice.Subtotal:0.00})."));

        var method = invoice.TaxMethodSnapshot ?? session.TaxMethodSnapshot ?? TaxMethods.Inclusive; // legacy invoices were tax-inclusive
        var (tax, total) = PricingCalculator.ApplyTax(invoice.Subtotal - newDiscount, invoice.TaxPercentageSnapshot.Value, method);
        var now = DateTime.UtcNow;
        invoice.DiscountAmount = newDiscount;
        invoice.TaxAmount = tax;
        invoice.TotalAmount = total;
        invoice.UpdatedAtUtc = now;

        var billed = session.Invoices.Where(i => i.InvoiceStatus != "CANCELLED").ToList();
        session.BaseAmount = billed.Sum(i => i.Subtotal);
        session.DiscountAmount = billed.Sum(i => i.DiscountAmount);
        session.TaxAmount = billed.Sum(i => i.TaxAmount);
        session.TotalAmount = billed.Sum(i => i.TotalAmount);
        session.UpdatedAt = now;

        var sessionEvent = new SessionEvent
        {
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            EventType = "DISCOUNT_APPLIED",
            ElapsedSecondsAtEvent = session.ElapsedSeconds,
            RemainingSecondsAtEvent = Math.Max(0, (int)((session.EndTimeUtc ?? now) - now).TotalSeconds),
            TriggeredByUserId = adminUserId,
            ActorType = "ADMIN",
            EventData = JsonSerializer.Serialize(new { invoiceId = invoice.Id, discount = request.DiscountAmount, request.Reason, invoiceTotal = total }),
            OccurredAt = now
        };
        var audit = new AuditLog
        {
            UserId = adminUserId,
            Action = "SESSION_DISCOUNT_APPLIED",
            TargetType = "GamingSession",
            TargetId = session.Id,
            Details = JsonSerializer.Serialize(new { invoiceId = invoice.Id, invoice.InvoiceNumber, discount = request.DiscountAmount, request.Reason, invoiceDiscount = newDiscount, invoiceTax = tax, invoiceTotal = total }),
            OccurredAt = now
        };
        await _sessionRepo.SaveDiscountAsync(session, invoice, sessionEvent, audit, ct);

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

    public async Task<PriceCalculationResultDto> CalculatePriceAsync(string pricingType, int durationMinutes, Guid? packageId = null, decimal discount = 0, CancellationToken ct = default)
        => await _pricingEngine.CalculateSessionPriceAsync(pricingType, durationMinutes, packageId, discount, DateTime.UtcNow, ct);

    public async Task<SessionExtensionRequestDto> RequestExtensionAsync(Guid sessionId, int additionalMinutes, CancellationToken ct = default)
    {
        if (additionalMinutes < 1 || additionalMinutes > 480)
            throw new ArgumentException("Extension duration must be between 1 and 480 minutes.");
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        if (session.SessionStatus != SessionStatuses.Active && session.SessionStatus != SessionStatuses.Paused)
            throw new InvalidOperationException("Can only request extension for active or paused sessions.");

        var pricing = await _pricingEngine.CalculateExtensionPriceAsync(session, additionalMinutes, DateTime.UtcNow, ct);

        var extReq = new SessionExtensionRequest
        {
            Id = Guid.NewGuid(),
            SessionId = session.Id,
            DeviceId = session.DeviceId,
            RequestedDurationMinutes = additionalMinutes,
            CalculatedAmount = pricing.TotalAmount,
            RequestStatus = ExtensionRequestStatuses.Pending,
            RequestedAt = DateTime.UtcNow
        };

        await _sessionRepo.AddExtensionRequestAsync(extReq, ct);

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
            throw new InvalidOperationException("Extension request already reviewed.");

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
            if (session.SessionStatus == SessionStatuses.Active && session.EndTimeUtc.HasValue)
            {
                if (now >= session.EndTimeUtc.Value)
                {
                    // Session Expired! Automatically end and lock PC
                    session.SessionStatus = SessionStatuses.Completed;
                    session.ActualEndTimeUtc = now;
                    session.UpdatedAt = now;
                    await _sessionRepo.UpdateSessionAsync(session, ct);

                    // Record Lifecycle Event
                    await _sessionRepo.RecordSessionEventAsync(new SessionEvent
                    {
                        SessionId = session.Id,
                        DeviceId = session.DeviceId,
                        EventType = "SESSION_EXPIRED",
                        ElapsedSecondsAtEvent = session.AllocatedDurationMinutes * 60,
                        RemainingSecondsAtEvent = 0,
                        ActorType = "SYSTEM",
                        EventData = JsonSerializer.Serialize(new { expiredAt = now }),
                        OccurredAt = now
                    }, ct);

                    // Issue Lock command & SessionExpired to client PC
                    try
                    {
                        var systemAdminId = session.CreatedByUserId ?? Guid.Empty;
                        await _cmdService.DispatchCommandAsync(session.DeviceId, systemAdminId, CommandTypes.Lock, "Session duration expired", 300, ct);
                        if (_hubContext != null)
                        {
                            await _hubContext.Clients.Group($"device_{session.DeviceId}").SendAsync("SessionExpired", new ClientSessionEndedNotificationDto
                            {
                                SessionId = session.Id,
                                DeviceId = session.DeviceId,
                                Reason = "Session duration expired",
                                EndedAtUtc = now
                            }, ct);
                        }
                    }
                    catch { }
                }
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
            HourlyRate = r.HourlyRate,
            WeekendRate = r.WeekendRate,
            PeakRate = r.PeakRate,
            PeakStartHour = r.PeakStartHour,
            PeakEndHour = r.PeakEndHour,
            IsActive = r.IsActive,
            Description = r.Description,
            IsDefault = r.IsDefault,
            MinimumCharge = r.MinimumCharge
        }).ToList();
    }

    public async Task<PriceCalculationResultDto> CreateQuoteAsync(CreateQuoteRequestDto request, Guid adminUserId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CustomerId is Guid customerId)
        {
            var customer = await _sessionRepo.GetCustomerByIdAsync(customerId, ct);
            if (customer?.IsActive != true) throw new InvalidOperationException("Select an active customer profile.");
        }
        var validity = await _taxConfig.GetRequiredQuoteValidityMinutesAsync(ct);
        var now = DateTime.UtcNow;
        var pricing = await _pricingEngine.CalculateSessionPriceAsync(
            request.PricingType, request.DurationMinutes, request.PackageId, request.DiscountAmount, now, ct);
        var quote = new PricingQuote
        {
            Id = Guid.NewGuid(),
            QuoteStatus = QuoteStatuses.Issued,
            PricingType = request.PricingType.ToUpperInvariant(),
            DurationMinutes = pricing.DurationMinutes,
            RateId = pricing.RateId,
            PackageId = pricing.PackageId,
            PackageNameSnapshot = pricing.PackageName,
            AppliedRateName = pricing.AppliedRateName,
            AppliedHourlyRate = pricing.AppliedHourlyRate,
            RateTypeApplied = pricing.RateTypeApplied,
            MinimumCharge = pricing.MinimumCharge,
            MinimumChargeApplied = pricing.MinimumChargeApplied,
            ExtensionHourlyRate = pricing.ExtensionHourlyRate,
            BaseAmount = pricing.BaseAmount,
            DiscountAmount = pricing.DiscountAmount,
            TaxPercent = pricing.GstPercentage,
            TaxMethod = pricing.TaxMethod,
            TaxAmount = pricing.TaxAmount,
            TotalAmount = pricing.TotalAmount,
            Currency = pricing.Currency,
            RoundingRule = pricing.RoundingRule,
            CustomerId = request.CustomerId,
            CustomerType = request.CustomerId.HasValue ? CustomerTypes.Registered : CustomerTypes.Guest,
            CalculatedAtUtc = pricing.CalculatedAtUtc,
            ExpiresAtUtc = now.AddMinutes(validity),
            CreatedByUserId = adminUserId == Guid.Empty ? null : adminUserId
        };
        await _sessionRepo.AddQuoteAsync(quote, ct);
        return QuoteToPricing(quote);
    }

    public async Task<PriceCalculationResultDto?> GetQuoteAsync(Guid quoteId, CancellationToken ct = default)
    {
        var quote = await _sessionRepo.GetQuoteByIdAsync(quoteId, ct);
        return quote == null ? null : QuoteToPricing(quote);
    }

    private static PriceCalculationResultDto QuoteToPricing(PricingQuote q) => new()
    {
        BaseAmount = q.BaseAmount,
        DiscountAmount = q.DiscountAmount,
        TaxAmount = q.TaxAmount,
        TotalAmount = q.TotalAmount,
        Currency = q.Currency,
        RateTypeApplied = q.RateTypeApplied,
        DurationMinutes = q.DurationMinutes,
        RateId = q.RateId,
        AppliedRateName = q.AppliedRateName,
        AppliedHourlyRate = q.AppliedHourlyRate,
        PackageId = q.PackageId,
        PackageName = q.PackageNameSnapshot,
        GstPercentage = q.TaxPercent,
        TaxMethod = q.TaxMethod,
        RoundingRule = q.RoundingRule,
        MinimumCharge = q.MinimumCharge,
        MinimumChargeApplied = q.MinimumChargeApplied,
        ExtensionHourlyRate = q.ExtensionHourlyRate,
        CustomerType = q.CustomerType,
        CalculatedAtUtc = q.CalculatedAtUtc,
        QuoteId = q.Id,
        QuoteExpiresAtUtc = q.ExpiresAtUtc
    };

    private static GamingSessionDto MapToDto(GamingSession s, string deviceCode, string deviceDisplayName)
    {
        int remaining = 0;
        if (s.EndTimeUtc.HasValue && s.SessionStatus == SessionStatuses.Active)
        {
            remaining = Math.Max(0, (int)(s.EndTimeUtc.Value - DateTime.UtcNow).TotalSeconds);
        }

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
            ElapsedSeconds = s.ElapsedSeconds,
            RemainingSeconds = remaining,
            StartTimeUtc = s.StartTimeUtc,
            EndTimeUtc = s.EndTimeUtc,
            ActualEndTimeUtc = s.ActualEndTimeUtc,
            PausedAtUtc = s.PausedAtUtc,
            TotalPausedSeconds = s.TotalPausedSeconds,
            BaseAmount = s.BaseAmount,
            DiscountAmount = s.DiscountAmount,
            GstPercentage = s.GstPercentageSnapshot,
            TaxMethod = s.TaxMethodSnapshot,
            RateTypeApplied = s.RateTypeSnapshot,
            QuoteId = s.QuoteId,
            TaxAmount = s.TaxAmount,
            TotalAmount = s.TotalAmount,
            PaymentStatus = s.PaymentStatus,
            PaymentMethod = s.PaymentMethod,
            Notes = s.Notes,
            CreatedAt = s.CreatedAt
        };
    }
}
