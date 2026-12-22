using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Jellyfin.Plugin.HappyFin.Services.Subscriptions;
using MediaBrowser.Model.Session;
using Xunit;
using static Jellyfin.Plugin.HappyFin.Tests.TestSessions;

namespace Jellyfin.Plugin.HappyFin.Tests;

public sealed class SubscriptionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Folder = Guid.NewGuid();
    private static readonly AccountAccess Normal = new(false, true, true, false, [Folder], true, [], true);

    private sealed class Policies : IAccountPolicies
    {
        public Dictionary<Guid, SubscriberAccount> Accounts { get; } = [];

        public bool Fail { get; set; }

        public IReadOnlyList<SubscriberAccount> All() => Accounts.Values.ToList();

        public SubscriberAccount? Get(Guid userId) => Accounts.GetValueOrDefault(userId);

        public Task SetAccessAsync(Guid userId, AccountAccess access)
        {
            if (Fail)
            {
                throw new InvalidOperationException("test");
            }

            Accounts[userId] = Accounts[userId] with { Access = access };
            return Task.CompletedTask;
        }

        public Task SetBitrateAsync(Guid userId, int bitsPerSecond)
        {
            Accounts[userId] = Accounts[userId] with { BitrateLimit = bitsPerSecond };
            return Task.CompletedTask;
        }
    }

    private sealed class Rig
    {
        public required SubscriptionService Service { get; set; }

        public required Policies Policies { get; init; }

        public required SessionManagerFake Fake { get; init; }

        public required MediaBrowser.Controller.Session.ISessionManager Manager { get; init; }

        public PluginConfiguration Config { get; } = new();

        public StreamLimitNoticeStore Notices { get; } = new();

        public DateTimeOffset Now { get; set; } = T0;

        public Guid Add(string name, bool admin = false)
        {
            var id = Guid.NewGuid();
            Policies.Accounts[id] = new SubscriberAccount(id, name, admin, Normal, 0);
            return id;
        }

        public AccountAccess Access(Guid id) => Policies.Accounts[id].Access;

        public string State(Guid id) => Service.GetSnapshot().Rows.Single(r => r.Id == id.ToString("N")).State;
    }

    private static Rig Build(SubscriptionStore? store = null)
    {
        var (manager, fake) = SessionManagerFake.Create();
        var rig = new Rig { Service = null!, Policies = new Policies(), Fake = fake, Manager = manager };
        rig.Service = new SubscriptionService(manager, new ListLogger<SubscriptionService>(), rig.Policies, store ?? new SubscriptionStore(null), rig.Notices, () => rig.Config, () => "nl", () => rig.Now);
        return rig;
    }

    private static SubscriptionRequest Period(string p) => new() { Period = p };

    [Fact]
    public async Task Access_is_taken_away_at_the_end_and_given_back_exactly_when_extended()
    {
        var r = Build();
        var id = r.Add("kim");
        Assert.Null(await r.Service.SetEndAsync(id, Period("week")));
        r.Now = T0.AddDays(6);
        await r.Service.TickAsync();
        Assert.Equal(Normal, r.Access(id));

        r.Now = T0.AddDays(7);
        await r.Service.TickAsync();
        var blocked = r.Access(id);
        Assert.False(blocked.Playback);
        Assert.False(blocked.AllFolders);
        Assert.Empty(blocked.Folders);
        Assert.False(blocked.IsDisabled);
        Assert.Equal("blocked", r.State(id));

        Assert.Null(await r.Service.SetEndAsync(id, Period("month")));
        Assert.Equal(Normal, r.Access(id));   // the same folders as before, not "everything"
        Assert.Equal("active", r.State(id));
    }

    [Fact]
    public async Task A_period_adds_to_the_time_that_is_left()
    {
        var r = Build();
        var id = r.Add("kim");
        await r.Service.SetEndAsync(id, Period("week"));
        await r.Service.SetEndAsync(id, Period("week"));
        Assert.Equal(14, r.Service.GetSnapshot().Rows.Single().DaysLeft);
    }

    [Fact]
    public async Task Disable_mode_disables_and_tells_the_user_first()
    {
        var r = Build();
        r.Config.SubscriptionExpiryAction = "disable";
        var id = r.Add("kim");
        var session = Make(r.Manager, "a", "8.8.8.8");
        session.UserId = id;
        r.Fake.SessionList.Add(session);
        await r.Service.SetEndAsync(id, new SubscriptionRequest { Until = T0.AddHours(-1) });

        Assert.True(r.Access(id).IsDisabled);
        Assert.Contains(r.Fake.Sent, c => c.Kind == "message");
        Assert.Contains(r.Fake.Sent, c => c.Kind == "playstate");
        Assert.Contains(id, r.Fake.Revoked);
    }

    [Fact]
    public async Task Administrators_and_accounts_without_a_date_are_never_touched()
    {
        var r = Build();
        var boss = r.Add("boss", admin: true);
        var other = r.Add("other");
        Assert.NotNull(await r.Service.SetEndAsync(boss, Period("week")));
        r.Now = T0.AddYears(2);
        await r.Service.TickAsync();
        Assert.Equal(Normal, r.Access(boss));
        Assert.Equal(Normal, r.Access(other));
    }

    [Fact]
    public async Task Removing_the_date_or_switching_off_gives_access_back()
    {
        var r = Build();
        var one = r.Add("one");
        var two = r.Add("two");
        await r.Service.SetEndAsync(one, new SubscriptionRequest { Until = T0.AddMinutes(-1) });
        await r.Service.SetEndAsync(two, new SubscriptionRequest { Until = T0.AddMinutes(-1) });

        await r.Service.SetEndAsync(one, new SubscriptionRequest { Clear = true });
        Assert.Equal(Normal, r.Access(one));
        Assert.Equal("none", r.State(one));

        r.Config.SubscriptionsEnabled = false;
        await r.Service.TickAsync();
        Assert.Equal(Normal, r.Access(two));
        Assert.Equal("expired", r.State(two));
    }

    [Fact]
    public async Task A_failed_change_is_tried_again_and_keeps_the_original_rights()
    {
        var r = Build();
        var id = r.Add("kim");
        await r.Service.SetEndAsync(id, Period("day"));
        r.Now = T0.AddDays(2);
        r.Policies.Fail = true;
        await r.Service.TickAsync();
        Assert.Equal("expired", r.State(id));

        r.Policies.Fail = false;
        await r.Service.TickAsync();
        Assert.False(r.Access(id).Playback);
        await r.Service.SetEndAsync(id, new SubscriptionRequest { Clear = true });
        Assert.Equal(Normal, r.Access(id));
    }

    [Fact]
    public async Task The_old_rights_survive_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var first = Build(new SubscriptionStore(path));
            var id = first.Add("kim");
            await first.Service.SetEndAsync(id, new SubscriptionRequest { Until = T0.AddMinutes(-1) });

            var second = Build(new SubscriptionStore(path));
            second.Policies.Accounts[id] = first.Policies.Accounts[id];
            await second.Service.SetEndAsync(id, new SubscriptionRequest { Clear = true });
            var restored = second.Access(id);
            Assert.True(restored.Playback);
            Assert.Equal([Folder], restored.Folders);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task The_web_client_gets_a_warning_and_later_the_ended_message_once()
    {
        var r = Build();
        var id = r.Add("kim");
        await r.Service.SetEndAsync(id, Period("week"));
        Assert.Null(r.Service.NoticeFor(id, id.ToString("N") + "|tv", "nl"));

        r.Now = T0.AddDays(5);
        var soon = r.Service.NoticeFor(id, id.ToString("N") + "|tv", "nl")!;
        Assert.Equal("Je toegang stopt binnenkort", soon.Title);
        Assert.Contains("08-03-2026", soon.Text);
        Assert.Null(r.Service.NoticeFor(id, id.ToString("N") + "|tv", "nl"));

        r.Now = T0.AddDays(8);
        await r.Service.TickAsync();
        Assert.Equal("Your access has ended", r.Service.NoticeFor(id, id.ToString("N") + "|tv", "en")!.Title);
        Assert.Null(r.Service.NoticeFor(id, id.ToString("N") + "|tv", "en"));
    }

    [Fact]
    public async Task Apps_without_the_web_script_get_one_pop_up()
    {
        var r = Build();
        var id = r.Add("kim");
        await r.Service.SetEndAsync(id, Period("day"));
        var session = Make(r.Manager, "a", "8.8.8.8", playing: false);
        session.UserId = id;
        r.Fake.SessionList.Add(session);

        await r.Service.TickAsync();   // first look: give a web client time to ask itself
        Assert.Empty(r.Fake.Sent);
        await r.Service.TickAsync();
        await r.Service.TickAsync();
        var sent = Assert.Single(r.Fake.Sent);
        Assert.Contains("stopt", ((MessageCommand)sent.Command).Header);
    }

    [Theory]
    [InlineData(8, 8_000_000)]
    [InlineData(2.5, 2_500_000)]
    [InlineData(0, 0)]
    public async Task The_streaming_limit_is_stored_in_bits_per_second(double mbps, int bits)
    {
        var r = Build();
        var id = r.Add("kim");
        Assert.Null(await r.Service.SetBitrateAsync(id, mbps));
        Assert.Equal(bits, r.Policies.Accounts[id].BitrateLimit);
        Assert.NotNull(await r.Service.SetBitrateAsync(id, -1));
        Assert.NotNull(await r.Service.SetBitrateAsync(id, 5000));
    }

    [Fact]
    public void The_settings_page_uses_the_names_the_server_sends()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "build.yaml")))
        {
            dir = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar))!;
        }

        var page = File.ReadAllText(Path.Combine(dir, "Jellyfin.Plugin.HappyFin", "Configuration", "configPage.html"));
        foreach (var name in new[] { "d.rows", "d.enabled", "r.id", "r.user", "r.admin", "r.state", "r.expiresAt", "r.daysLeft", "r.mbps", "r.disabled", "period:", "until:", "clear:", "mbps:", "SubscriptionsEnabled", "SubscriptionExpiryAction", "SubscriptionWarnDays", "SubscriptionMessageTitle", "SubscriptionMessageText" })
        {
            Assert.Contains(name, page);
        }
    }
}
