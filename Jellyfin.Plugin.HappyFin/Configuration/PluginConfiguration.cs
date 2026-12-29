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

    // ----- Savings goal (donations). No money goes through the plugin. -----

    /// <summary>Off by default.</summary>
    public bool DonateEnabled { get; set; }

    /// <summary>Title; empty = built-in (nl/en).</summary>
    public string DonateTitle { get; set; } = string.Empty;

    /// <summary>Explanation; empty = built-in (nl/en).</summary>
    public string DonateText { get; set; } = string.Empty;

    /// <summary>The amount saved for, in euros.</summary>
    public decimal DonateGoalEuro { get; set; } = 200;

    /// <summary>The admin's own payment link (https). Lives only in this server's settings.</summary>
    public string DonateUrl { get; set; } = string.Empty;

    /// <summary>Show the names of the latest givers to all users.</summary>
    public bool DonateShowNames { get; set; }

    // ----- Shared bandwidth (dynamic bitrate for viewers outside the home network) -----

    /// <summary>Off by default.</summary>
    public bool BandwidthEnabled { get; set; }

    /// <summary>Total upload that outside streams share, in Mbit/s.</summary>
    public double BandwidthTotalMbps { get; set; } = 45;

    /// <summary>Most one stream may take, in Mbit/s; 0 = no maximum.</summary>
    public double BandwidthMaxPerStreamMbps { get; set; }

    /// <summary>Least a new stream needs, in Mbit/s.</summary>
    public double BandwidthMinPerStreamMbps { get; set; } = 6;

    /// <summary>"minimum" = still give the minimum, "refuse" = do not start.</summary>
    public string BandwidthWhenFull { get; set; } = "minimum";

    /// <summary>Of de kijker een melding krijgt vlak vóór de stream gestopt wordt.</summary>
    public bool StreamLimitNotifyViewer { get; set; } = true;

    /// <summary>Titel van de melding aan de kijker. Leeg = ingebouwde tekst in de taal van de server (en/nl).</summary>
    public string StreamLimitMessageHeader { get; set; } = string.Empty;

    /// <summary>Tekst van de melding. <c>{limit}</c> wordt de limiet. Leeg = ingebouwde tekst in de taal van de server (en/nl).</summary>
    public string StreamLimitMessageText { get; set; } = string.Empty;

    /// <summary>Show the viewer who is watching (names, titles, devices) on the "we are full" screen.</summary>
    public bool StreamLimitShowWatchers { get; set; } = true;

    // ---------- Feature 2: welcome message ----------

    /// <summary>
    /// When the welcome screen is shown: <c>off</c> (default), <c>new</c> (new users, once), <c>everyone</c>
    /// (everybody, once) or <c>always</c> (every time someone opens the web client). Empty = saved by an
    /// older version: <see cref="WelcomeEnabled"/> and <see cref="WelcomeOnlyNewUsers"/> decide.
    /// </summary>
    public string WelcomeVisibility { get; set; } = string.Empty;

    /// <summary>Old setting (before <see cref="WelcomeVisibility"/>); the settings page keeps it in sync.</summary>
    public bool WelcomeEnabled { get; set; }

    /// <summary>Old setting (before <see cref="WelcomeVisibility"/>); the settings page keeps it in sync.</summary>
    public bool WelcomeOnlyNewUsers { get; set; } = true;

    /// <summary>Title. <c>{name}</c> becomes the user's name. Empty = built-in text in the viewer's language (en/nl).</summary>
    public string WelcomeTitle { get; set; } = string.Empty;

    /// <summary>Body text (line breaks are kept). Empty = built-in text in the viewer's language (en/nl).</summary>
    public string WelcomeText { get; set; } = string.Empty;

    /// <summary>Label of the close button. Empty = built-in text in the viewer's language (en/nl).</summary>
    public string WelcomeButton { get; set; } = string.Empty;

    /// <summary>
    /// Native apps that cannot show the web screen but can show a simple message from the server, matched as a
    /// case-insensitive part of the client name. Comma or line separated. Default: Streamyfin. Empty = none.
    /// </summary>
    public string WelcomeNativeClients { get; set; } = "Streamyfin";

    /// <summary>Raise this number to show the message to everybody again (the settings page has a button for it).</summary>
    public int WelcomeRevision { get; set; } = 1;

    // ------------------------------------------------------------------
    // Feature 3: server announcements  (Services/Announcement/)
    // ------------------------------------------------------------------

    /// <summary>Allow the admin to send server announcements. On by default; it only adds the (small) web script.</summary>
    public bool AnnouncementsEnabled { get; set; } = true;

    /// <summary>Title of the announcement that is ready to send when the tab is opened (Dutch by default, editable).</summary>
    public string AnnouncementDefaultTitle { get; set; } = "Even herstarten";

    /// <summary>Text of that announcement.</summary>
    public string AnnouncementDefaultText { get; set; } = "Misschien valt de server even weg, maar over 1 minuut staat hij weer aan.";

    // ------------------------------------------------------------------
    // Feature 4: user count and statistics  (Services/Statistics/)
    // ------------------------------------------------------------------

    /// <summary>Count users, plays and watch time (saved locally, 90 days). On by default; it only reads, it never changes anything.</summary>
    public bool StatisticsEnabled { get; set; } = true;

    /// <summary>
    /// A play counts as "watched" (like a YouTube view, as opposed to just a start) after this many seconds of ACTIVE
    /// watching (paused time does not count). Default 30. For items shorter than this the threshold is 90% of the runtime.
    /// </summary>
    public int StatisticsWatchedSeconds { get; set; } = 30;

    /// <summary>Alternatively a play counts as watched at this percentage of the runtime (0 = switched off). Whichever comes first.</summary>
    public int StatisticsWatchedPercent { get; set; }

    // ------------------------------------------------------------------
    // Feature 5: accounts  (Services/Accounts/)
    // ------------------------------------------------------------------

    /// <summary>Point out accounts that look shared. Reports only; nothing is blocked.</summary>
    public bool AccountSharingEnabled { get; set; } = true;

    /// <summary>An account is listed as "many addresses" when it was used from at least this many outside addresses in 7 days (minimum 2).</summary>
    public int AccountSharingIpThreshold { get; set; } = 4;

    /// <summary>User names that are never reported (comma separated), for example yourself.</summary>
    public string AccountSharingIgnoreUsers { get; set; } = string.Empty;

    /// <summary>Accounts without activity for at least this many days are listed as inactive.</summary>
    public int InactiveAccountDays { get; set; } = 30;

    /// <summary>
    /// "Password never changed" follow-up: "off" (default), "report" (only show), "dryrun" (log what would be deleted) or
    /// "delete" (really deletes the account after the deadline).
    /// </summary>
    public string PasswordWatchMode { get; set; } = "off";

    /// <summary>Days after the plugin first saw an account in which its password must be changed.</summary>
    public int PasswordWatchDays { get; set; } = 14;

    /// <summary>Also treat accounts that already existed when the watch was switched on (default: they are exempt).</summary>
    public bool PasswordWatchIncludeExisting { get; set; }

    /// <summary>Account names (comma separated) that are never deleted by the password watch.</summary>
    public string PasswordWatchIgnoreUsers { get; set; } = string.Empty;

    // ------------------------------------------------------------------
    // Feature 6: subscriptions  (Services/Subscriptions/)
    // ------------------------------------------------------------------

    /// <summary>Apply end dates. On by default; only accounts to which you gave an end date are affected.</summary>
    public bool SubscriptionsEnabled { get; set; } = true;

    /// <summary>What happens at the end: "access" (can log in and see the message, no media) or "disable" (cannot log in).</summary>
    public string SubscriptionExpiryAction { get; set; } = "access";

    /// <summary>So many days before the end the user gets a warning (0 = none).</summary>
    public int SubscriptionWarnDays { get; set; } = 3;

    /// <summary>Own title of the "has ended" message (empty = built-in).</summary>
    public string SubscriptionMessageTitle { get; set; } = string.Empty;

    /// <summary>Own text of the "has ended" message (empty = built-in; <c>{date}</c> = the end date).</summary>
    public string SubscriptionMessageText { get; set; } = string.Empty;
}
