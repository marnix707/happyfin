using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.HappyFin.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.HappyFin.Services.Accounts;

/// <summary>What the plugin needs to know about an account to follow its password.</summary>
/// <param name="Id">User id.</param>
/// <param name="Name">User name.</param>
/// <param name="Password">The stored password HASH (never the password itself); empty when the account has no password.</param>
/// <param name="IsAdmin">Administrator.</param>
public sealed record PasswordUser(Guid Id, string Name, string? Password, bool IsAdmin);

/// <summary>One account in the password report.</summary>
public sealed record PasswordRow(
    [property: JsonPropertyName("user")] string User,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("firstSeen")] string FirstSeen,
    [property: JsonPropertyName("daysLeft")] int? DaysLeft);

/// <summary>A deletion (or a dry-run deletion) that happened, for the audit list on the settings page.</summary>
public sealed record PasswordAudit(
    [property: JsonPropertyName("user")] string User,
    [property: JsonPropertyName("at")] string At,
    [property: JsonPropertyName("deleted")] bool Deleted);

/// <summary>The password report for the settings page.</summary>
public sealed record PasswordDto(
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("days")] int Days,
    [property: JsonPropertyName("tooMany")] bool TooMany,
    [property: JsonPropertyName("rows")] IReadOnlyList<PasswordRow> Rows,
    [property: JsonPropertyName("audit")] IReadOnlyList<PasswordAudit> Audit);

/// <summary>
/// Remembers, per account, when the plugin first saw it and a short fingerprint of its password hash. Jellyfin itself
/// keeps no creation date or password date, so "password not changed since the account was made" is measured from the
/// moment the plugin first saw the account: the fingerprint changing means the password was changed. Only 8 bytes of a
/// SHA-256 over the (already salted) hash are kept, in a file in the plugin folder; nothing leaves the server.
/// </summary>
public sealed class PasswordWatchStore
{
    /// <summary>How many deletions are remembered.</summary>
    public const int AuditSize = 50;

    private readonly object _lock = new();
    private readonly string? _path;
    private Data _data = new();
    private bool _dirty;

    /// <summary>Loads the file when it exists. A corrupt or missing file starts empty, which is the SAFE direction:
    /// every account then counts as "existing" and is exempt.</summary>
    public PasswordWatchStore(string? path)
    {
        _path = path;
        if (path is not null && File.Exists(path))
        {
            try
            {
                _data = JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new Data();
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _data = new Data();
            }
        }
    }

    /// <summary>Short fingerprint of a password hash, or null when the account has no password.</summary>
    public static string? Fingerprint(string? passwordHash) =>
        string.IsNullOrEmpty(passwordHash)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash)), 0, 8);

    /// <summary>Takes note of the accounts as they are now: new accounts, changed passwords, removed accounts.</summary>
    public void Observe(DateTimeOffset now, IReadOnlyList<PasswordUser> users)
    {
        lock (_lock)
        {
            var seen = new HashSet<string>();
            foreach (var user in users)
            {
                var key = user.Id.ToString("N");
                seen.Add(key);
                var fingerprint = Fingerprint(user.Password);
                if (!_data.Users.TryGetValue(key, out var record))
                {
                    // Accounts present on the very first look are "existing": they may be years old, so they are exempt by default.
                    _data.Users[key] = new Record { Name = user.Name, FirstSeen = now, Existing = !_data.Initialized, Fingerprint = fingerprint };
                    _dirty = true;
                    continue;
                }

                if (record.Name != user.Name)
                {
                    record.Name = user.Name;
                    _dirty = true;
                }

                if (record.ChangedAt is null && record.Fingerprint != fingerprint)
                {
                    record.ChangedAt = now;   // permanent: once changed, always safe
                    _dirty = true;
                }
            }

            foreach (var gone in _data.Users.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _data.Users.Remove(gone);
                _dirty = true;
            }

            if (!_data.Initialized && users.Count > 0)
            {
                _data.Initialized = true;
                _dirty = true;
            }
        }
    }

    /// <summary>True when the password hash of this account is still the one first seen (and was never changed).</summary>
    public bool IsUnchanged(PasswordUser user)
    {
        lock (_lock)
        {
            return _data.Users.TryGetValue(user.Id.ToString("N"), out var r) && r.ChangedAt is null && r.Fingerprint == Fingerprint(user.Password);
        }
    }

    /// <summary>The report. State: changed (safe), waiting (days left), due (deadline passed), exempt (with reason).</summary>
    public IReadOnlyList<PasswordRow> GetReport(
        DateTimeOffset now,
        IReadOnlyList<PasswordUser> users,
        int days,
        bool includeExisting,
        ISet<string> ignoredNames)
    {
        lock (_lock)
        {
            var rows = new List<PasswordRow>();
            foreach (var user in users)
            {
                if (!_data.Users.TryGetValue(user.Id.ToString("N"), out var r))
                {
                    continue;
                }

                string state;
                string? reason = null;
                int? left = null;
                if (r.ChangedAt is not null)
                {
                    state = "changed";
                }
                else if (user.IsAdmin)
                {
                    (state, reason) = ("exempt", "admin");
                }
                else if (ignoredNames.Contains(user.Name))
                {
                    (state, reason) = ("exempt", "ignored");
                }
                else if (r.Existing && !includeExisting)
                {
                    (state, reason) = ("exempt", "existing");
                }
                else if (r.Fingerprint is null)
                {
                    (state, reason) = ("exempt", "nopassword");
                }
                else
                {
                    left = (int)Math.Ceiling((r.FirstSeen.AddDays(days) - now).TotalDays);
                    state = left <= 0 ? "due" : "waiting";
                    left = Math.Max(0, left.Value);
                }

                rows.Add(new PasswordRow(user.Name, state, reason, r.FirstSeen.ToString("O"), left));
            }

            return rows
                .OrderBy(x => x.State switch { "due" => 0, "waiting" => 1, "exempt" => 2, _ => 3 })
                .ThenBy(x => x.DaysLeft ?? int.MaxValue)
                .ThenBy(x => x.User, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>Remembers a (dry-run) deletion.</summary>
    public void AddAudit(DateTimeOffset now, string user, bool deleted)
    {
        lock (_lock)
        {
            _data.Audit.Insert(0, new AuditRecord { User = user, At = now, Deleted = deleted });
            if (_data.Audit.Count > AuditSize)
            {
                _data.Audit.RemoveRange(AuditSize, _data.Audit.Count - AuditSize);
            }

            _dirty = true;
        }
    }

    /// <summary>The remembered deletions, newest first.</summary>
    public IReadOnlyList<PasswordAudit> GetAudit()
    {
        lock (_lock)
        {
            return _data.Audit.Select(a => new PasswordAudit(a.User, a.At.ToString("O"), a.Deleted)).ToList();
        }
    }

    /// <summary>Writes the file when something changed.</summary>
    public void SaveIfDirty()
    {
        string json;
        lock (_lock)
        {
            if (!_dirty || _path is null)
            {
                _dirty = false;
                return;
            }

            json = JsonSerializer.Serialize(_data);
            _dirty = false;
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path!, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            lock (_lock)
            {
                _dirty = true;   // try again next time
            }
        }
    }

    private sealed class Data
    {
        public bool Initialized { get; set; }

        public Dictionary<string, Record> Users { get; set; } = new();

        public List<AuditRecord> Audit { get; set; } = new();
    }

    private sealed class Record
    {
        public string Name { get; set; } = string.Empty;

        public DateTimeOffset FirstSeen { get; set; }

        public bool Existing { get; set; }

        public string? Fingerprint { get; set; }

        public DateTimeOffset? ChangedAt { get; set; }
    }

    private sealed class AuditRecord
    {
        public string User { get; set; } = string.Empty;

        public DateTimeOffset At { get; set; }

        public bool Deleted { get; set; }
    }
}

/// <summary>
/// Feature 5b: "password never changed" follow-up. Modes (setting <c>PasswordWatchMode</c>): off, report (only show),
/// dryrun (log what WOULD be deleted) and delete (really deletes the account after the deadline). Brakes: off by default,
/// administrators and accounts that already existed when this was switched on are exempt, accounts without a password and
/// ignored names are exempt, the password is re-checked right before deleting, and when more than
/// <see cref="MaxPerRound"/> accounts are due at once nothing is deleted (that looks like a mistake).
/// </summary>
public sealed class PasswordWatchService : BackgroundService
{
    /// <summary>More accounts due at the same time than this: delete nothing.</summary>
    public const int MaxPerRound = 3;

    /// <summary>How often accounts are looked at.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly ILogger<PasswordWatchService> _logger;
    private readonly PasswordWatchStore _store;
    private readonly Func<PluginConfiguration?> _getConfig;
    private readonly Func<IReadOnlyList<PasswordUser>> _readUsers;
    private readonly Func<Guid, Task> _delete;
    private readonly Func<DateTimeOffset> _now;
    private readonly HashSet<string> _loggedDry = new();
    private bool _tooMany;

    /// <summary>Created by dependency injection.</summary>
    public PasswordWatchService(ILogger<PasswordWatchService> logger, IApplicationPaths paths, IUserManager userManager)
        : this(
            logger,
            new PasswordWatchStore(Path.Combine(paths.PluginConfigurationsPath, "HappyFin.passwords.json")),
            () => Plugin.Instance?.Configuration,
            () => ReadUsers(userManager),
            id => userManager.DeleteUserAsync(id),
            () => DateTimeOffset.UtcNow)
    {
    }

    internal PasswordWatchService(
        ILogger<PasswordWatchService> logger,
        PasswordWatchStore store,
        Func<PluginConfiguration?> getConfig,
        Func<IReadOnlyList<PasswordUser>> readUsers,
        Func<Guid, Task> delete,
        Func<DateTimeOffset> now)
    {
        _logger = logger;
        _store = store;
        _getConfig = getConfig;
        _readUsers = readUsers;
        _delete = delete;
        _now = now;
    }

    /// <summary>The report for the settings page.</summary>
    public PasswordDto GetSnapshot()
    {
        var config = _getConfig();
        var mode = Mode(config);
        if (mode == "off" || config is null)
        {
            return new PasswordDto("off", Days(config), false, [], _store.GetAudit());
        }

        return new PasswordDto(mode, Days(config), _tooMany, _store.GetReport(_now(), _readUsers(), Days(config), config.PasswordWatchIncludeExisting, Ignored(config)), _store.GetAudit());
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
                    _store.SaveIfDirty();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while checking account passwords; nothing was deleted this round.");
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

    /// <summary>One round: note the accounts and, in delete mode, remove the ones past the deadline.</summary>
    internal async Task TickAsync()
    {
        var config = _getConfig();
        var mode = Mode(config);
        if (config is null || mode == "off")
        {
            return;
        }

        var users = _readUsers();
        if (users.Count == 0)
        {
            return;   // an empty list means something is wrong; never act on it
        }

        var now = _now();
        _store.Observe(now, users);
        if (mode is not ("dryrun" or "delete"))
        {
            return;
        }

        var days = Days(config);
        var due = _store.GetReport(now, users, days, config.PasswordWatchIncludeExisting, Ignored(config)).Where(r => r.State == "due").ToList();
        _tooMany = due.Count > MaxPerRound;
        if (_tooMany)
        {
            _logger.LogWarning(
                "Password watch: {Count} accounts are past the deadline at once (limit {Max}). Nothing is deleted; check this by hand.",
                due.Count,
                MaxPerRound);
            return;
        }

        foreach (var row in due)
        {
            var user = users.FirstOrDefault(u => string.Equals(u.Name, row.User, StringComparison.Ordinal));
            if (user is null || user.IsAdmin)
            {
                continue;
            }

            if (mode == "dryrun")
            {
                if (_loggedDry.Add(user.Name))
                {
                    _logger.LogWarning("Password watch DRY RUN: account '{User}' would be deleted (password not changed within {Days} days). Nothing was deleted.", user.Name, days);
                    _store.AddAudit(now, user.Name, deleted: false);
                }

                continue;
            }

            // Last check, with fresh data, right before the irreversible step.
            var fresh = _readUsers().FirstOrDefault(u => u.Id == user.Id);
            if (fresh is null || fresh.IsAdmin || !_store.IsUnchanged(fresh))
            {
                continue;
            }

            _logger.LogWarning("Password watch: deleting account '{User}' (password not changed within {Days} days).", user.Name, days);
            await _delete(user.Id).ConfigureAwait(false);
            _store.AddAudit(now, user.Name, deleted: true);
        }
    }

    private static string Mode(PluginConfiguration? config) =>
        (config?.PasswordWatchMode ?? "off").Trim().ToLowerInvariant() switch
        {
            "report" => "report",
            "dryrun" => "dryrun",
            "delete" => "delete",
            _ => "off",
        };

    private static int Days(PluginConfiguration? config) => Math.Clamp(config?.PasswordWatchDays ?? 14, 1, 3650);

    private static HashSet<string> Ignored(PluginConfiguration config) =>
        new(
            (config.PasswordWatchIgnoreUsers ?? string.Empty).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

    // LET OP: aanpassen aan 12.4 (User.Password is the stored hash string; IUserManager.DeleteUserAsync(Guid)).
    private static IReadOnlyList<PasswordUser> ReadUsers(IUserManager userManager)
    {
        var list = new List<PasswordUser>();
        foreach (var id in userManager.GetUsersIds())
        {
            var user = userManager.GetUserById(id);
            if (user is null)
            {
                continue;
            }

            list.Add(new PasswordUser(
                id,
                user.Username,
                user.Password,
                user.Permissions.Any(p => p.Kind == Jellyfin.Database.Implementations.Enums.PermissionKind.IsAdministrator && p.Value)));
        }

        return list;
    }
}
