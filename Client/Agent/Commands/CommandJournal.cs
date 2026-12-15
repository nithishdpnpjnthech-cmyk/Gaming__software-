using System.Security.Cryptography;
using System.Text.Json;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.Commands;

// Persist intent before execution. An interrupted command is never retried automatically:
// its actual outcome is unknown and must be reviewed by an administrator.
public sealed class CommandJournal
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<Guid, Entry>? _entries;

    public CommandJournal() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe")) { }
    public CommandJournal(string directory) { _path = Path.Combine(directory, "command-journal.bin"); }

    private sealed class Entry
    {
        public Guid DeviceId { get; set; }
        public string CommandType { get; set; } = "";
        public string? Reason { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
        public Guid? SessionId { get; set; }
        public long? DeviceRevision { get; set; }
        public long? SessionRevision { get; set; }
        public bool Acknowledged { get; set; }
        public bool Rejected { get; set; }
        public CommandAckDto? Result { get; set; }
    }

    public sealed record PendingAckEntry(
        Guid CommandId,
        Guid DeviceId,
        string CommandType,
        string? Reason,
        DateTime ExpiresAtUtc,
        Guid? SessionId,
        long? DeviceRevision,
        long? SessionRevision,
        CommandAckDto? Result);

    public async Task<CommandAckDto> ExecuteOnceAsync(DeviceCommandDto command, Func<Task<CommandAckDto>> execute)
    {
        if (command.CommandId == Guid.Empty || command.DeviceId == Guid.Empty || string.IsNullOrWhiteSpace(command.CommandType))
            throw new ArgumentException("Invalid command identity.");
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            // Prevent a second Agent process from racing the same durable intent.
            await using var processLock = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            _entries = null; // Another process may have updated the journal since the last request.
            await LoadAsync();
            if (_entries!.TryGetValue(command.CommandId, out var previous))
            {
                if (previous.DeviceId != command.DeviceId || previous.CommandType != command.CommandType ||
                    previous.Reason != command.Reason || previous.ExpiresAtUtc != command.ExpiresAtUtc)
                    throw new InvalidDataException("Command ID was reused with different content.");
                if (previous.Result != null) return previous.Result;
                previous.Result = Unknown(command, "Execution was interrupted; outcome is unknown and requires review.");
                await SaveAsync();
                return previous.Result;
            }

            var entry = new Entry { DeviceId = command.DeviceId, CommandType = command.CommandType,
                Reason = command.Reason, ExpiresAtUtc = command.ExpiresAtUtc };
            _entries.Add(command.CommandId, entry);
            await SaveAsync();
            try
            {
                entry.Result = command.ExpiresAtUtc <= DateTime.UtcNow
                    ? new CommandAckDto { CommandId = command.CommandId, DeviceId = command.DeviceId, Status = "EXPIRED", ErrorMessage = "Command expired before execution.", ExecutedAtUtc = DateTime.UtcNow }
                    : await execute();
                if (entry.Result.CommandId != command.CommandId || entry.Result.DeviceId != command.DeviceId)
                    throw new InvalidDataException("Executor returned a mismatched acknowledgement.");
            }
            // The installer replaces this Agent mid-command. The entry stays open so the new Agent can report what happened.
            catch (OperationCanceledException) when (command.CommandType == "UPDATE_CLIENT") { throw; }
            catch (Exception) { entry.Result = Unknown(command, "Command execution was interrupted or could not be verified; outcome is unknown."); }
            await SaveAsync();
            return entry.Result;
        }
        catch { _entries = null; throw; }
        finally { _gate.Release(); }
    }

    public async Task<CommandAckDto> ExecuteCompletionLockOnceAsync(SessionCompletionLockDto command, Func<Task<CommandAckDto>> execute)
    {
        if (command.CommandId == Guid.Empty || command.DeviceId == Guid.Empty ||
            command.SessionId == Guid.Empty || command.DeviceRevision <= 0 ||
            string.IsNullOrWhiteSpace(command.CommandType))
            throw new ArgumentException("Invalid completion lock command identity.");

        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await using var processLock = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            _entries = null;
            await LoadAsync();

            if (_entries!.TryGetValue(command.CommandId, out var existing))
            {
                if (existing.DeviceId != command.DeviceId || existing.CommandType != command.CommandType ||
                    existing.Reason != command.Reason || existing.ExpiresAtUtc != command.ExpiresAtUtc ||
                    (existing.SessionId.HasValue && existing.SessionId != command.SessionId) ||
                    (existing.DeviceRevision.HasValue && existing.DeviceRevision != command.DeviceRevision))
                    throw new InvalidDataException("Completion lock Command ID was reused with different correlation data.");

                if (existing.Result is { Status: "SUCCEEDED" or "CANCELLED" or "REJECTED" or "EXPIRED" })
                    return existing.Result;

                // Interrupted (Result == null) or transient IPC failure (FAILED/UNKNOWN)
                // can safely re-verify/apply idempotent idle locking at the same revision.
                existing.SessionId = command.SessionId;
                existing.DeviceRevision = command.DeviceRevision;
                existing.SessionRevision = command.SessionRevision;
                existing.Result = null;
                existing.Acknowledged = false;
                await SaveAsync();
                try
                {
                    existing.Result = command.ExpiresAtUtc <= DateTime.UtcNow
                        ? new CommandAckDto
                        {
                            CommandId = command.CommandId, DeviceId = command.DeviceId,
                            SessionId = command.SessionId, DeviceRevision = command.DeviceRevision, SessionRevision = command.SessionRevision,
                            Status = "EXPIRED", ErrorMessage = "Command expired before execution.", ExecutedAtUtc = DateTime.UtcNow
                        }
                        : await execute();
                    if (existing.Result.CommandId != command.CommandId || existing.Result.DeviceId != command.DeviceId)
                        throw new InvalidDataException("Executor returned a mismatched acknowledgement.");
                }
                catch (Exception)
                {
                    existing.Result = new CommandAckDto
                    {
                        CommandId = command.CommandId, DeviceId = command.DeviceId,
                        SessionId = command.SessionId, DeviceRevision = command.DeviceRevision, SessionRevision = command.SessionRevision,
                        Status = "UNKNOWN", ErrorMessage = "Completion lock execution was interrupted or could not be verified; outcome is unknown.",
                        ExecutedAtUtc = DateTime.UtcNow
                    };
                }
                await SaveAsync();
                return existing.Result;
            }

            var entry = new Entry
            {
                DeviceId = command.DeviceId,
                CommandType = command.CommandType,
                Reason = command.Reason,
                ExpiresAtUtc = command.ExpiresAtUtc,
                SessionId = command.SessionId,
                DeviceRevision = command.DeviceRevision,
                SessionRevision = command.SessionRevision
            };
            _entries.Add(command.CommandId, entry);
            await SaveAsync();
            try
            {
                entry.Result = command.ExpiresAtUtc <= DateTime.UtcNow
                    ? new CommandAckDto
                    {
                        CommandId = command.CommandId, DeviceId = command.DeviceId,
                        SessionId = command.SessionId, DeviceRevision = command.DeviceRevision, SessionRevision = command.SessionRevision,
                        Status = "EXPIRED", ErrorMessage = "Command expired before execution.", ExecutedAtUtc = DateTime.UtcNow
                    }
                    : await execute();
                if (entry.Result.CommandId != command.CommandId || entry.Result.DeviceId != command.DeviceId)
                    throw new InvalidDataException("Executor returned a mismatched acknowledgement.");
            }
            catch (Exception)
            {
                entry.Result = new CommandAckDto
                {
                    CommandId = command.CommandId, DeviceId = command.DeviceId,
                    SessionId = command.SessionId, DeviceRevision = command.DeviceRevision, SessionRevision = command.SessionRevision,
                    Status = "UNKNOWN", ErrorMessage = "Completion lock execution was interrupted or could not be verified; outcome is unknown.",
                    ExecutedAtUtc = DateTime.UtcNow
                };
            }
            await SaveAsync();
            return entry.Result;
        }
        catch { _entries = null; throw; }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Records the real outcome of a command whose execution was cut short on purpose (a client update that restarted this
    /// Agent). Only an entry that is still open can be resolved; a recorded result is never overwritten.
    /// </summary>
    public async Task<bool> ResolveInterruptedAsync(Guid commandId, Guid deviceId, CommandAckDto result)
    {
        if (commandId == Guid.Empty || result.CommandId != commandId || result.DeviceId != deviceId) return false;
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(_path)) return false;
            await using var processLock = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            _entries = null;
            await LoadAsync();
            if (!_entries!.TryGetValue(commandId, out var entry) || entry.DeviceId != deviceId || entry.Result != null) return false;
            entry.Result = result;
            await SaveAsync();
            return true;
        }
        catch { _entries = null; throw; }
        finally { _gate.Release(); }
    }

    public Task MarkAcknowledgedAsync(Guid commandId) => RecordDeliveryAsync(commandId, accepted: true);

    public Task MarkRejectedAsync(Guid commandId) => RecordDeliveryAsync(commandId, accepted: false);

    private async Task RecordDeliveryAsync(Guid commandId, bool accepted)
    {
        if (commandId == Guid.Empty) return;
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(_path)) return;
            await using var processLock = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            _entries = null;
            await LoadAsync();
            if (_entries!.TryGetValue(commandId, out var entry) && !entry.Acknowledged &&
                (accepted || !entry.Rejected))
            {
                entry.Acknowledged = accepted;
                entry.Rejected = !accepted;
                await SaveAsync();
            }
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<PendingAckEntry>> GetPendingAcknowledgementsAsync(Guid deviceId)
    {
        if (deviceId == Guid.Empty) return Array.Empty<PendingAckEntry>();
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(_path)) return Array.Empty<PendingAckEntry>();
            await using var processLock = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            _entries = null;
            await LoadAsync();
            return _entries!
                .Where(pair => pair.Value.DeviceId == deviceId && !pair.Value.Acknowledged && !pair.Value.Rejected)
                .Select(pair => new PendingAckEntry(
                    pair.Key,
                    pair.Value.DeviceId,
                    pair.Value.CommandType,
                    pair.Value.Reason,
                    pair.Value.ExpiresAtUtc,
                    pair.Value.SessionId,
                    pair.Value.DeviceRevision,
                    pair.Value.SessionRevision,
                    pair.Value.Result))
                .ToArray();
        }
        finally { _gate.Release(); }
    }

    private static CommandAckDto Unknown(DeviceCommandDto command, string error) => new()
    { CommandId = command.CommandId, DeviceId = command.DeviceId, Status = "UNKNOWN", ErrorMessage = error, ExecutedAtUtc = DateTime.UtcNow };

    private async Task LoadAsync()
    {
        if (_entries != null) return;
        if (!File.Exists(_path)) { _entries = new(); return; }
        var protectedBytes = await File.ReadAllBytesAsync(_path);
        var raw = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.LocalMachine);
        try { _entries = JsonSerializer.Deserialize<Dictionary<Guid, Entry>>(raw) ?? throw new InvalidDataException("Invalid command journal."); }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    // The whole journal is rewritten on every command, so finished entries are dropped. This cannot cause a second
    // execution: a redelivery carries the original expiry, and an expired command is never executed.
    private static readonly TimeSpan DeliveredRetention = TimeSpan.FromHours(24);
    private static readonly TimeSpan UndeliveredRetention = TimeSpan.FromDays(30);

    private void Prune()
    {
        var now = DateTime.UtcNow;
        foreach (var id in _entries!
            .Where(pair => pair.Value.ExpiresAtUtc <
                now - (pair.Value.Acknowledged || pair.Value.Rejected ? DeliveredRetention : UndeliveredRetention))
            .Select(pair => pair.Key).ToArray())
            _entries!.Remove(id);
    }

    private async Task SaveAsync()
    {
        Prune();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var raw = JsonSerializer.SerializeToUtf8Bytes(_entries);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var encrypted = ProtectedData.Protect(raw, null, DataProtectionScope.LocalMachine);
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { await stream.WriteAsync(encrypted); stream.Flush(true); }
            File.Move(temp, _path, true);
        }
        finally { CryptographicOperations.ZeroMemory(raw); if (File.Exists(temp)) File.Delete(temp); }
    }
}
