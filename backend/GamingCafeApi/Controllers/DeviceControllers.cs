using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using GamingCafe.Api.Data;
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

    public DevicesController(IDeviceService deviceService)
    {
        _deviceService = deviceService;
    }

    [EnableRateLimiting("AuthPolicy")]
    [HttpPost("register")]
    public async Task<IActionResult> RegisterDevice([FromBody] DeviceRegistrationRequestDto req)
    {
        if (string.IsNullOrWhiteSpace(req.DeviceCode) || string.IsNullOrWhiteSpace(req.DisplayName))
            return BadRequest(new { message = "DeviceCode and DisplayName are required." });

        if (string.IsNullOrWhiteSpace(req.CertificateThumbprint))
            return BadRequest(new { message = "Valid CertificateThumbprint is required for secure enrollment." });

        try
        {
            return Ok(await _deviceService.RegisterDeviceAsync(req));
        }
        catch (InvalidOperationException)
        {
            return Conflict(new { message = "The device code cannot be reused for this enrollment." });
        }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? status)
    {
        var devices = await _deviceService.GetAllDevicesAsync(status);
        var dtos = devices.Select(d => new
        {
            d.Id,
            d.DeviceCode,
            d.DisplayName,
            d.Hostname,
            d.HardwareFingerprintHash,
            d.AgentVersion,
            d.RegistrationStatus,
            d.ApprovedBy,
            ApprovedByUsername = d.ApprovedByUser?.Username,
            d.ApprovedAt,
            d.CreatedAt,
            d.UpdatedAt,
            IsOnline = d.RegistrationStatus == RegistrationStatuses.Approved &&
                       d.Status != null &&
                       d.Status.LastSeenAt != null &&
                       (DateTime.UtcNow - d.Status.LastSeenAt.Value).TotalSeconds <= 15,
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
        });

        return Ok(dtos);
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var device = await _deviceService.GetDeviceByIdAsync(id);
        if (device == null) return NotFound();

        return Ok(new
        {
            device.Id,
            device.DeviceCode,
            device.DisplayName,
            device.Hostname,
            device.HardwareFingerprintHash,
            device.AgentVersion,
            device.RegistrationStatus,
            device.ApprovedBy,
            ApprovedByUsername = device.ApprovedByUser?.Username,
            device.ApprovedAt,
            device.CreatedAt,
            device.UpdatedAt,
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

        var success = await _deviceService.UpdateDisplayNameAsync(id, displayName);
        if (!success) return NotFound();

        return Ok(new { id, displayName });
    }
}

[ApiController]
[Route("api/devices/approvals")]
public class DeviceApprovalController : ControllerBase
{
    private readonly IDeviceService _deviceService;

    public DeviceApprovalController(IDeviceService deviceService)
    {
        _deviceService = deviceService;
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("pending")]
    public async Task<IActionResult> GetPending()
    {
        var pending = await _deviceService.GetAllDevicesAsync(RegistrationStatuses.Pending);
        return Ok(pending.Select(d => new
        {
            d.Id,
            d.DeviceCode,
            d.DisplayName,
            d.Hostname,
            d.HardwareFingerprintHash,
            d.AgentVersion,
            d.CreatedAt,
            Thumbprint = d.Credentials.FirstOrDefault()?.CertificateThumbprint,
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
    public async Task<IActionResult> Approve(Guid id)
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(adminIdStr, out var adminId);

        var success = await _deviceService.ApproveDeviceAsync(id, adminId);
        if (!success) return NotFound(new { message = "Device not found." });

        return Ok(new { message = "Device approved and credential activated.", deviceId = id });
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id)
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(adminIdStr, out var adminId);

        var success = await _deviceService.RejectDeviceAsync(id, adminId);
        if (!success) return NotFound(new { message = "Device not found." });

        return Ok(new { message = "Device rejected.", deviceId = id });
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("{id:guid}/revoke")]
    public async Task<IActionResult> Revoke(Guid id)
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(adminIdStr, out var adminId);

        var success = await _deviceService.RevokeDeviceAsync(id, adminId);
        if (!success) return NotFound(new { message = "Device not found." });

        return Ok(new { message = "Device credentials revoked.", deviceId = id });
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

[ApiController]
[Route("api/devices/credentials")]
public class DeviceCredentialsController : ControllerBase
{
    private readonly GamingCafeDbContext _db;
    public DeviceCredentialsController(GamingCafeDbContext db) => _db = db;

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpGet("{deviceId:guid}")]
    public async Task<IActionResult> GetCredentials(Guid deviceId)
    {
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

    public DeviceCommandsController(IDeviceCommandService commandService)
    {
        _commandService = commandService;
    }

    public record DispatchCommandRequest(Guid DeviceId, string CommandType, string? Reason, int ExpirySeconds = 300);

    [Authorize(Roles = "SUPER_ADMIN,ADMIN")]
    [HttpPost("dispatch")]
    public async Task<IActionResult> DispatchCommand([FromBody] DispatchCommandRequest req)
    {
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(adminIdStr, out var adminId);

        try
        {
            var cmd = await _commandService.DispatchCommandAsync(req.DeviceId, adminId, req.CommandType, req.Reason, req.ExpirySeconds);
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
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("{deviceId:guid}")]
    public async Task<IActionResult> GetCommands(Guid deviceId, [FromQuery] int limit = 50)
    {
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
            c.CompletedAt,
            c.ErrorMessage,
            RequestedByUsername = c.RequestedByUser?.Username
        }));
    }

    [Authorize(Roles = "Device,SUPER_ADMIN,ADMIN")]
    [HttpPost("ack")]
    public async Task<IActionResult> Acknowledge([FromBody] CommandAckDto ack)
    {
        if (DeviceEnrollment.IsDevice(User) &&
            (!Guid.TryParse(User.FindFirstValue("device_id"), out var deviceId) || deviceId != ack.DeviceId))
            return Forbid();

        var success = await _commandService.AcknowledgeCommandAsync(ack);
        if (!success) return NotFound();
        return Ok(new { message = "Command acknowledged." });
    }
}

[ApiController]
[Route("api/devices/logs")]
public class DeviceLogsController : ControllerBase
{
    private readonly ILogRepository _logRepo;
    public DeviceLogsController(ILogRepository logRepo) => _logRepo = logRepo;

    [Authorize(Roles = "SUPER_ADMIN,ADMIN,STAFF")]
    [HttpGet("agent/{deviceId:guid}")]
    public async Task<IActionResult> GetAgentLogs(Guid deviceId, [FromQuery] int limit = 100)
    {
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
    public async Task<IActionResult> GetAuditLogs([FromQuery] int limit = 100)
    {
        var logs = await _logRepo.GetAuditLogsAsync(limit);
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
        var events = await _logRepo.GetSecurityEventsAsync(limit);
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

[ApiController]
[Route("api/settings")]
public class SystemSettingsController : ControllerBase
{
    private readonly ISystemSettingsRepository _settingsRepo;
    public SystemSettingsController(ISystemSettingsRepository settingsRepo) => _settingsRepo = settingsRepo;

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
        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        Guid.TryParse(adminIdStr, out var adminId);

        await _settingsRepo.SetSettingValueAsync(key, jsonValue, adminId);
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

    public DashboardController(IDashboardService dashboardService, GamingCafeDbContext db)
    {
        _dashboardService = dashboardService;
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> GetSummary()
    {
        var summary = await _dashboardService.GetDashboardSummaryAsync();
        return Ok(summary);
    }

    [HttpGet("session-payments")]
    public async Task<IActionResult> GetSessionPayments(System.Threading.CancellationToken cancellationToken)
    {
        var cutoff = DateTime.UtcNow.Date.AddDays(-30);
        var payments = await _db.SessionPayments.AsNoTracking()
            .Where(payment => payment.PaidAt >= cutoff &&
                payment.Currency == "INR" &&
                (payment.PaymentStatus == PaymentStatuses.Paid ||
                 payment.PaymentStatus == PaymentStatuses.Refunded))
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
    public HealthController(GamingCafeDbContext db) => _db = db;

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

        return Ok(new ServerHealthResponseDto
        {
            Status = dbOk ? "Healthy" : "Degraded",
            ServerTimeUtc = DateTime.UtcNow.ToString("o"),
            Version = "1.0.0",
            DatabaseConnected = dbOk,
            ActiveConnections = 1
        });
    }
}

[ApiController]
[Route("api/devices/commands")]
[Authorize(Roles = "SUPER_ADMIN,ADMIN")]
public class BulkDeviceCommandsController(IDeviceCommandService commandService) : ControllerBase
{
    public record BulkDispatchRequest(Guid[] DeviceIds, string CommandType, string? Reason, int ExpirySeconds = 300);
    public record BulkDispatchResult(Guid DeviceId, Guid? CommandId, string? CommandStatus, string? Message);

    [HttpPost("dispatch-bulk")]
    public async Task<IActionResult> DispatchBulk([FromBody] BulkDispatchRequest request)
    {
        if (request.DeviceIds is not { Length: >= 1 and <= 50 } || request.DeviceIds.Contains(Guid.Empty))
            return BadRequest(new { message = "Provide between 1 and 50 valid device IDs." });

        if (string.IsNullOrWhiteSpace(request.CommandType) ||
            !CommandTypes.AllowedCommands.Contains(request.CommandType.ToUpper()) ||
            request.ExpirySeconds is < 1 or > 3600)
            return BadRequest(new { message = "Provide an allowed command and an expiry between 1 and 3600 seconds." });

        var adminIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(adminIdStr, out var adminId))
            return Forbid();

        var results = new List<BulkDispatchResult>();
        foreach (var deviceId in request.DeviceIds.Distinct())
        {
            try
            {
                var command = await commandService.DispatchCommandAsync(
                    deviceId, adminId, request.CommandType, request.Reason, request.ExpirySeconds);
                results.Add(command is null
                    ? new(deviceId, null, null, "Dispatch could not be confirmed.")
                    : new(deviceId, command.Id, command.CommandStatus, command.ErrorMessage));
            }
            catch (InvalidOperationException ex)
            {
                results.Add(new(deviceId, null, null, ex.Message));
            }
        }

        return Ok(results);
    }
}
