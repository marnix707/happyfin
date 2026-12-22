using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.Accounts;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class PasswordWatchTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "happyfin-pw-" + Guid.NewGuid().ToString("N"));
    private readonly List<PasswordUser> _users = [];
    private readonly List<Guid> _deleted = [];
    private DateTimeOffset _now = T0;
    private readonly PluginConfiguration _config = new() { PasswordWatchMode = "delete", PasswordWatchDays = 14 };
    private readonly ListLogger<PasswordWatchService> _log = new();

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private static PasswordUser U(string name, string? hash = "hash-" + "x", bool admin = false, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), name, hash, admin);

    private PasswordWatchService Build(PasswordWatchStore? store = null) =>
        new(_log, store ?? new PasswordWatchStore(null), () => _config, () => _users.ToList(), id => { _deleted.Add(id); _users.RemoveAll(u => u.Id == id); return Task.CompletedTask; }, () => _now);

    [Fact]
    public void Fingerprint_is_short_and_empty_for_no_password()
    {
        Assert.Null(PasswordWatchStore.Fingerprint(null));
        Assert.Null(PasswordWatchStore.Fingerprint(""));
        var f = PasswordWatchStore.Fingerprint("some-hash")!;
        Assert.Equal(16, f.Length);
        Assert.DoesNotContain("some-hash", f);
        Assert.Equal(f, PasswordWatchStore.Fingerprint("some-hash"));
        Assert.NotEqual(f, PasswordWatchStore.Fingerprint("other-hash"));
    }

    [Fact]
    public async Task Accounts_that_existed_at_the_first_look_are_exempt_and_never_deleted()
    {
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();
        _now = T0.AddDays(400);
        await s.TickAsync();

        Assert.Empty(_deleted);
        var row = Assert.Single(s.GetSnapshot().Rows);
        Assert.Equal(("exempt", "existing"), (row.State, row.Reason));
    }

    [Fact]
    public async Task A_new_account_counts_down_and_is_deleted_after_the_deadline_only_in_delete_mode()
    {
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();

        var fresh = U("fresh");
        _now = T0.AddDays(1);
        _users.Add(fresh);
        await s.TickAsync();
        var row = s.GetSnapshot().Rows.Single(r => r.User == "fresh");
        Assert.Equal(("waiting", 14), (row.State, row.DaysLeft));

        _now = T0.AddDays(1).AddDays(13);
        await s.TickAsync();
        Assert.Empty(_deleted);
        Assert.Equal(1, s.GetSnapshot().Rows.Single(r => r.User == "fresh").DaysLeft);

        _now = T0.AddDays(1).AddDays(14);
        await s.TickAsync();
        Assert.Equal([fresh.Id], _deleted);
        Assert.Single(s.GetSnapshot().Audit, a => a.User == "fresh" && a.Deleted);
        Assert.Contains(_log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("deleting account 'fresh'"));
    }

    [Theory]
    [InlineData("report")]
    [InlineData("dryrun")]
    [InlineData("off")]
    public async Task Other_modes_never_delete(string mode)
    {
        _config.PasswordWatchMode = mode;
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();
        _users.Add(U("fresh"));
        _now = T0.AddMinutes(1);
        await s.TickAsync();
        _now = T0.AddDays(100);
        await s.TickAsync();
        await s.TickAsync();

        Assert.Empty(_deleted);
        if (mode == "dryrun")
        {
            Assert.Single(_log.Entries, e => e.Message.Contains("DRY RUN"));   // logged once
            Assert.Single(s.GetSnapshot().Audit, a => !a.Deleted);
        }

        if (mode == "off")
        {
            Assert.Empty(s.GetSnapshot().Rows);
        }
    }

    [Fact]
    public async Task A_changed_password_makes_the_account_safe_for_good()
    {
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();
        var id = Guid.NewGuid();
        _users.Add(U("fresh", "h1", id: id));
        await s.TickAsync();

        _users.RemoveAll(u => u.Id == id);
        _users.Add(U("fresh", "h2", id: id));   // password changed
        _now = T0.AddDays(2);
        await s.TickAsync();
        _users.RemoveAll(u => u.Id == id);
        _users.Add(U("fresh", "h1", id: id));   // even back to the old hash it stays safe
        _now = T0.AddDays(60);
        await s.TickAsync();

        Assert.Empty(_deleted);
        Assert.Equal("changed", s.GetSnapshot().Rows.Single(r => r.User == "fresh").State);
    }

    [Fact]
    public async Task Admins_ignored_names_and_accounts_without_password_are_exempt()
    {
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();
        _config.PasswordWatchIgnoreUsers = "Vip, other";
        _users.AddRange([U("boss", admin: true), U("vip"), U("nopw", hash: null), U("victim")]);
        _now = T0.AddMinutes(1);
        await s.TickAsync();
        _now = T0.AddDays(30);
        await s.TickAsync();

        Assert.DoesNotContain(_users, u => u.Name == "victim");   // only 'victim' was deleted
        var rows = s.GetSnapshot().Rows.ToDictionary(r => r.User);
        Assert.Equal("admin", rows["boss"].Reason);
        Assert.Equal("ignored", rows["vip"].Reason);
        Assert.Equal("nopassword", rows["nopw"].Reason);
        Assert.Single(_deleted);
    }

    [Fact]
    public async Task Including_existing_accounts_is_opt_in()
    {
        _config.PasswordWatchIncludeExisting = true;
        var old = U("old");
        _users.Add(old);
        var s = Build();
        await s.TickAsync();
        _now = T0.AddDays(15);
        await s.TickAsync();
        Assert.Equal([old.Id], _deleted);
    }

    [Fact]
    public async Task Including_existing_accounts_later_gives_them_the_full_period_from_that_moment()
    {
        var old = U("old");
        _users.Add(old);
        var s = Build();
        await s.TickAsync();

        _now = T0.AddDays(100);
        _config.PasswordWatchIncludeExisting = true;   // ticked long after the accounts were first seen
        await s.TickAsync();
        Assert.Empty(_deleted);
        Assert.Equal(14, s.GetSnapshot().Rows.Single().DaysLeft);

        _now = T0.AddDays(114);
        await s.TickAsync();
        Assert.Equal([old.Id], _deleted);
    }

    [Fact]
    public async Task Accounts_made_while_the_watch_was_off_count_as_existing()
    {
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();

        _config.PasswordWatchMode = "off";
        await s.TickAsync();
        _users.Add(U("later"));

        _config.PasswordWatchMode = "delete";
        _now = T0.AddDays(1);
        await s.TickAsync();
        _now = T0.AddDays(60);
        await s.TickAsync();

        Assert.Empty(_deleted);
        Assert.Equal("existing", s.GetSnapshot().Rows.Single(r => r.User == "later").Reason);
    }

    [Fact]
    public async Task Too_many_due_at_once_deletes_nothing()
    {
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();
        for (var i = 0; i < PasswordWatchService.MaxPerRound + 1; i++)
        {
            _users.Add(U("n" + i));
        }

        _now = T0.AddMinutes(1);
        await s.TickAsync();
        _now = T0.AddDays(30);
        await s.TickAsync();

        Assert.Empty(_deleted);
        Assert.True(s.GetSnapshot().TooMany);
        Assert.Contains(_log.Entries, e => e.Message.Contains("Nothing is deleted"));
    }

    [Fact]
    public async Task An_empty_user_list_is_never_acted_on()
    {
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();
        _users.Clear();
        _now = T0.AddDays(100);
        await s.TickAsync();
        Assert.Empty(_deleted);
    }

    [Fact]
    public async Task Last_moment_check_stops_a_deletion_when_the_password_changed_just_now()
    {
        _users.Add(U("old"));
        var id = Guid.NewGuid();
        var changed = false;
        var users = _users;
        var store = new PasswordWatchStore(null);
        // Simulates: the list read at the start shows the old hash, the fresh re-read right before deleting shows a new one.
        var reads = 0;
        var s = new PasswordWatchService(_log, store, () => _config, () =>
        {
            reads++;
            var list = users.ToList();
            if (changed && reads % 2 == 0)
            {
                list = list.Select(u => u.Id == id ? u with { Password = "new" } : u).ToList();
            }

            return list;
        }, d => { _deleted.Add(d); return Task.CompletedTask; }, () => _now);
        await s.TickAsync();
        users.Add(U("fresh", "h1", id: id));
        _now = T0.AddMinutes(1);
        await s.TickAsync();
        _now = T0.AddDays(30);
        changed = true;
        reads = 0;
        await s.TickAsync();   // reads: 1 = start (old hash), 2 = GetReport inside Tick is the 1st... re-read decides

        Assert.Empty(_deleted);
    }

    [Fact]
    public void State_survives_a_restart_and_a_corrupt_file_is_the_safe_direction()
    {
        var path = Path.Combine(_dir, "pw.json");
        var store = new PasswordWatchStore(path);
        var id = Guid.NewGuid();
        store.Observe(T0, [U("old")]);
        store.Observe(T0.AddDays(1), [U("old"), U("fresh", id: id)]);
        store.SaveIfDirty();

        var again = new PasswordWatchStore(path);
        var rows = again.GetReport(T0.AddDays(2), [U("fresh", id: id)], 14, false, new HashSet<string>());
        Assert.Equal("waiting", Assert.Single(rows).State);
        Assert.False(File.Exists(path + ".tmp"));
        Assert.DoesNotContain("hash-x", File.ReadAllText(path));   // no password hash is stored, only the short fingerprint

        File.WriteAllText(path, "{ not json");
        var broken = new PasswordWatchStore(path);
        broken.Observe(T0.AddDays(3), [U("fresh", id: id)]);
        Assert.Equal("exempt", broken.GetReport(T0.AddDays(60), [U("fresh", id: id)], 14, false, new HashSet<string>()).Single().State);
    }

    [Fact]
    public void Json_names_match_what_the_settings_page_reads()
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null };
        var dto = new PasswordDto("report", 14, false, [new PasswordRow("u", "waiting", null, "2026-03-01T12:00:00Z", 3)], [new PasswordAudit("x", "2026-03-01T12:00:00Z", true)]);
        Assert.Equal(
            "{\"mode\":\"report\",\"days\":14,\"tooMany\":false,\"rows\":[{\"user\":\"u\",\"state\":\"waiting\",\"reason\":null,\"firstSeen\":\"2026-03-01T12:00:00Z\",\"daysLeft\":3,\"id\":\"00000000-0000-0000-0000-000000000000\"}],\"audit\":[{\"user\":\"x\",\"at\":\"2026-03-01T12:00:00Z\",\"deleted\":true}]}",
            System.Text.Json.JsonSerializer.Serialize(dto, options));
        var page = new StreamReader(typeof(PasswordDto).Assembly
            .GetManifestResourceStream("Jellyfin.Plugin.HappyFin.Configuration.configPage.html")!).ReadToEnd();
        foreach (var name in new[] { "p.mode", "p.tooMany", "p.rows", "p.audit", "r.id", "r.state", "r.reason", "r.daysLeft", "r.firstSeen", "a.deleted", "a.at", "a.user", "PasswordWatchMode", "PasswordWatchDays", "PasswordWatchIncludeExisting", "PasswordWatchIgnoreUsers" })
        {
            Assert.Contains(name, page);
        }
    }

    [Fact]
    public async Task An_account_marked_as_already_changed_is_never_deleted()
    {
        _users.Add(U("old"));
        var s = Build();
        await s.TickAsync();
        var fresh = U("fresh");
        _users.Add(fresh);
        await s.TickAsync();

        Assert.True(s.MarkChanged(fresh.Id));
        Assert.False(s.MarkChanged(Guid.NewGuid()));
        _now = T0.AddDays(100);
        await s.TickAsync();

        Assert.Empty(_deleted);
        var row = s.GetSnapshot().Rows.Single(r => r.User == "fresh");
        Assert.Equal(("changed", fresh.Id), (row.State, row.Id));
    }
}
