using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using GamingCafe.Api.Data;
using GamingCafe.Api.Hubs;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Authentication;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.Api.Controllers;

[ApiController]
[Route("api/devices")]
public class DevicesController : ControllerBase
{
    private readonly IDeviceService _deviceService;
    private readonly GamingCafeDbContext? _db;
    private readonly IBranchAccessService? _branchAccess;
    private readonly DeviceEnrollmentService? _enrollment;

    public DevicesController(IDeviceService deviceService, GamingCafeDbContext? db = null, IBranchAccessService? branchAccess = null,
        DeviceEnrollmentService? enrollment = null)
    {
        _deviceService = deviceService;
        _db = db;
        _branchAccess = branchAccess;
        _enrollment = enrollment;
    }

    [EnableRateLimiting("AuthPolicy")]
    [RequestSizeLimit(32 * 1024)]
    [HttpPost("register")]
    public async Task<IActionResult> RegisterDevice([FromBody] DeviceRegistrationRequestDto req)
    {
        if (string.IsNullOrWhiteSpace(req.DeviceCode) || string.IsNullOrWhiteSpace(req.DisplayName))
            return BadRequest(new { message = "DeviceCode and DisplayName are required." });

        if (string.IsNullOrWhiteSpace(req.CertificateThumbprint))
            return BadRequest(new { message = "Valid CertificateThumbprint is required for secure enrollment." });

        if (!DeviceObservationValidation.IsValid(req))
            return BadRequest(new { message = "The device identity or network information is invalid." });

        try
        {
            var result = await _deviceService.RegisterDeviceAsync(req, HttpContext.RequestAborted);
            if (!string.IsNullOrWhiteSpace(req.EnrollmentCode) && result.RegistrationStatus == RegistrationStatuses.Pending)
                result = await ApplyEnrollmentCodeAsync(result, req.EnrollmentCode, HttpContext.RequestAborted);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new { message = "The device identity is already registered." });
        }
    }

    /// <summary>
    /// A valid Admin-issued enrollment code approves the newly registered PC through the normal approval path, attributed to
    /// the administrator who issued the code. Without a valid code the PC simply stays pending for manual approval.
    /// </summary>
    private async Task<DeviceRegistrationResponseDto> ApplyEnrollmentCodeAsync(DeviceRegistrationResponseDto result, string code, CancellationToken ct)
    {
        if (_enrollment is null || _db is null) return result;
        var redeemed = await _enrollment.RedeemAsync(code, result.BackendDeviceId, ct);
        if (redeemed is null)
        {
            result.Message = "The enrollment code was not accepted (unknown, expired, already used or revoked). This PC waits for administrator approval.";
            return result;
        }
        if (redeemed.StationName is { Length: > 0 } stationName)
        {
            var device = await _db.Devices.FirstOrDefaultAsync(d => d.Id == result.BackendDeviceId, ct);
            if (device != null) { device.DisplayName = stationName; device.UpdatedAt = DateTime.UtcNow; await _db.SaveChangesAsync(ct); }
        }
        try
        {
            if (await _deviceService.ApproveDeviceAsync(result.BackendDeviceId, redeemed.CreatedByUserId, ct))
            {
                result.RegistrationStatus = RegistrationStatuses.Approved;
                result.Message = "Approved with the administrator's enrollment code.";
            }
        }
        catch (InvalidOperationException ex)
        {
            result.Message = "The enrollment code was accepted but approval could not complete (" + ex.Message + "). An administrator can approve the PC manually.";
        }
        return result;
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status, CancellationToken ct = default)
    {
        var scope = _branchAccess != null ? await _branchAccess.ResolveScopeAsync(User, null, ct) : null;
        var devices = await _deviceService.GetAllDevicesAsync(status, ct);
        if (scope?.FilterBranchId is { } filterBranchId)
            devices = devices.Where(d => d.BranchId == filterBranchId).ToList();
        var cutoff = await GetHeartbeatCutoffAsync();
        var now = DateTime.UtcNow;
        var latestLocks = new Dictionary<Guid, DeviceCommand>();
        if (_db != null && devices.Count > 0)
        {
            var ids = devices.Select(d => d.Id).ToArray();
            var completionCommands = await _db.DeviceCommands.AsNoTracking()
                .Where(c => ids.Contains(c.DeviceId) && c.CompletionSessionId != null)
                .OrderByDescending(c => c.RequestedAt)
                .ToListAsync(ct);
            foreach (var cmd in completionCommands)
                latestLocks.TryAdd(cmd.DeviceId, cmd);
        }

        // The same power commands that stop a session from being started (SessionRepository), so the floor
        // does not offer a PC as available and then refuse it.
        var held = new Dictionary<Guid, string>();
        if (_db != null && devices.Count > 0)
        {
            var ids = devices.Select(d => d.Id).ToArray();
            var powerCommands = await _db.DeviceCommands.AsNoTracking()
                .Where(c => ids.Contains(c.DeviceId) && c.ExpiresAt > now &&
                    (c.CommandType == "SHUTDOWN" || c.CommandType == "RESTART" || c.CommandType == "SLEEP" || c.CommandType == "HIBERNATE") &&
                    (c.CommandStatus == "PENDING" || c.CommandStatus == "DISPATCHED" || c.CommandStatus == "ACKNOWLEDGED" ||
                     c.CommandStatus == "SCHEDULED" || c.CommandStatus == "UNKNOWN"))
                .Select(c => new { c.DeviceId, c.CommandType })
                .ToListAsync(ct);
            foreach (var command in powerCommands)
                held.TryAdd(command.DeviceId, command.CommandType);
        }

        // An administrator LOCK stays in force across a new session until an UNLOCK (or maintenance) succeeds.
        // The agent stores the lock on receipt, so a delivered LOCK counts even if the screen did not confirm it.
        var adminLocked = new HashSet<Guid>();
        if (_db != null && devices.Count > 0)
        {
            var ids = devices.Select(d => d.Id).ToArray();
            var lastChange = await _db.DeviceCommands.AsNoTracking()
                .Where(c => ids.Contains(c.DeviceId) && c.CompletionSessionId == null &&
                    ((c.CommandType == "LOCK" && (c.CommandStatus == "SUCCEEDED" ||
                        ((c.CommandStatus == "FAILED" || c.CommandStatus == "UNKNOWN") &&
                         c.CommandLogs.Any(log => log.EventType == "ACKNOWLEDGED" && log.Details == DeviceCommandLog.AgentReceipt)))) ||
                     (c.CommandType == "UNLOCK" && c.CommandStatus == "SUCCEEDED") ||
                     (c.CommandType == "ENTER_MAINTENANCE" && (c.CommandStatus == "SUCCEEDED" || c.CommandStatus == "SCHEDULED"))))
                .GroupBy(c => c.DeviceId)
                .Select(g => new { DeviceId = g.Key, CommandType = g.OrderByDescending(c => c.RequestedAt).Select(c => c.CommandType).First() })
                .ToListAsync(ct);
            adminLocked.UnionWith(lastChange.Where(x => x.CommandType == "LOCK").Select(x => x.DeviceId));
        }

        var dtos = devices.Select(d =>
        {
            var isOnline = DeviceConnectivity.IsOnline(d, cutoff);
            var isMaintenance = DeviceState.IsInMaintenance(d, now);
            latestLocks.TryGetValue(d.Id, out var latestLock);
            var lockState = DeviceState.ComputeLockVisibilityState(d, isOnline, isMaintenance, latestLock, cutoff);
            return new
            {
                d.Id,
                d.BranchId,
                d.DeviceCode,
                d.DisplayName,
                d.Hostname,
                d.HardwareFingerprintHash,
                d.AgentVersion,
                d.RegistrationStatus,
                d.EnrollmentRevision,
                HasPendingCredential = d.Credentials.Any(c => c.CredentialStatus == CredentialStatuses.Pending),
                d.ApprovedBy,
                ApprovedByUsername = d.ApprovedByUser?.Username,
                d.ApprovedAt,
                IsMaintenance = isMaintenance,
                d.MaintenanceUntilUtc,
                d.MaintenanceReason,
                d.DesiredKioskState,
                d.ObservedKioskState,
                d.KioskStateUpdatedAtUtc,
                LockState = lockState,
                HeldByCommand = held.GetValueOrDefault(d.Id),
                AdminLocked = adminLocked.Contains(d.Id),
                LatestCompletionLock = DeviceState.ToSummary(latestLock),
                d.CreatedAt,
                d.UpdatedAt,
                IsOnline = isOnline,
                Status = d.Status == null ? null : new
                {
                    d.Status.LastSeenAt,
                    d.Status.LastIpAddress,
                    d.Status.ReportedPowerState,
                    d.Status.LastStatusChangeAt
                },
                NetworkInterfaces = d.NetworkInterfaces.Select(n => new
                {
                    n.InterfaceName,
                    n.MacAddress,
                    n.IpAddress,
                    n.SubnetCidr,
                    n.IsPrimary,
                    n.WolEnabled,
                    n.WolSupported
                })
            };
        });

        return Ok(dtos);
    }

    private async Task<DateTime> GetHeartbeatCutoffAsync()
    {
        var setting = _db == null ? null : await _db.SystemSettings.AsNoTracking()
            .Where(x => x.SettingKey == DeviceConnectivity.SettingKey)
            .Select(x => x.SettingValue)
            .SingleOrDefaultAsync(HttpContext?.RequestAborted ?? default);
        return DeviceConnectivity.Cutoff(DateTime.UtcNow, setting);
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id, [FromServices] IConfiguration? configuration = null)
    {
        var device = await _deviceService.GetDeviceByIdAsync(id);
        if (device == null) return NotFound();
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, device.BranchId, null, HttpContext?.RequestAborted ?? default);

        var ct = HttpContext?.RequestAborted ?? default;
        var telemetry = _db == null ? null : await _db.Set<DeviceTelemetry>().FindAsync([id], ct);
        var latestLock = _db == null ? null : await _db.DeviceCommands.AsNoTracking()
            .Where(c => c.DeviceId == id && c.CompletionSessionId != null)
            .OrderByDescending(c => c.RequestedAt)
            .FirstOrDefaultAsync(ct);
        var seconds = Math.Clamp(configuration?.GetValue<int?>("Telemetry:FreshnessSeconds") ?? 15, 1, 86400);
        var now = DateTime.UtcNow;
        var cutoff = await GetHeartbeatCutoffAsync();
        var isOnline = DeviceConnectivity.IsOnline(device, cutoff);
        var isMaintenance = DeviceState.IsInMaintenance(device, now);
        return Ok(new
        {
            device.Id,
            device.BranchId,
            device.DeviceCode,
            device.DisplayName,
            device.Hostname,
            device.HardwareFingerprintHash,
            device.AgentVersion,
            device.RegistrationStatus,
            device.EnrollmentRevision,
            HasPendingCredential = device.Credentials.Any(c => c.CredentialStatus == CredentialStatuses.Pending),
            device.ApprovedBy,
            ApprovedByUsername = device.ApprovedByUser?.Username,
            device.ApprovedAt,
            IsMaintenance = isMaintenance,
            device.MaintenanceUntilUtc,
            Telemetry = DeviceState.Telemetry(telemetry, now, seconds),
            device.MaintenanceReason,
            device.DesiredKioskState,
            device.ObservedKioskState,
            device.KioskStateUpdatedAtUtc,
            LockState = DeviceState.ComputeLockVisibilityState(device, isOnline, isMaintenance, latestLock, cutoff),
            LatestCompletionLock = DeviceState.ToSummary(latestLock),
            device.CreatedAt,
            device.UpdatedAt,
            IsOnline = isOnline,
            Status = device.Status == null ? null : new
            {
                device.Status.LastSeenAt,
                device.Status.LastIpAddress,
                device.Status.ReportedPowerState
            },
            Credentials = device.Credentials.Select(c => new
            {
                c.Id,
                c.CertificateThumbprint,
                c.CertificateSerialNumber,
                c.CertificateSubject,
                c.CredentialStatus,
                c.IssuedAt,
                c.ExpiresAt,
                c.RevokedAt
            }),
            NetworkInterfaces = device.NetworkInterfaces.Select(n => new
            {
                n.InterfaceName,
                n.MacAddress,
                n.IpAddress,
                n.SubnetCidr,
                n.IsPrimary,
                n.WolEnabled,
                n.WolSupported
            })
        });
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPatch("{id:guid}/display-name")]
    public async Task<IActionResult> UpdateDisplayName(Guid id, [FromBody] string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            return BadRequest(new { message = "Display name cannot be empty." });

        var existing = await _deviceService.GetDeviceByIdAsync(id);
        if (existing == null) return NotFound();
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, existing.BranchId, null, HttpContext?.RequestAborted ?? default);

        var success = await _deviceService.UpdateDisplayNameAsync(id, displayName);
        if (!success) return NotFound();

        return Ok(new { id, displayName });
    }

    public record MaintenanceModeRequest(bool IsMaintenance, string? Reason,
        [System.ComponentModel.DataAnnotations.Range(1, 240)] int? DurationMinutes = null);

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPatch("{id:guid}/maintenance")]
    public async Task<IActionResult> SetMaintenance(Guid id, [FromBody] MaintenanceModeRequest request)
    {
        var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(idClaim, out var adminId) || adminId == Guid.Empty) return Forbid();
        var existing = await _deviceService.GetDeviceByIdAsync(id);
        if (existing == null) return NotFound();
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, existing.BranchId, null, HttpContext?.RequestAborted ?? default);

        bool success;
        try
        {
            success = await _deviceService.SetMaintenanceModeAsync(id, request.IsMaintenance, request.Reason,
                adminId, HttpContext?.RequestAborted ?? default, request.DurationMinutes);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        if (!success) return NotFound();

        return Ok(new { id, request.IsMaintenance, request.Reason });
    }

    public record MaintenanceLeaseRequest(string Purpose, int DurationMinutes = 30);

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/maintenance-lease")]
    public async Task<IActionResult> AcquireMaintenanceLease(Guid id, [FromBody] MaintenanceLeaseRequest request)
    {
        var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(idClaim, out var adminId) || adminId == Guid.Empty) return Forbid();
        var existing = await _deviceService.GetDeviceByIdAsync(id);
        if (existing == null) return NotFound();
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, existing.BranchId, null, HttpContext?.RequestAborted ?? default);

        try
        {
            var lease = await _deviceService.AcquireMaintenanceLeaseAsync(
                id, request.Purpose, request.DurationMinutes, adminId, HttpContext?.RequestAborted ?? default);
            return Ok(lease);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpDelete("{id:guid}/maintenance-lease")]
    public async Task<IActionResult> ReleaseMaintenanceLease(Guid id, [FromQuery] Guid? leaseId = null)
    {
        var idClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(idClaim, out var adminId) || adminId == Guid.Empty) return Forbid();
        var existing = await _deviceService.GetDeviceByIdAsync(id);
        if (existing == null) return NotFound();
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, existing.BranchId, null, HttpContext?.RequestAborted ?? default);

        bool released = await _deviceService.ReleaseMaintenanceLeaseAsync(id, leaseId, adminId, HttpContext?.RequestAborted ?? default);
        return released ? Ok(new { id, released = true }) : NotFound();
    }
}

[ApiController]
[Route("api/devices/approvals")]
public class DeviceApprovalController : ControllerBase
{
    private readonly IDeviceService _deviceService;
    private readonly ILogger<DeviceApprovalController> _logger;
    private readonly IHubContext<AgentHub>? _hubContext;
    private readonly DeviceConnectionTracker? _connections;
    private readonly IBranchAccessService? _branchAccess;

    public DeviceApprovalController(IDeviceService deviceService, ILogger<DeviceApprovalController> logger, IHubContext<AgentHub>? hubContext = null,
        DeviceConnectionTracker? connections = null, IBranchAccessService? branchAccess = null)
    {
        _deviceService = deviceService;
        _logger = logger;
        _hubContext = hubContext;
        _connections = connections;
        _branchAccess = branchAccess;
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("pending")]
    public async Task<IActionResult> GetPending()
    {
        var scope = _branchAccess != null ? await _branchAccess.ResolveScopeAsync(User, null, HttpContext?.RequestAborted ?? default) : null;
        var pending = await _deviceService.GetAllDevicesAsync(RegistrationStatuses.Pending);
        if (scope?.FilterBranchId is { } filterBranchId)
            pending = pending.Where(d => d.BranchId == filterBranchId).ToList();
        return Ok(pending.Select(d => new
        {
            d.Id,
            d.BranchId,
            d.DeviceCode,
            d.DisplayName,
            d.Hostname,
            d.HardwareFingerprintHash,
            d.AgentVersion,
            d.CreatedAt,
            Thumbprint = (d.Credentials
                .Where(c => c.CredentialStatus == CredentialStatuses.Pending)
                .OrderByDescending(c => c.CreatedAt)
                .FirstOrDefault() ?? d.Credentials.OrderByDescending(c => c.CreatedAt).FirstOrDefault())?.CertificateThumbprint,
            d.EnrollmentRevision,
            AwaitingClientReenrollment = !d.Credentials.Any(c => c.CredentialStatus == CredentialStatuses.Pending),
            NetworkInterfaces = d.NetworkInterfaces.Select(n => new
            {
                n.InterfaceName,
                n.MacAddress,
                n.IpAddress,
                n.IsPrimary
            })
        }));
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromQuery] int? enrollmentRevision, CancellationToken ct)
        => await Review(id, approve: true, enrollmentRevision, ct);

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, [FromQuery] int? enrollmentRevision, CancellationToken ct)
        => await Review(id, approve: false, enrollmentRevision, ct);

    private async Task<IActionResult> Review(Guid id, bool approve, int? enrollmentRevision, CancellationToken ct)
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(adminIdStr, out var adminId);

        if (adminId == Guid.Empty) return Forbid();
        try
        {
            var existing = await _deviceService.GetDeviceByIdAsync(id, ct);
            if (existing == null) return NotFound(new { message = "Device not found." });
            if (_branchAccess != null)
                await _branchAccess.EnsureEntityBranchAsync(User, existing.BranchId, null, ct);

            var success = approve
                ? await _deviceService.ApproveDeviceAsync(id, adminId, ct, enrollmentRevision)
                : await _deviceService.RejectDeviceAsync(id, adminId, ct, enrollmentRevision);
            if (!success) return NotFound(new { message = "Device not found." });
            return Ok(new { message = approve ? "Device approved and credential activated." : "Device rejected.", deviceId = id });
        }
        catch (DeviceReviewConflictException ex)
        {
            return Conflict(new { message = ex.Message });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { message = "This device changed while being reviewed. Refresh the queue." });
        }
        catch (DbUpdateException ex)
        {
            var correlationId = Guid.NewGuid();
            _logger.LogError(ex, "Could not save enrollment review for device {DeviceId}. CorrelationId: {CorrelationId}", id, correlationId);
            return StatusCode(500, new
            {
                status = 500,
                message = "The device review and its audit records could not be saved. Refresh the queue before trying again.",
                correlationId
            });
        }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id)
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(adminIdStr, out var adminId);

        if (adminId == Guid.Empty) return Forbid();
        var existing = await _deviceService.GetDeviceByIdAsync(id, HttpContext.RequestAborted);
        if (existing == null) return NotFound(new { message = "Device not found." });
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, existing.BranchId, null, HttpContext.RequestAborted);
        var success = await _deviceService.RevokeDeviceAsync(id, adminId, HttpContext.RequestAborted);
        if (!success) return NotFound(new { message = "Device not found." });

        // A current agent closes immediately; older agents are still denied and aborted on
        // their next authenticated hub call. The tracker is process-local by design.
        var connectionIds = _connections?.GetConnectionIds(id) ?? [];
        try
        {
            if (_hubContext != null && connectionIds.Count > 0)
                await _hubContext.Clients.Clients(connectionIds).SendAsync("DeviceRevoked", new
                {
                    deviceId = id,
                    timestamp = DateTime.UtcNow
                }, HttpContext.RequestAborted);
        }
        finally
        {
            _connections?.AbortDevice(id);
        }

        return Ok(new { message = "Device credentials revoked.", deviceId = id });
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/authorize-reenroll")]
    public async Task<IActionResult> AuthorizeReenrollment(Guid id, CancellationToken ct)
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(adminIdStr, out var adminId) || adminId == Guid.Empty) return Forbid();
        var existing = await _deviceService.GetDeviceByIdAsync(id, ct);
        if (existing == null) return NotFound(new { message = "Device not found." });
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, existing.BranchId, null, ct);

        try
        {
            var result = await _deviceService.AuthorizeReenrollmentAsync(id, adminId, ct);
            return result == null ? NotFound(new { message = "Device not found." }) : Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { message = ex.Message });
        }
    }
}

[ApiController]
[Route("api/devices/status")]
public class DeviceStatusController : ControllerBase
{
    private readonly IDeviceService _deviceService;

    public DeviceStatusController(IDeviceService deviceService)
    {
        _deviceService = deviceService;
    }

    [HttpGet("poll")]
    public async Task<IActionResult> PollStatus([FromQuery] Guid deviceId, [FromQuery] string deviceCode)
    {
        if (deviceId == Guid.Empty || string.IsNullOrWhiteSpace(deviceCode))
            return BadRequest(new { message = "DeviceId and DeviceCode are required." });

        var status = await _deviceService.GetApprovalStatusAsync(deviceId, deviceCode);
        return Ok(status);
    }
}

/// <summary>Gamer PC timer and warning settings: staff read them, administrators change them, stations fetch them.</summary>
[ApiController]
public sealed class TimerSettingsController(TimerSettingsService timerSettings) : ControllerBase
{
    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("api/settings/timer")]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await timerSettings.GetAsync(ct));

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPut("api/settings/timer")]
    public async Task<IActionResult> Put([FromBody] TimerSettingsDto request, CancellationToken ct)
    {
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub"), out var actor);
        var (saved, error) = await timerSettings.SaveAsync(request, actor, ct);
        return error is null ? Ok(saved) : BadRequest(new { message = error });
    }

    [Authorize(Roles = "Device")]
    [HttpGet("api/device/settings/timer")]
    public async Task<IActionResult> ForDevice(CancellationToken ct) => Ok(await timerSettings.GetAsync(ct));
}

/// <summary>Returns only the approved game launch records assigned to the authenticated station.</summary>
[ApiController]
[Route("api/device/games")]
public sealed class DeviceGameCatalogController(GamingCafeDbContext db) : ControllerBase
{
    [Authorize(Roles = "Device")]
    [HttpGet("catalog")]
    public async Task<IActionResult> GetCatalog(CancellationToken ct)
    {
        var claim = User.FindFirstValue("device_id") ?? User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim, out var deviceId) || deviceId == Guid.Empty) return Forbid();

        var assigned = await db.GameDevices.AsNoTracking()
            .Where(x => x.DeviceId == deviceId && x.Game!.IsAvailable && x.ExecutablePath != null)
            .Select(x => new
            {
                x.GameId,
                x.Game!.Title,
                x.Game.Category,
                x.Game.Publisher,
                x.Game.ArtworkDataUri,
                x.ExecutablePath,
                x.WorkingDirectory,
                x.LaunchArgumentsJson
            })
            .ToListAsync(ct);

        var result = new List<ApprovedGameLaunchDto>();
        foreach (var game in assigned)
        {
            try
            {
                var arguments = string.IsNullOrWhiteSpace(game.LaunchArgumentsJson)
                    ? [] : JsonSerializer.Deserialize<List<string>>(game.LaunchArgumentsJson) ?? [];
                result.Add(new ApprovedGameLaunchDto
                {
                    GameId = game.GameId,
                    Title = game.Title,
                    Category = game.Category,
                    Publisher = game.Publisher,
                    ArtworkDataUri = game.ArtworkDataUri,
                    ExecutablePath = game.ExecutablePath!,
                    WorkingDirectory = game.WorkingDirectory,
                    LaunchArguments = arguments
                });
            }
            catch (JsonException)
            {
                // A malformed legacy configuration must never become a launchable record.
            }
        }
        return Ok(result);
    }
}

[ApiController]
[Route("api/devices/credentials")]
public class DeviceCredentialsController : ControllerBase
{
    private readonly GamingCafeDbContext _db;
    private readonly IBranchAccessService? _branchAccess;
    public DeviceCredentialsController(GamingCafeDbContext db, IBranchAccessService? branchAccess = null)
    {
        _db = db;
        _branchAccess = branchAccess;
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("{deviceId:guid}")]
    public async Task<IActionResult> GetCredentials(Guid deviceId)
    {
        if (_branchAccess != null)
        {
            var deviceBranch = await _db.Devices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => (Guid?)d.BranchId).FirstOrDefaultAsync();
            if (!deviceBranch.HasValue) return NotFound();
            await _branchAccess.EnsureEntityBranchAsync(User, deviceBranch.Value);
        }
        var creds = await _db.DeviceCredentials
            .Where(c => c.DeviceId == deviceId)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new
            {
                c.Id,
                c.DeviceId,
                c.CertificateThumbprint,
                c.CertificateSerialNumber,
                c.CertificateSubject,
                c.CredentialStatus,
                c.IssuedAt,
                c.ExpiresAt,
                c.RevokedAt,
                c.CreatedAt
            })
            .ToListAsync();

        return Ok(creds);
    }
}

[ApiController]
[Route("api/devices/commands")]
public class DeviceCommandsController : ControllerBase
{
    private readonly IDeviceCommandService _commandService;
    private readonly IDeviceRepository _deviceRepository;
    private readonly ILogRepository? _logRepository;
    private readonly IBranchAccessService? _branchAccess;

    public DeviceCommandsController(IDeviceCommandService commandService, IDeviceRepository deviceRepository, ILogRepository? logRepository = null, IBranchAccessService? branchAccess = null)
    {
        _commandService = commandService;
        _deviceRepository = deviceRepository;
        _logRepository = logRepository;
        _branchAccess = branchAccess;
    }

    public record DispatchCommandRequest(Guid DeviceId, string CommandType, string? Reason, int ExpirySeconds = 300, string? PayloadJson = null);

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("dispatch")]
    public async Task<IActionResult> DispatchCommand([FromBody] DispatchCommandRequest req)
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(adminIdStr, out var adminId) || adminId == Guid.Empty)
            return Forbid();

        var existingDevice = await _deviceRepository.GetByIdAsync(req.DeviceId);
        if (existingDevice == null)
            return NotFound(new { message = "Device not found." });
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, existingDevice.BranchId, null, HttpContext?.RequestAborted ?? default);

        try
        {
            var cmd = await _commandService.DispatchCommandAsync(req.DeviceId, adminId, req.CommandType, req.Reason, req.ExpirySeconds, payloadJson: req.PayloadJson);
            return Ok(new
            {
                commandId = cmd!.Id,
                cmd.DeviceId,
                cmd.CommandType,
                cmd.CommandStatus,
                cmd.RequestedAt,
                cmd.ExpiresAt,
                cmd.ErrorMessage
            });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (InvalidOperationException ex) when (
            ex.Message.Contains("session", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("already pending", StringComparison.OrdinalIgnoreCase) ||
            ex.Message.Contains("already in maintenance", StringComparison.OrdinalIgnoreCase))
        {
            return Conflict(new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("{deviceId:guid}")]
    public async Task<IActionResult> GetCommands(Guid deviceId, [FromQuery] int limit = 50)
    {
        var device = await _deviceRepository.GetByIdAsync(deviceId);
        if (device == null)
            return NotFound(new { message = "Device not found." });
        if (_branchAccess != null)
            await _branchAccess.EnsureEntityBranchAsync(User, device.BranchId, null, HttpContext?.RequestAborted ?? default);

        var commands = await _commandService.GetCommandsForDeviceAsync(deviceId, limit);
        return Ok(commands.Select(c => new
        {
            c.Id,
            c.DeviceId,
            c.CommandType,
            c.CommandStatus,
            c.Reason,
            c.RequestedAt,
            c.ExpiresAt,
            c.DispatchedAt,
            AcknowledgedAt = c.CommandLogs.Where(log => log.EventType == "ACKNOWLEDGED" && log.Details == DeviceCommandLog.AgentReceipt)
                .Select(log => (DateTime?)log.EventTime).Min(),
            c.CompletedAt,
            c.ErrorMessage,
            c.ResultPayload,
            c.CompletionSessionId,
            c.CompletionDeviceRevision,
            c.CompletionDispatchAttempts,
            c.CompletionNextAttemptUtc,
            RequestedByUsername = c.RequestedByUser?.Username
        }));
    }

    [Authorize(Roles = "Device")]
    [HttpPost("ack")]
    public async Task<IActionResult> Acknowledge([FromBody] CommandAckDto ack)
    {
        if (DeviceEnrollment.IsDevice(User) &&
            (!Guid.TryParse(User.FindFirstValue("device_id"), out var deviceId) || deviceId != ack.DeviceId))
        {
            if (_logRepository != null && Guid.TryParse(User.FindFirstValue("device_id"), out var authenticatedDevice))
                await _logRepository.AddSecurityEventAsync(new SecurityEvent { DeviceId = authenticatedDevice,
                    EventType = "COMMAND_ACK_IDENTITY_MISMATCH", Outcome = "DENIED", Details = $"Command {ack.CommandId} acknowledgement identity mismatch." });
            return Forbid();
        }

        var device = await _deviceRepository.GetByIdAsync(ack.DeviceId);
        var thumbprint = User.FindFirstValue("thumbprint");
        if (device?.RegistrationStatus != RegistrationStatuses.Approved || string.IsNullOrEmpty(thumbprint) ||
            !device.Credentials.Any(c => c.CertificateThumbprint == thumbprint && c.CredentialStatus == CredentialStatuses.Active &&
                (!c.ExpiresAt.HasValue || c.ExpiresAt.Value > DateTime.UtcNow)))
            return Forbid();

        var success = await _commandService.AcknowledgeCommandAsync(ack);
        if (!success)
        {
            if (_logRepository != null)
                await _logRepository.AddSecurityEventAsync(new SecurityEvent { DeviceId = ack.DeviceId,
                    EventType = "COMMAND_ACK_REJECTED", Outcome = "DENIED", Details = $"Command {ack.CommandId} acknowledgement rejected." });
            return NotFound();
        }
        return Ok(new { message = "Command acknowledged." });
    }
}

[ApiController]
[Route("api/devices/logs")]
public class DeviceLogsController : ControllerBase
{
    private readonly ILogRepository _logRepo;
    private readonly GamingCafeDbContext? _db;
    private readonly IBranchAccessService? _branchAccess;
    public DeviceLogsController(ILogRepository logRepo, GamingCafeDbContext? db = null, IBranchAccessService? branchAccess = null)
    {
        _logRepo = logRepo;
        _db = db;
        _branchAccess = branchAccess;
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("agent/{deviceId:guid}")]
    public async Task<IActionResult> GetAgentLogs(Guid deviceId, [FromQuery] int limit = 100)
    {
        if (_db != null && _branchAccess != null)
        {
            var deviceBranch = await _db.Devices.AsNoTracking().Where(d => d.Id == deviceId).Select(d => (Guid?)d.BranchId).FirstOrDefaultAsync();
            if (deviceBranch.HasValue)
                await _branchAccess.EnsureEntityBranchAsync(User, deviceBranch.Value);
        }
        var logs = await _logRepo.GetAgentLogsByDeviceIdAsync(deviceId, limit);
        return Ok(logs.Select(l => new
        {
            l.Id,
            l.EventId,
            l.DeviceId,
            l.LogLevel,
            l.EventType,
            l.Message,
            l.ExceptionDetails,
            l.CorrelationId,
            l.OccurredAt,
            l.ReceivedAt
        }));
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("audit")]
    public async Task<IActionResult> GetAuditLogs(
        [FromQuery] int limit = 100,
        [FromQuery] int offset = 0,
        [FromQuery] string? action = null,
        [FromQuery] string? targetType = null,
        [FromQuery] string? search = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        CancellationToken ct = default)
    {
        if (offset < 0 || limit < 1 || limit > 200)
            return BadRequest(new { message = "Invalid pagination bounds (offset >= 0, 1 <= limit <= 200)." });

        // Audit records do not yet carry a reliably resolvable target branch.
        // A scoped administrator must not receive the global cross-branch feed.
        if (_branchAccess == null) return Forbid();
        var scope = await _branchAccess.ResolveScopeAsync(User, null, ct);
        if (!scope.IsSuperAdmin || scope.FilterBranchId.HasValue) return Forbid();
        var logs = await _logRepo.QueryAuditLogsAsync(offset, limit, action, targetType, search, fromUtc, toUtc, ct);
        return Ok(logs.Select(l => new
        {
            l.Id,
            l.UserId,
            Username = l.User?.Username,
            l.Action,
            l.TargetType,
            l.TargetId,
            l.Details,
            l.OccurredAt
        }));
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("security")]
    public async Task<IActionResult> GetSecurityEvents([FromQuery] int limit = 100)
    {
        var scope = _branchAccess != null ? await _branchAccess.ResolveScopeAsync(User) : null;
        var events = await _logRepo.GetSecurityEventsAsync(limit, branchId: scope?.FilterBranchId);
        return Ok(events.Select(e => new
        {
            e.Id,
            e.DeviceId,
            DeviceCode = e.Device?.DeviceCode,
            e.EventType,
            e.Outcome,
            e.Details,
            e.OccurredAt
        }));
    }
}

/// <summary>Settings are stored in a jsonb column, so every value must be valid JSON (a text value needs its own quotes).</summary>
public static class SettingValueValidator
{
    public static string? Validate(string key, string? jsonValue)
    {
        if (string.IsNullOrWhiteSpace(jsonValue))
            return $"A value for {key} is required.";
        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(jsonValue);
            return null;
        }
        catch (System.Text.Json.JsonException)
        {
            return $"The value for {key} must be valid JSON. Text values must be in double quotes, for example \"Main Hall\".";
        }
    }
}

[ApiController]
[Route("api/settings")]
public class SystemSettingsController : ControllerBase
{
    private readonly ISystemSettingsRepository _settingsRepo;
    private readonly ITaxConfigurationProvider _taxConfig;
    public SystemSettingsController(ISystemSettingsRepository settingsRepo, ITaxConfigurationProvider taxConfig)
    {
        _settingsRepo = settingsRepo;
        _taxConfig = taxConfig;
    }

    /// <summary>Reports whether the persisted billing configuration allows prices to be calculated, and what is missing.</summary>
    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("billing/validation")]
    public async Task<IActionResult> ValidateBilling() => Ok(await _taxConfig.GetStatusAsync());

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet]
    public async Task<IActionResult> GetAll()
    {
        var settings = await _settingsRepo.GetAllSettingsAsync();
        return Ok(settings);
    }

    [Authorize(Roles = "SUPER_ADMIN")]
    [HttpPut("{key}")]
    public async Task<IActionResult> SetSetting(string key, [FromBody] string jsonValue)
    {
        var jsonError = SettingValueValidator.Validate(key, jsonValue);
        if (jsonError != null) return BadRequest(new { message = jsonError, settingKey = key });
        if (BillingSettingKeys.IsBillingKey(key))
        {
            var status = await _taxConfig.GetStatusAsync();
            var error = BillingSettingsValidator.ValidateForWrite(key, jsonValue, status.ZeroTaxApproved);
            if (error == null && key == BillingSettingKeys.ZeroTaxApproved && status.TaxPercent == 0
                && BillingSettingsValidator.ValidateBoolean(key, jsonValue, out var approved) == null && !approved)
                error = $"The current tax rate is 0. Set a non-zero {BillingSettingKeys.TaxPercent} before withdrawing zero-rate approval.";
            if (error != null) return BadRequest(new { message = error, code = PricingConfigurationException.ErrorCode, settingKey = key });
        }
        if (key == DeviceConnectivity.SettingKey)
        {
            if (!int.TryParse(jsonValue.Trim('"', ' '), out var timeout) || timeout is < 10 or > 3600)
                return BadRequest(new { message = "Heartbeat timeout must be an integer between 10 and 3600 seconds." });
        }
        if (key == "heartbeat_interval_seconds")
        {
            if (!int.TryParse(jsonValue.Trim('"', ' '), out var interval) || interval is < 1 or > 60)
                return BadRequest(new { message = "Heartbeat interval must be an integer between 1 and 60 seconds." });
        }
        if (key == "max_pending_devices")
        {
            if (!int.TryParse(jsonValue.Trim('"', ' '), out var maxPending) || maxPending is < 1 or > 1000)
                return BadRequest(new { message = "max_pending_devices must be an integer between 1 and 1000." });
        }
        if (key == "token_expiry_minutes")
        {
            if (!int.TryParse(jsonValue.Trim('"', ' '), out var expiry) || expiry is < 5 or > 1440)
                return BadRequest(new { message = "token_expiry_minutes must be an integer between 5 and 1440 minutes." });
        }
        if (key == TimerSettingsRules.SettingKey)
        {
            TimerSettingsDto? timer = null;
            try { timer = JsonSerializer.Deserialize<TimerSettingsDto>(jsonValue, new JsonSerializerOptions(JsonSerializerDefaults.Web)); } catch (JsonException) { }
            var timerError = TimerSettingsRules.Validate(timer);
            if (timerError != null) return BadRequest(new { message = timerError, settingKey = key });
        }
        if (key == "cafe_name")
        {
            var trimmedName = jsonValue.Trim('"', ' ');
            if (string.IsNullOrWhiteSpace(trimmedName) || trimmedName.Length > 120)
                return BadRequest(new { message = "cafe_name must be a non-empty JSON string (at most 120 characters)." });
        }
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(adminIdStr, out var adminId);

        await _settingsRepo.SetSettingValueAsync(key, jsonValue, adminId);
        var logRepo = HttpContext?.RequestServices?.GetService<ILogRepository>();
        if (logRepo != null)
        {
            await logRepo.AddAuditLogAsync(new AuditLog
            {
                UserId = adminId == Guid.Empty ? null : adminId,
                Action = "SYSTEM_SETTING_UPDATED",
                TargetType = "SystemSetting",
                TargetId = null,
                Details = System.Text.Json.JsonSerializer.Serialize(new { key, value = jsonValue }),
                OccurredAt = DateTime.UtcNow
            });
        }
        return Ok(new { key, value = jsonValue });
    }
}

[ApiController]
[Route("api/dashboard")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
public class DashboardController : ControllerBase
{
    private readonly IDashboardService _dashboardService;
    private readonly GamingCafeDbContext _db;
    private readonly IBranchAccessService? _branchAccess;

    public DashboardController(IDashboardService dashboardService, GamingCafeDbContext db, IBranchAccessService? branchAccess = null)
    {
        _dashboardService = dashboardService;
        _db = db;
        _branchAccess = branchAccess;
    }

    [HttpGet]
    public async Task<IActionResult> GetSummary(CancellationToken ct = default)
    {
        var scope = _branchAccess != null ? await _branchAccess.ResolveScopeAsync(User, null, ct) : null;
        var summary = await _dashboardService.GetDashboardSummaryAsync(ct, scope?.FilterBranchId);
        return Ok(summary);
    }

    [HttpGet("session-payments")]
    public async Task<IActionResult> GetSessionPayments(System.Threading.CancellationToken cancellationToken)
    {
        var scope = _branchAccess != null ? await _branchAccess.ResolveScopeAsync(User, null, cancellationToken) : null;
        var cutoff = DateTime.UtcNow.Date.AddDays(-30);
        var query = _db.SessionPayments.AsNoTracking()
            .Where(payment => payment.PaidAt >= cutoff &&
                payment.Currency == "INR" &&
                (payment.PaymentStatus == PaymentStatuses.Paid ||
                 payment.PaymentStatus == PaymentStatuses.Refunded));
        if (scope?.FilterBranchId is { } branchId)
            query = query.Where(payment => payment.Session != null && payment.Session.BranchId == branchId);
        var payments = await query
            .Select(payment => new { Time = payment.PaidAt, payment.Amount })
            .OrderBy(payment => payment.Time)
            .ToListAsync(cancellationToken);
        return Ok(payments);
    }
}

[ApiController]
[Route("api/health")]
public class HealthController : ControllerBase
{
    private readonly GamingCafeDbContext _db;
    private readonly GamingCafe.Api.Hubs.DeviceConnectionTracker _connections;
    private readonly DatabaseSchemaCompatibility _schema;
    public HealthController(GamingCafeDbContext db, GamingCafe.Api.Hubs.DeviceConnectionTracker connections, DatabaseSchemaCompatibility schema)
    { _db = db; _connections = connections; _schema = schema; }

    [HttpGet]
    public async Task<IActionResult> GetHealth()
    {
        bool dbOk = false;
        try
        {
            dbOk = await _db.Database.CanConnectAsync();
        }
        catch
        {
            dbOk = false;
        }

        var schemaOk = dbOk && (await _schema.CheckAsync()).Compatible;
        return Ok(new ServerHealthResponseDto
        {
            Status = schemaOk ? "Healthy" : "Degraded",
            ServerTimeUtc = DateTime.UtcNow.ToString("o"),
            Version = "1.0.0",
            DatabaseConnected = dbOk,
            ActiveConnections = _connections.Count
        });
    }

    [HttpGet("ready")]
    public async Task<IActionResult> GetReadiness()
    {
        try
        {
            var result = await _schema.CheckAsync();
            return result.Compatible ? Ok(new { status = "Ready" }) : StatusCode(503, new { status = "NotReady", reason = result.Message });
        }
        catch { /* The readiness response must not expose connection details. */ }
        return StatusCode(503, new { status = "NotReady" });
    }
}

[ApiController]
[Route("api/devices/commands")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public class BulkDeviceCommandsController(IDeviceCommandService commandService, IDeviceRepository? deviceRepo = null, IBranchAccessService? branchAccess = null) : ControllerBase
{
    public record BulkDispatchRequest(Guid[] DeviceIds, string CommandType, string? Reason, int ExpirySeconds = 300, string? PayloadJson = null);
    public record BulkDispatchResult(Guid DeviceId, Guid? CommandId, string? CommandStatus, string? Message)
    {
        public DateTime? ExpiresAt { get; init; }
    }

    [HttpPost("dispatch-bulk")]
    public async Task<IActionResult> DispatchBulk([FromBody] BulkDispatchRequest request)
    {
        if (request.DeviceIds is not { Length: >= 1 and <= 50 } || request.DeviceIds.Contains(Guid.Empty))
            return BadRequest(new { message = "Provide between 1 and 50 valid device IDs." });

        var normalizedCommand = CommandTypes.Normalize(request.CommandType);
        if (string.IsNullOrWhiteSpace(normalizedCommand) ||
            !CommandTypes.AllowedCommands.Contains(normalizedCommand) ||
            request.ExpirySeconds is < 1 or > 3600)
            return BadRequest(new { message = "Provide an allowed command and an expiry between 1 and 3600 seconds." });

        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(adminIdStr, out var adminId))
            return Forbid();

        var uniqueIds = request.DeviceIds.Distinct().ToArray();
        if (branchAccess != null && deviceRepo != null)
        {
            foreach (var did in uniqueIds)
            {
                var d = await deviceRepo.GetByIdAsync(did);
                if (d != null)
                    await branchAccess.EnsureEntityBranchAsync(User, d.BranchId, null, HttpContext?.RequestAborted ?? default);
            }
        }

        var results = new List<BulkDispatchResult>();
        foreach (var deviceId in uniqueIds)
        {
            try
            {
                var command = await commandService.DispatchCommandAsync(
                    deviceId, adminId, normalizedCommand, request.Reason, request.ExpirySeconds, payloadJson: request.PayloadJson);
                results.Add(command is null
                    ? new(deviceId, null, null, "Dispatch could not be confirmed.")
                    : new(deviceId, command.Id, command.CommandStatus, command.ErrorMessage) { ExpiresAt = command.ExpiresAt });
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                results.Add(new(deviceId, null, null, ex.Message));
            }
        }

        return Ok(results);
    }
}
