using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    public CommandExecutor(ILogger<CommandExecutor> logger, ILockScreenIpcServer? ipcServer = null, IWindowsSuspend? suspend = null, IWindowsPowerProcess? powerProcess = null)
    {
        _logger = logger;
        _ipcServer = ipcServer;
        _suspend = suspend ?? new WindowsSuspend();
        _powerProcess = powerProcess ?? new WindowsPowerProcess();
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

            switch (command.CommandType.ToUpper())
            {
                case CommandTypes.GetStatus:
                    ack.Status = "FAILED";
                    ack.ErrorMessage = "Status refresh requires the connected agent.";
                    break;

                case CommandTypes.Lock:
                    if (_ipcServer != null)
                    {
                        bool applied = await _ipcServer.RequestCommandAsync("LOCK", new { reason = command.Reason ?? "Locked by administrator" }, TimeSpan.FromSeconds(5));
                        ack.Status = applied ? "UNKNOWN" : "FAILED";
                        ack.ErrorMessage = applied
                            ? "Lock screen accepted the lock request; physical lock state is unconfirmed."
                            : "Lock screen did not confirm the lock request.";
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
                        bool applied = await _ipcServer.RequestCommandAsync("UNLOCK", unlockPayload, TimeSpan.FromSeconds(5));
                        ack.Status = applied ? "UNKNOWN" : "FAILED";
                        ack.ErrorMessage = applied
                            ? "Lock screen accepted the unlock request; physical unlock state is unconfirmed."
                            : "Lock screen did not confirm the unlock request.";
                    }
                    else
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Lock screen communication is unavailable.";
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
}
