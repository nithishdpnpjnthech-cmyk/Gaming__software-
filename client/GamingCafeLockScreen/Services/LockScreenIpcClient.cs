using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.LockScreen.Services;

/// <summary>
/// Named Pipe IPC client connecting to the Client Agent's GamingCafe_IPC server.
/// Handles automatic reconnection, bounded line reads, and malformed message resilience.
/// </summary>
public class LockScreenIpcClient : IDisposable
{
    public const int MaxMessageBytes = 16 * 1024;
    private readonly string _pipeName;
    private readonly object _writeLock = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private CancellationTokenSource? _cts;
    private NamedPipeClientStream? _pipe;
    private StreamWriter? _writer;

    public event Action<LockScreenIpcMessage>? OnMessageReceived;
    public event Func<LockScreenIpcMessage, Task<bool>>? OnCommandReceived;
    public Func<LockScreenIpcMessage, LockScreenObservationSnapshot?>? ObservationProvider { get; set; }
    public event Action<bool>? OnConnectionChanged;

    public LockScreenIpcClient(string pipeName = "GamingCafe_IPC")
    {
        _pipeName = pipeName;
    }

    public void Start()
    {
        if (_cts != null) return;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        Task.Run(() => ClientLoopAsync(token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        CleanupPipe();
        _cts = null;
    }

    public void Reconnect()
    {
        lock (_writeLock)
            _pipe?.Dispose();
    }

    public async Task<bool> SendExtensionRequestAsync(int additionalMinutes)
    {
        var msg = new LockScreenIpcMessage
        {
            MessageType = "EXTENSION_REQUEST",
            PayloadJson = JsonSerializer.Serialize(new { minutes = additionalMinutes }),
            TimestampUtc = DateTime.UtcNow
        };

        return await SendMessageAsync(msg);
    }

    public async Task<bool> SendMessageAsync(LockScreenIpcMessage message)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await _sendGate.WaitAsync(timeout.Token); }
        catch (OperationCanceledException) { return false; }
        try
        {
            StreamWriter? writer;
            lock (_writeLock)
            {
                writer = _writer;
            }

            if (writer == null) return false;
            string json = JsonSerializer.Serialize(message);
            await writer.WriteLineAsync(json.AsMemory(), timeout.Token);
            await writer.FlushAsync(timeout.Token);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private async Task ClientLoopAsync(CancellationToken ct)
    {
        int backoffMs = 1000;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", _pipeName,
                    PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize | PipeAccessRights.ReadPermissions,
                    PipeOptions.Asynchronous,
                    TokenImpersonationLevel.Identification, HandleInheritability.None);
                await pipe.ConnectAsync(3000, ct);
                if (_pipeName == "GamingCafe_IPC" &&
                    !(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner &&
                      owner.IsWellKnown(WellKnownSidType.LocalSystemSid)))
                    throw new UnauthorizedAccessException();

                lock (_writeLock)
                {
                    _pipe = pipe;
                    _writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
                }

                backoffMs = 1000;
                OnConnectionChanged?.Invoke(true);

                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                while (!ct.IsCancellationRequested && pipe.IsConnected)
                {
                    string? line = await ReadBoundedLineAsync(reader, MaxMessageBytes, ct);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    try
                    {
                        var msg = JsonSerializer.Deserialize<LockScreenIpcMessage>(line);
                        if (msg != null && !string.IsNullOrWhiteSpace(msg.MessageType))
                        {
                            if (msg.CorrelationId.HasValue)
                            {
                                bool succeeded = false;
                                try
                                {
                                    if (OnCommandReceived is { } handler)
                                        succeeded = await handler(msg);
                                }
                                catch { succeeded = false; }
                                var observation = succeeded ? ObservationProvider?.Invoke(msg) : null;
                                await SendMessageAsync(new LockScreenIpcMessage
                                {
                                    MessageType = "COMMAND_RESULT", CorrelationId = msg.CorrelationId,
                                    Succeeded = succeeded, Observation = observation
                                });
                            }
                            else OnMessageReceived?.Invoke(msg);
                        }
                    }
                    catch
                    {
                        // Ignore malformed JSON frames without crashing client loop
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                // Pipe unavailable; retry with bounded backoff
            }
            finally
            {
                OnConnectionChanged?.Invoke(false);
                CleanupPipe();
            }

            try
            {
                await Task.Delay(backoffMs, ct);
                backoffMs = Math.Min(backoffMs * 2, 5000);
            }
            catch (OperationCanceledException)
            {
                break;
            }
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

    private void CleanupPipe()
    {
        lock (_writeLock)
        {
            try { _pipe?.Dispose(); } catch { }
            _pipe = null;
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
