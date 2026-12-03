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
using System.Threading.Tasks;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.LockScreen;

public interface ILockScreenIpcServer
{
    void Start();
    void Stop();
    Task BroadcastMessageAsync(string messageType, object? payload = null);
    Task<bool> RequestCommandAsync(string messageType, object? payload, TimeSpan timeout, CancellationToken ct = default);
    event Func<int, Task>? OnExtensionRequested;
}

public class LockScreenIpcServer : ILockScreenIpcServer, IDisposable
{
    public const int MaxMessageBytes = 16 * 1024;
    private readonly ILogger<LockScreenIpcServer> _logger;
    private readonly string _pipeName;
    private CancellationTokenSource? _cts;
    private NamedPipeServerStream? _currentPipe;
    private readonly object _lockObj = new();
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _sendGate = new(1);
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _pending = new();
    private LockScreenIpcMessage? _lastStateMessage;
    private LockScreenIpcMessage? _lastEnrollmentMessage;
    private LockScreenIpcMessage? _lastBackendConnectionMessage;
    private bool _enrollmentDenied;

    public event Func<int, Task>? OnExtensionRequested;

    public LockScreenIpcServer(ILogger<LockScreenIpcServer> logger, string pipeName = "GamingCafe_IPC")
    {
        _logger = logger;
        _pipeName = pipeName;
    }

    public void Start()
    {
        lock (_lockObj)
        {
            if (_cts != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(() => ServerLoopAsync(token));
            _logger.LogInformation("LockScreen IPC Server started on Named Pipe '{Pipe}'.", _pipeName);
        }
    }

    public void Stop()
    {
        FailPending();
        lock (_lockObj)
        {
            _cts?.Cancel();
            try { _writer?.Dispose(); } catch { }
            _writer = null;
            try { _currentPipe?.Dispose(); } catch { }
            _currentPipe = null;
            _cts = null;
            _logger.LogInformation("LockScreen IPC Server stopped.");
        }
    }

    public async Task BroadcastMessageAsync(string messageType, object? payload = null)
    {
        var msg = new LockScreenIpcMessage
        {
            MessageType = messageType,
            PayloadJson = payload != null ? JsonSerializer.Serialize(payload) : null,
            TimestampUtc = DateTime.UtcNow
        };

        await _sendGate.WaitAsync();
        try
        {
            StreamWriter? writer;
            lock (_lockObj)
            {
                if (messageType == DeviceEnrollmentSnapshot.MessageType && payload is DeviceEnrollmentSnapshot enrollment)
                {
                    _lastEnrollmentMessage = msg;
                    _enrollmentDenied = enrollment.IsAuthorizationDenied;
                    if (_enrollmentDenied) _lastStateMessage = null;
                }
                else if (messageType == AgentBackendConnectionSnapshot.MessageType)
                {
                    _lastBackendConnectionMessage = msg;
                }
                else if (!_enrollmentDenied)
                {
                    _lastStateMessage = msg;
                }
                writer = _writer;
            }

            if (writer != null)
            {
                string json = JsonSerializer.Serialize(msg);
                await WriteAsync(writer, json, CancellationToken.None);
                _logger.LogDebug("Dispatched IPC message '{Type}' to LockScreen Companion.", messageType);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to broadcast IPC message '{Type}' to LockScreen Companion.", messageType);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    public async Task<bool> RequestCommandAsync(string messageType, object? payload, TimeSpan timeout, CancellationToken ct = default)
    {
        var id = Guid.NewGuid();
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(id, completion)) return false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);
            var message = new LockScreenIpcMessage { MessageType = messageType, CorrelationId = id,
                PayloadJson = payload == null ? null : JsonSerializer.Serialize(payload) };
            await _sendGate.WaitAsync(deadline.Token);
            try
            {
                StreamWriter? writer;
                lock (_lockObj)
                {
                    writer = _writer;
                    // A previous session notification must not undo a later command on reconnect.
                    _lastStateMessage = null;
                }
                if (writer == null) return false;
                await WriteAsync(writer, JsonSerializer.Serialize(message), deadline.Token);
            }
            finally
            {
                _sendGate.Release();
            }
            return await completion.Task.WaitAsync(deadline.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "Lock screen command delivery failed.");
            return false;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private static async Task WriteAsync(StreamWriter writer, string json, CancellationToken ct)
    {
        await writer.WriteLineAsync(json.AsMemory(), ct);
        await writer.FlushAsync(ct);
    }

    private void FailPending()
    {
        foreach (var entry in _pending) entry.Value.TrySetResult(false);
    }

    private async Task ServerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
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
                var serviceSession = Process.GetCurrentProcess().SessionId == 0;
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
                        PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, AccessControlType.Allow));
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

                using var connectedWriter = new StreamWriter(pipeServer, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                await _sendGate.WaitAsync(ct);
                try
                {
                    lock (_lockObj)
                    {
                        _currentPipe = pipeServer;
                        _writer = connectedWriter;
                    }

                    // Replay enrollment first so a denied device cannot replay an active session.
                    if (_lastEnrollmentMessage != null)
                        await connectedWriter.WriteLineAsync(JsonSerializer.Serialize(_lastEnrollmentMessage));
                    if (_lastBackendConnectionMessage != null)
                        await connectedWriter.WriteLineAsync(JsonSerializer.Serialize(_lastBackendConnectionMessage));
                    if (_lastStateMessage != null)
                        await connectedWriter.WriteLineAsync(JsonSerializer.Serialize(_lastStateMessage));
                }
                finally
                {
                    _sendGate.Release();
                }

                using var reader = new StreamReader(pipeServer, Encoding.UTF8, false, 4096, leaveOpen: true);
                while (!ct.IsCancellationRequested && pipeServer.IsConnected)
                {
                    string? line = await ReadBoundedLineAsync(reader, MaxMessageBytes, ct);
                    if (string.IsNullOrWhiteSpace(line)) break;
                    if (serviceSession && WTSGetActiveConsoleSessionId() != consoleSession)
                        break;

                    try
                    {
                        var incoming = JsonSerializer.Deserialize<LockScreenIpcMessage>(line);
                        if (incoming != null)
                        {
                            await HandleIncomingMessageAsync(incoming);
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to parse incoming IPC message from Companion.");
                    }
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
                    try { _writer?.Dispose(); } catch { }
                    _writer = null;
                    try { _currentPipe?.Dispose(); } catch { }
                    _currentPipe = null;
                }
            }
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

    private async Task HandleIncomingMessageAsync(LockScreenIpcMessage msg)
    {
        if (msg.MessageType == "COMMAND_RESULT" && msg.CorrelationId is Guid id && msg.Succeeded.HasValue)
        {
            if (_pending.TryGetValue(id, out var completion)) completion.TrySetResult(msg.Succeeded.Value);
            return;
        }
        _logger.LogInformation("Received IPC message from LockScreen Companion: '{Type}'", msg.MessageType);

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
