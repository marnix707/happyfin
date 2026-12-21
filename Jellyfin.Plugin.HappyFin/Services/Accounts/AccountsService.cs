using System.Net;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Accounts;

/// <summary>An account as the inactive-accounts list sees it (decoupled from Jellyfin's user type so it can be tested).</summary>
public sealed record AccountInfo(Guid Id, string Name, DateTime? LastActivity, DateTime? LastLogin, bool IsAdmin, bool IsDisabled);

/// <summary>One row of the inactive list.</summary>
public sealed record InactiveRow(
    [property: JsonPropertyName("user")] string User,
    [property: JsonPropertyName("lastActive")] string? LastActive,
    [property: JsonPropertyName("daysAgo")] int? DaysAgo,
    [property: JsonPropertyName("admin")] bool Admin,
    [property: JsonPropertyName("disabled")] bool Disabled);

/// <summary>JSON answer of the accounts endpoint.</summary>
public sealed record AccountsDto(
    [property: JsonPropertyName("sharingEnabled")] bool SharingEnabled,
    [property: JsonPropertyName("sharing")] IReadOnlyList<SharingRow> Sharing,
    [property: JsonPropertyName("proxyHint")] bool ProxyHint,
    [property: JsonPropertyName("ipThreshold")] int IpThreshold,
    [property: JsonPropertyName("inactiveDays")] int InactiveDays,
    [property: JsonPropertyName("accounts")] int Accounts,
    [property: JsonPropertyName("inactive")] IReadOnlyList<InactiveRow> Inactive);

/// <summary>
/// Feature 5: account hygiene. (1) Points out accounts that look shared: played from several outside addresses at the same
/// time, or used from many different outside addresses. (2) Lists accounts that have not been used for a long time.
/// Both only REPORT: nothing is blocked, disabled or deleted. Admins only.
/// </summary>
public sealed class AccountsService : BackgroundService
{
    /// <summary>How often the sessions are looked at.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan OnlineWindow = TimeSpan.FromMinutes(10);

    private readonly ISessionManager _sessionManager;
    private readonly ILogger<AccountsService> _logger;
    private readonly AccountActivityStore _store;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<IReadOnlyList<AccountInfo>> _getAccounts;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _classifierLock = new();
    private string? _classifierKey;
    private LocalNetworkClassifier? _classifier;
    private DateTimeOffset _lastPrune = DateTimeOffset.MinValue;

    /// <summary>Created by dependency injection.</summary>
    public AccountsService(
        ISessionManager sessionManager,
        ILogger<AccountsService> logger,
        IApplicationPaths paths,
        IUserManager userManager)
        : this(
            sessionManager,
            logger,
            new AccountActivityStore(Path.Combine(paths.PluginConfigurationsPath, "HappyFin.accounts.json")),
            () => Plugin.Instance?.Configuration,
            () => ReadAccounts(userManager),
            () => DateTimeOffset.UtcNow)
    {
    }

    internal AccountsService(
        ISessionManager sessionManager,
        ILogger<AccountsService> logger,
        AccountActivityStore store,
        Func<PluginConfiguration?> getConfig,
        Func<IReadOnlyList<AccountInfo>> getAccounts,
        Func<DateTimeOffset> now)
    {
        _sessionManager = sessionManager;
        _logger = logger;
        _store = store;
        _getConfig = getConfig;
        _getAccounts = getAccounts;
        _now = now;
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
                    Tick();
                    _store.SaveIfDirty();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while checking accounts; the next round tries again.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await base.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _store.SaveIfDirty();
        }
    }

    /// <summary>One look at the sessions: remembers outside addresses and spots simultaneous playing from several of them.</summary>
    internal void Tick()
    {
        var config = _getConfig();
        if (config is not { AccountSharingEnabled: true })
        {
            return;
        }

        var now = _now();
        var classifier = GetClassifier(config);
        var ignored = IgnoredNames(config);

        var active = new Dictionary<Guid, (string Name, HashSet<string> All, HashSet<string> Playing)>();
        foreach (var session in _sessionManager.Sessions.ToList())
        {
            if (session.UserId == Guid.Empty || !LocalNetworkClassifier.TryParseAddress(session.RemoteEndPoint, out var address) || classifier.IsLocal(address) || classifier.IsProxy(address))
            {
                continue;   // local, unreadable or the proxy's own address: says nothing about who is watching
            }

            var playing = session.NowPlayingItem is not null;
            if (!playing && now.UtcDateTime - session.LastActivityDate > OnlineWindow)
            {
                continue;
            }

            if (!active.TryGetValue(session.UserId, out var entry))
            {
                entry = (session.UserName ?? string.Empty, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
                active[session.UserId] = entry;
            }

            var ip = AccountActivityStore.Normalize(address);
            entry.All.Add(ip);
            if (playing)
            {
                entry.Playing.Add(ip);
            }
        }

        foreach (var (userId, entry) in active)
        {
            if (ignored.Contains(entry.Name))
            {
                continue;
            }

            _store.NoteIps(now, userId, entry.Name, entry.All);
            if (entry.Playing.Count >= 2 && _store.NoteConcurrent(now, userId, entry.Name, entry.Playing))
            {
                _logger.LogWarning(
                    "Account sharing? User {User} is playing from {Count} different outside addresses at the same time: {Ips}. (This is only a hint; nothing was blocked.)",
                    entry.Name,
                    entry.Playing.Count,
                    string.Join(", ", entry.Playing.OrderBy(i => i, StringComparer.Ordinal)));
            }
        }

        if (now - _lastPrune > TimeSpan.FromHours(1))
        {
            _store.Prune(now);
            _lastPrune = now;
        }
    }

    /// <summary>The report for the settings page.</summary>
    public AccountsDto GetSnapshot()
    {
        var config = _getConfig() ?? new PluginConfiguration();
        var now = _now();
        var threshold = Math.Max(2, config.AccountSharingIpThreshold);
        var sharing = _store.GetReport(now, threshold, IgnoredNames(config));
        var accounts = _getAccounts();
        var days = Math.Max(1, config.InactiveAccountDays);
        var inactive = FindInactive(accounts, now, days);

        // Behind a reverse proxy every viewer may look the same: then sharing cannot be seen. The hint tells the admin.
        var proxyHint = sharing.Count == 0 && LooksBehindProxy(config);
        return new AccountsDto(config.AccountSharingEnabled, sharing, proxyHint, threshold, days, accounts.Count, inactive);
    }

    /// <summary>Accounts without any activity for at least <paramref name="days"/> days, never-used ones first, then the longest inactive.</summary>
    public static IReadOnlyList<InactiveRow> FindInactive(IReadOnlyList<AccountInfo> accounts, DateTimeOffset now, int days)
    {
        var rows = new List<InactiveRow>();
        foreach (var a in accounts)
        {
            var last = new[] { a.LastActivity, a.LastLogin }.Where(d => d.HasValue).Select(d => d!.Value).DefaultIfEmpty().Max();
            if (last == default)
            {
                rows.Add(new InactiveRow(a.Name, null, null, a.IsAdmin, a.IsDisabled));
                continue;
            }

            var ago = (int)Math.Floor((now.UtcDateTime - DateTime.SpecifyKind(last, DateTimeKind.Utc)).TotalDays);
            if (ago >= days)
            {
                rows.Add(new InactiveRow(a.Name, DateTime.SpecifyKind(last, DateTimeKind.Utc).ToString("o", System.Globalization.CultureInfo.InvariantCulture), ago, a.IsAdmin, a.IsDisabled));
            }
        }

        return rows
            .OrderBy(r => r.DaysAgo.HasValue ? 1 : 0)
            .ThenByDescending(r => r.DaysAgo ?? 0)
            .ThenBy(r => r.User, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Deletes the remembered addresses.</summary>
    public void Reset()
    {
        _store.Reset();
        _logger.LogInformation("Account sharing history deleted.");
    }

    private static IReadOnlyList<AccountInfo> ReadAccounts(IUserManager userManager)
    {
        var list = new List<AccountInfo>();
        foreach (var id in userManager.GetUsersIds())
        {
            var user = userManager.GetUserById(id);
            if (user is null)
            {
                continue;
            }

            list.Add(new AccountInfo(
                id,
                user.Username,
                user.LastActivityDate,
                user.LastLoginDate,
                HasPermission(user, Jellyfin.Database.Implementations.Enums.PermissionKind.IsAdministrator),
                HasPermission(user, Jellyfin.Database.Implementations.Enums.PermissionKind.IsDisabled)));
        }

        return list;
    }

    // LET OP: aanpassen aan 12.4 (rights are a list of kind + value on the user entity).
    private static bool HasPermission(Jellyfin.Database.Implementations.Entities.User user, Jellyfin.Database.Implementations.Enums.PermissionKind kind) =>
        user.Permissions.Any(p => p.Kind == kind && p.Value);

    private static HashSet<string> IgnoredNames(PluginConfiguration config) =>
        new(
            (config.AccountSharingIgnoreUsers ?? string.Empty).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

    private bool LooksBehindProxy(PluginConfiguration config)
    {
        // A session that comes from an address in the "reverse proxy / tunnel" ranges: all viewers behind that proxy look the same.
        var classifier = GetClassifier(config);
        foreach (var session in _sessionManager.Sessions.ToList())
        {
            if (session.UserId != Guid.Empty
                && LocalNetworkClassifier.TryParseAddress(session.RemoteEndPoint, out var address)
                && !IPAddress.IsLoopback(address)
                && classifier.IsProxy(address))
            {
                return true;
            }
        }

        return false;
    }

    private LocalNetworkClassifier GetClassifier(PluginConfiguration config)
    {
        var key = (config.StreamLimitExtraLocalNetworks ?? string.Empty) + "\n#proxy#\n" + (config.StreamLimitProxyNetworks ?? string.Empty);
        lock (_classifierLock)
        {
            if (_classifier is null || !string.Equals(_classifierKey, key, StringComparison.Ordinal))
            {
                _classifier = new LocalNetworkClassifier(config.StreamLimitExtraLocalNetworks, config.StreamLimitProxyNetworks);
                _classifierKey = key;
            }

            return _classifier;
        }
    }
}
