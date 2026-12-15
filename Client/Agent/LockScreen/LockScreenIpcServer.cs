using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using GamingCafe.Shared.DTOs;
using GamingCafe.ClientAgent.Security;

namespace GamingCafe.ClientAgent.LockScreen;

public enum UiProbeResult { Responsive, Unsupported, Disconnected, TimedOut }

public enum LockScreenCommandFailure
{
    None,
    NoCompanion,
    RejectedByCompanion,
    TimedOut,
    DeliveryFailed,
    Cancelled
}

public sealed record LockScreenCommandOutcome(bool Accepted, LockScreenObservationSnapshot? Observation,
    LockScreenCommandFailure Failure = LockScreenCommandFailure.None, string? Detail = null);

/// <summary>
/// The "there is no session here" LOCK that the Agent repeats with every state reconciliation. It keeps an idle
/// station locked, but it is not an instruction to end maintenance: an administrator re-lock is any other LOCK.
/// </summary>
public sealed record RoutineLockSync([property: System.Text.Json.Serialization.JsonPropertyName("reason")] string Reason);

public interface ILockScreenIpcServer
{
    void Start();
    void Stop();
    Task BroadcastMessageAsync(string messageType, object? payload = null);
    Task<bool> RequestCommandAsync(string messageType, object? payload, TimeSpan timeout, CancellationToken ct = default);
    Task<LockScreenCommandOutcome> RequestCompletionLockAsync(string reason, TimeSpan timeout, CancellationToken ct = default)
        => Task.FromResult(new LockScreenCommandOutcome(false, GetObservation()));
    Task<UiProbeResult> ProbeUiAsync(TimeSpan timeout, CancellationToken ct = default);
    int? GetConnectedCompanionProcessId();
    Task<bool> HasTrustedSessionAsync(Guid sessionId, CancellationToken ct = default);
    bool HasActiveCustomerSession => false;
    Task<bool> TryEnterRemoteMaintenanceAsync(string? reason, CancellationToken ct = default) => Task.FromResult(false);
    Task<bool> ExitRemoteMaintenanceAsync(string? reason, CancellationToken ct = default) => Task.FromResult(false);
    /// <summary>When the administrator-requested maintenance ends, or null when the station is not in it.</summary>
    DateTimeOffset? RemoteMaintenanceExpiresAtUtc => null;
    LockScreenObservationSnapshot GetObservation();
    event Func<int, Task>? OnExtensionRequested;
    event Func<Task>? OnReconnectRequested { add { } remove { } }
    /// <summary>Customer sign-in request from the Lock Screen: request id, operation, JSON body.</summary>
    event Func<Guid, string?, string?, Task>? OnCustomerRequest { add { } remove { } }
}

/// <summary>
/// Preserves the existing IPC interface for alternate/test implementations
/// while allowing the production server to return a correlated failure reason.
/// A non-production implementation can still expose its Boolean contract; its
/// result is deliberately classified only as an unconfirmed response.
/// </summary>
public static class LockScreenIpcServerExtensions
{
    public static async Task<LockScreenCommandOutcome> RequestCommandOutcomeAsync(
        this ILockScreenIpcServer server, string messageType, object? payload, TimeSpan timeout, CancellationToken ct = default)
    {
        if (server is LockScreenIpcServer production)
            return await production.RequestCommandOutcomeAsync(messageType, payload, timeout, ct);

        var accepted = await server.RequestCommandAsync(messageType, payload, timeout, ct);
        var observation = server.GetObservation();
        var failure = accepted
            ? LockScreenCommandFailure.None
            : observation.CompanionConnected ? LockScreenCommandFailure.DeliveryFailed : LockScreenCommandFailure.NoCompanion;
        return new LockScreenCommandOutcome(accepted, observation, failure,
            accepted ? null : "The IPC implementation returned an unconfirmed response.");
    }
}

public class LockScreenIpcServer : ILockScreenIpcServer, IDisposable
{
    public const int MaxMessageBytes = 16 * 1024;
    private readonly ILogger<LockScreenIpcServer> _logger;
    private readonly string _pipeName;
    private readonly MaintenanceAccess? _maintenance;
    private readonly bool _serviceSession;
    private readonly AdministrativeLockStore? _lockStore;
    private readonly SessionRecoveryStore? _recoveryStore;
    private readonly SemaphoreSlim _transitions = new(1);
    private bool _customerAuthorized;
    private bool _administrativeLock;
    private LockScreenTimeSyncPayload? _lastEntitlement;
    private long? _customerDeadline;
    private uint _companionSession;
    private CancellationTokenSource? _cts;
    private NamedPipeServerStream? _currentPipe;
    private readonly object _lockObj = new();
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _sendGate = new(1);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<LockScreenCommandOutcome>> _pending = new();
    private LockScreenIpcMessage? _lastStateMessage;
    private LockScreenIpcMessage? _lastEnrollmentMessage;
    private LockScreenIpcMessage? _lastBackendConnectionMessage;
    private LockScreenIpcMessage? _lastGameCatalogMessage;
    private LockScreenIpcMessage? _lastTimerSettingsMessage;
    private LockScreenObservationSnapshot? _lastCompanionObservation;
    private bool _enrollmentDenied;
    private bool _remoteMaintenanceActive;
    private DateTimeOffset _remoteMaintenanceExpiresAt;
    public DateTimeOffset? RemoteMaintenanceExpiresAtUtc => _remoteMaintenanceActive ? _remoteMaintenanceExpiresAt : null;
    private static readonly TimeSpan RemoteMaintenanceWindow = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan MaintenanceConfirmationTimeout = TimeSpan.FromSeconds(5);

    public bool HasActiveCustomerSession
    {
        get
        {
            lock (_lockObj)
                return _customerAuthorized && _customerDeadline is long end && end > Environment.TickCount64;
        }
    }

    public event Func<int, Task>? OnExtensionRequested;
    public event Func<Task>? OnReconnectRequested;
    public event Func<Guid, string?, string?, Task>? OnCustomerRequest;

    public LockScreenIpcServer(ILogger<LockScreenIpcServer> logger, string pipeName = "GamingCafe_IPC",
        MaintenanceAccess? maintenance = null)
        : this(logger, pipeName, Process.GetCurrentProcess().SessionId == 0, maintenance)
    {
    }

    internal LockScreenIpcServer(ILogger<LockScreenIpcServer> logger, string pipeName, bool serviceSession,
        MaintenanceAccess? maintenance = null, string? lockStoreDirectory = null)
    {
        _logger = logger;
        _pipeName = pipeName;
        _maintenance = maintenance;
        _serviceSession = serviceSession;
        _lockStore = serviceSession || lockStoreDirectory != null
            ? new AdministrativeLockStore(lockStoreDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe"))
            : null;
        _recoveryStore = serviceSession || lockStoreDirectory != null
            ? new SessionRecoveryStore(lockStoreDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe"))
            : null;
    }

    public void Start()
    {
        lock (_lockObj)
        {
            if (_cts != null) return;
            _administrativeLock = _lockStore?.Load() ?? false;
            // A persisted snapshot alone cannot prove elapsed time across a
            // service/OS restart. Keep it for reconciliation but fail closed.
            if (_recoveryStore?.Load() is not null)
                _lastStateMessage = CreateMessage("LOCK", new { reason = "Session requires authoritative recovery" });
            if (_administrativeLock)
                _lastStateMessage = CreateMessage("LOCK", new { administrativeLock = true, reason = "Administrative lock recovered" });
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _maintenance?.Recover();
            Task.Run(() => ServerLoopAsync(token));
            Task.Run(() => MonitorMaintenanceAsync(token));
            _logger.LogInformation("LockScreen IPC Server started on Named Pipe '{Pipe}'.", _pipeName);
        }
    }

    public void Stop()
    {
        FailPending();
        lock (_lockObj)
        {
            _cts?.Cancel();
            try { _currentPipe?.Dispose(); } catch { }
            _currentPipe = null;
            try { _writer?.Dispose(); } catch { }
            _writer = null;
            _cts = null;
            _lastCompanionObservation = null;
            _logger.LogInformation("LockScreen IPC Server stopped.");
        }
    }

    public LockScreenObservationSnapshot GetObservation()
    {
        lock (_lockObj)
        {
            // Entitlement and pipe connectivity describe intent, not what the
            // interactive desktop actually displays. Only report an observed
            // state supplied by a currently connected companion; otherwise UNKNOWN.
            if (_writer != null && _lastCompanionObservation is { } obs &&
                IsValidObservationState(obs.State) && obs.State != "UNKNOWN")
            {
                return obs with { AdministrativeLock = _administrativeLock, CompanionConnected = true };
            }
            return new LockScreenObservationSnapshot("UNKNOWN", _administrativeLock, _writer != null, DateTime.UtcNow);
        }
    }

    private static bool IsValidObservationState(string? state) =>
        state is "LOCKED" or "UNLOCKED" or "TRANSITIONING" or "ERROR" or "UNKNOWN";

    public async Task BroadcastMessageAsync(string messageType, object? payload = null)
        => await TryBroadcastMessageAsync(messageType, payload);

    public async Task<bool> HasTrustedSessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        await _transitions.WaitAsync(ct);
        try
        {
            if (_enrollmentDenied || sessionId == Guid.Empty || _lastEntitlement?.SessionId != sessionId) return false;
            if (_lastEntitlement.SessionStatus == "PAUSED") return true;
            return _customerAuthorized && _customerDeadline is long deadline && deadline > Environment.TickCount64;
        }
        finally { _transitions.Release(); }
    }

    public async Task<bool> TryBroadcastMessageAsync(string messageType, object? payload)
    {
        await _transitions.WaitAsync();
        try
        {
            if (messageType == DeviceEnrollmentSnapshot.MessageType && payload is DeviceEnrollmentSnapshot enrollment)
            {
                _lastEnrollmentMessage = CreateMessage(messageType, payload);
                _enrollmentDenied = enrollment.IsAuthorizationDenied;
                if (_enrollmentDenied)
                {
                    await RelockAsync("ENROLLMENT_DENIED");
                    _lastStateMessage = null; _customerAuthorized = false; _customerDeadline = null;
                }
                await SendAsync(_lastEnrollmentMessage);
                return true;
            }
            if (messageType == AgentBackendConnectionSnapshot.MessageType)
            {
                _lastBackendConnectionMessage = CreateMessage(messageType, payload);
                await SendAsync(_lastBackendConnectionMessage);
                return true;
            }
            if (messageType == "TIMER_SETTINGS")
            {
                _lastTimerSettingsMessage = CreateMessage(messageType, payload);
                await SendAsync(_lastTimerSettingsMessage);
                return true;
            }
            if (messageType == "GAME_CATALOG")
            {
                var catalog = CreateMessage(messageType, payload);
                // Refreshed every few minutes: send it again only when it changed (a reconnecting companion gets the replay).
                if (_lastGameCatalogMessage?.PayloadJson == catalog.PayloadJson) return true;
                _lastGameCatalogMessage = catalog;
                await SendAsync(_lastGameCatalogMessage);
                return true;
            }
            if (IsTransientNotification(messageType))
            {
                // A notification is delivered but never becomes the state replayed to a (re)connecting companion.
                // Previously it replaced the last LOCK/UNLOCK/TIMESYNC, so a Lock Screen restarted after a counter
                // message, an extension result or a recovery-status broadcast came back locked during a paid session.
                await SendAsync(CreateMessage(messageType, payload));
                return true;
            }
            if (_enrollmentDenied && messageType is "UNLOCK" or "RESUME" or "TIMESYNC") return false;
            if (_maintenance?.ExpiresAtUtc != null || _remoteMaintenanceActive)
            {
                // The heartbeat's "there is no session" sync repeats every few seconds. It must not end maintenance;
                // any other LOCK (administrator re-lock, revoked credential) does.
                if (messageType != "LOCK" || payload is RoutineLockSync) return false;
                _remoteMaintenanceActive = false;
                _maintenance?.End("ADMIN_RELOCK");
            }

            var sync = payload as LockScreenTimeSyncPayload;
            long? boundedDeadline = null;
            if (messageType == "LOCK")
            {
                _customerAuthorized = false;
                _lastEntitlement = null;
            }
            else if (messageType == "PAUSE")
            {
                _customerAuthorized = false;
                _lastEntitlement = sync is { SessionId: var pausedId, RemainingSeconds: >= 0 } && pausedId != Guid.Empty &&
                    string.Equals(sync.SessionStatus, "PAUSED", StringComparison.OrdinalIgnoreCase) ? sync : null;
            }
            else if (messageType is "UNLOCK" or "RESUME" or "TIMESYNC")
            {
                var entitled = sync is { RemainingSeconds: > 0 } && sync.SessionId != Guid.Empty &&
                    string.Equals(sync.SessionStatus, "ACTIVE", StringComparison.OrdinalIgnoreCase);
                if (!entitled || (messageType == "TIMESYNC" && !_customerAuthorized))
                    return false;
                // A duplicate or delayed timer snapshot must not restart the
                // countdown. An increased allocation is the existing signal
                // for a paid extension; ordinary snapshots can only shorten it.
                if (messageType == "TIMESYNC" && _lastEntitlement is { } previous &&
                    previous.SessionId == sync!.SessionId &&
                    sync.AllocatedDurationMinutes <= previous.AllocatedDurationMinutes &&
                    _customerDeadline is long priorDeadline)
                {
                    var now = Environment.TickCount64;
                    boundedDeadline = BoundTimerDeadline(priorDeadline, now, sync.RemainingSeconds);
                    var remaining = Math.Max(0, (boundedDeadline.Value - now) / 1000);
                    if (remaining == 0) return false;
                    sync = new LockScreenTimeSyncPayload
                    {
                        SessionId = sync.SessionId, CustomerName = sync.CustomerName,
                        RemainingSeconds = (int)Math.Min(sync.RemainingSeconds, remaining),
                        AllocatedDurationMinutes = sync.AllocatedDurationMinutes,
                        SessionStatus = sync.SessionStatus, MayClearAdministrativeLock = false
                    };
                    payload = sync;
                }
                _customerAuthorized = true;
                _lastEntitlement = sync;
                if (_administrativeLock)
                {
                    _customerDeadline = boundedDeadline ?? Environment.TickCount64 + (long)sync!.RemainingSeconds * 1000;
                    SaveRecoverySnapshot(sync!);
                    return true;
                }
            }
            if (messageType is "LOCK" or "PAUSE" ||
                payload is LockScreenTimeSyncPayload { SessionStatus: "PAUSED" })
            {
                _customerDeadline = null;
            }
            else if (messageType is "UNLOCK" or "RESUME" or "TIMESYNC")
            {
                int remaining = payload is LockScreenTimeSyncPayload timeSync ? timeSync.RemainingSeconds : 1;
                _customerDeadline = boundedDeadline ?? Environment.TickCount64 + (long)Math.Max(0, remaining) * 1000;
            }

            if (_lastEntitlement is { } entitlement && messageType is "UNLOCK" or "RESUME" or "TIMESYNC" or "PAUSE")
                SaveRecoverySnapshot(entitlement);

            await PublishStateAsync(messageType, payload);
            return true;
        }
        finally
        {
            _transitions.Release();
        }
    }

    internal static bool IsTransientNotification(string messageType) =>
        messageType is "EXTENSION_RESULT" or "PLAYER_MESSAGE" or "RECOVERY_STATUS" or "CONFIG_REFRESHED" or "UPDATE_STATUS" or "CUSTOMER_RESULT";

    internal static long BoundTimerDeadline(long priorDeadline, long now, int remainingSeconds) =>
        Math.Min(priorDeadline, now + (long)Math.Max(0, remainingSeconds) * 1000);

    private void SaveRecoverySnapshot(LockScreenTimeSyncPayload session)
    {
        if (_recoveryStore == null) return;
        try { _recoveryStore.Save(session); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or ArgumentException)
        { _logger.LogWarning("Could not persist session recovery context; restart will remain locked."); }
    }

    private async Task PublishStateAsync(string type, object? payload = null)
    {
        var message = CreateMessage(type, payload);
        _lastStateMessage = message;
        await SendAsync(message);
    }

    private static LockScreenIpcMessage CreateMessage(string type, object? payload, Guid requestId = default) => new()
    {
        MessageType = type,
        PayloadJson = payload == null ? null : JsonSerializer.Serialize(payload),
        RequestId = requestId
    };

    private async Task SendAsync(LockScreenIpcMessage message)
    {
        await _sendGate.WaitAsync();
        try
        {
            StreamWriter? writer;
            lock (_lockObj)
            {
                writer = _writer;
            }

            if (writer != null)
            {
                var json = JsonSerializer.Serialize(message);
                // Two seconds, plus one for every 256 KB (cover art and photos travel in chunks).
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2 + json.Length / (256 * 1024)));
                await WriteAsync(writer, json, timeout.Token);
            }
        }
        catch
        {
            _logger.LogWarning("LockScreen IPC delivery failed.");
            lock (_lockObj)
                _currentPipe?.Dispose();
        }
        finally
        {
            _sendGate.Release();
        }
    }

    public async Task<bool> RequestCommandAsync(string messageType, object? payload, TimeSpan timeout, CancellationToken ct = default) =>
        (await RequestCommandOutcomeAsync(messageType, payload, timeout, ct)).Accepted;

    public async Task<LockScreenCommandOutcome> RequestCommandOutcomeAsync(string messageType, object? payload, TimeSpan timeout, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<LockScreenCommandOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion))
            return new(false, GetObservation(), LockScreenCommandFailure.DeliveryFailed, "Could not allocate a correlated LockScreen request.");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            var message = new LockScreenIpcMessage { MessageType = messageType, CorrelationId = id,
                PayloadJson = payload == null ? null : JsonSerializer.Serialize(payload) };
            await _transitions.WaitAsync(deadline.Token);
            try
            {
                if (_maintenance?.ExpiresAtUtc != null)
                {
                    if (messageType != "LOCK")
                        return new(false, GetObservation(), LockScreenCommandFailure.RejectedByCompanion,
                            "Maintenance mode permits only a re-lock request.");
                    _maintenance.End("ADMIN_RELOCK");
                }
                if (messageType == "LOCK") _remoteMaintenanceActive = false;
                if (_enrollmentDenied && messageType == "UNLOCK")
                    return new(false, GetObservation(), LockScreenCommandFailure.RejectedByCompanion,
                        "Device enrollment is not authorized for unlock.");
                if (messageType == "LOCK")
                {
                    _administrativeLock = true;
                    _lockStore?.Save(true);
                    var locked = new { administrativeLock = true, reason = "Locked by administrator" };
                    message = new LockScreenIpcMessage { MessageType = "LOCK", CorrelationId = id, PayloadJson = JsonSerializer.Serialize(locked) };
                    _lastStateMessage = CreateMessage("LOCK", locked);
                }
                else if (messageType == "UNLOCK")
                {
                    if (!_administrativeLock || !_customerAuthorized || _lastEntitlement == null ||
                        _customerDeadline is not long expiry || expiry <= Environment.TickCount64)
                        return new(false, GetObservation(), LockScreenCommandFailure.RejectedByCompanion,
                            "A current entitled session and administrative lock are required for unlock.");
                    var allowed = new LockScreenTimeSyncPayload
                    {
                        SessionId = _lastEntitlement.SessionId,
                        CustomerName = _lastEntitlement.CustomerName,
                        RemainingSeconds = (int)Math.Max(1, (expiry - Environment.TickCount64) / 1000),
                        AllocatedDurationMinutes = _lastEntitlement.AllocatedDurationMinutes,
                        SessionStatus = _lastEntitlement.SessionStatus,
                        MayClearAdministrativeLock = true
                    };
                    message = new LockScreenIpcMessage { MessageType = "UNLOCK", CorrelationId = id, PayloadJson = JsonSerializer.Serialize(allowed) };
                }
                if (!await TryWriteAsync(message, deadline.Token))
                    return new(false, GetObservation(), LockScreenCommandFailure.NoCompanion,
                        "No connected LockScreen companion is available.");
                var outcome = await completion.Task.WaitAsync(deadline.Token);
                if (messageType == "UNLOCK" && outcome.Accepted)
                {
                    _lockStore?.Save(false);
                    _administrativeLock = false;
                    _lastStateMessage = CreateMessage("UNLOCK", JsonSerializer.Deserialize<LockScreenTimeSyncPayload>(message.PayloadJson!));
                }
                if (!outcome.Accepted)
                    _logger.LogWarning("LockScreen command {MessageType} ({CorrelationId}) was not confirmed: {Failure} {Detail}",
                        messageType, id, outcome.Failure, outcome.Detail);
                return outcome;
            }
            finally
            {
                if (messageType == "UNLOCK" && _administrativeLock)
                    await PublishStateAsync("LOCK", new { administrativeLock = true, reason = "Unlock was not confirmed" });
                _transitions.Release();
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("LockScreen command {MessageType} ({CorrelationId}) timed out waiting for a correlated result.", messageType, id);
            return new(false, GetObservation(), LockScreenCommandFailure.TimedOut,
                "The LockScreen companion did not return a correlated result before the deadline.");
        }
        catch (OperationCanceledException)
        {
            return new(false, GetObservation(), LockScreenCommandFailure.Cancelled, "The LockScreen request was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "LockScreen command {MessageType} ({CorrelationId}) delivery failed.", messageType, id);
            return new(false, GetObservation(), LockScreenCommandFailure.DeliveryFailed,
                $"Local LockScreen IPC delivery failed ({ex.GetType().Name}).");
        }
        finally { _pending.TryRemove(id, out _); }
    }

    public async Task<LockScreenCommandOutcome> RequestCompletionLockAsync(string reason, TimeSpan timeout, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<LockScreenCommandOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion)) return new(false, GetObservation());
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            await _transitions.WaitAsync(deadline.Token);
            try
            {
                if (_maintenance?.ExpiresAtUtc != null || _remoteMaintenanceActive)
                    return new(false, GetObservation());

                // End local customer entitlement without setting _administrativeLock,
                // so a subsequent session on this kiosk can unlock normally.
                _customerAuthorized = false;
                _lastEntitlement = null;
                _customerDeadline = null;
                var lockPayload = new { administrativeLock = _administrativeLock, reason = string.IsNullOrWhiteSpace(reason) ? "Session completed" : reason };
                var message = new LockScreenIpcMessage
                {
                    MessageType = "LOCK",
                    CorrelationId = id,
                    PayloadJson = JsonSerializer.Serialize(lockPayload)
                };
                _lastStateMessage = CreateMessage("LOCK", lockPayload);

                await _sendGate.WaitAsync(deadline.Token);
                try
                {
                    StreamWriter? writer;
                    lock (_lockObj) { writer = _writer; }
                    if (writer == null) return new(false, GetObservation());
                    await WriteAsync(writer, JsonSerializer.Serialize(message), deadline.Token);
                }
                finally { _sendGate.Release(); }

                var outcome = await completion.Task.WaitAsync(deadline.Token);
                bool pipeConnected;
                lock (_lockObj) { pipeConnected = _writer != null; }
                var commandObs = outcome.Observation ?? new LockScreenObservationSnapshot(
                    "UNKNOWN", _administrativeLock, pipeConnected, DateTime.UtcNow, false, "IPC_NO_OBSERVATION");
                return outcome.Accepted
                    ? outcome with { Observation = commandObs }
                    : new(false, commandObs);
            }
            finally { _transitions.Release(); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(false, GetObservation()); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Lock screen completion lock delivery failed.");
            return new(false, GetObservation());
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>Writes one message, split into IPC_CHUNK frames when it is larger than the reader's line limit.</summary>
    private static async Task WriteAsync(StreamWriter writer, string json, CancellationToken ct)
    {
        foreach (var frame in IpcChunking.Frames(json))
            await writer.WriteLineAsync(frame.AsMemory(), ct);
        await writer.FlushAsync(ct);
    }

    private void FailPending()
    {
        foreach (var entry in _pending) entry.Value.TrySetResult(new(false, null));
    }

    public async Task<UiProbeResult> ProbeUiAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<LockScreenCommandOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion)) return UiProbeResult.Disconnected;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            await _sendGate.WaitAsync(deadline.Token);
            try
            {
                StreamWriter? writer;
                lock (_lockObj) writer = _writer;
                if (writer == null) return UiProbeResult.Disconnected;
                await WriteAsync(writer, JsonSerializer.Serialize(new LockScreenIpcMessage
                    { MessageType = "UI_PING", CorrelationId = id }), deadline.Token);
            }
            finally { _sendGate.Release(); }
            return (await completion.Task.WaitAsync(deadline.Token)).Accepted ? UiProbeResult.Responsive : UiProbeResult.Unsupported;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return UiProbeResult.TimedOut; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        { return UiProbeResult.Disconnected; }
        finally { _pending.TryRemove(id, out _); }
    }

    public int? GetConnectedCompanionProcessId()
    {
        if (!_serviceSession) return null;
        lock (_lockObj)
        {
            try
            {
                return _currentPipe is { IsConnected: true } pipe &&
                    IsInstalledCompanion(pipe, _companionSession) &&
                    GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid) && pid <= int.MaxValue
                    ? (int)pid : null;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            { return null; }
        }
    }

    private async Task MonitorMaintenanceAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            bool? lastStatus = null;
            while (await timer.WaitForNextTickAsync(ct))
            {
                await _transitions.WaitAsync(ct);
                try
                {
                    if (_maintenance?.HasExpired == true ||
                        (_remoteMaintenanceActive && DateTimeOffset.UtcNow >= _remoteMaintenanceExpiresAt))
                        await RelockAsync("TIMEOUT_RELOCK");
                    if (_customerAuthorized && _customerDeadline is long end && end <= Environment.TickCount64)
                    {
                        _customerAuthorized = false;
                        _customerDeadline = null;
                        _lastEntitlement = null;
                        await PublishStateAsync("LOCK", new { reason = "Session expired" });
                    }
                    if (_maintenance?.ExpiresAtUtc != null &&
                        _companionSession != WTSGetActiveConsoleSessionId())
                    {
                        await RelockAsync("COMPANION_DISCONNECTED");
                        lock (_lockObj)
                            _currentPipe?.Dispose();
                    }
                    if (_maintenance is { } maintenance && lastStatus != maintenance.AdminLinkConnected)
                    {
                        lastStatus = maintenance.AdminLinkConnected;
                        await SendAsync(CreateMessage("ADMIN_LINK", lastStatus));
                    }
                }
                finally { _transitions.Release(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>
    /// Puts an idle station into maintenance. True only after the Lock Screen confirmed that it shows maintenance mode.
    /// </summary>
    public async Task<bool> TryEnterRemoteMaintenanceAsync(string? reason, CancellationToken ct = default)
    {
        await _transitions.WaitAsync(ct);
        try
        {
            // A paused session is still a paid session.
            if (_enrollmentDenied || (_customerAuthorized && _customerDeadline > Environment.TickCount64) ||
                string.Equals(_lastEntitlement?.SessionStatus, "PAUSED", StringComparison.OrdinalIgnoreCase))
                return false;

            var alreadyActive = _remoteMaintenanceActive;
            var expiresAt = _maintenance?.ExpiresAtUtc ?? DateTimeOffset.UtcNow.Add(RemoteMaintenanceWindow);
            var confirmed = await RequestLockedTransitionAsync("MAINTENANCE_MODE",
                new MaintenanceState(expiresAt, MayClearAdministrativeLock: true), ct);
            if (!confirmed)
            {
                // Fail closed: a screen that may have half-applied the request is told to lock again.
                if (!alreadyActive && _maintenance?.ExpiresAtUtc == null)
                    await PublishStateAsync("LOCK");
                return false;
            }

            _remoteMaintenanceActive = true;
            _remoteMaintenanceExpiresAt = expiresAt;
            _customerAuthorized = false;
            _customerDeadline = null;
            _administrativeLock = false;
            _lockStore?.Save(false);
            _lastStateMessage = CreateMessage("MAINTENANCE_MODE", new MaintenanceState(expiresAt));
            return true;
        }
        finally
        {
            _transitions.Release();
        }
    }

    /// <summary>
    /// Ends maintenance and locks the station. The station is treated as locked even when the Lock Screen does not
    /// answer (it receives the LOCK when it reconnects), but only a confirmed lock is reported as success.
    /// </summary>
    public async Task<bool> ExitRemoteMaintenanceAsync(string? reason, CancellationToken ct = default)
    {
        await _transitions.WaitAsync(ct);
        try
        {
            _remoteMaintenanceActive = false;
            _maintenance?.End("ADMIN_RELOCK");
            _customerAuthorized = false;
            _customerDeadline = null;
            _lastStateMessage = CreateMessage("LOCK", null);
            return await RequestLockedTransitionAsync("LOCK", null, ct);
        }
        finally
        {
            _transitions.Release();
        }
    }

    /// <summary>Sends a state change and waits for the Lock Screen's answer. The caller holds <c>_transitions</c>.</summary>
    private async Task<bool> RequestLockedTransitionAsync(string messageType, object? payload, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<LockScreenCommandOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion)) return false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(MaintenanceConfirmationTimeout);
            var message = CreateMessage(messageType, payload);
            message.CorrelationId = id;
            if (!await TryWriteAsync(message, deadline.Token)) return false;
            var outcome = await completion.Task.WaitAsync(deadline.Token);
            if (!outcome.Accepted)
                _logger.LogWarning("LockScreen did not apply {MessageType}: {Failure} {Detail}",
                    messageType, outcome.Failure, outcome.Detail);
            return outcome.Accepted;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning("LockScreen did not confirm {MessageType} in time.", messageType);
            return false;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "LockScreen {MessageType} delivery failed.", messageType);
            return false;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    /// <summary>Writes to the connected Lock Screen; false when none is connected.</summary>
    private async Task<bool> TryWriteAsync(LockScreenIpcMessage message, CancellationToken ct)
    {
        await _sendGate.WaitAsync(ct);
        try
        {
            StreamWriter? writer;
            lock (_lockObj) { writer = _writer; }
            if (writer == null) return false;
            await WriteAsync(writer, JsonSerializer.Serialize(message), ct);
            return true;
        }
        finally { _sendGate.Release(); }
    }

    private async Task RelockAsync(string reason)
    {
        if (_maintenance?.ExpiresAtUtc == null && !_remoteMaintenanceActive) return;
        _remoteMaintenanceActive = false;
        _maintenance?.End(reason);
        _customerAuthorized = false;
        _customerDeadline = null;
        await PublishStateAsync("LOCK");
    }

    private async Task ServerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            bool companionConnected = false;
            try
            {
                var pipeSecurity = new PipeSecurity();
                using var identity = WindowsIdentity.GetCurrent();
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    identity.User ?? throw new InvalidOperationException("Pipe server identity has no user SID."),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                // Administrators: FullControl
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                // Remote logons cannot use the local Lock Screen pipe.
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Deny));
                var serviceSession = _serviceSession;
                if (serviceSession)
                    pipeSecurity.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
                var consoleSession = serviceSession ? WTSGetActiveConsoleSessionId() : 0;
                if (serviceSession)
                {
                    var consoleUser = GetConsoleUser(consoleSession);
                    if (consoleUser is null)
                    {
                        await Task.Delay(2000, ct);
                        continue;
                    }

                    pipeSecurity.AddAccessRule(new PipeAccessRule(consoleUser,
                        PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize | PipeAccessRights.ReadPermissions,
                        AccessControlType.Allow));
                }

                using var pipeServer = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 4096,
                    outBufferSize: 4096,
                    pipeSecurity);

                _logger.LogInformation("Waiting for LockScreen Companion to connect to Named Pipe '{Pipe}'...", _pipeName);
                using var accept = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (serviceSession)
                    accept.CancelAfter(TimeSpan.FromSeconds(5));
                try
                {
                    await pipeServer.WaitForConnectionAsync(accept.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    continue;
                }
                if (serviceSession && !IsInstalledCompanion(pipeServer, consoleSession))
                {
                    _logger.LogWarning("Rejected a local pipe peer outside the installed Lock Screen in the active console session.");
                    continue;
                }
                _logger.LogInformation("LockScreen Companion connected successfully via Named Pipe.");

                await _transitions.WaitAsync(ct);
                try
                {
                    lock (_lockObj)
                    {
                        _currentPipe = pipeServer;
                        _companionSession = consoleSession;
                        _writer = new StreamWriter(pipeServer, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                        companionConnected = true;
                    }
                    if (_lastEnrollmentMessage is { } enrollmentMessage)
                        await SendAsync(enrollmentMessage);
                    if (_lastBackendConnectionMessage is { } connectionMessage)
                        await SendAsync(connectionMessage);
                    if (_lastTimerSettingsMessage is { } timerMessage)
                        await SendAsync(timerMessage);
                    if (_lastGameCatalogMessage is { } catalogMessage)
                        await SendAsync(catalogMessage);
                    if (!_enrollmentDenied && _lastStateMessage is { } replayMessage)
                    {
                        if (_administrativeLock)
                            await SendAsync(CreateMessage("LOCK", new { administrativeLock = true, reason = "Administrative lock recovered" }));
                        else if (replayMessage.MessageType is "UNLOCK" or "RESUME" or "TIMESYNC")
                        {
                            if (_customerDeadline is long end && end > Environment.TickCount64 && _lastEntitlement is { } entitlement)
                            {
                                var remaining = (int)Math.Max(1, (end - Environment.TickCount64) / 1000);
                                await SendAsync(CreateMessage("UNLOCK", new LockScreenTimeSyncPayload {
                                    SessionId = entitlement.SessionId, CustomerName = entitlement.CustomerName,
                                    RemainingSeconds = remaining, AllocatedDurationMinutes = entitlement.AllocatedDurationMinutes,
                                    SessionStatus = entitlement.SessionStatus, MayClearAdministrativeLock = true }));
                            }
                            else await SendAsync(CreateMessage("LOCK", new { reason = "Session expired" }));
                        }
                        else await SendAsync(replayMessage);
                    }
                    if (_maintenance is { } maintenance)
                        await SendAsync(CreateMessage("ADMIN_LINK", maintenance.AdminLinkConnected));
                }
                finally { _transitions.Release(); }

                using var reader = new StreamReader(pipeServer, Encoding.UTF8, false, 4096, leaveOpen: true);
                // Requests may wait for the state lock, which a command in flight holds until this loop reads its
                // result. So results and observations are handled here, and everything else in order on the side.
                var requests = Channel.CreateBounded<LockScreenIpcMessage>(64);
                using var closed = new CancellationTokenSource();
                var handling = HandleRequestsAsync(requests.Reader, serviceSession, closed.Token);
                try
                {
                    while (!ct.IsCancellationRequested && pipeServer.IsConnected)
                    {
                        string? line = await ReadBoundedLineAsync(reader, MaxMessageBytes, ct);
                        if (string.IsNullOrWhiteSpace(line)) break;
                        if (serviceSession && WTSGetActiveConsoleSessionId() != consoleSession)
                            break;

                        try
                        {
                            var incoming = JsonSerializer.Deserialize<LockScreenIpcMessage>(line);
                            if (incoming == null) continue;
                            if (incoming.MessageType is "COMMAND_RESULT" or "KIOSK_OBSERVATION")
                                await HandleIncomingMessageAsync(incoming, serviceSession);
                            else if (!requests.Writer.TryWrite(incoming))
                                _logger.LogWarning("Too many pending LockScreen requests; one was dropped.");
                        }
                        catch
                        {
                            _logger.LogWarning("Invalid LockScreen IPC request.");
                        }
                    }
                }
                finally
                {
                    // Nothing queued by this connection may run once it is gone (for example a maintenance sign-in).
                    closed.Cancel();
                    requests.Writer.TryComplete();
                    FailPending();
                    await handling;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "LockScreen IPC pipe disconnect or error. Re-initializing server in 2s...");
                await Task.Delay(2000, ct);
            }
            finally
            {
                FailPending();
                lock (_lockObj)
                {
                    try { _currentPipe?.Dispose(); } catch { }
                    _currentPipe = null;
                    try { _writer?.Dispose(); } catch { }
                    _writer = null;
                    _lastCompanionObservation = null;
                }
                if (companionConnected)
                {
                    await _transitions.WaitAsync();
                    try { await RelockAsync("COMPANION_DISCONNECTED"); }
                    finally { _transitions.Release(); }
                }
            }
        }
    }

    private async Task HandleRequestsAsync(ChannelReader<LockScreenIpcMessage> requests, bool serviceSession, CancellationToken closed)
    {
        await foreach (var request in requests.ReadAllAsync(CancellationToken.None))
        {
            if (closed.IsCancellationRequested) continue;
            try { await HandleIncomingMessageAsync(request, serviceSession); }
            catch { _logger.LogWarning("Invalid LockScreen IPC request."); }
        }
    }

    private static SecurityIdentifier? GetConsoleUser(uint session)
    {
        if (session is 0 or uint.MaxValue || !WTSQueryUserToken(session, out var token))
            return null;
        try
        {
            using var user = new WindowsIdentity(token);
            return user.User;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static bool IsInstalledCompanion(NamedPipeServerStream pipe, uint session)
    {
        if (WTSGetActiveConsoleSessionId() != session ||
            !GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid))
            return false;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "GamingCafe", "LockScreen", "GamingCafe.LockScreen.exe");
            return process.SessionId == session &&
                string.Equals(process.MainModule?.FileName, installed, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr token);

    private async Task HandleIncomingMessageAsync(LockScreenIpcMessage msg, bool trustedServiceSession)
    {
        if (msg.MessageType == "COMMAND_RESULT" && msg.CorrelationId is Guid id && msg.Succeeded.HasValue)
        {
            LockScreenObservationSnapshot? obs = null;
            if (msg.Observation is { } incoming &&
                incoming.State?.Trim().ToUpperInvariant() is { } incomingState &&
                IsValidObservationState(incomingState))
            {
                obs = incoming with
                {
                    State = incomingState,
                    AdministrativeLock = _administrativeLock,
                    CompanionConnected = true,
                    ObservedAtUtc = incoming.ObservedAtUtc == default ? DateTime.UtcNow : incoming.ObservedAtUtc
                };
                lock (_lockObj)
                {
                    if (_writer != null) _lastCompanionObservation = obs;
                }
            }
            if (_pending.TryGetValue(id, out var completion))
                completion.TrySetResult(new LockScreenCommandOutcome(msg.Succeeded.Value, obs,
                    msg.Succeeded.Value ? LockScreenCommandFailure.None : LockScreenCommandFailure.RejectedByCompanion,
                    msg.ErrorMessage));
            return;
        }
        if (msg.MessageType == "KIOSK_OBSERVATION" && msg.Observation is { } reported &&
            reported.State?.Trim().ToUpperInvariant() is { } reportedState &&
            IsValidObservationState(reportedState))
        {
            lock (_lockObj)
            {
                if (_writer != null)
                {
                    _lastCompanionObservation = reported with
                    {
                        State = reportedState,
                        AdministrativeLock = _administrativeLock,
                        CompanionConnected = true,
                        ObservedAtUtc = reported.ObservedAtUtc == default ? DateTime.UtcNow : reported.ObservedAtUtc
                    };
                }
            }
            return;
        }
        _logger.LogInformation("Received IPC message from LockScreen Companion: '{Type}'", msg.MessageType);
        if (trustedServiceSession && _maintenance is { } maintenance &&
            msg.MessageType is "MAINTENANCE_AUTH" or "MAINTENANCE_RELOCK")
        {
            await _transitions.WaitAsync();
            try
            {
                if (msg.MessageType == "MAINTENANCE_RELOCK")
                {
                    await RelockAsync("MANUAL_RELOCK");
                    return;
                }

                bool customerSessionLocked = !_customerAuthorized || _customerDeadline <= Environment.TickCount64;
                var state = !_administrativeLock && !_enrollmentDenied && customerSessionLocked && maintenance.ExpiresAtUtc == null
                    ? maintenance.Authenticate(JsonSerializer.Deserialize<string>(msg.PayloadJson ?? "null"))
                    : null;
                if (state != null)
                {
                    _customerAuthorized = false;
                    _customerDeadline = null;
                    await PublishStateAsync("MAINTENANCE_MODE", state);
                }
                await SendAsync(CreateMessage("MAINTENANCE_RESULT", state != null, msg.RequestId));
            }
            finally { _transitions.Release(); }
            return;
        }

        if (msg.MessageType == "RECOVERY_RECONNECT" &&
            (_maintenance?.ExpiresAtUtc != null || _remoteMaintenanceActive || !trustedServiceSession))
        {
            if (OnReconnectRequested is { } reconnectHandlers)
                foreach (Func<Task> handler in reconnectHandlers.GetInvocationList())
                    await handler();
            return;
        }

        if (msg.MessageType == "INSTALL_MODE_START" &&
            (_maintenance?.ExpiresAtUtc != null || _remoteMaintenanceActive))
        {
            var until = _maintenance?.ExpiresAtUtc ?? DateTimeOffset.UtcNow.AddMinutes(30);
            await PublishStateAsync("MAINTENANCE_MODE",
                new MaintenanceState(until, MayClearAdministrativeLock: _remoteMaintenanceActive));
            return;
        }

        if (msg.MessageType == "CUSTOMER_REQUEST" && msg.RequestId != Guid.Empty)
        {
            string? operation = null, body = null;
            if (!string.IsNullOrEmpty(msg.PayloadJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(msg.PayloadJson);
                    if (doc.RootElement.TryGetProperty("operation", out var op) && op.ValueKind == JsonValueKind.String) operation = op.GetString();
                    if (doc.RootElement.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.Object) body = b.GetRawText();
                }
                catch (JsonException) { }
            }
            if (OnCustomerRequest is { } customerHandlers)
                foreach (Func<Guid, string?, string?, Task> handler in customerHandlers.GetInvocationList())
                    await handler(msg.RequestId, operation, body);
            return;
        }

        if (msg.MessageType.Equals("EXTENSION_REQUEST", StringComparison.OrdinalIgnoreCase))
        {
            int minutes = 30;
            if (!string.IsNullOrEmpty(msg.PayloadJson))
            {
                try
                {
                    using var doc = JsonDocument.Parse(msg.PayloadJson);
                    if (doc.RootElement.TryGetProperty("minutes", out var prop) && prop.TryGetInt32(out int parsed))
                    {
                        minutes = Math.Clamp(parsed, 1, 480);
                    }
                }
                catch { }
            }
            if (OnExtensionRequested is { } handlers)
                foreach (Func<int, Task> handler in handlers.GetInvocationList())
                    await handler(minutes);
        }
    }

    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[1];
        while (!ct.IsCancellationRequested)
        {
            int read = await reader.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0)
            {
                return sb.Length > 0 ? sb.ToString() : null;
            }
            char c = buffer[0];
            if (c == '\n')
            {
                return sb.ToString().TrimEnd('\r');
            }
            if (sb.Length == maxChars) throw new InvalidDataException("IPC message exceeds the maximum length.");
            sb.Append(c);
        }
        return null;
    }

    public void Dispose()
    {
        Stop();
    }
}
