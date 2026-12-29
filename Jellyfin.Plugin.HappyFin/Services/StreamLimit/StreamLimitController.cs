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
/// API of the stream limit: the live overview for admins.
/// </summary>
[ApiController]
[Route("HappyFin/StreamLimit")]
public class StreamLimitController : ControllerBase
{
    private readonly StreamLimitService _service;
    private readonly Bandwidth.BandwidthService _bandwidth;

    /// <summary>Created by ASP.NET.</summary>
    public StreamLimitController(StreamLimitService service, Bandwidth.BandwidthService bandwidth)
    {
        _service = service;
        _bandwidth = bandwidth;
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

    /// <summary>How much of the shared bandwidth is in use (admins only).</summary>
    [HttpGet("Bandwidth")]
    [Authorize(Policy = Policies.RequiresElevation)]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<Bandwidth.BandwidthDto> GetBandwidth()
    {
        Response.Headers.CacheControl = "no-store";
        return _bandwidth.GetSnapshot();
    }
}
