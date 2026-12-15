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
using GamingCafe.Api.Authentication;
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
    internal const string ActiveSessionsUpdated = "ActiveSessionsUpdated";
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
    private readonly AgentConnections _agentConnections;
    private readonly ILogger<AgentHub> _logger;
    private readonly DeviceConnectionTracker _connections;
    private readonly GamingCafeDbContext? _db;
    private readonly IGamingSessionService? _sessions;
    private readonly HumanDashboardLifetimeManager? _humanLifetime;
    private readonly IBranchAccessService? _branchAccess;
    private readonly AdminConnectionTracker? _adminConnections;

    public AgentHub(
        IDeviceRepository deviceRepo,
        ICommandRepository commandRepo,
        ILogRepository logRepo,
        IDeviceCommandService commandService,
        ILogger<AgentHub> logger,
        DeviceConnectionTracker? connections = null,
        AgentConnections? agentConnections = null,
        GamingCafeDbContext? db = null,
        IGamingSessionService? sessions = null,
        HumanDashboardLifetimeManager? humanLifetime = null,
        IBranchAccessService? branchAccess = null,
        AdminConnectionTracker? adminConnections = null)
    {
        _deviceRepo = deviceRepo;
        _commandRepo = commandRepo;
        _logRepo = logRepo;
        _commandService = commandService;
        _logger = logger;
        _connections = connections ?? new DeviceConnectionTracker();
        _agentConnections = agentConnections ?? new AgentConnections();
        _db = db;
        _sessions = sessions;
        _humanLifetime = humanLifetime;
        _branchAccess = branchAccess;
        _adminConnections = adminConnections;
    }

    public override async Task OnConnectedAsync()
    {
        try
        {
            await InitializeConnectionAsync();
        }
        catch
        {
            _agentConnections.Remove(Context.ConnectionId);
            _connections.Remove(Context.ConnectionId, out _);
            throw;
        }
    }

    private async Task InitializeConnectionAsync()
    {
        Context.Items[HeartbeatStateKey] = new HeartbeatState();
        var user = Context.User;
        if (DeviceEnrollment.IsDevice(user))
        {
            var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(deviceIdClaim, out var deviceId))
            {
                _logger.LogWarning("Device connected without valid device_id claim. Aborting connection.");
                Context.Abort();
                return;
            }

            await using var transaction = await DeviceWriteTransaction.BeginAsync(
                _db, deviceId.ToString(), Context.ConnectionAborted);
            _agentConnections.Add(deviceId, Context);
            var device = await DeviceEnrollment.IsCurrentAsync(user, _deviceRepo, Context.ConnectionAborted)
                ? await _deviceRepo.GetByIdAsync(deviceId)
                : null;
            if (device == null || !_agentConnections.Authorize(Context.ConnectionId))
            {
                _agentConnections.Remove(Context.ConnectionId);
                _logger.LogWarning("Unapproved device {DeviceId} attempted SignalR connection. Aborting.", deviceId);
                Context.Abort();
                return;
            }

            var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();
            if (_db != null)
            {
                var status = device.Status;
                if (status == null)
                {
                    status = new DeviceStatus { DeviceId = deviceId };
                    _db.DeviceStatuses.Add(status);
                }
                status.ObservationEpoch = Context.ConnectionId;
                var nowReconnect = DateTime.UtcNow;
                var pendingCompletionLocks = await _db.DeviceCommands
                    .Where(c => c.DeviceId == deviceId && c.CompletionSessionId != null &&
                                (c.CommandStatus == "PENDING" || c.CommandStatus == "DISPATCHED") &&
                                c.CompletionDispatchAttempts < 5 && c.ExpiresAt > nowReconnect &&
                                c.CompletionNextAttemptUtc > nowReconnect)
                    .ToListAsync(Context.ConnectionAborted);
                foreach (var pendingLock in pendingCompletionLocks)
                    pendingLock.CompletionNextAttemptUtc = nowReconnect;
                await _db.SaveChangesAsync(Context.ConnectionAborted);
            }
            if (transaction != null) await transaction.CommitAsync(Context.ConnectionAborted);

            // An authenticated reconnection observes the Agent online, but it
            // cannot establish whether a previously sent WAKE packet caused it.
            if (_db != null)
            {
                var observedAt = DateTime.UtcNow;
                var wakes = await _db.DeviceCommands.Where(c => c.DeviceId == deviceId && c.CommandType == "WAKE" &&
                    c.CommandStatus == "DISPATCHED" && c.DispatchedAt != null && c.DispatchedAt <= observedAt && c.ExpiresAt > observedAt)
                    .ToListAsync(Context.ConnectionAborted);
                foreach (var wake in wakes)
                {
                    wake.CommandStatus = "UNKNOWN";
                    wake.CompletedAt = observedAt;
                    wake.ErrorMessage = "Device reconnected after packet dispatch; the packet's effect cannot be verified.";
                    _db.DeviceCommandLogs.Add(new DeviceCommandLog { CommandId = wake.Id, EventType = "UNKNOWN", Details = wake.ErrorMessage, EventTime = observedAt });
                }

                // A PC that is connected again is not asleep, so a sleep request no longer holds the station. Whether it
                // ever slept cannot be verified. Restart and shutdown wait for boot evidence in the heartbeat.
                var reconnectCutoff = observedAt.AddSeconds(-2);
                var resolvedPower = await _db.DeviceCommands.Where(c => c.DeviceId == deviceId &&
                    (c.CommandType == "SLEEP" || c.CommandType == "HIBERNATE") &&
                    (c.CommandStatus == "SCHEDULED" || c.CommandStatus == "UNKNOWN") &&
                    c.ExpiresAt > observedAt &&
                    (c.DispatchedAt ?? c.RequestedAt) < reconnectCutoff)
                    .ToListAsync(Context.ConnectionAborted);
                foreach (var powerCmd in resolvedPower)
                {
                    powerCmd.CommandStatus = "UNKNOWN";
                    powerCmd.CompletedAt = observedAt;
                    powerCmd.ExpiresAt = observedAt;
                    powerCmd.ErrorMessage = "The PC is connected again; whether it slept cannot be verified.";
                    _db.DeviceCommandLogs.Add(new DeviceCommandLog
                    {
                        CommandId = powerCmd.Id,
                        EventType = "UNKNOWN",
                        Details = powerCmd.ErrorMessage,
                        EventTime = observedAt
                    });
                }

                var updatedCommands = wakes.Concat(resolvedPower).ToList();
                if (updatedCommands.Count > 0)
                {
                    try
                    {
                        await _db.SaveChangesAsync(Context.ConnectionAborted);
                        foreach (var updated in updatedCommands)
                            await AdminRealtime.SendAsync(Clients, device.BranchId, "CommandAcknowledged", new { CommandId = updated.Id, DeviceId = deviceId }, Context.ConnectionAborted);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        _db.ChangeTracker.Clear(); // Another reconciliation won; never overwrite its result.
                    }
                }
            }

            // Add to device-specific group
            await Groups.AddToGroupAsync(Context.ConnectionId, $"device_{deviceId}");
            await Groups.AddToGroupAsync(Context.ConnectionId, "AllDevices");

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

            // Recover pending non-expired commands on reconnect
            var pendingCommands = await _commandRepo.GetPendingCommandsForDeviceAsync(deviceId);
            foreach (var cmd in pendingCommands)
            {
                if (!await _commandRepo.MarkDispatchedAsync(cmd)) continue;
                await Clients.Caller.SendAsync("ReceiveCommand", new DeviceCommandDto
                {
                    CommandId = cmd.Id,
                    DeviceId = cmd.DeviceId,
                    CommandType = cmd.CommandType,
                    Reason = cmd.Reason,
                    PayloadJson = cmd.PayloadJson,
                    ExpiresAtUtc = cmd.ExpiresAt
                });
            }

            Context.ConnectionAborted.ThrowIfCancellationRequested();
            _connections.Add(Context.ConnectionId, deviceId, Context.Abort);
            // This connection now owns the device's observation epoch, so any older connection for the same device can
            // only have its heartbeats rejected. Close it instead of leaving a half-open duplicate receiving commands.
            var superseded = _connections.AbortOthers(deviceId, Context.ConnectionId);
            if (superseded > 0)
                _logger.LogWarning("Device {DeviceCode} ({DeviceId}) connected again; closed {Count} older connection(s). " +
                    "Repeated occurrences indicate more than one Agent process using this device identity.",
                    device.DeviceCode, deviceId, superseded);
            await AdminRealtime.SendAsync(Clients, device.BranchId, "DeviceConnected", new
            {
                deviceId,
                deviceCode = device.DeviceCode,
                ipAddress = remoteIp,
                timestamp = DateTime.UtcNow
            });
        }
        else if (_db != null && HumanAuthorization.IsHumanPrincipal(user))
        {
            var validation = await HumanAuthorization.AuthorizePrincipalAsync(_db, user, Context.ConnectionAborted);
            if (!validation.Succeeded || validation.Authority == null ||
                !HumanAuthorization.HasDashboardRole(validation.Authority.Roles))
            {
                _humanLifetime?.Unregister(Context.ConnectionId);
                Context.Abort();
                return;
            }

            if (user != null)
                HumanAuthorization.ApplyAuthoritativeClaims(user, validation.Authority);

            if (_branchAccess is null || _adminConnections is null || user is null ||
                !Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub"), out var userId) ||
                !int.TryParse(user.FindFirstValue("token_version"), out var tokenVersion) ||
                !Guid.TryParse(user.FindFirstValue("branch_id"), out var tokenBranch) ||
                !_adminConnections.Add(Context.ConnectionId, userId, Context.Abort))
                throw new HubException("Branch authorization is unavailable.");
            try
            {
                var ct = Context.ConnectionAborted;
                // Registration precedes the database check so a concurrent revocation
                // either aborts this connection or is seen by the check below.
                var current = await _db.Users.AsNoTracking().Where(u => u.Id == userId)
                    .Select(u => new { u.IsActive, u.TokenVersion, u.BranchId }).SingleOrDefaultAsync(ct);
                if (current is null || !current.IsActive || current.TokenVersion != tokenVersion || current.BranchId != tokenBranch)
                    throw new HubException("Dashboard credentials are no longer valid.");
                var scope = await _branchAccess.ResolveScopeAsync(user!, null, ct);
                var group = scope.FilterBranchId is Guid branchId
                    ? AdminRealtime.BranchGroup(branchId) : AdminRealtime.GlobalGroup;
                await Groups.AddToGroupAsync(Context.ConnectionId, group, ct);
                if (_sessions is not null)
                {
                    var active = await _sessions.GetActiveSessionsAsync(ct);
                    if (scope.FilterBranchId is Guid selectedBranch)
                        active = active.Where(session => session.BranchId == selectedBranch).ToList();
                    await Clients.Caller.SendAsync(ActiveSessionsUpdated, active, ct);
                }
                AdminConnections.TryAdd(Context.ConnectionId, 0);
                _logger.LogInformation("Admin user {User} joined a branch-authorized dashboard group.", Context.User?.Identity?.Name);
            }
            catch
            {
                _adminConnections.Remove(Context.ConnectionId);
                _humanLifetime?.Unregister(Context.ConnectionId);
                throw;
            }
        }
        else if (_db == null &&
                 (user?.IsInRole("SUPER_ADMIN") == true || user?.IsInRole("ADMIN") == true ||
                  user?.IsInRole("STAFF") == true))
        {
            // Unit-test path without a backing DbContext.
            await Groups.AddToGroupAsync(Context.ConnectionId, AdminRealtime.GlobalGroup);
            if (_sessions is not null)
            {
                var ct = Context.ConnectionAborted;
                var active = await _sessions.GetActiveSessionsAsync(ct);
                await Clients.Caller.SendAsync(ActiveSessionsUpdated, active, ct);
            }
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
        _humanLifetime?.Unregister(Context.ConnectionId);
        _adminConnections?.Remove(Context.ConnectionId);
        _agentConnections.Remove(Context.ConnectionId);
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
        var device = await _deviceRepo.GetByIdAsync(id, Context.ConnectionAborted);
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
                    "ADMIN_RELOCK" or "MANUAL_RELOCK" or "TIMEOUT_RELOCK" or "COMPANION_DISCONNECTED" or "INTERRUPTED" or "ENROLLMENT_DENIED"))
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

        var receivedAt = DateTime.UtcNow;
        var ct = Context.ConnectionAborted;
        var normalized = observedState?.Trim().ToUpperInvariant();
        if (normalized is not ("LOCKED" or "UNLOCKED" or "TRANSITIONING" or "ERROR" or "UNKNOWN"))
            return;

        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await GetAuthorizedDeviceAsync(deviceId);
        if (device is null)
        {
            Context.Abort();
            return;
        }

        if ((_db != null && device.Status?.ObservationEpoch != Context.ConnectionId) ||
            device.KioskStateUpdatedAtUtc >= receivedAt)
            return;

        var changed = device.ObservedKioskState != normalized;
        device.ObservedKioskState = normalized;
        device.KioskStateUpdatedAtUtc = receivedAt;
        var payload = new
        {
            deviceId,
            observedKioskState = normalized,
            desiredKioskState = device.DesiredKioskState,
            timestamp = receivedAt
        };
        if (changed)
            DeviceNotifications.EnqueueScoped(_db, "KIOSK_STATE_UPDATED", device.BranchId, "KioskStateUpdated", payload);

        await _deviceRepo.UpdateAsync(device, ct);
        if (transaction != null) await transaction.CommitAsync(ct);
    }

    [Authorize(Roles = "Device")]
    public async Task ReplayOutstandingCommands()
    {
        var claim = Context.User?.FindFirstValue("device_id") ?? Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim, out var deviceId) || await GetAuthorizedDeviceAsync(deviceId) is null)
            throw new HubException("Device is not authorized.");
        var commands = await _commandRepo.GetUnresolvedCommandsForDeviceAsync(deviceId, Context.ConnectionAborted);
        foreach (var command in commands)
        {
            if (command.CommandStatus == "PENDING" && !await _commandRepo.MarkDispatchedAsync(command, Context.ConnectionAborted))
                continue;
            await Clients.Caller.SendAsync("ReceiveCommand", new DeviceCommandDto
            {
                CommandId = command.Id, DeviceId = command.DeviceId, CommandType = command.CommandType,
                Reason = command.Reason, ExpiresAtUtc = command.ExpiresAt
                ,PayloadJson = command.PayloadJson
            }, Context.ConnectionAborted);
        }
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
    public async Task<OrderedSessionSnapshotDto> GetOrderedSessionSnapshot()
    {
        var claim = Context.User?.FindFirstValue("device_id") ?? Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim, out var deviceId))
            throw new HubException("Device is not authorized.");
        try { return await ReadOrderedSessionSnapshotAsync(deviceId); }
        catch (Exception ex) when (ex is System.Data.Common.DbException or TimeoutException)
        {
            _logger.LogWarning("Ordered session state is temporarily unavailable ({ErrorType}).", ex.GetType().Name);
            return new OrderedSessionSnapshotDto { DeviceId = deviceId, TemporarilyUnavailable = true };
        }
    }

    private async Task<OrderedSessionSnapshotDto> ReadOrderedSessionSnapshotAsync(Guid deviceId)
    {
        if (await GetAuthorizedDeviceAsync(deviceId) is null)
            throw new HubException("Device is not authorized.");
        if (_db?.Database.IsNpgsql() != true) throw new HubException("Ordered sessions require PostgreSQL.");

        var ct = Context.ConnectionAborted;
        await _db.Database.OpenConnectionAsync(ct);
        try
        {
            await using var command = _db.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                SELECT COALESCE(r.revision, 0), s.id, s.session_revision, s.customer_name,
                       s.session_status, s.allocated_duration_minutes, s.start_time_utc,
                       s.end_time_utc, s.paused_at_utc, statement_timestamp()
                FROM devices d
                LEFT JOIN device_session_revisions r ON r.device_id = d.id
                LEFT JOIN LATERAL (
                    SELECT * FROM gaming_sessions g WHERE g.device_id = d.id
                    AND (g.session_status = 'PAUSED' OR
                         (g.session_status = 'ACTIVE' AND g.end_time_utc > statement_timestamp()))
                    ORDER BY g.created_at DESC LIMIT 1
                ) s ON true WHERE d.id = @device
                """;
            var parameter = command.CreateParameter(); parameter.ParameterName = "device"; parameter.Value = deviceId;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) throw new HubException("Device is unavailable.");
            var result = new OrderedSessionSnapshotDto { DeviceId = deviceId, DeviceRevision = reader.GetInt64(0) };
            if (!reader.IsDBNull(1))
            {
                var status = reader.GetString(4);
                var deadline = reader.IsDBNull(7) ? (DateTime?)null : reader.GetDateTime(7);
                var paused = reader.IsDBNull(8) ? (DateTime?)null : reader.GetDateTime(8);
                var reference = status == "PAUSED" ? paused : reader.GetDateTime(9);
                var remaining = deadline.HasValue && reference.HasValue
                    ? (int)Math.Clamp(Math.Floor((deadline.Value - reference.Value).TotalSeconds), 0, int.MaxValue) : 0;
                result.SessionRevision = reader.GetInt64(2);
                result.Session = new ClientSessionNotificationDto
                {
                    SessionId = reader.GetGuid(1), DeviceId = deviceId, CustomerName = reader.GetString(3),
                    SessionStatus = status, AllocatedDurationMinutes = reader.GetInt32(5), RemainingSeconds = remaining,
                    StartTimeUtc = reader.IsDBNull(6) ? null : reader.GetDateTime(6), EndTimeUtc = deadline, PausedAtUtc = paused
                };
            }
            return result;
        }
        finally { await _db.Database.CloseConnectionAsync(); }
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

        var receivedAt = DateTime.UtcNow;
        var ct = Context.ConnectionAborted;
        await using var transaction = await DeviceWriteTransaction.BeginAsync(_db, deviceId.ToString(), ct);
        var device = await GetAuthorizedDeviceAsync(deviceId);
        if (device is null)
        {
            Context.Abort();
            return Reply(false, "UNAUTHORIZED");
        }

        if (!DeviceObservationValidation.IsValid(heartbeat))
        {
            _logger.LogWarning("Heartbeat rejected for device {DeviceId}: INVALID (telemetry failed validation).", deviceId);
            return Reply(false, "INVALID");
        }
        if (heartbeat.ConnectionId != Context.ConnectionId || heartbeat.SequenceNumber <= 0 ||
            !Context.Items.TryGetValue(HeartbeatStateKey, out var value) || value is not HeartbeatState state)
        {
            _logger.LogWarning("Heartbeat rejected for device {DeviceId}: INVALID_SEQUENCE (payload connection {PayloadConnection}, sequence {Sequence}).",
                deviceId, heartbeat.ConnectionId, heartbeat.SequenceNumber);
            return Reply(false, "INVALID_SEQUENCE");
        }

        await state.Gate.WaitAsync(ct);
        try
        {
            if (_db != null && device.Status?.ObservationEpoch != Context.ConnectionId)
            {
                // A newer connection authenticated with this device's credential. The usual cause is a second Agent
                // process on the PC (or a copied identity). Reported distinctly so it is not mistaken for packet reordering.
                _logger.LogWarning("Heartbeat rejected for device {DeviceId}: SUPERSEDED (connection {ConnectionId} is no longer the device's current connection {CurrentConnection}).",
                    deviceId, Context.ConnectionId, device.Status?.ObservationEpoch);
                return Reply(false, "SUPERSEDED");
            }
            if (heartbeat.SequenceNumber <= state.LastSequence || device.Status?.LastSeenAt >= receivedAt)
            {
                _logger.LogWarning("Heartbeat rejected for device {DeviceId}: STALE_SEQUENCE (sequence {Sequence}, last accepted {LastSequence}).",
                    deviceId, heartbeat.SequenceNumber, state.LastSequence);
                return Reply(false, "STALE_SEQUENCE");
            }

            var remoteIp = Context.GetHttpContext()?.Connection.RemoteIpAddress?.ToString();
            var timeout = _db == null ? null : await _db.SystemSettings
                .Where(s => s.SettingKey == DeviceConnectivity.SettingKey)
                .Select(s => s.SettingValue).SingleOrDefaultAsync(ct);
            if (!DeviceConnectivity.IsOnline(device, DeviceConnectivity.Cutoff(receivedAt, timeout)))
                DeviceNotifications.EnqueueStatus(_db, device, true, receivedAt);

            await _deviceRepo.AddHeartbeatAsync(new DeviceHeartbeat
            {
                DeviceId = deviceId,
                ReceivedAt = receivedAt,
                AgentVersion = heartbeat.AgentVersion,
                SourceIp = remoteIp
            }, ct);

            var receiptTime = new DateTimeOffset(receivedAt);
            var maintenanceExpiry = heartbeat.MaintenanceExpiresAtUtc;
            if (maintenanceExpiry <= receiptTime || maintenanceExpiry > receiptTime.AddHours(4).AddMinutes(5))
                maintenanceExpiry = null;

            await _deviceRepo.UpdateDeviceStatusAsync(new DeviceStatus
            {
                DeviceId = deviceId,
                LastSeenAt = receivedAt,
                LastIpAddress = remoteIp,
                ReportedPowerState = heartbeat.PowerState,
                MaintenanceExpiresAtUtc = maintenanceExpiry,
                LastStatusChangeAt = receivedAt
            }, ct);

            if (heartbeat.NetworkInterfaces.Count > 0)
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
                    LastReportedAt = receivedAt
                });
                await _deviceRepo.AddNetworkInterfacesAsync(nics, ct);
            }

            IReadOnlyList<DeviceCommand> confirmedPower = [];
            var telemetry = new
            {
                deviceId,
                timestamp = receivedAt,
                heartbeat.AgentVersion,
                heartbeat.PowerState,
                MaintenanceExpiresAtUtc = maintenanceExpiry,
                heartbeat.CpuUsagePercent,
                heartbeat.CpuModel,
                heartbeat.RamUsagePercent,
                heartbeat.RamTotalMb,
                heartbeat.DiskUsagePercent,
                heartbeat.GpuName,
                heartbeat.GpuUsagePercent,
                heartbeat.CpuTemperatureCelsius,
                heartbeat.GpuTemperatureCelsius,
                heartbeat.WindowsVersion,
                heartbeat.UptimeSeconds,
                heartbeat.NetworkConnected,
                heartbeat.ActiveWindowsUser,
                ipAddress = remoteIp
            };
            if (_db != null)
            {
                var latest = await _db.Set<DeviceTelemetry>().FindAsync([deviceId], ct);
                if (latest == null)
                {
                    latest = new DeviceTelemetry { DeviceId = deviceId };
                    _db.Add(latest);
                }
                latest.ReceivedAtUtc = receivedAt;
                latest.Payload = JsonSerializer.Serialize(telemetry, JsonSerializerOptions.Web);
                // The device list shows the version the Agent is running now, not the one it enrolled with.
                if (!string.IsNullOrWhiteSpace(heartbeat.AgentVersion) &&
                    await _db.Devices.FindAsync([deviceId], ct) is { } stored && stored.AgentVersion != heartbeat.AgentVersion)
                    stored.AgentVersion = heartbeat.AgentVersion;
                confirmedPower = await PowerCommandEvidence.ApplyBootAsync(_db, deviceId, heartbeat.UptimeSeconds, receivedAt, ct);
                await _db.SaveChangesAsync(ct);
            }
            if (transaction != null) await transaction.CommitAsync(ct);
            state.LastSequence = heartbeat.SequenceNumber;
            foreach (var confirmed in confirmedPower)
                await AdminRealtime.SendAsync(Clients, device.BranchId, "CommandAcknowledged", new { CommandId = confirmed.Id, DeviceId = deviceId }, ct);

            await AdminRealtime.SendAsync(Clients, device.BranchId, "HeartbeatReceived", telemetry, ct);
            return Reply(true, "ACCEPTED");
        }
        finally
        {
            state.Gate.Release();
        }
    }

    [Authorize(Roles = "Device")]
    public async Task<bool> AcknowledgeCommand(CommandAckDto ack)
    {
        if (ack == null || ack.CommandId == Guid.Empty)
            throw new HubException("Command acknowledgement was not accepted.");

        var user = Context.User;
        var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(deviceIdClaim, out var deviceId) || deviceId != ack.DeviceId)
        {
            _logger.LogWarning("Command ack rejected: Authenticated ID {AuthId} does not match payload {PayloadId}",
                deviceIdClaim, ack.DeviceId);
            if (Guid.TryParse(deviceIdClaim, out var authenticatedDevice) && await GetAuthorizedDeviceAsync(authenticatedDevice) is not null)
                await _logRepo.AddSecurityEventAsync(new SecurityEvent { DeviceId = authenticatedDevice,
                    EventType = "COMMAND_ACK_IDENTITY_MISMATCH", Outcome = "DENIED", Details = $"Command {ack.CommandId} acknowledgement identity mismatch." });
            throw new HubException("Command acknowledgement was not accepted.");
        }

        if (await GetAuthorizedDeviceAsync(deviceId) is null)
        {
            Context.Abort();
            return false;
        }
        ack.ObservationEpoch = Context.ConnectionId;
        if (!await _commandService.AcknowledgeCommandAsync(ack, Context.ConnectionAborted))
        {
            _logger.LogWarning("Rejected invalid command acknowledgement for {CommandId}.", ack.CommandId);
            await _logRepo.AddSecurityEventAsync(new SecurityEvent { DeviceId = deviceId,
                EventType = "COMMAND_ACK_REJECTED", Outcome = "DENIED", Details = $"Command {ack.CommandId} acknowledgement rejected." });
            return false;
        }

        return true;
    }

    /// <summary>
    /// Records which stage a remote client update has reached. Only the PC that was sent the update can report, only while
    /// the update command is unresolved, and only the known stages are accepted, so this can neither complete a command nor
    /// write free text into the log. The final outcome still arrives as the command acknowledgement.
    /// </summary>
    [Authorize(Roles = "Device")]
    public async Task ReportCommandProgress(Guid commandId, string phase, string? detail)
    {
        var claim = Context.User?.FindFirstValue("device_id") ?? Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(claim, out var deviceId) || commandId == Guid.Empty || _db is null) return;
        var stage = phase?.Trim().ToUpperInvariant();
        if (stage is null || !UpdatePhases.All.Contains(stage)) return;
        var ct = Context.ConnectionAborted;

        var device = await GetAuthorizedDeviceAsync(deviceId);
        if (device is null) { Context.Abort(); return; }
        var command = await _db.DeviceCommands.FirstOrDefaultAsync(c => c.Id == commandId && c.DeviceId == deviceId, ct);
        if (command is null || command.CommandType != CommandTypes.UpdateClient ||
            command.CommandStatus is "SUCCEEDED" or "FAILED" or "EXPIRED" or "REJECTED" or "UNSUPPORTED" or "UNKNOWN" or "CANCELLED")
            return;

        var text = string.IsNullOrWhiteSpace(detail) ? stage : $"{stage}: {(detail.Length > 300 ? detail[..300] : detail)}";
        _db.DeviceCommandLogs.Add(new DeviceCommandLog { CommandId = commandId, EventType = "EXECUTING", Details = text, EventTime = DateTime.UtcNow });
        await _db.SaveChangesAsync(ct);
        await AdminRealtime.SendAsync(Clients, device.BranchId, "CommandProgress", new
        {
            deviceId, commandId, commandType = command.CommandType, phase = stage, detail = text, timestamp = DateTime.UtcNow,
        }, ct);
    }

    [Authorize(Roles = "Device")]
    public async Task ForwardLogs(List<AgentLogDto> logs)
    {
        var user = Context.User;
        var deviceIdClaim = user?.FindFirstValue("device_id") ?? user?.FindFirstValue(ClaimTypes.NameIdentifier);

        if (!Guid.TryParse(deviceIdClaim, out var deviceId) || logs == null || logs.Count == 0)
            return;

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

        // Resolve IGamingSessionService from IServiceProvider
        var sessionService = Context.GetHttpContext()?.RequestServices.GetService<IGamingSessionService>();
        if (sessionService != null)
        {
            var session = await sessionService.GetSessionByIdAsync(request.SessionId);
            if (session == null || session.DeviceId != deviceId)
            {
                _logger.LogWarning("Rejected cross-device extension request: Device {DeviceId} requested extension for Session {SessionId}",
                    deviceId, request.SessionId);
                // Returning normally would tell the player the counter had received the request.
                throw new HubException("This session does not belong to this station.");
            }

            SessionExtensionRequestDto extReq;
            try { extReq = await sessionService.RequestExtensionAsync(request.SessionId, request.AdditionalMinutes); }
            catch (SessionConflictException ex)
            {
                // Reservation limit: the PC shows the reason (never who booked); nothing was requested or charged.
                throw new HubException(ex.Message);
            }

            // Broadcast to Admin Dashboard immediately!
            await AdminRealtime.SendAsync(Clients, session.BranchId, "ExtensionRequestReceived", extReq, Context.ConnectionAborted);
            _logger.LogInformation("Extension request received for Session {SessionId} (+{Minutes}m)", request.SessionId, request.AdditionalMinutes);
        }
    }
}
