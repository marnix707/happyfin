using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.HappyFin.Services.Statistics;

/// <summary>One person on one day.</summary>
public sealed class UserDay
{
    /// <summary>Number of times this person started something.</summary>
    public int Plays { get; set; }

    /// <summary>Seconds this person was actively watching (paused time does not count).</summary>
    public long Seconds { get; set; }

    /// <summary>Number of plays that counted as really watched (see <see cref="StatisticsService"/>).</summary>
    public int Watched { get; set; }
}

/// <summary>Everything we know about one day.</summary>
public sealed class DayStats
{
    /// <summary>Number of playback starts.</summary>
    public int Plays { get; set; }

    /// <summary>Plays that counted as "watched": watched long enough (YouTube-style view versus start).</summary>
    public int Watched { get; set; }

    /// <summary>Total seconds of active watching.</summary>
    public long WatchSeconds { get; set; }

    /// <summary>Highest number of simultaneous streams seen.</summary>
    public int PeakStreams { get; set; }

    /// <summary>Local time (HH:mm) the peak of simultaneous streams was first reached.</summary>
    public string? PeakStreamsAt { get; set; }

    /// <summary>Highest number of people online seen.</summary>
    public int PeakOnline { get; set; }

    /// <summary>Local time (HH:mm) the peak of people online was first reached.</summary>
    public string? PeakOnlineAt { get; set; }

    /// <summary>Distinct people (user ids) who watched.</summary>
    public HashSet<string> Viewers { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Per person (by name at that time).</summary>
    public Dictionary<string, UserDay> Users { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Plays per title (a series counts as one title).</summary>
    public Dictionary<string, int> Titles { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Watched (see <see cref="Watched"/>) per title.</summary>
    public Dictionary<string, int> TitlesWatched { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>JSON rows (names fixed lowercase because Jellyfin 12.4 would otherwise send PascalCase).</summary>
public sealed record StatsDayRow(
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("plays")] int Plays,
    [property: JsonPropertyName("watched")] int Watched,
    [property: JsonPropertyName("watchMinutes")] int WatchMinutes,
    [property: JsonPropertyName("viewers")] int Viewers,
    [property: JsonPropertyName("peakStreams")] int PeakStreams,
    [property: JsonPropertyName("peakStreamsAt")] string? PeakStreamsAt,
    [property: JsonPropertyName("peakOnline")] int PeakOnline,
    [property: JsonPropertyName("peakOnlineAt")] string? PeakOnlineAt);

/// <summary>A ranking row.</summary>
public sealed record StatsTopRow(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("plays")] int Plays,
    [property: JsonPropertyName("watched")] int Watched,
    [property: JsonPropertyName("minutes")] int Minutes);

/// <summary>Totals over the last 30 days.</summary>
public sealed record StatsSummary(
    [property: JsonPropertyName("plays")] int Plays,
    [property: JsonPropertyName("watched")] int Watched,
    [property: JsonPropertyName("watchHours")] double WatchHours,
    [property: JsonPropertyName("viewers")] int Viewers,
    [property: JsonPropertyName("peakStreams")] int PeakStreams,
    [property: JsonPropertyName("peakOnline")] int PeakOnline);

/// <summary>What the store can tell without Jellyfin (the live numbers are added by the service).</summary>
public sealed record StatsHistory(
    IReadOnlyList<StatsDayRow> Days,
    StatsSummary Last30,
    IReadOnlyList<StatsTopRow> TopUsers,
    IReadOnlyList<StatsTopRow> TopTitles,
    int AllTimePeakStreams,
    string? AllTimePeakDate,
    string? Since);

/// <summary>
/// The history of the server in numbers: per day how many plays, how much watching, who watched, the busiest moment.
/// No watching habits per title per person are kept: only per-day totals per person and per title. Kept in a small JSON file
/// next to the plugin configuration (never leaves the server), thread-safe, written atomically, pruned to a fixed number of days.
/// </summary>
public sealed class StatisticsStore
{
    /// <summary>How many days of history are kept.</summary>
    public const int RetentionDays = 90;

    private const int MaxTitlesPerDay = 100;
    private const int MaxUsersPerDay = 200;
    private const int MaxNameLength = 80;

    private readonly object _lock = new();
    private readonly string? _path;
    private readonly Func<DateTimeOffset, DateTime> _toLocalDate;
    private Data _data = new();
    private bool _dirty;

    /// <summary>
    /// Creates a store. <paramref name="path"/> = null keeps everything in memory (tests).
    /// <paramref name="toLocalDate"/> decides which day a moment belongs to (default: the server's local time).
    /// </summary>
    public StatisticsStore(string? path, Func<DateTimeOffset, DateTime>? toLocalDate = null)
    {
        _path = path;
        _toLocalDate = toLocalDate ?? (d => d.ToLocalTime().DateTime);
        if (path is not null && File.Exists(path))
        {
            try
            {
                _data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new Data();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                // Corrupt or unreadable file: start empty. Only history is lost, nothing else depends on it.
                _data = new Data();
            }
        }
    }

    /// <summary>Someone started playing something.</summary>
    public void RecordPlay(DateTimeOffset now, Guid userId, string userName, string title)
    {
        lock (_lock)
        {
            var day = DayFor(now);
            day.Plays++;
            day.Viewers.Add(userId.ToString("N"));
            var user = UserFor(day, userName);
            if (user is not null)
            {
                user.Plays++;
            }

            var cleanTitle = Clean(title);
            if (cleanTitle.Length > 0 && (day.Titles.ContainsKey(cleanTitle) || day.Titles.Count < MaxTitlesPerDay))
            {
                day.Titles[cleanTitle] = day.Titles.GetValueOrDefault(cleanTitle) + 1;
            }

            _dirty = true;
        }
    }

    /// <summary>A play reached the "watched" threshold (counted once per play).</summary>
    public void RecordWatched(DateTimeOffset now, Guid userId, string userName, string title)
    {
        lock (_lock)
        {
            var day = DayFor(now);
            day.Watched++;
            day.Viewers.Add(userId.ToString("N"));
            var user = UserFor(day, userName);
            if (user is not null)
            {
                user.Watched++;
            }

            var cleanTitle = Clean(title);
            if (cleanTitle.Length > 0 && (day.TitlesWatched.ContainsKey(cleanTitle) || day.TitlesWatched.Count < MaxTitlesPerDay))
            {
                day.TitlesWatched[cleanTitle] = day.TitlesWatched.GetValueOrDefault(cleanTitle) + 1;
            }

            _dirty = true;
        }
    }

    /// <summary>Someone was actively watching for <paramref name="seconds"/> seconds.</summary>
    public void AddWatchTime(DateTimeOffset now, Guid userId, string userName, int seconds)
    {
        if (seconds <= 0)
        {
            return;
        }

        lock (_lock)
        {
            var day = DayFor(now);
            day.WatchSeconds += seconds;
            day.Viewers.Add(userId.ToString("N"));
            var user = UserFor(day, userName);
            if (user is not null)
            {
                user.Seconds += seconds;
            }

            _dirty = true;
        }
    }

    /// <summary>A measurement of how busy the server is right now (keeps the peaks).</summary>
    public void RecordSample(DateTimeOffset now, int streams, int online)
    {
        lock (_lock)
        {
            var day = DayFor(now);
            var changed = false;
            var at = _toLocalDate(now).ToString("HH:mm", CultureInfo.InvariantCulture);
            if (streams > day.PeakStreams)
            {
                day.PeakStreams = streams;
                day.PeakStreamsAt = at;
                changed = true;
            }

            if (online > day.PeakOnline)
            {
                day.PeakOnline = online;
                day.PeakOnlineAt = at;
                changed = true;
            }

            if (streams > _data.AllTimePeakStreams)
            {
                _data.AllTimePeakStreams = streams;
                _data.AllTimePeakDate = Key(_toLocalDate(now));
                changed = true;
            }

            _data.Since ??= Key(_toLocalDate(now));
            _dirty |= changed;
        }
    }

    /// <summary>Removes days older than <see cref="RetentionDays"/>.</summary>
    public void Prune(DateTimeOffset now)
    {
        lock (_lock)
        {
            var oldest = Key(_toLocalDate(now).Date.AddDays(-RetentionDays + 1));
            foreach (var key in _data.Days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList())
            {
                _data.Days.Remove(key);
                _dirty = true;
            }
        }
    }

    /// <summary>Deletes all history.</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _data = new Data();
            _dirty = true;
        }

        SaveIfDirty();
    }

    /// <summary>The numbers for the settings page: the last <paramref name="days"/> days, 30-day totals and rankings.</summary>
    public StatsHistory GetHistory(DateTimeOffset now, int days = 14)
    {
        lock (_lock)
        {
            var today = _toLocalDate(now).Date;
            var rows = new List<StatsDayRow>();
            for (var i = days - 1; i >= 0; i--)
            {
                var date = today.AddDays(-i);
                var key = Key(date);
                if (_data.Days.TryGetValue(key, out var d))
                {
                    rows.Add(new StatsDayRow(key, d.Plays, d.Watched, (int)(d.WatchSeconds / 60), d.Viewers.Count, d.PeakStreams, d.PeakStreamsAt, d.PeakOnline, d.PeakOnlineAt));
                }
                else
                {
                    rows.Add(new StatsDayRow(key, 0, 0, 0, 0, 0, null, 0, null));
                }
            }

            var last30 = Enumerable.Range(0, 30)
                .Select(i => _data.Days.GetValueOrDefault(Key(today.AddDays(-i))))
                .Where(d => d is not null)
                .Select(d => d!)
                .ToList();

            var viewers = new HashSet<string>(StringComparer.Ordinal);
            var users = new Dictionary<string, (int Plays, int Watched, long Seconds)>(StringComparer.Ordinal);
            var titles = new Dictionary<string, int>(StringComparer.Ordinal);
            var titlesWatched = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var d in last30)
            {
                viewers.UnionWith(d.Viewers);
                foreach (var (name, u) in d.Users)
                {
                    var cur = users.GetValueOrDefault(name);
                    users[name] = (cur.Plays + u.Plays, cur.Watched + u.Watched, cur.Seconds + u.Seconds);
                }

                foreach (var (title, count) in d.TitlesWatched)
                {
                    titlesWatched[title] = titlesWatched.GetValueOrDefault(title) + count;
                }

                foreach (var (title, count) in d.Titles)
                {
                    titles[title] = titles.GetValueOrDefault(title) + count;
                }
            }

            var summary = new StatsSummary(
                last30.Sum(d => d.Plays),
                last30.Sum(d => d.Watched),
                Math.Round(last30.Sum(d => d.WatchSeconds) / 3600.0, 1),
                viewers.Count,
                last30.Count == 0 ? 0 : last30.Max(d => d.PeakStreams),
                last30.Count == 0 ? 0 : last30.Max(d => d.PeakOnline));

            var topUsers = users
                .OrderByDescending(kv => kv.Value.Seconds).ThenByDescending(kv => kv.Value.Plays).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Take(5)
                .Select(kv => new StatsTopRow(kv.Key, kv.Value.Plays, kv.Value.Watched, (int)(kv.Value.Seconds / 60)))
                .ToList();
            var topTitles = titles.Keys.Union(titlesWatched.Keys)
                .Select(k => (Title: k, Plays: titles.GetValueOrDefault(k), Watched: titlesWatched.GetValueOrDefault(k)))
                .OrderByDescending(x => x.Watched).ThenByDescending(x => x.Plays).ThenBy(x => x.Title, StringComparer.Ordinal)
                .Take(5)
                .Select(x => new StatsTopRow(x.Title, x.Plays, x.Watched, 0))
                .ToList();

            return new StatsHistory(rows, summary, topUsers, topTitles, _data.AllTimePeakStreams, _data.AllTimePeakDate, _data.Since);
        }
    }

    /// <summary>Writes the file if something changed since the last write.</summary>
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
            // Not fatal: the numbers stay in memory and the next write tries again.
            lock (_lock)
            {
                _dirty = true;
            }
        }
    }

    private DayStats DayFor(DateTimeOffset now)
    {
        var key = Key(_toLocalDate(now));
        if (!_data.Days.TryGetValue(key, out var day))
        {
            day = new DayStats();
            _data.Days[key] = day;
        }

        return day;
    }

    private static UserDay? UserFor(DayStats day, string name)
    {
        var clean = Clean(name);
        if (clean.Length == 0)
        {
            return null;
        }

        if (!day.Users.TryGetValue(clean, out var user))
        {
            if (day.Users.Count >= MaxUsersPerDay)
            {
                return null;
            }

            user = new UserDay();
            day.Users[clean] = user;
        }

        return user;
    }

    private static string Clean(string? text)
    {
        var t = (text ?? string.Empty).Trim();
        return t.Length > MaxNameLength ? t[..MaxNameLength] : t;
    }

    private static string Key(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed class Data
    {
        public Dictionary<string, DayStats> Days { get; set; } = new(StringComparer.Ordinal);

        public int AllTimePeakStreams { get; set; }

        public string? AllTimePeakDate { get; set; }

        public string? Since { get; set; }
    }
}
