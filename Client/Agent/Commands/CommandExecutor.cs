using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.Commands;

public interface ICommandExecutor
{
    Task<CommandAckDto> ExecuteCommandAsync(DeviceCommandDto command);
    PowerCapabilities GetPowerCapabilities();
}

public sealed record PowerCapabilities(bool SleepAvailable, bool HibernateAvailable);

public interface IWindowsPowerProcess
{
    Task<int> RunAsync(bool restart, CancellationToken cancellationToken);
}

public sealed class WindowsPowerProcess : IWindowsPowerProcess
{
    public async Task<int> RunAsync(bool restart, CancellationToken cancellationToken)
    {
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "shutdown.exe",
            Arguments = restart ? "/r /t 5 /c \"Restart requested by Cafe Admin\"" : "/s /t 5 /c \"Shutdown requested by Cafe Admin\"",
            CreateNoWindow = true,
            UseShellExecute = false
        }) ?? throw new InvalidOperationException("Power process did not start.");
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }
}

public static class PowerProcessObserver
{
    public static async Task<(string Status, string Detail)> ObserveAsync(Func<CancellationToken, Task<int>> operation, TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            var exitCode = await operation(deadline.Token).WaitAsync(deadline.Token);
            return exitCode == 0
                ? ("SCHEDULED", "Windows accepted the power request; physical completion is unconfirmed.")
                : ("FAILED", $"Windows rejected the power request (exit code {exitCode}).");
        }
        catch (OperationCanceledException)
        { return ("UNKNOWN", "Power request outcome is unknown: process observation timed out."); }
        catch (Exception)
        { return ("UNKNOWN", "Power request could not be observed; physical outcome is unknown."); }
    }
}

public interface IWindowsSuspend
{
    bool IsAllowed(bool hibernate);
    (bool Accepted, int Error) Suspend(bool hibernate);
}

public sealed class WindowsSuspend : IWindowsSuspend
{
    [DllImport("PowrProf.dll")]
    private static extern bool IsPwrSuspendAllowed();
    [DllImport("PowrProf.dll")]
    private static extern bool IsPwrHibernateAllowed();
    [DllImport("PowrProf.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
    public bool IsAllowed(bool hibernate) => hibernate ? IsPwrHibernateAllowed() : IsPwrSuspendAllowed();
    public (bool Accepted, int Error) Suspend(bool hibernate)
    {
        var accepted = SetSuspendState(hibernate, false, false);
        return (accepted, accepted ? 0 : Marshal.GetLastWin32Error());
    }
}

public class CommandExecutor : ICommandExecutor
{
    private readonly ILogger<CommandExecutor> _logger;
    private readonly ILockScreenIpcServer? _ipcServer;
    private readonly IWindowsSuspend _suspend;
    private readonly IWindowsPowerProcess _powerProcess;
    private readonly ICommandExecutionExtensions? _extensions;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    public CommandExecutor(
        ILogger<CommandExecutor> logger,
        ILockScreenIpcServer? ipcServer = null,
        IWindowsSuspend? suspend = null,
        IWindowsPowerProcess? powerProcess = null,
        ICommandExecutionExtensions? extensions = null)
    {
        _logger = logger;
        _ipcServer = ipcServer;
        _suspend = suspend ?? new WindowsSuspend();
        _powerProcess = powerProcess ?? new WindowsPowerProcess();
        _extensions = extensions;
    }

    public async Task<CommandAckDto> ExecuteCommandAsync(DeviceCommandDto command)
    {
        var ack = new CommandAckDto
        {
            CommandId = command.CommandId,
            DeviceId = command.DeviceId
        };

        if (command.ExpiresAtUtc <= DateTime.UtcNow)
        {
            ack.Status = "EXPIRED";
            ack.ErrorMessage = "Command expired before execution.";
            _logger.LogWarning("Command {CommandId} ({Type}) expired.", command.CommandId, command.CommandType);
            ack.ExecutedAtUtc = DateTime.UtcNow;
            return ack;
        }

        try
        {
            _logger.LogInformation("Executing permitted command: {Type} for CommandId {CommandId}",
                command.CommandType, command.CommandId);

            var normalizedCommand = CommandTypes.Normalize(command.CommandType);
            switch (normalizedCommand)
            {
                case CommandTypes.GetStatus:
                    if (_ipcServer == null)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Status refresh requires the connected agent.";
                    }
                    else
                    {
                        var obs = _ipcServer.GetObservation();
                        var connected = obs is { CompanionConnected: true } ||
                            await _ipcServer.RequestCommandAsync("UI_PING", null, TimeSpan.FromSeconds(2));
                        if (!connected)
                        {
                            ack.Status = "FAILED";
                            ack.ErrorMessage = "Status refresh requires the connected agent.";
                        }
                        else
                        {
                            ack.Status = "SUCCEEDED";
                            ack.ErrorMessage = null;
                            if (obs != null)
                            {
                                ack.ObservedKioskState = obs.State;
                                ack.ObservedAtUtc = obs.ObservedAtUtc;
                                ack.ResultPayload = JsonSerializer.Serialize(new
                                {
                                    observedKioskState = obs.State,
                                    companionConnected = obs.CompanionConnected,
                                    overlayVerified = obs.OverlayVerified,
                                    administrativeLock = obs.AdministrativeLock,
                                    observedAtUtc = obs.ObservedAtUtc,
                                    source = obs.Source
                                });
                            }
                        }
                    }
                    break;

                case CommandTypes.Wake:
                    // Wake-on-LAN is emitted by the Backend while this machine is
                    // offline.  A running Agent cannot prove that a magic packet
                    // woke this PC, so never turn an unexpected replay into a
                    // false execution success.
                    ack.Status = "UNSUPPORTED";
                    ack.ErrorMessage = "Wake-on-LAN is sent by the Backend and cannot be executed or verified by an already-running Agent.";
                    ack.ResultPayload = "{\"wakeState\":\"UNVERIFIABLE_BY_AGENT\"}";
                    break;

                case CommandTypes.Lock:
                    if (_ipcServer != null)
                    {
                        var outcome = await _ipcServer.RequestCommandOutcomeAsync("LOCK", new { reason = command.Reason ?? "Locked by administrator" }, TimeSpan.FromSeconds(5));
                        var obs = outcome.Observation ?? _ipcServer.GetObservation();
                        if (!outcome.Accepted)
                        {
                            ack.Status = "FAILED";
                            ack.ObservedKioskState = obs.State;
                            ack.ObservedAtUtc = obs.ObservedAtUtc;
                            SetIpcFailureEvidence(ack, outcome, obs, "lock");
                        }
                        else
                        {
                            ApplyObservedLockResult(ack, obs, expectedState: "LOCKED",
                                unconfirmedMessage: "Lock screen accepted the lock request; physical lock state is unconfirmed.");
                        }
                    }
                    else
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Lock screen communication is unavailable.";
                    }
                    break;

                case CommandTypes.Restart:
                case CommandTypes.Shutdown:
                    (ack.Status, ack.ErrorMessage) = await PowerProcessObserver.ObserveAsync(
                        token => _powerProcess.RunAsync(command.CommandType.Equals(CommandTypes.Restart, StringComparison.OrdinalIgnoreCase), token),
                        TimeSpan.FromSeconds(3));
                    break;

                case CommandTypes.Sleep:
                case CommandTypes.Hibernate:
                    bool hibernate = command.CommandType.Equals(CommandTypes.Hibernate, StringComparison.OrdinalIgnoreCase);
                    if (!_suspend.IsAllowed(hibernate))
                    {
                        ack.Status = "UNSUPPORTED";
                        ack.ErrorMessage = "The requested power state is unavailable in the current Windows configuration.";
                        break;
                    }
                    if (command.ExpiresAtUtc <= DateTime.UtcNow)
                    {
                        ack.Status = "EXPIRED";
                        ack.ErrorMessage = "Command expired before execution.";
                        break;
                    }
                    var power = _suspend.Suspend(hibernate);
                    ack.Status = power.Accepted ? "UNKNOWN" : "FAILED";
                    ack.ErrorMessage = power.Accepted
                        ? "Windows returned from the power request; the physical power transition is unconfirmed."
                        : $"Windows rejected the power request (error {power.Error}). Check power configuration and service privileges.";
                    break;

                case CommandTypes.Unlock:
                    // Station unlocked for authorized gaming session
                    var unlockPayload = new { reason = command.Reason ?? "Authorized unlock" };
                    if (_ipcServer != null)
                    {
                        var outcome = await _ipcServer.RequestCommandOutcomeAsync("UNLOCK", unlockPayload, TimeSpan.FromSeconds(5));
                        var obs = outcome.Observation ?? _ipcServer.GetObservation();
                        if (!outcome.Accepted)
                        {
                            ack.Status = "FAILED";
                            ack.ObservedKioskState = obs.State;
                            ack.ObservedAtUtc = obs.ObservedAtUtc;
                            SetIpcFailureEvidence(ack, outcome, obs, "unlock");
                        }
                        else
                        {
                            ApplyObservedLockResult(ack, obs, expectedState: "UNLOCKED",
                                unconfirmedMessage: "Lock screen accepted the unlock request; physical unlock state is unconfirmed.");
                        }
                    }
                    else
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Lock screen communication is unavailable.";
                    }
                    break;

                case CommandTypes.PlayerMessage:
                    var messageText = ExtractPlayerMessage(command.PayloadJson, command.Reason);
                    if (string.IsNullOrWhiteSpace(messageText) || messageText.Length > 500)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Player message cannot be empty or exceed 500 characters.";
                    }
                    else if (_ipcServer == null)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Lock screen communication is unavailable.";
                    }
                    else
                    {
                        var outcome = await _ipcServer.RequestCommandOutcomeAsync("PLAYER_MESSAGE", new
                        {
                            commandId = command.CommandId,
                            message = messageText,
                            title = "Administrator Message",
                            sentAtUtc = DateTime.UtcNow
                        }, TimeSpan.FromSeconds(5));
                        if (!outcome.Accepted)
                        {
                            ack.Status = outcome.Failure == LockScreenCommandFailure.RejectedByCompanion ? "REJECTED" : "FAILED";
                            SetIpcFailureEvidence(ack, outcome, outcome.Observation ?? _ipcServer.GetObservation(), "player message display");
                        }
                        else
                        {
                            ack.Status = "SUCCEEDED";
                            ack.ErrorMessage = null;
                            ack.ResultPayload = JsonSerializer.Serialize(new { displayed = true, message = messageText });
                        }
                    }
                    break;

                case CommandTypes.EnterMaintenance:
                    if (_ipcServer == null)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Lock screen communication is unavailable.";
                    }
                    else
                    {
                        bool entered = await _ipcServer.TryEnterRemoteMaintenanceAsync(command.Reason);
                        ack.Status = entered ? "SUCCEEDED" : "FAILED";
                        ack.ErrorMessage = entered ? null : "The station did not enter maintenance mode: a session is active or paused, enrollment is not authorized, or the Lock Screen did not confirm it.";
                        if (entered)
                        {
                            ack.ResultPayload = JsonSerializer.Serialize(new
                            {
                                maintenanceMode = true, reason = command.Reason, enteredAtUtc = DateTime.UtcNow,
                                expiresAtUtc = _ipcServer.RemoteMaintenanceExpiresAtUtc, confirmedByLockScreen = true
                            });
                        }
                    }
                    break;

                case CommandTypes.ExitMaintenance:
                    if (_ipcServer == null)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Lock screen communication is unavailable.";
                    }
                    else
                    {
                        bool exited = await _ipcServer.ExitRemoteMaintenanceAsync(command.Reason);
                        ack.Status = exited ? "SUCCEEDED" : "FAILED";
                        ack.ErrorMessage = exited ? null : "Maintenance was ended, but the Lock Screen did not confirm that the station is locked. Check the station.";
                        if (exited)
                        {
                            ack.ResultPayload = JsonSerializer.Serialize(new { maintenanceMode = false, reason = command.Reason, exitedAtUtc = DateTime.UtcNow });
                        }
                    }
                    break;

                case CommandTypes.RefreshConfiguration:
                    if (_extensions == null)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Configuration refresh requires the connected agent.";
                    }
                    else
                    {
                        var refreshResult = await _extensions.RefreshConfigurationAsync();
                        ack.Status = refreshResult.Status;
                        ack.ErrorMessage = refreshResult.Message;
                        ack.ResultPayload = refreshResult.ResultPayload;
                    }
                    break;

                case CommandTypes.CloseApprovedApplication:
                    if (_extensions == null)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Approved application management requires the connected agent.";
                    }
                    else
                    {
                        var closeResult = await _extensions.CloseApprovedApplicationAsync(command);
                        ack.Status = closeResult.Status;
                        ack.ErrorMessage = closeResult.Message;
                        ack.ResultPayload = closeResult.ResultPayload;
                    }
                    break;

                case CommandTypes.UpdateClient:
                    if (_extensions == null)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Client update requires the connected agent.";
                    }
                    else
                    {
                        var updateResult = await _extensions.UpdateClientAsync(command);
                        ack.Status = updateResult.Status;
                        ack.ErrorMessage = updateResult.Message;
                        ack.ResultPayload = updateResult.ResultPayload;
                    }
                    break;

                case CommandTypes.LaunchGame:
                    if (string.IsNullOrWhiteSpace(command.PayloadJson))
                    {
                        ack.Status = "REJECTED";
                        ack.ErrorMessage = "Approved game identifier is required.";
                    }
                    else if (_ipcServer == null)
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Interactive game launcher communication is unavailable.";
                    }
                    else
                    {
                        var launchPayload = JsonSerializer.Deserialize<JsonElement>(command.PayloadJson);
                        var outcome = await _ipcServer.RequestCommandOutcomeAsync("LAUNCH_GAME", launchPayload, TimeSpan.FromSeconds(10));
                        if (!outcome.Accepted)
                        {
                            ack.Status = outcome.Failure == LockScreenCommandFailure.RejectedByCompanion ? "REJECTED" : "FAILED";
                            SetIpcFailureEvidence(ack, outcome, outcome.Observation ?? _ipcServer.GetObservation(), "game launch");
                        }
                        else
                        {
                            ack.Status = "SUCCEEDED";
                            ack.ErrorMessage = null;
                            ack.ResultPayload = JsonSerializer.Serialize(new { launchAccepted = true });
                        }
                    }
                    break;

                case CommandTypes.StartSession:
                case CommandTypes.PauseSession:
                case CommandTypes.ResumeSession:
                case CommandTypes.EndSession:
                case CommandTypes.UpdateSessionTimer:
                    // Session state is delivered separately by the server; this command
                    // has no payload or execution handler and must not report success.
                    _logger.LogWarning("Session command {Type} has no execution handler.", command.CommandType);
                    ack.Status = "FAILED";
                    ack.ErrorMessage = "Session command execution is not supported by this agent.";
                    break;

                default:
                    ack.Status = "FAILED";
                    ack.ErrorMessage = $"Command type '{command.CommandType}' not permitted.";
                    _logger.LogWarning("Command type {Type} rejected by security allowlist.", command.CommandType);
                    break;
            }
        }
        catch (OperationCanceledException) when (command.CommandType == CommandTypes.UpdateClient)
        {
            // The installer is replacing this Agent. The new Agent reports the result; no acknowledgement is invented here.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error executing command {CommandId}", command.CommandId);
            ack.Status = "FAILED";
            ack.ErrorMessage = "Command failed; inspect the Agent logs for details.";
        }

        ack.ExecutedAtUtc = DateTime.UtcNow;
        return ack;
    }

    public PowerCapabilities GetPowerCapabilities()
    {
        try { return new PowerCapabilities(_suspend.IsAllowed(false), _suspend.IsAllowed(true)); }
        catch { return new PowerCapabilities(false, false); }
    }

    private void ApplyObservedLockResult(CommandAckDto ack, LockScreenObservationSnapshot? observation, string expectedState, string unconfirmedMessage)
    {
        if (observation is { CompanionConnected: true, OverlayVerified: true } &&
            string.Equals(observation.State?.Trim(), expectedState, StringComparison.OrdinalIgnoreCase))
        {
            var observedState = observation.State!.Trim().ToUpperInvariant();
            ack.Status = "SUCCEEDED";
            ack.ObservedKioskState = observedState;
            ack.ObservedAtUtc = observation.ObservedAtUtc == default ? DateTime.UtcNow : observation.ObservedAtUtc;
            ack.ErrorMessage = null;
            ack.ResultPayload = JsonSerializer.Serialize(new
            {
                observedKioskState = observedState,
                companionConnected = true,
                overlayVerified = true,
                observedAtUtc = ack.ObservedAtUtc,
                source = observation.Source ?? "LOCKSCREEN_UI"
            });
            return;
        }

        ack.Status = "UNKNOWN";
        ack.ErrorMessage = unconfirmedMessage;
    }

    private static void SetIpcFailureEvidence(CommandAckDto ack, LockScreenCommandOutcome outcome,
        LockScreenObservationSnapshot observation, string action)
    {
        var detail = string.IsNullOrWhiteSpace(outcome.Detail) ? null : outcome.Detail.Trim();
        ack.ErrorMessage = outcome.Failure switch
        {
            LockScreenCommandFailure.NoCompanion => "Lock screen IPC is disconnected; GamingCafe.LockScreen is not running or not connected.",
            LockScreenCommandFailure.TimedOut => $"LockScreen did not confirm the {action} request before the deadline; the physical UI state is unconfirmed.",
            LockScreenCommandFailure.RejectedByCompanion => $"LockScreen rejected the {action} request. {detail}",
            LockScreenCommandFailure.DeliveryFailed => $"LockScreen IPC delivery failed during {action}. {detail}",
            LockScreenCommandFailure.Cancelled => $"LockScreen {action} request was cancelled before confirmation.",
            _ => $"LockScreen did not confirm the {action} request."
        };
        ack.ResultPayload = JsonSerializer.Serialize(new
        {
            ipcFailure = outcome.Failure.ToString(),
            detail,
            companionConnected = observation.CompanionConnected,
            overlayVerified = observation.OverlayVerified,
            observedKioskState = observation.State,
            observedAtUtc = observation.ObservedAtUtc,
            source = observation.Source
        });
    }

    private static string? ExtractPlayerMessage(string? payloadJson, string? reason)
    {
        if (!string.IsNullOrWhiteSpace(payloadJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(payloadJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var key in new[] { "message", "text", "messageText" })
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (!prop.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) continue;
                            var value = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.ToString();
                            if (!string.IsNullOrWhiteSpace(value)) return value.Trim();
                        }
                    }
                }
            }
            catch (JsonException) { }
        }
        return string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
    }
}
