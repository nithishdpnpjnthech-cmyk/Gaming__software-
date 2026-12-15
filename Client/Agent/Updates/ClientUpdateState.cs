using System.Text.Json;

namespace GamingCafe.ClientAgent.Updates;

/// <summary>
/// What the Agent knows about an update that is under way. It is written before the installer starts, because the
/// installer replaces this very Agent: the new Agent reads it to decide whether the update really happened.
/// </summary>
public sealed record ClientUpdateState(
    Guid CommandId,
    Guid DeviceId,
    string FromVersion,
    string TargetVersion,
    string Sha256,
    string StagedPath,
    string ResultPath,
    DateTime StartedAtUtc,
    string Phase);

public sealed class ClientUpdateStateStore(string dataDirectory)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };
    private readonly string _path = Path.Combine(dataDirectory, "update-state.json");

    public string Path_ => _path;

    public ClientUpdateState? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            return JsonSerializer.Deserialize<ClientUpdateState>(File.ReadAllText(_path), Options);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(ClientUpdateState state)
    {
        Directory.CreateDirectory(dataDirectory);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(state, Options));
        File.Move(temporary, _path, overwrite: true);
    }

    public void Clear()
    {
        try { if (File.Exists(_path)) File.Delete(_path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
