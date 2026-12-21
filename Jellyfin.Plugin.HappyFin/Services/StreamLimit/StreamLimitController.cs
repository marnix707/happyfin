using System.Net.Mime;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HappyFin.Services.StreamLimit;

/// <summary>JSON row of the live overview on the settings page.</summary>
public sealed record WatchingRow(
    [property: System.Text.Json.Serialization.JsonPropertyName("user")] string User,
    [property: System.Text.Json.Serialization.JsonPropertyName("title")] string Title,
    [property: System.Text.Json.Serialization.JsonPropertyName("client")] string Client,
    [property: System.Text.Json.Serialization.JsonPropertyName("device")] string Device,
    [property: System.Text.Json.Serialization.JsonPropertyName("ip")] string Ip,
    [property: System.Text.Json.Serialization.JsonPropertyName("external")] bool External,
    [property: System.Text.Json.Serialization.JsonPropertyName("controllable")] bool Controllable);

/// <summary>JSON answer of the live overview.</summary>
public sealed record WatchingSnapshot(
    [property: System.Text.Json.Serialization.JsonPropertyName("enabled")] bool Enabled,
    [property: System.Text.Json.Serialization.JsonPropertyName("limit")] int Limit,
    [property: System.Text.Json.Serialization.JsonPropertyName("external")] int External,
    [property: System.Text.Json.Serialization.JsonPropertyName("rows")] IReadOnlyList<WatchingRow> Rows);

/// <summary>
/// API of the stream limit: the "we are full" notice for the logged-in viewer's device, and the live overview for admins.
/// The user and device always come from the login token, never from the request.
/// </summary>
[ApiController]
[Route("HappyFin/StreamLimit")]
public class StreamLimitController : ControllerBase
{
    private const string UserIdClaim = "Jellyfin-UserId";       // LET OP: aanpassen aan 12.4 (claim names used by Jellyfin.Api)
    private const string DeviceIdClaim = "Jellyfin-DeviceId";

    private readonly StreamLimitNoticeStore _notices;
    private readonly StreamLimitService _service;

    /// <summary>Created by ASP.NET.</summary>
    public StreamLimitController(StreamLimitNoticeStore notices, StreamLimitService service)
    {
        _notices = notices;
        _service = service;
    }

    /// <summary>
    /// Asked every few seconds by the web client script. Also tells the server "this device can show the styled screen".
    /// Returns the notice (once) when this viewer was just turned away.
    /// </summary>
    [HttpGet("Notice")]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<StreamLimitNoticeDto> GetNotice([FromQuery] string? lang = null)
    {
        if (!Guid.TryParse(User.FindFirst(UserIdClaim)?.Value, out var userId) || userId == Guid.Empty)
        {
            return Unauthorized();
        }

        Response.Headers.CacheControl = "no-store";
        var key = StreamLimitNoticeStore.Key(userId, User.FindFirst(DeviceIdClaim)?.Value);
        var now = DateTimeOffset.UtcNow;
        _notices.NotePoll(key, now);

        var notice = _notices.Take(key, now);
        var config = Plugin.Instance?.Configuration;
        if (notice is null || config is null)
        {
            return StreamLimitNoticeDto.None;
        }

        return StreamLimitNoticeBuilder.ForWeb(notice, config, lang is { Length: <= 16 } ? lang : null);
    }

    /// <summary>Who is watching right now, as the plugin sees it (admins only). Handy to check IPs and the extern/lokaal decision.</summary>
    [HttpGet("Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<WatchingSnapshot> GetStatus()
    {
        Response.Headers.CacheControl = "no-store";
        return _service.GetSnapshot();
    }
}
