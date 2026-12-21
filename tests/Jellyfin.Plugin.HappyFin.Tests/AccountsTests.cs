using System.Net;
using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.Accounts;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Xunit;
using static Jellyfin.Plugin.HappyFin.Tests.TestSessions;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class AccountActivityStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 20, 0, 0, TimeSpan.Zero);
    private static readonly Guid Anna = Guid.NewGuid();
    private static readonly Guid Bram = Guid.NewGuid();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "happyfin-acc-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:1111:2222:3333:4444", "2001:db8:1:2::/64")]   // the privacy-extension part is ignored
    public void Addresses_are_normalised(string raw, string expected) =>
        Assert.Equal(expected, AccountActivityStore.Normalize(IPAddress.Parse(raw)));

    [Fact]
    public void Several_addresses_at_once_is_the_strong_signal_many_addresses_the_weak_one()
    {
        var s = new AccountActivityStore(null);
        s.NoteIps(T0, Anna, "Anna", ["1.1.1.1"]);
        s.NoteConcurrent(T0, Anna, "Anna", ["1.1.1.1", "2.2.2.2"]);
        foreach (var ip in new[] { "3.3.3.3", "4.4.4.4", "5.5.5.5", "6.6.6.6" })
        {
            s.NoteIps(T0.AddDays(-1), Bram, "Bram", [ip]);
        }

        s.NoteIps(T0, Guid.NewGuid(), "Chris", ["7.7.7.7", "8.8.8.8"]);   // two addresses: normal (phone + home)

        var rows = s.GetReport(T0, ipThreshold: 4);
        Assert.Equal(["Anna", "Bram"], rows.Select(r => r.User).ToArray());
        Assert.Equal("concurrent", rows[0].Level);
        Assert.Equal(1, rows[0].ConcurrentCount);
        Assert.Equal(["1.1.1.1", "2.2.2.2"], rows[0].LastConcurrentIps);
        Assert.Equal(("many", 4), (rows[1].Level, rows[1].DistinctIps));
    }

    [Fact]
    public void Only_the_last_seven_days_count_and_old_data_is_pruned()
    {
        var s = new AccountActivityStore(null);
        s.NoteConcurrent(T0.AddDays(-8), Anna, "Anna", ["1.1.1.1", "2.2.2.2"]);
        Assert.Empty(s.GetReport(T0, 4));   // too old for the report, still in memory

        s.Prune(T0.AddDays(10));
        Assert.Empty(s.GetReport(T0.AddDays(-8), 4));   // gone after the retention time
    }

    [Fact]
    public void The_same_sighting_within_an_hour_is_one_event_and_reported_new_only_once()
    {
        var s = new AccountActivityStore(null);
        Assert.True(s.NoteConcurrent(T0, Anna, "Anna", ["1.1.1.1", "2.2.2.2"]));
        Assert.False(s.NoteConcurrent(T0.AddMinutes(10), Anna, "Anna", ["2.2.2.2", "1.1.1.1"]));
        Assert.True(s.NoteConcurrent(T0.AddMinutes(90), Anna, "Anna", ["1.1.1.1", "2.2.2.2"]));
        Assert.True(s.NoteConcurrent(T0.AddMinutes(95), Anna, "Anna", ["1.1.1.1", "9.9.9.9"]));
        Assert.Equal(3, s.GetReport(T0.AddMinutes(95), 4)[0].ConcurrentCount);
    }

    [Fact]
    public void Ignored_users_are_left_out_and_memory_is_bounded()
    {
        var s = new AccountActivityStore(null);
        s.NoteConcurrent(T0, Anna, "Anna", ["1.1.1.1", "2.2.2.2"]);
        Assert.Empty(s.GetReport(T0, 4, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "anna" }));

        for (var i = 0; i < 100; i++)
        {
            s.NoteIps(T0.AddMinutes(i), Bram, "Bram", ["10.0.0." + i]);
            s.NoteConcurrent(T0.AddHours(i), Bram, "Bram", ["10.0.0." + i, "11.0.0." + i]);
        }

        var row = s.GetReport(T0.AddHours(100), 4).Single(r => r.User == "Bram");
        Assert.True(row.DistinctIps <= 40);
        Assert.True(row.ConcurrentCount <= 20);
    }

    [Fact]
    public void Saves_and_reloads_and_survives_a_corrupt_file_and_reset()
    {
        var path = Path.Combine(_dir, "sub", "accounts.json");
        var s = new AccountActivityStore(path);
        s.NoteConcurrent(T0, Anna, "Anna", ["1.1.1.1", "2.2.2.2"]);
        s.SaveIfDirty();
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));

        Assert.Single(new AccountActivityStore(path).GetReport(T0, 4));
        File.WriteAllText(path, "{ not json");
        Assert.Empty(new AccountActivityStore(path).GetReport(T0, 4));

        s.Reset();
        Assert.Empty(new AccountActivityStore(path).GetReport(T0, 4));
    }
}

public class AccountsServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 20, 0, 0, TimeSpan.Zero);

    private static (AccountsService Service, SessionManagerFake Fake, ListLogger<AccountsService> Log, PluginConfiguration Config) Build(
        PluginConfiguration? config = null,
        IReadOnlyList<AccountInfo>? accounts = null)
    {
        var (manager, fake) = SessionManagerFake.Create();
        var log = new ListLogger<AccountsService>();
        config ??= new PluginConfiguration();
        var service = new AccountsService(manager, log, new AccountActivityStore(null), () => config, () => accounts ?? [], () => T0);
        return (service, fake, log, config);
    }

    private static Microsoft.Extensions.Logging.ILogger<T> NoLog<T>() => Microsoft.Extensions.Logging.Abstractions.NullLogger<T>.Instance;

    /// <summary>Two sessions of the same user on different outside addresses.</summary>
    private static void SameUserTwoIps(SessionManagerFake fake, MediaBrowser.Controller.Session.ISessionManager manager, string ip1, string ip2, bool playing1 = true, bool playing2 = true)
    {
        var a = Make(manager, "a", ip1, playing1);
        var b = Make(manager, "b", ip2, playing2);
        a.UserId = b.UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        a.UserName = b.UserName = "anna";
        a.LastActivityDate = b.LastActivityDate = T0.UtcDateTime;
        fake.SessionList.Add(a);
        fake.SessionList.Add(b);
    }

    [Fact]
    public void Playing_from_two_outside_addresses_at_once_is_reported_and_logged_once_and_blocks_nothing()
    {
        var (manager, fake) = SessionManagerFake.Create();
        var log = new ListLogger<AccountsService>();
        var service = new AccountsService(manager, log, new AccountActivityStore(null), () => new PluginConfiguration(), () => [], () => T0);
        SameUserTwoIps(fake, manager, "8.8.8.8", "1.1.1.1");

        service.Tick();
        service.Tick();

        var row = Assert.Single(service.GetSnapshot().Sharing);
        Assert.Equal(("anna", "concurrent", 2), (row.User, row.Level, row.DistinctIps));
        Assert.Single(log.Entries, e => e.Message.Contains("Account sharing?"));   // logged once for the same sighting
        Assert.Empty(fake.SentSnapshot());                                            // reports only
    }

    [Fact]
    public void Same_address_or_local_or_not_playing_is_not_a_signal()
    {
        foreach (var (ip1, ip2, p1, p2) in new[]
        {
            ("8.8.8.8", "8.8.8.8", true, true),            // same address (one household)
            ("8.8.8.8", "192.168.1.5", true, true),        // one is local
            ("8.8.8.8", "1.1.1.1", true, false),           // only one is playing
        })
        {
            var (manager, fake) = SessionManagerFake.Create();
            var service = new AccountsService(manager, new ListLogger<AccountsService>(), new AccountActivityStore(null), () => new PluginConfiguration(), () => [], () => T0);
            SameUserTwoIps(fake, manager, ip1, ip2, p1, p2);
            service.Tick();
            Assert.Empty(service.GetSnapshot().Sharing);
        }
    }

    [Fact]
    public void Proxy_addresses_are_not_counted_and_the_report_says_so()
    {
        var (manager, fake) = SessionManagerFake.Create();
        var service = new AccountsService(manager, new ListLogger<AccountsService>(), new AccountActivityStore(null), () => new PluginConfiguration(), () => [], () => T0);
        SameUserTwoIps(fake, manager, "100.64.0.2", "100.64.0.3");   // the tunnel's own addresses

        service.Tick();

        var snapshot = service.GetSnapshot();
        Assert.Empty(snapshot.Sharing);
        Assert.True(snapshot.ProxyHint);
    }

    [Fact]
    public void Switched_off_or_ignored_users_record_nothing()
    {
        var (manager, fake) = SessionManagerFake.Create();
        var config = new PluginConfiguration { AccountSharingEnabled = false };
        var service = new AccountsService(manager, new ListLogger<AccountsService>(), new AccountActivityStore(null), () => config, () => [], () => T0);
        SameUserTwoIps(fake, manager, "8.8.8.8", "1.1.1.1");
        service.Tick();
        Assert.Empty(service.GetSnapshot().Sharing);

        config.AccountSharingEnabled = true;
        config.AccountSharingIgnoreUsers = "Anna, someone";
        service.Tick();
        Assert.Empty(service.GetSnapshot().Sharing);
    }

    [Fact]
    public void Inactive_accounts_are_listed_never_used_first_then_the_longest_inactive()
    {
        var now = T0;
        var accounts = new List<AccountInfo>
        {
            new(Guid.NewGuid(), "active", now.UtcDateTime.AddDays(-2), now.UtcDateTime.AddDays(-2), false, false),
            new(Guid.NewGuid(), "old", now.UtcDateTime.AddDays(-45), null, false, false),
            new(Guid.NewGuid(), "ancient", now.UtcDateTime.AddDays(-200), now.UtcDateTime.AddDays(-300), false, true),
            new(Guid.NewGuid(), "never", null, null, false, false),
            new(Guid.NewGuid(), "boundary", now.UtcDateTime.AddDays(-30), null, true, false),
            new(Guid.NewGuid(), "justunder", now.UtcDateTime.AddDays(-29).AddHours(-1), null, false, false),
            new(Guid.NewGuid(), "logged-in-recently", now.UtcDateTime.AddDays(-90), now.UtcDateTime.AddDays(-1), false, false),
        };

        var rows = AccountsService.FindInactive(accounts, now, 30);

        Assert.Equal(["never", "ancient", "old", "boundary"], rows.Select(r => r.User).ToArray());
        Assert.Null(rows[0].DaysAgo);
        Assert.Null(rows[0].LastActive);
        Assert.Equal((200, true), (rows[1].DaysAgo, rows[1].Disabled));
        Assert.Equal((30, true), (rows[3].DaysAgo, rows[3].Admin));
    }

    [Fact]
    public void Snapshot_uses_the_configured_days_with_a_minimum_of_one()
    {
        var accounts = new List<AccountInfo> { new(Guid.NewGuid(), "x", T0.UtcDateTime.AddDays(-3), null, false, false) };
        var (service, _, _, config) = Build(accounts: accounts);
        config.InactiveAccountDays = 0;
        Assert.Equal((1, 1), (service.GetSnapshot().InactiveDays, service.GetSnapshot().Inactive.Count));
        config.InactiveAccountDays = 7;
        Assert.Empty(service.GetSnapshot().Inactive);
        Assert.Equal(1, service.GetSnapshot().Accounts);
    }

    [Fact]
    public void Json_names_match_what_the_settings_page_reads()
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null };
        var dto = new AccountsDto(
            true,
            [new SharingRow("u", "concurrent", 2, ["1.1.1.1"], 1, "2026-03-10T20:00:00Z", ["1.1.1.1", "2.2.2.2"])],
            false, 4, 30, 5,
            [new InactiveRow("n", null, null, false, true)]);
        Assert.Equal(
            "{\"sharingEnabled\":true,\"sharing\":[{\"user\":\"u\",\"level\":\"concurrent\",\"distinctIps\":2,\"ips\":[\"1.1.1.1\"],\"concurrentCount\":1,\"lastConcurrent\":\"2026-03-10T20:00:00Z\",\"lastConcurrentIps\":[\"1.1.1.1\",\"2.2.2.2\"]}],"
            + "\"proxyHint\":false,\"ipThreshold\":4,\"inactiveDays\":30,\"accounts\":5,\"inactive\":[{\"user\":\"n\",\"lastActive\":null,\"daysAgo\":null,\"admin\":false,\"disabled\":true}]}",
            System.Text.Json.JsonSerializer.Serialize(dto, options));

        var page = new StreamReader(typeof(AccountsDto).Assembly
            .GetManifestResourceStream("Jellyfin.Plugin.HappyFin.Configuration.configPage.html")!).ReadToEnd();
        foreach (var name in new[] { "a.sharing", "a.proxyHint", "a.inactiveDays", "a.inactive", "r.user", "r.level", "r.distinctIps", "r.concurrentCount", "r.lastConcurrent", "r.lastConcurrentIps", "r.daysAgo", "r.lastActive", "r.admin", "r.disabled" })
        {
            Assert.Contains(name, page);
        }
    }
}
