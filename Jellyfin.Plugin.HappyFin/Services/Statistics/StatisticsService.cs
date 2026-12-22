using System.Text.Json.Serialization;
using Jellyfin.Plugin.HappyFin.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Statistics;

/// <summary>JSON answer of the statistics endpoint (names fixed lowercase on purpose; checked against the settings page by a test).</summary>
public sealed record StatisticsDto(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("users")] int Users,
    [property: JsonPropertyName("online")] int Online,
    [property: JsonPropertyName("watching")] int Watching,
    [property: JsonPropertyName("days")] IReadOnlyList<StatsDayRow> Days,
    [property: JsonPropertyName("last30")] StatsSummary Last30,
    [property: JsonPropertyName("topUsers")] IReadOnlyList<StatsTopRow> TopUsers,
    [property: JsonPropertyName("topTitles")] IReadOnlyList<StatsTopRow> TopTitles,
    [property: JsonPropertyName("allTimePeakStreams")] int AllTimePeakStreams,
    [property: JsonPropertyName("allTimePeakDate")] string? AllTimePeakDate,
    [property: JsonPropertyName("since")] string? Since,
    [property: JsonPropertyName("watchedSeconds")] int WatchedSeconds,
    [property: JsonPropertyName("watchedPercent")] int WatchedPercent);

/// <summary>
/// Feature 4: user count and statistics. Counts in the background (every <see cref="Interval"/>) and at every playback
/// start: how many people are online and watching, how long people actively watch, what is played, and the busiest moments.
/// Read-only towards Jellyfin: it never changes sessions or users. The numbers are saved in a small file in the plugin
/// configuration folder (see <see cref="StatisticsStore"/>) and shown on the settings page (admins only).
/// </summary>
public sealed class StatisticsService : BackgroundService
{
    /// <summary>How often the server is measured.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>Someone counts as online when they did something in the last minutes, or are playing.</summary>
    public static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(10);

    /// <summary>The same person watching the same item again within this time is one "watched" (YouTube also ignores quick repeat views).</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(30);

    private const int MaxSecondsPerTick = 90;   // after a stall or a clock jump we never credit more than this

    private readonly ISessionManager _sessionManager;
    private readonly ILogger<StatisticsService> _logger;
    private readonly StatisticsStore _store;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<int> _userCount;
    private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<string, ActivePlay> _active = new(StringComparer.Ordinal);
    private readonly Dictionary<(Guid User, Guid Item), DateTimeOffset> _recentWatched = new();

    // Guards the two dictionaries above: the timer and Jellyfin's event threads both use them.
    private readonly object _gate = new();
    private DateTimeOffset _lastPrune = DateTimeOffset.MinValue;

    /// <summary>Created by dependency injection.</summary>
    public StatisticsService(
        ISessionManager sessionManager,
        ILogger<StatisticsService> logger,
        IApplicationPaths paths,
        IUserManager userManager)
        : this(
            sessionManager,
            logger,
            new StatisticsStore(Path.Combine(paths.PluginConfigurationsPath, "HappyFin.statistics.json")),
            () => Plugin.Instance?.Configuration,
            () => userManager.GetUsersIds().Count(),
            () => DateTimeOffset.UtcNow)
    {
    }

    internal StatisticsService(
        ISessionManager sessionManager,
        ILogger<StatisticsService> logger,
        StatisticsStore store,
        Func<PluginConfiguration?> getConfig,
        Func<int> userCount,
        Func<DateTimeOffset> now)
    {
        _sessionManager = sessionManager;
        _logger = logger;
        _store = store;
        _getConfig = getConfig;
        _userCount = userCount;
        _now = now;
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Subscribed here, not in ExecuteAsync: since .NET 10 ExecuteAsync is not guaranteed to run synchronously inside StartAsync.
        _sessionManager.PlaybackStart += OnPlaybackStart;
        _sessionManager.PlaybackProgress += OnPlaybackProgress;
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        _logger.LogInformation("Statistics service started.");
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Unsubscribe();
        try
        {
            await base.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _store.SaveIfDirty();
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        Unsubscribe();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    Tick();
                    _store.SaveIfDirty();
                }
                catch (Exception ex)
                {
                    // One bad round must not stop the counting.
                    _logger.LogError(ex, "Error while measuring statistics; the next round tries again.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    /// <summary>One measurement: credits watch time, notes who is online and keeps the peaks.</summary>
    internal void Tick()
    {
        lock (_gate)
        {
            if (!Enabled())
            {
                _active.Clear();   // nothing watched while switched off may be credited later
                return;
            }

            var now = _now();
            var config = _getConfig();
            var streams = 0;
            var online = new HashSet<Guid>();
            var stillPlaying = new HashSet<string>(StringComparer.Ordinal);
            foreach (var session in _sessionManager.Sessions.ToList())
            {
                if (session.UserId == Guid.Empty)
                {
                    continue;
                }

                if (session.NowPlayingItem is not null)
                {
                    streams++;
                    online.Add(session.UserId);
                    stillPlaying.Add(session.Id);
                    var paused = session.PlayState.IsPaused;
                    Advance(ActiveFor(session, now), now, paused, !paused, config);
                }
                else if (now.UtcDateTime - session.LastActivityDate <= OnlineWindow)
                {
                    online.Add(session.UserId);
                }
            }

            foreach (var gone in _active.Keys.Where(k => !stillPlaying.Contains(k)).ToList())
            {
                _active.Remove(gone);
            }

            foreach (var old in _recentWatched.Where(kv => now - kv.Value > RepeatWindow).Select(kv => kv.Key).ToList())
            {
                _recentWatched.Remove(old);
            }

            _store.RecordSample(now, streams, online.Count);

            if (now - _lastPrune > TimeSpan.FromHours(1))
            {
                _store.Prune(now);
                _lastPrune = now;
            }
        }
    }

    /// <summary>
    /// Moves a play forward to <paramref name="now"/>. <paramref name="counts"/>: was it playing during the time since the
    /// last look? The timer judges that by the current state; a progress or stop event by the state before it, because
    /// it arrives at the very moment that state ends.
    /// </summary>
    private void Advance(ActivePlay play, DateTimeOffset now, bool paused, bool counts, PluginConfiguration? config)
    {
        var elapsed = (now - play.Last).TotalSeconds;
        var credit = (int)Math.Clamp(elapsed, 0, MaxSecondsPerTick);
        play.Paused = paused;
        if (credit == 0)
        {
            return;   // keep the start of the interval: progress events can come less than a second apart
        }

        // Only whole seconds are used up; the rest stays for the next time, or frequent events would lose time.
        play.Last = elapsed > MaxSecondsPerTick ? now : play.Last.AddSeconds(credit);
        if (counts)
        {
            _store.AddWatchTime(now, play.UserId, play.UserName, credit);
            play.Seconds += credit;
            CheckWatched(play, now, config);
        }
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            var session = e.Session;
            if (session is null || session.UserId == Guid.Empty || !Enabled())
            {
                return;
            }

            var item = session.NowPlayingItem;
            var title = !string.IsNullOrWhiteSpace(item?.SeriesName) ? item!.SeriesName : (item?.Name ?? e.Item?.Name ?? string.Empty);
            var now = _now();
            lock (_gate)
            {
                _active[session.Id] = new ActivePlay(session.UserId, session.UserName ?? string.Empty, item?.Id ?? e.Item?.Id ?? Guid.Empty, title!, item?.RunTimeTicks ?? e.Item?.RunTimeTicks, now);
                _store.RecordPlay(now, session.UserId, session.UserName ?? string.Empty, title!);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in statistics PlaybackStart handler.");
        }
    }

    // Progress arrives every few seconds and right away on pause / resume.
    private void OnPlaybackProgress(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            if (e.Session is not { } session || !Enabled())
            {
                return;
            }

            lock (_gate)
            {
                if (_active.TryGetValue(session.Id, out var play))
                {
                    Advance(play, _now(), e.IsPaused, !play.Paused, _getConfig());
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in statistics PlaybackProgress handler.");
        }
    }

    // Without this the last seconds before stopping would be lost, so a short view could miss the "watched" threshold.
    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            if (e.Session is not { } session || !Enabled())
            {
                return;
            }

            lock (_gate)
            {
                if (_active.Remove(session.Id, out var play))
                {
                    Advance(play, _now(), play.Paused, !play.Paused, _getConfig());
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in statistics PlaybackStopped handler.");
        }
    }

    private void Unsubscribe()
    {
        _sessionManager.PlaybackStart -= OnPlaybackStart;
        _sessionManager.PlaybackProgress -= OnPlaybackProgress;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
    }

    /// <summary>The play of this session; started by the start event, or (plugin started mid-play / next episode) noticed by the tick.</summary>
    private ActivePlay ActiveFor(SessionInfo session, DateTimeOffset now)
    {
        var item = session.NowPlayingItem;
        var itemId = item?.Id ?? Guid.Empty;
        if (_active.TryGetValue(session.Id, out var existing) && existing.UserId == session.UserId && (itemId == Guid.Empty || existing.ItemId == itemId))
        {
            return existing;
        }

        var title = !string.IsNullOrWhiteSpace(item?.SeriesName) ? item!.SeriesName : (item?.Name ?? string.Empty);
        var play = new ActivePlay(session.UserId, session.UserName ?? string.Empty, itemId, title!, item?.RunTimeTicks, now)
        {
            Paused = session.PlayState.IsPaused
        };
        _active[session.Id] = play;
        return play;
    }

    /// <summary>
    /// The YouTube idea: a start is a play; it only counts as "watched" after real viewing. Here: after
    /// <c>StatisticsWatchedSeconds</c> seconds of active watching, or (if set) <c>StatisticsWatchedPercent</c> of the runtime,
    /// whichever comes first. Counted once per play, and once per person and item per <see cref="RepeatWindow"/>.
    /// </summary>
    private void CheckWatched(ActivePlay play, DateTimeOffset now, PluginConfiguration? config)
    {
        if (play.Counted)
        {
            return;
        }

        var seconds = WatchedSeconds(config);
        var percent = WatchedPercent(config);
        var runtime = play.RunTimeTicks is > 0 ? play.RunTimeTicks.Value / (double)TimeSpan.TicksPerSecond : 0;
        var neededSeconds = runtime > 0 ? Math.Min(seconds, runtime * 0.9) : seconds;   // short clips: 90% of their length
        var reached = play.Seconds >= neededSeconds || (percent > 0 && runtime > 0 && play.Seconds >= runtime * percent / 100.0);
        if (!reached)
        {
            return;
        }

        play.Counted = true;
        var key = (play.UserId, play.ItemId);
        if (play.ItemId != Guid.Empty && _recentWatched.TryGetValue(key, out var last) && now - last <= RepeatWindow)
        {
            _recentWatched[key] = now;
            return;   // the same person watching the same thing again: still one
        }

        _recentWatched[key] = now;
        _store.RecordWatched(now, play.UserId, play.UserName, play.Title);
    }

    private static int WatchedSeconds(PluginConfiguration? config) => Math.Clamp(config?.StatisticsWatchedSeconds ?? 30, 1, 36000);

    private static int WatchedPercent(PluginConfiguration? config) => Math.Clamp(config?.StatisticsWatchedPercent ?? 0, 0, 100);

    /// <summary>The numbers for the settings page.</summary>
    public StatisticsDto GetSnapshot(int days = 14)
    {
        var now = _now();
        var history = _store.GetHistory(now, Math.Clamp(days, 7, StatisticsStore.RetentionDays));
        var streams = 0;
        var online = new HashSet<Guid>();
        foreach (var session in _sessionManager.Sessions.ToList())
        {
            if (session.UserId == Guid.Empty)
            {
                continue;
            }

            if (session.NowPlayingItem is not null)
            {
                streams++;
                online.Add(session.UserId);
            }
            else if (now.UtcDateTime - session.LastActivityDate <= OnlineWindow)
            {
                online.Add(session.UserId);
            }
        }

        return new StatisticsDto(
            Enabled(),
            _userCount(),
            online.Count,
            streams,
            history.Days,
            history.Last30,
            history.TopUsers,
            history.TopTitles,
            history.AllTimePeakStreams,
            history.AllTimePeakDate,
            history.Since,
            WatchedSeconds(_getConfig()),
            WatchedPercent(_getConfig()));
    }

    /// <summary>Deletes all history.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _recentWatched.Clear();
            _store.Reset();
        }

        _logger.LogInformation("Statistics history deleted.");
    }

    private bool Enabled() => _getConfig() is { StatisticsEnabled: true };

    private sealed class ActivePlay(Guid userId, string userName, Guid itemId, string title, long? runTimeTicks, DateTimeOffset started)
    {
        public Guid UserId { get; } = userId;

        public string UserName { get; } = userName;

        public Guid ItemId { get; } = itemId;

        public string Title { get; } = title;

        public long? RunTimeTicks { get; } = runTimeTicks;

        public DateTimeOffset Last { get; set; } = started;

        public double Seconds { get; set; }

        public bool Counted { get; set; }

        public bool Paused { get; set; }
    }
}
