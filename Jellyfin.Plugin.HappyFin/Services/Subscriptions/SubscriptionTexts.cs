using System.Globalization;
using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Localization;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Jellyfin.Plugin.HappyFin.Services.Welcome;

namespace Jellyfin.Plugin.HappyFin.Services.Subscriptions;

/// <summary>The "your access ends soon / has ended" messages (English or Dutch; own texts are used as typed).</summary>
public static class SubscriptionTexts
{
    private static readonly Dictionary<string, Dictionary<string, string>> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new()
        {
            ["ended.title"] = "Your access has ended",
            ["ended.text"] = "Your access ended on **{date}**. Ask the host to extend it.",
            ["soon.title"] = "Your access ends soon",
            ["soon.text"] = "Your access ends on **{date}**. Ask the host in time if you want to keep watching.",
            ["button"] = "Got it"
        },
        ["nl"] = new()
        {
            ["ended.title"] = "Je toegang is verlopen",
            ["ended.text"] = "Je toegang is afgelopen op **{date}**. Vraag de host om te verlengen.",
            ["soon.title"] = "Je toegang stopt binnenkort",
            ["soon.text"] = "Je toegang stopt op **{date}**. Vraag de host op tijd om te verlengen als je wilt blijven kijken.",
            ["button"] = "Begrepen"
        }
    };

    /// <summary>The message as title + markup text. <paramref name="ended"/>: has ended (else: ends soon).</summary>
    public static (string Title, string Text) Build(bool ended, DateTimeOffset expires, PluginConfiguration config, string? culture)
    {
        var language = Strings.ResolveLanguage(culture);
        var texts = Table[language];
        var title = texts[ended ? "ended.title" : "soon.title"];
        var text = texts[ended ? "ended.text" : "soon.text"];

        // Own texts are only for the "has ended" message.
        if (ended)
        {
            title = string.IsNullOrWhiteSpace(config.SubscriptionMessageTitle) ? title : config.SubscriptionMessageTitle;
            text = string.IsNullOrWhiteSpace(config.SubscriptionMessageText) ? text : config.SubscriptionMessageText;
        }

        var date = expires.ToLocalTime().ToString(language == "nl" ? "dd-MM-yyyy" : "yyyy-MM-dd", CultureInfo.InvariantCulture);
        return (title, text.Replace("{date}", date, StringComparison.Ordinal));
    }

    /// <summary>Answer for the web client script.</summary>
    public static StreamLimitNoticeDto ForWeb(bool ended, DateTimeOffset expires, PluginConfiguration config, string? lang)
    {
        var (title, text) = Build(ended, expires, config, lang);
        return new StreamLimitNoticeDto(true, title, text, Table[Strings.ResolveLanguage(lang)]["button"], string.Empty, [], "warn");
    }

    /// <summary>Plain text for clients that only show a simple message.</summary>
    public static (string Header, string Text) ForPlain(bool ended, DateTimeOffset expires, PluginConfiguration config, string? culture)
    {
        var (title, text) = Build(ended, expires, config, culture);
        return (title, WelcomeMarkup.ToPlainText(text));
    }
}
