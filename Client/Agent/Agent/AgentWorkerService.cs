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
    private readonly IDeviceEnrollmentService _enrollmentService;
    private readonly IDeviceAuthenticationService _authService;
    private readonly IHeartbeatService _heartbeatService;

    private readonly Commands.IGameCatalogStore? _gameCatalogStore;
    private readonly Commands.ICommandRouterService? _commandRouterService;
    private readonly ISessionSyncService _sessionSyncService = new SessionSyncService();
    private readonly SemaphoreSlim _connectionStatusGate = new(1);
    private AgentBackendConnectionState? _backendConnectionState;
    private HubConnection? _hubConnection;
    // Optional connection factory is set only by in-process integration tests.
    private Func<HubConnection>? _connectionFactory = null;
    private readonly Updates.UpdateProgress? _updateProgress;
    private readonly Updates.UpdateResumeService? _updateResume;
    private Func<OrderedSessionSnapshotDto, CancellationToken, Task>? _snapshotReceived = null;
    private string? _currentJwtToken;
    private readonly GamingCafe.ClientAgent.Communication.CustomerPortalRelay _customerRelay;
    private readonly TimerSettingsSync _timerSettings;
    private DateTime _nextGameCatalogRefreshUtc = DateTime.MinValue;
    private DateTimeOffset? _lastMaintenanceNotificationAt;
    private DateTime _tokenExpiresAtUtc = DateTime.MinValue;
    private DeviceEnrollmentSnapshot _enrollment = new(null, null, false);
    private Guid _activeSessionId = Guid.Empty;
    private string _activeSessionStatus = "NONE";
    private DateTime? _activeSessionEndUtc;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly SemaphoreSlim _orderedQueryGate = new(1, 1);
    private readonly LockScreen.SessionOrderingStore _orderingStore;
    private LockScreen.SessionOrderingStore.Snapshot? _ordering;
    private bool _orderingLoaded;
    private long _sessionEventVersion;
    private readonly HashSet<Guid> _endedSessions = new();
    private readonly Queue<Guid> _endedSessionOrder = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Task, byte> _inFlightHubHandlers = new();
    private CancellationTokenSource? _companionWatchdogCancellation;
    private Task? _companionWatchdogTask;

    private void TrackHubHandler(Task task)
    {
        if (task.IsCompleted) return;
        _inFlightHubHandlers.TryAdd(task, 0);
        _ = task.ContinueWith(t => _inFlightHubHandlers.TryRemove(t, out _),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>The Client release version (Client\Directory.Build.props), reported in heartbeats and registration.</summary>
    public static readonly string AgentVersion =
        (typeof(AgentWorkerService).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0.0.0")
        .Split('+')[0];

    public AgentWorkerService(
        IAgentConfigurationStore configStore,
        IDeviceIdentityManager identityManager,
        IApiClient apiClient,
        IHardwareMonitor hardwareMonitor,
        ICommandExecutor commandExecutor,
        LockScreen.ILockScreenIpcServer ipcServer,
        ILogger<AgentWorkerService> logger,
        LockScreen.IInteractiveSessionLauncher? sessionLauncher = null,
        CommandJournal? commandJournal = null, MaintenanceAccess? maintenance = null,
        string? orderingStoreDirectory = null,
        IDeviceEnrollmentService? enrollmentService = null,
        IDeviceAuthenticationService? authenticationService = null,
        IHeartbeatService? heartbeatService = null,
        Commands.IGameCatalogStore? gameCatalogStore = null,
        Commands.ICommandRouterService? commandRouterService = null,
        ISessionSyncService? sessionSyncService = null,
        Updates.UpdateProgress? updateProgress = null,
        Updates.UpdateResumeService? updateResume = null)
    {
        _updateProgress = updateProgress;
        _updateResume = updateResume;
        if (updateResume is not null) updateResume.Resolved += DeliverResolvedUpdateAsync;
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
        _enrollmentService = enrollmentService ?? new DeviceEnrollmentService(
            configStore, identityManager, apiClient, hardwareMonitor, ipcServer,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DeviceEnrollmentService>.Instance);
        _authService = authenticationService ?? new DeviceAuthenticationService(
            configStore, identityManager, apiClient,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DeviceAuthenticationService>.Instance);
        _heartbeatService = heartbeatService ?? new HeartbeatService(
            hardwareMonitor, ipcServer,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<HeartbeatService>.Instance);
        _gameCatalogStore = gameCatalogStore;
        _commandRouterService = commandRouterService;
        if (sessionSyncService != null) _sessionSyncService = sessionSyncService;
        var stateDirectory = orderingStoreDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
        _orderingStore = new LockScreen.SessionOrderingStore(stateDirectory);
        _timerSettings = new TimerSettingsSync(apiClient, (type, payload) => _ipcServer.BroadcastMessageAsync(type, payload), stateDirectory, logger);

        _ipcServer.OnExtensionRequested += HandleExtensionRequestAsync;
        _customerRelay = new GamingCafe.ClientAgent.Communication.CustomerPortalRelay(_apiClient, () => _currentJwtToken);
        _ipcServer.OnCustomerRequest += HandleCustomerRequestAsync;
        _ipcServer.OnReconnectRequested += HandleRecoveryReconnectAsync;
    }

    private async Task HandleRecoveryReconnectAsync()
    {
        try
        {
            await _configStore.LoadAsync();
            _nextGameCatalogRefreshUtc = DateTime.MinValue;
            await RetireConnectionAsync();
            _logger.LogInformation("Recovery reconnect triggered; reloaded endpoint {Url}.", _configStore.Config.ServerBaseUrl);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Recovery reconnect handling encountered an error.");
        }
    }

    /// <summary>Customer sign-in from the Lock Screen, relayed with this station's device token (allowlisted operations only).</summary>
    private async Task HandleCustomerRequestAsync(Guid requestId, string? operation, string? body)
    {
        var result = await _customerRelay.HandleAsync(operation, body);
        await _ipcServer.BroadcastMessageAsync("CUSTOMER_RESULT", new { requestId, status = result.Status, body = result.BodyJson });
    }

    private async Task HandleExtensionRequestAsync(int additionalMinutes)
    {
        // The customer always gets an answer. Previously a request without an active session or server connection was
        // dropped silently while the Lock Screen said it had been sent to the counter.
        var sessionId = _activeSessionId;
        string status = ExtensionNotSent;
        string reason;
        try
        {
            var connection = _hubConnection;
            if (sessionId == Guid.Empty)
                reason = "there is no active session to extend (an expired session must be renewed at the counter)";
            else if (connection?.State != HubConnectionState.Connected)
                reason = "the station is not connected to the server";
            else
            {
                _logger.LogInformation("Forwarding customer extension request (+{Mins}m) for session {SessionId} to the server.", additionalMinutes, sessionId);
                await connection.InvokeAsync("RequestSessionExtension", new ClientExtensionRequestDto
                {
                    SessionId = sessionId,
                    AdditionalMinutes = additionalMinutes
                });
                status = ExtensionRequested;
                reason = "sent";
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error forwarding extension request (+{Mins}m) to backend.", additionalMinutes);
            reason = "the server did not accept the request";
        }
        if (status != ExtensionRequested)
            _logger.LogWarning("Customer extension request (+{Mins}m) was not sent: {Reason}.", additionalMinutes, reason);
        try
        {
            await _ipcServer.BroadcastMessageAsync("EXTENSION_RESULT", new ExtensionReviewNotificationDto
            {
                SessionId = sessionId,
                DeviceId = _configStore.Config.BackendDeviceId ?? Guid.Empty,
                Status = status,
                AdditionalMinutes = additionalMinutes
            });
        }
        catch (Exception ex) { _logger.LogDebug(ex, "Could not report the extension request outcome to the Lock Screen."); }
    }

    internal const string ExtensionRequested = "REQUESTED";
    internal const string ExtensionNotSent = "NOT_SENT";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _timerSettings.PublishCachedAsync();
            await RunAgentAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // The host stops after a worker failure. Exit non-zero so Windows service recovery restarts the agent;
            // otherwise the process ends with code 0 and the Service Control Manager treats it as a clean stop.
            _logger.LogCritical(ex, "Client Agent worker failed and the service will stop for recovery.");
            Environment.ExitCode = 1;
            throw;
        }
    }

    // How often a damaged agent_config.json or device identity is re-read while the
    // workstation stays locked in degraded mode.
    internal TimeSpan StartupRepairInterval { get; set; } = TimeSpan.FromSeconds(5);

    // Evaluates the persisted kiosk state for the companion watchdog. Replaceable so the
    // supervision loop can be driven by real files in an isolated directory in tests.
    internal Func<EnforcementDecision> EnforcementProvider { get; set; } = MaintenanceAccess.EvaluateEnforcement;
    internal Func<bool> SetupCompanionProvider { get; set; } = MaintenanceAccess.ShouldKeepSetupCompanionRunning;
    internal Func<bool> StagedLaunchProvider { get; set; } = MaintenanceAccess.ConsumeStagedLaunchRequest;

    private async Task RunAgentAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Gaming Cafe Client Agent Service starting (v{Version})...", AgentVersion);

        try
        {
            // FAIL-CLOSED STARTUP (AF01). The kiosk overlay is owned by the LockScreen
            // companion and only this service launches and supervises it. The local IPC
            // server and the companion watchdog therefore start BEFORE anything that can
            // fail (agent_config.json, device identity, network). A damaged configuration
            // or identity can no longer end or idle the service while the desktop is open.
            _ipcServer.Start();
            if (_sessionLauncher != null && _maintenance != null)
            {
                _companionWatchdogCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                _companionWatchdogTask = RunCompanionWatchdogAsync(_companionWatchdogCancellation.Token);
            }
            await PublishConnectionStatusAsync(null, AgentBackendConnectionState.Unavailable);
            await _ipcServer.BroadcastMessageAsync(DeviceEnrollmentSnapshot.MessageType, _enrollment);

            if (!await InitializeConfigurationAndIdentityAsync(stoppingToken))
                return;

            _logger.LogInformation("Local Device Identity initialized: Code = {DeviceCode}, Thumbprint = {Thumbprint}",
                _identityManager.Identity.DeviceCode, _identityManager.Identity.CertificateThumbprint);

            await RunAgentLoopAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            await CleanupAsync();
        }

        _logger.LogInformation("Gaming Cafe Client Agent Service stopped.");
    }

    /// <summary>
    /// Loads the configuration and device identity. A failure is never fatal: the
    /// service stays up in a degraded, locked state (the companion is already
    /// supervised), tells the LockScreen that recovery is required, and re-checks
    /// until an administrator has repaired the fault. Nothing is regenerated or
    /// overwritten while degraded, so existing identity material is preserved.
    /// </summary>
    /// <returns><c>true</c> when ready to run; <c>false</c> when the service is stopping.</returns>
    private async Task<bool> InitializeConfigurationAndIdentityAsync(CancellationToken ct)
    {
        string? reported = null;
        var recoveryAnnounced = false;
        while (!ct.IsCancellationRequested)
        {
            string? fault = null;
            try
            {
                await _configStore.LoadAsync();
                try
                {
                    await _identityManager.InitializeAsync(allowNewIdentity: !_configStore.Config.BackendDeviceId.HasValue);
                }
                catch (InvalidDataException ex)
                {
                    fault = $"RE_ENROLLMENT_REQUIRED: {ex.Message}";
                }
                if (fault == null)
                {
                    if (recoveryAnnounced)
                        await _ipcServer.BroadcastMessageAsync("RECOVERY_STATUS", new { recoveryRequired = false });
                    if (reported != null)
                        _logger.LogWarning("The startup fault was repaired; leaving degraded mode.");
                    return true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                fault = ex is InvalidOperationException or UnauthorizedAccessException or IOException
                    ? $"STARTUP_STATE_UNUSABLE: {ex.Message}"
                    : $"STARTUP_STATE_UNUSABLE ({ex.GetType().Name}): {ex.Message}";
            }

            if (!string.Equals(reported, fault, StringComparison.Ordinal))
            {
                reported = fault;
                _logger.LogError("{Fault} The workstation stays locked (fail-closed) and the Agent re-checks every {Seconds}s. " +
                    "Existing identity and configuration are preserved; follow supervised re-enrollment or repair the file.",
                    fault, (int)StartupRepairInterval.TotalSeconds);
            }
            try
            {
                await _ipcServer.BroadcastMessageAsync("RECOVERY_STATUS", new { recoveryRequired = true });
                recoveryAnnounced = true;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Could not announce recovery status while degraded.");
            }

            try { await Task.Delay(StartupRepairInterval, ct); }
            catch (OperationCanceledException) { return false; }
        }
        return false;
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

                await _authService.TryRenewCredentialIfNeededAsync(backendDeviceId, stoppingToken);
                _currentJwtToken = _authService.CurrentToken;
                _tokenExpiresAtUtc = _authService.TokenExpiresAtUtc;

                await RefreshGameCatalogAsync(stoppingToken);

                // Connect to SignalR
                await EnsureSignalRConnectedAsync(stoppingToken);
                retrySeconds = 1;

                // Heartbeat & Telemetry reporting loop
                await RunHeartbeatLoopAsync(backendDeviceId, stoppingToken);
                if (!stoppingToken.IsCancellationRequested)
                {
                    await RetireConnectionAsync();
                    await PublishConnectionStatusAsync(null, AgentBackendConnectionState.Disconnected);
                    _authService.ClearToken();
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
                var summary = ServerTlsDiagnostics.TranslateConnectionException(ex);
                _logger.LogError(ex, "Agent loop connection issue ({Summary}). Backing off...", summary);
                _authService.ClearToken();
                _currentJwtToken = null;
                var delayMs = Random.Shared.Next(retrySeconds * 500, retrySeconds * 1000 + 1);
                retrySeconds = Math.Min(retrySeconds * 2, 10);
                await Task.Delay(delayMs, stoppingToken);
            }
        }
    }

    private Task<bool> TryRegisterAsync(CancellationToken ct) =>
        _enrollmentService.TryRegisterAsync(AgentVersion, ct);

    private async Task<bool> EnsureApprovedAsync(Guid backendDeviceId, CancellationToken ct)
    {
        var approved = await _enrollmentService.EnsureApprovedAsync(backendDeviceId, async () =>
        {
            _authService.ClearToken();
            _currentJwtToken = null;
            _tokenExpiresAtUtc = DateTime.MinValue;
            _activeSessionId = Guid.Empty;
            await RetireConnectionAsync();
            await PublishConnectionStatusAsync(null, AgentBackendConnectionState.Disconnected);
        }, ct, AgentVersion);
        _enrollment = _enrollmentService.CurrentEnrollment;
        return approved;
    }

    private async Task<bool> EnsureAuthenticatedAsync(Guid backendDeviceId, CancellationToken ct)
    {
        var ok = await _authService.EnsureAuthenticatedAsync(backendDeviceId, ct);
        _currentJwtToken = _authService.CurrentToken;
        _tokenExpiresAtUtc = _authService.TokenExpiresAtUtc;
        return ok;
    }

    // The server drops a client that is silent for 15 s. Heartbeats normally cover that, but their interval is
    // configurable, so the keep-alive ping itself stays well inside the limit (the Admin dashboard uses the same value).
    internal static HubConnection BuildHubConnection(string hubUrl, Func<Task<string?>> accessToken) =>
        new HubConnectionBuilder()
            .WithUrl(hubUrl, options =>
            {
                options.AccessTokenProvider = accessToken;
                // IPv4-first connection (see LanConnector); certificate validation is unchanged.
                options.HttpMessageHandlerFactory = _ => LanConnector.CreateHandler();
            })
            .WithKeepAliveInterval(TimeSpan.FromSeconds(5))
            .Build();

    private async Task EnsureSignalRConnectedAsync(CancellationToken ct)
    {
        if (_hubConnection != null && _hubConnection.State == HubConnectionState.Connected)
            return;

        await RetireConnectionAsync();

        var connection = _connectionFactory?.Invoke() ??
            BuildHubConnection(_configStore.Config.HubUrl, () => Task.FromResult(_currentJwtToken));

        _hubConnection = connection;

        async Task<bool> DeliverAckAsync(HubConnection activeConnection, CommandAckDto ack)
        {
            try
            {
                if (activeConnection.State == HubConnectionState.Connected)
                {
                    var accepted = await activeConnection.InvokeAsync<bool?>("AcknowledgeCommand", ack, ct);
                    if (accepted.HasValue)
                    {
                        if (ack.Status != "ACKNOWLEDGED")
                        {
                            if (accepted.Value)
                                await _commandJournal.MarkAcknowledgedAsync(ack.CommandId);
                            else
                                await _commandJournal.MarkRejectedAsync(ack.CommandId);
                        }
                        return accepted.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "SignalR acknowledgement failed for {CommandId}", ack.CommandId);
            }

            try
            {
                if (_currentJwtToken is { } token && await _apiClient.AcknowledgeCommandAsync(ack, token, ct))
                {
                    if (ack.Status != "ACKNOWLEDGED")
                        await _commandJournal.MarkAcknowledgedAsync(ack.CommandId);
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "HTTP acknowledgement failed for {CommandId}", ack.CommandId);
            }

            _logger.LogWarning("Acknowledgement could not be delivered for {CommandId}", ack.CommandId);
            return false;
        }

        // Register handlers for server-dispatched commands
        async Task HandleCommandAsync(DeviceCommandDto cmd, Func<Task<CommandAckDto>> execute)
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
                    await DeliverAckAsync(connection, new CommandAckDto
                    {
                        CommandId = cmd.CommandId,
                        DeviceId = cmd.DeviceId,
                        Status = "ACKNOWLEDGED"
                    });
                    return await execute();
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Command journal failed; command {CommandId} will not be executed or acknowledged.", cmd.CommandId);
                return;
            }
            ack.ObservationEpoch ??= connection.ConnectionId;
            await DeliverAckAsync(connection, ack);
        }

        async Task<CommandAckDto> ExecuteOrdinaryCommandAsync(DeviceCommandDto cmd)
        {
            if (!string.Equals(cmd.CommandType, CommandTypes.GetStatus, StringComparison.OrdinalIgnoreCase))
                return await _commandExecutor.ExecuteCommandAsync(cmd);
            var lockObservation = _ipcServer.GetObservation();
            var result = new CommandAckDto
            {
                CommandId = cmd.CommandId,
                DeviceId = cmd.DeviceId,
                ObservedKioskState = lockObservation.State,
                ObservedAtUtc = lockObservation.ObservedAtUtc,
                ExecutedAtUtc = DateTime.UtcNow,
                ResultPayload = BuildStatusObservation(cmd.DeviceId, connection)
            };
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
        }

        connection.On<DeviceCommandDto>("ReceiveCommand", cmd =>
        {
            var work = HandleReceiveCommandAsync(cmd);
            TrackHubHandler(work);
            return work;
        });

        async Task HandleReceiveCommandAsync(DeviceCommandDto cmd)
        {
            if (_configStore.Config.BackendDeviceId is not Guid deviceId || deviceId == Guid.Empty || cmd.DeviceId != deviceId)
            {
                _logger.LogWarning("Ignoring command {CommandId} for a different or unconfigured device.", cmd.CommandId);
                return;
            }
            if (!string.Equals(cmd.CommandType, CommandTypes.Unlock, StringComparison.OrdinalIgnoreCase))
            {
                await HandleCommandAsync(cmd, () => ExecuteOrdinaryCommandAsync(cmd));
                return;
            }
            // A customer who starts a session at this PC gets the UNLOCK command and the session notification at the same
            // moment. The command used to win the gate below, so the Lock Screen had no entitlement yet and rejected the
            // unlock ("A current entitled session ... required"), which cancelled and refunded the session. Publish the
            // authoritative session first. This must happen before the gate is taken: the session snapshot needs it too.
            await EnsureSessionEntitlementBeforeUnlockAsync(connection, ct);
            // Take the same gate before entering the journal for both lock
            // and unlock, so newer play can never be unlocked ahead of an
            // old completion lock that is already executing on this Agent.
            await _sessionGate.WaitAsync(ct);
            try { await HandleCommandAsync(cmd, () => ExecuteOrdinaryCommandAsync(cmd)); }
            finally { _sessionGate.Release(); }
        }

        connection.On<SessionCompletionLockDto>("ReceiveSessionCompletionLock", cmd =>
        {
            var work = HandleCompletionLockAsync(cmd);
            TrackHubHandler(work);
            return work;
        });

        async Task HandleCompletionLockAsync(SessionCompletionLockDto cmd)
        {
            var ack = await ExecuteCompletionLockAsync(connection, cmd, ct);
            if (ack != null)
                await DeliverAckAsync(connection, ack);
        }

        // Gaming Session lifecycle notifications
        connection.On<ClientSessionNotificationDto>("SessionCreated", session => ReconcileNotificationAsync(connection, session, ct));

        connection.On<ClientSessionNotificationDto>("SessionStarted", session => ReconcileNotificationAsync(connection, session, ct));

        connection.On<ClientSessionNotificationDto>("SessionUpdated", session => ReconcileNotificationAsync(connection, session, ct));

        connection.On<ClientSessionNotificationDto>("SessionPaused", session => ReconcileNotificationAsync(connection, session, ct));

        connection.On<ClientSessionNotificationDto>("SessionResumed", session => ReconcileNotificationAsync(connection, session, ct));

        connection.On<ClientSessionEndedNotificationDto>("SessionExpired", session => ReconcileEndedNotificationAsync(connection, session, ct));
        connection.On<ClientSessionEndedNotificationDto>("SessionEnded", session => ReconcileEndedNotificationAsync(connection, session, ct));

        _hubConnection.On<TimerSettingsDto>("TimerSettingsChanged", settings => HandleSessionEventAsync(() => _timerSettings.ApplyAsync(settings)));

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
                await _ipcServer.TryEnterRemoteMaintenanceAsync(reason);
            }
            else if (!isMaintenance && _activeSessionId == Guid.Empty)
            {
                await _ipcServer.ExitRemoteMaintenanceAsync(reason);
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
        _updateProgress?.Attach(connection);
        await RecoverSessionAsync(connection, ct);
        await ReplayPendingAcknowledgementsAsync(connection, ct);
        await RequestCommandReplayAsync(connection, ct);
    }

    /// <summary>Sends the outcome of a finished remote update as soon as it is recorded, without waiting for a reconnect.</summary>
    private async Task DeliverResolvedUpdateAsync()
    {
        var connection = _hubConnection;
        if (connection is null || connection.State != HubConnectionState.Connected) return;
        try { await ReplayPendingAcknowledgementsAsync(connection, CancellationToken.None); }
        catch (Exception ex) { _logger.LogWarning(ex, "The client update outcome will be sent when the connection is next checked."); }
    }

    internal async Task ReplayPendingAcknowledgementsAsync(HubConnection connection, CancellationToken ct)
    {
        if (_configStore.Config.BackendDeviceId is not Guid backendDeviceId || backendDeviceId == Guid.Empty)
            return;

        try
        {
            var pending = await _commandJournal.GetPendingAcknowledgementsAsync(backendDeviceId);
            foreach (var entry in pending)
            {
                if (ct.IsCancellationRequested || connection.State != HubConnectionState.Connected)
                    break;

                CommandAckDto? ack = entry.Result;
                if (entry.SessionId is Guid sessionId && sessionId != Guid.Empty && entry.DeviceRevision is long rev && rev > 0)
                {
                    var dto = new SessionCompletionLockDto
                    {
                        CommandId = entry.CommandId,
                        DeviceId = entry.DeviceId,
                        CommandType = entry.CommandType,
                        Reason = entry.Reason,
                        ExpiresAtUtc = entry.ExpiresAtUtc,
                        SessionId = sessionId,
                        DeviceRevision = rev,
                        SessionRevision = entry.SessionRevision
                    };
                    if (ack == null || ack.Status is "FAILED" or "UNKNOWN")
                    {
                        ack = await ExecuteCompletionLockAsync(connection, dto, ct);
                    }
                    else
                    {
                        // Re-verify against current authoritative snapshot before replaying a prior result.
                        ack = await RevalidateCompletionAckAsync(connection, dto, ack, ct);
                    }
                }
                else if (ack == null)
                {
                    // Non-completion interrupted command: ExecuteOnceAsync preserves UNKNOWN without re-execution.
                    ack = await _commandJournal.ExecuteOnceAsync(new DeviceCommandDto
                    {
                        CommandId = entry.CommandId, DeviceId = entry.DeviceId,
                        CommandType = entry.CommandType, Reason = entry.Reason, ExpiresAtUtc = entry.ExpiresAtUtc
                    }, () => Task.FromResult(new CommandAckDto
                    {
                        CommandId = entry.CommandId, DeviceId = entry.DeviceId, Status = "UNKNOWN"
                    }));
                }

                if (ack == null) continue;
                ack.ObservationEpoch ??= connection.ConnectionId;
                try
                {
                    var accepted = await connection.InvokeAsync<bool?>("AcknowledgeCommand", ack, ct);
                    if (accepted == true ||
                        (accepted == null && _currentJwtToken is { } fallbackToken &&
                         await _apiClient.AcknowledgeCommandAsync(ack, fallbackToken, ct)))
                        await _commandJournal.MarkAcknowledgedAsync(ack.CommandId);
                    else if (accepted == false)
                        await _commandJournal.MarkRejectedAsync(ack.CommandId);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _logger.LogDebug(ex, "Pending acknowledgement replay failed over SignalR for {CommandId}", ack.CommandId);
                    if (_currentJwtToken is { } token && await _apiClient.AcknowledgeCommandAsync(ack, token, ct))
                        await _commandJournal.MarkAcknowledgedAsync(ack.CommandId);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not replay pending command acknowledgements.");
        }
    }

    internal async Task<CommandAckDto?> ExecuteCompletionLockAsync(HubConnection connection, SessionCompletionLockDto cmd, CancellationToken ct)
    {
        if (cmd.CommandId == Guid.Empty || cmd.DeviceId != _configStore.Config.BackendDeviceId ||
            cmd.SessionId == Guid.Empty || cmd.CommandType != CommandTypes.Lock || cmd.DeviceRevision <= 0)
            return null;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await _orderedQueryGate.WaitAsync(timeout.Token);
            try
            {
                await _sessionGate.WaitAsync(timeout.Token);
                try
                {
                    if (!ReferenceEquals(connection, _hubConnection)) return null;
                    var preEventVersion = Interlocked.Read(ref _sessionEventVersion);
                    var snapshot = await connection.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", timeout.Token);
                    if (snapshot is null || snapshot.TemporarilyUnavailable || snapshot.DeviceId != cmd.DeviceId)
                        return null; // Retry later without journaling or locking.

                    var localId = _identityManager.Identity.LocalDeviceId;
                    if (localId == Guid.Empty) return null;
                    if (!_orderingLoaded)
                    {
                        _ordering = _orderingStore.Load(localId, cmd.DeviceId);
                        _orderingLoaded = true;
                    }

                    if (!IsOrderingCompatible(_ordering, snapshot))
                    {
                        return await _commandJournal.ExecuteCompletionLockOnceAsync(cmd, () => Task.FromResult(BuildCompletionAck(
                            cmd, connection.ConnectionId, "REJECTED",
                            _ipcServer.GetObservation(),
                            "Ordered snapshot rejected as older than the local ordering watermark.")));
                    }

                    if (!CanApplyCompletionLock(cmd, snapshot))
                    {
                        return await _commandJournal.ExecuteCompletionLockOnceAsync(cmd, () => Task.FromResult(BuildCompletionAck(
                            cmd, connection.ConnectionId, "CANCELLED",
                            _ipcServer.GetObservation(),
                            "Superseded by a newer session or device assignment.")));
                    }

                    var leaseUntil = _maintenance?.ExpiresAtUtc;
                    if (leaseUntil is not null && leaseUntil > DateTimeOffset.UtcNow)
                    {
                        return await _commandJournal.ExecuteCompletionLockOnceAsync(cmd, () => Task.FromResult(BuildCompletionAck(
                            cmd, connection.ConnectionId, "REJECTED",
                            _ipcServer.GetObservation(),
                            "Maintenance mode active; completion lock rejected.")));
                    }

                    return await _commandJournal.ExecuteCompletionLockOnceAsync(cmd, async () =>
                    {
                        if (preEventVersion != Interlocked.Read(ref _sessionEventVersion))
                        {
                            var raceSnapshot = await connection.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", timeout.Token);
                            if (raceSnapshot != null && !raceSnapshot.TemporarilyUnavailable && raceSnapshot.DeviceId == cmd.DeviceId &&
                                !CanApplyCompletionLock(cmd, raceSnapshot))
                            {
                                return BuildCompletionAck(cmd, connection.ConnectionId, "CANCELLED",
                                    _ipcServer.GetObservation(), "Superseded by a newer session notification prior to lock IPC.");
                            }
                        }

                        var outcome = await _ipcServer.RequestCompletionLockAsync(
                            cmd.Reason ?? "Session completed", TimeSpan.FromSeconds(5), timeout.Token);

                        // Re-check ordered snapshot after IPC lock to ensure a newer
                        // session did not commit while IPC execution was in flight.
                        var postSnapshot = await connection.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", timeout.Token);
                        if (postSnapshot != null && !postSnapshot.TemporarilyUnavailable && postSnapshot.DeviceId == cmd.DeviceId &&
                            !CanApplyCompletionLock(cmd, postSnapshot))
                        {
                            if (IsOrderingCompatible(_ordering, postSnapshot) && postSnapshot.Session is { } newer)
                            {
                                var updated = new LockScreen.SessionOrderingStore.Snapshot(1, localId, cmd.DeviceId,
                                    postSnapshot.DeviceRevision, newer.SessionId, postSnapshot.SessionRevision, newer.SessionStatus);
                                if (updated != _ordering) _orderingStore.Save(updated);
                                _ordering = updated;
                                _activeSessionId = newer.SessionId;
                                UpdateSessionObservation(newer);
                                var unlockAction = GetRecoveryAction(newer);
                                await _ipcServer.BroadcastMessageAsync(unlockAction, new LockScreenTimeSyncPayload
                                {
                                    SessionId = newer.SessionId, CustomerName = newer.CustomerName,
                                    RemainingSeconds = newer.RemainingSeconds, AllocatedDurationMinutes = newer.AllocatedDurationMinutes,
                                    SessionStatus = newer.SessionStatus,
                                    MayClearAdministrativeLock = unlockAction is "UNLOCK" or "RESUME"
                                });
                            }
                            return BuildCompletionAck(cmd, connection.ConnectionId, "CANCELLED",
                                outcome.Observation ?? _ipcServer.GetObservation(),
                                "Superseded by a newer session during lock execution.");
                        }

                        _activeSessionId = Guid.Empty;
                        _activeSessionStatus = "NONE";
                        _activeSessionEndUtc = null;
                        var idleRecord = new LockScreen.SessionOrderingStore.Snapshot(1, localId, cmd.DeviceId,
                            snapshot.DeviceRevision, null, snapshot.SessionRevision, "IDLE");
                        if (idleRecord != _ordering) _orderingStore.Save(idleRecord);
                        _ordering = idleRecord;

                        var observation = outcome.Observation ?? _ipcServer.GetObservation();
                        var observedState = observation.State?.Trim().ToUpperInvariant() ?? "UNKNOWN";
                        if (!outcome.Accepted)
                        {
                            return BuildCompletionAck(cmd, connection.ConnectionId, "FAILED", observation,
                                "LockScreen IPC did not confirm completion lock; retry is scheduled.", recoverable: true);
                        }

                        if (!observation.CompanionConnected || !observation.OverlayVerified || observedState != "LOCKED")
                        {
                            return BuildCompletionAck(cmd, connection.ConnectionId, "UNKNOWN", observation with { State = "UNKNOWN" },
                                "LockScreen accepted the lock request, but verified overlay lock state could not be confirmed.");
                        }

                        return BuildCompletionAck(cmd, connection.ConnectionId, "SUCCEEDED", observation, null);
                    });
                }
                finally { _sessionGate.Release(); }
            }
            finally { _orderedQueryGate.Release(); }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Could not verify the current session for completion lock {CommandId}.", cmd.CommandId);
            return null;
        }
    }

    private async Task<CommandAckDto?> RevalidateCompletionAckAsync(
        HubConnection connection, SessionCompletionLockDto cmd, CommandAckDto priorAck, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await _orderedQueryGate.WaitAsync(timeout.Token);
        try
        {
            await _sessionGate.WaitAsync(timeout.Token);
            try
            {
                var snapshot = await connection.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", timeout.Token);
                if (snapshot is null || snapshot.TemporarilyUnavailable || snapshot.DeviceId != cmd.DeviceId)
                    return null;
                if (!CanApplyCompletionLock(cmd, snapshot))
                {
                    return BuildCompletionAck(cmd, connection.ConnectionId, "CANCELLED",
                        _ipcServer.GetObservation(), "Superseded by a newer session before acknowledgement replay.");
                }
                var liveObservation = _ipcServer.GetObservation();
                var liveState = liveObservation.State?.Trim().ToUpperInvariant() ?? "UNKNOWN";
                if (priorAck.Status == "SUCCEEDED" && (!liveObservation.CompanionConnected || !liveObservation.OverlayVerified || liveState != "LOCKED"))
                {
                    return BuildCompletionAck(cmd, connection.ConnectionId, "UNKNOWN",
                        liveObservation with { State = "UNKNOWN" },
                        "Previous lock confirmation could not be re-verified on live companion reconnect.");
                }

                var replayedObservedState = priorAck.Status == "SUCCEEDED" ? "LOCKED" : priorAck.ObservedKioskState;
                var replayedObservedAt = priorAck.Status == "SUCCEEDED" ? liveObservation.ObservedAtUtc : priorAck.ObservedAtUtc;
                return new CommandAckDto
                {
                    CommandId = priorAck.CommandId,
                    DeviceId = priorAck.DeviceId,
                    SessionId = cmd.SessionId,
                    DeviceRevision = cmd.DeviceRevision,
                    SessionRevision = cmd.SessionRevision,
                    ObservationEpoch = connection.ConnectionId,
                    ObservedKioskState = replayedObservedState,
                    ObservedAtUtc = replayedObservedAt,
                    Status = priorAck.Status,
                    ErrorMessage = priorAck.ErrorMessage,
                    ResultPayload = priorAck.ResultPayload,
                    ExecutedAtUtc = priorAck.ExecutedAtUtc
                };
            }
            finally { _sessionGate.Release(); }
        }
        finally { _orderedQueryGate.Release(); }
    }

    private static CommandAckDto BuildCompletionAck(
        SessionCompletionLockDto cmd,
        string? connectionId,
        string status,
        LockScreenObservationSnapshot observation,
        string? errorMessage,
        bool recoverable = false)
    {
        var observedState = observation.State?.Trim().ToUpperInvariant() ?? "UNKNOWN";
        var observedAt = observation.ObservedAtUtc == default ? DateTime.UtcNow : observation.ObservedAtUtc;
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            commandId = cmd.CommandId,
            sessionId = cmd.SessionId,
            deviceRevision = cmd.DeviceRevision,
            sessionRevision = cmd.SessionRevision,
            observationEpoch = connectionId,
            observedKioskState = observedState,
            observedAtUtc = observedAt,
            companionConnected = observation.CompanionConnected,
            overlayVerified = observation.OverlayVerified,
            observationSource = observation.Source ?? "LOCKSCREEN_IPC",
            physicalAcceptance = false,
            recoverable
        });

        return new CommandAckDto
        {
            CommandId = cmd.CommandId,
            DeviceId = cmd.DeviceId,
            SessionId = cmd.SessionId,
            DeviceRevision = cmd.DeviceRevision,
            SessionRevision = cmd.SessionRevision,
            ObservationEpoch = connectionId,
            ObservedKioskState = observedState,
            ObservedAtUtc = observedAt,
            Status = status,
            ErrorMessage = errorMessage,
            ResultPayload = payload,
            ExecutedAtUtc = DateTime.UtcNow
        };
    }

    private async Task RequestCommandReplayAsync(HubConnection connection, CancellationToken ct)
    {
        if (_commandRouterService != null)
        {
            await _commandRouterService.RequestCommandReplayAsync(connection, ct);
            return;
        }
        try { await connection.InvokeAsync("ReplayOutstandingCommands", ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not request outstanding commands."); }
    }

    private async Task ReconcileNotificationAsync(HubConnection connection, ClientSessionNotificationDto? notification, CancellationToken ct)
    {
        if (!ShouldReconcileNotification(_configStore.Config.BackendDeviceId, notification) ||
            !ReferenceEquals(connection, _hubConnection)) return;
        Interlocked.Increment(ref _sessionEventVersion);
        await RecoverSessionAsync(connection, ct);
    }

    private async Task ReconcileEndedNotificationAsync(HubConnection connection, ClientSessionEndedNotificationDto? notification, CancellationToken ct)
    {
        if (notification == null || notification.SessionId == Guid.Empty ||
            notification.DeviceId != _configStore.Config.BackendDeviceId || !ReferenceEquals(connection, _hubConnection)) return;
        Interlocked.Increment(ref _sessionEventVersion);
        await RecoverSessionAsync(connection, ct);
    }

    internal static bool ShouldReconcileNotification(Guid? deviceId, ClientSessionNotificationDto? notification) =>
        SessionSyncService.ShouldReconcileNotificationStatic(deviceId, notification);

    internal static readonly TimeSpan UnlockEntitlementWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// Makes sure the Lock Screen already holds the paid session's entitlement before an UNLOCK command runs. Does nothing
    /// when it does (staff start, repeat unlock). Otherwise it pulls the authoritative session snapshot and waits briefly for
    /// the session notification's own recovery. If the server has no active session, the unlock proceeds and fails as before.
    /// </summary>
    private async Task EnsureSessionEntitlementBeforeUnlockAsync(HubConnection connection, CancellationToken ct)
    {
        if (_ipcServer.HasActiveCustomerSession) return;
        try { await RecoverSessionAsync(connection, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { _logger.LogDebug(ex, "Could not refresh the session before the unlock command."); }
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!_ipcServer.HasActiveCustomerSession &&
               System.Diagnostics.Stopwatch.GetElapsedTime(started) < UnlockEntitlementWait)
            await Task.Delay(100, ct);
    }

    private async Task RecoverSessionAsync(HubConnection connection, CancellationToken ct)
    {
        await _orderedQueryGate.WaitAsync(ct);
        var version = Interlocked.Read(ref _sessionEventVersion);
        try
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            OrderedSessionSnapshotDto snapshot;
            try { snapshot = await connection.InvokeAsync<OrderedSessionSnapshotDto>("GetOrderedSessionSnapshot", timeout.Token); }
            catch (Exception ex) when (ex is not HubException and not OperationCanceledException &&
                connection.State != HubConnectionState.Connected && !ct.IsCancellationRequested)
            { throw new SessionQueryUnavailableException(); }
            if (_snapshotReceived is { } barrier) await barrier(snapshot, ct);
            var elapsedSeconds = (int)Math.Ceiling(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds);
            await _sessionGate.WaitAsync(ct);
            try
            {
            if (!ReferenceEquals(connection, _hubConnection) || version != Interlocked.Read(ref _sessionEventVersion)) return;
            var backendId = _configStore.Config.BackendDeviceId;
            var localId = _identityManager.Identity.LocalDeviceId;
            if (snapshot == null || backendId is not Guid expected || expected == Guid.Empty || localId == Guid.Empty ||
                snapshot.DeviceId != expected || snapshot.DeviceRevision < 0 || snapshot.SessionRevision < 0 ||
                (snapshot.Session != null && (snapshot.Session.DeviceId != expected || snapshot.Session.SessionId == Guid.Empty ||
                    snapshot.SessionRevision == 0 || snapshot.Session.SessionStatus is not ("ACTIVE" or "PAUSED"))))
                throw new InvalidDataException("Invalid ordered session snapshot.");
            if (snapshot.TemporarilyUnavailable) throw new SessionQueryUnavailableException();
            if (!_orderingLoaded)
            {
                _ordering = _orderingStore.Load(localId, expected);
                _orderingLoaded = true;
            }
            var session = snapshot.Session;
            var state = session?.SessionStatus ?? "IDLE";
            if (!IsOrderingCompatible(_ordering, snapshot))
                throw new InvalidDataException("The server session snapshot is older than the protected ordering record.");
            var record = new LockScreen.SessionOrderingStore.Snapshot(1, localId, expected, snapshot.DeviceRevision,
                session?.SessionId, snapshot.SessionRevision, state);
            if (record != _ordering) _orderingStore.Save(record);
            _ordering = record;
            if (session is { SessionStatus: "ACTIVE" }) session.RemainingSeconds = Math.Max(0, session.RemainingSeconds - elapsedSeconds);

            var action = GetRecoveryAction(session);
            if (action == "LOCK")
            {
                if (_activeSessionId != Guid.Empty || _activeSessionStatus is not ("NONE" or "IDLE"))
                {
                    _logger.LogInformation("No active session (device revision {Revision}); the station is locked.", snapshot.DeviceRevision);
                    // The gaming session ended: sign the customer out so the next customer starts clean.
                    if (_customerRelay.SignedIn && _activeSessionStatus is "ACTIVE" or "PAUSED") await _customerRelay.SignOutAsync(ct);
                }
                _activeSessionId = session?.SessionStatus == SessionStatuses.Created ? session.SessionId : Guid.Empty;
                _activeSessionStatus = session?.SessionStatus ?? "NONE";
                _activeSessionEndUtc = null;
                await _ipcServer.BroadcastMessageAsync(action, new LockScreen.RoutineLockSync("No active session"));
                return;
            }

            // Repeated snapshots of the same active session are timer updates,
            // not new unlocks that may reset the existing monotonic deadline.
            var repeatedActive = _activeSessionId == session!.SessionId &&
                _activeSessionStatus == SessionStatuses.Active && action == "UNLOCK" &&
                await _ipcServer.HasTrustedSessionAsync(session.SessionId, ct);
            if (repeatedActive) action = "TIMESYNC";
            if (!repeatedActive || session.EndTimeUtc != _activeSessionEndUtc)
                _logger.LogInformation("Session {SessionId}: {Action} ({Status}, {Remaining}s remaining, ends {EndUtc:o}, device revision {Revision}).",
                    session.SessionId, action, session.SessionStatus, session.RemainingSeconds, session.EndTimeUtc, snapshot.DeviceRevision);
            _activeSessionId = session.SessionId;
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
                if (ReferenceEquals(connection, _hubConnection) && version == Interlocked.Read(ref _sessionEventVersion))
                {
                    // A transport interruption must not terminate an already
                    // trusted paid session. Do not reuse this path for an
                    // explicit authorization or identity error.
                    var transportFailure = CanRetainTrustedSessionAfterRecoveryError(ex, connection.State);
                    if (!transportFailure || !await _ipcServer.HasTrustedSessionAsync(_activeSessionId, ct))
                    {
                        _activeSessionId = Guid.Empty;
                        await _ipcServer.BroadcastMessageAsync("LOCK", new LockScreen.RoutineLockSync("Session state unavailable"));
                    }
                }
            }
            finally { _sessionGate.Release(); }
        }
        finally { _orderedQueryGate.Release(); }
    }

    internal static bool CanRetainTrustedSessionAfterRecoveryError(Exception error, HubConnectionState state)
    {
        if (error is HubException) return false;
        return error is SessionQueryUnavailableException or OperationCanceledException;
    }

    internal sealed class SessionQueryUnavailableException : Exception { }

    private async Task HandleSessionEventAsync(Func<Task> apply)
    {
        Interlocked.Increment(ref _sessionEventVersion);
        await _sessionGate.WaitAsync();
        try { await apply(); }
        finally { _sessionGate.Release(); }
    }

    internal static bool CanApplyCompletionLock(SessionCompletionLockDto command, OrderedSessionSnapshotDto snapshot) =>
        command.SessionId != Guid.Empty && command.DeviceId == snapshot.DeviceId && !snapshot.TemporarilyUnavailable &&
        command.DeviceRevision > 0 && command.DeviceRevision == snapshot.DeviceRevision && snapshot.Session is null;

    internal static bool IsOrderingCompatible(LockScreen.SessionOrderingStore.Snapshot? previous, OrderedSessionSnapshotDto current)
    {
        if (previous == null) return true;
        var id = current.Session?.SessionId;
        var state = current.Session?.SessionStatus ?? "IDLE";
        if (current.DeviceRevision < previous.DeviceRevision) return false;
        if (id.HasValue && id == previous.SessionId && current.SessionRevision < previous.SessionRevision) return false;
        return current.DeviceRevision != previous.DeviceRevision ||
            (id == previous.SessionId && state == previous.State && current.SessionRevision == previous.SessionRevision);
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
        var activeHandlers = _inFlightHubHandlers.Keys.ToArray();
        if (activeHandlers.Length > 0)
        {
            try { await Task.WhenAll(activeHandlers).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { /* Best-effort drain on shutdown/disconnect. */ }
        }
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
                    var status = _heartbeatService.LastRejectionStatus;
                    _logger.LogWarning("Server rejected heartbeat for device {DeviceId} (status {Status}: {Reason}); reconnecting.",
                        backendDeviceId, status ?? "UNKNOWN", HeartbeatService.DescribeRejection(status));
                    break;
                }
                // Notifications are hints and may be lost. Poll the current
                // ordered state so a committed end/transfer is reconciled even
                // when its notification was not delivered.
                await RecoverSessionAsync(_hubConnection, ct);
                if (DateTime.UtcNow >= _nextGameCatalogRefreshUtc)
                    await RefreshGameCatalogAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to send heartbeat over SignalR: {Message}", ex.Message);
                if (_hubConnection.State == HubConnectionState.Connected) break;
            }

            if (_maintenance is { } maintenance)
                await SyncMaintenanceAuditAsync(_hubConnection, maintenance, ct);

            int baseIntervalMs = Math.Max(1000, _configStore.Config.HeartbeatIntervalSeconds * 1000);
            // Introduce jitter (+/- 500ms) to prevent LAN-wide micro-thundering-herd synchronization
            int jitterMs = Random.Shared.Next(-500, 501);
            int intervalMs = Math.Max(1000, baseIntervalMs + jitterMs);
            await Task.Delay(intervalMs, ct);
        }
        if (_maintenance is { } disconnected)
            disconnected.AdminLinkConnected = false;
    }

    private async Task RefreshGameCatalogAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_currentJwtToken)) return;
        try
        {
            // Catalog data is authenticated device-to-server data. The
            // interactive client independently validates every path and ID
            // before showing or launching anything.
            await _timerSettings.RefreshAsync(_currentJwtToken, ct);
            var games = await _apiClient.GetApprovedGamesAsync(_currentJwtToken, ct);
            if (games is not null)
            {
                _gameCatalogStore?.Replace(games);
                await _ipcServer.BroadcastMessageAsync("GAME_CATALOG", games);
            }
            _nextGameCatalogRefreshUtc = DateTime.UtcNow.AddMinutes(5);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // Catalog refresh failure must not interrupt session telemetry or
            // replace the last known catalog with an untrusted empty result.
            _nextGameCatalogRefreshUtc = DateTime.UtcNow.AddMinutes(1);
            _logger.LogWarning("Unable to refresh the approved game catalog: {Message}", ex.Message);
        }
    }

    private async Task SyncMaintenanceAuditAsync(HubConnection connection, MaintenanceAccess maintenance, CancellationToken ct)
    {
        try
        {
            var pending = maintenance.PendingEvents().Take(12).ToArray();
            using var sync = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sync.CancelAfter(TimeSpan.FromSeconds(4));
            maintenance.AdminLinkConnected = await connection.InvokeAsync<bool>("SyncMaintenanceAudit", pending, sync.Token);
            foreach (var entry in pending) maintenance.Acknowledge(entry.EventId);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            maintenance.AdminLinkConnected = false;
            _logger.LogDebug("Maintenance audit synchronization will retry.");
        }
    }

    private Task<bool> SendHeartbeatAsync(HubConnection connection, Guid deviceId, CancellationToken ct) =>
        _heartbeatService.SendHeartbeatAsync(connection, deviceId, AgentVersion, _maintenance, ct);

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
        EnforcementReason? lastReason = null;
        var recoveryAnnounced = false;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var decision = EnforcementProvider();
                if (lastReason != decision.Reason)
                {
                    if (decision.RecoveryRequired)
                        _logger.LogError("Kiosk enforcement stays ON but its persisted state is damaged ({Reason}); an authorized administrator must repair it.", decision.Reason);
                    else
                        _logger.LogInformation("Kiosk enforcement state: {Reason} (enforced: {Enforce}).", decision.Reason, decision.Enforce);
                    lastReason = decision.Reason;
                }

                if ((decision.Enforce || SetupCompanionProvider()) && _sessionLauncher != null)
                {
                    _sessionLauncher.EnsureCompanionRunning();
                    if (decision.RecoveryRequired || recoveryAnnounced)
                    {
                        await _ipcServer.BroadcastMessageAsync("RECOVERY_STATUS", new { recoveryRequired = decision.RecoveryRequired });
                        recoveryAnnounced = decision.RecoveryRequired;
                    }
                    var processId = _ipcServer.GetConnectedCompanionProcessId() ?? _sessionLauncher.GetTrustedCompanionProcessId();
                    var result = await _ipcServer.ProbeUiAsync(TimeSpan.FromSeconds(3), ct);
                    if (policy.ShouldRestart(result, Environment.TickCount64) && processId is int pid)
                    {
                        _logger.LogWarning("LockScreen companion health is {ProbeResult}; enforcement remains unknown while recovery is attempted.", result);
                        if (_sessionLauncher.StopUnresponsiveCompanion(pid))
                            _sessionLauncher.EnsureCompanionRunning();
                    }
                }
                else if (_sessionLauncher != null && StagedLaunchProvider())
                {
                    _logger.LogInformation("Launching staged LockScreen companion for setup verification in interactive session.");
                    if (_sessionLauncher.EnsureCompanionRunning())
                        await _ipcServer.BroadcastMessageAsync("RECOVERY_STATUS", new { recoveryRequired = true });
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
        var watchdogCancellation = _companionWatchdogCancellation;
        var watchdogTask = _companionWatchdogTask;
        _companionWatchdogCancellation = null;
        _companionWatchdogTask = null;
        if (watchdogCancellation != null)
        {
            watchdogCancellation.Cancel();
            try
            {
                if (watchdogTask != null)
                    await watchdogTask;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Companion watchdog ended unexpectedly during Agent shutdown.");
            }
            finally
            {
                watchdogCancellation.Dispose();
            }
        }
        _ipcServer.Stop();
        try { await RetireConnectionAsync(); }
        catch (Exception ex) { _logger.LogDebug(ex, "Failed to dispose the Agent hub during shutdown."); }
    }
}
