using System.Globalization;
using Jellyfin.Plugin.HappyFin.Localization;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Jellyfin.Plugin.HappyFin.Services.Welcome;

namespace Jellyfin.Plugin.HappyFin.Services.Announcement;

/// <summary>Builds the texts of a server announcement (English or Dutch; own texts are used as typed).</summary>
public static class AnnouncementTexts
{
    private static readonly Dictionary<string, Dictionary<string, string>> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new()
        {
            ["restart.title"] = "The server is restarting soon",
            ["restart.text"] = "The server restarts {when}. Playback will stop for a moment; just start again afterwards.",
            ["shutdown.title"] = "The server is going offline soon",
            ["shutdown.text"] = "The server goes offline {when}. It is back as soon as the host starts it again.",
            ["maintenance.title"] = "Maintenance coming up",
            ["maintenance.text"] = "The server goes into maintenance {when}. Some things may not work for a while.",
            ["reason"] = "Reason",
            ["button"] = "Got it",
            ["when.soon"] = "soon",
            ["when.now"] = "right now",
            ["when.moment"] = "in a moment",
            ["when.one"] = "in about 1 minute",
            ["when.many"] = "in about {n} minutes"
        },
        ["nl"] = new()
        {
            ["restart.title"] = "De server herstart zo",
            ["restart.text"] = "De server herstart {when}. Het afspelen stopt even; start daarna gewoon opnieuw.",
            ["shutdown.title"] = "De server gaat zo uit",
            ["shutdown.text"] = "De server gaat {when} uit. Hij is weer terug zodra de host hem opnieuw aanzet.",
            ["maintenance.title"] = "Onderhoud op komst",
            ["maintenance.text"] = "De server gaat {when} in onderhoud. Een tijdje kan niet alles werken.",
            ["reason"] = "Reden",
            ["button"] = "Begrepen",
            ["when.soon"] = "binnenkort",
            ["when.now"] = "nu",
            ["when.moment"] = "zo meteen",
            ["when.one"] = "over ongeveer 1 minuut",
            ["when.many"] = "over ongeveer {n} minuten"
        }
    };

    private static string T(string key, string? culture) => Table[Strings.ResolveLanguage(culture)][key];

    /// <summary>"in about 5 minutes", counted down from the moment of the call.</summary>
    public static string When(AnnouncementInfo a, string? culture, DateTimeOffset now)
    {
        if (a.Target is null)
        {
            return T("when.soon", culture);
        }

        var minutes = (int)Math.Ceiling((a.Target.Value - now).TotalMinutes);
        if (minutes <= 0)
        {
            return a.Target.Value - a.Created <= TimeSpan.Zero ? T("when.now", culture) : T("when.moment", culture);
        }

        return minutes == 1
            ? T("when.one", culture)
            : T("when.many", culture).Replace("{n}", minutes.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    /// <summary>Title and markup text for the viewer's language. Reason and own text are the admin's words, used as typed.</summary>
    public static (string Title, string Text) Build(AnnouncementInfo a, string? culture, DateTimeOffset now)
    {
        string title;
        string text;
        if (a.Kind == AnnouncementKind.Custom)
        {
            title = a.Title;
            text = a.Text;
        }
        else
        {
            var kind = a.Kind.ToString().ToLowerInvariant();
            title = T(kind + ".title", culture);
            text = T(kind + ".text", culture).Replace("{when}", When(a, culture, now), StringComparison.Ordinal);
        }

        if (!string.IsNullOrWhiteSpace(a.Reason))
        {
            text += "\n\n**" + T("reason", culture) + ":** " + a.Reason;
        }

        return (title, text);
    }

    /// <summary>Answer for the web client script.</summary>
    public static StreamLimitNoticeDto ForWeb(AnnouncementInfo a, string? lang, DateTimeOffset now)
    {
        var (title, text) = Build(a, lang, now);
        return new StreamLimitNoticeDto(true, title, text, T("button", lang), string.Empty, [], "warn");
    }

    /// <summary>Plain text for clients that only show a simple message.</summary>
    public static (string Header, string Text) ForPlain(AnnouncementInfo a, string? culture, DateTimeOffset now)
    {
        var (title, text) = Build(a, culture, now);
        return (title, WelcomeMarkup.ToPlainText(text));
    }
}
