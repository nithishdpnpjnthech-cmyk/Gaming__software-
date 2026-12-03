using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using GamingCafe.Api.Interfaces;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.Contracts;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using GamingCafe.Api.Data;

namespace GamingCafe.Api.Hubs;

[Authorize]
public class AgentHub : Hub, IAgentHubServer
{
    private sealed class HeartbeatState
    {
        public readonly System.Threading.SemaphoreSlim Gate = new(1, 1);
        public long LastSequence;
    }
    private const string HeartbeatStateKey = "heartbeat-sequence";
    private static readonly ConcurrentDictionary<string, byte> AdminConnections = new();
    private readonly IDeviceRepository _deviceRepo;
    private readonly ICommandRepository _commandRepo;
    private readonly ILogRepository _logRepo;
    private readonly IDeviceCommandService _commandService;
    private readonly ILogger<AgentHub> _logger;
    private readonly DeviceConnectionTracker _connections;

    public AgentHub(
        IDeviceRepository deviceRepo,
        ICommandRepository commandRepo,
        ILogRepository logRepo,
        IDeviceCommandService commandService,
        ILogger<AgentHub> logger,
        DeviceConnectionTracker? connections = null)
    {
        _deviceRepo = deviceRepo;
        _commandRepo = commandRepo;
        _logRepo = logRepo;
        _commandService = commandService;
        _logger = logger;
        _connections = connections ?? new DeviceConnectionTracker();
    }

    public override async Task OnConnectedAsync()
    {
        Context.Items[HeartbeatStateKey] = new HeartbeatState();
        var user = Context.User;
        var tokenType = user?.FindFirstValue("token_type");

        if (tokenType == "device" || user?.IsInRole("Device") == true)
        {
            var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(deviceIdClaim, out var deviceId))
            {
                _logger.LogWarning("Device connected without valid device_id claim. Aborting connection.");
                Context.Abort();
                return;
            }

            var device = await GetAuthorizedDeviceAsync(deviceId);
            if (device == null)
            {
                _logger.LogWarning("Unapproved device {DeviceId} attempted SignalR connection. Aborting.", deviceId);
                Context.Abort();
                return;
            }

            var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();
            _connections.Add(Context.ConnectionId, deviceId);

            // Add to device-specific group
            await Groups.AddToGroupAsync(Context.ConnectionId, $"device_{deviceId}");
            await Groups.AddToGroupAsync(Context.ConnectionId, "AllDevices");

            // Update device status
            await _deviceRepo.UpdateDeviceStatusAsync(new DeviceStatus
            {
                DeviceId = deviceId,
                LastSeenAt = DateTime.UtcNow,
                LastIpAddress = remoteIp,
                ReportedPowerState = "ON",
                LastStatusChangeAt = DateTime.UtcNow
            });

            // Log connection
            await _deviceRepo.AddConnectionLogAsync(new DeviceConnectionLog
            {
                DeviceId = deviceId,
                EventType = "CONNECTED",
                EventTime = DateTime.UtcNow,
                Details = $"SignalR Connected from {remoteIp}"
            });

            await _logRepo.AddSecurityEventAsync(new SecurityEvent
            {
                DeviceId = deviceId,
                EventType = "SIGNALR_CONNECTED",
                Outcome = "SUCCESS",
                Details = $"Device {device.DeviceCode} connected via SignalR"
            });

            _logger.LogInformation("Device {DeviceCode} ({DeviceId}) connected to AgentHub.", device.DeviceCode, deviceId);

            // Notify Admin Dashboard
            await Clients.Group("AdminDashboard").SendAsync("DeviceConnected", new
            {
                deviceId,
                deviceCode = device.DeviceCode,
                ipAddress = remoteIp,
                timestamp = DateTime.UtcNow
            });

            // Recover pending non-expired commands on reconnect
            var pendingCommands = await _commandRepo.GetPendingCommandsForDeviceAsync(deviceId);
            foreach (var cmd in pendingCommands)
            {
                await Clients.Caller.SendAsync("ReceiveCommand", new DeviceCommandDto
                {
                    CommandId = cmd.Id,
                    DeviceId = cmd.DeviceId,
                    CommandType = cmd.CommandType,
                    Reason = cmd.Reason,
                    ExpiresAtUtc = cmd.ExpiresAt
                });
            }
        }
        else if (user?.IsInRole("SUPER_ADMIN") == true || user?.IsInRole("ADMIN") == true ||
                 user?.IsInRole("STAFF") == true)
        {
            // Admin connection
            await Groups.AddToGroupAsync(Context.ConnectionId, "AdminDashboard");
            AdminConnections.TryAdd(Context.ConnectionId, 0);
            _logger.LogInformation("Admin user {User} joined AdminDashboard group.", Context.User?.Identity?.Name);
        }
        else
        {
            Context.Abort();
            return;
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        AdminConnections.TryRemove(Context.ConnectionId, out _);
        var registered = _connections.Remove(Context.ConnectionId, out var trackedDeviceId);
        var user = Context.User;
        var tokenType = user?.FindFirstValue("token_type");

        if (tokenType == "device" || user?.IsInRole("Device") == true)
        {
            var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (registered && Guid.TryParse(deviceIdClaim, out var deviceId) && trackedDeviceId == deviceId)
            {
                await _deviceRepo.AddConnectionLogAsync(new DeviceConnectionLog
                {
                    DeviceId = deviceId,
                    EventType = "DISCONNECTED",
                    EventTime = DateTime.UtcNow,
                    Details = exception != null ? "Connection interrupted" : "Graceful disconnect"
                });

                _logger.LogInformation("Device {DeviceId} disconnected from AgentHub.", deviceId);

                // Online/offline transitions are based on persisted heartbeat expiry,
                // not disconnects: another connection may still be active.
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    private async Task<Device?> GetAuthorizedDeviceAsync(Guid id)
    {
        var thumbprint = Context.User?.FindFirstValue("thumbprint");
        if (thumbprint is not { Length: 64 })
            return null;
        var device = await _deviceRepo.GetByIdAsync(id);
        return device?.RegistrationStatus == RegistrationStatuses.Approved &&
            device.Credentials.Any(credential => credential.CertificateThumbprint == thumbprint &&
                credential.CredentialStatus == CredentialStatuses.Active &&
                (!credential.ExpiresAt.HasValue || credential.ExpiresAt.Value > DateTime.UtcNow))
            ? device : null;
    }

    [Authorize(Roles = "Device")]
    public async Task<bool> SyncMaintenanceAudit(MaintenanceAuditEvent[] entries,
        [FromServices] GamingCafeDbContext db)
    {
        if (!Guid.TryParse(Context.User?.FindFirstValue("device_id"), out var deviceId) ||
            await GetAuthorizedDeviceAsync(deviceId) is not { } device)
            throw new HubException("Device authorization required.");
        if (entries is null || entries.Length > 12)
            throw new HubException("Invalid maintenance audit batch.");

        foreach (var entry in entries)
        {
            if (entry is null || entry.EventId == Guid.Empty || entry.LocalDeviceId == Guid.Empty ||
                entry.TimestampUtc == default || entry.DeviceCode is not { Length: > 0 and <= 128 } ||
                entry.DurationSeconds < 0 ||
                entry.EventType is not ("AUTH_SUCCESS" or "AUTH_FAILURE" or "AUTH_THROTTLED" or
                    "ADMIN_RELOCK" or "MANUAL_RELOCK" or "TIMEOUT_RELOCK" or "COMPANION_DISCONNECTED" or "INTERRUPTED"))
                throw new HubException("Invalid maintenance audit record.");
        }

        foreach (var entry in entries)
        {
            var payload = JsonSerializer.Serialize(entry with { DeviceId = deviceId, DeviceCode = device.DeviceCode });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO maintenance_audit_events (device_id, event_id, event_type, occurred_at, payload)
                VALUES ({deviceId}, {entry.EventId}, {entry.EventType}, {entry.TimestampUtc.UtcDateTime}, CAST({payload} AS jsonb))
                ON CONFLICT (device_id, event_id) DO NOTHING
                """, Context.ConnectionAborted);
        }

        return !AdminConnections.IsEmpty;
    }

    [Authorize(Roles = "Device")]
    public async Task ReportKioskState(string observedState)
    {
        var claim = Context.User?.FindFirstValue("device_id") ?? Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim, out var deviceId))
            return;

        var device = await GetAuthorizedDeviceAsync(deviceId);
        if (device is null)
            return;

        var normalized = (observedState ?? "UNKNOWN").Trim().ToUpperInvariant();
        if (normalized is not ("LOCKED" or "UNLOCKED" or "TRANSITIONING" or "ERROR" or "UNKNOWN"))
            normalized = "UNKNOWN";

        var now = DateTime.UtcNow;
        device.ObservedKioskState = normalized;
        device.KioskStateUpdatedAtUtc = now;
        await _deviceRepo.UpdateAsync(device, Context.ConnectionAborted);

        await Clients.Group("AdminDashboard").SendAsync("KioskStateUpdated", new
        {
            deviceId,
            observedKioskState = normalized,
            desiredKioskState = device.DesiredKioskState,
            timestamp = now
        }, Context.ConnectionAborted);
    }

    [Authorize(Roles = "Device")]
    public async Task ReplayOutstandingCommands()
    {
        var claim = Context.User?.FindFirstValue("device_id") ?? Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim, out var deviceId) || await GetAuthorizedDeviceAsync(deviceId) is null)
            throw new HubException("Device is not authorized.");
        var commands = await _commandRepo.GetUnresolvedCommandsForDeviceAsync(deviceId, Context.ConnectionAborted);
        foreach (var command in commands)
            await Clients.Caller.SendAsync("ReceiveCommand", new DeviceCommandDto
            {
                CommandId = command.Id, DeviceId = command.DeviceId, CommandType = command.CommandType,
                Reason = command.Reason, ExpiresAtUtc = command.ExpiresAt
            }, Context.ConnectionAborted);
    }

    [Authorize(Roles = "Device")]
    public async Task<ClientSessionNotificationDto?> GetCurrentSession()
    {
        var claim = Context.User?.FindFirstValue("device_id") ?? Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim, out var deviceId) || await GetAuthorizedDeviceAsync(deviceId) is null)
            throw new HubException("Device is not authorized.");

        var sessions = Context.GetHttpContext()?.RequestServices.GetService<IGamingSessionService>()
            ?? throw new HubException("Session service is unavailable.");
        var session = await sessions.GetActiveSessionForDeviceAsync(deviceId, Context.ConnectionAborted);
        return session == null ? null : new ClientSessionNotificationDto
        {
            SessionId = session.Id, DeviceId = session.DeviceId, CustomerName = session.CustomerName,
            SessionStatus = session.SessionStatus, AllocatedDurationMinutes = session.AllocatedDurationMinutes,
            ElapsedSeconds = session.ElapsedSeconds, RemainingSeconds = session.RemainingSeconds,
            StartTimeUtc = session.StartTimeUtc, EndTimeUtc = session.EndTimeUtc, PausedAtUtc = session.PausedAtUtc
        };
    }

    [Authorize(Roles = "Device")]
    public async Task<HeartbeatAckDto> SendHeartbeat(HeartbeatDto heartbeat)
    {
        HeartbeatAckDto Reply(bool accepted, string status) => new()
        { Accepted = accepted, Status = status, SequenceNumber = heartbeat?.SequenceNumber ?? 0, ServerTimestampUtc = DateTime.UtcNow };
        if (heartbeat == null) return Reply(false, "INVALID");
        var user = Context.User;
        var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(deviceIdClaim, out var deviceId) || deviceId != heartbeat.DeviceId)
        {
            _logger.LogWarning("Heartbeat rejected: Authenticated ID {AuthId} does not match payload {PayloadId}",
                deviceIdClaim, heartbeat.DeviceId);
            return Reply(false, "UNAUTHORIZED");
        }

        if (await GetAuthorizedDeviceAsync(deviceId) is null)
        {
            Context.Abort();
            return Reply(false, "UNAUTHORIZED");
        }

        if (heartbeat.ConnectionId != Context.ConnectionId || heartbeat.SequenceNumber <= 0 ||
            !Context.Items.TryGetValue(HeartbeatStateKey, out var value) || value is not HeartbeatState state)
            return Reply(false, "INVALID_SEQUENCE");
        await state.Gate.WaitAsync(Context.ConnectionAborted);
        try
        {
        if (heartbeat.SequenceNumber <= state.LastSequence) return Reply(false, "STALE_SEQUENCE");
        // Reserve before I/O so a failed partial write cannot be replayed as a new heartbeat.
        state.LastSequence = heartbeat.SequenceNumber;

        var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();

        // 1. Record in device_heartbeats
        await _deviceRepo.AddHeartbeatAsync(new DeviceHeartbeat
        {
            DeviceId = deviceId,
            ReceivedAt = DateTime.UtcNow,
            AgentVersion = heartbeat.AgentVersion,
            SourceIp = remoteIp
        });

        var now = DateTimeOffset.UtcNow;
        var maintenanceExpiry = heartbeat.MaintenanceExpiresAtUtc;
        if (maintenanceExpiry <= now || maintenanceExpiry > now.AddHours(4).AddMinutes(5))
            maintenanceExpiry = null;

        // 2. Update device_status
        await _deviceRepo.UpdateDeviceStatusAsync(new DeviceStatus
        {
            DeviceId = deviceId,
            LastSeenAt = DateTime.UtcNow,
            LastIpAddress = remoteIp,
            ReportedPowerState = heartbeat.PowerState,
            MaintenanceExpiresAtUtc = maintenanceExpiry,
            LastStatusChangeAt = DateTime.UtcNow
        });

        // 3. Update network interfaces if provided
        if (heartbeat.NetworkInterfaces != null && heartbeat.NetworkInterfaces.Count > 0)
        {
            var nics = heartbeat.NetworkInterfaces.Select(n => new DeviceNetworkInterface
            {
                DeviceId = deviceId,
                InterfaceName = n.InterfaceName,
                MacAddress = n.MacAddress,
                IpAddress = n.IpAddress,
                SubnetCidr = n.SubnetCidr,
                IsPrimary = n.IsPrimary,
                WolEnabled = n.WolEnabled,
                WolSupported = n.WolSupported,
                LastReportedAt = DateTime.UtcNow
            });
            await _deviceRepo.AddNetworkInterfacesAsync(nics);
        }

        // 4. Forward real-time telemetry to Admin Dashboard
        await Clients.Group("AdminDashboard").SendAsync("HeartbeatReceived", new
        {
            deviceId,
            timestamp = DateTime.UtcNow,
            heartbeat.PowerState,
            MaintenanceExpiresAtUtc = maintenanceExpiry,
            heartbeat.CpuUsagePercent,
            heartbeat.RamUsagePercent,
            heartbeat.DiskUsagePercent,
            heartbeat.GpuName,
            heartbeat.GpuUsagePercent,
            heartbeat.ActiveWindowsUser,
            ipAddress = remoteIp
        });
        return Reply(true, "ACCEPTED");
        }
        finally { state.Gate.Release(); }
    }

    [Authorize(Roles = "Device")]
    public async Task AcknowledgeCommand(CommandAckDto ack)
    {
        var user = Context.User;
        var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(deviceIdClaim, out var deviceId) || deviceId != ack.DeviceId)
        {
            _logger.LogWarning("Command ack rejected: Authenticated ID {AuthId} does not match payload {PayloadId}",
                deviceIdClaim, ack.DeviceId);
            return;
        }

        if (await GetAuthorizedDeviceAsync(deviceId) is null)
        {
            Context.Abort();
            return;
        }
        if (!await _commandService.AcknowledgeCommandAsync(ack))
        {
            _logger.LogWarning("Rejected invalid command acknowledgement for {CommandId}.", ack.CommandId);
            return;
        }

        // Notify Admin Dashboard
        await Clients.Group("AdminDashboard").SendAsync("CommandAcknowledged", ack);
    }

    [Authorize(Roles = "Device")]
    public async Task ForwardLogs(List<AgentLogDto> logs)
    {
        var user = Context.User;
        var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(deviceIdClaim, out var deviceId) || logs == null || logs.Count == 0)
            return;

        if (await GetAuthorizedDeviceAsync(deviceId) is null)
        {
            Context.Abort();
            return;
        }
        var entities = logs.Select(l => new AgentLog
        {
            EventId = l.EventId == Guid.Empty ? Guid.NewGuid() : l.EventId,
            DeviceId = deviceId,
            LogLevel = l.LogLevel,
            EventType = l.EventType,
            Message = l.Message,
            ExceptionDetails = l.ExceptionDetails,
            CorrelationId = l.CorrelationId,
            OccurredAt = l.OccurredAt,
            ReceivedAt = DateTime.UtcNow
        });

        await _logRepo.AddAgentLogsAsync(entities);
    }

    [Authorize(Roles = "Device")]
    public async Task RequestSessionExtension(ClientExtensionRequestDto request)
    {
        var user = Context.User;
        var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(deviceIdClaim, out var deviceId))
            return;

        if (await GetAuthorizedDeviceAsync(deviceId) is null)
        {
            Context.Abort();
            return;
        }

        // Resolve IGamingSessionService from IServiceProvider
        var sessionService = Context.GetHttpContext()?.RequestServices.GetService<IGamingSessionService>();
        if (sessionService != null)
        {
            var session = await sessionService.GetSessionByIdAsync(request.SessionId);
            if (session == null || session.DeviceId != deviceId)
            {
                _logger.LogWarning("Rejected cross-device extension request: Device {DeviceId} requested extension for Session {SessionId}",
                    deviceId, request.SessionId);
                return;
            }

            var extReq = await sessionService.RequestExtensionAsync(request.SessionId, request.AdditionalMinutes);

            // Broadcast to Admin Dashboard immediately!
            await Clients.Group("AdminDashboard").SendAsync("ExtensionRequestReceived", extReq);
            _logger.LogInformation("Extension request received for Session {SessionId} (+{Minutes}m)", request.SessionId, request.AdditionalMinutes);
        }
    }
}
