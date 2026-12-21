using Jellyfin.Plugin.HappyFin.Services.Announcement;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using MediaBrowser.Model.Session;
using Xunit;
using static Jellyfin.Plugin.HappyFin.Tests.TestSessions;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class AnnouncementTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 20, 0, 0, TimeSpan.Zero);

    private static (AnnouncementService Service, SessionManagerFake Fake, StreamLimitNoticeStore Notices, Microsoft.Extensions.Logging.ILogger Log)
        Build(string? culture = "nl", params (string Id, bool Controllable)[] sessions)
    {
        var (manager, fake) = SessionManagerFake.Create();
        foreach (var (id, controllable) in sessions)
        {
            fake.SessionList.Add(Make(manager, id, "8.8.8.8", playing: false, controllable: controllable));
        }

        var notices = new StreamLimitNoticeStore();
        var log = new ListLogger<AnnouncementService>();
        return (new AnnouncementService(manager, log, notices, () => culture, () => T0), fake, notices, log);
    }

    private static AnnouncementRequest Req(string kind = "restart", int? minutes = 5, string? reason = "installing an update") =>
        new() { Kind = kind, Minutes = minutes, Reason = reason };

    [Theory]
    [InlineData("bogus", 5, "x", false)]
    [InlineData("restart", -1, "x", false)]
    [InlineData("restart", 1441, "x", false)]
    [InlineData("restart", 0, "x", true)]
    [InlineData("restart", null, null, true)]
    [InlineData("SHUTDOWN", 30, "x", true)]
    public void Requests_are_validated(string kind, int? minutes, string? reason, bool valid)
    {
        var (service, _, _, _) = Build();
        var info = service.TryCreate(new AnnouncementRequest { Kind = kind, Minutes = minutes, Reason = reason }, out var error);
        Assert.Equal(valid, info is not null);
        Assert.Equal(valid, error.Length == 0);
    }

    [Fact]
    public void Custom_needs_title_and_text_and_everything_has_a_length_cap()
    {
        var (service, _, _, _) = Build();
        Assert.Null(service.TryCreate(new AnnouncementRequest { Kind = "custom", Title = "Hi" }, out _));
        Assert.NotNull(service.TryCreate(new AnnouncementRequest { Kind = "custom", Title = "Hi", Text = "There" }, out _));
        Assert.Null(service.TryCreate(new AnnouncementRequest { Kind = "restart", Reason = new string('x', 301) }, out _));
    }

    [Theory]
    [InlineData("nl", "De server herstart zo", "over ongeveer 5 minuten", "**Reden:** installing an update")]
    [InlineData("en", "The server is restarting soon", "in about 5 minutes", "**Reason:** installing an update")]
    [InlineData("de", "The server is restarting soon", "in about 5 minutes", "**Reason:** installing an update")]
    public void Built_in_texts_follow_the_language_and_include_time_and_reason(string lang, string title, string when, string reason)
    {
        var (service, _, _, _) = Build();
        var info = service.TryCreate(Req(), out _)!;
        var (t, text) = AnnouncementTexts.Build(info, lang, T0);
        Assert.Equal(title, t);
        Assert.Contains(when, text);
        Assert.Contains(reason, text);
        Assert.DoesNotContain("{", text);
    }

    [Theory]
    [InlineData(null, "binnenkort")]
    [InlineData(0, "nu")]
    [InlineData(1, "over ongeveer 1 minuut")]
    public void Time_wording(int? minutes, string expected)
    {
        var (service, _, _, _) = Build();
        var info = service.TryCreate(Req(minutes: minutes), out _)!;
        Assert.Contains(expected, AnnouncementTexts.Build(info, "nl", T0).Text);
    }

    [Fact]
    public void The_countdown_is_counted_from_the_moment_the_viewer_sees_it()
    {
        var (service, _, _, _) = Build();
        var info = service.TryCreate(Req(minutes: 10), out _)!;
        Assert.Contains("in about 4 minutes", AnnouncementTexts.Build(info, "en", T0.AddMinutes(6)).Text);
        Assert.Contains("in a moment", AnnouncementTexts.Build(info, "en", T0.AddMinutes(11)).Text);
    }

    [Fact]
    public void Own_text_is_used_as_typed_and_plain_text_drops_the_formatting()
    {
        var (service, _, _, _) = Build();
        var info = service.TryCreate(new AnnouncementRequest { Kind = "custom", Title = "Hello", Text = "## Big\nSee **you**", Reason = "because" }, out _)!;
        var web = AnnouncementTexts.ForWeb(info, "en", T0);
        Assert.Equal("Hello", web.Title);
        Assert.Equal("warn", web.Tone);
        var (header, plain) = AnnouncementTexts.ForPlain(info, "en", T0);
        Assert.Equal("Hello", header);
        Assert.Equal("Big\nSee you\n\nReason: because", plain);
    }

    [Fact]
    public async Task Every_device_gets_it_once_also_when_it_arrives_later_and_it_stops_after_expiry()
    {
        var (service, _, _, _) = Build();
        await service.SendAsync(Req(minutes: 5), CancellationToken.None);

        Assert.NotNull(service.TakeFor("u1|tv", T0.AddSeconds(3)));
        Assert.Null(service.TakeFor("u1|tv", T0.AddSeconds(6)));         // once per device
        Assert.NotNull(service.TakeFor("u1|phone", T0.AddMinutes(4)));   // a device that opens Jellyfin later still sees it
        Assert.Null(service.TakeFor("u2|pc", T0.AddMinutes(5) + TimeSpan.FromMinutes(16)));   // long after: gone
    }

    [Fact]
    public async Task Withdrawn_announcement_is_not_shown_any_more_and_a_new_one_is_shown_again()
    {
        var (service, _, _, _) = Build();
        await service.SendAsync(Req(), CancellationToken.None);
        Assert.NotNull(service.TakeFor("k", T0));
        Assert.True(service.Clear());
        Assert.Null(service.TakeFor("other", T0));
        Assert.False(service.GetStatus().Active);

        await service.SendAsync(Req("maintenance"), CancellationToken.None);
        Assert.NotNull(service.TakeFor("k", T0));   // new announcement: shown again to the same device
    }

    [Fact]
    public async Task Clients_without_the_script_get_a_plain_popup_web_devices_and_uncontrollable_ones_do_not()
    {
        var (service, fake, notices, _) = Build("nl", ("web", true), ("native", true), ("nocontrol", false));
        var web = fake.SessionList.Single(s => s.Id == "web");
        notices.NotePoll(StreamLimitNoticeStore.Key(web.UserId, web.DeviceId), T0);   // this one runs our script

        var result = await service.SendAsync(Req(), CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(1, result.WebDevices);
        Assert.Equal(1, result.NativeSent);
        var sent = Assert.Single(fake.SentSnapshot());
        Assert.Equal("native", sent.TargetSessionId);
        var message = Assert.IsType<MessageCommand>(sent.Command);
        Assert.Equal("De server herstart zo", message.Header);
        Assert.Contains("Reden: installing an update", message.Text);
        Assert.DoesNotContain("**", message.Text);

        // the pop-up counts as delivered: the native device does not get it a second time through polling
        var native = fake.SessionList.Single(s => s.Id == "native");
        Assert.Null(service.TakeFor(StreamLimitNoticeStore.Key(native.UserId, native.DeviceId), T0));
    }

    [Fact]
    public async Task The_senders_own_device_gets_no_popup_for_its_own_message()
    {
        var (service, fake, _, _) = Build("nl", ("admin", true), ("other", true));
        var admin = fake.SessionList.Single(s => s.Id == "admin");
        var key = StreamLimitNoticeStore.Key(admin.UserId, admin.DeviceId);

        var result = await service.SendAsync(Req(), CancellationToken.None, key);

        Assert.Equal(1, result.NativeSent);
        Assert.Equal("other", Assert.Single(fake.SentSnapshot()).TargetSessionId);
        Assert.Null(service.TakeFor(key, T0));   // and not through polling either
        Assert.NotNull(service.TakeFor("someone-else", T0));
    }

    [Fact]
    public async Task A_bad_request_sends_nothing()
    {
        var (service, fake, _, _) = Build("nl", ("a", true));
        var result = await service.SendAsync(Req("bogus"), CancellationToken.None);
        Assert.False(result.Ok);
        Assert.Empty(fake.SentSnapshot());
        Assert.False(service.GetStatus().Active);
    }

    [Fact]
    public async Task Status_reports_minutes_left_and_how_many_devices_saw_it()
    {
        var (service, _, _, _) = Build();
        await service.SendAsync(Req(minutes: 5), CancellationToken.None);
        service.TakeFor("a", T0);
        service.TakeFor("b", T0);
        var st = service.GetStatus();
        Assert.True(st.Active);
        Assert.Equal("restart", st.Kind);
        Assert.Equal(5, st.MinutesLeft);
        Assert.Equal(2, st.SeenBy);
    }

    [Fact]
    public void Json_names_match_what_the_settings_page_reads_and_sends()
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null };
        var req = System.Text.Json.JsonSerializer.Deserialize<AnnouncementRequest>(
            "{\"kind\":\"shutdown\",\"minutes\":7,\"reason\":\"r\",\"title\":\"t\",\"text\":\"x\"}", options)!;
        Assert.Equal(("shutdown", 7, "r", "t", "x"), (req.Kind, req.Minutes, req.Reason, req.Title, req.Text));
        Assert.Equal("{\"ok\":true,\"error\":\"\",\"webDevices\":1,\"nativeSent\":2}",
            System.Text.Json.JsonSerializer.Serialize(new AnnouncementSendResult(true, string.Empty, 1, 2), options));
        Assert.Equal("{\"active\":true,\"kind\":\"restart\",\"reason\":\"r\",\"minutesLeft\":3,\"seenBy\":4}",
            System.Text.Json.JsonSerializer.Serialize(new AnnouncementStatus(true, "restart", "r", 3, 4), options));
    }
}
