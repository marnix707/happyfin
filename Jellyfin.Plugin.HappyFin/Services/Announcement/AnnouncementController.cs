using System.Net.Mime;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HappyFin.Services.Announcement;

/// <summary>Admin API for server announcements. Everything here needs an administrator.</summary>
[ApiController]
[Route("HappyFin/Announcement")]
[Authorize(Policy = Policies.RequiresElevation)]
public class AnnouncementController : ControllerBase
{
    private readonly AnnouncementService _service;

    /// <summary>Created by ASP.NET.</summary>
    public AnnouncementController(AnnouncementService service) => _service = service;

    /// <summary>Sends the announcement to everyone who is online (and to everyone who opens the web client in the next minutes).</summary>
    [HttpPost]
    [Produces(MediaTypeNames.Application.Json)]
    public async Task<ActionResult<AnnouncementSendResult>> Send([FromBody] AnnouncementRequest request, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.Configuration.AnnouncementsEnabled == false)
        {
            return Conflict(new AnnouncementSendResult(false, "Announcements are switched off in the settings.", 0, 0));
        }

        // The sender's own device does not get a pop-up for the message it just sent.
        string? senderKey = Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var userId)
            ? StreamLimit.StreamLimitNoticeStore.Key(userId, User.FindFirst("Jellyfin-DeviceId")?.Value)
            : null;
        var result = await _service.SendAsync(request, cancellationToken, senderKey).ConfigureAwait(false);
        return result.Ok ? result : BadRequest(result);
    }

    /// <summary>Builds the screen exactly as a viewer would see it, without sending anything (for the Preview button).</summary>
    [HttpPost("Preview")]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<StreamLimit.StreamLimitNoticeDto> Preview([FromBody] AnnouncementRequest request, [FromQuery] string? lang = null)
    {
        var info = _service.TryCreate(request, out var error);
        if (info is null)
        {
            return BadRequest(error);
        }

        return AnnouncementTexts.ForWeb(info, lang is { Length: <= 16 } ? lang : null, DateTimeOffset.UtcNow);
    }

    /// <summary>Withdraws the active announcement.</summary>
    [HttpDelete]
    public ActionResult Clear()
    {
        _service.Clear();
        return NoContent();
    }

    /// <summary>Is an announcement active, and how many devices have seen it.</summary>
    [HttpGet]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<AnnouncementStatus> Status()
    {
        Response.Headers.CacheControl = "no-store";
        return _service.GetStatus();
    }
}
