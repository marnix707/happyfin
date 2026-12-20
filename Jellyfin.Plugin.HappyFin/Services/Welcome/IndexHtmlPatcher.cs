using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>
/// Adds / removes one marked &lt;script&gt; tag in Jellyfin's web client <c>index.html</c>. Pure string
/// functions (tested), no file access. The tag is wrapped in start/end markers so it can be found
/// and removed again exactly, and is only ever added once.
/// </summary>
public static partial class IndexHtmlPatcher
{
    private const string Start = "<!--happyfin:welcome:start-->";
    private const string End = "<!--happyfin:welcome:end-->";

    // Relative to /web/index.html: "../" is the server root (also correct with a base URL such as /jellyfin).
    private const string Tag = "<script defer src=\"../HappyFin/Welcome/client.js\"></script>";

    /// <summary>True when our tag is already in the document.</summary>
    public static bool IsPatched(string html) => html.Contains(Start, StringComparison.Ordinal);

    /// <summary>Returns the document with our tag added before the last &lt;/body&gt;. Unchanged when it is already there or has no body.</summary>
    public static string Add(string html)
    {
        if (IsPatched(html))
        {
            return html;
        }

        var index = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        return index < 0 ? html : html.Insert(index, Start + Tag + End);
    }

    /// <summary>Returns the document without our tag (and nothing else removed).</summary>
    public static string Remove(string html) => Block().Replace(html, string.Empty);

    [GeneratedRegex(@"<!--happyfin:welcome:start-->.*?<!--happyfin:welcome:end-->", RegexOptions.Singleline)]
    private static partial Regex Block();
}
