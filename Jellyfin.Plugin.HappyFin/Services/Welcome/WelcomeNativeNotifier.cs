using Jellyfin.Plugin.HappyFin.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Welcome;

/// <summary>
/// Shows the welcome message in native apps that do not run the web client (Streamyfin, ...): when such an app connects,
/// it gets the message as a plain-text "DisplayMessage" command, which the app shows as a system dialog with an OK button.
///
/// Which apps: the client names in the setting <c>WelcomeNativeClients</c> (default <c>Streamyfin</c>; matched as a
/// case-insensitive part of the client name). Not every app shows such a message, so only apps that are known to do so
/// should be listed. The same visibility rules as the web screen apply (off / new users / everyone / always).
///
/// Brakes: never while something is playing; a short pause per session so quick reconnects cannot send it twice;
/// in "always" mode at most once per 30 minutes per session; nothing is remembered as read when sending fails.
/// </summary>
public sealed class WelcomeNativeNotifier : IHostedService, IDisposable
{
    private static readonly TimeSpan OnceCooldown = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan AlwaysCooldown = TimeSpan.FromMinutes(30);

    private readonly ISessionManager _sessionManager;
    private readonly WelcomeService _welcome;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<DateTime> _utcNow;
    private readonly ILogger<WelcomeNativeNotifier> _logger;
    private readonly Dictionary<string, DateTime> _lastSent = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private bool _subscribed;

    /// <summary>Created by dependency injection.</summary>
    public WelcomeNativeNotifier(ISessionManager sessionManager, WelcomeService welcome, ILogger<WelcomeNativeNotifier> logger)
        : this(sessionManager, welcome, () => Plugin.Instance?.Configuration, () => DateTime.UtcNow, logger)
    {
    }

    internal WelcomeNativeNotifier(
        ISessionManager sessionManager,
        WelcomeService welcome,
        Func<PluginConfiguration?> getConfig,
        Func<DateTime> utcNow,
        ILogger<WelcomeNativeNotifier> logger)
    {
        _sessionManager = sessionManager;
        _welcome = welcome;
        _getConfig = getConfig;
        _utcNow = utcNow;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        // Subscribe here, not in a background loop: events right after startup must not be missed.
        // Two events, because an app opens its websocket and reports its capabilities at the same time and
        // in no fixed order: the message can only be sent once BOTH have happened, whichever comes last.
        _sessionManager.SessionControllerConnected += OnSessionEvent;
        _sessionManager.CapabilitiesChanged += OnSessionEvent;
        _subscribed = true;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        Unsubscribe();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => Unsubscribe();

    private void Unsubscribe()
    {
        if (_subscribed)
        {
            _sessionManager.SessionControllerConnected -= OnSessionEvent;
            _sessionManager.CapabilitiesChanged -= OnSessionEvent;
            _subscribed = false;
        }
    }

    private void OnSessionEvent(object? sender, SessionEventArgs e)
    {
        // Fire and forget, but never let an exception escape into Jellyfin's event handling.
        _ = Task.Run(async () =>
        {
            try
            {
                await HandleAsync(e.SessionInfo, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Welcome message: sending to a native app failed.");
            }
        });
    }

    /// <summary>Decides and, if needed, sends. Returns true when a message was sent.</summary>
    internal async Task<bool> HandleAsync(SessionInfo session, CancellationToken cancellationToken)
    {
        var config = _getConfig();
        if (config is null || WelcomeModes.Of(config) == WelcomeMode.Off || !IsListedClient(config, session.Client))
        {
            return false;
        }

        // Not while watching something, not for unauthenticated sessions, not when the app cannot be controlled.
        if (session.UserId == Guid.Empty || session.NowPlayingItem is not null || !session.SupportsRemoteControl)
        {
            return false;
        }

        var now = _utcNow();
        var cooldown = WelcomeModes.Of(config) == WelcomeMode.Always ? AlwaysCooldown : OnceCooldown;
        lock (_lock)
        {
            if (_lastSent.TryGetValue(session.Id, out var last) && now - last < cooldown)
            {
                return false;
            }

            _lastSent[session.Id] = now;   // claimed before sending: a second event at the same moment finds it taken
            if (_lastSent.Count > 500)
            {
                foreach (var old in _lastSent.Where(p => now - p.Value > TimeSpan.FromDays(1)).Select(p => p.Key).ToList())
                {
                    _lastSent.Remove(old);
                }
            }
        }

        var decision = _welcome.Evaluate(session.UserId, session.UserName, language: null);
        if (!decision.Show)
        {
            lock (_lock)
            {
                _lastSent.Remove(session.Id);
            }

            return false;
        }

        try
        {
            await _sessionManager.SendMessageCommand(
                session.Id,
                session.Id,
                new MessageCommand { Header = decision.Title, Text = WelcomeMarkup.ToPlainText(decision.Text) },
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            lock (_lock)
            {
                _lastSent.Remove(session.Id);   // nothing was shown: try again at the next connect
            }

            throw;
        }

        // The app shows the message with its own OK button and reports nothing back, so "sent" counts as "seen".
        _welcome.Dismiss(session.UserId);
        _logger.LogInformation(
            "Welcome message sent to user {User} in {Client} ({Device}).", session.UserName, session.Client, session.DeviceName);
        return true;
    }

    private static bool IsListedClient(PluginConfiguration config, string? client)
    {
        if (string.IsNullOrWhiteSpace(client) || string.IsNullOrWhiteSpace(config.WelcomeNativeClients))
        {
            return false;
        }

        return config.WelcomeNativeClients
            .Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(name => name.Length > 0 && client.Contains(name, StringComparison.OrdinalIgnoreCase));
    }
}
