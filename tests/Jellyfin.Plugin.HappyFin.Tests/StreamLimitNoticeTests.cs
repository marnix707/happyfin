using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Xunit;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class StreamLimitNoticeTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 20, 0, 0, TimeSpan.Zero);
    private static StreamLimitNotice Notice(params WatcherInfo[] w) => new(2, w, T0);
    private static readonly WatcherInfo Alex = new("Alex", "Some Movie", "Living room TV");

    [Fact]
    public void Store_hands_a_notice_over_once_and_per_user_and_device()
    {
        var store = new StreamLimitNoticeStore();
        var user = Guid.NewGuid();
        var key = StreamLimitNoticeStore.Key(user, "tv");
        store.Post(key, Notice(Alex));

        Assert.Null(store.Take(StreamLimitNoticeStore.Key(user, "phone"), T0));              // other device: nothing
        Assert.Null(store.Take(StreamLimitNoticeStore.Key(Guid.NewGuid(), "tv"), T0));       // other user: nothing
        Assert.NotNull(store.Take(key, T0));
        Assert.Null(store.Take(key, T0));                                                      // once
    }

    [Fact]
    public void Store_drops_old_notices_and_forgets_devices_that_stopped_polling()
    {
        var store = new StreamLimitNoticeStore();
        var key = StreamLimitNoticeStore.Key(Guid.NewGuid(), "tv");
        store.Post(key, Notice());
        Assert.Null(store.Take(key, T0 + StreamLimitNoticeStore.NoticeTtl + TimeSpan.FromSeconds(1)));

        store.NotePoll(key, T0);
        Assert.True(store.IsPolling(key, T0.AddSeconds(10)));
        Assert.False(store.IsPolling(key, T0.AddSeconds(21)));
        Assert.False(store.IsPolling(StreamLimitNoticeStore.Key(Guid.NewGuid(), "x"), T0));
    }

    [Theory]
    [InlineData("nl-NL", "Helaas, het is vol", "Begrepen", "Nu aan het kijken")]
    [InlineData("en", "Sorry, we're full", "Got it", "Now watching")]
    [InlineData(null, "Sorry, we're full", "Got it", "Now watching")]
    public void Web_notice_is_built_in_the_language_of_the_viewer(string? lang, string title, string button, string watching)
    {
        var dto = StreamLimitNoticeBuilder.ForWeb(Notice(Alex), new PluginConfiguration(), lang);
        Assert.True(dto.Show);
        Assert.Equal(title, dto.Title);
        Assert.Equal(button, dto.Button);
        Assert.Equal(watching, dto.WatchersTitle);
        Assert.Contains("2", dto.Text);
        Assert.DoesNotContain("{limit}", dto.Text);
        Assert.Equal("Alex", Assert.Single(dto.Watchers).Name);
    }

    [Fact]
    public void Hidden_watchers_are_not_sent_and_the_text_does_not_say_these_people()
    {
        var config = new PluginConfiguration { StreamLimitShowWatchers = false };
        var web = StreamLimitNoticeBuilder.ForWeb(Notice(Alex), config, "en");
        Assert.Empty(web.Watchers);
        Assert.DoesNotContain("These people", web.Text);

        var (_, plain) = StreamLimitNoticeBuilder.ForPlain(Notice(Alex), config, "en");
        Assert.DoesNotContain("Alex", plain);
        Assert.DoesNotContain("Now watching", plain);
    }

    [Fact]
    public void Custom_text_wins_and_plain_text_drops_formatting_but_lists_the_watchers()
    {
        var config = new PluginConfiguration { StreamLimitMessageHeader = "Full!", StreamLimitMessageText = "## Sorry\nMax **{limit}** at once" };
        var (header, plain) = StreamLimitNoticeBuilder.ForPlain(Notice(Alex), config, "nl");
        Assert.Equal("Full!", header);
        Assert.StartsWith("Sorry\nMax 2 at once", plain);
        Assert.EndsWith("Nu aan het kijken:\n\u2022 Alex \u2014 Some Movie", plain);
    }

    [Fact]
    public void Json_names_are_the_ones_welcome_js_reads_regardless_of_naming_policy()
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null };
        var json = System.Text.Json.JsonSerializer.Serialize(
            new StreamLimitNoticeDto(true, "T", "X", "B", "W", [new WatcherDto("N", "I", "D")]), options);
        Assert.Equal("{\"show\":true,\"title\":\"T\",\"text\":\"X\",\"button\":\"B\",\"watchersTitle\":\"W\",\"watchers\":[{\"name\":\"N\",\"title\":\"I\",\"device\":\"D\"}],\"tone\":\"\"}", json);

        var js = new StreamReader(typeof(StreamLimitNoticeDto).Assembly
            .GetManifestResourceStream("Jellyfin.Plugin.HappyFin.Services.Welcome.welcome.js")!).ReadToEnd();
        foreach (var name in new[] { "data.show", "data.title", "data.text", "data.button", "data.watchers", "data.watchersTitle", "data.tone", "w.name", "w.title", "w.device" })
        {
            Assert.Contains(name, js);
        }

        // the settings page reads the live overview with these names
        var status = System.Text.Json.JsonSerializer.Serialize(
            new WatchingSnapshot(true, 3, 1, [new WatchingRow("u", "t", "c", "d", "ip", true, false)]), options);
        Assert.Equal("{\"enabled\":true,\"limit\":3,\"external\":1,\"rows\":[{\"user\":\"u\",\"title\":\"t\",\"client\":\"c\",\"device\":\"d\",\"ip\":\"ip\",\"external\":true,\"controllable\":false}]}", status);
    }
}
