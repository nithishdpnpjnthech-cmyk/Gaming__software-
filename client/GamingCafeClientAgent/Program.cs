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
if (args is ["--stage-lockscreen"])
    return MaintenanceAccess.ConfigureEnforcement(enable: false);
if (args is ["--enable-lockscreen"])
    return MaintenanceAccess.ConfigureEnforcement(enable: true);
if (args is ["--check-identity"])
    return await new DeviceIdentityManager().InspectAsync();

var logDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe", "logs");
Directory.CreateDirectory(logDir);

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
    builder.Services.AddSingleton<ICommandExecutor, CommandExecutor>();
    builder.Services.AddSingleton<CommandJournal>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.LockScreen.ILockScreenIpcServer, GamingCafe.ClientAgent.LockScreen.LockScreenIpcServer>();
    builder.Services.AddSingleton<GamingCafe.ClientAgent.LockScreen.IInteractiveSessionLauncher, GamingCafe.ClientAgent.LockScreen.InteractiveSessionLauncher>();

    builder.Services.AddHostedService<AgentWorkerService>();

    var host = builder.Build();
    host.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Client Agent terminated unexpectedly.");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}

return 0;
