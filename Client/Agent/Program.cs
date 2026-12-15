using System;
using System.IO;
using System.Net.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.Security;

var commandLine = GamingCafe.ClientAgent.AgentCommandLine.Parse(args);
switch (commandLine.Kind)
{
    case GamingCafe.ClientAgent.AgentCommandLine.Kind.Help:
        GamingCafe.ClientAgent.AgentCommandLine.WriteUsage(Console.Out, AgentWorkerService.AgentVersion);
        return 0;
    case GamingCafe.ClientAgent.AgentCommandLine.Kind.Version:
        Console.WriteLine(AgentWorkerService.AgentVersion);
        return 0;
    case GamingCafe.ClientAgent.AgentCommandLine.Kind.Unknown:
        Console.Error.WriteLine($"Unknown option '{commandLine.Switch}'. No Agent was started. Run GamingCafe.ClientAgent.exe --help for the supported options.");
        return 2;
    case GamingCafe.ClientAgent.AgentCommandLine.Kind.Administrative:
        switch (commandLine.Switch)
        {
            case "--provision-maintenance": return MaintenanceAccess.Provision();
            case "--provision-maintenance-stdin": return MaintenanceAccess.ProvisionFromStandardInput();
            case "--stage-lockscreen": return MaintenanceAccess.ConfigureEnforcement(enable: false);
            case "--check-maintenance-storage": return MaintenanceAccess.CheckStorageForSetup();
            case "--launch-staged-lockscreen": return MaintenanceAccess.RequestStagedLaunch();
            case "--enable-lockscreen": return MaintenanceAccess.ConfigureEnforcement(enable: true);
            case "--enable-lockscreen-setup": return MaintenanceAccess.EnableEnforcementFromSetup();
            case "--check-identity": return await new DeviceIdentityManager().InspectAsync();
            case "--repair-maintenance-storage": return MaintenanceAccess.RepairStorage();
            case "--check-recovery-verified": return MaintenanceAccess.CheckRecoveryVerified();
            case "--protection-state": return MaintenanceAccess.ReportProtectionState();
            case "--check-session-guard": return InstallSessionGuard.CheckForInstaller();
            case "--set-endpoint": return EndpointMigration.Run(commandLine.Argument!, Console.Out, Console.Error);
        }
        Console.Error.WriteLine($"Option '{commandLine.Switch}' is not implemented.");
        return 2;
    case GamingCafe.ClientAgent.AgentCommandLine.Kind.DevInstance:
        // Unprivileged and fully isolated; never the production host (see DevelopmentInstance).
        return GamingCafe.ClientAgent.DevelopmentInstance.Run(commandLine.Argument!, args);
}

// Host mode: checked before anything is created under ProgramData, so an unelevated start can neither create a
// user-owned %ProgramData%\GamingCafe nor run a second Agent next to the service.
if (!GamingCafe.ClientAgent.AgentCommandLine.CanRunHost())
{
    Console.Error.WriteLine("The Client Agent runs as the GamingCafeClientAgent Windows service (LocalSystem). It was not started. " +
        "Use 'Restart-Service GamingCafeClientAgent' from an elevated prompt, or run GamingCafe.ClientAgent.exe --help.");
    return 1;
}

using var instanceGuard = GamingCafe.ClientAgent.AgentHostInstanceGuard.Acquire();
if (!instanceGuard.IsOwner)
{
    Console.Error.WriteLine("Another GamingCafe Client Agent is already running on this PC (normally the GamingCafeClientAgent service). " +
        "A second Agent would share its device identity and displace its server connection, so this one was not started. " +
        "Run GamingCafe.ClientAgent.exe --help for administrative options.");
    return 3;
}

var logDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe", "logs");
try
{
    Directory.CreateDirectory(logDir);
}
catch (UnauthorizedAccessException)
{
    Console.Error.WriteLine($"The Client Agent must run as the GamingCafeClientAgent Windows Service (LocalSystem) or from an elevated administrator prompt; it cannot write {logDir}.");
    return 1;
}

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(Path.Combine(logDir, "agent-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
    .CreateLogger();

try
{
    Log.Information("Starting Gaming Cafe Client Agent host...");

    var builder = Host.CreateApplicationBuilder(args);
    builder.Services.AddSerilog(Log.Logger, dispose: false);

    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = "GamingCafeClientAgent";
    });

    builder.Services.AddHttpClient<IApiClient, ApiClient>(client =>
    {
        client.Timeout = TimeSpan.FromSeconds(10);
    }).ConfigurePrimaryHttpMessageHandler(LanConnector.CreateHandler);

    builder.Services.AddSingleton<IAgentConfigurationStore, AgentConfigurationStore>();
    builder.Services.AddSingleton<IDeviceIdentityManager, DeviceIdentityManager>();
    builder.Services.AddSingleton<MaintenanceAccess>();
    builder.Services.AddSingleton<IHardwareMonitor, HardwareMonitor>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Commands.IGameCatalogStore, GamingCafe.ClientAgent.Commands.GameCatalogStore>();
    builder.Services.AddSingleton(sp => new GamingCafe.ClientAgent.Updates.SignedUpdateVerifier(
        new GamingCafe.ClientAgent.Updates.WindowsAuthenticodeVerifier(
            () => sp.GetRequiredService<IAgentConfigurationStore>().Config.TrustedUpdateSignerSha256)));
    builder.Services.AddSingleton(_ => new GamingCafe.ClientAgent.Updates.ClientUpdateStateStore(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe")));
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Updates.UpdateProgress>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Updates.IUpdateProgress>(sp => sp.GetRequiredService<GamingCafe.ClientAgent.Updates.UpdateProgress>());
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Updates.IClientUpdateLauncher, GamingCafe.ClientAgent.Updates.ClientUpdateLauncher>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Updates.ClientUpdateCoordinator>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Updates.UpdateResumeService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<GamingCafe.ClientAgent.Updates.UpdateResumeService>());
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Commands.ICommandExecutionExtensions, GamingCafe.ClientAgent.Commands.CommandExecutionExtensions>();
    builder.Services.AddSingleton<ICommandExecutor, CommandExecutor>();
    builder.Services.AddSingleton<CommandJournal>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Commands.ICommandRouterService, GamingCafe.ClientAgent.Commands.CommandRouterService>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.LockScreen.ILockScreenIpcServer, GamingCafe.ClientAgent.LockScreen.LockScreenIpcServer>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.LockScreen.IInteractiveSessionLauncher, GamingCafe.ClientAgent.LockScreen.InteractiveSessionLauncher>();
    builder.Services.AddSingleton<IDeviceEnrollmentService, DeviceEnrollmentService>();
    builder.Services.AddSingleton<IDeviceAuthenticationService, DeviceAuthenticationService>();
    builder.Services.AddSingleton<IHeartbeatService, HeartbeatService>();
    builder.Services.AddSingleton<ISessionSyncService, SessionSyncService>();

    builder.Services.AddHostedService<AgentWorkerService>();

    var host = builder.Build();
    host.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Client Agent terminated unexpectedly.");
    // A non-zero exit code makes the Service Control Manager apply the configured failure recovery
    // (sc.exe failure ... actions= restart/... and failureflag 1).
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

return 0;
