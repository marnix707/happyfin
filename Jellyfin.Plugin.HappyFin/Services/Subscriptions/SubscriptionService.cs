using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Subscriptions;

/// <summary>
/// Feature 6: access for a limited time ("subscriptions") and a per-user streaming limit.
///
/// When the end date of an account passes, its access is taken away: either "access" (the account can still log in, sees
/// the message, but has no libraries and cannot play) or "disable" (the account cannot log in at all). Extending the date,
/// removing it or switching the feature off gives the old rights back.
///
/// Brakes: nothing happens to an account without an end date; administrators are never blocked; the old rights are saved to
/// disk BEFORE anything is changed (if saving fails, nothing is changed); only what we changed is put back; nothing is deleted.
/// </summary>
public sealed class SubscriptionService : BackgroundService
{
    /// <summary>The "block" variant that keeps the login working.</summary>
    public const string ActionAccess = "access";

    /// <summary>The "block" variant that disables the account.</summary>
    public const string ActionDisable = "disable";

    /// <summary>How often end dates are checked.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan EndedRepeat = TimeSpan.FromHours(12);
    private static readonly TimeSpan SoonRepeat = TimeSpan.FromHours(24);

    private readonly ISessionManager _sessionManager;
    private readonly ILogger<SubscriptionService> _logger;
    private readonly IAccountPolicies _accounts;
    private readonly SubscriptionStore _store;
    private readonly StreamLimitNoticeStore _notices;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<string?> _getCulture;
    private readonly Func<DateTimeOffset> _now;

    // One change at a time (timer and settings page), and it guards the store.
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Who saw which message when (memory only): key = user|device.
    private readonly Dictionary<string, DateTimeOffset> _shown = new(StringComparer.Ordinal);

    // Sessions that got a first look; a pop-up only follows a round later, so a web client had time to ask for itself.
    private readonly HashSet<string> _waiting = new(StringComparer.Ordinal);

    /// <summary>Created by dependency injection.</summary>
    public SubscriptionService(
        ISessionManager sessionManager,
        ILogger<SubscriptionService> logger,
        IApplicationPaths paths,
        IUserManager userManager,
        IServerConfigurationManager serverConfiguration,
        StreamLimitNoticeStore notices)
        : this(
            sessionManager,
            logger,
            new JellyfinAccountPolicies(userManager),
            new SubscriptionStore(Path.Combine(paths.PluginConfigurationsPath, "HappyFin.subscriptions.json")),
            notices,
            () => Plugin.Instance?.Configuration,
            () => serverConfiguration.Configuration.UICulture,
            () => DateTimeOffset.UtcNow)
    {
    }

    internal SubscriptionService(
        ISessionManager sessionManager,
        ILogger<SubscriptionService> logger,
        IAccountPolicies accounts,
        SubscriptionStore store,
        StreamLimitNoticeStore notices,
        Func<PluginConfiguration?> getConfig,
        Func<string?> getCulture,
        Func<DateTimeOffset> now)
    {
        _sessionManager = sessionManager;
        _logger = logger;
        _accounts = accounts;
        _store = store;
        _notices = notices;
        _getConfig = getConfig;
        _getCulture = getCulture;
        _now = now;
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStart += OnPlaybackStart;
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override Task StopAsync(CancellationToken cancellationToken)
    {
        _sessionManager.PlaybackStart -= OnPlaybackStart;
        return base.StopAsync(cancellationToken);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while checking subscriptions; the next round tries again.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    /// <summary>One round: apply end dates, stop playback of blocked accounts, send messages to apps without the web script.</summary>
    internal async Task TickAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var id in _store.Ids)
            {
                try
                {
                    await ApplyAsync(id).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Subscription: could not update account {Id}; tried again next round.", id);
                }
            }

            await TellSessionsAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Changes the end date of an account. Returns an error text, or null when done.</summary>
    public async Task<string?> SetEndAsync(Guid userId, SubscriptionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var account = _accounts.Get(userId);
            if (account is null)
            {
                return "Account not found.";
            }

            if (account.IsAdmin && !request.Clear)
            {
                return "An administrator cannot get an end date.";
            }

            var now = _now();
            var record = _store.Get(userId) ?? new SubscriptionRecord();
            DateTimeOffset? end;
            if (request.Clear)
            {
                end = null;
            }
            else if (request.Until is { } until)
            {
                if (until > now.AddYears(20) || until < now.AddYears(-1))
                {
                    return "Date out of range.";
                }

                end = until;
            }
            else
            {
                var from = record.ExpiresAt > now ? record.ExpiresAt.Value : now;
                end = request.Period switch
                {
                    "day" => from.AddDays(1),
                    "week" => from.AddDays(7),
                    "month" => from.AddMonths(1),
                    "quarter" => from.AddMonths(3),
                    "year" => from.AddYears(1),
                    _ => null,
                };
                if (end is null)
                {
                    return "Unknown period.";
                }
            }

            var previous = record.ExpiresAt;
            record.ExpiresAt = end;
            _store.Set(userId, record);
            if (!_store.Save())
            {
                record.ExpiresAt = previous;
                return "Could not save (is the plugin folder writable?).";
            }

            Forget(userId);
            _logger.LogInformation("Subscription of {User}: access {Until}.", account.Name, end is null ? "without end date" : "until " + end.Value.ToString("u", System.Globalization.CultureInfo.InvariantCulture));
            await ApplyAsync(userId).ConfigureAwait(false);
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Sets Jellyfin's per-user streaming limit (outside connections). Returns an error text, or null.</summary>
    public async Task<string?> SetBitrateAsync(Guid userId, double mbps)
    {
        if (double.IsNaN(mbps) || mbps < 0 || mbps > 1000)
        {
            return "Mbps must be between 0 and 1000.";
        }

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var account = _accounts.Get(userId);
            if (account is null)
            {
                return "Account not found.";
            }

            await _accounts.SetBitrateAsync(userId, (int)Math.Round(mbps * 1_000_000)).ConfigureAwait(false);
            _logger.LogInformation("Streaming limit of {User}: {Limit}.", account.Name, mbps > 0 ? mbps + " Mbps" : "none");
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The list for the settings page.</summary>
    public SubscriptionsDto GetSnapshot()
    {
        var config = _getConfig() ?? new PluginConfiguration();
        var now = _now();
        _gate.Wait();
        try
        {
            var rows = _accounts.All()
                .Select(a =>
                {
                    var record = _store.Get(a.Id);
                    var end = record?.ExpiresAt;
                    var state = record?.Blocked is not null ? "blocked" : end is null ? "none" : end <= now ? "expired" : "active";
                    int? left = end > now ? (int)Math.Ceiling((end.Value - now).TotalDays) : null;
                    return new SubscriptionRow(
                        a.Id.ToString("N"),
                        a.Name,
                        a.IsAdmin,
                        state,
                        end?.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                        left,
                        Math.Round(a.BitrateLimit / 1_000_000.0, 2),
                        a.Access.IsDisabled);
                })
                .OrderBy(r => r.User, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new SubscriptionsDto(config.SubscriptionsEnabled, Action(config), WarnDays(config), rows);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The message this web device should show now, or null. Each device gets it once per period.</summary>
    public StreamLimitNoticeDto? NoticeFor(Guid userId, string key, string? lang)
    {
        var config = _getConfig();
        if (config is not { SubscriptionsEnabled: true } || !_gate.Wait(0))
        {
            return null;   // busy: the web client asks again in a few seconds
        }

        try
        {
            var message = Pending(userId, config);
            return message is { } m && Claim(key, m.Ended)
                ? SubscriptionTexts.ForWeb(m.Ended, m.End, config, lang)
                : null;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string Action(PluginConfiguration config) =>
        string.Equals(config.SubscriptionExpiryAction?.Trim(), ActionDisable, StringComparison.OrdinalIgnoreCase) ? ActionDisable : ActionAccess;

    private static int WarnDays(PluginConfiguration config) => Math.Clamp(config.SubscriptionWarnDays, 0, 60);

    private static AccountAccess Block(AccountAccess now, string action) =>
        action == ActionDisable
            ? now with { IsDisabled = true }
            : now with { Playback = false, Downloading = false, AllFolders = false, Folders = [], AllChannels = false, Channels = [], LiveTv = false };

    private static AccountAccess Restore(AccountAccess now, AccountAccess saved, string action) =>
        action == ActionDisable
            ? now with { IsDisabled = saved.IsDisabled }
            : now with
            {
                Playback = saved.Playback,
                Downloading = saved.Downloading,
                AllFolders = saved.AllFolders,
                Folders = saved.Folders,
                AllChannels = saved.AllChannels,
                Channels = saved.Channels,
                LiveTv = saved.LiveTv
            };

    // Brings one account in line with its end date and the settings. Caller holds the gate.
    private async Task ApplyAsync(Guid userId)
    {
        var config = _getConfig();
        var record = _store.Get(userId);
        if (config is null || record is null)
        {
            return;
        }

        var account = _accounts.Get(userId);
        if (account is null)
        {
            _store.Remove(userId);   // the account was deleted
            _store.Save();
            return;
        }

        var wanted = config.SubscriptionsEnabled && !account.IsAdmin && record.ExpiresAt <= _now() ? Action(config) : null;
        if (record.Blocked != wanted)
        {
            if (record.Blocked is { } blocked && record.Saved is { } saved)
            {
                await _accounts.SetAccessAsync(userId, Restore(account.Access, saved, blocked)).ConfigureAwait(false);
                record.Blocked = null;
                record.Saved = null;
                _store.Save();
                Forget(userId);
                _logger.LogInformation("Subscription of {User}: access given back.", account.Name);
                account = _accounts.Get(userId) ?? account;
            }

            if (wanted is not null)
            {
                await BlockAsync(account, record, wanted, config).ConfigureAwait(false);
            }
        }

        if (record.ExpiresAt is null && record.Blocked is null)
        {
            _store.Remove(userId);
            _store.Save();
        }
    }

    private async Task BlockAsync(SubscriberAccount account, SubscriptionRecord record, string action, PluginConfiguration config)
    {
        record.Saved = account.Access;
        record.Blocked = action;
        if (!_store.Save())
        {
            record.Saved = null;
            record.Blocked = null;
            _logger.LogError("Subscription of {User}: nothing changed, the old rights could not be saved.", account.Name);
            return;
        }

        var sessions = _sessionManager.Sessions.Where(s => s.UserId == account.Id).ToList();
        foreach (var session in sessions)
        {
            // Tell them first: a disabled account cannot be reached any more afterwards.
            await SendAsync(session, ended: true, record.ExpiresAt!.Value, config, stop: true).ConfigureAwait(false);
        }

        try
        {
            await _accounts.SetAccessAsync(account.Id, Block(account.Access, action)).ConfigureAwait(false);
        }
        catch
        {
            record.Saved = null;
            record.Blocked = null;
            _store.Save();
            throw;
        }

        if (action == ActionDisable)
        {
            await _sessionManager.RevokeUserTokens(account.Id, null).ConfigureAwait(false);   // like the dashboard does
        }

        Forget(account.Id);
        _logger.LogWarning("Subscription of {User} ended: {What}.", account.Name, action == ActionDisable ? "account disabled" : "access to media removed");
    }

    // What this user should be told now.
    private (bool Ended, DateTimeOffset End)? Pending(Guid userId, PluginConfiguration config)
    {
        var record = _store.Get(userId);
        if (record?.ExpiresAt is not { } end)
        {
            return null;
        }

        if (record.Blocked is not null)
        {
            return (true, end);
        }

        var left = end - _now();
        return left > TimeSpan.Zero && left <= TimeSpan.FromDays(WarnDays(config)) ? (false, end) : null;
    }

    private bool Claim(string key, bool ended)
    {
        var now = _now();
        if (_shown.TryGetValue(key, out var at) && now - at < (ended ? EndedRepeat : SoonRepeat))
        {
            return false;
        }

        _shown[key] = now;
        return true;
    }

    private void Forget(Guid userId)
    {
        var prefix = userId.ToString("N") + "|";
        foreach (var key in _shown.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _shown.Remove(key);
        }
    }

    // Stops playback of blocked accounts and sends the pop-up to apps that do not run the web script.
    private async Task TellSessionsAsync()
    {
        var config = _getConfig();
        if (config is not { SubscriptionsEnabled: true })
        {
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var session in _sessionManager.Sessions.ToList())
        {
            if (session.UserId == Guid.Empty || Pending(session.UserId, config) is not { } message)
            {
                continue;
            }

            if (message.Ended && session.NowPlayingItem is not null)
            {
                await SendAsync(session, true, message.End, config, stop: true).ConfigureAwait(false);
                continue;
            }

            var key = StreamLimitNoticeStore.Key(session.UserId, session.DeviceId);
            seen.Add(key);
            if (!session.SupportsRemoteControl || _notices.IsPolling(key, _now()) || _waiting.Add(key))
            {
                continue;
            }

            if (Claim(key, message.Ended))
            {
                await SendAsync(session, message.Ended, message.End, config, stop: false).ConfigureAwait(false);
            }
        }

        _waiting.IntersectWith(seen);
    }

    private async Task SendAsync(SessionInfo session, bool ended, DateTimeOffset end, PluginConfiguration config, bool stop)
    {
        try
        {
            if (session.SupportsRemoteControl)
            {
                var (header, text) = SubscriptionTexts.ForPlain(ended, end, config, _getCulture());
                await _sessionManager.SendMessageCommand(
                    session.Id,
                    session.Id,
                    new MessageCommand { Header = header, Text = text, TimeoutMs = 60_000 },
                    CancellationToken.None).ConfigureAwait(false);
            }

            if (stop && session.NowPlayingItem is not null)
            {
                await _sessionManager.SendPlaystateCommand(
                    session.Id,
                    session.Id,
                    new PlaystateRequest { Command = PlaystateCommand.Stop },
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Subscription: could not reach {Client} ({Device}).", session.Client, session.DeviceName);
        }
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        // A blocked account that still manages to start something (an app that keeps old lists): stop it right away.
        if (e.Session is { } session && session.UserId != Guid.Empty)
        {
            _ = Task.Run(() => StopIfBlockedAsync(session));
        }
    }

    internal async Task StopIfBlockedAsync(SessionInfo session)
    {
        try
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_getConfig() is { SubscriptionsEnabled: true } config && _store.Get(session.UserId) is { Blocked: not null, ExpiresAt: { } end })
                {
                    await SendAsync(session, true, end, config, stop: true).ConfigureAwait(false);
                }
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error in subscription PlaybackStart handler.");
        }
    }
}
