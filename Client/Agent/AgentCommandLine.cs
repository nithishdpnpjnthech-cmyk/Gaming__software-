using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Threading;

namespace GamingCafe.ClientAgent;

/// <summary>
/// Decides what one invocation of GamingCafe.ClientAgent.exe does. Only an invocation with no arguments (how the Service
/// Control Manager starts the GamingCafeClientAgent service) runs the Agent host. Every administrative switch runs once and
/// exits, help/version print and exit, and anything else is rejected without starting a host. Previously an unrecognised
/// argument such as <c>--help</c> fell through to the host: that started a second Agent with the same device identity,
/// which took over the server-side connection ownership from the service and put both processes into a heartbeat
/// rejection and reconnection loop.
/// </summary>
internal static class AgentCommandLine
{
    internal enum Kind { RunHost, Help, Version, Administrative, DevInstance, Unknown }

    internal readonly record struct Decision(Kind Kind, string? Switch = null, string? Argument = null);

    /// <summary>Administrative switches that take exactly one value.</summary>
    internal static readonly IReadOnlyList<(string Switch, string Value, string Description)> ValueSwitches =
    [
        ("--set-endpoint", "<https://host:port>", "Elevated: move this enrolled PC to a new server endpoint, keeping its device identity and approval. The new server certificate must already be trusted."),
        ("--dev-instance", "<directory>", "Development only: run an isolated, unprivileged Agent with its own identity, configuration, data, IPC pipe and logs in <directory>. Power, update and kiosk actions are disabled."),
    ];

    /// <summary>Administrative switches, each run once without a host. The description is printed by --help.</summary>
    internal static readonly IReadOnlyList<(string Switch, string Description)> AdministrativeSwitches =
    [
        ("--check-identity", "Read-only: report whether a valid device identity exists (exit 0 valid, 2 re-enrollment required, 3 none)."),
        ("--protection-state", "Read-only, elevated: print the kiosk protection state as one JSON line."),
        ("--check-recovery-verified", "Read-only, elevated: exit 0 only when authorized recovery has been verified."),
        ("--check-session-guard", "Read-only: exit 0 when no paid session is recorded on this PC, 3 when one is active or paused, 4 when unknown."),
        ("--check-maintenance-storage", "Elevated: verify ownership and permissions of the protected maintenance storage."),
        ("--repair-maintenance-storage", "Elevated: reset ownership/permissions of the GamingCafe data and maintenance directories (protection stays on)."),
        ("--provision-maintenance", "Elevated, interactive: set the offline maintenance (recovery) password."),
        ("--provision-maintenance-stdin", "Elevated: set the maintenance password from one line of standard input (used by the setup wizard)."),
        ("--launch-staged-lockscreen", "Elevated: ask the running service to start the Lock Screen for recovery verification."),
        ("--enable-lockscreen", "Elevated, interactive: activate persistent Lock Screen enforcement after recovery verification."),
        ("--enable-lockscreen-setup", "Elevated: activate enforcement from the setup wizard after recovery verification."),
        ("--stage-lockscreen", "Elevated: deliberately turn persistent enforcement off (authorized recovery only)."),
    ];

    private static readonly HashSet<string> HelpSwitches = new(StringComparer.OrdinalIgnoreCase) { "--help", "-h", "-?", "/?", "/h", "help" };
    private static readonly HashSet<string> VersionSwitches = new(StringComparer.OrdinalIgnoreCase) { "--version", "-v" };

    internal static Decision Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return new Decision(Kind.RunHost);
        if (args.Count == 1)
        {
            var single = args[0];
            if (HelpSwitches.Contains(single)) return new Decision(Kind.Help);
            if (VersionSwitches.Contains(single)) return new Decision(Kind.Version);
            // Administrative switches are matched exactly (case-sensitive), as before.
            if (AdministrativeSwitches.Any(entry => entry.Switch == single)) return new Decision(Kind.Administrative, single);
        }
        if (args.Count == 2 && args[0] == "--set-endpoint" && !string.IsNullOrWhiteSpace(args[1]))
            return new Decision(Kind.Administrative, args[0], args[1]);
        if (args.Count == 2 && args[0] == "--dev-instance" && !string.IsNullOrWhiteSpace(args[1]))
            return new Decision(Kind.DevInstance, args[0], args[1]);
        if (args.Any(HelpSwitches.Contains)) return new Decision(Kind.Help);
        return new Decision(Kind.Unknown, string.Join(' ', args));
    }

    internal static void WriteUsage(TextWriter output, string version)
    {
        output.WriteLine($"GamingCafe Client Agent {version}");
        output.WriteLine();
        output.WriteLine("The Agent runs as the GamingCafeClientAgent Windows service, which Windows starts without arguments.");
        output.WriteLine("Do not start the Agent host by hand: only one Agent may run on a PC (a second one is refused).");
        output.WriteLine();
        output.WriteLine("Usage: GamingCafe.ClientAgent.exe <option>");
        output.WriteLine();
        output.WriteLine("  --help, -h, /?   Show this help and exit.");
        output.WriteLine("  --version        Print the Agent version and exit.");
        foreach (var (option, description) in AdministrativeSwitches)
            output.WriteLine($"  {option,-30} {description}");
        foreach (var (option, value, description) in ValueSwitches)
            output.WriteLine($"  {option + " " + value,-30} {description}");
        output.WriteLine();
        output.WriteLine("Service control (elevated):  sc.exe query GamingCafeClientAgent | Restart-Service GamingCafeClientAgent");
        output.WriteLine("Logs: %ProgramData%\\GamingCafe\\logs");
    }

    /// <summary>
    /// The Agent host must run as LocalSystem (the service) or elevated. Checked before anything is created under
    /// ProgramData: an unelevated run previously created %ProgramData%\GamingCafe owned by the interactive user, which the
    /// protected-storage validation then rejected as untrusted.
    /// </summary>
    internal static bool CanRunHost()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// One Agent host per PC. The name is in the Global namespace, which standard users cannot create objects in
/// (SeCreateGlobalPrivilege), so a customer account cannot squat on it to keep the service from starting.
/// </summary>
internal sealed class AgentHostInstanceGuard : IDisposable
{
    internal const string DefaultMutexName = @"Global\GamingCafe.ClientAgent.Host";
    private readonly Mutex _mutex;
    private bool _owned;

    private AgentHostInstanceGuard(Mutex mutex, bool owned)
    {
        _mutex = mutex;
        _owned = owned;
    }

    public bool IsOwner => _owned;

    internal static AgentHostInstanceGuard Acquire(string name = DefaultMutexName)
    {
        var mutex = new Mutex(initiallyOwned: false, name);
        bool owned;
        try
        {
            owned = mutex.WaitOne(TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            // The previous host ended without releasing (crash, killed process): this process now owns it.
            owned = true;
        }
        return new AgentHostInstanceGuard(mutex, owned);
    }

    public void Dispose()
    {
        if (_owned)
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            _owned = false;
        }
        _mutex.Dispose();
    }
}
