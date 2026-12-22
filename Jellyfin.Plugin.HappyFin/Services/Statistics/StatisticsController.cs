using System.Net.Mime;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HappyFin.Services.Statistics;

/// <summary>Statistics for the settings page. Admins only: it contains names and watching habits.</summary>
[ApiController]
[Route("HappyFin/Statistics")]
[Authorize(Policy = Policies.RequiresElevation)]
public class StatisticsController : ControllerBase
{
    private readonly StatisticsService _service;

    /// <summary>Created by ASP.NET.</summary>
    public StatisticsController(StatisticsService service) => _service = service;

    /// <summary>The current numbers and the history.</summary>
    [HttpGet]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<StatisticsDto> Get([FromQuery] int days = 14)
    {
        Response.Headers.CacheControl = "no-store";
        return _service.GetSnapshot(days);
    }

    /// <summary>Deletes all history (the numbers start again from zero).</summary>
    [HttpDelete]
    public ActionResult Reset()
    {
        _service.Reset();
        return NoContent();
    }
}
