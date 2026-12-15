using System.Security.Cryptography;

namespace GamingCafe.ClientAgent.LockScreen;

// An unreadable record is locked, not an invitation to restore customer access.
internal sealed class AdministrativeLockStore(string directory)
{
    private readonly string _path = Path.Combine(directory, "administrative-lock.bin");

    public bool Load()
    {
        if (!File.Exists(_path)) return false;
        try
        {
            var data = ProtectedData.Unprotect(File.ReadAllBytes(_path), null, DataProtectionScope.LocalMachine);
            try { return data.Length != 1 || data[0] != 0; }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { return true; }
    }

    public void Save(bool locked)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var data = ProtectedData.Protect(new byte[] { locked ? (byte)1 : (byte)0 }, null, DataProtectionScope.LocalMachine);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { stream.Write(data); stream.Flush(true); }
            File.Move(temp, _path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
