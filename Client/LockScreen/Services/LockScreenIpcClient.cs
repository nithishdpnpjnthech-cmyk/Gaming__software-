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
    private readonly object _lifecycleLock = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private CancellationTokenSource? _cts;
    private Task? _clientLoopTask;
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
        lock (_lifecycleLock)
        {
            if (_clientLoopTask is { IsCompleted: false }) return;
            _cts?.Dispose();
            var cancellation = new CancellationTokenSource();
            _cts = cancellation;
            _clientLoopTask = Task.Run(() => ClientLoopAsync(cancellation.Token));
            _ = _clientLoopTask.ContinueWith(task =>
            {
                _ = task.Exception;
                cancellation.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    public void Stop()
    {
        CancellationTokenSource? cancellation;
        lock (_lifecycleLock)
        {
            cancellation = _cts;
            _cts = null;
        }
        cancellation?.Cancel();
        CleanupPipe();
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
            NamedPipeClientStream? pipe = null;
            try
            {
                pipe = new NamedPipeClientStream(".", _pipeName,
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
                CompanionDiagnostics.Record("IPC", $"connected to the Agent pipe '{_pipeName}'");
                NotifyConnectionChanged(true);

                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
                var chunks = new IpcChunkAssembler(); // per connection: a partial message never survives a reconnect
                while (!ct.IsCancellationRequested && pipe.IsConnected)
                {
                    string? line = await ReadBoundedLineAsync(reader, MaxMessageBytes, ct);
                    if (line == null) break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    try
                    {
                        var msg = JsonSerializer.Deserialize<LockScreenIpcMessage>(line);
                        if (msg?.MessageType == IpcChunking.MessageType) msg = chunks.Add(msg);
                        if (msg != null && !string.IsNullOrWhiteSpace(msg.MessageType))
                        {
                            if (msg.CorrelationId.HasValue)
                                await HandleCorrelatedCommandAsync(msg);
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
            catch (Exception ex)
            {
                // Pipe unavailable; retry with bounded backoff. Recorded once per distinct cause.
                CompanionDiagnostics.Record("IPC", ex switch
                {
                    TimeoutException => $"the Agent pipe '{_pipeName}' is not available (is the GamingCafeClientAgent service running?)",
                    UnauthorizedAccessException => $"the pipe '{_pipeName}' is not owned by the Agent service (LocalSystem); connection refused",
                    _ => $"connection to '{_pipeName}' failed ({ex.GetType().Name})"
                });
            }
            finally
            {
                NotifyConnectionChanged(false);
                CleanupPipe(pipe);
                try { pipe?.Dispose(); } catch { }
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

    private async Task HandleCorrelatedCommandAsync(LockScreenIpcMessage message)
    {
        bool succeeded = false;
        string? error = null;
        LockScreenObservationSnapshot? observation = null;
        try
        {
            if (OnCommandReceived is { } handler)
                succeeded = await handler(message);
            else
                error = "No LockScreen command handler is registered.";

            if (succeeded && ObservationProvider != null)
            {
                try
                {
                    observation = ObservationProvider(message);
                }
                catch (Exception ex)
                {
                    // A state change without a usable UI observation cannot be
                    // confirmed as an executed protection command.
                    succeeded = false;
                    error = $"LockScreen observation fault: {ex.GetType().Name}.";
                }
            }
        }
        catch (Exception ex)
        {
            succeeded = false;
            error = $"LockScreen command handler fault: {ex.GetType().Name}.";
        }

        if (!succeeded && error == null)
            error = "LockScreen rejected the requested state transition.";

        var sent = await SendMessageAsync(new LockScreenIpcMessage
        {
            MessageType = "COMMAND_RESULT",
            CorrelationId = message.CorrelationId,
            Succeeded = succeeded,
            ErrorMessage = error,
            Observation = observation
        });
        if (!sent)
            Reconnect();
    }

    private void NotifyConnectionChanged(bool connected)
    {
        if (OnConnectionChanged is not { } handlers) return;
        foreach (Action<bool> handler in handlers.GetInvocationList())
        {
            try { handler(connected); }
            catch { /* A closing WPF window must not fault the IPC reconnect loop. */ }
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

    private void CleanupPipe(NamedPipeClientStream? expectedPipe = null)
    {
        lock (_writeLock)
        {
            if (expectedPipe != null && !ReferenceEquals(_pipe, expectedPipe)) return;
            var pipe = _pipe;
            var writer = _writer;
            _pipe = null;
            _writer = null;
            try { writer?.Dispose(); } catch { }
            try { pipe?.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        Stop();
    }
}
