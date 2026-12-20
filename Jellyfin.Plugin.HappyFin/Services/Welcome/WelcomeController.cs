using System.Net.Mime;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>
/// API for the welcome screen: the script that draws it, "should I show it?" and "I closed it".
/// Every call that touches user data needs a logged-in user; the user id always comes from the
/// login token, never from the request, so nobody can read or change another user's state.
/// </summary>
[ApiController]
[Route("HappyFin/Welcome")]
public class WelcomeController : ControllerBase
{
    private const string UserIdClaim = "Jellyfin-UserId";   // LET OP: aanpassen aan 12.4 (claim name used by Jellyfin.Api)

    private static readonly Lazy<string> Script = new(LoadScript);

    private readonly WelcomeService _welcome;
    private readonly IUserManager _userManager;

    /// <summary>Created by ASP.NET.</summary>
    public WelcomeController(WelcomeService welcome, IUserManager userManager)
    {
        _welcome = welcome;
        _userManager = userManager;
    }

    /// <summary>The script that shows the welcome screen. Contains no data and no secrets.</summary>
    [HttpGet("client.js")]
    [AllowAnonymous]
    [Produces("application/javascript")]
    public ActionResult GetScript()
    {
        // No caching: a plugin update must reach the browsers immediately.
        Response.Headers.CacheControl = "no-cache";
        return Content(Script.Value, "application/javascript; charset=utf-8");
    }

    /// <summary>Should the logged-in user see the welcome screen? <paramref name="lang"/> = language of the web client.</summary>
    [HttpGet]
    [Authorize]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<WelcomeDecision> Get([FromQuery] string? lang = null)
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized();
        }

        var name = _userManager.GetUserById(userId)?.Username;
        Response.Headers.CacheControl = "no-store";
        return _welcome.Evaluate(userId, name, lang is { Length: <= 16 } ? lang : null);
    }

    /// <summary>The logged-in user closed the welcome screen.</summary>
    [HttpPost("Dismiss")]
    [Authorize]
    public ActionResult Dismiss()
    {
        if (!TryGetUserId(out var userId))
        {
            return Unauthorized();
        }

        _welcome.Dismiss(userId);
        return NoContent();
    }

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirst(UserIdClaim)?.Value, out userId) && userId != Guid.Empty;

    private static string LoadScript()
    {
        var assembly = typeof(WelcomeController).Assembly;
        var name = $"{typeof(WelcomeController).Namespace}.welcome.js";
        using var stream = assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource {name} not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
