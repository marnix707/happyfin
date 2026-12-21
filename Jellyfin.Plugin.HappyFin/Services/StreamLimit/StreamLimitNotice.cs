using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Localization;
using Jellyfin.Plugin.HappyFin.Services.Welcome;

namespace Jellyfin.Plugin.HappyFin.Services.StreamLimit;

/// <summary>One person who is watching right now (shown to the viewer who is turned away).</summary>
public sealed record WatcherInfo(string Name, string Title, string Device);

/// <summary>What the blocked viewer should be told: the limit and who is watching. Text and language are decided when it is shown.</summary>
public sealed record StreamLimitNotice(int Limit, IReadOnlyList<WatcherInfo> Watchers, DateTimeOffset Created);

/// <summary>JSON for the web client script. Names are fixed lowercase because Jellyfin 12.4 would otherwise send PascalCase.</summary>
public sealed record WatcherDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("device")] string Device);

/// <summary>JSON answer of the notice endpoint: a "we are full" screen or a server announcement (tone "warn"). Names are checked against welcome.js by a test.</summary>
public sealed record StreamLimitNoticeDto(
    [property: JsonPropertyName("show")] bool Show,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("button")] string Button,
    [property: JsonPropertyName("watchersTitle")] string WatchersTitle,
    [property: JsonPropertyName("watchers")] IReadOnlyList<WatcherDto> Watchers,
    [property: JsonPropertyName("tone")] string Tone = "")
{
    /// <summary>"Nothing to show".</summary>
    public static StreamLimitNoticeDto None { get; } = new(false, string.Empty, string.Empty, string.Empty, string.Empty, []);
}

/// <summary>
/// In-memory hand-over between the stream limit service (decides) and the web client (shows). Also remembers which devices
/// run our script (they poll every few seconds): those get the styled screen, all other clients the plain pop-up message.
/// Nothing is saved to disk; a restart simply forgets pending notices.
/// </summary>
public sealed class StreamLimitNoticeStore
{
    /// <summary>A device counts as "has the script" when it asked for a notice this recently (the script asks every 3 s).</summary>
    public static readonly TimeSpan PollWindow = TimeSpan.FromSeconds(20);

    /// <summary>A notice that is not picked up within this time is dropped (the viewer is long gone).</summary>
    public static readonly TimeSpan NoticeTtl = TimeSpan.FromMinutes(2);

    private readonly ConcurrentDictionary<string, StreamLimitNotice> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastPoll = new(StringComparer.Ordinal);

    /// <summary>Key of a viewer: user + device, so two users on one device or one user on two devices never mix.</summary>
    public static string Key(Guid userId, string? deviceId) => userId.ToString("N") + "|" + (deviceId ?? string.Empty);

    /// <summary>The device just asked for a notice: it runs the script.</summary>
    public void NotePoll(string key, DateTimeOffset now)
    {
        _lastPoll[key] = now;
        Prune(now);
    }

    /// <summary>True when this device runs the script (asked recently).</summary>
    public bool IsPolling(string key, DateTimeOffset now) =>
        _lastPoll.TryGetValue(key, out var at) && now - at <= PollWindow;

    /// <summary>Stores a notice for the device (replaces an older one).</summary>
    public void Post(string key, StreamLimitNotice notice) => _pending[key] = notice;

    /// <summary>Takes (and removes) the notice of the device, if there is a fresh one.</summary>
    public StreamLimitNotice? Take(string key, DateTimeOffset now) =>
        _pending.TryRemove(key, out var notice) && now - notice.Created <= NoticeTtl ? notice : null;

    private void Prune(DateTimeOffset now)
    {
        // Keeps the tables small: forget devices that have not asked for a long time and notices nobody collected.
        foreach (var kv in _lastPoll)
        {
            if (now - kv.Value > TimeSpan.FromHours(1))
            {
                _lastPoll.TryRemove(kv.Key, out _);
            }
        }

        foreach (var kv in _pending)
        {
            if (now - kv.Value.Created > NoticeTtl)
            {
                _pending.TryRemove(kv.Key, out _);
            }
        }
    }
}

/// <summary>Builds the texts of the "we are full" screen (styled for the web client, plain for other apps).</summary>
public static class StreamLimitNoticeBuilder
{
    /// <summary>The (header, markup text) pair; custom text from the settings wins over the built-in one.</summary>
    public static (string Header, string Text) Texts(StreamLimitNotice notice, PluginConfiguration config, string? culture)
    {
        ArgumentNullException.ThrowIfNull(notice);
        ArgumentNullException.ThrowIfNull(config);

        var header = string.IsNullOrWhiteSpace(config.StreamLimitMessageHeader)
            ? Strings.Get(Strings.StreamLimitMessageHeader, culture)
            : config.StreamLimitMessageHeader;
        var showList = config.StreamLimitShowWatchers && notice.Watchers.Count > 0;
        var text = string.IsNullOrWhiteSpace(config.StreamLimitMessageText)
            ? Strings.Get(showList ? Strings.StreamLimitMessageText : Strings.StreamLimitMessageTextNoList, culture)
            : config.StreamLimitMessageText;

        return (header, text.Replace("{limit}", notice.Limit.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
    }

    /// <summary>Answer for the web client script (language = language of that web client).</summary>
    public static StreamLimitNoticeDto ForWeb(StreamLimitNotice notice, PluginConfiguration config, string? lang)
    {
        var (header, text) = Texts(notice, config, lang);
        var watchers = config.StreamLimitShowWatchers
            ? notice.Watchers.Select(w => new WatcherDto(w.Name, w.Title, w.Device)).ToList()
            : [];
        return new StreamLimitNoticeDto(
            true,
            header,
            text,
            Strings.Get(Strings.StreamLimitButton, lang),
            Strings.Get(Strings.StreamLimitWatching, lang),
            watchers);
    }

    /// <summary>Plain text for clients that only show a simple message (native apps, other clients).</summary>
    public static (string Header, string Text) ForPlain(StreamLimitNotice notice, PluginConfiguration config, string? culture)
    {
        var (header, text) = Texts(notice, config, culture);
        var plain = new StringBuilder(WelcomeMarkup.ToPlainText(text));
        if (config.StreamLimitShowWatchers && notice.Watchers.Count > 0)
        {
            plain.Append("\n\n").Append(Strings.Get(Strings.StreamLimitWatching, culture)).Append(':');
            foreach (var w in notice.Watchers)
            {
                plain.Append("\n\u2022 ").Append(w.Name);
                if (!string.IsNullOrWhiteSpace(w.Title))
                {
                    plain.Append(" \u2014 ").Append(w.Title);
                }
            }
        }

        return (header, plain.ToString());
    }
}
