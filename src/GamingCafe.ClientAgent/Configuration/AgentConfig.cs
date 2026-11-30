using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace GamingCafe.ClientAgent.Configuration;

public class AgentConfig
{
    public string ServerHost { get; set; } = "127.0.0.1";
    public int ServerPort { get; set; } = 5022;
    public bool UseHttps { get; set; } = false;
    public int HeartbeatIntervalSeconds { get; set; } = 5;
    public int TokenRefreshMarginSeconds { get; set; } = 180;
    public Guid? BackendDeviceId { get; set; }

    public string ServerBaseUrl => $"{(UseHttps ? "https" : "http")}://{ServerHost}:{ServerPort}";
    public string HubUrl => $"{ServerBaseUrl}/hubs/agent";
}

public interface IAgentConfigurationStore
{
    AgentConfig Config { get; }
    Task LoadAsync();
    Task SaveAsync(AgentConfig newConfig);
    bool IsConfigured { get; }
}

public class AgentConfigurationStore : IAgentConfigurationStore
{
    private static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "agent_config.json");

    private AgentConfig _config = new();
    public AgentConfig Config => _config;

    public bool IsConfigured => File.Exists(ConfigPath);

    public async Task LoadAsync()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                var json = await File.ReadAllTextAsync(ConfigPath);
                var loaded = JsonSerializer.Deserialize<AgentConfig>(json);
                if (loaded != null)
                {
                    _config = loaded;
                }
            }
        }
        catch
        {
            _config = new AgentConfig();
        }
    }

    public async Task SaveAsync(AgentConfig newConfig)
    {
        Directory.CreateDirectory(ConfigDir);
        _config = newConfig;
        var json = JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(ConfigPath, json);
    }
}
