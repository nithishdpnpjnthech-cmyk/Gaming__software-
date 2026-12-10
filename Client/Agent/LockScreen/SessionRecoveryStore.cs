using System.Security.Cryptography;
using System.Text.Json;
using GamingCafe.Shared.DTOs;

namespace GamingCafe.ClientAgent.LockScreen;

// This record is recovery context, not an offline unlock credential. After a
// process or OS restart neither the wall clock nor the prior monotonic clock
// can establish a trusted deadline, so the companion remains locked until the
// backend has re-established authoritative entitlement.
internal sealed class SessionRecoveryStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "session-recovery.bin");

    internal sealed record Snapshot(Guid SessionId, string SessionStatus, int RemainingSeconds,
        int AllocatedDurationMinutes, DateTime RecordedAtUtc, DateTime? EstimatedExpiryUtc);

    public Snapshot? Load()
    {
        if (!File.Exists(_path)) return null;
        try
        {
            var raw = ProtectedData.Unprotect(File.ReadAllBytes(_path), null, DataProtectionScope.LocalMachine);
            try
            {
                var snapshot = JsonSerializer.Deserialize<Snapshot>(raw);
                return snapshot is { SessionId: var id, RemainingSeconds: >= 0 } && id != Guid.Empty &&
                    snapshot.SessionStatus is "ACTIVE" or "PAUSED" ? snapshot : null;
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        { return null; }
    }

    public void Save(LockScreenTimeSyncPayload session)
    {
        if (session.SessionId == Guid.Empty || session.RemainingSeconds < 0 ||
            session.SessionStatus is not ("ACTIVE" or "PAUSED")) throw new ArgumentException("Invalid recovery snapshot.");
        var now = DateTime.UtcNow;
        var snapshot = new Snapshot(session.SessionId, session.SessionStatus, session.RemainingSeconds,
            session.AllocatedDurationMinutes, now, session.SessionStatus == "ACTIVE" ? now.AddSeconds(session.RemainingSeconds) : null);
        var raw = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var encrypted = ProtectedData.Protect(raw, null, DataProtectionScope.LocalMachine);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { stream.Write(encrypted); stream.Flush(true); }
            File.Move(temp, _path, true);
        }
        finally { CryptographicOperations.ZeroMemory(raw); if (File.Exists(temp)) File.Delete(temp); }
    }
}
