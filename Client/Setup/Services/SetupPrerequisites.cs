using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace GamingCafe.AgentSetup.Services;

public enum PrerequisiteStatus { Pass, Warning, Fail }

public sealed record PrerequisiteResult(string Name, PrerequisiteStatus Status, string Detail)
{
    public string StatusText => Status switch { PrerequisiteStatus.Pass => "PASS", PrerequisiteStatus.Warning => "WARNING", _ => "FAIL" };
    public string Line => $"[{StatusText}] {Name}: {Detail}";
}

/// <summary>Facts about this PC, captured read-only before anything is installed.</summary>
public sealed record SystemSnapshot(
    string ProductName,
    string? DisplayVersion,
    string? EditionId,
    int Build,
    Architecture OsArchitecture,
    bool IsAdministrator,
    string InstallDrive,
    long InstallDriveFreeBytes,
    string DataDrive,
    long DataDriveFreeBytes,
    long ExistingInstallBytes,
    bool PowerShellPresent,
    IReadOnlyList<string> PendingRestartReasons,
    InstallerService.ExistingInstallation Existing,
    Version? InstalledLockScreenVersion);

/// <summary>
/// Setup prerequisites. Evaluate is pure (tested); Capture reads the PC. Any FAIL blocks Next and Install, so the wizard
/// never starts an installation that cannot succeed or cannot be rolled back.
/// </summary>
public static class SetupPrerequisites
{
    /// <summary>Windows 10 version 1809 (build 17763) is the oldest release the self-contained .NET 10 payload supports.</summary>
    public const int MinimumBuild = 17763;
    /// <summary>Staging (payload extraction) plus the installed Agent and Lock Screen.</summary>
    public const long RequiredInstallBytes = 1024L * 1024 * 1024;
    public const long RequiredDataBytes = 200L * 1024 * 1024;

    public static IReadOnlyList<PrerequisiteResult> Evaluate(SystemSnapshot s, Version setupVersion)
    {
        var results = new List<PrerequisiteResult>();
        var product = s.Build >= 22000 ? s.ProductName.Replace("Windows 10", "Windows 11", StringComparison.Ordinal) : s.ProductName;
        var versionText = $"{product}{(string.IsNullOrWhiteSpace(s.DisplayVersion) ? "" : " " + s.DisplayVersion)} (build {s.Build})";
        results.Add(s.Build >= MinimumBuild
            ? new("Windows version", PrerequisiteStatus.Pass, versionText)
            : new("Windows version", PrerequisiteStatus.Fail, $"{versionText}. Windows 10 version 1809 (build {MinimumBuild}) or later is required."));

        var edition = s.EditionId ?? "unknown";
        if (edition.Contains("Server", StringComparison.OrdinalIgnoreCase))
            results.Add(new("Windows edition", PrerequisiteStatus.Warning, $"{edition}: Windows Server is not a supported gaming PC edition."));
        else if (edition.StartsWith("Core", StringComparison.OrdinalIgnoreCase))
            results.Add(new("Windows edition", PrerequisiteStatus.Warning,
                $"{edition} (Home): the Agent, Lock Screen and timer work, but AppLocker and some kiosk policies are not enforced. Pro, Enterprise or Education is recommended for kiosk protection."));
        else if (edition is "Professional" or "ProfessionalWorkstation" or "Enterprise" or "Education" or "IoTEnterprise" or "EnterpriseS" or "ProfessionalEducation")
            results.Add(new("Windows edition", PrerequisiteStatus.Pass, $"{edition}: all supported kiosk restrictions are available."));
        else
            results.Add(new("Windows edition", PrerequisiteStatus.Warning, $"{edition}: kiosk policy support could not be confirmed for this edition."));

        results.Add(s.OsArchitecture == Architecture.X64
            ? new("CPU architecture", PrerequisiteStatus.Pass, "x64")
            : new("CPU architecture", PrerequisiteStatus.Fail, $"{s.OsArchitecture}: this package contains x64 components only."));

        results.Add(s.IsAdministrator
            ? new("Administrator privileges", PrerequisiteStatus.Pass, "Running elevated.")
            : new("Administrator privileges", PrerequisiteStatus.Fail, "Run GamingCafe.ClientSetup.exe as an administrator (right-click > Run as administrator)."));

        // A repair or upgrade first copies the existing binaries to the rollback snapshot, so it needs that space as well.
        var neededInstall = RequiredInstallBytes + Math.Max(0, s.ExistingInstallBytes);
        results.Add(s.InstallDriveFreeBytes >= neededInstall
            ? new("Disk space", s.InstallDriveFreeBytes >= 2 * neededInstall ? PrerequisiteStatus.Pass : PrerequisiteStatus.Warning,
                $"{FormatBytes(s.InstallDriveFreeBytes)} free on {s.InstallDrive} ({FormatBytes(neededInstall)} needed, including the rollback copy).")
            : new("Disk space", PrerequisiteStatus.Fail,
                $"Only {FormatBytes(s.InstallDriveFreeBytes)} free on {s.InstallDrive}; {FormatBytes(neededInstall)} is needed (installation plus rollback copy). Free space and run Setup again."));
        if (!string.Equals(s.DataDrive, s.InstallDrive, StringComparison.OrdinalIgnoreCase) && s.DataDriveFreeBytes < RequiredDataBytes)
            results.Add(new("Data disk space", PrerequisiteStatus.Fail, $"Only {FormatBytes(s.DataDriveFreeBytes)} free on {s.DataDrive} (ProgramData); {FormatBytes(RequiredDataBytes)} is needed."));

        results.Add(s.PowerShellPresent
            ? new("Runtime dependencies", PrerequisiteStatus.Pass, ".NET runtime included (self-contained); Windows PowerShell 5.1 present.")
            : new("Runtime dependencies", PrerequisiteStatus.Fail, "Windows PowerShell 5.1 (powershell.exe) is missing; it runs the installation steps. Repair Windows or enable it in Windows Features."));

        results.Add(s.PendingRestartReasons.Count == 0
            ? new("Pending restart", PrerequisiteStatus.Pass, "No restart is pending.")
            : new("Pending restart", PrerequisiteStatus.Warning,
                $"Windows is waiting for a restart ({string.Join(", ", s.PendingRestartReasons)}). Restarting before installing is recommended so files are not replaced at the next boot."));

        var e = s.Existing;
        var anything = e.ServicePresent || e.AgentPresent || e.LockScreenPresent;
        if (!anything)
            results.Add(new("Existing installation", PrerequisiteStatus.Pass,
                e.IdentityPresent ? "No installed Client; existing device data will be kept." : "None (fresh installation)."));
        else if (e.InstalledVersion is { } installed && Normalize(installed) > Normalize(setupVersion))
            results.Add(new("Existing installation", PrerequisiteStatus.Fail,
                $"Client {Normalize(installed)} is installed, newer than this setup ({Normalize(setupVersion)}). Downgrading is refused; use the newer setup."));
        else
        {
            var agent = e.InstalledVersion is null ? "unknown" : Normalize(e.InstalledVersion).ToString();
            var lockText = s.InstalledLockScreenVersion is null ? (e.LockScreenPresent ? "unknown" : "missing") : Normalize(s.InstalledLockScreenVersion).ToString();
            var mixed = e.InstalledVersion is not null && s.InstalledLockScreenVersion is not null &&
                        Normalize(e.InstalledVersion) != Normalize(s.InstalledLockScreenVersion);
            var service = e.ServicePresent ? "service present" : "service missing";
            results.Add(new("Existing installation", mixed || !e.ServicePresent || !e.AgentPresent || !e.LockScreenPresent ? PrerequisiteStatus.Warning : PrerequisiteStatus.Pass,
                $"Agent {agent}, Lock Screen {lockText}, {service}. {(mixed ? "Mixed versions will be replaced. " : "")}" +
                $"This setup installs {Normalize(setupVersion)}; device identity, registration, approval, maintenance password and configuration are kept."));
        }

        results.Add(new("Rollback readiness", PrerequisiteStatus.Pass, anything
            ? $"The installed files ({FormatBytes(s.ExistingInstallBytes)}) are copied to a protected rollback snapshot first; a failed installation restores them and the previous configuration."
            : "A failed fresh installation removes the service and files it created."));
        results.Add(new("Server connection and certificate", PrerequisiteStatus.Pass,
            "Checked on the next page: the HTTPS connection must validate before Install is allowed."));
        return results;
    }

    public static bool CanInstall(IEnumerable<PrerequisiteResult> results) => results.All(r => r.Status != PrerequisiteStatus.Fail);

    public static SystemSnapshot Capture()
    {
        string product = "Windows", display = "", edition = "";
        var build = Environment.OSVersion.Version.Build;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            product = key?.GetValue("ProductName") as string ?? product;
            display = key?.GetValue("DisplayVersion") as string ?? key?.GetValue("ReleaseId") as string ?? "";
            edition = key?.GetValue("EditionID") as string ?? "";
            if (int.TryParse(key?.GetValue("CurrentBuildNumber") as string, out var b)) build = b;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }

        bool admin;
        using (var identity = WindowsIdentity.GetCurrent())
            admin = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var (installDrive, installFree) = Free(programFiles);
        var (dataDrive, dataFree) = Free(programData);
        var installed = Path.Combine(programFiles, "GamingCafe");
        long existingBytes = DirectorySize(Path.Combine(installed, "Agent")) + DirectorySize(Path.Combine(installed, "LockScreen"));
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        var lockDll = Path.Combine(installed, "LockScreen", "GamingCafe.LockScreen.dll");

        return new SystemSnapshot(product, display, edition, build, RuntimeInformation.OSArchitecture, admin,
            installDrive, installFree, dataDrive, dataFree, existingBytes, File.Exists(powershell), PendingRestartReasons(),
            InstallerService.DetectExistingInstallation(), FileVersionOf(lockDll));
    }

    private static IReadOnlyList<string> PendingRestartReasons()
    {
        var reasons = new List<string>();
        try
        {
            var hklm = Microsoft.Win32.Registry.LocalMachine; // shared static key: never dispose it
            using (var cbs = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending"))
                if (cbs is not null) reasons.Add("Windows component servicing");
            using (var wu = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired"))
                if (wu is not null) reasons.Add("Windows Update");
            using (var sm = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager"))
                if (sm?.GetValue("PendingFileRenameOperations") is string[] { Length: > 0 }) reasons.Add("pending file replacements");
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { reasons.Add("could not be checked"); }
        return reasons;
    }

    private static (string Drive, long Free) Free(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path) ?? "C:\\";
            return (root.TrimEnd('\\'), new DriveInfo(root).AvailableFreeSpace);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return (path, 0); }
    }

    private static long DirectorySize(string path)
    {
        try
        {
            return Directory.Exists(path)
                ? new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length)
                : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static Version? FileVersionOf(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var raw = FileVersionInfo.GetVersionInfo(path).FileVersion;
            return raw is not null && Version.TryParse(raw.Split(' ', '+')[0], out var v) ? v : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    internal static string FormatBytes(long bytes) => bytes >= 1L << 30
        ? $"{bytes / (double)(1L << 30):0.0} GB"
        : $"{bytes / (double)(1L << 20):0} MB";
}
