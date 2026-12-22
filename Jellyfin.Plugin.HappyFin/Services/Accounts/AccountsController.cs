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
    private readonly PasswordWatchService _passwords;

    /// <summary>Created by ASP.NET.</summary>
    public AccountsController(AccountsService service, PasswordWatchService passwords)
    {
        _service = service;
        _passwords = passwords;
    }

    /// <summary>Accounts that look shared, and accounts that have not been used for a long time.</summary>
    [HttpGet]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<AccountsDto> Get()
    {
        Response.Headers.CacheControl = "no-store";
        return _service.GetSnapshot();
    }

    /// <summary>Which accounts have not changed their password yet, and how long they have left.</summary>
    [HttpGet("Passwords")]
    [Produces(MediaTypeNames.Application.Json)]
    public ActionResult<PasswordDto> GetPasswords()
    {
        Response.Headers.CacheControl = "no-store";
        return _passwords.GetSnapshot();
    }

    /// <summary>The admin knows this account already changed its password: never delete it for that.</summary>
    [HttpPost("Passwords/{userId:guid}/Changed")]
    public ActionResult MarkPasswordChanged([FromRoute] Guid userId) => _passwords.MarkChanged(userId) ? NoContent() : NotFound();

    /// <summary>Deletes the remembered addresses (the sharing history starts again).</summary>
    [HttpDelete("Sharing")]
    public ActionResult ResetSharing()
    {
        _service.Reset();
        return NoContent();
    }
}
