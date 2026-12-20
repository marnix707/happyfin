using System.Globalization;
using System.Threading.Channels;
using Jellyfin.Plugin.NepHub.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.NepHub.Services.StreamLimit;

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
    private readonly StreamLimitEnforcer _enforcer = new();

    // Capaciteit 1 + DropWrite: tien events vlak na elkaar leiden tot één extra controle.
    private readonly Channel<bool> _wake = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private readonly object _classifierLock = new();
    private string? _classifierKey;
    private LocalNetworkClassifier? _classifier;

    private (bool Enabled, bool DryRun, int Limit)? _lastLoggedSettings;

    /// <summary>Wordt via dependency injection door Jellyfin aangemaakt.</summary>
    public StreamLimitService(ISessionManager sessionManager, ILogger<StreamLimitService> logger)
        : this(sessionManager, logger, () => Plugin.Instance?.Configuration)
    {
    }

    /// <summary>
    /// Voor tests: de configuratiebron is vervangbaar. Bewust <c>internal</c>, zodat de
    /// dependency-injection van Jellyfin alleen de publieke constructor ziet.
    /// </summary>
    internal StreamLimitService(
        ISessionManager sessionManager,
        ILogger<StreamLimitService> logger,
        Func<PluginConfiguration?> getConfig)
    {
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
        _logger.LogInformation("Streamlimiet-service gestart (staat standaard uit; zie instellingenpagina).");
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
            _logger.LogInformation("Streamlimiet-service gestopt.");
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
                    _logger.LogError(ex, "Fout tijdens streamlimiet-controle; volgende ronde probeert opnieuw.");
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
                    "Playback gestart: gebruiker {User}, client {Client} ({Device}), IP {Ip} => {Kind}.",
                    session.UserName,
                    session.Client,
                    session.DeviceName,
                    label,
                    isExternal ? "EXTERN (telt mee)" : "lokaal (telt niet mee)");
            }

            _wake.Writer.TryWrite(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fout in PlaybackStart-handler van streamlimiet.");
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
            _logger.LogError(ex, "Fout in PlaybackStopped-handler van streamlimiet.");
        }
    }

    internal async Task EvaluateAsync(CancellationToken cancellationToken)
    {
        var config = _getConfig();
        if (config is null || !config.StreamLimitEnabled)
        {
            if (_lastLoggedSettings is { Enabled: true })
            {
                _logger.LogInformation("Streamlimiet is uitgeschakeld.");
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
                "Streamlimiet ingeschakeld: limiet {Limit} externe streams, modus {Mode}.",
                effectiveLimit,
                config.StreamLimitDryRun ? "PROEFDRAAIEN (er wordt niets gestopt)" : "ACTIEF (streams worden gestopt)");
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

            playing.Add(new ActiveStream(session.Id, Classify(session, classifier).IsExternal));
        }

        var result = _enforcer.Evaluate(playing, effectiveLimit, config.StreamLimitDryRun, DateTimeOffset.UtcNow);

        switch (result.Action)
        {
            case EnforcementAction.Stop when sessionsById.TryGetValue(result.SessionId!, out var target):
                await StopStreamAsync(target, result, config, cancellationToken).ConfigureAwait(false);
                break;

            case EnforcementAction.GiveUp when sessionsById.TryGetValue(result.SessionId!, out var stuck):
                _logger.LogWarning(
                    "Streamlimiet: deze stream reageert niet op stoppen en wordt na {Max} pogingen met rust gelaten: {Stream}.",
                    StreamLimitEnforcer.MaxStopAttempts,
                    Describe(stuck));
                break;
        }
    }

    private async Task StopStreamAsync(
        SessionInfo session,
        EnforcementResult result,
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var description = Describe(session);

        if (config.StreamLimitDryRun)
        {
            _logger.LogWarning(
                "PROEFDRAAIEN: deze stream zou nu gestopt worden ({Count} externe streams, limiet {Limit}): {Stream}. Er is niets gestopt.",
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
                "Streamlimiet: stream kan niet gestopt worden (client ondersteunt geen remote control), poging {Attempt}/{Max}: {Stream}.",
                result.Attempt,
                StreamLimitEnforcer.MaxStopAttempts,
                description);
            return;
        }

        _logger.LogWarning(
            "Streamlimiet: {Count} externe streams > limiet {Limit}. Nieuwste externe stream wordt gestopt (poging {Attempt}/{Max}): {Stream}.",
            result.CountedExternalStreams,
            result.Limit,
            result.Attempt,
            StreamLimitEnforcer.MaxStopAttempts,
            description);

        if (config.StreamLimitNotifyViewer)
        {
            try
            {
                var text = string.IsNullOrWhiteSpace(config.StreamLimitMessageText)
                    ? new PluginConfiguration().StreamLimitMessageText
                    : config.StreamLimitMessageText;
                var header = string.IsNullOrWhiteSpace(config.StreamLimitMessageHeader)
                    ? new PluginConfiguration().StreamLimitMessageHeader
                    : config.StreamLimitMessageHeader;

                await _sessionManager.SendMessageCommand(
                    session.Id,
                    session.Id,
                    new MessageCommand
                    {
                        Header = header,
                        Text = text.Replace("{limit}", result.Limit.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
                        TimeoutMs = MessageTimeoutMs
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Een mislukte melding mag het stoppen niet tegenhouden.
                _logger.LogWarning(ex, "Streamlimiet: melding aan kijker mislukt (de stream wordt wel gestopt).");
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
            _logger.LogWarning(ex, "Streamlimiet: stop-commando mislukt voor {Stream}.", description);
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
            return (false, $"onbekend ('{session.RemoteEndPoint}', behandeld als lokaal)");
        }

        return (!classifier.IsLocal(address), address.ToString());
    }

    private static string Describe(SessionInfo session) =>
        $"gebruiker {session.UserName}, client {session.Client} ({session.DeviceName}), IP {session.RemoteEndPoint}";

    private LocalNetworkClassifier GetClassifier(PluginConfiguration config)
    {
        var key = config.StreamLimitExtraLocalNetworks ?? string.Empty;

        lock (_classifierLock)
        {
            if (_classifier is null || !string.Equals(_classifierKey, key, StringComparison.Ordinal))
            {
                _classifier = new LocalNetworkClassifier(key);
                _classifierKey = key;

                foreach (var entry in _classifier.InvalidEntries)
                {
                    _logger.LogWarning(
                        "Streamlimiet: ongeldig of te breed netwerk in 'Extra lokale netwerken' genegeerd: '{Entry}'.",
                        entry);
                }
            }

            return _classifier;
        }
    }
}
