using System.Text.Json;
using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.Donate;
using Xunit;

namespace Jellyfin.Plugin.HappyFin.Tests;

public sealed class DonateTests
{
    private readonly PluginConfiguration _config = new() { DonateEnabled = true, DonateGoalEuro = 200 };

    private DonateService Build(string? path = null) => new(path, () => _config);

    [Fact]
    public void Progress_counts_gifts_and_stops_at_100()
    {
        var s = Build();
        Assert.Null(s.Add(new GiftRequest { Amount = 25.5m, Name = "kim" }));
        var view = s.View("nl-NL");
        Assert.Equal((true, 12, "\u20ac25,50 van \u20ac200"), (view.Show, view.Percent, view.Progress));
        s.Add(new GiftRequest { Amount = 500 });
        Assert.Equal(100, s.View("en").Percent);
        Assert.Contains("goal reached", s.View("en").Progress);
    }

    [Fact]
    public void Names_are_only_shown_when_switched_on()
    {
        var s = Build();
        s.Add(new GiftRequest { Amount = 5, Name = "kim" });
        Assert.Empty(s.View("nl").Supporters);
        _config.DonateShowNames = true;
        Assert.Equal(["kim"], s.View("nl").Supporters);
    }

    [Fact]
    public void A_giver_sees_only_their_own_total_and_gets_the_diamond()
    {
        var kim = Guid.NewGuid();
        var s = Build();
        s.Add(new GiftRequest { Amount = 5, UserId = kim });
        s.Add(new GiftRequest { Amount = 2.5m, UserId = kim });
        s.Add(new GiftRequest { Amount = 20 });
        Assert.Contains("\u20ac7,50", s.View("nl", kim).Mine);
        Assert.True(s.View("nl", kim).Donor);
        Assert.False(s.View("nl", Guid.NewGuid()).Donor);
        Assert.False(s.View("nl").Donor);   // gifts without an account belong to nobody
    }

    [Fact]
    public void The_default_text_says_to_ask_for_a_tikkie()
    {
        Assert.Contains("Vraag de host om een Tikkie", Build().View("nl").Text);
    }

    [Fact]
    public void Gifts_are_saved_and_can_be_removed()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var first = Build(path);
            first.Add(new GiftRequest { Amount = 10 });
            Assert.NotNull(first.Add(new GiftRequest { Amount = 0 }));
            var second = Build(path);
            var gift = Assert.Single(second.Gifts());
            Assert.True(second.Remove(gift.Id));
            Assert.False(second.Remove(gift.Id));
            Assert.Empty(Build(path).Gifts());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Off_shows_nothing_and_the_script_reads_the_names_the_server_sends()
    {
        var on = Build().View("nl");
        _config.DonateEnabled = false;
        Assert.False(Build().View("nl").Show);

        var script = new StreamReader(typeof(DonateService).Assembly.GetManifestResourceStream("Jellyfin.Plugin.HappyFin.Services.Welcome.welcome.js")!).ReadToEnd();
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(on));
        foreach (var property in json.RootElement.EnumerateObject())
        {
            Assert.Matches($@"\b(data|donate)\.{property.Name}\b", script);
        }
    }
}
