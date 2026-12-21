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
    [property: JsonPropertyName("since")] string? Since);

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

    private const int MaxSecondsPerTick = 90;   // after a stall or a clock jump we never credit more than this

    private readonly ISessionManager _sessionManager;
    private readonly ILogger<StatisticsService> _logger;
    private readonly StatisticsStore _store;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<int> _userCount;
    private readonly Func<DateTimeOffset> _now;
    private DateTimeOffset? _lastTick;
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
        _logger.LogInformation("Statistics service started.");
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStart -= OnPlaybackStart;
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
        _sessionManager.PlaybackStart -= OnPlaybackStart;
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
        if (!Enabled())
        {
            _lastTick = null;
            return;
        }

        var now = _now();
        var elapsed = _lastTick is { } last ? (int)Math.Clamp((now - last).TotalSeconds, 0, MaxSecondsPerTick) : 0;
        _lastTick = now;

        var streams = 0;
        var online = new HashSet<Guid>();
        foreach (var session in _sessionManager.Sessions.ToList())
        {
            if (session.UserId == Guid.Empty)
            {
                continue;
            }

            var playing = session.NowPlayingItem is not null;
            if (playing)
            {
                streams++;
                online.Add(session.UserId);
                if (!session.PlayState.IsPaused)
                {
                    _store.AddWatchTime(now, session.UserId, session.UserName ?? string.Empty, elapsed);
                }
            }
            else if (now.UtcDateTime - session.LastActivityDate <= OnlineWindow)
            {
                online.Add(session.UserId);
            }
        }

        _store.RecordSample(now, streams, online.Count);

        if (now - _lastPrune > TimeSpan.FromHours(1))
        {
            _store.Prune(now);
            _lastPrune = now;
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
            _store.RecordPlay(now, session.UserId, session.UserName ?? string.Empty, title!);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in statistics PlaybackStart handler.");
        }
    }

    /// <summary>The numbers for the settings page.</summary>
    public StatisticsDto GetSnapshot()
    {
        var now = _now();
        var history = _store.GetHistory(now);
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
            history.Since);
    }

    /// <summary>Deletes all history.</summary>
    public void Reset()
    {
        _store.Reset();
        _logger.LogInformation("Statistics history deleted.");
    }

    private bool Enabled() => _getConfig() is { StatisticsEnabled: true };
}
