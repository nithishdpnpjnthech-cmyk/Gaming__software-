using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.LockScreen;

public interface ILockScreenIpcServer
{
    void Start();
    void Stop();
    Task BroadcastMessageAsync(string messageType, object? payload = null);
    event Action<int>? OnExtensionRequested;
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
    private LockScreenIpcMessage? _lastStateMessage;

    public event Action<int>? OnExtensionRequested;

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
            Task.Run(() => ServerLoopAsync(_cts.Token));
            _logger.LogInformation("LockScreen IPC Server started on Named Pipe 'GamingCafe_IPC'.");
        }
    }

    public void Stop()
    {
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

        try
        {
            StreamWriter? writer;
            lock (_lockObj)
            {
                _lastStateMessage = msg;
                writer = _writer;
            }

            if (writer != null)
            {
                string json = JsonSerializer.Serialize(msg);
                await writer.WriteLineAsync(json);
                await writer.FlushAsync();
                _logger.LogDebug("Dispatched IPC message '{Type}' to LockScreen Companion.", messageType);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to broadcast IPC message '{Type}' to LockScreen Companion.", messageType);
        }
    }

    private async Task ServerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var pipeSecurity = new PipeSecurity();
                // SYSTEM: FullControl
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                // Administrators: FullControl
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    PipeAccessRights.FullControl,
                    AccessControlType.Allow));
                // Interactive Users: ReadWrite
                pipeSecurity.AddAccessRule(new PipeAccessRule(
                    new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
                    PipeAccessRights.ReadWrite,
                    AccessControlType.Allow));

                var pipeServer = NamedPipeServerStreamAcl.Create(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 4096,
                    outBufferSize: 4096,
                    pipeSecurity);

                _logger.LogInformation("Waiting for LockScreen Companion to connect to Named Pipe '{Pipe}'...", _pipeName);
                await pipeServer.WaitForConnectionAsync(ct);
                _logger.LogInformation("LockScreen Companion connected successfully via Named Pipe.");

                LockScreenIpcMessage? replayMsg;
                StreamWriter connectedWriter;
                lock (_lockObj)
                {
                    _currentPipe = pipeServer;
                    connectedWriter = new StreamWriter(pipeServer, Encoding.UTF8, 4096, leaveOpen: true) { AutoFlush = true };
                    _writer = connectedWriter;
                    replayMsg = _lastStateMessage;
                }

                // Replay latest state immediately on connect/reconnect
                if (replayMsg != null)
                {
                    await connectedWriter.WriteLineAsync(JsonSerializer.Serialize(replayMsg));
                    await connectedWriter.FlushAsync();
                }

                using var reader = new StreamReader(pipeServer, Encoding.UTF8, false, 4096, leaveOpen: true);
                while (!ct.IsCancellationRequested && pipeServer.IsConnected)
                {
                    string? line = await ReadBoundedLineAsync(reader, MaxMessageBytes, ct);
                    if (string.IsNullOrWhiteSpace(line)) break;

                    try
                    {
                        var incoming = JsonSerializer.Deserialize<LockScreenIpcMessage>(line);
                        if (incoming != null)
                        {
                            HandleIncomingMessage(incoming);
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

    private void HandleIncomingMessage(LockScreenIpcMessage msg)
    {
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
            OnExtensionRequested?.Invoke(minutes);
        }
    }

    private static async Task<string?> ReadBoundedLineAsync(StreamReader reader, int maxChars, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var buffer = new char[1];
        while (!ct.IsCancellationRequested)
        {
            int read = await reader.ReadAsync(buffer, 0, 1);
            if (read == 0)
            {
                return sb.Length > 0 ? sb.ToString() : null;
            }
            char c = buffer[0];
            if (c == '\n')
            {
                return sb.ToString().TrimEnd('\r');
            }
            if (sb.Length < maxChars)
            {
                sb.Append(c);
            }
        }
        return null;
    }

    public void Dispose()
    {
        Stop();
    }
}
