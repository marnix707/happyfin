using System.Net.Mime;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HappyFin.Services.Donate;

/// <summary>Savings goal: every logged-in user may look; only admins note gifts.</summary>
[ApiController]
[Route("HappyFin/Donate")]
[Authorize]
public class DonateController : ControllerBase
{
    private readonly DonateService _service;

    /// <summary>Created by ASP.NET.</summary>
    public DonateController(DonateService service) => _service = service;

    /// <summary>Progress and payment link.</summary>
    [HttpGet]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<DonateDto> Get([FromQuery] string? lang)
    {
        Response.Headers.CacheControl = "no-store";
        // LET OP: aanpassen aan 12.4 (claim name of the logged-in user).
        _ = Guid.TryParse(User.FindFirst("Jellyfin-UserId")?.Value, out var userId);
        return _service.View(lang, userId);
    }

    /// <summary>All gifts (admins only).</summary>
    [HttpGet("Gifts")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<IReadOnlyList<Gift>> Gifts()
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(_service.Gifts());
    }

    /// <summary>Note a gift (admins only).</summary>
    [HttpPost("Gifts")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Add([FromBody] GiftRequest request)
    {
        var error = _service.Add(request);
        return error is null ? NoContent() : BadRequest(error);
    }

    /// <summary>Remove a gift (admins only).</summary>
    [HttpDelete("Gifts/{id}")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult Remove([FromRoute] string id) => _service.Remove(id) ? NoContent() : NotFound();
}
