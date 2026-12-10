using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace GamingCafe.LockScreen.ViewModels;

public sealed class PlayerPreferencesData
{
    public HashSet<Guid> FavoriteGameIds { get; set; } = [];
    public List<Guid> RecentGameIds { get; set; } = [];
}

public interface IPlayerPreferencesStore
{
    bool IsFavorite(Guid gameId);
    IReadOnlyList<Guid> GetRecentIds();
    bool ToggleFavorite(Guid gameId);
    void RecordLaunched(Guid gameId);
}

public sealed class PlayerPreferencesStore : IPlayerPreferencesStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private PlayerPreferencesData _data = new();

    public PlayerPreferencesStore() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "GamingCafe", "player-prefs.json"))
    {
    }

    public PlayerPreferencesStore(string path)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        LoadSafe();
    }

    public bool IsFavorite(Guid gameId)
    {
        lock (_gate)
            return _data.FavoriteGameIds.Contains(gameId);
    }

    public IReadOnlyList<Guid> GetRecentIds()
    {
        lock (_gate)
            return _data.RecentGameIds.ToArray();
    }

    public bool ToggleFavorite(Guid gameId)
    {
        if (gameId == Guid.Empty) return false;
        lock (_gate)
        {
            bool added = _data.FavoriteGameIds.Add(gameId);
            if (!added)
                _data.FavoriteGameIds.Remove(gameId);
            SaveSafe();
            return added;
        }
    }

    public void RecordLaunched(Guid gameId)
    {
        if (gameId == Guid.Empty) return;
        lock (_gate)
        {
            _data.RecentGameIds.Remove(gameId);
            _data.RecentGameIds.Insert(0, gameId);
            if (_data.RecentGameIds.Count > 24)
                _data.RecentGameIds.RemoveRange(24, _data.RecentGameIds.Count - 24);
            SaveSafe();
        }
    }

    private void LoadSafe()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var loaded = JsonSerializer.Deserialize<PlayerPreferencesData>(File.ReadAllText(_path));
            if (loaded != null)
            {
                loaded.FavoriteGameIds ??= [];
                loaded.RecentGameIds ??= [];
                _data = loaded;
            }
        }
        catch
        {
            _data = new PlayerPreferencesData();
        }
    }

    private void SaveSafe()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data));
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            // Player UI preferences never block session execution.
        }
    }
}
