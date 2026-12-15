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

public sealed record StaffAuthSessionResult(
    string Token,
    string RefreshToken,
    DateTime AccessTokenExpiresAtUtc,
    DateTime RefreshTokenExpiresAtUtc,
    User User,
    List<string> Roles,
    List<string> Permissions);

public interface IAuthService
{
    Task<(string Token, User User, List<string> Roles, List<string> Permissions)?> LoginUserAsync(string username, string password, CancellationToken ct = default);
    Task<StaffAuthSessionResult?> LoginUserWithRefreshAsync(string username, string password, CancellationToken ct = default);
    Task<StaffAuthSessionResult?> RefreshStaffTokenAsync(string refreshToken, CancellationToken ct = default);
    Task LogoutStaffAsync(Guid userId, string? refreshToken = null, CancellationToken ct = default);
    Task RevokeUserTokensAsync(Guid userId, string reason, CancellationToken ct = default);
    Task<DeviceAuthChallengeResponseDto?> CreateDeviceChallengeAsync(DeviceAuthChallengeRequestDto request, CancellationToken ct = default);
    Task<DeviceAuthResponseDto?> AuthenticateDeviceAsync(DeviceAuthRequestDto request, CancellationToken ct = default);
    Task<DeviceCredentialRenewalResponseDto?> RenewDeviceCredentialAsync(DeviceCredentialRenewalRequestDto request, CancellationToken ct = default);
}

public class AuthService : IAuthService
{
    private readonly IUserRepository _userRepo;
    private readonly IDeviceRepository _deviceRepo;
    private readonly ILogRepository _logRepo;
    private readonly IJwtTokenService _jwtService;
    private readonly TimeProvider _clock;
    private readonly GamingCafeDbContext? _db;
    private readonly AdminConnectionTracker? _adminConnections;

    // Challenge cache: Key = DeviceId, Value = (Challenge, Expiry)
    private static readonly ConcurrentDictionary<Guid, (string Challenge, string Thumbprint, DateTime Expiry)> _challenges = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> _refreshLocks = new();

    public AuthService(
        IUserRepository userRepo,
        IDeviceRepository deviceRepo,
        ILogRepository logRepo,
        IJwtTokenService jwtService,
        TimeProvider? clock = null)
        : this(userRepo, deviceRepo, logRepo, jwtService, db: null, clock: clock)
    {
    }

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public AuthService(
        IUserRepository userRepo,
        IDeviceRepository deviceRepo,
        ILogRepository logRepo,
        IJwtTokenService jwtService,
        GamingCafeDbContext? db,
        TimeProvider? clock = null,
        AdminConnectionTracker? adminConnections = null)
    {
        _userRepo = userRepo;
        _deviceRepo = deviceRepo;
        _logRepo = logRepo;
        _jwtService = jwtService;
        _db = db;
        _adminConnections = adminConnections;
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

    public async Task<StaffAuthSessionResult?> LoginUserWithRefreshAsync(
        string username, string password, CancellationToken ct = default)
    {
        var baseLogin = await LoginUserAsync(username, password, ct);
        if (baseLogin == null) return null;

        var now = _clock.GetUtcNow().UtcDateTime;
        var accessExpires = now.AddMinutes(_jwtService.UserTokenExpiryMinutes);
        var refreshExpires = now.AddDays(_jwtService.RefreshTokenExpiryDays);

        if (_db == null)
        {
            return new StaffAuthSessionResult(
                baseLogin.Value.Token,
                string.Empty,
                accessExpires,
                refreshExpires,
                baseLogin.Value.User,
                baseLogin.Value.Roles,
                baseLogin.Value.Permissions);
        }

        var rawRefresh = GenerateOpaqueRefreshToken();
        var entity = new StaffRefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = baseLogin.Value.User.Id,
            TokenHash = HashRefreshToken(rawRefresh),
            FamilyId = Guid.NewGuid(),
            CreatedAtUtc = now,
            ExpiresAtUtc = refreshExpires
        };

        await _db.StaffRefreshTokens.AddAsync(entity, ct);
        await _db.SaveChangesAsync(ct);

        return new StaffAuthSessionResult(
            baseLogin.Value.Token,
            rawRefresh,
            accessExpires,
            refreshExpires,
            baseLogin.Value.User,
            baseLogin.Value.Roles,
            baseLogin.Value.Permissions);
    }

    public async Task<StaffAuthSessionResult?> RefreshStaffTokenAsync(string refreshToken, CancellationToken ct = default)
    {
        if (_db == null || string.IsNullOrWhiteSpace(refreshToken))
            return null;

        var tokenHash = HashRefreshToken(refreshToken.Trim());
        var gate = _refreshLocks.GetOrAdd(tokenHash, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var now = _clock.GetUtcNow().UtcDateTime;
            var existing = await _db.StaffRefreshTokens
                .Include(r => r.User)
                .ThenInclude(u => u!.UserRoles)
                .ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync(r => r.TokenHash == tokenHash, ct);

            if (existing == null)
                return null;

            if (existing.RevokedAtUtc != null)
            {
                await RevokeTokenFamilyInternalAsync(existing.FamilyId, existing.User, "REFRESH_TOKEN_REUSE_DETECTED", bumpTokenVersion: existing.ReplacedByTokenHash != null, now, ct);
                await _logRepo.AddSecurityEventAsync(new SecurityEvent
                {
                    EventType = "REFRESH_TOKEN_REUSE",
                    Outcome = "FAILURE",
                    Details = $"Refresh token reuse detected for user {existing.UserId} token family {existing.FamilyId}."
                }, ct);
                return null;
            }

            if (existing.ExpiresAtUtc <= now)
            {
                existing.RevokedAtUtc = now;
                existing.RevokeReason = "EXPIRED";
                await _db.SaveChangesAsync(ct);
                return null;
            }

            if (existing.User == null || !existing.User.IsActive)
            {
                await RevokeTokenFamilyInternalAsync(existing.FamilyId, existing.User, "USER_INACTIVE", bumpTokenVersion: false, now, ct);
                return null;
            }

            var nextRaw = GenerateOpaqueRefreshToken();
            var nextHash = HashRefreshToken(nextRaw);
            var refreshExpires = now.AddDays(_jwtService.RefreshTokenExpiryDays);
            var accessExpires = now.AddMinutes(_jwtService.UserTokenExpiryMinutes);

            existing.RevokedAtUtc = now;
            existing.RevokeReason = "ROTATED";
            existing.ReplacedByTokenHash = nextHash;

            var replacement = new StaffRefreshToken
            {
                Id = Guid.NewGuid(),
                UserId = existing.UserId,
                TokenHash = nextHash,
                FamilyId = existing.FamilyId,
                CreatedAtUtc = now,
                ExpiresAtUtc = refreshExpires
            };

            await _db.StaffRefreshTokens.AddAsync(replacement, ct);
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                await RevokeTokenFamilyInternalAsync(existing.FamilyId, existing.User, "CONCURRENT_REFRESH_REUSE", bumpTokenVersion: true, now, ct);
                return null;
            }

            var roles = existing.User.UserRoles.Select(ur => ur.Role?.Code ?? "").Where(c => !string.IsNullOrEmpty(c)).ToList();
            var permissions = await _userRepo.GetUserPermissionsAsync(existing.User.Id, ct);
            var jwt = _jwtService.GenerateUserToken(existing.User, roles, permissions);

            return new StaffAuthSessionResult(
                jwt,
                nextRaw,
                accessExpires,
                refreshExpires,
                existing.User,
                roles,
                permissions);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task LogoutStaffAsync(Guid userId, string? refreshToken = null, CancellationToken ct = default)
    {
        if (_db == null) return;
        var now = _clock.GetUtcNow().UtcDateTime;

        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            var tokenHash = HashRefreshToken(refreshToken.Trim());
            var token = await _db.StaffRefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == tokenHash && t.UserId == userId, ct);
            if (token != null)
            {
                await RevokeTokenFamilyInternalAsync(token.FamilyId, null, "USER_LOGOUT", bumpTokenVersion: false, now, ct);
            }
        }
        else
        {
            await RevokeUserTokensAsync(userId, "USER_LOGOUT_ALL", ct);
        }

        await _logRepo.AddSecurityEventAsync(new SecurityEvent
        {
            EventType = "USER_LOGOUT",
            Outcome = "SUCCESS",
            Details = $"User {userId} signed out and revoked refresh session."
        }, ct);
    }

    public async Task RevokeUserTokensAsync(Guid userId, string reason, CancellationToken ct = default)
    {
        if (_db == null) return;
        var now = _clock.GetUtcNow().UtcDateTime;
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user != null)
        {
            user.TokenVersion++;
            user.UpdatedAt = now;
        }

        var activeTokens = await _db.StaffRefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAtUtc == null)
            .ToListAsync(ct);

        foreach (var t in activeTokens)
        {
            t.RevokedAtUtc = now;
            t.RevokeReason = reason;
        }

        await _db.SaveChangesAsync(ct);
        _adminConnections?.AbortUser(userId);
    }

    private async Task RevokeTokenFamilyInternalAsync(Guid familyId, User? user, string reason, bool bumpTokenVersion, DateTime now, CancellationToken ct)
    {
        if (_db == null) return;
        if (bumpTokenVersion && user != null)
        {
            user.TokenVersion++;
            user.UpdatedAt = now;
        }

        var familyTokens = await _db.StaffRefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAtUtc == null)
            .ToListAsync(ct);

        foreach (var item in familyTokens)
        {
            item.RevokedAtUtc = now;
            item.RevokeReason = reason;
        }

        await _db.SaveChangesAsync(ct);
        if (bumpTokenVersion && user != null) _adminConnections?.AbortUser(user.Id);
    }

    private static string GenerateOpaqueRefreshToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static string HashRefreshToken(string rawToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(hash).ToLowerInvariant();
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

    public async Task<DeviceCredentialRenewalResponseDto?> RenewDeviceCredentialAsync(DeviceCredentialRenewalRequestDto request, CancellationToken ct = default)
    {
        var device = await _deviceRepo.GetByIdAsync(request.DeviceId, ct);
        if (device == null || device.RegistrationStatus != RegistrationStatuses.Approved ||
            !string.Equals(device.DeviceCode, request.DeviceCode, StringComparison.OrdinalIgnoreCase))
            return null;

        var current = await _deviceRepo.GetCredentialByThumbprintAsync(request.CurrentThumbprint, ct);
        if (current == null || current.DeviceId != device.Id || current.CredentialStatus != CredentialStatuses.Active)
            return null;

        if (!_challenges.TryGetValue(device.Id, out var cached) ||
            cached.Expiry <= _clock.GetUtcNow().UtcDateTime ||
            !string.Equals(cached.Thumbprint, current.CertificateThumbprint, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(cached.Challenge, request.Challenge, StringComparison.Ordinal) ||
            !_challenges.TryRemove(new KeyValuePair<Guid, (string, string, DateTime)>(device.Id, cached)))
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = device.Id,
                EventType = "DEVICE_RENEWAL_INVALID_CHALLENGE",
                Outcome = "DENIED",
                Details = "Credential renewal challenge missing, expired, or mismatched."
            }, ct);
            return null;
        }

        if (request.NewCertificateThumbprint is not { Length: 64 } ||
            !request.NewCertificateThumbprint.All(Uri.IsHexDigit) ||
            string.Equals(request.NewCertificateThumbprint, current.CertificateThumbprint, StringComparison.OrdinalIgnoreCase))
            return null;

        var checkDto = new DeviceAuthRequestDto
        {
            DeviceId = device.Id,
            DeviceCode = device.DeviceCode,
            CertificateThumbprint = request.NewCertificateThumbprint,
            CertificateBase64 = request.NewCertificateBase64,
            Challenge = request.Challenge,
            ChallengeSignature = request.NewKeyChallengeSignature
        };
        if (!VerifyChallengeSignature(checkDto, request.NewCertificateThumbprint))
        {
            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = device.Id,
                EventType = "DEVICE_RENEWAL_SIGNATURE_MISMATCH",
                Outcome = "DENIED",
                Details = "New device credential signature verification failed during renewal."
            }, ct);
            return null;
        }

        var existingConflict = await _deviceRepo.GetCredentialByThumbprintAsync(request.NewCertificateThumbprint, ct);
        if (existingConflict != null) return null;

        var now = _clock.GetUtcNow().UtcDateTime;
        var expiresAt = now.AddYears(1);
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, device.Id.ToString(), ct);
        current.CredentialStatus = CredentialStatuses.Revoked;
        current.RevokedAt = now;
        await _deviceRepo.UpdateCredentialAsync(current, ct);

        var nextCredential = new DeviceCredential
        {
            Id = Guid.NewGuid(),
            DeviceId = device.Id,
            CertificateThumbprint = request.NewCertificateThumbprint.ToUpperInvariant(),
            CertificateSerialNumber = request.NewCertificateSerialNumber,
            CertificateSubject = request.NewCertificateSubject,
            CredentialStatus = CredentialStatuses.Active,
            IssuedAt = now,
            ExpiresAt = expiresAt,
            CreatedAt = now
        };
        await _deviceRepo.AddCredentialAsync(nextCredential, ct);
        await _logRepo.AddSecurityEventAsync(new SecurityEvent
        {
            DeviceId = device.Id,
            EventType = "DEVICE_CREDENTIAL_RENEWED",
            Outcome = "SUCCESS",
            Details = $"Rotated credential for {device.DeviceCode} to thumbprint {nextCredential.CertificateThumbprint[..12]}..."
        }, ct);
        if (transaction != null) await transaction.CommitAsync(ct);

        string refreshedToken = _jwtService.GenerateDeviceToken(device, nextCredential.CertificateThumbprint);
        return new DeviceCredentialRenewalResponseDto
        {
            DeviceId = device.Id,
            DeviceCode = device.DeviceCode,
            CredentialThumbprint = nextCredential.CertificateThumbprint,
            CredentialStatus = nextCredential.CredentialStatus,
            ExpiresAtUtc = expiresAt,
            AccessToken = refreshedToken,
            ExpiresInSeconds = 3600,
            Message = "Device credential rotated cleanly."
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
    Task<DeviceReenrollmentAuthorizeResponseDto?> AuthorizeReenrollmentAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default);
    Task<List<Device>> GetAllDevicesAsync(string? status = null, CancellationToken ct = default);
    Task<Device?> GetDeviceByIdAsync(Guid deviceId, CancellationToken ct = default);
    Task<bool> UpdateDisplayNameAsync(Guid deviceId, string displayName, CancellationToken ct = default);
    Task<bool> SetMaintenanceModeAsync(Guid deviceId, bool isMaintenance, string? reason, Guid adminUserId, CancellationToken ct = default, int? durationMinutes = null);
    Task<MaintenanceLeaseDto> AcquireMaintenanceLeaseAsync(Guid deviceId, string purpose, int durationMinutes, Guid adminUserId, CancellationToken ct = default);
    Task<bool> ReleaseMaintenanceLeaseAsync(Guid deviceId, Guid? leaseId, Guid adminUserId, CancellationToken ct = default);
}

public sealed class DeviceReviewConflictException(string? message = null)
    : InvalidOperationException(message ?? "This device is no longer pending review or its enrollment changed. Refresh the queue.");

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
            var credentialMatches = existing.Credentials.Any(c =>
                string.Equals(c.CertificateThumbprint, request.CertificateThumbprint, StringComparison.OrdinalIgnoreCase) &&
                (c.CredentialStatus != CredentialStatuses.Revoked || existing.RegistrationStatus == RegistrationStatuses.Rejected));
            var unlockedReenrollment = existing.RegistrationStatus == RegistrationStatuses.Pending &&
                existing.EnrollmentRevision > 1 &&
                existing.Credentials.All(c => c.CredentialStatus == CredentialStatuses.Revoked);
            var reusesRevokedCredential = unlockedReenrollment && existing.Credentials.Any(c =>
                string.Equals(c.CertificateThumbprint, request.CertificateThumbprint, StringComparison.OrdinalIgnoreCase));

            if ((!credentialMatches && !unlockedReenrollment) || reusesRevokedCredential || existing.RegistrationStatus == RegistrationStatuses.Revoked)
                throw new InvalidOperationException(reusesRevokedCredential
                    ? "Revoked credentials cannot be reused for controlled re-enrollment; rotate the workstation keypair before re-enrolling."
                    : "The device code is bound to a different or revoked enrollment.");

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
            if (unlockedReenrollment)
            {
                var replacementCredential = new DeviceCredential
                {
                    Id = Guid.NewGuid(),
                    DeviceId = existing.Id,
                    CertificateThumbprint = request.CertificateThumbprint.ToUpperInvariant(),
                    CertificateSerialNumber = request.CertificateSerialNumber,
                    CertificateSubject = request.CertificateSubject,
                    CredentialStatus = CredentialStatuses.Pending,
                    CreatedAt = DateTime.UtcNow
                };
                await _deviceRepo.AddCredentialAsync(replacementCredential, ct);
                DeviceNotifications.EnqueueStatus(_db, existing, false, existing.Status?.LastSeenAt);
            }
            else if (resubmitted)
            {
                existing.EnrollmentRevision = checked(existing.EnrollmentRevision + 1);
                var rejectedCredential = existing.Credentials.OrderByDescending(c => c.CreatedAt).First();
                rejectedCredential.CredentialStatus = CredentialStatuses.Pending;
                rejectedCredential.RevokedAt = null;
                existing.RegistrationStatus = RegistrationStatuses.Pending;
                DeviceNotifications.EnqueueStatus(_db, existing, false, existing.Status?.LastSeenAt);
            }
            existing.UpdatedAt = DateTime.UtcNow;

            await _deviceRepo.UpdateAsync(existing, ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            if (resubmitted || unlockedReenrollment) await NotifyEnrollmentChangedAsync(existing.Id, existing.BranchId);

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
        await NotifyEnrollmentChangedAsync(newDevice.Id, newDevice.BranchId);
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
            ?? device.Credentials
                .Where(c => c.CredentialStatus == CredentialStatuses.Pending)
                .OrderByDescending(c => c.CreatedAt)
                .FirstOrDefault()
            ?? device.Credentials
                .OrderByDescending(c => c.CreatedAt)
                .FirstOrDefault();
        var credentialStatus = activeCred?.CredentialStatus ?? CredentialStatuses.Pending;
        var reenrollmentAuthorized = device.RegistrationStatus == RegistrationStatuses.Pending &&
            device.EnrollmentRevision > 1 &&
            credentialStatus == CredentialStatuses.Revoked;

        return new DeviceApprovalStatusDto
        {
            BackendDeviceId = device.Id,
            DeviceCode = device.DeviceCode,
            RegistrationStatus = device.RegistrationStatus,
            CredentialStatus = credentialStatus,
            EnrollmentRevision = device.EnrollmentRevision,
            ReenrollmentAuthorized = reenrollmentAuthorized,
            ApprovedAt = device.ApprovedAt,
            Message = reenrollmentAuthorized
                ? "Controlled re-enrollment authorized. Rotate workstation certificate and submit replacement registration."
                : $"Current status: {device.RegistrationStatus}"
        };
    }

    public async Task<bool> ApproveDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default, int? enrollmentRevision = null)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;
        EnsurePendingReview(device, enrollmentRevision);
        var pendingCredentials = device.Credentials.Where(c => c.CredentialStatus == CredentialStatuses.Pending).ToList();
        if (pendingCredentials.Count == 0)
            throw new DeviceReviewConflictException(device.EnrollmentRevision > 1
                ? "Re-enrollment is authorized, but this workstation has not submitted a replacement certificate yet. Run registration or restart the Client Agent first, then retry approval."
                : "This device has no pending enrollment credential. Refresh the queue or authorize re-enrollment.");
        if (pendingCredentials.Count > 1)
            throw new DeviceReviewConflictException("Multiple pending credentials exist for this device; authorize controlled re-enrollment to reset cleanly.");
        var credential = pendingCredentials[0];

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

        await RestoreRecordedStationAssociationAsync(device, adminUserId, ct);

        if (transaction != null) await transaction.CommitAsync(ct);
        await NotifyEnrollmentChangedAsync(deviceId, device.BranchId);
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
        await NotifyEnrollmentChangedAsync(deviceId, device.BranchId);
        return true;
    }

    private static void EnsurePendingReview(Device device, int? enrollmentRevision)
    {
        // Legacy bodyless callers can review the first attempt. A resubmission always
        // requires an explicit revision because the device ID itself has not changed.
        if (device.RegistrationStatus != RegistrationStatuses.Pending)
            throw new DeviceReviewConflictException("This device is no longer pending review. Close this dialog and check the queue.");
        if (device.EnrollmentRevision != (enrollmentRevision ?? 1))
            throw new DeviceReviewConflictException($"This device moved to enrollment revision {device.EnrollmentRevision}. Close this dialog and refresh the queue before reviewing.");
    }

    public async Task<bool> RevokeDeviceAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return false;
        if (device.RegistrationStatus == RegistrationStatuses.Revoked) return true;

        // PostgreSQL clears stations.device_id when an approved device is revoked.
        // Preserve the operator-approved station identity in the audit record so a
        // later approval of this same Device row can safely restore it only when
        // that station remains unassigned and in the same branch.
        var priorStation = _db == null ? null : await _db.Stations.AsNoTracking()
            .Where(station => station.DeviceId == device.Id && station.BranchId == device.BranchId)
            .Select(station => new { station.Id, station.Code, station.DisplayName })
            .SingleOrDefaultAsync(ct);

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
            Details = JsonSerializer.Serialize(new
            {
                device.DeviceCode,
                PriorStationId = priorStation?.Id,
                PriorStationCode = priorStation?.Code,
                PriorStationDisplayName = priorStation?.DisplayName
            }),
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
        await NotifyEnrollmentChangedAsync(deviceId, device.BranchId);
        return true;
    }

    private async Task RestoreRecordedStationAssociationAsync(Device device, Guid adminUserId, CancellationToken ct)
    {
        if (_db == null) return;
        if (await _db.Stations.AnyAsync(station => station.DeviceId == device.Id, ct)) return;

        Guid? priorStationId = null;
        var priorRevokeDetails = await _db.AuditLogs.AsNoTracking()
            .Where(log => log.Action == "DEVICE_REVOKED" && log.TargetType == "Device" && log.TargetId == device.Id)
            .OrderByDescending(log => log.OccurredAt)
            .Select(log => log.Details)
            .FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(priorRevokeDetails))
        {
            try
            {
                using var json = JsonDocument.Parse(priorRevokeDetails);
                if (json.RootElement.TryGetProperty("PriorStationId", out var value) &&
                    Guid.TryParse(value.GetString(), out var parsed))
                    priorStationId = parsed;
            }
            catch (JsonException)
            {
                // Historical audit records may predate this field. They are not
                // evidence of a station relationship and must not be guessed.
            }
        }

        // Stage-2-created stations use the original device ID as their station
        // ID. This is a safe legacy restoration path because it cannot target a
        // station belonging to another physical device.
        var station = priorStationId.HasValue
            ? await _db.Stations.SingleOrDefaultAsync(value => value.Id == priorStationId.Value && value.BranchId == device.BranchId, ct)
            : await _db.Stations.SingleOrDefaultAsync(value => value.Id == device.Id && value.BranchId == device.BranchId, ct);

        // A station now assigned to another device is never overwritten. An
        // administrator must use the explicit station assignment workflow.
        if (station == null || station.DeviceId.HasValue) return;

        station.DeviceId = device.Id;
        station.IsActive = true;
        station.UpdatedAt = DateTime.UtcNow;
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = adminUserId,
            Action = "STATION_ASSIGNMENT_RESTORED_AFTER_REENROLLMENT",
            TargetType = "Station",
            TargetId = station.Id,
            Details = JsonSerializer.Serialize(new { station.Code, station.DeviceId, device.EnrollmentRevision })
        });
        await _db.SaveChangesAsync(ct);
    }

    public async Task<DeviceReenrollmentAuthorizeResponseDto?> AuthorizeReenrollmentAsync(Guid deviceId, Guid adminUserId, CancellationToken ct = default)
    {
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null) return null;
        if (device.RegistrationStatus is not (RegistrationStatuses.Revoked or RegistrationStatuses.Rejected))
            throw new InvalidOperationException("Controlled re-enrollment can only be authorized for rejected or revoked devices.");

        var now = DateTime.UtcNow;
        device.RegistrationStatus = RegistrationStatuses.Pending;
        device.EnrollmentRevision = checked(device.EnrollmentRevision + 1);
        device.UpdatedAt = now;
        foreach (var cred in device.Credentials.Where(c => c.CredentialStatus != CredentialStatuses.Revoked))
        {
            cred.CredentialStatus = CredentialStatuses.Revoked;
            cred.RevokedAt = now;
        }
        DeviceNotifications.EnqueueStatus(_db, device, false, device.Status?.LastSeenAt);
        await _deviceRepo.UpdateAsync(device, ct);
        await _deviceRepo.SaveEnrollmentReviewAsync(new AuditLog
        {
            UserId = adminUserId,
            Action = "DEVICE_REENROLLMENT_AUTHORIZED",
            TargetType = "Device",
            TargetId = device.Id,
            Details = JsonSerializer.Serialize(new { device.DeviceCode, device.EnrollmentRevision }),
            OccurredAt = now
        }, new SecurityEvent
        {
            DeviceId = device.Id,
            EventType = "DEVICE_REENROLLMENT_AUTHORIZED",
            Outcome = "SUCCESS",
            Details = $"Administrator {adminUserId} authorized controlled re-enrollment (revision {device.EnrollmentRevision}) for {device.DeviceCode}."
        }, ct);

        if (transaction != null) await transaction.CommitAsync(ct);
        _connections?.Disconnect(deviceId);
        await NotifyEnrollmentChangedAsync(deviceId, device.BranchId);

        return new DeviceReenrollmentAuthorizeResponseDto
        {
            DeviceId = device.Id,
            DeviceCode = device.DeviceCode,
            RegistrationStatus = device.RegistrationStatus,
            EnrollmentRevision = device.EnrollmentRevision,
            Message = "Controlled re-enrollment unlocked. Device remains locked until new identity registers and receives explicit admin approval."
        };
    }

    private async Task NotifyEnrollmentChangedAsync(Guid deviceId, Guid branchId)
    {
        if (_hub is null) return;

        try
        {
            await AdminRealtime.SendAsync(_hub.Clients, branchId, "DeviceEnrollmentChanged", new { deviceId });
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

        // A paid session is not interrupted by switching maintenance on: staff end or move the session first.
        if (isMaintenance && !device.IsMaintenance && _db != null && await _db.GamingSessions.AnyAsync(s => s.DeviceId == deviceId &&
                (s.SessionStatus == "CREATED" || s.SessionStatus == "ACTIVE" || s.SessionStatus == "PAUSED"), ct))
            throw new InvalidOperationException("This PC has a gaming session. End it or move it to another PC before starting maintenance.");

        device.IsMaintenance = isMaintenance;
        device.MaintenanceReason = maintenanceReason;
        device.MaintenanceUntilUtc = expiresAt;
        device.UpdatedAt = now;
        if (!isMaintenance && _db != null)
        {
            var openLeases = await _db.DeviceCommands
                .Where(c => c.DeviceId == deviceId && c.CommandType == CommandTypes.EnterMaintenance && c.CommandStatus == "SCHEDULED")
                .ToListAsync(ct);
            foreach (var lease in openLeases)
            {
                lease.CommandStatus = "SUCCEEDED";
                lease.CompletedAt = now;
                lease.ErrorMessage = "Maintenance mode cleared by administrator.";
                _db.DeviceCommandLogs.Add(new DeviceCommandLog
                {
                    CommandId = lease.Id,
                    EventType = "SUCCEEDED",
                    Details = lease.ErrorMessage,
                    EventTime = now
                });
            }
        }
        var payload = new { deviceId, isMaintenance, reason = maintenanceReason, expiresAtUtc = expiresAt, timestamp = now };
        DeviceNotifications.EnqueueScoped(_db, "DEVICE_MAINTENANCE_CHANGED", device.BranchId, "DeviceMaintenanceChanged", payload);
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

    public async Task<MaintenanceLeaseDto> AcquireMaintenanceLeaseAsync(
        Guid deviceId, string purpose, int durationMinutes, Guid adminUserId, CancellationToken ct = default)
    {
        if (_db is null)
            throw new InvalidOperationException("Database context is unavailable for maintenance leases.");
        var repo = new GamingCafe.Api.Repositories.CommandRepository(_db);
        return await repo.AcquireMaintenanceLeaseAsync(deviceId, adminUserId, purpose, durationMinutes, ct);
    }

    public async Task<bool> ReleaseMaintenanceLeaseAsync(
        Guid deviceId, Guid? leaseId, Guid adminUserId, CancellationToken ct = default)
    {
        if (_db is null) return false;
        var repo = new GamingCafe.Api.Repositories.CommandRepository(_db);
        return await repo.ReleaseMaintenanceLeaseAsync(deviceId, leaseId, adminUserId, ct);
    }
}

public interface IDeviceCommandService
{
    Task<DeviceCommand?> DispatchCommandAsync(Guid deviceId, Guid requestedBy, string commandType, string? reason, int expirySeconds = 300, CancellationToken ct = default, string? payloadJson = null);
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
    private readonly IWakeOnLanSender? _wakeOnLan;
    private readonly IClientUpdateCatalog? _updates;
    /// <summary>Sends the magic packet; returns null on success or the reason it could not be sent.</summary>
    internal Func<Device, CancellationToken, Task<string?>> WakeSender { get; set; }

    public DeviceCommandService(
        ICommandRepository commandRepo,
        IDeviceRepository deviceRepo,
        ILogRepository logRepo,
        IHubContext<AgentHub>? hubContext = null, AgentConnections? connections = null,
        ISessionRepository? sessions = null,
        GamingCafeDbContext? db = null,
        IWakeOnLanSender? wakeOnLan = null,
        IClientUpdateCatalog? updates = null)
    {
        _updates = updates;
        _commandRepo = commandRepo;
        _deviceRepo = deviceRepo;
        _logRepo = logRepo;
        _hubContext = hubContext;
        _connections = connections;
        _sessions = sessions;
        _db = db;
        _wakeOnLan = wakeOnLan;
        // The registered server-side sender (directed + limited broadcast for every adapter) is used when
        // available; the built-in single-adapter sender remains the fallback.
        WakeSender = wakeOnLan is null ? SendWakeAsync : SendWakeThroughSenderAsync;
    }

    private static string? ExtractJsonText(JsonDocument? doc, params string[] propertyNames)
    {
        if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object) return null;
        foreach (var propName in propertyNames)
        {
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!prop.Name.Equals(propName, StringComparison.OrdinalIgnoreCase)) continue;
                var val = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.ToString();
                if (!string.IsNullOrWhiteSpace(val)) return val.Trim();
            }
        }
        return null;
    }

    /// <summary>A download, install and restart takes minutes; the standard five-minute deadline would report it as unconfirmed.</summary>
    internal const int ClientUpdateMinimumExpirySeconds = 1500;

    /// <summary>
    /// The administrator chooses a package; the server, not the request, supplies the download address and SHA-256, and
    /// refuses an update that a gaming PC would refuse anyway (unsigned, unapproved publisher, not newer, PC offline).
    /// </summary>
    private async Task<(string Payload, int ExpirySeconds)> PrepareClientUpdateAsync(
        Device device, string? requestedPayload, int expirySeconds, CancellationToken ct)
    {
        if (_updates is null)
            throw new InvalidOperationException("Remote client updates are not set up on this server.");
        string? version = null;
        if (!string.IsNullOrWhiteSpace(requestedPayload))
        {
            using var document = JsonDocument.Parse(requestedPayload);
            version = ExtractJsonText(document, "packageVersion");
        }
        if (string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("Choose an update package from the list. Typed download addresses and hashes are not accepted.");
        var package = await _updates.GetAsync(version, ct)
            ?? throw new ArgumentException($"Update package {version} is not on this server.");
        if (package.Blocker is { } blocker)
            throw new InvalidOperationException($"Update {package.Version} cannot be sent: {blocker}");
        if (!Version.TryParse(package.Version, out var target))
            throw new ArgumentException($"Update package {package.Version} has an invalid version.");
        if (Version.TryParse(device.AgentVersion, out var installed))
        {
            if (installed == target)
                throw new InvalidOperationException($"This PC already runs {installed}. Choose a newer package.");
            if (installed > target)
                throw new InvalidOperationException($"This PC runs {installed}, which is newer than {target}. Downgrades are not sent remotely.");
        }
        if (_connections is not null && _connections.Find(device.Id) is null)
            throw new InvalidOperationException("This PC is offline. A client update is only sent to a PC that is connected.");

        var payload = JsonSerializer.Serialize(new { version = package.Version, packageUrl = _updates.DownloadUrl(package.Version), sha256 = package.Sha256 });
        return (payload, Math.Max(expirySeconds, ClientUpdateMinimumExpirySeconds));
    }

    public async Task<DeviceCommand?> DispatchCommandAsync(
        Guid deviceId, Guid requestedBy, string commandType, string? reason, int expirySeconds = 300, CancellationToken ct = default, string? payloadJson = null)
    {
        if (requestedBy == Guid.Empty)
            throw new ArgumentException("A valid authenticated administrator is required.");
        if (expirySeconds is < 1 or > 3600)
            throw new ArgumentException("Command expiry must be between 1 and 3600 seconds.");
        var normalizedCommand = CommandTypes.Normalize(commandType);
        if (CommandTypes.SessionLifecycleNames.Contains(normalizedCommand))
            throw new ArgumentException($"'{normalizedCommand}' is not a device command. Start, pause, resume, extend and end sessions " +
                "with the Sessions API, which authorizes and bills the session and synchronizes the PC.");
        if (string.IsNullOrWhiteSpace(normalizedCommand) || !CommandTypes.AllowedCommands.Contains(normalizedCommand))
            throw new ArgumentException($"Command '{commandType}' is not in the allowed command allowlist.");
        if (payloadJson is { Length: > 4_000 }) throw new ArgumentException("Command payload is too large.");
        JsonDocument? parsedPayload = null;
        if (payloadJson is not null)
        {
            try { parsedPayload = JsonDocument.Parse(payloadJson); }
            catch (JsonException) { throw new ArgumentException("Command payload must be valid JSON."); }
        }
        using (parsedPayload)
        {
            if (normalizedCommand == CommandTypes.PlayerMessage)
            {
                var msg = ExtractJsonText(parsedPayload, "message", "text", "messageText") ?? reason?.Trim();
                if (string.IsNullOrWhiteSpace(msg) || msg.Length > 500)
                    throw new ArgumentException("PLAYER_MESSAGE requires a non-empty message up to 500 characters.");
                payloadJson ??= JsonSerializer.Serialize(new { message = msg });
            }
            else if (normalizedCommand == CommandTypes.CloseApprovedApplication)
            {
                var target = ExtractJsonText(parsedPayload, "executablePath", "processName", "title", "gameId") ?? reason?.Trim();
                if (string.IsNullOrWhiteSpace(target) || target.Length > 500)
                    throw new ArgumentException("CLOSE_APPROVED_APPLICATION requires a target application or game identifier.");
            }
        }
        commandType = normalizedCommand;

        var device = await _deviceRepo.GetByIdAsync(deviceId, ct);
        if (device == null || device.RegistrationStatus != RegistrationStatuses.Approved)
            throw new InvalidOperationException("Commands can only be dispatched to approved devices.");

        if (commandType == CommandTypes.EnterMaintenance && DeviceState.IsInMaintenance(device, DateTime.UtcNow))
            throw new InvalidOperationException("This PC is already in maintenance. Use Exit maintenance when the work is finished, or Get status to see its current state.");

        var disruptivePower = commandType is "SHUTDOWN" or "RESTART" or "SLEEP" or "HIBERNATE";
        if (disruptivePower && _sessions == null)
            throw new InvalidOperationException("Session state is unavailable; power commands are disabled.");
        if (commandType is CommandTypes.EnterMaintenance or CommandTypes.UpdateClient && _sessions != null)
        {
            var blockingSession = await _sessions.GetActiveSessionForDeviceAsync(deviceId, ct);
            if (blockingSession != null)
                throw new InvalidOperationException($"Command '{commandType}' cannot be dispatched while a gaming session ({blockingSession.SessionStatus}) is active or reserved.");
        }

        CommandConflicts.Ensure(await _commandRepo.GetByDeviceIdAsync(deviceId, 50, ct) ?? [], commandType, DateTime.UtcNow);

        // Last, so that a busy PC is reported as busy before the package is looked at.
        if (commandType == CommandTypes.UpdateClient)
            (payloadJson, expirySeconds) = await PrepareClientUpdateAsync(device, payloadJson, expirySeconds, ct);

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
            PayloadJson = payloadJson,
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
                PayloadJson = command.PayloadJson,
                ExpiresAtUtc = command.ExpiresAt
            }, ct);
        }

        return command;
    }

    /// <summary>
    /// Sends through the registered <see cref="IWakeOnLanSender"/> to every adapter with a valid MAC (primary first),
    /// skipping adapters the agent reported as not supporting Wake-on-LAN.
    /// </summary>
    private async Task<string?> SendWakeThroughSenderAsync(Device device, CancellationToken ct)
    {
        var targets = device.NetworkInterfaces
            .Where(n => n.WolSupported != false && WakeOnLanPacket.ParseMac(n.MacAddress) != null)
            .OrderByDescending(n => n.IsPrimary)
            .Select(n => new WakeOnLanTarget(n.MacAddress, n.SubnetCidr))
            .ToList();
        if (targets.Count == 0)
            return "No Wake-on-LAN-enabled network interface is configured.";
        try
        {
            return await _wakeOnLan!.SendAsync(targets, ct) > 0 ? null : "The server could not send the Wake-on-LAN packet.";
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
        {
            return "The server could not send the Wake-on-LAN packet.";
        }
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
        if (status is not ("ACKNOWLEDGED" or "SUCCEEDED" or "FAILED" or "EXPIRED" or "SCHEDULED" or "REJECTED" or "UNSUPPORTED" or "UNKNOWN" or "CANCELLED"))
            return false;

        if (status == "ACKNOWLEDGED" && (ack.ResultPayload != null || ack.ErrorMessage != null ||
            ack.ObservedKioskState != null || ack.ObservedAtUtc.HasValue)) return false;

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
        if (!ValidateCorrelation(command, status, normalizedObserved, ack, out _)) return false;
        var hasReceipt = command.CommandLogs.Any(IsAgentReceipt);
        if (IsOrdinaryCommandReplay(command, status, hasReceipt)) return true;
        if (!CanAdvanceOrdinaryCommand(command, status, hasReceipt)) return false;

        var now = DateTime.UtcNow;
        if (status != "EXPIRED" && ack.ExecutedAtUtc > command.ExpiresAt)
            return false;
        command.CommandStatus = status;
        if (status == "ACKNOWLEDGED")
        {
            command.CompletedAt = null;
        }
        else
        {
            command.CompletedAt = now;
            command.ErrorMessage = ack.ErrorMessage is { Length: > 1000 } ? ack.ErrorMessage[..1000] : ack.ErrorMessage;
            command.ResultPayload = ack.ResultPayload;
        }

        var applied = await _commandRepo.CompleteCommandAsync(command, new DeviceCommandLog
        {
            CommandId = command.Id,
            EventType = status,
            Details = status == "ACKNOWLEDGED" ? DeviceCommandLog.AgentReceipt : command.ErrorMessage ?? "Command acknowledged by agent",
            EventTime = now
        }, ct);
        if (!applied)
            return command.CommandStatus == status && command.DispatchedAt.HasValue;

        if (_db != null && status == "SUCCEEDED")
        {
            if (command.CommandType == CommandTypes.GetStatus)
            {
                await ClearStalePowerAfterGetStatusAsync(_db, command, now, ct);
                await _db.SaveChangesAsync(ct);
            }
            else if (command.CommandType is CommandTypes.EnterMaintenance or CommandTypes.ExitMaintenance)
            {
                var dev = await _deviceRepo.GetByIdAsync(command.DeviceId, ct);
                if (dev != null)
                {
                    var entering = command.CommandType == CommandTypes.EnterMaintenance;
                    dev.IsMaintenance = entering;
                    dev.MaintenanceReason = entering ? (command.Reason ?? "Remote maintenance") : null;
                    dev.MaintenanceUntilUtc = entering ? MaintenanceLease.ResolveExpiry(ack.ResultPayload, now) : null;
                    if (!entering) dev.DesiredKioskState = "LOCKED";
                    dev.UpdatedAt = now;
                    await _deviceRepo.UpdateAsync(dev, ct);
                }
            }
        }

        if (_hubContext is not null)
            await AdminRealtime.SendForDeviceAsync(_hubContext.Clients, _deviceRepo, ack.DeviceId,
                "CommandAcknowledged", new { ack.CommandId, ack.DeviceId }, ct);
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
            SELECT * FROM device_commands WHERE id = {ack.CommandId} AND device_id = {ack.DeviceId} FOR UPDATE
            """).SingleOrDefaultAsync(ct);

        if (command == null || command.DeviceId != ack.DeviceId) return false;
        if (status == "SCHEDULED" && command.CommandType is not ("SHUTDOWN" or "RESTART")) return false;
        if (command.CommandType == "WAKE") return false;
        if (!ValidateCorrelation(command, status, normalizedObserved, ack, out var evidenceSessionRevision)) return false;

        if (command.CompletionSessionId == null)
        {
            var hasReceipt = command.CommandStatus == "ACKNOWLEDGED" &&
                await _db.DeviceCommandLogs.AnyAsync(log => log.CommandId == command.Id &&
                    log.EventType == "ACKNOWLEDGED" && log.Details == DeviceCommandLog.AgentReceipt, ct);
            if (IsOrdinaryCommandReplay(command, status, hasReceipt)) return true;
            if (!CanAdvanceOrdinaryCommand(command, status, hasReceipt)) return false;

            command.CommandStatus = status;
            if (status == "ACKNOWLEDGED")
            {
                command.CompletedAt = null;
            }
            else
            {
                command.CompletedAt = now;
                command.ErrorMessage = ack.ErrorMessage is { Length: > 1000 } ? ack.ErrorMessage[..1000] : ack.ErrorMessage;
                command.ResultPayload = ack.ResultPayload;
            }
            _db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id, EventType = status,
                Details = status == "ACKNOWLEDGED" ? DeviceCommandLog.AgentReceipt : (command.ErrorMessage ?? "Command acknowledged by agent"), EventTime = now
            });

            var cmdDevice = await _db.Devices.Include(d => d.Status).FirstOrDefaultAsync(d => d.Id == command.DeviceId, ct);
            if (cmdDevice != null && normalizedObserved != null &&
                DeviceState.TryApplyObservedKioskState(cmdDevice, normalizedObserved, ack.ObservationEpoch, ack.ObservedAtUtc, now, out var kioskChanged) &&
                kioskChanged)
            {
                DeviceNotifications.EnqueueScoped(_db, "KIOSK_STATE_UPDATED", cmdDevice.BranchId, "KioskStateUpdated", new
                {
                    deviceId = cmdDevice.Id,
                    observedKioskState = cmdDevice.ObservedKioskState,
                    desiredKioskState = cmdDevice.DesiredKioskState,
                    timestamp = cmdDevice.KioskStateUpdatedAtUtc
                });
            }

            if (cmdDevice != null && status == "SUCCEEDED" &&
                command.CommandType is CommandTypes.EnterMaintenance or CommandTypes.ExitMaintenance)
            {
                var entering = command.CommandType == CommandTypes.EnterMaintenance;
                cmdDevice.IsMaintenance = entering;
                cmdDevice.MaintenanceReason = entering ? (command.Reason ?? "Remote maintenance") : null;
                cmdDevice.MaintenanceUntilUtc = entering ? MaintenanceLease.ResolveExpiry(ack.ResultPayload, now) : null;
                if (!entering) cmdDevice.DesiredKioskState = "LOCKED";
                cmdDevice.UpdatedAt = now;
                var maintPayload = new { deviceId = cmdDevice.Id, isMaintenance = entering, reason = cmdDevice.MaintenanceReason, timestamp = now };
                DeviceNotifications.EnqueueScoped(_db, "DEVICE_MAINTENANCE_CHANGED", cmdDevice.BranchId, "DeviceMaintenanceChanged", maintPayload);
                DeviceNotifications.Enqueue(_db, "DEVICE_MAINTENANCE_CHANGED", $"device_{cmdDevice.Id}", "DeviceMaintenanceChanged", maintPayload);
            }

            if (status == "SUCCEEDED" && command.CommandType == CommandTypes.GetStatus)
                await ClearStalePowerAfterGetStatusAsync(_db, command, now, ct);

            await _db.SaveChangesAsync(ct);
            if (transaction != null) await transaction.CommitAsync(ct);
            if (_hubContext is not null)
                await AdminRealtime.SendForDeviceAsync(_hubContext.Clients, _deviceRepo, ack.DeviceId,
                    "CommandAcknowledged", new { ack.CommandId, ack.DeviceId }, ct);
            return true;
        }

        if (command.CommandStatus is "SUCCEEDED" or "FAILED" or "EXPIRED" or "REJECTED" or "UNSUPPORTED" or "UNKNOWN" or "CANCELLED")
        {
            if (command.CommandStatus == status && command.DispatchedAt.HasValue)
                return true;
            if (command.CommandStatus == "CANCELLED" && status == "CANCELLED")
                return true;
            return false;
        }

        var device = await _db.Devices.Include(d => d.Status).SingleAsync(d => d.Id == command.DeviceId, ct);
        var sessionRevision = await SessionCompletionLockContext.ReadCurrentSessionRevisionAsync(_db, command, ct);
        if (sessionRevision > 0 && evidenceSessionRevision is long suppliedRevision && suppliedRevision != sessionRevision)
            return false;

        if (sessionRevision <= 0)
        {
            command.CommandStatus = "CANCELLED";
            command.CompletedAt = now;
            command.ErrorMessage = "Superseded by a newer session or device assignment.";
            command.ResultPayload = JsonSerializer.Serialize(new
            {
                commandId = command.Id,
                sessionId = command.CompletionSessionId,
                deviceRevision = command.CompletionDeviceRevision,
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
        else if (command.CommandStatus is not ("DISPATCHED" or "ACKNOWLEDGED"))
        {
            return false;
        }
        else if (status == "ACKNOWLEDGED")
        {
            if (command.CommandStatus == "ACKNOWLEDGED" && command.DispatchedAt.HasValue)
                return true;
            command.CommandStatus = "ACKNOWLEDGED";
            command.CompletedAt = null;
            _db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = command.Id, EventType = "ACKNOWLEDGED",
                Details = DeviceCommandLog.AgentReceipt, EventTime = now
            });
            shouldNotifyCommand = true;
            result = true;
        }
        else if (status == "SUCCEEDED" &&
                 (command.ExpiresAt <= now || device.RegistrationStatus != RegistrationStatuses.Approved ||
                  DeviceState.IsInMaintenance(device, now) || string.IsNullOrWhiteSpace(device.Status?.ObservationEpoch) ||
                  !string.Equals(ack.ObservationEpoch, device.Status.ObservationEpoch, StringComparison.Ordinal) ||
                  ack.ObservedAtUtc is null || ack.ObservedAtUtc == default(DateTime)))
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
                DeviceNotifications.EnqueueScoped(_db, "KIOSK_STATE_UPDATED", device.BranchId, "KioskStateUpdated", kioskChangedPayload);
            }
            shouldNotifyCommand = true;
            result = true;
        }
        else
        {
            var changed = false;
            var observationAccepted = normalizedObserved != null && (status == "SUCCEEDED" || normalizedObserved != "LOCKED") &&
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
                DeviceNotifications.EnqueueScoped(_db, "KIOSK_STATE_UPDATED", device.BranchId, "KioskStateUpdated", kioskChangedPayload);
            }

            shouldNotifyCommand = true;
            result = true;
        }

        if (shouldNotifyCommand && transaction is null)
            DeviceNotifications.EnqueueScoped(_db, "SESSION_COMPLETION_LOCK_OUTCOME", device.BranchId, "CommandAcknowledged",
                new { commandId = ack.CommandId, deviceId = ack.DeviceId });
        await _db.SaveChangesAsync(ct);
        if (transaction != null) await transaction.CommitAsync(ct);
        if (shouldNotifyCommand && _hubContext is not null)
            await AdminRealtime.SendAsync(_hubContext.Clients, device.BranchId,
                "CommandAcknowledged", new { ack.CommandId, ack.DeviceId }, ct);
        return result;
    }

    private static async Task ClearStalePowerAfterGetStatusAsync(
        GamingCafeDbContext db, DeviceCommand getStatusCommand, DateTime now, CancellationToken ct)
    {
        var stalePower = await db.DeviceCommands.Where(other => other.DeviceId == getStatusCommand.DeviceId &&
            other.Id != getStatusCommand.Id &&
            (other.CommandType == "SHUTDOWN" || other.CommandType == "RESTART" || other.CommandType == "SLEEP" || other.CommandType == "HIBERNATE") &&
            (other.CommandStatus == "SCHEDULED" || other.CommandStatus == "UNKNOWN") &&
            other.ExpiresAt > now &&
            other.RequestedAt <= getStatusCommand.RequestedAt)
            .ToListAsync(ct);
        foreach (var power in stalePower)
        {
            power.CommandStatus = "CANCELLED";
            power.CompletedAt = now;
            power.ErrorMessage = "Cleared after live agent status check confirmed station online.";
            db.DeviceCommandLogs.Add(new DeviceCommandLog
            {
                CommandId = power.Id,
                EventType = "CANCELLED",
                Details = power.ErrorMessage,
                EventTime = now
            });
        }
    }

    private static bool IsAgentReceipt(DeviceCommandLog log) =>
        log.EventType == "ACKNOWLEDGED" && log.Details == DeviceCommandLog.AgentReceipt;

    private static bool IsOrdinaryCommandReplay(DeviceCommand command, string status, bool hasReceipt) =>
        command.CommandStatus == status && command.DispatchedAt.HasValue &&
        (status != "ACKNOWLEDGED" || (command.CompletedAt == null && hasReceipt));

    private static bool CanAdvanceOrdinaryCommand(DeviceCommand command, string status, bool hasReceipt) =>
        command.CompletedAt == null && command.DispatchedAt.HasValue &&
        (command.CommandStatus == "DISPATCHED" ||
         (command.CommandStatus == "ACKNOWLEDGED" && status != "ACKNOWLEDGED" && hasReceipt));

    private static bool ValidateCorrelation(DeviceCommand command, string status, string? normalizedObserved, CommandAckDto ack,
        out long? evidenceSessionRevision)
    {
        evidenceSessionRevision = ack.SessionRevision;
        if (command.CompletionSessionId is null)
        {
            // The Agent reports receipt for every command it runs (WAKE never reaches an Agent and is refused earlier).
            if (ack.SessionId.HasValue || ack.DeviceRevision.HasValue || ack.SessionRevision.HasValue || status == "CANCELLED")
                return false;
            return true;
        }

        if (status == "ACKNOWLEDGED") return false;
        if (ack.SessionId is Guid suppliedSession && (suppliedSession == Guid.Empty || suppliedSession != command.CompletionSessionId.Value))
            return false;
        if (ack.DeviceRevision is long suppliedRev && suppliedRev != command.CompletionDeviceRevision)
            return false;
        if (ack.SessionRevision is <= 0)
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
                    if (property.Name == "commandId" &&
                        (property.Value.ValueKind != JsonValueKind.String || !property.Value.TryGetGuid(out var commandId) || commandId != command.Id))
                        return false;
                    if (property.Name == "sessionId" &&
                        (property.Value.ValueKind != JsonValueKind.String || !property.Value.TryGetGuid(out var sessionId) || sessionId != command.CompletionSessionId))
                        return false;
                    if (property.Name == "deviceRevision" &&
                        (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt64(out var deviceRevision) ||
                         deviceRevision != command.CompletionDeviceRevision))
                        return false;
                    if (property.Name == "sessionRevision")
                    {
                        if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt64(out var revision) ||
                            revision <= 0 || (ack.SessionRevision.HasValue && revision != ack.SessionRevision))
                            return false;
                        evidenceSessionRevision = revision;
                    }
                    if (property.Name is "companionConnected" or "overlayVerified" &&
                        property.Value.ValueKind != JsonValueKind.True)
                        return false;
                    if (property.Name == "observedAtUtc" &&
                        (property.Value.ValueKind != JsonValueKind.String || !property.Value.TryGetDateTimeOffset(out var observedAt) ||
                         observedAt == default))
                        return false;
                    if (property.Name == "observationSource" &&
                        (property.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(property.Value.GetString())))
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
    Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken ct = default, Guid? branchId = null);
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

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken ct = default, Guid? branchId = null)
    {
        var devices = await _deviceRepo.GetAllAsync(null, ct);
        if (branchId.HasValue) devices = devices.Where(d => d.BranchId == branchId.Value).ToList();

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

        var recentEvents = await _logRepo.GetSecurityEventsAsync(10, ct, branchId);
        var activeSessions = await _sessionRepo.GetActiveSessionsAsync(ct);

        return new DashboardSummaryDto
        {
            TotalDevices = devices.Count,
            OnlineDevices = deviceSummaries.Count(d => d.IsOnline),
            OfflineDevices = deviceSummaries.Count(d => !d.IsOnline && d.RegistrationStatus == RegistrationStatuses.Approved),
            PendingApprovals = devices.Count(d => d.RegistrationStatus == RegistrationStatuses.Pending),
            ActiveSessions = activeSessions.Count(s => !branchId.HasValue || s.BranchId == branchId.Value),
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
        CancellationToken ct = default,
        Guid? rateId = null)
    {
        if (string.IsNullOrWhiteSpace(pricingType))
            throw new ArgumentException("A pricing type (HOURLY or PACKAGE) is required.", nameof(pricingType));
        if (durationMinutes <= 0)
            throw new ArgumentException("Duration must be greater than zero.", nameof(durationMinutes));
        if (durationMinutes > PricingLimits.MaxSessionDurationMinutes)
            throw new ArgumentException($"Duration cannot exceed {PricingLimits.MaxSessionDurationMinutes} minutes. Use an approved extension for longer play.", nameof(durationMinutes));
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

        if (durationMinutes > 720)
            throw new ArgumentException("Hourly duration must be between 1 and 720 minutes.", nameof(durationMinutes));
        var rate = rateId is Guid requestedRate
            ? await _sessionRepo.GetRateByIdAsync(requestedRate, ct)
            : await _sessionRepo.GetDefaultRateAsync(ct);
        if (rateId.HasValue && rate?.IsActive != true)
            throw new InvalidOperationException("The selected hourly rate is unavailable.");
        if (rate == null)
            throw new PricingConfigurationException("session_rates", "No active default hourly rate is configured. An administrator must mark one active rate as the default.");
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
        hourly.RateDescription = rate.Description;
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
    Task<PriceCalculationResultDto> CalculatePriceAsync(string pricingType, int durationMinutes, Guid? packageId = null, decimal discount = 0, CancellationToken ct = default, Guid? rateId = null);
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
    private readonly IDeviceCommandService _cmdService;
    private readonly IHubContext<AgentHub>? _hubContext;
    private readonly ILogger<GamingSessionService>? _logger;
    private readonly ITaxConfigurationProvider? _taxConfigProvider;
    private ITaxConfigurationProvider _taxConfig => _taxConfigProvider
        ?? throw new InvalidOperationException("Binding quotes are not available: no tax configuration provider is registered.");
    private readonly SessionPostCommitActions _postCommit;
    private readonly byte[]? _quoteSigningKey;

    private sealed record SignedQuote(Guid QuoteId, Guid? DeviceId);

    public GamingSessionService(
        ISessionRepository sessionRepo,
        IDeviceRepository deviceRepo,
        IPricingEngine pricingEngine,
        ILogRepository logRepo,
        IDeviceCommandService cmdService,
        IHubContext<AgentHub>? hubContext = null,
        ILogger<GamingSessionService>? logger = null,
         ITaxConfigurationProvider? taxConfig = null,
        SessionPostCommitActions? postCommit = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null)
    {
        var signingSecret = configuration?["Jwt:SecretKey"];
        if (!string.IsNullOrWhiteSpace(signingSecret))
            _quoteSigningKey = HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingSecret), "GCMS/persisted-session-quote/v2"u8);
        _taxConfigProvider = taxConfig;
        _sessionRepo = sessionRepo;
        _deviceRepo = deviceRepo;
        _pricingEngine = pricingEngine;
        _cmdService = cmdService;
        _hubContext = hubContext;
        _logger = logger;
        _postCommit = postCommit ?? new SessionPostCommitActions();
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
        if (customer != null && customer.BranchId != device.BranchId)
            throw new InvalidOperationException("Customer and gaming station must belong to the same branch.");

        var paymentMethod = request.PaymentMethod.ToUpperInvariant();
        // WALLET only for the customer self-service path, which settles the invoice from the wallet ledger at once or cancels
        // the session (CustomerSessionService). A staff start cannot be labelled WALLET without a real ledger debit.
        var walletSelfService = paymentMethod == "WALLET" && adminUserId == CustomerSessionService.SelfServiceActorId;
        if (paymentMethod is not ("CASH" or "UPI" or "CARD" or "SPLIT") && !walletSelfService)
            throw new ArgumentException("Select a supported payment method.");

        var nowUtc = DateTime.UtcNow;
        PricingQuote? quote = null;
        PriceCalculationResultDto pricing;
        var requestedQuoteId = request.QuoteId;
        if (request.QuoteReference != null)
        {
            var reference = ValidateQuoteReference(request.QuoteReference);
            if ((requestedQuoteId.HasValue && requestedQuoteId.Value != reference.QuoteId) ||
                (reference.DeviceId.HasValue && reference.DeviceId.Value != deviceId))
                throw new SessionConflictException("The session details do not match the signed quote. Refresh the quote.");
            requestedQuoteId = reference.QuoteId;
        }

        if (requestedQuoteId is Guid quoteId)
        {
            // Device-scoped quotes use a custom UUID. They always require their signed device proof.
            if (request.QuoteReference == null && IsDeviceScopedQuoteId(quoteId))
                throw new ArgumentException("The signed session quote is required for this device-scoped quote.");
            quote = await _sessionRepo.GetQuoteByIdAsync(quoteId, ct) ?? throw new KeyNotFoundException("Quote not found.");
            if (quote.QuoteStatus != QuoteStatuses.Issued)
                throw new InvalidOperationException("This quote has already been used. Create a new quote.");
            if (quote.ExpiresAtUtc <= nowUtc)
                throw new InvalidOperationException("This quote has expired. Create a new quote.");
            bool matches = string.Equals(quote.PricingType, request.PricingType, StringComparison.OrdinalIgnoreCase)
                && quote.PackageId == request.PackageId
                && (!request.RateId.HasValue || quote.RateId == request.RateId)
                && quote.DiscountAmount == request.DiscountAmount
                && quote.CustomerId == request.CustomerId
                && (!request.RateId.HasValue || quote.RateId == request.RateId)
                && (quote.PricingType == "PACKAGE" || quote.DurationMinutes == request.DurationMinutes);
            if (!matches)
            {
                if (request.QuoteReference != null)
                    throw new SessionConflictException("The session details do not match the signed quote. Refresh the quote.");
                throw new ArgumentException("The session details do not match the quote. Create a new quote for these details.");
            }
            pricing = QuoteToPricing(quote);
        }
        else
        {
            pricing = await _pricingEngine.CalculateSessionPriceAsync(
                request.PricingType, request.DurationMinutes, request.PackageId, request.DiscountAmount, nowUtc, ct, request.RateId);
        }
        var customerType = request.CustomerId.HasValue ? CustomerTypes.Registered : CustomerTypes.Guest;

        int durationMinutes = pricing.DurationMinutes;
        if (durationMinutes < 1 || durationMinutes > int.MaxValue / 60)
            throw new ArgumentException("The session duration is outside the supported range.");
        var endUtc = nowUtc.AddMinutes(durationMinutes);

        var session = new GamingSession
        {
            Id = Guid.NewGuid(),
            BranchId = device.BranchId,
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
            TaxMethodSnapshot = pricing.TaxMethod,
            RateTypeSnapshot = pricing.RateTypeApplied,
            RoundingRuleSnapshot = pricing.RoundingRule,
            MinimumChargeSnapshot = pricing.MinimumCharge,
            ExtensionHourlyRateSnapshot = pricing.ExtensionHourlyRate,
            CustomerTypeSnapshot = customerType,
            PricingCalculatedAtUtc = pricing.CalculatedAtUtc,
            QuoteId = quote?.Id,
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
        // Extensions are charged at the rate and tax rules snapshotted when the session started.
        var pricing = await _pricingEngine.CalculateExtensionPriceAsync(session, request.AdditionalMinutes, now, ct);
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
        session.BaseAmount += pricing.BaseAmount;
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

    public async Task<PriceCalculationResultDto> CalculatePriceAsync(string pricingType, int durationMinutes, Guid? packageId = null, decimal discount = 0, CancellationToken ct = default, Guid? rateId = null)
        => await _pricingEngine.CalculateSessionPriceAsync(pricingType, durationMinutes, packageId, discount, DateTime.UtcNow, ct, rateId);

    public async Task<SessionExtensionRequestDto> RequestExtensionAsync(Guid sessionId, int additionalMinutes, CancellationToken ct = default)
    {
        if (additionalMinutes < 1 || additionalMinutes > 480)
            throw new ArgumentException("Extension duration must be between 1 and 480 minutes.");
        var session = await _sessionRepo.GetByIdAsync(sessionId, ct);
        if (session == null) throw new KeyNotFoundException("Session not found.");
        EnsurePlayable(session, DateTime.UtcNow, "request an extension for");

        // A second press, a retry or a reconnect asks for the same thing: staff keep one pending entry to act on.
        var pending = (await _sessionRepo.GetPendingExtensionRequestsAsync(ct))
            .FirstOrDefault(r => r.SessionId == sessionId && r.RequestedDurationMinutes == additionalMinutes);
        if (pending != null)
            return new SessionExtensionRequestDto
            {
                Id = pending.Id, SessionId = pending.SessionId, DeviceId = pending.DeviceId,
                DeviceCode = session.Device?.DeviceCode ?? "", CustomerName = session.CustomerName,
                RequestedDurationMinutes = pending.RequestedDurationMinutes, CalculatedAmount = pending.CalculatedAmount,
                RequestStatus = pending.RequestStatus, RequestedAt = pending.RequestedAt
            };

        var pricing = await _pricingEngine.CalculateExtensionPriceAsync(session, additionalMinutes, DateTime.UtcNow, ct);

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
                await AdminRealtime.SendForDeviceAsync(_hubContext.Clients, _deviceRepo, req.DeviceId,
                    "ExtensionReviewed", notification, ct);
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
            HourlyRate = r.HourlyRate,
            WeekendRate = r.WeekendRate,
            PeakRate = r.PeakRate,
            PeakStartHour = r.PeakStartHour,
            PeakEndHour = r.PeakEndHour,
            IsActive = r.IsActive,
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
        if (request.DeviceId.HasValue &&
            (_quoteSigningKey == null || request.DeviceId.Value == Guid.Empty))
            throw new ArgumentException("A valid device and quote signing configuration are required.");
        var validity = await _taxConfig.GetRequiredQuoteValidityMinutesAsync(ct);
        var now = DateTime.UtcNow;
        var pricing = await _pricingEngine.CalculateSessionPriceAsync(
            request.PricingType, request.DurationMinutes, request.PackageId, request.DiscountAmount, now, ct, request.RateId);
        var quote = new PricingQuote
        {
            Id = NewQuoteId(request.DeviceId.HasValue),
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
        var result = QuoteToPricing(quote);
        result.RateDescription = pricing.RateDescription;
        if (_quoteSigningKey != null)
        {
            var payload = JsonSerializer.SerializeToUtf8Bytes(new SignedQuote(quote.Id, request.DeviceId));
            var mac = HMACSHA256.HashData(_quoteSigningKey, payload);
            result.QuoteReference = $"GCMS-Q2.{Convert.ToBase64String(payload)}.{Convert.ToBase64String(mac)}";
        }
        return result;
    }

    private static Guid NewQuoteId(bool deviceScoped)
    {
        var id = Guid.NewGuid();
        if (!deviceScoped) return id;

        // UUID v8 distinguishes IDs requiring device proof from the existing random v4 quotes.
        var bytes = id.ToByteArray(bigEndian: true);
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }

    private static bool IsDeviceScopedQuoteId(Guid id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.TryWriteBytes(bytes, bigEndian: true, out _);
        return (bytes[6] & 0xf0) == 0x80;
    }

    private SignedQuote ValidateQuoteReference(string token)
    {
        const string invalid = "The session quote is invalid. Refresh the quote.";
        if (_quoteSigningKey == null || token.Length > 1024)
            throw new ArgumentException(invalid);
        var parts = token.Split('.');
        if (parts.Length != 3 || parts[0] != "GCMS-Q2")
            throw new ArgumentException(invalid);
        try
        {
            var payload = Convert.FromBase64String(parts[1]);
            var mac = Convert.FromBase64String(parts[2]);
            if (!CryptographicOperations.FixedTimeEquals(mac, HMACSHA256.HashData(_quoteSigningKey, payload)))
                throw new ArgumentException(invalid);
            var reference = JsonSerializer.Deserialize<SignedQuote>(payload);
            return reference is { QuoteId: var id } && id != Guid.Empty &&
                IsDeviceScopedQuoteId(id) == reference.DeviceId.HasValue
                ? reference : throw new ArgumentException(invalid);
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new ArgumentException(invalid);
        }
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
            BranchId = s.BranchId,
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
