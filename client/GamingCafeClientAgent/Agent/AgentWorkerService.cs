using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.Agent;

public class AgentWorkerService : BackgroundService
{
    private readonly IAgentConfigurationStore _configStore;
    private readonly IDeviceIdentityManager _identityManager;
    private readonly IApiClient _apiClient;
    private readonly IHardwareMonitor _hardwareMonitor;
    private readonly ICommandExecutor _commandExecutor;
    private readonly CommandJournal _commandJournal;
    private readonly LockScreen.ILockScreenIpcServer _ipcServer;
    private readonly LockScreen.IInteractiveSessionLauncher? _sessionLauncher;
    private readonly ILogger<AgentWorkerService> _logger;
    private readonly MaintenanceAccess? _maintenance;

    private HubConnection? _hubConnection;
    private string? _currentJwtToken;
    private DateTimeOffset? _lastMaintenanceNotificationAt;
    private DateTime _tokenExpiresAtUtc = DateTime.MinValue;
    private Guid _activeSessionId = Guid.Empty;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private long _sessionEventVersion;
    private readonly SemaphoreSlim _heartbeatGate = new(1, 1);
    private string? _heartbeatConnectionId;
    private long _heartbeatSequence;

    public const string AgentVersion = "1.0.0";

    public AgentWorkerService(
        IAgentConfigurationStore configStore,
        IDeviceIdentityManager identityManager,
        IApiClient apiClient,
        IHardwareMonitor hardwareMonitor,
        ICommandExecutor commandExecutor,
        LockScreen.ILockScreenIpcServer ipcServer,
        ILogger<AgentWorkerService> logger,
        LockScreen.IInteractiveSessionLauncher? sessionLauncher = null,
        CommandJournal? commandJournal = null, MaintenanceAccess? maintenance = null)
    {
        _configStore = configStore;
        _identityManager = identityManager;
        _apiClient = apiClient;
        _hardwareMonitor = hardwareMonitor;
        _commandExecutor = commandExecutor;
        _commandJournal = commandJournal ?? new CommandJournal();
        _ipcServer = ipcServer;
        _logger = logger;
        _sessionLauncher = sessionLauncher;
        _maintenance = maintenance;

        _ipcServer.OnExtensionRequested += HandleExtensionRequestAsync;
    }

    private async Task HandleExtensionRequestAsync(int additionalMinutes)
    {
        try
        {
            if (_hubConnection != null && _hubConnection.State == HubConnectionState.Connected && _activeSessionId != Guid.Empty)
            {
                _logger.LogInformation("Forwarding customer extension request (+{Mins}m) to backend...", additionalMinutes);
                await _hubConnection.InvokeAsync("RequestSessionExtension", new ClientExtensionRequestDto
                {
                    SessionId = _activeSessionId,
                    AdditionalMinutes = additionalMinutes
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error forwarding extension request (+{Mins}m) to backend.", additionalMinutes);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Gaming Cafe Client Agent Service starting (v{Version})...", AgentVersion);

        await _configStore.LoadAsync();
        try
        {
            await _identityManager.InitializeAsync(allowNewIdentity: !_configStore.Config.BackendDeviceId.HasValue);
        }
        catch (InvalidDataException ex)
        {
            _logger.LogError("RE_ENROLLMENT_REQUIRED: {Reason} Preserve the existing identity, follow supervised re-enrollment, then restart the service.",
                ex.Message);
            try { await Task.Delay(Timeout.Infinite, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            return;
        }
        _ipcServer.Start();
        if (_sessionLauncher != null && _maintenance != null)
            _ = Task.Run(() => RunCompanionWatchdogAsync(stoppingToken), stoppingToken);

        _logger.LogInformation("Local Device Identity initialized: Code = {DeviceCode}, Thumbprint = {Thumbprint}",
            _identityManager.Identity.DeviceCode, _identityManager.Identity.CertificateThumbprint);

        var retrySeconds = 1;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // Ensure configured
                if (!_configStore.IsConfigured)
                {
                    _logger.LogInformation("Agent is unconfigured. Awaiting setup wizard configuration...");
                    await Task.Delay(5000, stoppingToken);
                    await _configStore.LoadAsync();
                    continue;
                }

                var protectedId = _identityManager.Identity.BackendDeviceId;
                var protectedServer = _identityManager.Identity.BackendServerUrl;
                if (protectedId.HasValue)
                {
                    if (!string.Equals(protectedServer, _configStore.Config.ServerBaseUrl, StringComparison.OrdinalIgnoreCase) ||
                        (_configStore.Config.BackendDeviceId.HasValue && _configStore.Config.BackendDeviceId != protectedId))
                        throw new InvalidOperationException("Configured server or device ID conflicts with protected identity; administrator re-enrollment is required.");
                    _configStore.Config.BackendDeviceId = protectedId;
                }
                else if (_configStore.Config.BackendDeviceId is Guid existingId && existingId != Guid.Empty)
                {
                    await _identityManager.SaveBackendRegistrationAsync(existingId, _configStore.Config.ServerBaseUrl);
                }

                // Ensure registered
                if (!_configStore.Config.BackendDeviceId.HasValue)
                {
                    _logger.LogInformation("Device not yet registered with backend. Registering...");
                    bool registered = await TryRegisterAsync(stoppingToken);
                    if (!registered)
                    {
                        await Task.Delay(5000, stoppingToken);
                        continue;
                    }
                }

                var backendDeviceId = _configStore.Config.BackendDeviceId!.Value;

                // Ensure approved
                bool isApproved = await EnsureApprovedAsync(backendDeviceId, stoppingToken);
                if (!isApproved)
                {
                    continue;
                }

                // Authenticate and obtain JWT
                bool authenticated = await EnsureAuthenticatedAsync(backendDeviceId, stoppingToken);
                if (!authenticated)
                {
                    await Task.Delay(5000, stoppingToken);
                    continue;
                }

                // Connect to SignalR
                await EnsureSignalRConnectedAsync(stoppingToken);
                retrySeconds = 1;

                // Heartbeat & Telemetry reporting loop
                await RunHeartbeatLoopAsync(backendDeviceId, stoppingToken);
                // Revalidate approval and authentication after a transport or heartbeat failure.
                if (_hubConnection != null)
                {
                    await _hubConnection.DisposeAsync();
                    _hubConnection = null;
                }
                _currentJwtToken = null;
                await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(500, 1501)), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected exception in AgentWorkerService main loop. Backing off...");
                _currentJwtToken = null;
                var delayMs = Random.Shared.Next(retrySeconds * 500, retrySeconds * 1000 + 1);
                retrySeconds = Math.Min(retrySeconds * 2, 30);
                await Task.Delay(delayMs, stoppingToken);
            }
        }

        await CleanupAsync();
        _logger.LogInformation("Gaming Cafe Client Agent Service stopped.");
    }

    private async Task<bool> TryRegisterAsync(CancellationToken ct)
    {
        var nics = _hardwareMonitor.GetNetworkInterfaces();
        var regDto = new DeviceRegistrationRequestDto
        {
            DeviceCode = _identityManager.Identity.DeviceCode,
            DisplayName = _configStore.Config.DisplayName ?? _identityManager.Identity.Hostname,
            Hostname = _identityManager.Identity.Hostname,
            HardwareFingerprintHash = _identityManager.Identity.HardwareFingerprintHash,
            AgentVersion = AgentVersion,
            CertificateThumbprint = _identityManager.Identity.CertificateThumbprint,
            CertificateSerialNumber = _identityManager.Identity.CertificateSerialNumber,
            CertificateSubject = _identityManager.Identity.CertificateSubject,
            NetworkInterfaces = nics
        };

        var response = await _apiClient.RegisterDeviceAsync(regDto, ct);
        if (response != null && response.BackendDeviceId != Guid.Empty)
        {
            await _identityManager.SaveBackendRegistrationAsync(response.BackendDeviceId, _configStore.Config.ServerBaseUrl);
            _configStore.Config.BackendDeviceId = response.BackendDeviceId;
            await _configStore.SaveAsync(_configStore.Config);

            _logger.LogInformation("Registration completed! Backend DeviceId: {Id}, Status: {Status}",
                response.BackendDeviceId, response.RegistrationStatus);
            return true;
        }

        _logger.LogWarning("Registration failed or backend unavailable. Retrying in 5 seconds...");
        return false;
    }

    private async Task<bool> EnsureApprovedAsync(Guid backendDeviceId, CancellationToken ct)
    {
        int backoffSeconds = 5;
        bool revocationLockSent = false;
        while (!ct.IsCancellationRequested)
        {
            var status = await _apiClient.PollApprovalStatusAsync(
                backendDeviceId, _identityManager.Identity.DeviceCode, ct);

            if (status != null)
            {
                if (status.RegistrationStatus == RegistrationStatuses.Approved &&
                    status.CredentialStatus == CredentialStatuses.Active)
                {
                    _logger.LogInformation("Device is APPROVED and credentials are ACTIVE!");
                    return true;
                }

                if (status.RegistrationStatus == RegistrationStatuses.Rejected ||
                    status.RegistrationStatus == RegistrationStatuses.Revoked)
                {
                    if (status.RegistrationStatus == RegistrationStatuses.Revoked && !revocationLockSent)
                    {
                        _currentJwtToken = null;
                        await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = "Device credential revoked" });
                        revocationLockSent = true;
                    }
                    _logger.LogWarning("Device enrollment was {Status}. Polling paused.", status.RegistrationStatus);
                    await Task.Delay(30000, ct);
                    continue;
                }

                _logger.LogInformation("Device enrollment status: {Status}. Waiting for Admin Approval...", status.RegistrationStatus);
            }
            else
            {
                _logger.LogWarning("Unable to contact backend to verify approval status.");
            }

            // Exponential backoff capped at 30 seconds
            await Task.Delay(TimeSpan.FromSeconds(backoffSeconds), ct);
            backoffSeconds = Math.Min(backoffSeconds * 2, 30);
        }

        return false;
    }

    private async Task<bool> EnsureAuthenticatedAsync(Guid backendDeviceId, CancellationToken ct)
    {
        // Check if existing token is valid and not close to expiration
        if (!string.IsNullOrEmpty(_currentJwtToken) &&
            DateTime.UtcNow.AddSeconds(_configStore.Config.TokenRefreshMarginSeconds) < _tokenExpiresAtUtc)
        {
            return true;
        }

        _logger.LogInformation("Requesting device authentication challenge...");
        var challenge = await _apiClient.RequestChallengeAsync(
            backendDeviceId, _identityManager.Identity.DeviceCode, _identityManager.Identity.CertificateThumbprint, ct);

        if (challenge == null)
        {
            _logger.LogWarning("Failed to obtain challenge from backend.");
            return false;
        }

        string signature = _identityManager.SignChallenge(challenge.Challenge);

        var authRequest = new DeviceAuthRequestDto
        {
            DeviceId = backendDeviceId,
            DeviceCode = _identityManager.Identity.DeviceCode,
            CertificateThumbprint = _identityManager.Identity.CertificateThumbprint,
            Challenge = challenge.Challenge,
            ChallengeSignature = signature,
            CertificateBase64 = _identityManager.Identity.CertificateBase64
        };

        var authResponse = await _apiClient.AuthenticateDeviceAsync(authRequest, ct);
        if (authResponse != null && !string.IsNullOrEmpty(authResponse.AccessToken))
        {
            _currentJwtToken = authResponse.AccessToken;
            _tokenExpiresAtUtc = DateTime.UtcNow.AddSeconds(authResponse.ExpiresInSeconds);
            _logger.LogInformation("Device authenticated successfully! JWT issued. Expiry: {Expiry}s", authResponse.ExpiresInSeconds);
            return true;
        }

        _logger.LogWarning("Device authentication failed with backend.");
        return false;
    }

    private async Task EnsureSignalRConnectedAsync(CancellationToken ct)
    {
        if (_hubConnection != null && _hubConnection.State == HubConnectionState.Connected)
            return;

        if (_hubConnection != null)
        {
            await _hubConnection.DisposeAsync();
            _hubConnection = null;
        }

        _hubConnection = new HubConnectionBuilder()
            .WithUrl(_configStore.Config.HubUrl, options =>
            {
                options.AccessTokenProvider = () => Task.FromResult(_currentJwtToken);
            })
            .Build();

        // Register handlers for server-dispatched commands
        _hubConnection.On<DeviceCommandDto>("ReceiveCommand", async cmd =>
        {
            _logger.LogInformation("Received server command: {CommandType} (ID: {CommandId})", cmd.CommandType, cmd.CommandId);
            if (cmd.CommandId == Guid.Empty || cmd.DeviceId != _configStore.Config.BackendDeviceId)
            {
                _logger.LogWarning("Rejecting invalid, expired or misdirected command {CommandId}.", cmd.CommandId);
                return;
            }
            CommandAckDto ack;
            try
            {
                ack = await _commandJournal.ExecuteOnceAsync(cmd, async () =>
                {
                if (!string.Equals(cmd.CommandType, CommandTypes.GetStatus, StringComparison.OrdinalIgnoreCase))
                    return await _commandExecutor.ExecuteCommandAsync(cmd);
                var result = new CommandAckDto { CommandId = cmd.CommandId, DeviceId = cmd.DeviceId, ExecutedAtUtc = DateTime.UtcNow };
                try
                {
                    bool accepted = await SendHeartbeatAsync(_hubConnection, cmd.DeviceId, CancellationToken.None);
                    result.Status = accepted ? "SUCCEEDED" : "FAILED";
                    if (!accepted) result.ErrorMessage = "Server rejected the status report.";
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Status refresh failed for {CommandId}.", cmd.CommandId);
                    result.Status = "FAILED";
                    result.ErrorMessage = "Unable to send status to server.";
                }
                return result;
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Command journal failed; command {CommandId} will not be executed or acknowledged.", cmd.CommandId);
                return;
            }
            if (_hubConnection.State == HubConnectionState.Connected)
            {
                await _hubConnection.InvokeAsync("AcknowledgeCommand", ack);
            }
        });

        // Gaming Session lifecycle notifications
        _hubConnection.On<ClientSessionNotificationDto>("SessionCreated", session => HandleSessionEventAsync(async () =>
        {
            _activeSessionId = session.SessionId;
            _logger.LogInformation("Gaming Session Created for {Customer}.", session.CustomerName);
            await _ipcServer.BroadcastMessageAsync("LOCK", new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId,
                CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds,
                AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus
            });
        }));

        _hubConnection.On<ClientSessionNotificationDto>("SessionStarted", session => HandleSessionEventAsync(async () =>
        {
            _activeSessionId = session.SessionId;
            _logger.LogInformation("Gaming Session Started! Customer: {Customer}, Duration: {Minutes}m",
                session.CustomerName, session.AllocatedDurationMinutes);
            await _ipcServer.BroadcastMessageAsync("UNLOCK", new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId,
                CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds,
                AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus
            });
        }));

        _hubConnection.On<ClientSessionNotificationDto>("SessionUpdated", session => HandleSessionEventAsync(async () =>
        {
            _activeSessionId = session.SessionId;
            _logger.LogDebug("Session timer update: {Remaining}s remaining.", session.RemainingSeconds);
            await _ipcServer.BroadcastMessageAsync("TIMESYNC", new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId,
                CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds,
                AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus
            });
        }));

        _hubConnection.On<ClientSessionNotificationDto>("SessionPaused", session => HandleSessionEventAsync(async () =>
        {
            _logger.LogInformation("Gaming Session Paused.");
            await _ipcServer.BroadcastMessageAsync("PAUSE", new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId,
                CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds,
                AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus
            });
        }));

        _hubConnection.On<ClientSessionNotificationDto>("SessionResumed", session => HandleSessionEventAsync(async () =>
        {
            _logger.LogInformation("Gaming Session Resumed.");
            await _ipcServer.BroadcastMessageAsync("RESUME", new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId,
                CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds,
                AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus
            });
        }));

        _hubConnection.On<ClientSessionEndedNotificationDto>("SessionExpired", session => HandleSessionEventAsync(async () =>
        {
            _activeSessionId = Guid.Empty;
            _logger.LogInformation("Gaming Session Expired! Locking station.");
            await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = session.Reason });
        }));

        _hubConnection.On<ClientSessionEndedNotificationDto>("SessionEnded", session => HandleSessionEventAsync(async () =>
        {
            _activeSessionId = Guid.Empty;
            _logger.LogInformation("Gaming Session Completed! Reason: {Reason}", session.Reason);
            await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = session.Reason });
        }));

        _hubConnection.On<ExtensionReviewNotificationDto>("ExtensionReviewed", async result =>
        {
            if (result.DeviceId != _configStore.Config.BackendDeviceId || result.SessionId != _activeSessionId) return;
            await _ipcServer.BroadcastMessageAsync("EXTENSION_RESULT", result);
        });

        _hubConnection.On<System.Text.Json.JsonElement>("DeviceMaintenanceChanged", payload => HandleSessionEventAsync(async () =>
        {
            if (payload.TryGetProperty("timestamp", out var timestamp) &&
                timestamp.ValueKind == System.Text.Json.JsonValueKind.String &&
                timestamp.TryGetDateTimeOffset(out var receivedAt))
            {
                if (receivedAt <= _lastMaintenanceNotificationAt)
                    return;
                _lastMaintenanceNotificationAt = receivedAt;
            }

            bool isMaintenance = payload.TryGetProperty("isMaintenance", out var maintProp) && maintProp.ValueKind == System.Text.Json.JsonValueKind.True;
            string reason = payload.TryGetProperty("reason", out var reasonProp) ? (reasonProp.GetString() ?? "Station under maintenance") : "Station under maintenance";
            _logger.LogInformation("DeviceMaintenanceChanged received: isMaintenance={IsMaintenance}, reason={Reason}", isMaintenance, reason);
            if (isMaintenance && _activeSessionId == Guid.Empty)
            {
                await _ipcServer.BroadcastMessageAsync("LOCK", new { reason });
            }
        }));

        _hubConnection.On<System.Text.Json.JsonElement>("DeviceRevoked", async payload =>
        {
            _logger.LogWarning("The server revoked this device credential; closing the SignalR connection.");
            _currentJwtToken = null;
            await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = "Device credential revoked" });
            if (_hubConnection?.State == HubConnectionState.Connected)
                await _hubConnection.StopAsync();
        });

        _hubConnection.On("RequestHeartbeat", async () =>
        {
            if (_configStore.Config.BackendDeviceId.HasValue)
            {
                if (_hubConnection.State == HubConnectionState.Connected)
                {
                    if (!await SendHeartbeatAsync(_hubConnection, _configStore.Config.BackendDeviceId.Value, CancellationToken.None))
                        _logger.LogWarning("Server rejected requested heartbeat.");
                }
            }
        });

        _hubConnection.Closed += async error =>
        {
            if (_maintenance is { } maintenance) maintenance.AdminLinkConnected = false;
            _logger.LogWarning("SignalR connection closed: {Error}", error?.Message);
            await Task.CompletedTask;
        };
        _hubConnection.Reconnecting += _ =>
        {
            if (_maintenance is { } maintenance) maintenance.AdminLinkConnected = false;
            return Task.CompletedTask;
        };

        await _hubConnection.StartAsync(ct);
        _logger.LogInformation("SignalR connected to {HubUrl}! State: ONLINE.", _configStore.Config.HubUrl);
        await RecoverSessionAsync(_hubConnection, ct);
        await RequestCommandReplayAsync(_hubConnection, ct);
    }

    private async Task RequestCommandReplayAsync(HubConnection connection, CancellationToken ct)
    {
        try { await connection.InvokeAsync("ReplayOutstandingCommands", ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not request outstanding commands."); }
    }

    private async Task RecoverSessionAsync(HubConnection connection, CancellationToken ct)
    {
        var version = Interlocked.Read(ref _sessionEventVersion);
        try
        {
            var session = await connection.InvokeAsync<ClientSessionNotificationDto?>("GetCurrentSession", ct);
            await _sessionGate.WaitAsync(ct);
            try
            {
            if (version != Interlocked.Read(ref _sessionEventVersion)) return;
            if (session != null && session.DeviceId != _configStore.Config.BackendDeviceId)
                throw new InvalidOperationException("Server returned a session for a different device.");

            var action = GetRecoveryAction(session);
            if (action == "LOCK")
            {
                _activeSessionId = session?.SessionStatus == SessionStatuses.Created ? session.SessionId : Guid.Empty;
                await _ipcServer.BroadcastMessageAsync(action, new { reason = "No active session" });
                return;
            }

            _activeSessionId = session!.SessionId;
            await _ipcServer.BroadcastMessageAsync(action, new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId, CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds, AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus
            });
            }
            finally { _sessionGate.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not recover the authoritative session state.");
            await _sessionGate.WaitAsync(ct);
            try
            {
                if (version == Interlocked.Read(ref _sessionEventVersion))
                {
                    _activeSessionId = Guid.Empty;
                    await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = "Session state unavailable" });
                }
            }
            finally { _sessionGate.Release(); }
        }
    }

    private async Task HandleSessionEventAsync(Func<Task> apply)
    {
        Interlocked.Increment(ref _sessionEventVersion);
        await _sessionGate.WaitAsync();
        try { await apply(); }
        finally { _sessionGate.Release(); }
    }

    public static string GetRecoveryAction(ClientSessionNotificationDto? session) => session?.SessionStatus switch
    {
        SessionStatuses.Active when session.RemainingSeconds > 0 => "UNLOCK",
        SessionStatuses.Paused => "PAUSE",
        _ => "LOCK"
    };

    private async Task RunHeartbeatLoopAsync(Guid backendDeviceId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _hubConnection?.State == HubConnectionState.Connected)
        {
            // Token renewal check
            if (DateTime.UtcNow.AddSeconds(_configStore.Config.TokenRefreshMarginSeconds) >= _tokenExpiresAtUtc)
            {
                _logger.LogInformation("Access token near expiration. Renewing token...");
                // A fresh token only takes effect on a new SignalR connection.
                break;
            }

            try
            {
                if (!await SendHeartbeatAsync(_hubConnection, backendDeviceId, ct))
                {
                    _logger.LogWarning("Server rejected heartbeat; reconnecting.");
                    break;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to send heartbeat over SignalR: {Message}", ex.Message);
                break; // Break to reconnect
            }

            if (_maintenance is { } maintenance)
            {
                try
                {
                    var pending = maintenance.PendingEvents().Take(12).ToArray();
                    using var sync = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    sync.CancelAfter(TimeSpan.FromSeconds(4));
                    maintenance.AdminLinkConnected = await _hubConnection.InvokeAsync<bool>(
                        "SyncMaintenanceAudit", pending, sync.Token);
                    foreach (var entry in pending)
                        maintenance.Acknowledge(entry.EventId);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    maintenance.AdminLinkConnected = false;
                    _logger.LogDebug("Maintenance audit synchronization will retry.");
                }
            }

            int baseIntervalMs = Math.Max(1000, _configStore.Config.HeartbeatIntervalSeconds * 1000);
            // Introduce jitter (+/- 500ms) to prevent LAN-wide micro-thundering-herd synchronization
            int jitterMs = Random.Shared.Next(-500, 501);
            int intervalMs = Math.Max(1000, baseIntervalMs + jitterMs);
            await Task.Delay(intervalMs, ct);
        }
        if (_maintenance is { } disconnected)
            disconnected.AdminLinkConnected = false;
    }

    private async Task<bool> SendHeartbeatAsync(HubConnection connection, Guid deviceId, CancellationToken ct)
    {
        await _heartbeatGate.WaitAsync(ct);
        try
        {
            var connectionId = connection.ConnectionId;
            if (connection.State != HubConnectionState.Connected || string.IsNullOrWhiteSpace(connectionId)) return false;
            if (_heartbeatConnectionId != connectionId)
            {
                _heartbeatConnectionId = connectionId;
                _heartbeatSequence = 0;
            }
            var heartbeat = _hardwareMonitor.CollectTelemetry(deviceId, AgentVersion);
            heartbeat.MaintenanceExpiresAtUtc = _maintenance?.ExpiresAtUtc;
            heartbeat.ConnectionId = connectionId;
            heartbeat.SequenceNumber = checked(++_heartbeatSequence);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var ack = await connection.InvokeAsync<HeartbeatAckDto>("SendHeartbeat", heartbeat, timeout.Token);
            return IsAcceptedHeartbeat(heartbeat.SequenceNumber, ack);
        }
        finally { _heartbeatGate.Release(); }
    }

    internal static bool IsAcceptedHeartbeat(long sequence, HeartbeatAckDto? ack) =>
        ack is { Accepted: true } && ack.SequenceNumber == sequence;

    private async Task RunCompanionWatchdogAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (MaintenanceAccess.IsEnforcementEnabled())
                    _sessionLauncher?.EnsureCompanionRunning();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Companion watchdog iteration error.");
            }

            try
            {
                await Task.Delay(5000, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task CleanupAsync()
    {
        _ipcServer.Stop();
        if (_hubConnection != null)
        {
            try
            {
                await _hubConnection.StopAsync();
                await _hubConnection.DisposeAsync();
            }
            catch { }
            _hubConnection = null;
        }
    }
}
