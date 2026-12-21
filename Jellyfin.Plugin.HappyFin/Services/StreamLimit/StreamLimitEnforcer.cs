namespace Jellyfin.Plugin.HappyFin.Services.StreamLimit;

/// <summary>Eén lopende stream (sessie die iets afspeelt), zoals de enforcer hem ziet.</summary>
/// <param name="SessionId">Jellyfin-sessie-id.</param>
/// <param name="IsExternal">True als de client van buiten het lokale netwerk komt.</param>
/// <param name="CanStop">False als Jellyfin de sessie nu niet kan besturen (geen websocket/controller, bv. vlak na een
/// paginaverversing). Een stop-commando wordt dan stilzwijgend ingeslikt, dus we proberen het pas als dit true is.</param>
public sealed record ActiveStream(string SessionId, bool IsExternal, bool CanStop = true);

/// <summary>Wat de service na een controle moet doen.</summary>
public enum EnforcementAction
{
    /// <summary>Niets doen: binnen de limiet, of de overschrijding is al afgehandeld.</summary>
    None,

    /// <summary>Stuur <see cref="EnforcementResult.SessionId"/> een melding + stop-commando.</summary>
    Stop,

    /// <summary>Deze stream reageert niet op stoppen; opgeven (eenmalig loggen, na <see cref="StreamLimitEnforcer.GiveUpTtl"/> volgt een nieuwe ronde).</summary>
    GiveUp,

    /// <summary>
    /// Deze stream moet gestopt worden, maar de sessie is nu niet bestuurbaar. Er wordt NIETS verbruikt
    /// (geen poging, geen wachttijd): zodra de sessie bestuurbaar is volgt alsnog de stop. Eenmalig loggen.
    /// </summary>
    NotControllable
}

/// <summary>Uitkomst van één controle.</summary>
/// <param name="Action">De actie.</param>
/// <param name="SessionId">De betreffende sessie (bij Stop/GiveUp).</param>
/// <param name="CountedExternalStreams">Aantal externe streams dat meetelt (zonder streams waarvan het stop-commando al onderweg is).</param>
/// <param name="Limit">De werkelijk gebruikte limiet (na ondergrens van 1).</param>
/// <param name="Attempt">Hoeveelste stop-poging dit is voor deze stream (bij Stop).</param>
public sealed record EnforcementResult(
    EnforcementAction Action,
    string? SessionId,
    int CountedExternalStreams,
    int Limit,
    int Attempt);

/// <summary>
/// De beslislogica van de streamlimiet, bewust los van Jellyfin-types zodat hij met
/// unit-tests te bewijzen is. Dit is het veiligheidskritische deel; de "remmen" zitten hier:
///
/// <list type="number">
/// <item>Alleen EXTERNE streams tellen mee en kunnen gestopt worden. Lokaal is onaantastbaar.</item>
/// <item>Per controle wordt maximaal ÉÉN stream gestopt. Zo kan een fout of een plotseling
/// verlaagde limiet nooit in één klap alle streams slopen.</item>
/// <item>Na een stop-commando telt die stream tijdelijk niet meer mee
/// (<see cref="PendingStopTtl"/>). Anders ziet de volgende controle (5 s later, de client
/// heeft dan vaak nog niet gerapporteerd dat hij stopte) nóg een overschrijding en stopt hij
/// onterecht een tweede, oudere stream.</item>
/// <item>Reageert een stream niet, dan max. <see cref="MaxStopAttempts"/> pogingen en daarna
/// opgeven, in plaats van de kijker eindeloos te blijven berichten.</item>
/// <item>Limiet wordt minstens 1: een typefout (0 of negatief) blokkeert niet álle externe streams.</item>
/// </list>
///
/// "Nieuwste" = de stream die het laatst is gestart; bij gelijke tijd beslist het sessie-id,
/// zodat de keuze deterministisch is.
/// </summary>
public sealed class StreamLimitEnforcer
{
    /// <summary>Maximaal aantal stop-pogingen per stream voordat we opgeven.</summary>
    public const int MaxStopAttempts = 3;

    /// <summary>
    /// Zo lang telt een stream na een stop-commando niet mee. Daarna, als hij nog speelt,
    /// is het stop-commando blijkbaar genegeerd en volgt een nieuwe poging.
    /// </summary>
    public static readonly TimeSpan PendingStopTtl = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Na "opgegeven" proberen we een stream die nog steeds speelt na zoveel tijd opnieuw (nieuwe
    /// reeks pogingen). Zonder dit kon iemand na drie genegeerde pogingen onbeperkt blijven kijken.
    /// </summary>
    public static readonly TimeSpan GiveUpTtl = TimeSpan.FromMinutes(5);

    private readonly object _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _startedAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _pendingUntil = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _attempts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _gaveUp = new(StringComparer.Ordinal);
    private readonly HashSet<string> _notControllableReported = new(StringComparer.Ordinal);
    private readonly HashSet<string> _dryRunReported = new(StringComparer.Ordinal);

    /// <summary>
    /// Een afspeelactie is (opnieuw) gestart in deze sessie. Wist alle eerdere toestand van
    /// de sessie, zodat een kijker die opnieuw op play drukt een schone lei heeft.
    /// </summary>
    public void NotePlaybackStarted(string sessionId, DateTimeOffset now)
    {
        lock (_lock)
        {
            ForgetUnlocked(sessionId);
            _startedAt[sessionId] = now;
        }
    }

    /// <summary>De afspeelactie in deze sessie is gestopt (door de kijker of door ons).</summary>
    public void NotePlaybackStopped(string sessionId)
    {
        lock (_lock)
        {
            ForgetUnlocked(sessionId);
        }
    }

    /// <summary>Vergeet alles (bv. als de feature wordt uitgezet).</summary>
    public void Reset()
    {
        lock (_lock)
        {
            _startedAt.Clear();
            _pendingUntil.Clear();
            _attempts.Clear();
            _gaveUp.Clear();
            _notControllableReported.Clear();
            _dryRunReported.Clear();
        }
    }

    /// <summary>
    /// Beoordeelt de huidige situatie.
    /// </summary>
    /// <param name="playing">Alle sessies die nu iets afspelen (lokaal én extern).</param>
    /// <param name="limit">Ingestelde limiet voor externe streams.</param>
    /// <param name="dryRun">Proefdraaien: er wordt niets "gepland", alleen eenmalig gemeld.</param>
    /// <param name="now">Huidige tijd (injecteerbaar voor tests).</param>
    public EnforcementResult Evaluate(IReadOnlyCollection<ActiveStream> playing, int limit, bool dryRun, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(playing);
        var effectiveLimit = Math.Max(1, limit);

        lock (_lock)
        {
            var playingIds = new HashSet<string>(playing.Select(s => s.SessionId), StringComparer.Ordinal);

            // Sessies die niet meer spelen: toestand opruimen (voorkomt dat de tabellen groeien).
            PruneUnlocked(_startedAt, playingIds);
            PruneUnlocked(_pendingUntil, playingIds);
            PruneUnlocked(_attempts, playingIds);
            PruneUnlocked(_gaveUp, playingIds);
            _notControllableReported.IntersectWith(playingIds);

            // Opgegeven streams die nog spelen: na GiveUpTtl een nieuwe reeks pogingen.
            foreach (var old in _gaveUp.Where(kv => kv.Value + GiveUpTtl <= now).Select(kv => kv.Key).ToList())
            {
                _gaveUp.Remove(old);
                _attempts.Remove(old);
            }

            // Een stream die we nog niet kenden (plugin net gestart, gemist event): start = nu.
            foreach (var id in playingIds)
            {
                _startedAt.TryAdd(id, now);
            }

            // Verlopen "stop onderweg": stream telt weer mee.
            foreach (var expired in _pendingUntil.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
            {
                _pendingUntil.Remove(expired);
            }

            var counted = playing
                .Where(s => s.IsExternal && !_pendingUntil.ContainsKey(s.SessionId))
                .ToList();

            var excessCount = counted.Count - effectiveLimit;
            if (excessCount <= 0)
            {
                _dryRunReported.Clear();
                return new EnforcementResult(EnforcementAction.None, null, counted.Count, effectiveLimit, 0);
            }

            // De "overtollige" streams zijn de nieuwste; de oudste blijven altijd ongemoeid.
            var excess = counted
                .OrderByDescending(s => _startedAt[s.SessionId])
                .ThenByDescending(s => s.SessionId, StringComparer.Ordinal)
                .Take(excessCount)
                .ToList();

            _dryRunReported.IntersectWith(excess.Select(s => s.SessionId));

            foreach (var stream in excess)
            {
                var id = stream.SessionId;

                if (_gaveUp.ContainsKey(id))
                {
                    continue;
                }

                if (dryRun)
                {
                    // Geen toestand opbouwen; wel eenmalig melden per overtollige stream.
                    if (_dryRunReported.Add(id))
                    {
                        return new EnforcementResult(EnforcementAction.Stop, id, counted.Count, effectiveLimit, 1);
                    }

                    continue;
                }

                // Niet bestuurbaar: niets verbruiken, wel eenmalig melden. Zodra de sessie bestuurbaar is volgt de stop.
                if (!stream.CanStop)
                {
                    if (_notControllableReported.Add(id))
                    {
                        return new EnforcementResult(EnforcementAction.NotControllable, id, counted.Count, effectiveLimit, 0);
                    }

                    continue;
                }

                _notControllableReported.Remove(id);

                var attempts = _attempts.GetValueOrDefault(id);
                if (attempts >= MaxStopAttempts)
                {
                    _gaveUp[id] = now;
                    return new EnforcementResult(EnforcementAction.GiveUp, id, counted.Count, effectiveLimit, attempts);
                }

                _attempts[id] = attempts + 1;
                _pendingUntil[id] = now + PendingStopTtl;

                // Rem: slechts één stop per controle.
                return new EnforcementResult(EnforcementAction.Stop, id, counted.Count, effectiveLimit, attempts + 1);
            }

            return new EnforcementResult(EnforcementAction.None, null, counted.Count, effectiveLimit, 0);
        }
    }

    private void ForgetUnlocked(string sessionId)
    {
        _startedAt.Remove(sessionId);
        _pendingUntil.Remove(sessionId);
        _attempts.Remove(sessionId);
        _gaveUp.Remove(sessionId);
        _notControllableReported.Remove(sessionId);
        _dryRunReported.Remove(sessionId);
    }

    private static void PruneUnlocked<T>(Dictionary<string, T> map, HashSet<string> keep)
    {
        foreach (var key in map.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            map.Remove(key);
        }
    }
}
