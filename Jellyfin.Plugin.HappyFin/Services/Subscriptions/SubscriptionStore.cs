using System.Text.Json;

namespace Jellyfin.Plugin.HappyFin.Services.Subscriptions;

/// <summary>
/// End dates and, for blocked accounts, the rights they had before. Saved right away on every change, because losing the
/// old rights would mean they cannot be given back. A corrupt or missing file starts empty: then nobody gets blocked.
/// Not thread-safe by itself; <see cref="SubscriptionService"/> serialises all access.
/// </summary>
public sealed class SubscriptionStore
{
    private readonly string? _path;
    private readonly Data _data;

    /// <summary>Loads the file. <paramref name="path"/> = null keeps everything in memory (tests).</summary>
    public SubscriptionStore(string? path)
    {
        _path = path;
        _data = StateFile.Load<Data>(path);
    }

    /// <summary>The ids of all accounts with a record.</summary>
    public IReadOnlyList<Guid> Ids => _data.Users.Keys.Select(Guid.Parse).ToList();

    /// <summary>The record of an account, or null.</summary>
    public SubscriptionRecord? Get(Guid userId) => _data.Users.GetValueOrDefault(userId.ToString("N"));

    /// <summary>Stores (or replaces) a record.</summary>
    public void Set(Guid userId, SubscriptionRecord record) => _data.Users[userId.ToString("N")] = record;

    /// <summary>Forgets an account.</summary>
    public void Remove(Guid userId) => _data.Users.Remove(userId.ToString("N"));

    /// <summary>Writes the file; false when that failed.</summary>
    public bool Save() => _path is null || StateFile.TryWrite(_path, JsonSerializer.Serialize(_data));

    private sealed class Data
    {
        public Dictionary<string, SubscriptionRecord> Users { get; set; } = new(StringComparer.Ordinal);
    }
}
