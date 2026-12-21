using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>
/// Turns the formatted welcome text (the small Markdown of welcome.js) into plain text, for clients that can only show
/// a simple message (the "DisplayMessage" command of native apps such as Streamyfin). Mirrors the rules of welcome.js.
/// </summary>
public static partial class WelcomeMarkup
{
    private static readonly HashSet<string> ColorNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "accent", "cyan", "green", "yellow", "orange", "red", "pink", "purple", "blue", "grey", "gray", "white"
    };

    /// <summary>Plain text: headings and quotes lose their marker, lists become "• x" / "1. x", dividers a thin line, inline formatting disappears.</summary>
    public static string ToPlainText(string? markup)
    {
        if (string.IsNullOrEmpty(markup))
        {
            return string.Empty;
        }

        var output = new StringBuilder();
        foreach (var raw in markup.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            var line = raw.TrimEnd();
            string text;
            if (Divider().IsMatch(line))
            {
                text = "\u2014\u2014\u2014";
            }
            else if (Heading().Match(line) is { Success: true } heading)
            {
                text = heading.Groups[1].Value;
            }
            else if (Quote().Match(line) is { Success: true } quote)
            {
                text = quote.Groups[1].Value;
            }
            else if (Bullet().Match(line) is { Success: true } bullet)
            {
                text = "\u2022 " + bullet.Groups[1].Value;
            }
            else if (Number().Match(line) is { Success: true } number)
            {
                text = number.Groups[1].Value + ". " + number.Groups[2].Value;
            }
            else
            {
                text = line;
            }

            output.Append(StripInline(text)).Append('\n');
        }

        return output.ToString().TrimEnd('\n');
    }

    private static string StripInline(string text)
    {
        // Same order as welcome.js looks for them; an unknown colour name is left exactly as typed.
        text = Color().Replace(text, m => ColorNames.Contains(m.Groups[1].Value) || HexColor().IsMatch(m.Groups[1].Value)
            ? StripInline(m.Groups[2].Value)
            : m.Value);
        text = Bold().Replace(text, "$1");
        text = Code().Replace(text, "$1");
        text = Italic().Replace(text, "$1");
        return text;
    }

    [GeneratedRegex(@"^\s*(-{3,}|\*{3,}|_{3,})\s*$")]
    private static partial Regex Divider();

    [GeneratedRegex(@"^#{1,3}\s+(.*)$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^>\s?(.*)$")]
    private static partial Regex Quote();

    [GeneratedRegex(@"^\s*[-*\u2022]\s+(.*)$")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"^\s*(\d+)[.)]\s+(.*)$")]
    private static partial Regex Number();

    [GeneratedRegex(@"\[(#?[A-Za-z0-9]+)\]([\s\S]+?)\[/\1\]")]
    private static partial Regex Color();

    [GeneratedRegex(@"^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$")]
    private static partial Regex HexColor();

    [GeneratedRegex(@"\*\*([\s\S]+?)\*\*")]
    private static partial Regex Bold();

    [GeneratedRegex(@"`([^`\n]+)`")]
    private static partial Regex Code();

    [GeneratedRegex(@"\*([^*\s](?:[^*\n]*[^*\s])?)\*")]
    private static partial Regex Italic();
}
