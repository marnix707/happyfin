using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.HappyFin.Services.Accounts;

/// <summary>An account that was seen playing from several outside addresses at the same moment.</summary>
public sealed class ConcurrentEvent
{
    /// <summary>When it was seen.</summary>
    public DateTimeOffset At { get; set; }

    /// <summary>The outside addresses (IPv6 as /64).</summary>
    public List<string> Ips { get; set; } = [];
}

/// <summary>What we remember per account.</summary>
public sealed class UserActivity
{
    /// <summary>User name at the last sighting.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Outside address (IPv6 as /64) to the moment it was last seen.</summary>
    public Dictionary<string, DateTimeOffset> Ips { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Moments the account played from several outside addresses at once.</summary>
    public List<ConcurrentEvent> Events { get; set; } = [];
}

/// <summary>One row of the sharing report (names fixed lowercase because Jellyfin 12.4 would otherwise send PascalCase).</summary>
public sealed record SharingRow(
    [property: JsonPropertyName("user")] string User,
    [property: JsonPropertyName("level")] string Level,
    [property: JsonPropertyName("distinctIps")] int DistinctIps,
    [property: JsonPropertyName("ips")] IReadOnlyList<string> Ips,
    [property: JsonPropertyName("concurrentCount")] int ConcurrentCount,
    [property: JsonPropertyName("lastConcurrent")] string? LastConcurrent,
    [property: JsonPropertyName("lastConcurrentIps")] IReadOnlyList<string> LastConcurrentIps);

/// <summary>
/// Remembers, per account, from which outside addresses it was used and when it played from several at the same time.
/// Used to point out accounts that look shared. It only reports; it never blocks anything.
///
/// Honest limits: people on the same home network share one address, one person on a phone and a TV is also two addresses,
/// and behind a reverse proxy every viewer can look the same. So this is a hint for a human, not proof.
///
/// Privacy: addresses are kept for <see cref="RetentionDays"/> days in a file in the plugin folder of the server (IPv6 is cut
/// to its /64 prefix). Thread-safe, written atomically.
/// </summary>
public sealed class AccountActivityStore
{
    /// <summary>How long addresses and events are kept.</summary>
    public const int RetentionDays = 14;

    /// <summary>The report looks at this many days.</summary>
    public const int WindowDays = 7;

    private const int MaxIpsPerUser = 40;
    private const int MaxEventsPerUser = 20;
    private static readonly TimeSpan SameEventWindow = TimeSpan.FromHours(1);

    private readonly object _lock = new();
    private readonly string? _path;
    private Data _data = new();
    private bool _dirty;

    /// <summary>Creates a store. <paramref name="path"/> = null keeps everything in memory (tests).</summary>
    public AccountActivityStore(string? path)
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
                _data = new Data();   // corrupt file: start empty, only history is lost
            }
        }
    }

    /// <summary>"192.0.2.7" stays as it is; an IPv6 address becomes its /64 prefix, because those change all the time.</summary>
    public static string Normalize(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }

    /// <summary>This account was used from these outside addresses just now.</summary>
    public void NoteIps(DateTimeOffset now, Guid userId, string name, IEnumerable<string> ips)
    {
        lock (_lock)
        {
            var user = UserFor(userId, name);
            foreach (var ip in ips)
            {
                if (!user.Ips.TryGetValue(ip, out var last) || last < now)
                {
                    user.Ips[ip] = now;
                    _dirty = true;
                }
            }

            while (user.Ips.Count > MaxIpsPerUser)
            {
                user.Ips.Remove(user.Ips.MinBy(kv => kv.Value).Key);
            }
        }
    }

    /// <summary>
    /// This account plays from several outside addresses at once. Returns true when this is a new sighting (the same set of
    /// addresses within an hour counts as one), so the caller can log it once.
    /// </summary>
    public bool NoteConcurrent(DateTimeOffset now, Guid userId, string name, IReadOnlyCollection<string> ips)
    {
        lock (_lock)
        {
            var user = UserFor(userId, name);
            var set = ips.OrderBy(i => i, StringComparer.Ordinal).ToList();
            var latest = user.Events.LastOrDefault();
            if (latest is not null && now - latest.At < SameEventWindow && latest.Ips.SequenceEqual(set))
            {
                return false;
            }

            user.Events.Add(new ConcurrentEvent { At = now, Ips = set });
            while (user.Events.Count > MaxEventsPerUser)
            {
                user.Events.RemoveAt(0);
            }

            _dirty = true;
            return true;
        }
    }

    /// <summary>Forgets what is older than <see cref="RetentionDays"/>.</summary>
    public void Prune(DateTimeOffset now)
    {
        lock (_lock)
        {
            var cutoff = now.AddDays(-RetentionDays);
            foreach (var (id, user) in _data.Users.ToList())
            {
                foreach (var ip in user.Ips.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
                {
                    user.Ips.Remove(ip);
                    _dirty = true;
                }

                _dirty |= user.Events.RemoveAll(e => e.At < cutoff) > 0;
                if (user.Ips.Count == 0 && user.Events.Count == 0)
                {
                    _data.Users.Remove(id);
                    _dirty = true;
                }
            }
        }
    }

    /// <summary>Deletes everything.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _data = new Data();
            _dirty = true;
        }

        SaveIfDirty();
    }

    /// <summary>
    /// Accounts that look shared, most suspicious first. Level "concurrent": played from several outside addresses at the
    /// same time within the last <see cref="WindowDays"/> days. Level "many": at least <paramref name="ipThreshold"/> different
    /// outside addresses in that time.
    /// </summary>
    public IReadOnlyList<SharingRow> GetReport(DateTimeOffset now, int ipThreshold, ISet<string>? ignoredNames = null)
    {
        lock (_lock)
        {
            var since = now.AddDays(-WindowDays);
            var rows = new List<SharingRow>();
            foreach (var user in _data.Users.Values)
            {
                if (ignoredNames is not null && ignoredNames.Contains(user.Name))
                {
                    continue;
                }

                var ips = user.Ips.Where(kv => kv.Value >= since).OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();
                var events = user.Events.Where(e => e.At >= since).ToList();
                var level = events.Count > 0 ? "concurrent" : (ips.Count >= Math.Max(2, ipThreshold) ? "many" : null);
                if (level is null)
                {
                    continue;
                }

                var last = events.LastOrDefault();
                rows.Add(new SharingRow(
                    user.Name,
                    level,
                    ips.Count,
                    ips.Take(10).ToList(),
                    events.Count,
                    last?.At.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                    last?.Ips ?? []));
            }

            return rows
                .OrderBy(r => r.Level == "concurrent" ? 0 : 1)
                .ThenByDescending(r => r.ConcurrentCount)
                .ThenByDescending(r => r.DistinctIps)
                .ThenBy(r => r.User, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>Writes the file if something changed.</summary>
    public void SaveIfDirty()
    {
        string json;
        lock (_lock)
        {
            if (!_dirty || _path is null)
            {
                _dirty = false;
                return;
            }

            json = JsonSerializer.Serialize(_data);
            _dirty = false;
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path!, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_lock)
            {
                _dirty = true;   // try again next time
            }
        }
    }

    private UserActivity UserFor(Guid userId, string name)
    {
        var key = userId.ToString("N");
        if (!_data.Users.TryGetValue(key, out var user))
        {
            user = new UserActivity();
            _data.Users[key] = user;
            _dirty = true;
        }

        var clean = name.Trim().Length > 80 ? name.Trim()[..80] : name.Trim();
        if (clean.Length > 0 && user.Name != clean)
        {
            user.Name = clean;
            _dirty = true;
        }

        return user;
    }

    private sealed class Data
    {
        public Dictionary<string, UserActivity> Users { get; set; } = new(StringComparer.Ordinal);
    }
}
