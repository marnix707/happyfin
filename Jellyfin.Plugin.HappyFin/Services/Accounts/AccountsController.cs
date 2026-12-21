using System.Net.Mime;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.HappyFin.Services.Accounts;

/// <summary>The accounts report for the settings page. Admins only: it contains user names and IP addresses.</summary>
[ApiController]
[Route("HappyFin/Accounts")]
[Authorize(Policy = Policies.RequiresElevation)]
public class AccountsController : ControllerBase
{
    private readonly AccountsService _service;

    /// <summary>Created by ASP.NET.</summary>
    public AccountsController(AccountsService service) => _service = service;

    /// <summary>Accounts that look shared, and accounts that have not been used for a long time.</summary>
    [HttpGet]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<AccountsDto> Get()
    {
        Response.Headers.CacheControl = "no-store";
        return _service.GetSnapshot();
    }

    /// <summary>Deletes the remembered addresses (the sharing history starts again).</summary>
    [HttpDelete("Sharing")]
    public ActionResult ResetSharing()
    {
        _service.Reset();
        return NoContent();
    }
}
