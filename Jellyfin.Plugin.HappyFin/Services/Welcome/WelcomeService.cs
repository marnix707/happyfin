using System.Text.Json.Serialization;
using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Localization;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>
/// What the web client should show. The JSON names are fixed here (not left to the server's naming
/// policy, which is PascalCase in Jellyfin) because welcome.js reads exactly these names.
/// </summary>
/// <param name="Show">False = show nothing.</param>
/// <param name="Title">Title (name already filled in).</param>
/// <param name="Text">Body text.</param>
/// <param name="Button">Label of the close button.</param>
public sealed record WelcomeDecision(
    [property: JsonPropertyName("show")] bool Show,
    [property: JsonPropertyName("title")] string Title = "",
    [property: JsonPropertyName("text")] string Text = "",
    [property: JsonPropertyName("button")] string Button = "");

/// <summary>
/// Decides who gets the welcome message and remembers who dismissed it. Pure logic, no web code,
/// so it can be unit tested.
/// </summary>
public sealed class WelcomeService
{
    private readonly WelcomeStore _store;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<IReadOnlyCollection<Guid>> _allUserIds;
    private readonly Func<string?> _getCulture;
    private readonly object _lock = new();

    /// <summary>Used by dependency injection.</summary>
    public WelcomeService(IUserManager userManager, IApplicationPaths paths, IServerConfigurationManager serverConfiguration)
        : this(
            new WelcomeStore(Path.Combine(paths.PluginConfigurationsPath, "HappyFin.welcome.json")),
            () => Plugin.Instance?.Configuration,
            () => userManager.GetUsersIds().ToList(),
            () => serverConfiguration.Configuration.UICulture)
    {
    }

    internal WelcomeService(
        WelcomeStore store,
        Func<PluginConfiguration?> getConfig,
        Func<IReadOnlyCollection<Guid>> allUserIds,
        Func<string?>? getCulture = null)
    {
        _store = store;
        _getConfig = getConfig;
        _allUserIds = allUserIds;
        _getCulture = getCulture ?? (() => null);
    }

    /// <summary>Should this user see the welcome message now? <paramref name="language"/> = language of the user's web client.</summary>
    public WelcomeDecision Evaluate(Guid userId, string? userName, string? language)
    {
        var config = _getConfig();
        var mode = config is null ? WelcomeMode.Off : WelcomeModes.Of(config);
        if (config is null || mode == WelcomeMode.Off || userId == Guid.Empty)
        {
            return new WelcomeDecision(false);
        }

        var revision = Math.Max(1, config.WelcomeRevision);

        // "Always" keeps no state at all: it is shown every time the web client asks.
        if (mode != WelcomeMode.Always)
        {
            lock (_lock)
            {
                if (!_store.BaselineDone)
                {
                    // One time: users that already exist when the feature is first used are not "new".
                    _store.MarkSeen(
                        mode == WelcomeMode.NewUsers ? _allUserIds() : [],
                        revision,
                        completeBaseline: true);
                }

                if (_store.SeenRevision(userId) >= revision)
                {
                    return new WelcomeDecision(false);
                }
            }
        }

        // The viewer's own web client language wins; the server language is the fallback.
        var culture = string.IsNullOrWhiteSpace(language) ? _getCulture() : language;
        var name = string.IsNullOrWhiteSpace(userName) ? string.Empty : userName.Trim();

        return new WelcomeDecision(
            true,
            Fill(Pick(config.WelcomeTitle, Strings.WelcomeTitle, culture), name).Trim(),
            Fill(Pick(config.WelcomeText, Strings.WelcomeText, culture), name),
            Pick(config.WelcomeButton, Strings.WelcomeButton, culture));
    }

    /// <summary>The user closed the message: do not show this revision to them again.</summary>
    public void Dismiss(Guid userId)
    {
        var config = _getConfig();
        if (userId == Guid.Empty || (config is not null && WelcomeModes.Of(config) == WelcomeMode.Always))
        {
            return;   // "Always" never remembers a dismissal
        }

        var revision = Math.Max(1, config?.WelcomeRevision ?? 1);
        lock (_lock)
        {
            _store.MarkSeen([userId], revision);
        }
    }

    // Without a name, "Welcome, {name}!" becomes "Welcome!" instead of "Welcome, !".
    private static string Fill(string text, string name) =>
        name.Length > 0
            ? text.Replace("{name}", name, StringComparison.Ordinal)
            : text.Replace(", {name}", string.Empty, StringComparison.Ordinal)
                  .Replace(" {name}", string.Empty, StringComparison.Ordinal)
                  .Replace("{name}", string.Empty, StringComparison.Ordinal);

    // Brake: the settings page allows 3000 characters; a hand-edited config cannot make the screen unusable either.
    private const int MaxLength = 5000;

    private static string Pick(string? custom, string key, string? culture)
    {
        var text = string.IsNullOrWhiteSpace(custom) ? Strings.Get(key, culture) : custom;
        return text.Length > MaxLength ? text[..MaxLength] : text;
    }
}
