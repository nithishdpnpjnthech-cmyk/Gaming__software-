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
        public CommandAckDto? Result { get; set; }
    }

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
            catch (Exception) { entry.Result = Unknown(command, "Command execution was interrupted or could not be verified; outcome is unknown."); }
            await SaveAsync();
            return entry.Result;
        }
        catch { _entries = null; throw; }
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

    private async Task SaveAsync()
    {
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
