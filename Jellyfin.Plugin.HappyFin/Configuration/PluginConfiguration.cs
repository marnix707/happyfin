using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.HappyFin.Configuration;

/// <summary>
/// De ene configuratie-klasse van de plugin. Per feature een eigen groep velden met een
/// vaste prefix (bv. <c>StreamLimit...</c>), zodat features elkaar niet in de weg zitten.
/// Jellyfin bewaart dit als XML en de instellingenpagina leest/schrijft het als JSON
/// (PascalCase, dus <c>config.StreamLimitEnabled</c> in configPage.html).
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    // ---------------------------------------------------------------------------------
    // Feature 1: Streamlimiet  (Services/StreamLimit/)
    // ---------------------------------------------------------------------------------

    /// <summary>
    /// Hoofdschakelaar. Standaard UIT: een net geïnstalleerde plugin mag nooit meteen
    /// streams gaan stoppen.
    /// </summary>
    public bool StreamLimitEnabled { get; set; }

    /// <summary>
    /// Proefdraaien: alleen in het logboek zetten wat er gestopt zou worden, zonder echt
    /// te stoppen. Standaard AAN, zodat je eerst kunt zien dat lokaal/extern goed wordt
    /// herkend voordat er echt iets gebeurt.
    /// </summary>
    public bool StreamLimitDryRun { get; set; } = true;

    /// <summary>
    /// Maximaal aantal gelijktijdige EXTERNE streams (serverbreed). Lokale streams tellen
    /// niet mee en worden nooit gestopt. Waarden onder 1 worden in de service naar 1
    /// opgetrokken, zodat een typefout niet alle externe streams blokkeert.
    /// </summary>
    public int StreamLimitMaxExternalStreams { get; set; } = 3;

    /// <summary>
    /// Extra netwerken die als "lokaal" gelden, naast de vaste lijst (RFC1918, loopback,
    /// link-local, IPv6 ULA). Komma- of regelgescheiden, CIDR of los IP, bv.
    /// <c>100.64.0.0/10, 10.8.0.5</c> (Tailscale/WireGuard). Leeg = geen extra's.
    /// </summary>
    public string StreamLimitExtraLocalNetworks { get; set; } = string.Empty;

    /// <summary>
    /// Adressen van je reverse proxy of tunnel (Pangolin/Newt, WireGuard, Docker-bridge). Verkeer
    /// dat Jellyfin vanaf deze adressen ziet, telt als EXTERN, ook al is het adres privé: achter een
    /// proxy zonder "Known proxies" ziet Jellyfin alleen het proxy-adres, niet het echte IP.
    /// Wint van "lokaal". Standaard: WireGuard/CGNAT (100.64.0.0/10), Docker-bridge
    /// (172.16.0.0/12) en loopback. Leeg = geen proxy-adressen.
    /// </summary>
    public string StreamLimitProxyNetworks { get; set; } = "100.64.0.0/10, 172.16.0.0/12, 127.0.0.0/8";

    /// <summary>Of de kijker een melding krijgt vlak vóór de stream gestopt wordt.</summary>
    public bool StreamLimitNotifyViewer { get; set; } = true;

    /// <summary>Titel van de melding aan de kijker. Leeg = ingebouwde tekst in de taal van de server (en/nl).</summary>
    public string StreamLimitMessageHeader { get; set; } = string.Empty;

    /// <summary>Tekst van de melding. <c>{limit}</c> wordt de limiet. Leeg = ingebouwde tekst in de taal van de server (en/nl).</summary>
    public string StreamLimitMessageText { get; set; } = string.Empty;
}
