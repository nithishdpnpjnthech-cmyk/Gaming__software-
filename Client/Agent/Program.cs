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

if (args is ["--provision-maintenance"])
    return MaintenanceAccess.Provision();
if (args is ["--provision-maintenance-stdin"])
    return MaintenanceAccess.ProvisionFromStandardInput();
if (args is ["--stage-lockscreen"])
    return MaintenanceAccess.ConfigureEnforcement(enable: false);
if (args is ["--check-maintenance-storage"])
    return MaintenanceAccess.CheckStorageForSetup();
if (args is ["--launch-staged-lockscreen"])
    return MaintenanceAccess.RequestStagedLaunch();
if (args is ["--enable-lockscreen"])
    return MaintenanceAccess.ConfigureEnforcement(enable: true);
if (args is ["--enable-lockscreen-setup"])
    return MaintenanceAccess.EnableEnforcementFromSetup();
if (args is ["--check-identity"])
    return await new DeviceIdentityManager().InspectAsync();
if (args is ["--repair-maintenance-storage"])
    return MaintenanceAccess.RepairStorage();
if (args is ["--check-recovery-verified"])
    return MaintenanceAccess.CheckRecoveryVerified();
if (args is ["--protection-state"])
    return MaintenanceAccess.ReportProtectionState();
if (args is ["--check-session-guard"])
    return InstallSessionGuard.CheckForInstaller();

var logDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe", "logs");
try
{
    Directory.CreateDirectory(logDir);
}
catch (UnauthorizedAccessException)
{
    Console.Error.WriteLine($"The Client Agent must run as the GamingCafeClientAgent Windows Service (LocalSystem) or from an elevated administrator prompt; it cannot write {logDir}.");
    Environment.Exit(1);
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
    });

    builder.Services.AddSingleton<IAgentConfigurationStore, AgentConfigurationStore>();
    builder.Services.AddSingleton<IDeviceIdentityManager, DeviceIdentityManager>();
    builder.Services.AddSingleton<MaintenanceAccess>();
    builder.Services.AddSingleton<IHardwareMonitor, HardwareMonitor>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Commands.IGameCatalogStore, GamingCafe.ClientAgent.Commands.GameCatalogStore>();
    builder.Services.AddSingleton(sp => new GamingCafe.ClientAgent.Updates.SignedUpdateVerifier(
        new GamingCafe.ClientAgent.Updates.WindowsAuthenticodeVerifier(
            () => sp.GetRequiredService<IAgentConfigurationStore>().Config.TrustedUpdateSignerSha256)));
    builder.Services.AddSingleton<GamingCafe.ClientAgent.Updates.ClientUpdateCoordinator>();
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
