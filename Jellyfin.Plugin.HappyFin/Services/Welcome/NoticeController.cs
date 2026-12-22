using System.Net.Mime;
using Jellyfin.Plugin.HappyFin.Services.Announcement;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Jellyfin.Plugin.HappyFin.Services.Subscriptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>
/// The one thing the web client script asks every few seconds: "is there a message for this device?". That is either the
/// stream limit's "we are full" screen or a server announcement. The user and device come from the login token, never from
/// the request, so nobody can read another viewer's notice.
/// </summary>
[ApiController]
[Route("HappyFin/Notice")]
public class NoticeController : ControllerBase
{
    private const string UserIdClaim = "Jellyfin-UserId";       // LET OP: aanpassen aan 12.4 (claim names used by Jellyfin.Api)
    private const string DeviceIdClaim = "Jellyfin-DeviceId";

    private readonly StreamLimitNoticeStore _notices;
    private readonly AnnouncementService _announcements;

    private readonly SubscriptionService _subscriptions;

    /// <summary>Created by ASP.NET.</summary>
    public NoticeController(StreamLimitNoticeStore notices, AnnouncementService announcements, SubscriptionService subscriptions)
    {
        _subscriptions = subscriptions;
        _notices = notices;
        _announcements = announcements;
    }

    /// <summary>
    /// Asked every few seconds by the web client script. It also tells the server "this device can show the styled screen".
    /// Each message is handed over once.
    /// </summary>
    [HttpGet]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<StreamLimitNoticeDto> Get([FromQuery] string? lang = null)
    {
        if (!Guid.TryParse(User.FindFirst(UserIdClaim)?.Value, out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";
        var language = lang is { Length: <= 16 } ? lang : null;
        var key = StreamLimitNoticeStore.Key(userId, User.FindFirst(DeviceIdClaim)?.Value);
        var now = DateTimeOffset.UtcNow;
        _notices.NotePoll(key, now);

        var config = Plugin.Instance?.Configuration;
        if (config is null)
        {
            return StreamLimitNoticeDto.None;
        }

        var limit = _notices.Take(key, now);
        if (limit is not null)
        {
            return StreamLimitNoticeBuilder.ForWeb(limit, config, language);
        }

        if (_subscriptions.NoticeFor(userId, key, language) is { } subscription)
        {
            return subscription;
        }

        var announcement = config.AnnouncementsEnabled ? _announcements.TakeFor(key, now) : null;
        return announcement is null ? StreamLimitNoticeDto.None : AnnouncementTexts.ForWeb(announcement, language, now);
    }
}
