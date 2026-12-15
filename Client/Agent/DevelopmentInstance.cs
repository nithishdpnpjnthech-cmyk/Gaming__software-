using System.Security.Cryptography;
using System.Text;
using GamingCafe.ClientAgent.Agent;
using GamingCafe.ClientAgent.Commands;
using GamingCafe.ClientAgent.Communication;
using GamingCafe.ClientAgent.Configuration;
using GamingCafe.ClientAgent.Hardware;
using GamingCafe.ClientAgent.LockScreen;
using GamingCafe.ClientAgent.Security;
using GamingCafe.Shared.Constants;
using GamingCafe.Shared.DTOs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace GamingCafe.ClientAgent;

/// <summary>
/// An isolated, unprivileged Agent for local development (<c>--dev-instance &lt;directory&gt;</c>). Everything it owns lives in
/// that directory: configuration, device identity, command journal, session ordering and recovery records, maintenance state
/// and logs. Its IPC pipe name is derived from the directory, so the installed Lock Screen never connects to it and it never
/// touches %ProgramData%\GamingCafe, the installed service or kiosk policy. It does not supervise a Lock Screen, and power,
/// update, process-control and wake commands are refused, so a development PC cannot be shut down or locked out by it.
/// It registers with the server like any device and must be approved by an administrator.
/// </summary>
internal static class DevelopmentInstance
{
    internal static string ValidateDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            throw new ArgumentException("The development instance directory must be an absolute path.");
        var full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        foreach (var forbidden in new[] { Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.Windows })
        {
            var root = Environment.GetFolderPath(forbidden);
            if (!string.IsNullOrEmpty(root) && (full + Path.DirectorySeparatorChar).StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"The development instance must not use {root}; choose a folder such as the repository's .local\\dev-agent.");
        }
        Directory.CreateDirectory(full);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("The development instance directory must not be a link or junction.");
        return full;
    }

    internal static string PipeName(string directory) =>
        "GamingCafe_IPC_Dev_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())))[..16];

    internal static string MutexName(string directory) =>
        @"Local\GamingCafe.ClientAgent.Dev." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())))[..16];

    public static int Run(string requestedDirectory, string[] args)
    {
        string directory;
        try { directory = ValidateDirectory(requestedDirectory); }
        catch (ArgumentException ex) { Console.Error.WriteLine(ex.Message); return 2; }

        var configPath = Path.Combine(directory, "agent_config.json");
        if (!File.Exists(configPath))
        {
            Console.Error.WriteLine($"Create {configPath} first (Start-LocalGCMS.ps1 -WithAgent writes it), for example " +
                "{ \"ServerHost\": \"localhost\", \"ServerPort\": 7071, \"UseHttps\": true, \"BackendDeviceId\": null }.");
            return 2;
        }

        using var guard = AgentHostInstanceGuard.Acquire(MutexName(directory));
        if (!guard.IsOwner)
        {
            Console.Error.WriteLine("A development Agent already runs for this directory.");
            return 3;
        }

        var logDirectory = Path.Combine(directory, "logs");
        Directory.CreateDirectory(logDirectory);
        Log.Logger = new LoggerConfiguration().MinimumLevel.Information().Enrich.FromLogContext()
            .WriteTo.Console().WriteTo.File(Path.Combine(logDirectory, "agent-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7)
            .CreateLogger();
        try
        {
            Log.Information("Starting ISOLATED DEVELOPMENT Agent in {Directory} (pipe {Pipe}). Power, update and kiosk actions are disabled.",
                directory, PipeName(directory));
            var builder = Host.CreateApplicationBuilder(args.Length >= 2 ? args[2..] : []);
            builder.Services.AddSerilog(Log.Logger, dispose: false);
            builder.Services.AddHttpClient<IApiClient, ApiClient>(client => client.Timeout = TimeSpan.FromSeconds(10))
                .ConfigurePrimaryHttpMessageHandler(LanConnector.CreateHandler);
            builder.Services.AddSingleton<IAgentConfigurationStore>(_ => new AgentConfigurationStore(configPath));
            builder.Services.AddSingleton<IDeviceIdentityManager>(_ => new DeviceIdentityManager(directory));
            builder.Services.AddSingleton(sp => new MaintenanceAccess(sp.GetRequiredService<IAgentConfigurationStore>(),
                sp.GetRequiredService<IDeviceIdentityManager>(), sp.GetRequiredService<ILogger<MaintenanceAccess>>(), directory, () => { }));
            builder.Services.AddSingleton<IHardwareMonitor, HardwareMonitor>();
            builder.Services.AddSingleton<IGameCatalogStore, GameCatalogStore>();
            builder.Services.AddSingleton<ILockScreenIpcServer>(sp => new LockScreenIpcServer(sp.GetRequiredService<ILogger<LockScreenIpcServer>>(),
                PipeName(directory), serviceSession: false, sp.GetRequiredService<MaintenanceAccess>(), lockStoreDirectory: directory));
            builder.Services.AddSingleton(sp => new Updates.ClientUpdateCoordinator(sp.GetRequiredService<ILockScreenIpcServer>(),
                sp.GetRequiredService<ILogger<Updates.ClientUpdateCoordinator>>(), dataDirectory: directory));
            builder.Services.AddSingleton<ICommandExecutionExtensions, CommandExecutionExtensions>();
            builder.Services.AddSingleton<CommandExecutor>();
            builder.Services.AddSingleton<ICommandExecutor>(sp => new DevelopmentCommandExecutor(sp.GetRequiredService<CommandExecutor>()));
            builder.Services.AddSingleton(_ => new CommandJournal(directory));
            builder.Services.AddSingleton<ICommandRouterService, CommandRouterService>();
            builder.Services.AddSingleton<IDeviceEnrollmentService, DeviceEnrollmentService>();
            builder.Services.AddSingleton<IDeviceAuthenticationService, DeviceAuthenticationService>();
            builder.Services.AddSingleton<IHeartbeatService, HeartbeatService>();
            builder.Services.AddSingleton<ISessionSyncService, SessionSyncService>();
            // No interactive session launcher: the development Agent never starts or supervises a Lock Screen.
            builder.Services.AddHostedService(sp => new AgentWorkerService(
                sp.GetRequiredService<IAgentConfigurationStore>(), sp.GetRequiredService<IDeviceIdentityManager>(),
                sp.GetRequiredService<IApiClient>(), sp.GetRequiredService<IHardwareMonitor>(), sp.GetRequiredService<ICommandExecutor>(),
                sp.GetRequiredService<ILockScreenIpcServer>(), sp.GetRequiredService<ILogger<AgentWorkerService>>(),
                sessionLauncher: null, commandJournal: sp.GetRequiredService<CommandJournal>(), maintenance: sp.GetRequiredService<MaintenanceAccess>(),
                orderingStoreDirectory: directory,
                enrollmentService: sp.GetRequiredService<IDeviceEnrollmentService>(), authenticationService: sp.GetRequiredService<IDeviceAuthenticationService>(),
                heartbeatService: sp.GetRequiredService<IHeartbeatService>(), gameCatalogStore: sp.GetRequiredService<IGameCatalogStore>(),
                commandRouterService: sp.GetRequiredService<ICommandRouterService>(), sessionSyncService: sp.GetRequiredService<ISessionSyncService>()));
            builder.Build().Run();
            return 0;
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Development Agent terminated unexpectedly.");
            return 1;
        }
        finally { Log.CloseAndFlush(); }
    }
}

/// <summary>Refuses every command that could power off, update or alter processes on a development PC.</summary>
internal sealed class DevelopmentCommandExecutor(ICommandExecutor inner) : ICommandExecutor
{
    internal static readonly HashSet<string> Disabled = new(StringComparer.OrdinalIgnoreCase)
    {
        CommandTypes.Shutdown, CommandTypes.Restart, CommandTypes.Sleep, CommandTypes.Hibernate,
        CommandTypes.UpdateClient, CommandTypes.CloseApprovedApplication, CommandTypes.Wake,
    };

    public Task<CommandAckDto> ExecuteCommandAsync(DeviceCommandDto command)
    {
        if (!Disabled.Contains(CommandTypes.Normalize(command.CommandType)))
            return inner.ExecuteCommandAsync(command);
        return Task.FromResult(new CommandAckDto
        {
            CommandId = command.CommandId,
            DeviceId = command.DeviceId,
            Status = "UNSUPPORTED",
            ErrorMessage = $"{command.CommandType} is disabled in the isolated development Agent; test it on a dedicated gaming PC or VM.",
            ExecutedAtUtc = DateTime.UtcNow,
        });
    }

    public PowerCapabilities GetPowerCapabilities() => new(false, false);
}
