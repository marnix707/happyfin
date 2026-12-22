using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.Statistics;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using Xunit;
using static Jellyfin.Plugin.HappyFin.Tests.TestSessions;

namespace Jellyfin.Plugin.HappyFin.Tests;

/// <summary>Play (a start) versus watched (watched long enough), the YouTube idea.</summary>
public class WatchedTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 20, 0, 0, TimeSpan.Zero);
    private static readonly Guid Movie = Guid.NewGuid();

    private sealed class Rig
    {
        public StatisticsService Service { get; set; } = null!;
        public required StatisticsStore Store { get; init; }
        public required SessionInfo Session { get; init; }
        public required SessionManagerFake Fake { get; init; }
        public required PluginConfiguration Config { get; init; }
        public DateTimeOffset Now { get; set; } = T0;
        public Func<DateTimeOffset> Clock => () => Now;

        public (int Plays, int Watched) Today()
        {
            var d = Store.GetHistory(Now).Days.Last();
            return (d.Plays, d.Watched);
        }

        public void Advance(int seconds)
        {
            Now = Now.AddSeconds(seconds);
            Service.Tick();
        }
    }

    private static Rig Build(long? runtimeTicks = null, Guid? item = null, Action<PluginConfiguration>? tweak = null, bool start = true)
    {
        var (manager, fake) = SessionManagerFake.Create();
        var session = Make(manager, "a", "8.8.8.8");
        session.NowPlayingItem = new BaseItemDto { Id = item ?? Movie, Name = "Film", RunTimeTicks = runtimeTicks };
        session.LastActivityDate = T0.UtcDateTime;
        fake.SessionList.Add(session);
        var config = new PluginConfiguration { StatisticsEnabled = true };
        tweak?.Invoke(config);
        var store = new StatisticsStore(null, d => d.UtcDateTime);
        var full = new Rig { Store = store, Session = session, Fake = fake, Config = config, Now = T0 };
        var service = new StatisticsService(manager, new ListLogger<StatisticsService>(), store, () => config, () => 1, full.Clock);
        full.Service = service;
        service.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        service.Tick();   // first look
        if (start)
        {
            fake.StartHandlers!.Invoke(manager, new PlaybackProgressEventArgs { Session = session, Item = null! });
        }

        return full;
    }

    [Fact]
    public void A_start_is_a_play_but_only_30_seconds_of_watching_makes_it_watched()
    {
        var r = Build();
        Assert.Equal((1, 0), r.Today());
        r.Advance(20);
        Assert.Equal((1, 0), r.Today());
        r.Advance(20);   // 40 s of watching
        Assert.Equal((1, 1), r.Today());
        r.Advance(60);
        r.Advance(60);
        Assert.Equal((1, 1), r.Today());   // counted once per play
    }

    [Fact]
    public void Paused_time_does_not_count_towards_watched()
    {
        var r = Build();
        r.Session.PlayState.IsPaused = true;
        r.Advance(30);
        r.Advance(30);
        Assert.Equal((1, 0), r.Today());
        r.Session.PlayState.IsPaused = false;
        r.Advance(30);
        Assert.Equal((1, 1), r.Today());
    }

    [Fact]
    public void Stopping_between_two_measurements_still_counts_the_last_seconds()
    {
        var r = Build();
        r.Now = r.Now.AddSeconds(35);   // no timer round in between
        r.Fake.RaisePlaybackStopped(r.Session);
        Assert.Equal((1, 1), r.Today());
    }

    [Fact]
    public void Many_events_in_quick_succession_do_not_lose_watching_time()
    {
        var r = Build();
        for (var i = 0; i < 21; i++)
        {
            r.Now = r.Now.AddMilliseconds(1500);
            r.Fake.RaisePlaybackProgress(r.Session);
        }

        Assert.Equal((1, 1), r.Today());   // 31.5 s
    }

    [Fact]
    public void Progress_events_tell_exactly_when_it_was_paused()
    {
        var r = Build();
        r.Now = r.Now.AddSeconds(20);
        r.Fake.RaisePlaybackProgress(r.Session, paused: true);    // 20 s watched
        r.Now = r.Now.AddSeconds(60);
        r.Fake.RaisePlaybackProgress(r.Session, paused: false);   // the pause does not count
        Assert.Equal((1, 0), r.Today());
        r.Now = r.Now.AddSeconds(11);
        r.Fake.RaisePlaybackStopped(r.Session);                   // 31 s watched
        Assert.Equal((1, 1), r.Today());
    }

    [Fact]
    public void The_threshold_is_configurable_and_a_percentage_can_come_first()
    {
        var r = Build(tweak: c => c.StatisticsWatchedSeconds = 120);
        r.Advance(60);
        Assert.Equal((1, 0), r.Today());
        r.Advance(60);
        Assert.Equal((1, 1), r.Today());

        // 10 % of a 100 minute movie is 10 minutes; the 30 minute rule would come later, so the percentage wins.
        var p = Build(runtimeTicks: TimeSpan.FromMinutes(100).Ticks, item: Guid.NewGuid(), tweak: c => { c.StatisticsWatchedSeconds = 1800; c.StatisticsWatchedPercent = 10; });
        for (var i = 0; i < 9; i++)
        {
            p.Advance(60);
            Assert.Equal(0, p.Today().Watched);
        }

        p.Advance(60);
        p.Advance(30);
        Assert.Equal(1, p.Today().Watched);
    }

    [Fact]
    public void A_clip_shorter_than_the_threshold_counts_at_90_percent_of_its_length()
    {
        var r = Build(runtimeTicks: TimeSpan.FromSeconds(20).Ticks);
        r.Advance(10);
        Assert.Equal(0, r.Today().Watched);
        r.Advance(10);   // 20 s watched >= 18 s
        Assert.Equal(1, r.Today().Watched);
    }

    [Fact]
    public void Starting_the_same_item_again_soon_is_a_play_but_not_a_second_watched()
    {
        var r = Build();
        r.Advance(40);
        Assert.Equal((1, 1), r.Today());

        // Same person restarts the same movie 5 minutes later.
        r.Now = r.Now.AddMinutes(5);
        r.Service.Tick();
        // simulate a restart through the tracker: the item id changes and comes back
        var other = r.Session.NowPlayingItem;
        r.Session.NowPlayingItem = new BaseItemDto { Id = Guid.NewGuid(), Name = "Other" };
        r.Advance(1);    // noticed by the tick: no credit before it was seen
        r.Advance(40);
        r.Session.NowPlayingItem = other;
        r.Advance(1);
        r.Advance(40);
        r.Advance(40);

        var day = r.Store.GetHistory(r.Now).Days.Last();
        Assert.Equal(2, day.Watched);   // the first film and "Other"; the repeat of the first within 30 minutes did not count again
    }

    [Fact]
    public void Watched_is_kept_per_day_per_person_and_per_title_and_titles_rank_by_watched()
    {
        var s = new StatisticsStore(null, d => d.UtcDateTime);
        var u = Guid.NewGuid();
        s.RecordPlay(T0, u, "Anna", "A");
        s.RecordPlay(T0, u, "Anna", "A");
        s.RecordPlay(T0, u, "Anna", "B");
        s.RecordWatched(T0, u, "Anna", "B");
        var h = s.GetHistory(T0);
        Assert.Equal((3, 1), (h.Days.Last().Plays, h.Days.Last().Watched));
        Assert.Equal(("B", 1, 1), (h.TopTitles[0].Name, h.TopTitles[0].Plays, h.TopTitles[0].Watched));   // watched beats plays
        Assert.Equal((3, 1), (h.TopUsers[0].Plays, h.TopUsers[0].Watched));
        Assert.Equal((3, 1), (h.Last30.Plays, h.Last30.Watched));
    }

    [Fact]
    public void Peaks_per_day_keep_the_time_they_were_first_reached()
    {
        var s = new StatisticsStore(null, d => d.UtcDateTime);
        s.RecordSample(T0, 1, 2);
        s.RecordSample(T0.AddMinutes(30), 3, 2);
        s.RecordSample(T0.AddMinutes(60), 3, 5);
        s.RecordSample(T0.AddMinutes(90), 1, 1);
        var d = s.GetHistory(T0).Days.Last();
        Assert.Equal((3, "20:30", 5, "21:00"), (d.PeakStreams, d.PeakStreamsAt, d.PeakOnline, d.PeakOnlineAt));
    }
}
