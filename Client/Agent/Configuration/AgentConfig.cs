using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace GamingCafe.ClientAgent.Configuration;

public class AgentConfig
{
    public string ServerHost { get; set; } = "127.0.0.1";
    public int ServerPort { get; set; } = 5022;
    public bool UseHttps { get; set; } = true;
    public string? DisplayName { get; set; }
    public int HeartbeatIntervalSeconds { get; set; } = 5;
    public int MaintenanceTimeoutMinutes { get; set; } = 30;
    public int TokenRefreshMarginSeconds { get; set; } = 180;
    public Guid? BackendDeviceId { get; set; }
    // SHA-256 hashes of explicitly approved update-signing certificates. Empty disables signed updates.
    public string[] TrustedUpdateSignerSha256 { get; set; } = Array.Empty<string>();
    [System.Text.Json.Serialization.JsonExtensionData]
    public System.Collections.Generic.Dictionary<string, JsonElement>? AdditionalSettings { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string ServerBaseUrl
    {
        get
        {
            if (!UseHttps)
                throw new InvalidOperationException("Set UseHttps to true in ProgramData GamingCafe agent_config.json.");
            if (Uri.CheckHostName(ServerHost) == UriHostNameType.Unknown || ServerPort is < 1 or > 65535)
                throw new InvalidOperationException("Set a valid ServerHost and ServerPort in ProgramData GamingCafe agent_config.json.");

            return new UriBuilder(Uri.UriSchemeHttps, ServerHost, ServerPort).Uri.GetLeftPart(UriPartial.Authority);
        }
    }
    [System.Text.Json.Serialization.JsonIgnore]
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
    private static readonly string DefaultDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GamingCafe");
    private readonly string _configPath;
    private readonly string _configDirectory;

    public AgentConfigurationStore() : this(Path.Combine(DefaultDirectory, "agent_config.json")) { }

    internal AgentConfigurationStore(string path)
    {
        _configPath = Path.GetFullPath(path);
        _configDirectory = Path.GetDirectoryName(_configPath)!;
    }

    private AgentConfig _config = new();
    public AgentConfig Config => _config;

    public bool IsConfigured => File.Exists(_configPath);

    public async Task LoadAsync()
    {
        if (!File.Exists(_configPath))
            return;

        try
        {
            var json = await File.ReadAllTextAsync(_configPath);
            _config = JsonSerializer.Deserialize<AgentConfig>(json)
                ?? throw new JsonException();
            _ = _config.ServerBaseUrl;
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("ProgramData GamingCafe agent_config.json must contain valid Agent settings.");
        }
    }

    public async Task SaveAsync(AgentConfig newConfig)
    {
        _ = newConfig.ServerBaseUrl;
        Directory.CreateDirectory(_configDirectory);
        var json = JsonSerializer.Serialize(newConfig, new JsonSerializerOptions { WriteIndented = true });
        var temporary = Path.Combine(_configDirectory, $"agent-config-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, json);
            File.Move(temporary, _configPath, overwrite: true);
            _config = newConfig;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
