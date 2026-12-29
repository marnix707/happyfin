using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.Bandwidth;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Session;
using Xunit;
using static Jellyfin.Plugin.HappyFin.Tests.TestSessions;

namespace Jellyfin.Plugin.HappyFin.Tests;

public sealed class BandwidthTests
{
    private const int M = 1_000_000;
    private readonly PluginConfiguration _config = new() { BandwidthEnabled = true };
    private readonly ISessionManager _manager;
    private readonly SessionManagerFake _fake;
    private readonly BandwidthService _service;
    private DateTimeOffset _now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    public BandwidthTests()
    {
        (_manager, _fake) = SessionManagerFake.Create();
        _service = new BandwidthService(_manager, new ListLogger<BandwidthService>(), ip => ip?.StartsWith("8.", StringComparison.Ordinal) == true, () => _config, () => _now);
    }

    private int? Ask(string device, string ip = "8.8.8.8", int? requested = null) =>
        _service.Request(Guid.NewGuid(), device, ip, requested)?.BitsPerSecond;

    private SessionInfo Play(string id, int bits, string ip = "8.8.4.4")
    {
        var s = Make(_manager, id, ip);
        s.PlayState = new PlayerStateInfo { PlayMethod = PlayMethod.Transcode };
        s.TranscodingInfo = new TranscodingInfo { Bitrate = bits };
        _fake.SessionList.Add(s);
        return s;
    }

    [Fact]
    public void The_first_viewer_gets_everything_and_the_next_one_what_is_left()
    {
        Assert.Equal(45 * M, Ask("a"));
        Play("x", 10 * M);
        _now = _now.AddMinutes(1);   // the request above never started
        Assert.Equal(35 * M, Ask("b"));
    }

    [Fact]
    public void A_granted_stream_counts_until_the_player_should_have_started()
    {
        _config.BandwidthMaxPerStreamMbps = 25;
        Assert.Equal(25 * M, Ask("a"));
        Assert.Equal(20 * M, Ask("b"));
        _now = _now.AddSeconds(31);
        Assert.Equal(25 * M, Ask("c"));
    }

    [Fact]
    public void Full_gives_the_minimum_or_refuses()
    {
        Play("x", 44 * M);
        Assert.Equal(6 * M, Ask("a"));
        _config.BandwidthWhenFull = "refuse";
        Assert.True(_service.Request(Guid.NewGuid(), "b", "8.8.8.8", null)!.Refused);
    }

    [Fact]
    public void Home_viewers_are_left_alone_and_do_not_count()
    {
        Play("home", 40 * M, "192.168.1.5");
        Assert.Null(Ask("a", "192.168.1.6"));
        Assert.Equal(45 * M, Ask("b"));
    }

    [Fact]
    public void A_device_does_not_count_against_itself_and_never_gets_more_than_it_asks()
    {
        var mine = Play("x", 30 * M);
        Assert.Equal(45 * M, _service.Request(mine.UserId, mine.DeviceId, "8.8.8.8", null)!.BitsPerSecond);
        Assert.Equal(4 * M, Ask("y", requested: 4 * M));
    }

    [Fact]
    public void Switched_off_means_untouched()
    {
        _config.BandwidthEnabled = false;
        Assert.Null(Ask("a"));
    }

    [Fact]
    public void A_stopped_stream_frees_its_share_and_the_overview_shows_the_use()
    {
        var user = Guid.NewGuid();
        _config.BandwidthMaxPerStreamMbps = 30;
        _service.Request(user, "dev-x", "8.8.8.8", null);
        var s = Play("x", 12 * M);
        s.UserId = user;
        Assert.Equal(12, _service.GetSnapshot().Used);
        _fake.SessionList.Clear();
        Assert.Equal(0, _service.GetSnapshot().Used);
    }
}
