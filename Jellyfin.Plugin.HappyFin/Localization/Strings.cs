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
            [StreamLimitMessageHeader] = "Stream limit reached",
            [StreamLimitMessageText] = "{limit} people are already watching from outside the network. Please try again later.",
            [WelcomeTitle] = "Welcome, {name}!",
            [WelcomeText] = "Great to have you here. Take a look around, press play and enjoy. Something not working? Just let the server owner know.",
            [WelcomeButton] = "Let's go"
        },
        ["nl"] = new()
        {
            [StreamLimitMessageHeader] = "Streamlimiet bereikt",
            [StreamLimitMessageText] = "Er kijken al {limit} mensen van buiten het netwerk mee. Probeer het later opnieuw.",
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
