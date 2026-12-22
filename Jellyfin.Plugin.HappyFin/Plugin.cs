using Jellyfin.Plugin.HappyFin.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.HappyFin;

/// <summary>
/// Eén plugin die alle kleine huis-features bundelt. De features zelf staan los van elkaar
/// in <c>Services/&lt;FeatureNaam&gt;/</c>; deze klasse bevat bewust geen feature-logica.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>
    /// Vaste plugin-GUID. NIET wijzigen: Jellyfin koppelt de opgeslagen instellingen
    /// (plugins/configurations/*.xml) en de plugin-map hieraan.
    /// </summary>
    public static readonly Guid PluginGuid = new("26d9cb8d-d7a1-4fdf-9d61-719c87574950");

    /// <summary>Wordt door Jellyfin aangeroepen bij het laden van de plugin.</summary>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>
    /// Toegang tot de actuele instellingen voor de achtergrond-services. Zij lezen
    /// <see cref="BasePlugin{TConfigurationType}.Configuration"/> bij elke ronde opnieuw,
    /// zodat een wijziging op de instellingenpagina direct geldt zonder herstart.
    /// </summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "HappyFin";

    /// <inheritdoc />
    public override Guid Id => PluginGuid;

    /// <inheritdoc />
    public override string Description =>
        "Home features for your own Jellyfin server: stream limit, welcome message, server announcements, statistics, account checks and subscriptions.";

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        // Eén pagina voor alle features; elke feature heeft daarin een eigen <fieldset>.
        yield return new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
            EnableInMainMenu = true,
            MenuSection = "server",
            MenuIcon = "tune"
        };
    }
}
