using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Bandwidth;

/// <summary>
/// Sits in front of Jellyfin's own "PlaybackInfo" request, the moment a player asks how to play something, and lowers
/// the maximum bitrate there. No user settings are changed. Any error leaves the request as it was.
/// </summary>
public sealed class BandwidthFilter : IAsyncActionFilter
{
    // LET OP: aanpassen aan 12.4 (MediaInfoController.GetPostedPlaybackInfo, its "maxStreamingBitrate" argument, claim names).
    private const string Controller = "MediaInfo";
    private const string Action = "GetPostedPlaybackInfo";
    private const string Argument = "maxStreamingBitrate";
    private const string BodyArgument = "playbackInfoDto";

    private readonly BandwidthService _service;
    private readonly ISessionManager _sessionManager;
    private readonly ILogger<BandwidthFilter> _logger;
    private readonly IServerConfigurationManager _server;

    /// <summary>Created by dependency injection.</summary>
    public BandwidthFilter(BandwidthService service, ISessionManager sessionManager, ILogger<BandwidthFilter> logger, IServerConfigurationManager server)
    {
        _server = server;
        _service = service;
        _sessionManager = sessionManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        if (context.ActionDescriptor is ControllerActionDescriptor { ControllerName: Controller, ActionName: Action })
        {
            try
            {
                Apply(context);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Shared bandwidth: could not check this playback request; it goes through unchanged.");
            }

            if (context.Result is not null)
            {
                return;   // refused
            }
        }

        await next().ConfigureAwait(false);
    }

    private void Apply(ActionExecutingContext context)
    {
        var user = context.HttpContext.User;
        if (!Guid.TryParse(user.FindFirst("Jellyfin-UserId")?.Value, out var userId))
        {
            return;
        }

        var deviceId = user.FindFirst("Jellyfin-DeviceId")?.Value ?? string.Empty;
        context.ActionArguments.TryGetValue(Argument, out var query);
        context.ActionArguments.TryGetValue(BodyArgument, out var body);
        var requested = query as int? ?? body?.GetType().GetProperty("MaxStreamingBitrate")?.GetValue(body) as int?;

        var grant = _service.Request(userId, deviceId, context.HttpContext.Connection.RemoteIpAddress?.ToString(), requested);
        if (grant is null)
        {
            return;
        }

        if (!grant.Refused)
        {
            context.ActionArguments[Argument] = grant.BitsPerSecond;   // the query value wins over the body in Jellyfin
            return;
        }

        context.Result = new ObjectResult(new PlaybackInfoResponse { ErrorCode = PlaybackErrorCode.RateLimitExceeded });
        Tell(userId, deviceId);
    }

    private void Tell(Guid userId, string deviceId)
    {
        var session = _sessionManager.Sessions.FirstOrDefault(s => s.UserId == userId && s.DeviceId == deviceId);
        if (session is { SupportsRemoteControl: true })
        {
            var dutch = _server.Configuration.UICulture?.StartsWith("nl", StringComparison.OrdinalIgnoreCase) == true;
            _ = _sessionManager.SendMessageCommand(
                session.Id,
                session.Id,
                new MessageCommand
                {
                    Header = dutch ? "Even vol" : "Full right now",
                    Text = dutch ? "Alle bandbreedte is in gebruik. Probeer het straks nog eens." : "All bandwidth is in use. Please try again later.",
                    TimeoutMs = 15_000,
                },
                CancellationToken.None);
        }
    }
}
