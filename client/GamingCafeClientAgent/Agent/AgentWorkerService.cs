using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR;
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

    private readonly SemaphoreSlim _connectionStatusGate = new(1);
    private AgentBackendConnectionState? _backendConnectionState;
    private HubConnection? _hubConnection;
    private string? _currentJwtToken;
    private DateTimeOffset? _lastMaintenanceNotificationAt;
    private DateTime _tokenExpiresAtUtc = DateTime.MinValue;
    private DeviceEnrollmentSnapshot _enrollment = new(null, null, false);
    private Guid _activeSessionId = Guid.Empty;
    private string _activeSessionStatus = "NONE";
    private DateTime? _activeSessionEndUtc;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private long _sessionEventVersion;
    private readonly HashSet<Guid> _endedSessions = new();
    private readonly Queue<Guid> _endedSessionOrder = new();
    private readonly SemaphoreSlim _heartbeatGate = new(1, 1);
    private string? _heartbeatConnectionId;
    private long _heartbeatSequence;

    public const string AgentVersion = "1.0.1";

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
            var connection = _hubConnection;
            if (connection?.State == HubConnectionState.Connected && _activeSessionId != Guid.Empty)
            {
                _logger.LogInformation("Forwarding customer extension request (+{Mins}m) to backend...", additionalMinutes);
                await connection.InvokeAsync("RequestSessionExtension", new ClientExtensionRequestDto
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
        await PublishConnectionStatusAsync(null, AgentBackendConnectionState.Unavailable);
        await _ipcServer.BroadcastMessageAsync(DeviceEnrollmentSnapshot.MessageType, _enrollment);
        if (_sessionLauncher != null && _maintenance != null)
            _ = Task.Run(() => RunCompanionWatchdogAsync(stoppingToken), stoppingToken);

        _logger.LogInformation("Local Device Identity initialized: Code = {DeviceCode}, Thumbprint = {Thumbprint}",
            _identityManager.Identity.DeviceCode, _identityManager.Identity.CertificateThumbprint);

        try
        {
            await RunAgentLoopAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            await CleanupAsync();
        }

        _logger.LogInformation("Gaming Cafe Client Agent Service stopped.");
    }

    private async Task RunAgentLoopAsync(CancellationToken stoppingToken)
    {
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
                        await PublishConnectionStatusAsync(null, AgentBackendConnectionState.Disconnected);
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
                    await PublishConnectionStatusAsync(_hubConnection, AgentBackendConnectionState.Disconnected);
                    await Task.Delay(5000, stoppingToken);
                    continue;
                }

                // Connect to SignalR
                await EnsureSignalRConnectedAsync(stoppingToken);
                retrySeconds = 1;

                // Heartbeat & Telemetry reporting loop
                await RunHeartbeatLoopAsync(backendDeviceId, stoppingToken);
                if (!stoppingToken.IsCancellationRequested)
                {
                    await RetireConnectionAsync();
                    await PublishConnectionStatusAsync(null, AgentBackendConnectionState.Disconnected);
                    _currentJwtToken = null;
                    await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(500, 1501)), stoppingToken);
                }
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

            var snapshot = status is null
                ? _enrollment with { IsAvailable = false }
                : new DeviceEnrollmentSnapshot(status.RegistrationStatus, status.CredentialStatus, true);

            if (status != null && snapshot.IsAuthorizationDenied)
            {
                _currentJwtToken = null;
                _tokenExpiresAtUtc = DateTime.MinValue;
                _activeSessionId = Guid.Empty;
                await RetireConnectionAsync();
                await PublishConnectionStatusAsync(null, AgentBackendConnectionState.Disconnected);
            }

            if (snapshot != _enrollment)
            {
                _enrollment = snapshot;
                await _ipcServer.BroadcastMessageAsync(DeviceEnrollmentSnapshot.MessageType, snapshot);
            }

            if (status != null)
            {
                if (snapshot.IsAuthorized)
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
                    _logger.LogWarning("Device enrollment was {Status}. Checking again in 30 seconds.", status.RegistrationStatus);
                    await Task.Delay(30000, ct);
                    continue;
                }

                _logger.LogInformation("Device enrollment status: {Status}. Waiting for Admin Approval...", status.RegistrationStatus);
            }
            else
            {
                _logger.LogWarning("Unable to contact backend to verify approval status.");
                await PublishConnectionStatusAsync(_hubConnection, AgentBackendConnectionState.Disconnected);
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

        await RetireConnectionAsync();

        var connection = new HubConnectionBuilder()
            .WithUrl(_configStore.Config.HubUrl, options =>
            {
                options.AccessTokenProvider = () => Task.FromResult(_currentJwtToken);
            })
            .Build();

        _hubConnection = connection;

        // Register handlers for server-dispatched commands
        connection.On<DeviceCommandDto>("ReceiveCommand", async cmd =>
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
                var result = new CommandAckDto { CommandId = cmd.CommandId, DeviceId = cmd.DeviceId, ExecutedAtUtc = DateTime.UtcNow,
                    ResultPayload = BuildStatusObservation(cmd.DeviceId, connection) };
                try
                {
                    bool accepted = await SendHeartbeatAsync(connection, cmd.DeviceId, ct);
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
            try
            {
                if (connection.State == HubConnectionState.Connected)
                {
                    await connection.InvokeAsync("AcknowledgeCommand", ack);
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "SignalR acknowledgement failed for {CommandId}", cmd.CommandId);
            }

            try
            {
                if (_currentJwtToken is { } token && await _apiClient.AcknowledgeCommandAsync(ack, token, ct))
                    return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "HTTP acknowledgement failed for {CommandId}", cmd.CommandId);
            }

            _logger.LogWarning("Acknowledgement could not be delivered for {CommandId}", cmd.CommandId);
        });

        // Gaming Session lifecycle notifications
        connection.On<ClientSessionNotificationDto>("SessionCreated", session => HandleSessionEventAsync(async () =>
        {
            if (!ShouldApplySessionNotification(_activeSessionId, _configStore.Config.BackendDeviceId, session) || _endedSessions.Contains(session.SessionId)) return;
            _activeSessionId = session.SessionId;
            UpdateSessionObservation(session);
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

        connection.On<ClientSessionNotificationDto>("SessionStarted", session => HandleSessionEventAsync(async () =>
        {
            if (!ShouldApplySessionNotification(_activeSessionId, _configStore.Config.BackendDeviceId, session) || _endedSessions.Contains(session.SessionId)) return;
            _activeSessionId = session.SessionId;
            UpdateSessionObservation(session);
            _logger.LogInformation("Gaming Session Started! Customer: {Customer}, Duration: {Minutes}m",
                session.CustomerName, session.AllocatedDurationMinutes);
            await _ipcServer.BroadcastMessageAsync("UNLOCK", new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId,
                CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds,
                AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus,
                MayClearAdministrativeLock = true
            });
        }));

        connection.On<ClientSessionNotificationDto>("SessionUpdated", session => HandleSessionEventAsync(async () =>
        {
            if (!ShouldApplySessionNotification(_activeSessionId, _configStore.Config.BackendDeviceId, session) || _endedSessions.Contains(session.SessionId)) return;
            _activeSessionId = session.SessionId;
            UpdateSessionObservation(session);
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

        connection.On<ClientSessionNotificationDto>("SessionPaused", session => HandleSessionEventAsync(async () =>
        {
            if (!ShouldApplySessionNotification(_activeSessionId, _configStore.Config.BackendDeviceId, session) || _endedSessions.Contains(session.SessionId)) return;
            _activeSessionId = session.SessionId;
            UpdateSessionObservation(session);
            _logger.LogInformation("Gaming Session Paused.");
            await _ipcServer.BroadcastMessageAsync("PAUSE", new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId,
                CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds,
                AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus,
                MayClearAdministrativeLock = true
            });
        }));

        connection.On<ClientSessionNotificationDto>("SessionResumed", session => HandleSessionEventAsync(async () =>
        {
            if (!ShouldApplySessionNotification(_activeSessionId, _configStore.Config.BackendDeviceId, session) || _endedSessions.Contains(session.SessionId)) return;
            _activeSessionId = session.SessionId;
            UpdateSessionObservation(session);
            _logger.LogInformation("Gaming Session Resumed.");
            await _ipcServer.BroadcastMessageAsync("RESUME", new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId,
                CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds,
                AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus,
                MayClearAdministrativeLock = true
            });
        }));

        connection.On<ClientSessionEndedNotificationDto>("SessionExpired", session => HandleSessionEventAsync(async () =>
        {
            if (!ShouldApplySessionEnd(_activeSessionId, _configStore.Config.BackendDeviceId, session)) return;
            RememberEndedSession(session.SessionId);
            _activeSessionId = Guid.Empty;
            _activeSessionStatus = "EXPIRED";
            _activeSessionEndUtc = null;
            _logger.LogInformation("Gaming Session Expired! Locking station.");
            await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = session.Reason });
        }));

        connection.On<ClientSessionEndedNotificationDto>("SessionEnded", session => HandleSessionEventAsync(async () =>
        {
            if (!ShouldApplySessionEnd(_activeSessionId, _configStore.Config.BackendDeviceId, session)) return;
            RememberEndedSession(session.SessionId);
            _activeSessionId = Guid.Empty;
            _activeSessionStatus = "ENDED";
            _activeSessionEndUtc = null;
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

        connection.On<System.Text.Json.JsonElement>("PlayerMessage", payload => HandleSessionEventAsync(async () =>
        {
            string message = payload.TryGetProperty("message", out var msgProp) ? (msgProp.GetString() ?? string.Empty) : string.Empty;
            if (!string.IsNullOrWhiteSpace(message))
            {
                _logger.LogInformation("Forwarding admin PlayerMessage to LockScreen companion.");
                await _ipcServer.BroadcastMessageAsync("PLAYER_MESSAGE", new { message });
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

        async Task<bool> SendRequestedHeartbeatAsync()
        {
            if (_configStore.Config.BackendDeviceId is not Guid deviceId ||
                connection.State != HubConnectionState.Connected)
                return false;

            return await SendHeartbeatAsync(connection, deviceId, ct);
        }

        connection.On("RequestHeartbeat", async () =>
        {
            if (!await SendRequestedHeartbeatAsync())
                _logger.LogWarning("Server rejected requested heartbeat.");
        });

        connection.Reconnecting += _ => PublishConnectionStatusAsync(connection);
        connection.Closed += error =>
        {
            if (_maintenance is { } maintenance) maintenance.AdminLinkConnected = false;
            _logger.LogWarning("SignalR connection closed: {Error}", error?.Message);
            return PublishConnectionStatusAsync(connection);
        };
        connection.Reconnected += connectionId =>
        {
            _logger.LogInformation("SignalR reconnected! ConnectionId: {Id}", connectionId);
            return PublishConnectionStatusAsync(connection);
        };
        _hubConnection.Reconnecting += _ =>
        {
            if (_maintenance is { } maintenance) maintenance.AdminLinkConnected = false;
            return Task.CompletedTask;
        };

        await PublishConnectionStatusAsync(connection, AgentBackendConnectionState.Connecting);
        try
        {
            await connection.StartAsync(ct);
        }
        catch
        {
            await PublishConnectionStatusAsync(connection);
            throw;
        }
        await PublishConnectionStatusAsync(connection);
        _logger.LogInformation("SignalR connected to {HubUrl}! State: ONLINE.", _configStore.Config.HubUrl);
        await RecoverSessionAsync(connection, ct);
        await RequestCommandReplayAsync(connection, ct);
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
                _activeSessionStatus = session?.SessionStatus ?? "NONE";
                _activeSessionEndUtc = null;
                await _ipcServer.BroadcastMessageAsync(action, new { reason = "No active session" });
                return;
            }

            _activeSessionId = session!.SessionId;
            UpdateSessionObservation(session);
            await _ipcServer.BroadcastMessageAsync(action, new LockScreenTimeSyncPayload
            {
                SessionId = session.SessionId, CustomerName = session.CustomerName,
                RemainingSeconds = session.RemainingSeconds, AllocatedDurationMinutes = session.AllocatedDurationMinutes,
                SessionStatus = session.SessionStatus,
                MayClearAdministrativeLock = action is "UNLOCK" or "RESUME"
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
                    // A transport interruption must not terminate an already
                    // trusted paid session. Do not reuse this path for an
                    // explicit authorization or identity error.
                    var transportFailure = connection.State != HubConnectionState.Connected &&
                        ex is not HubException;
                    if (!transportFailure || !await _ipcServer.HasTrustedSessionAsync(_activeSessionId, ct))
                    {
                        _activeSessionId = Guid.Empty;
                        await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = "Session state unavailable" });
                    }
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

    private void RememberEndedSession(Guid sessionId)
    {
        if (!_endedSessions.Add(sessionId)) return;
        _endedSessionOrder.Enqueue(sessionId);
        if (_endedSessionOrder.Count > 256) _endedSessions.Remove(_endedSessionOrder.Dequeue());
    }

    public static string GetRecoveryAction(ClientSessionNotificationDto? session) => session?.SessionStatus switch
    {
        SessionStatuses.Active when session.RemainingSeconds > 0 => "UNLOCK",
        SessionStatuses.Paused => "PAUSE",
        _ => "LOCK"
    };

    internal static bool ShouldApplySessionEnd(Guid currentSessionId, Guid? configuredDeviceId, ClientSessionEndedNotificationDto? notification) =>
        notification != null && configuredDeviceId is Guid deviceId && deviceId != Guid.Empty &&
        notification.DeviceId == deviceId && notification.SessionId != Guid.Empty &&
        (currentSessionId == Guid.Empty || notification.SessionId == currentSessionId);

    internal static bool ShouldApplySessionNotification(Guid currentSessionId, Guid? configuredDeviceId, ClientSessionNotificationDto? notification) =>
        notification != null && configuredDeviceId is Guid deviceId && deviceId != Guid.Empty &&
        notification.DeviceId == deviceId && notification.SessionId != Guid.Empty &&
        (currentSessionId == Guid.Empty || notification.SessionId == currentSessionId);

    private async Task PublishConnectionStatusAsync(HubConnection? source, AgentBackendConnectionState? state = null)
    {
        await _connectionStatusGate.WaitAsync();
        try
        {
            if (!ReferenceEquals(source, _hubConnection)) return;
            var current = state ?? source?.State switch
            {
                HubConnectionState.Connecting => AgentBackendConnectionState.Connecting,
                HubConnectionState.Connected => AgentBackendConnectionState.Connected,
                HubConnectionState.Reconnecting => AgentBackendConnectionState.Reconnecting,
                _ => AgentBackendConnectionState.Disconnected
            };
            if (current == _backendConnectionState) return;

            await _ipcServer.BroadcastMessageAsync(AgentBackendConnectionSnapshot.MessageType,
                new AgentBackendConnectionSnapshot(current));
            _backendConnectionState = current;
        }
        finally
        {
            _connectionStatusGate.Release();
        }
    }

    private async Task RetireConnectionAsync()
    {
        HubConnection? connection;
        await _connectionStatusGate.WaitAsync();
        try
        {
            connection = _hubConnection;
            _hubConnection = null;
        }
        finally
        {
            _connectionStatusGate.Release();
        }

        if (connection != null) await connection.DisposeAsync();
    }

    private async Task RunHeartbeatLoopAsync(Guid backendDeviceId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _hubConnection?.State is HubConnectionState.Connected or HubConnectionState.Reconnecting)
        {
            if (_hubConnection.State == HubConnectionState.Reconnecting)
            {
                await Task.Delay(250, ct);
                continue;
            }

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
                if (_hubConnection.State == HubConnectionState.Connected) break;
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
            if (IsAcceptedHeartbeat(heartbeat.SequenceNumber, ack))
            {
                try { await connection.InvokeAsync("ReportKioskState", _ipcServer.GetObservation().State, timeout.Token); }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                { _logger.LogWarning("Unable to report current LockScreen observation: {ErrorType}", ex.GetType().Name); }
            }
            return IsAcceptedHeartbeat(heartbeat.SequenceNumber, ack);
        }
        finally { _heartbeatGate.Release(); }
    }

    internal static bool IsAcceptedHeartbeat(long sequence, HeartbeatAckDto? ack) =>
        ack is { Accepted: true } && ack.SequenceNumber == sequence;

    private void UpdateSessionObservation(ClientSessionNotificationDto session)
    {
        _activeSessionStatus = string.IsNullOrWhiteSpace(session.SessionStatus) ? "UNKNOWN" : session.SessionStatus;
        _activeSessionEndUtc = session.EndTimeUtc;
    }

    private string BuildStatusObservation(Guid deviceId, HubConnection connection)
    {
        var lockScreen = _ipcServer.GetObservation();
        var remaining = _activeSessionEndUtc is DateTime end && _activeSessionStatus == "ACTIVE"
            ? Math.Max(0, (int)(end - DateTime.UtcNow).TotalSeconds) : 0;
        var capabilities = _commandExecutor.GetPowerCapabilities();
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            deviceId,
            observationTimestampUtc = DateTime.UtcNow,
            observationState = "CURRENT",
            lockScreen = new { state = lockScreen.State, lockScreen.AdministrativeLock, lockScreen.CompanionConnected, lockScreen.ObservedAtUtc },
            session = new { sessionId = _activeSessionId == Guid.Empty ? (Guid?)null : _activeSessionId, state = _activeSessionStatus,
                remainingEntitlementSeconds = remaining },
            connection = new { state = connection.State.ToString(), connected = connection.State == HubConnectionState.Connected },
            windowsPowerCapabilities = new { capabilities.SleepAvailable, capabilities.HibernateAvailable }
        });
    }

    private async Task RunCompanionWatchdogAsync(CancellationToken ct)
    {
        var policy = new LockScreen.UiWatchdogPolicy();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (MaintenanceAccess.IsEnforcementEnabled() && _sessionLauncher != null)
                {
                    _sessionLauncher.EnsureCompanionRunning();
                    var processId = _ipcServer.GetConnectedCompanionProcessId();
                    var result = await _ipcServer.ProbeUiAsync(TimeSpan.FromSeconds(3), ct);
                    if (policy.ShouldRestart(result, Environment.TickCount64) && processId is int pid &&
                        _ipcServer.GetConnectedCompanionProcessId() == pid)
                    {
                        _logger.LogWarning("LockScreen dispatcher did not respond; enforcement remains unknown while recovery is attempted.");
                        if (_sessionLauncher.StopUnresponsiveCompanion(pid))
                            _sessionLauncher.EnsureCompanionRunning();
                    }
                }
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
        try { await RetireConnectionAsync(); }
        catch (Exception ex) { _logger.LogDebug(ex, "Failed to dispose the Agent hub during shutdown."); }
    }
}
