using System.Text.Json;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>
/// Remembers which user has dismissed which revision of the welcome message. Kept in a small JSON file
/// next to the plugin configuration (not in the settings XML: this is state, not a setting).
/// Thread-safe; every change is written atomically (temp file + move).
/// </summary>
public sealed class WelcomeStore
{
    private readonly object _lock = new();
    private readonly string? _path;
    private Data _data = new();

    /// <summary>Creates a store. <paramref name="path"/> = null keeps everything in memory (tests).</summary>
    public WelcomeStore(string? path)
    {
        _path = path;
        if (path is not null && File.Exists(path))
        {
            try
            {
                _data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new Data();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // Corrupt or unreadable file: start empty. Worst case people see the message once more.
                _data = new Data();
            }
        }
    }

    /// <summary>True once the one-time "existing users count as welcomed" step has been done.</summary>
    public bool BaselineDone
    {
        get { lock (_lock) { return _data.BaselineDone; } }
    }

    /// <summary>The revision this user has dismissed (0 = never).</summary>
    public int SeenRevision(Guid userId)
    {
        lock (_lock)
        {
            return _data.Seen.TryGetValue(userId.ToString("N"), out var revision) ? revision : 0;
        }
    }

    /// <summary>Marks users as having seen <paramref name="revision"/> and optionally completes the baseline.</summary>
    public void MarkSeen(IEnumerable<Guid> userIds, int revision, bool completeBaseline = false)
    {
        lock (_lock)
        {
            foreach (var id in userIds)
            {
                var key = id.ToString("N");
                if (!_data.Seen.TryGetValue(key, out var current) || current < revision)
                {
                    _data.Seen[key] = revision;
                }
            }

            if (completeBaseline)
            {
                _data.BaselineDone = true;
            }

            Save();
        }
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_data));
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not fatal: the state stays in memory; after a restart someone may see the message again.
        }
    }

    private sealed class Data
    {
        public bool BaselineDone { get; set; }

        public Dictionary<string, int> Seen { get; set; } = new();
    }
}
