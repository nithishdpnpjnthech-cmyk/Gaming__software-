using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace GamingCafe.AgentSetup.Services;

/// <summary>What the machine reports about the five Windows policy values that Apply-LockScreenHardening.ps1 owns.</summary>
public sealed record KioskPolicyStatus(int EnabledCount, int ManagedCount, bool BackupPresent)
{
    /// <summary>Every managed value is in force and the pre-GamingCafe state is recorded, so it can be reverted exactly.</summary>
    public bool FullyApplied => ManagedCount > 0 && EnabledCount == ManagedCount && BackupPresent;

    public bool AnyApplied => EnabledCount > 0 || BackupPresent;
}

public sealed record KioskPolicyResult(
    bool Succeeded, string Message, KioskPolicyStatus? Status, bool RolledBack = false, bool CanForceRemove = false);

public readonly record struct ScriptRun(int ExitCode, string Output);

/// <summary>
/// The graphical path to the restrictive Windows policy (Task Manager, Win+L, change password, fast user switching and
/// sign-out removed for customers). It never decides policy itself: it runs the existing, tested
/// <c>Apply-LockScreenHardening.ps1</c> from the installer's own embedded payload, and wraps it with the checks that a
/// wizard has to add around a script:
/// <list type="bullet">
/// <item>nothing is applied unless the administrator explicitly authorized it in this session;</item>
/// <item>nothing is applied unless the installed Agent itself reports healthy protection with recovery verified (the script
/// repeats that check on its own, so the two cannot disagree silently);</item>
/// <item>success is judged from the registry and the recorded backup, not from the script's exit code alone;</item>
/// <item>a failed or incomplete apply is reverted from the script's own record, and the result says so.</item>
/// </list>
/// The values are HKLM policy values, so they survive a Windows restart without any service running.
/// </summary>
public static class KioskPolicyService
{
    public const string ScriptFileName = "Apply-LockScreenHardening.ps1";

    private const string SystemPolicies = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string ExplorerPolicies = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    /// <summary>The five values the script manages. Kept in step with the script by KioskPolicyServiceTests.</summary>
    internal static readonly (string SubKey, string Name)[] ManagedValues =
    {
        (SystemPolicies, "DisableTaskMgr"),
        (SystemPolicies, "DisableLockWorkstation"),
        (SystemPolicies, "DisableChangePassword"),
        (SystemPolicies, "HideFastUserSwitching"),
        (ExplorerPolicies, "NoLogoff"),
    };

    private static string BackupPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe", "lockscreen-policy-backup.json");

    // ---- state ------------------------------------------------------------------------------------------------------------

    public static KioskPolicyStatus ReadStatus() =>
        ReadStatus(ReadMachinePolicyValue, () => File.Exists(BackupPath));

    internal static KioskPolicyStatus ReadStatus(Func<string, string, int?> readDword, Func<bool> backupExists)
    {
        int enabled = 0;
        foreach (var (subKey, name) in ManagedValues)
        {
            // An unreadable value is "not in force": the verification after an apply then fails, which is the safe direction.
            int? value;
            try { value = readDword(subKey, name); } catch (Exception) { value = null; }
            if (value == 1) enabled++;
        }

        bool backup;
        try { backup = backupExists(); } catch (Exception) { backup = false; }
        return new KioskPolicyStatus(enabled, ManagedValues.Length, backup);
    }

    private static int? ReadMachinePolicyValue(string subKey, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
        return key?.GetValue(name) is int value ? value : null;
    }

    public static string Describe(KioskPolicyStatus status) =>
        status.FullyApplied ? $"APPLIED ({status.EnabledCount} of {status.ManagedCount} Windows policies in force, restore record present)"
        : !status.AnyApplied ? "NOT APPLIED"
        : $"PARTIAL ({status.EnabledCount} of {status.ManagedCount} Windows policies in force, restore record {(status.BackupPresent ? "present" : "missing")})";

    // ---- apply and revert (public entry points run the real script) ----------------------------------------------------------

    public static Task<KioskPolicyResult> ApplyAsync(bool administratorAuthorized, ProtectionState? protection) =>
        ApplyAsync(administratorAuthorized, protection, ReadStatus, RunScriptAsync);

    public static Task<KioskPolicyResult> RevertAsync(bool forceRemove = false) =>
        RevertAsync(forceRemove, ReadStatus, RunScriptAsync);

    internal static async Task<KioskPolicyResult> ApplyAsync(
        bool administratorAuthorized, ProtectionState? protection,
        Func<KioskPolicyStatus> readStatus, Func<string[], Task<ScriptRun>> runScript)
    {
        // Every refusal below happens before the script runs, so a refusal changes nothing.
        if (!administratorAuthorized)
            return Refuse("The administrator has not authorized the restrictive Windows policy. Nothing was changed.", readStatus);
        if (protection is null)
            return Refuse("The installed Agent did not report its protection state, so recovery cannot be confirmed. Nothing was changed.", readStatus);
        if (!protection.Healthy)
            return Refuse($"Kiosk protection is not healthy ({protection.Reason}); repair it before applying the Windows policy. Nothing was changed.", readStatus);
        if (!protection.RecoveryVerified)
            return Refuse("Administrator recovery has not been verified on this PC. Verify unlock and re-lock first. Nothing was changed.", readStatus);

        var before = readStatus();
        if (before.FullyApplied)
            return new KioskPolicyResult(true, "The Windows kiosk policy is already applied and verified.", before);

        var applied = await RunSafelyAsync(runScript, Array.Empty<string>());
        var after = readStatus();
        if (applied.ExitCode == 0 && after.FullyApplied)
            return new KioskPolicyResult(true, "The Windows kiosk policy was applied and verified. It stays in force after a Windows restart; revert it here before handing the PC to anyone who must recover it without the maintenance password.", after);

        string failure = applied.ExitCode != 0
            ? $"The policy script failed (exit code {applied.ExitCode}): {FirstLine(applied.Output)}"
            : $"The policy script finished but the policy is not fully in force ({after.EnabledCount} of {after.ManagedCount}, restore record {(after.BackupPresent ? "present" : "missing")}).";

        if (!after.AnyApplied)
            return new KioskPolicyResult(false, failure + " Nothing was changed.", after);

        // Something was written. Put the machine back using the script's own record of the previous values.
        var reverted = await RunSafelyAsync(runScript, new[] { "-Revert" });
        var final = readStatus();
        if (reverted.ExitCode == 0 && !final.BackupPresent && final.EnabledCount == before.EnabledCount)
            return new KioskPolicyResult(false, failure + " The change was rolled back; Windows policy is as it was.", final, RolledBack: true);

        return new KioskPolicyResult(false,
            failure + $" The automatic rollback also failed ({FirstLine(reverted.Output)}). The PC may be partly restricted: use 'Remove managed policy values' to remove only the five GamingCafe values.",
            final, RolledBack: false, CanForceRemove: true);
    }

    internal static async Task<KioskPolicyResult> RevertAsync(
        bool forceRemove, Func<KioskPolicyStatus> readStatus, Func<string[], Task<ScriptRun>> runScript)
    {
        var before = readStatus();
        if (!before.AnyApplied)
            return new KioskPolicyResult(true, "No GamingCafe Windows kiosk policy is applied.", before);

        var reverted = await RunSafelyAsync(runScript, forceRemove ? new[] { "-Revert", "-ForceRemove" } : new[] { "-Revert" });
        var after = readStatus();
        bool restored = reverted.ExitCode == 0 && !after.BackupPresent && (!forceRemove || after.EnabledCount == 0);
        if (restored)
        {
            return new KioskPolicyResult(true,
                forceRemove ? "The five GamingCafe-managed Windows policy values were removed."
                            : "The Windows policy was restored to its state before GamingCafe.",
                after);
        }

        return new KioskPolicyResult(false,
            $"The Windows policy could not be reverted (exit code {reverted.ExitCode}): {FirstLine(reverted.Output)}",
            after, CanForceRemove: !forceRemove);
    }

    private static KioskPolicyResult Refuse(string message, Func<KioskPolicyStatus> readStatus) =>
        new(false, message, readStatus());

    private static async Task<ScriptRun> RunSafelyAsync(Func<string[], Task<ScriptRun>> runScript, string[] arguments)
    {
        try { return await runScript(arguments); }
        catch (Exception ex) { return new ScriptRun(-1, ex.Message); }
    }

    /// <summary>The script's message is its first non-empty line; the rest is a PowerShell stack trace with local paths.</summary>
    internal static string FirstLine(string? text)
    {
        var line = (text ?? string.Empty)
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0);
        if (line is null) return "no details were reported";
        return line.Length <= 300 ? line : line[..300] + "...";
    }

    // ---- running the real script -------------------------------------------------------------------------------------------

    private static async Task<ScriptRun> RunScriptAsync(string[] scriptArguments)
    {
        if (!InstallerService.IsElevatedAdministrator())
            return new ScriptRun(-1, "Applying or reverting Windows policy requires elevated Administrator rights.");

        string? staging = null;
        try
        {
            string script;
            using var embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream(InstallerService.EmbeddedPayloadResourceName);
            if (embedded != null)
            {
                staging = Path.Combine(InstallerService.DataDir, "setup-staging-" + Guid.NewGuid().ToString("N"));
                InstallerService.CreateProtectedStagingDirectory(staging);
                InstallerService.ExtractZipSafely(embedded, staging);
                script = Path.Combine(staging, "Scripts", ScriptFileName);
            }
            else
            {
                script = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Scripts", ScriptFileName));
            }

            if (!File.Exists(script))
                return new ScriptRun(-1, "The kiosk policy script was not found in the installer payload.");

            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(scriptArguments))
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start);
            if (process == null) return new ScriptRun(-1, "Could not start Windows PowerShell.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(90));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
                return new ScriptRun(-1, "The policy script did not finish within 90 seconds and was stopped.");
            }

            string errors = (await stderr).Trim();
            return new ScriptRun(process.ExitCode, string.IsNullOrWhiteSpace(errors) ? (await stdout).Trim() : errors);
        }
        catch (Exception ex)
        {
            return new ScriptRun(-1, ex.Message);
        }
        finally
        {
            if (staging != null)
            {
                try { Directory.Delete(staging, recursive: true); } catch (Exception) { /* a leftover staging folder is protected to administrators */ }
            }
        }
    }
}
