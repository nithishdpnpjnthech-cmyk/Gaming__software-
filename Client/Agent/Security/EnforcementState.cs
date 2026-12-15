using Microsoft.Win32;

namespace GamingCafe.ClientAgent.Security;

/// <summary>
/// Why kiosk enforcement is, or is not, required on this workstation.
/// Every value except <see cref="NeverEnabled"/> enforces: the only fail-open
/// outcome is a workstation that has no record whatsoever of protection having
/// been enabled (a staged installation that is still being set up).
/// </summary>
internal enum EnforcementReason
{
    /// <summary>No enforcement marker and no independent ledger entry: staged, not yet protected.</summary>
    NeverEnabled,
    /// <summary>Marker is "enabled", the recovery credential is readable and the storage is trusted.</summary>
    Healthy,
    /// <summary>The marker exists but is empty, corrupt, has the wrong content or is not a regular file.</summary>
    MarkerInvalid,
    /// <summary>The marker is valid but the local recovery credential is missing, unreadable or corrupt.</summary>
    CredentialUnavailable,
    /// <summary>The marker exists but the protected storage failed owner/ACL/reparse-point validation.</summary>
    StorageUntrusted,
    /// <summary>The marker is gone although the independent ledger records that protection was enabled.</summary>
    MarkerMissingLedgerPresent,
    /// <summary>The marker is gone and the ledger cannot be read, so "never enabled" cannot be proven.</summary>
    LedgerUnreadable,
}

internal readonly record struct EnforcementDecision(bool Enforce, EnforcementReason Reason)
{
    /// <summary>Enforced, but the persisted state is damaged: an authorized administrator must repair it.</summary>
    public bool RecoveryRequired => Enforce && Reason != EnforcementReason.Healthy;
}

internal enum LedgerState { Absent, Present, Unreadable }

/// <summary>
/// An independent record that kiosk protection was deliberately enabled. It lives
/// outside the <c>maintenance</c> directory so that deleting or corrupting that
/// directory can never turn a protected workstation into an open one. Only the
/// deliberate disable path (<c>--stage-lockscreen</c>, elevated) clears it.
/// </summary>
internal interface IProtectionLedger
{
    LedgerState Read();
    void Record();
    void Clear();
}

/// <summary>
/// Registry-backed ledger. Production uses HKLM, which standard users cannot
/// write; tests use an isolated HKCU key so no machine state is touched.
/// </summary>
internal sealed class RegistryProtectionLedger(RegistryHive hive, string subKey) : IProtectionLedger
{
    internal const string ValueName = "KioskProtectionEnabled";
    internal const string ProductionSubKey = @"SOFTWARE\GamingCafe\ClientAgent";

    public static RegistryProtectionLedger Production { get; } = new(RegistryHive.LocalMachine, ProductionSubKey);

    private RegistryKey OpenBase() => RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);

    public LedgerState Read()
    {
        try
        {
            using var root = OpenBase();
            using var key = root.OpenSubKey(subKey, writable: false);
            if (key == null) return LedgerState.Absent;
            // Any value, of any type, counts as "enabled": Clear() deletes the
            // value, so a present-but-odd value is tampering and must fail closed.
            return key.GetValue(ValueName) == null ? LedgerState.Absent : LedgerState.Present;
        }
        catch (Exception)
        {
            return LedgerState.Unreadable;
        }
    }

    public void Record()
    {
        using var root = OpenBase();
        using var key = root.CreateSubKey(subKey, writable: true)
            ?? throw new IOException("The kiosk protection ledger could not be opened for writing.");
        key.SetValue(ValueName, 1, RegistryValueKind.DWord);
        key.SetValue("RecordedAtUtc", DateTimeOffset.UtcNow.ToString("O"), RegistryValueKind.String);
    }

    public void Clear()
    {
        using var root = OpenBase();
        using var key = root.OpenSubKey(subKey, writable: true);
        if (key == null) return;
        key.DeleteValue(ValueName, throwOnMissingValue: false);
        key.DeleteValue("RecordedAtUtc", throwOnMissingValue: false);
    }

    /// <summary>Removes the whole isolated key (tests only).</summary>
    internal void DeleteKeyForTests()
    {
        using var root = OpenBase();
        root.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
    }
}

/// <summary>
/// Decides, from the persisted state alone, whether the LockScreen must be
/// enforced. The evaluation has no hidden static inputs so every invalid
/// condition (missing, empty, corrupt, unreadable, replaced-by-directory,
/// untrusted ACL) can be exercised against real files in an isolated directory.
/// </summary>
internal sealed class EnforcementEvaluator(
    string dataDirectory, IProtectionLedger ledger, Action<string> validateStorage)
{
    private string Store => Path.Combine(dataDirectory, "maintenance");
    private string MarkerPath => Path.Combine(Store, "enforcement.json");
    private string CredentialPath => Path.Combine(Store, "credential.bin");

    public EnforcementDecision Evaluate()
    {
        var ledgerState = ledger.Read();

        if (!ExistsOrCannotBeProvenAbsent(MarkerPath))
        {
            return ledgerState switch
            {
                LedgerState.Absent => new EnforcementDecision(false, EnforcementReason.NeverEnabled),
                LedgerState.Present => new EnforcementDecision(true, EnforcementReason.MarkerMissingLedgerPresent),
                _ => new EnforcementDecision(true, EnforcementReason.LedgerUnreadable),
            };
        }

        // From here on a marker (or something occupying its name) exists, so the
        // workstation is enforced no matter what else is wrong with the state.
        try { validateStorage(dataDirectory); }
        catch (Exception) { return new EnforcementDecision(true, EnforcementReason.StorageUntrusted); }

        try
        {
            if (!string.Equals(MaintenanceAccess.Read<string>(MarkerPath), "enabled", StringComparison.Ordinal))
                return new EnforcementDecision(true, EnforcementReason.MarkerInvalid);
        }
        catch (Exception)
        {
            return new EnforcementDecision(true, EnforcementReason.MarkerInvalid);
        }

        try
        {
            if (!MaintenanceAccess.HasReadableCredential(MaintenanceAccess.ReadCredentialAt(CredentialPath)))
                return new EnforcementDecision(true, EnforcementReason.CredentialUnavailable);
        }
        catch (Exception)
        {
            return new EnforcementDecision(true, EnforcementReason.CredentialUnavailable);
        }

        if (ledgerState != LedgerState.Present)
        {
            // Workstations protected before the ledger existed, or whose ledger was
            // lost, are brought under its protection as soon as healthy state is seen.
            try { ledger.Record(); } catch (Exception) { /* best effort; the marker still enforces */ }
        }
        return new EnforcementDecision(true, EnforcementReason.Healthy);
    }

    // File.Exists() reports "false" for a directory in the marker's place and for
    // any access error, which would silently disable protection. Use the
    // attribute probe instead and treat anything but a clean "not found" as present.
    internal static bool ExistsOrCannotBeProvenAbsent(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception) { return true; }
    }
}
