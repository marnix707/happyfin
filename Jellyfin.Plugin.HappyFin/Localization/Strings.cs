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

    private static readonly Dictionary<string, Dictionary<string, string>> Table = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new()
        {
            [StreamLimitMessageHeader] = "Stream limit reached",
            [StreamLimitMessageText] = "{limit} people are already watching from outside the network. Please try again later."
        },
        ["nl"] = new()
        {
            [StreamLimitMessageHeader] = "Streamlimiet bereikt",
            [StreamLimitMessageText] = "Er kijken al {limit} mensen van buiten het netwerk mee. Probeer het later opnieuw."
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
