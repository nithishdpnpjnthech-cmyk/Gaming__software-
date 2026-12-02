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
    private readonly LockScreen.ILockScreenIpcServer _ipcServer;
    private readonly LockScreen.IInteractiveSessionLauncher? _sessionLauncher;
    private readonly ILogger<AgentWorkerService> _logger;

    private HubConnection? _hubConnection;
    private string? _currentJwtToken;
    private DateTime _tokenExpiresAtUtc = DateTime.MinValue;
    private Guid _activeSessionId = Guid.Empty;

    public const string AgentVersion = "1.0.1";

    public AgentWorkerService(
        IAgentConfigurationStore configStore,
        IDeviceIdentityManager identityManager,
        IApiClient apiClient,
        IHardwareMonitor hardwareMonitor,
        ICommandExecutor commandExecutor,
        LockScreen.ILockScreenIpcServer ipcServer,
        ILogger<AgentWorkerService> logger,
        LockScreen.IInteractiveSessionLauncher? sessionLauncher = null)
    {
        _configStore = configStore;
        _identityManager = identityManager;
        _apiClient = apiClient;
        _hardwareMonitor = hardwareMonitor;
        _commandExecutor = commandExecutor;
        _ipcServer = ipcServer;
        _logger = logger;
        _sessionLauncher = sessionLauncher;

        _ipcServer.OnExtensionRequested += async (additionalMinutes) =>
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
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Gaming Cafe Client Agent Service starting (v{Version})...", AgentVersion);

        // 1. Initialize configuration, identity, LockScreen IPC, and interactive session watchdog
        await _configStore.LoadAsync();
        await _identityManager.InitializeAsync();
        _ipcServer.Start();
        if (_sessionLauncher != null)
        {
            _ = Task.Run(() => RunCompanionWatchdogAsync(stoppingToken), stoppingToken);
        }

        _logger.LogInformation("Local Device Identity initialized: Code = {DeviceCode}, Thumbprint = {Thumbprint}",
            _identityManager.Identity.DeviceCode, _identityManager.Identity.CertificateThumbprint);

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

                // Heartbeat & Telemetry reporting loop
                await RunHeartbeatLoopAsync(backendDeviceId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unexpected exception in AgentWorkerService main loop. Backing off...");
                await Task.Delay(5000, stoppingToken);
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
            .WithAutomaticReconnect(new[] { TimeSpan.FromSeconds(0), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10) })
            .Build();

        // Register handlers for server-dispatched commands
        _hubConnection.On<DeviceCommandDto>("ReceiveCommand", async cmd =>
        {
            _logger.LogInformation("Received server command: {CommandType} (ID: {CommandId})", cmd.CommandType, cmd.CommandId);
            var ack = await _commandExecutor.ExecuteCommandAsync(cmd);
            if (cmd.CommandType.Equals(CommandTypes.GetStatus, StringComparison.OrdinalIgnoreCase) &&
                ack.Status == "SUCCEEDED")
            {
                try
                {
                    if (!await SendRequestedHeartbeatAsync())
                        throw new InvalidOperationException("Agent heartbeat could not be sent.");
                }
                catch (Exception ex)
                {
                    ack.Status = "FAILED";
                    ack.ErrorMessage = ex.Message;
                }
                ack.ExecutedAtUtc = DateTime.UtcNow;
            }
            try
            {
                if (_hubConnection.State == HubConnectionState.Connected)
                {
                    await _hubConnection.InvokeAsync("AcknowledgeCommand", ack);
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
        _hubConnection.On<ClientSessionNotificationDto>("SessionCreated", async session =>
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
        });

        _hubConnection.On<ClientSessionNotificationDto>("SessionStarted", async session =>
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
        });

        _hubConnection.On<ClientSessionNotificationDto>("SessionUpdated", async session =>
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
        });

        _hubConnection.On<ClientSessionNotificationDto>("SessionPaused", async session =>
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
        });

        _hubConnection.On<ClientSessionNotificationDto>("SessionResumed", async session =>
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
        });

        _hubConnection.On<ClientSessionEndedNotificationDto>("SessionExpired", async session =>
        {
            _activeSessionId = Guid.Empty;
            _logger.LogInformation("Gaming Session Expired! Locking station.");
            await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = session.Reason });
        });

        _hubConnection.On<ClientSessionEndedNotificationDto>("SessionEnded", async session =>
        {
            _activeSessionId = Guid.Empty;
            _logger.LogInformation("Gaming Session Completed! Reason: {Reason}", session.Reason);
            await _ipcServer.BroadcastMessageAsync("LOCK", new { reason = session.Reason });
        });

        async Task<bool> SendRequestedHeartbeatAsync()
        {
            if (_configStore.Config.BackendDeviceId is not Guid deviceId ||
                _hubConnection.State != HubConnectionState.Connected)
                return false;

            var heartbeat = _hardwareMonitor.CollectTelemetry(deviceId, AgentVersion);
            await _hubConnection.InvokeAsync("SendHeartbeat", heartbeat);
            return true;
        }

        _hubConnection.On("RequestHeartbeat", async () => { await SendRequestedHeartbeatAsync(); });

        _hubConnection.Closed += async error =>
        {
            _logger.LogWarning("SignalR connection closed: {Error}", error?.Message);
            await Task.CompletedTask;
        };

        _hubConnection.Reconnected += connectionId =>
        {
            _logger.LogInformation("SignalR reconnected! ConnectionId: {Id}", connectionId);
            return Task.CompletedTask;
        };

        await _hubConnection.StartAsync(ct);
        _logger.LogInformation("SignalR connected to {HubUrl}! State: ONLINE.", _configStore.Config.HubUrl);
    }

    private async Task RunHeartbeatLoopAsync(Guid backendDeviceId, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _hubConnection?.State == HubConnectionState.Connected)
        {
            // Token renewal check
            if (DateTime.UtcNow.AddSeconds(_configStore.Config.TokenRefreshMarginSeconds) >= _tokenExpiresAtUtc)
            {
                _logger.LogInformation("Access token near expiration. Renewing token...");
                await EnsureAuthenticatedAsync(backendDeviceId, ct);
            }

            var heartbeat = _hardwareMonitor.CollectTelemetry(backendDeviceId, AgentVersion);

            try
            {
                await _hubConnection.InvokeAsync("SendHeartbeat", heartbeat, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to send heartbeat over SignalR: {Message}", ex.Message);
                break; // Break to reconnect
            }

            int baseIntervalMs = Math.Max(1000, _configStore.Config.HeartbeatIntervalSeconds * 1000);
            // Introduce jitter (+/- 500ms) to prevent LAN-wide micro-thundering-herd synchronization
            int jitterMs = Random.Shared.Next(-500, 501);
            int intervalMs = Math.Max(1000, baseIntervalMs + jitterMs);
            await Task.Delay(intervalMs, ct);
        }
    }

    private async Task RunCompanionWatchdogAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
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
