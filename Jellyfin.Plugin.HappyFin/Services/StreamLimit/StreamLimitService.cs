using System.Globalization;
using System.Threading.Channels;
using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Localization;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.StreamLimit;

/// <summary>
/// Feature 1: serverbreed maximum aantal gelijktijdige EXTERNE streams.
///
/// Werking: bij elke playback-start (event) en daarnaast elke <see cref="SweepInterval"/>
/// (vangnet voor gemiste events of een verlaagde limiet) kijkt de service naar alle sessies
/// die iets afspelen. Lokale sessies worden genegeerd; zijn er meer externe streams dan de
/// limiet, dan krijgt de NIEUWSTE externe stream een melding en een stop-commando.
///
/// De beslislogica zit in <see cref="StreamLimitEnforcer"/> (los testbaar); deze klasse is
/// alleen de lijm naar Jellyfin.
/// </summary>
public sealed class StreamLimitService : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(5);
    private const int MessageTimeoutMs = 15_000;

    private readonly ISessionManager _sessionManager;
    private readonly ILogger<StreamLimitService> _logger;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<string?> _getCulture;
    private readonly StreamLimitEnforcer _enforcer = new();
    private readonly StreamLimitNoticeStore _notices;

    // Capaciteit 1 + DropWrite: tien events vlak na elkaar leiden tot één extra controle.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private readonly object _classifierLock = new();
    private string? _classifierKey;
    private LocalNetworkClassifier? _classifier;

    private (bool Enabled, bool DryRun, int Limit)? _lastLoggedSettings;

    /// <summary>Wordt via dependency injection door Jellyfin aangemaakt.</summary>
    public StreamLimitService(
        ISessionManager sessionManager,
        ILogger<StreamLimitService> logger,
        IServerConfigurationManager serverConfiguration,
        StreamLimitNoticeStore notices)
        : this(
            sessionManager,
            logger,
            () => Plugin.Instance?.Configuration,
            () => serverConfiguration.Configuration.UICulture,
            notices)
    {
    }

    /// <summary>
    /// Voor tests: de configuratiebron is vervangbaar. Bewust <c>internal</c>, zodat de
    /// dependency-injection van Jellyfin alleen de publieke constructor ziet.
    /// </summary>
    internal StreamLimitService(
        ISessionManager sessionManager,
        ILogger<StreamLimitService> logger,
        Func<PluginConfiguration?> getConfig,
        Func<string?>? getCulture = null,
        StreamLimitNoticeStore? notices = null)
    {
        _notices = notices ?? new StreamLimitNoticeStore();
        _getCulture = getCulture ?? (() => null);
        _sessionManager = sessionManager;
        _logger = logger;
        _getConfig = getConfig;
    }

    /// <summary>
    /// Koppelt de events VÓÓR de achtergrondlus start. Dit staat bewust niet in
    /// <see cref="ExecuteAsync"/>: sinds .NET 10 draait ExecuteAsync niet meer gegarandeerd
    /// synchroon binnen StartAsync, waardoor een playback-event vlak na het opstarten
    /// gemist kon worden (gevonden door de tests).
    /// </summary>
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStart += OnPlaybackStart;
        _sessionManager.PlaybackStopped += OnPlaybackStopped;
        _logger.LogInformation("Stream limit service started (disabled by default; see the settings page).");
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
            _logger.LogInformation("Stream limit service stopped.");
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
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await WaitForSignalOrIntervalAsync(stoppingToken).ConfigureAwait(false);

                try
                {
                    await EvaluateAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Een fout in één ronde mag de service niet laten stoppen.
                    _logger.LogError(ex, "Error during stream limit check; the next round tries again.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normaal afsluiten.
        }
    }

    private void Unsubscribe()
    {
        // "-=" is veilig om dubbel aan te roepen.
        _sessionManager.PlaybackStart -= OnPlaybackStart;
        _sessionManager.PlaybackStopped -= OnPlaybackStopped;
    }

    private async Task WaitForSignalOrIntervalAsync(CancellationToken stoppingToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        cts.CancelAfter(SweepInterval);

        try
        {
            await _wake.Reader.ReadAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // Interval verstreken zonder event: gewoon een periodieke controle.
        }
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        try
        {
            var session = e.Session;
            if (session is null)
            {
                return;
            }

            _enforcer.NotePlaybackStarted(session.Id, DateTimeOffset.UtcNow);

            var config = _getConfig();
            if (config is { StreamLimitEnabled: true })
            {
                // Eén logregel per afspeelstart: laat je in de proefdraai-fase controleren dat
                // het IP dat Jellyfin ziet ook echt het IP van de kijker is.
                var (isExternal, label) = Classify(session, GetClassifier(config));
                _logger.LogInformation(
                    "Playback started: user {User}, client {Client} ({Device}), IP {Ip} => {Kind}.",
                    session.UserName,
                    session.Client,
                    session.DeviceName,
                    label,
                    isExternal ? "EXTERNAL (counts)" : "local (does not count)");
            }

            _wake.Writer.TryWrite(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in stream limit PlaybackStart handler.");
        }
    }

    private void OnPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        try
        {
            if (e.Session is { } session)
            {
                _enforcer.NotePlaybackStopped(session.Id);
            }

            _wake.Writer.TryWrite(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in stream limit PlaybackStopped handler.");
        }
    }

    internal async Task EvaluateAsync(CancellationToken cancellationToken)
    {
        var config = _getConfig();
        if (config is null || !config.StreamLimitEnabled)
        {
            if (_lastLoggedSettings is { Enabled: true })
            {
                _logger.LogInformation("Stream limit disabled.");
                _enforcer.Reset();
            }

            _lastLoggedSettings = (false, config?.StreamLimitDryRun ?? true, config?.StreamLimitMaxExternalStreams ?? 0);
            return;
        }

        var effectiveLimit = Math.Max(1, config.StreamLimitMaxExternalStreams);
        var settings = (true, config.StreamLimitDryRun, effectiveLimit);
        if (_lastLoggedSettings != settings)
        {
            _logger.LogInformation(
                "Stream limit enabled: limit {Limit} external streams, mode {Mode}.",
                effectiveLimit,
                config.StreamLimitDryRun ? "DRY RUN (nothing is stopped)" : "ACTIVE (streams are stopped)");
            _lastLoggedSettings = settings;
        }

        var classifier = GetClassifier(config);
        var sessionsById = new Dictionary<string, SessionInfo>(StringComparer.Ordinal);
        var playing = new List<ActiveStream>();

        foreach (var session in _sessionManager.Sessions)
        {
            if (session.NowPlayingItem is null || !sessionsById.TryAdd(session.Id, session))
            {
                continue;
            }

            playing.Add(new ActiveStream(session.Id, Classify(session, classifier).IsExternal, session.SupportsRemoteControl));
        }

        var result = _enforcer.Evaluate(playing, effectiveLimit, config.StreamLimitDryRun, DateTimeOffset.UtcNow);

        switch (result.Action)
        {
            case EnforcementAction.Stop when sessionsById.TryGetValue(result.SessionId!, out var target):
                var watchers = sessionsById.Values
                    .Where(s => s.Id != target.Id && Classify(s, classifier).IsExternal)
                    .Select(ToWatcher)
                    .ToList();
                await StopStreamAsync(target, result, config, watchers, cancellationToken).ConfigureAwait(false);
                break;

            case EnforcementAction.NotControllable when sessionsById.TryGetValue(result.SessionId!, out var loose):
                _logger.LogWarning(
                    "Stream limit: {Count} external streams > limit {Limit}, but this stream cannot be controlled right now (no websocket / remote control yet). It is stopped as soon as it can be: {Stream}.",
                    result.CountedExternalStreams,
                    result.Limit,
                    Describe(loose));
                break;

            case EnforcementAction.GiveUp when sessionsById.TryGetValue(result.SessionId!, out var stuck):
                _logger.LogWarning(
                    "Stream limit: this stream does not respond to stop and is left alone after {Max} attempts (tried again in {Minutes} minutes if it still plays): {Stream}.",
                    StreamLimitEnforcer.MaxStopAttempts,
                    (int)StreamLimitEnforcer.GiveUpTtl.TotalMinutes,
                    Describe(stuck));
                break;
        }
    }

    private async Task StopStreamAsync(
        SessionInfo session,
        EnforcementResult result,
        PluginConfiguration config,
        IReadOnlyList<WatcherInfo> watchers,
        CancellationToken cancellationToken)
    {
        var description = Describe(session);

        if (config.StreamLimitDryRun)
        {
            _logger.LogWarning(
                "DRY RUN: this stream would be stopped now ({Count} external streams, limit {Limit}): {Stream}. Nothing was stopped.",
                result.CountedExternalStreams,
                result.Limit,
                description);
            return;
        }

        // Zonder controller (bv. geen websocket) slikt Jellyfin het commando stilzwijgend in.
        // Dat melden we, zodat het niet lijkt alsof het gelukt is.
        if (!session.SupportsRemoteControl)
        {
            _logger.LogWarning(
                "Stream limit: stream cannot be stopped (client does not support remote control), attempt {Attempt}/{Max}: {Stream}.",
                result.Attempt,
                StreamLimitEnforcer.MaxStopAttempts,
                description);
            return;
        }

        _logger.LogWarning(
            "Stream limit: {Count} external streams > limit {Limit}. Stopping the newest external stream (attempt {Attempt}/{Max}): {Stream}.",
            result.CountedExternalStreams,
            result.Limit,
            result.Attempt,
            StreamLimitEnforcer.MaxStopAttempts,
            description);

        if (config.StreamLimitNotifyViewer)
        {
            try
            {
                var notice = new StreamLimitNotice(result.Limit, watchers, DateTimeOffset.UtcNow);
                var key = StreamLimitNoticeStore.Key(session.UserId, session.DeviceId);

                if (_notices.IsPolling(key, notice.Created))
                {
                    // This device runs our web script: it shows the styled screen (same look as the welcome message).
                    _notices.Post(key, notice);
                }
                else
                {
                    // Any other client: a plain pop-up message in the server's UI language (a custom text is sent as typed).
                    var (header, text) = StreamLimitNoticeBuilder.ForPlain(notice, config, _getCulture());
                    await _sessionManager.SendMessageCommand(
                        session.Id,
                        session.Id,
                        new MessageCommand { Header = header, Text = text, TimeoutMs = MessageTimeoutMs },
                        cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Een mislukte melding mag het stoppen niet tegenhouden.
                _logger.LogWarning(ex, "Stream limit: notifying the viewer failed (the stream is still stopped).");
            }
        }

        try
        {
            // Zelfde patroon als Jellyfin zelf gebruikt om inactieve streams te stoppen:
            // de sessie "bestuurt zichzelf". Dat is altijd toegestaan (zelfde gebruiker).
            await _sessionManager.SendPlaystateCommand(
                session.Id,
                session.Id,
                new PlaystateRequest { Command = PlaystateCommand.Stop },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Stream limit: stop command failed for {Stream}.", description);
        }
    }

    /// <summary>
    /// Bepaalt extern/lokaal. Bij twijfel (geen of onleesbaar IP) behandelen we de sessie als
    /// LOKAAL, dus niet meetellen en niet stoppen: liever een stream te veel dan een onterecht
    /// gestopte kijker.
    /// </summary>
    private static (bool IsExternal, string Label) Classify(SessionInfo session, LocalNetworkClassifier classifier)
    {
        if (!LocalNetworkClassifier.TryParseAddress(session.RemoteEndPoint, out var address))
        {
            return (false, $"unknown ('{session.RemoteEndPoint}', treated as local)");
        }

        return (!classifier.IsLocal(address), address.ToString());
    }

    private static WatcherInfo ToWatcher(SessionInfo session)
    {
        var item = session.NowPlayingItem;
        var title = item is null
            ? string.Empty
            : (string.IsNullOrWhiteSpace(item.SeriesName) ? item.Name : item.SeriesName + " \u2013 " + item.Name) ?? string.Empty;
        return new WatcherInfo(session.UserName ?? string.Empty, title, session.DeviceName ?? string.Empty);
    }

    /// <summary>Is this address outside the home network (same rules as the stream limit)? Unknown counts as at home.</summary>
    public bool IsExternal(string? remoteEndPoint)
    {
        var config = _getConfig();
        return config is not null
            && LocalNetworkClassifier.TryParseAddress(remoteEndPoint, out var address)
            && !GetClassifier(config).IsLocal(address);
    }

    /// <summary>Everything that plays right now, as the plugin sees it (for the live overview on the settings page).</summary>
    public WatchingSnapshot GetSnapshot()
    {
        var config = _getConfig();
        if (config is null)
        {
            return new WatchingSnapshot(false, 0, 0, []);
        }

        var classifier = GetClassifier(config);
        var rows = new List<WatchingRow>();
        foreach (var session in _sessionManager.Sessions)
        {
            if (session.NowPlayingItem is null)
            {
                continue;
            }

            var (isExternal, ip) = Classify(session, classifier);
            rows.Add(new WatchingRow(
                session.UserName ?? string.Empty,
                ToWatcher(session).Title,
                session.Client ?? string.Empty,
                session.DeviceName ?? string.Empty,
                ip,
                isExternal,
                session.SupportsRemoteControl));
        }

        return new WatchingSnapshot(
            config.StreamLimitEnabled,
            Math.Max(1, config.StreamLimitMaxExternalStreams),
            rows.Count(r => r.External),
            rows);
    }

    private static string Describe(SessionInfo session) =>
        $"user {session.UserName}, client {session.Client} ({session.DeviceName}), IP {session.RemoteEndPoint}";

    private LocalNetworkClassifier GetClassifier(PluginConfiguration config)
    {
        var proxies = config.StreamLimitProxyNetworks ?? string.Empty;
        var key = (config.StreamLimitExtraLocalNetworks ?? string.Empty) + "\n#proxy#\n" + proxies;

        lock (_classifierLock)
        {
            if (_classifier is null || !string.Equals(_classifierKey, key, StringComparison.Ordinal))
            {
                _classifier = new LocalNetworkClassifier(config.StreamLimitExtraLocalNetworks, proxies);
                _classifierKey = key;

                foreach (var entry in _classifier.InvalidEntries)
                {
                    _logger.LogWarning(
                        "Stream limit: invalid or too broad network in 'Extra local networks' / 'Reverse proxy addresses' ignored: '{Entry}'.",
                        entry);
                }
            }

            return _classifier;
        }
    }
}
