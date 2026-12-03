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
}

public class CommandExecutor : ICommandExecutor
{
    private readonly ILogger<CommandExecutor> _logger;
    private readonly ILockScreenIpcServer? _ipcServer;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("PowrProf.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    public CommandExecutor(ILogger<CommandExecutor> logger, ILockScreenIpcServer? ipcServer = null)
    {
        _logger = logger;
        _ipcServer = ipcServer;
    }

    public async Task<CommandAckDto> ExecuteCommandAsync(DeviceCommandDto command)
    {
        var ack = new CommandAckDto
        {
            CommandId = command.CommandId,
            DeviceId = command.DeviceId,
            ExecutedAtUtc = DateTime.UtcNow
        };

        if (command.ExpiresAtUtc < DateTime.UtcNow)
        {
            ack.Status = "EXPIRED";
            ack.ErrorMessage = "Command expired before execution.";
            _logger.LogWarning("Command {CommandId} ({Type}) expired.", command.CommandId, command.CommandType);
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
                        ack.Status = applied ? "SUCCEEDED" : "FAILED";
                        if (!applied) ack.ErrorMessage = "Lock screen did not confirm the lock request.";
                    }
                    else
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Lock screen communication is unavailable.";
                    }
                    break;

                case CommandTypes.Restart:
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "shutdown.exe",
                        Arguments = "/r /t 5 /c \"Restart requested by Cafe Admin\"",
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    ack.Status = "SUCCEEDED";
                    break;

                case CommandTypes.Shutdown:
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "shutdown.exe",
                        Arguments = "/s /t 5 /c \"Shutdown requested by Cafe Admin\"",
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                    ack.Status = "SUCCEEDED";
                    break;

                case CommandTypes.Sleep:
                    bool slept = SetSuspendState(false, true, false);
                    ack.Status = slept ? "SUCCEEDED" : "FAILED";
                    break;

                case CommandTypes.Hibernate:
                    bool hibernated = SetSuspendState(true, true, false);
                    ack.Status = hibernated ? "SUCCEEDED" : "FAILED";
                    break;

                case CommandTypes.Unlock:
                    // Station unlocked for authorized gaming session
                    var unlockPayload = new { reason = command.Reason ?? "Authorized unlock" };
                    if (_ipcServer is LockScreenIpcServer server)
                    {
<<<<<<< Updated upstream
                        bool applied = await _ipcServer.RequestCommandAsync("UNLOCK", new { reason = command.Reason ?? "Authorized unlock" }, TimeSpan.FromSeconds(5));
                        ack.Status = applied ? "SUCCEEDED" : "FAILED";
                        if (!applied) ack.ErrorMessage = "Lock screen did not confirm the unlock request.";
                    }
                    else
                    {
                        ack.Status = "FAILED";
                        ack.ErrorMessage = "Lock screen communication is unavailable.";
=======
                        if (!await server.TryBroadcastMessageAsync("UNLOCK", unlockPayload))
                        {
                            ack.Status = "FAILED";
                            ack.ErrorMessage = "Re-lock the station to end maintenance before unlocking for play.";
                            break;
                        }
                    }
                    else if (_ipcServer != null)
                    {
                        await _ipcServer.BroadcastMessageAsync("UNLOCK", unlockPayload);
>>>>>>> Stashed changes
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
            ack.ErrorMessage = ex.Message;
        }

        return await Task.FromResult(ack);
    }
}
