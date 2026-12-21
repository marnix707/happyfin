namespace Jellyfin.Plugin.HappyFin.Localization;

/// <summary>
/// Server-side texts that end users can see (currently: the notification sent to a viewer).
/// The language follows the Jellyfin server UI culture (Dashboard > General); unknown languages fall back to English.
/// Texts typed by the admin on the settings page are always sent as they are (single language).
/// The settings page itself is translated in configPage.html (it follows the admin's web client language).
/// </summary>
public static class Strings
{
    /// <summary>Language used when the culture is unknown or unsupported.</summary>
    public const string FallbackLanguage = "en";

    /// <summary>Key: viewer notification title.</summary>
    public const string StreamLimitMessageHeader = "StreamLimit.MessageHeader";
    /// <summary>Key: viewer notification text.</summary>
    public const string StreamLimitMessageText = "StreamLimit.MessageText";

    /// <summary>Key: viewer notification text when the list of watchers is hidden.</summary>
    public const string StreamLimitMessageTextNoList = "StreamLimit.MessageTextNoList";
    /// <summary>Key: label of the close button of the stream limit screen.</summary>
    public const string StreamLimitButton = "StreamLimit.Button";
    /// <summary>Key: heading above the list of people who are watching.</summary>
    public const string StreamLimitWatching = "StreamLimit.Watching";

    /// <summary>Key: welcome message title (<c>{name}</c> = the user's name).</summary>
    public const string WelcomeTitle = "Welcome.Title";
    /// <summary>Key: welcome message body.</summary>
    public const string WelcomeText = "Welcome.Text";
    /// <summary>Key: label of the close button.</summary>
    public const string WelcomeButton = "Welcome.Button";

    private static readonly Dictionary<string, Dictionary<string, string>> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new()
        {
            [StreamLimitMessageHeader] = "Sorry, we're full",
            [StreamLimitMessageText] = "These people are watching right now, so the limit is reached: at most {limit} at a time from outside the network. Please try again later, or ask the host to upgrade their internet.",
            [StreamLimitMessageTextNoList] = "Other people are watching right now, so the limit is reached: at most {limit} at a time from outside the network. Please try again later, or ask the host to upgrade their internet.",
            [StreamLimitButton] = "Got it",
            [StreamLimitWatching] = "Now watching",
            [WelcomeTitle] = "Welcome, {name}!",
            [WelcomeText] = "Great to have you here. Take a look around, press play and enjoy. Something not working? Just let the server owner know.",
            [WelcomeButton] = "Let's go"
        },
        ["nl"] = new()
        {
            [StreamLimitMessageHeader] = "Helaas, het is vol",
            [StreamLimitMessageText] = "Joh, deze mensen zijn nu aan het kijken, dus helaas is het vol (maximaal {limit} tegelijk van buiten het netwerk). Probeer het later nog eens, of vraag aan de host of hij zijn internet wil upgraden.",
            [StreamLimitMessageTextNoList] = "Joh, er zijn nu andere mensen aan het kijken, dus helaas is het vol (maximaal {limit} tegelijk van buiten het netwerk). Probeer het later nog eens, of vraag aan de host of hij zijn internet wil upgraden.",
            [StreamLimitButton] = "Begrepen",
            [StreamLimitWatching] = "Nu aan het kijken",
            [WelcomeTitle] = "Welkom, {name}!",
            [WelcomeText] = "Fijn dat je er bent. Neem rustig een kijkje, druk op afspelen en geniet. Werkt er iets niet? Laat het de beheerder van de server weten.",
            [WelcomeButton] = "Aan de slag"
        }
    };

    /// <summary>"nl-NL", "nl_NL", "NL" -> "nl"; null, empty or unsupported -> "en".</summary>
    public static string ResolveLanguage(string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture))
        {
            return FallbackLanguage;
        }

        var language = culture.Trim().Split('-', '_')[0];
        return Table.ContainsKey(language) ? language.ToLowerInvariant() : FallbackLanguage;
    }

    /// <summary>Gets a text in the language of <paramref name="culture"/>.</summary>
    public static string Get(string key, string? culture) => Table[ResolveLanguage(culture)][key];
}
