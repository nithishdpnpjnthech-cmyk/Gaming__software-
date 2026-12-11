using System.Security.Cryptography;
using System.Text.Json;

namespace GamingCafe.ClientAgent.LockScreen;

// This record is an anti-staleness hint, never an offline unlock credential:
// DPAPI cannot detect rollback of an earlier valid file.
internal sealed class SessionOrderingStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "session-ordering.bin");
    internal sealed record Snapshot(int FormatVersion, Guid LocalDeviceId, Guid BackendDeviceId,
        long DeviceRevision, Guid? SessionId, long SessionRevision, string State);

    public Snapshot? Load(Guid localId, Guid backendId) =>
        Read(value => value.LocalDeviceId == localId && value.BackendDeviceId == backendId);

    /// <summary>
    /// For the installer's "is a paid session in progress?" guard only. Same decryption and shape checks as <see cref="Load"/>,
    /// but not bound to a device: an installer has no device identity loaded and must be conservative, so a record that belongs
    /// to another device is still reported rather than ignored.
    /// </summary>
    public Snapshot? PeekForInstaller() => Read(_ => true);

    private Snapshot? Read(Func<Snapshot, bool> boundToThisDevice)
    {
        if (!File.Exists(_path)) return null;
        byte[]? clear = null;
        try
        {
            clear = ProtectedData.Unprotect(File.ReadAllBytes(_path), null, DataProtectionScope.LocalMachine);
            var value = JsonSerializer.Deserialize<Snapshot>(clear);
            if (value is not { FormatVersion: 1, DeviceRevision: >= 0, SessionRevision: >= 0 } ||
                !boundToThisDevice(value) ||
                value.State is not ("IDLE" or "ACTIVE" or "PAUSED") ||
                ((value.State == "IDLE") != (value.SessionId is null)) ||
                value.SessionId == Guid.Empty)
                throw new InvalidDataException("Session ordering record is invalid or bound to another device.");
            return value;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        { throw new InvalidDataException("Session ordering record is unreadable.", ex); }
        finally { if (clear != null) CryptographicOperations.ZeroMemory(clear); }
    }

    public void Save(Snapshot snapshot)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.LocalMachine);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { stream.Write(encrypted); stream.Flush(true); }
            File.Move(temp, _path, true);
        }
        finally { CryptographicOperations.ZeroMemory(clear); if (File.Exists(temp)) File.Delete(temp); }
    }
}
