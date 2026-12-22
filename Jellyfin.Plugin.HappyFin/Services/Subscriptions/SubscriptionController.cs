using System.Net.Mime;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HappyFin.Services.Subscriptions;

/// <summary>Admin API for end dates and streaming limits. Everything here needs an administrator.</summary>
[ApiController]
[Route("HappyFin/Subscriptions")]
[Authorize(Policy = Policies.RequiresElevation)]
public class SubscriptionController : ControllerBase
{
    private readonly SubscriptionService _service;

    /// <summary>Created by ASP.NET.</summary>
    public SubscriptionController(SubscriptionService service) => _service = service;

    /// <summary>All accounts with their end date and streaming limit.</summary>
    [HttpGet]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<SubscriptionsDto> Get()
    {
        Response.Headers.CacheControl = "no-store";
        return _service.GetSnapshot();
    }

    /// <summary>Add a period, set an exact end or remove the end date.</summary>
    [HttpPost("{userId:guid}")]
    public async Task<ActionResult> SetEnd([FromRoute] Guid userId, [FromBody] SubscriptionRequest request)
    {
        var error = await _service.SetEndAsync(userId, request).ConfigureAwait(false);
        return error is null ? NoContent() : BadRequest(error);
    }

    /// <summary>Set the streaming limit in Mbit/s (0 = none).</summary>
    [HttpPost("{userId:guid}/Bitrate")]
    public async Task<ActionResult> SetBitrate([FromRoute] Guid userId, [FromBody] BitrateRequest request)
    {
        var error = await _service.SetBitrateAsync(userId, request.Mbps).ConfigureAwait(false);
        return error is null ? NoContent() : BadRequest(error);
    }
}
