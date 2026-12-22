using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Announcement;

/// <summary>
/// Feature 3: a message from the admin to everyone who is online ("the server restarts soon", with a reason).
/// This only SENDS A MESSAGE. It never restarts or stops anything itself.
///
/// Delivery: devices that run our web script pick it up within a few seconds (they ask for notices; also a device that
/// opens the page later during the announcement). Other clients that can be controlled get a plain pop-up message once.
/// Everything is in memory: after a server restart the announcement is simply gone, which is what you want.
/// </summary>
public sealed class AnnouncementService
{
    private const int MaxMinutes = 24 * 60;
    private const int MaxReason = 300;
    private const int MaxTitle = 100;
    private const int MaxText = 1000;
    private static readonly TimeSpan Linger = TimeSpan.FromMinutes(15);   // stays visible for late arrivals this long after the time

    private readonly ISessionManager _sessionManager;
    private readonly ILogger<AnnouncementService> _logger;
    private readonly StreamLimitNoticeStore _notices;
    private readonly Func<string?> _getCulture;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _lock = new();
    private AnnouncementInfo? _current;
    private readonly HashSet<string> _delivered = new(StringComparer.Ordinal);

    /// <summary>Created by dependency injection.</summary>
    public AnnouncementService(
        ISessionManager sessionManager,
        ILogger<AnnouncementService> logger,
        IServerConfigurationManager serverConfiguration,
        StreamLimitNoticeStore notices)
        : this(sessionManager, logger, notices, () => serverConfiguration.Configuration.UICulture, () => DateTimeOffset.UtcNow)
    {
    }

    internal AnnouncementService(
        ISessionManager sessionManager,
        ILogger<AnnouncementService> logger,
        StreamLimitNoticeStore notices,
        Func<string?> getCulture,
        Func<DateTimeOffset> now)
    {
        _sessionManager = sessionManager;
        _logger = logger;
        _notices = notices;
        _getCulture = getCulture;
        _now = now;
    }

    /// <summary>Turns what the admin typed into an announcement (or an error message).</summary>
    public AnnouncementInfo? TryCreate(AnnouncementRequest request, out string error)
    {
        ArgumentNullException.ThrowIfNull(request);
        error = string.Empty;

        if (!Enum.TryParse<AnnouncementKind>(request.Kind, ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
        {
            error = "Unknown kind.";
            return null;
        }

        var reason = (request.Reason ?? string.Empty).Trim();
        var title = (request.Title ?? string.Empty).Trim();
        var text = (request.Text ?? string.Empty).Trim();
        if (reason.Length > MaxReason || title.Length > MaxTitle || text.Length > MaxText)
        {
            error = "Text too long.";
            return null;
        }

        if (kind == AnnouncementKind.Custom && (title.Length == 0 || text.Length == 0))
        {
            error = "A custom message needs a title and a text.";
            return null;
        }

        if (request.Minutes is < 0 or > MaxMinutes)
        {
            error = "Minutes must be between 0 and 1440.";
            return null;
        }

        var now = _now();
        DateTimeOffset? target = request.Minutes is { } m ? now.AddMinutes(m) : null;
        return new AnnouncementInfo(Guid.NewGuid(), kind, reason, title, text, now, target, (target ?? now) + Linger);
    }

    /// <summary>
    /// Makes the announcement active and pushes it to the clients that cannot poll. <paramref name="senderKey"/> is the
    /// device of the admin who sends it: that device does not get a pop-up for its own message.
    /// </summary>
    public async Task<AnnouncementSendResult> SendAsync(AnnouncementRequest request, CancellationToken cancellationToken, string? senderKey = null)
    {
        var info = TryCreate(request, out var error);
        if (info is null)
        {
            return new AnnouncementSendResult(false, error, 0, 0);
        }

        lock (_lock)
        {
            _current = info;
            _delivered.Clear();
            if (senderKey is not null)
            {
                _delivered.Add(senderKey);
            }
        }

        var now = _now();
        var (header, text) = AnnouncementTexts.ForPlain(info, _getCulture(), now);
        var web = 0;
        var native = 0;
        foreach (var session in _sessionManager.Sessions.ToList())
        {
            if (session.UserId == Guid.Empty || !session.SupportsRemoteControl)
            {
                continue;
            }

            var key = StreamLimitNoticeStore.Key(session.UserId, session.DeviceId);
            if (key == senderKey)
            {
                continue;
            }

            if (_notices.IsPolling(key, now))
            {
                web++;   // picks it up itself within a few seconds, in its own language
                continue;
            }

            try
            {
                await _sessionManager.SendMessageCommand(
                    session.Id,
                    session.Id,
                    new MessageCommand { Header = header, Text = text, TimeoutMs = 60_000 },
                    cancellationToken).ConfigureAwait(false);
                lock (_lock)
                {
                    _delivered.Add(key);
                }

                native++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Announcement: could not send to {Client} ({Device}).", session.Client, session.DeviceName);
            }
        }

        _logger.LogInformation(
            "Announcement sent ({Kind}): {Web} web devices will show it, {Native} other clients got a pop-up.",
            info.Kind,
            web,
            native);
        return new AnnouncementSendResult(true, string.Empty, web, native);
    }

    /// <summary>The active announcement for this device, once (null if none, expired or already delivered).</summary>
    public AnnouncementInfo? TakeFor(string key, DateTimeOffset now)
    {
        lock (_lock)
        {
            if (_current is null || _current.Expires <= now)
            {
                return null;
            }

            return _delivered.Add(key) ? _current : null;
        }
    }

    /// <summary>Withdraws the announcement (devices that did not show it yet will not show it).</summary>
    public bool Clear()
    {
        lock (_lock)
        {
            var had = _current is not null;
            _current = null;
            _delivered.Clear();
            return had;
        }
    }

    /// <summary>State for the settings page.</summary>
    public AnnouncementStatus GetStatus()
    {
        var now = _now();
        lock (_lock)
        {
            if (_current is null || _current.Expires <= now)
            {
                return new AnnouncementStatus(false, string.Empty, string.Empty, 0, 0);
            }

            var left = _current.Target is { } t ? Math.Max(0, (int)Math.Ceiling((t - now).TotalMinutes)) : -1;
            return new AnnouncementStatus(true, _current.Kind.ToString().ToLowerInvariant(), _current.Reason, left, _delivered.Count);
        }
    }
}
