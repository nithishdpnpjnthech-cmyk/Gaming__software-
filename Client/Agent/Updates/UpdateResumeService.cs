using System.Text.Json;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace GamingCafe.ClientAgent.Updates;

/// <summary>
/// Reports the real outcome of a remote update after the installer restarted this Agent. Success needs evidence from the
/// new process: the version it runs, the service it runs as, and a Lock Screen that has connected. Launching the
/// installer proves none of these.
/// </summary>
public sealed class UpdateResumeService : BackgroundService
{
    private readonly ClientUpdateStateStore _store;
    private readonly CommandJournal _journal;
    private readonly ILockScreenIpcServer _ipc;
    private readonly IUpdateProgress _progress;
    private readonly ILogger<UpdateResumeService> _logger;
    private readonly ClientUpdateOptions _options;
    private readonly object _pendingLock = new();
    private Guid _pendingCommand;

    public UpdateResumeService(
        ClientUpdateStateStore store, CommandJournal journal, ILockScreenIpcServer ipc, IUpdateProgress progress,
        ILogger<UpdateResumeService> logger, ClientUpdateOptions? options = null)
    {
        _store = store;
        _journal = journal;
        _ipc = ipc;
        _progress = progress;
        _logger = logger;
        _options = options ?? new ClientUpdateOptions();
        // Known before anything connects, so a server replay of the update command is never mistaken for a new one.
        SetPending(store.Load()?.CommandId ?? Guid.Empty);
    }

    /// <summary>Raised once the outcome is recorded, so the worker can deliver it straight away.</summary>
    public event Func<Task>? Resolved;

    public bool IsPending(Guid commandId)
    {
        lock (_pendingLock) return commandId != Guid.Empty && _pendingCommand == commandId;
    }

    private void SetPending(Guid commandId) { lock (_pendingLock) _pendingCommand = commandId; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await ResumeAsync(stoppingToken); }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex) { _logger.LogError(ex, "Could not finish verifying the client update."); }
    }

    internal async Task ResumeAsync(CancellationToken ct)
    {
        var state = _store.Load();
        if (state is null) { SetPending(Guid.Empty); return; }
        SetPending(state.CommandId);

        var running = _options.CurrentVersion();
        var evidence = new Dictionary<string, object?>
        {
            ["fromVersion"] = state.FromVersion, ["requestedVersion"] = state.TargetVersion, ["runningVersion"] = running,
        };
        string status; string? message;

        if (Version.TryParse(running, out var now) && Version.TryParse(state.TargetVersion, out var target) && now == target)
        {
            await WaitForAsync(() => _progress.IsConnected, _options.ConnectionWait, ct);
            await Report(state, UpdatePhases.AgentReconnected, "The new Agent is running and has reconnected to the server.");
            await Report(state, UpdatePhases.VersionVerified, $"The Agent now runs {running}.");
            await Report(state, UpdatePhases.ServiceHealthVerified, "The GamingCafeClientAgent service is running the new version.");
            var lockScreen = await WaitForAsync(() => _ipc.GetConnectedCompanionProcessId() != null, _options.LockScreenWait, ct);
            evidence["serviceRunning"] = true;
            evidence["lockScreenConnected"] = lockScreen;
            if (lockScreen)
            {
                await Report(state, UpdatePhases.LockScreenVerified, "The Lock Screen is running and connected to the Agent.");
                status = "SUCCEEDED";
                message = $"Updated from {state.FromVersion} to {running}. Version, service and Lock Screen verified.";
            }
            else
            {
                status = "FAILED";
                message = $"Updated to {running}, but the Lock Screen did not reconnect within {(int)_options.LockScreenWait.TotalMinutes} minutes. Check the PC before opening it for customers.";
            }
        }
        else
        {
            // The installer may still be rolling back; give it time before judging.
            await WaitForAsync(() => !_options.InstallerStillRunning(), _options.InstallerWait, ct);
            var install = ClientUpdateLauncher.ReadResult(state.ResultPath);
            evidence["installerResult"] = install.Message;
            status = "FAILED";
            message = Version.TryParse(running, out var still) && Version.TryParse(state.FromVersion, out var from) && still == from
                ? $"The update to {state.TargetVersion} did not install; this PC still runs {running}. {install.Message}"
                : $"The update to {state.TargetVersion} ended with this PC running {running}. {install.Message}";
        }

        var ack = new CommandAckDto
        {
            CommandId = state.CommandId, DeviceId = state.DeviceId, Status = status,
            ErrorMessage = status == "SUCCEEDED" ? null : message,
            ResultPayload = JsonSerializer.Serialize(new { message, evidence }),
            ExecutedAtUtc = DateTime.UtcNow,
        };
        if (!await _journal.ResolveInterruptedAsync(state.CommandId, state.DeviceId, ack))
            _logger.LogWarning("Client update {CommandId} had no open journal entry; its outcome was {Status}: {Message}", state.CommandId, status, message);
        await Report(state, status == "SUCCEEDED" ? UpdatePhases.Completed : UpdatePhases.Failed, message);

        TryDelete(state.StagedPath);
        TryDelete(state.ResultPath);
        _store.Clear();
        await _ipc.BroadcastMessageAsync("UPDATE_STATUS", new { isUpdating = false, version = state.TargetVersion });
        SetPending(Guid.Empty);
        _logger.LogInformation("Client update {CommandId} resolved as {Status}: {Message}", state.CommandId, status, message);
        if (Resolved is { } handler) await handler();
    }

    private Task Report(ClientUpdateState state, string phase, string detail) =>
        _progress.ReportAsync(state.CommandId, phase, detail, CancellationToken.None);

    private async Task<bool> WaitForAsync(Func<bool> condition, TimeSpan limit, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + limit;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) return false;
            await Task.Delay(_options.PollInterval, ct);
        }
        return true;
    }

    private static void TryDelete(string? path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
