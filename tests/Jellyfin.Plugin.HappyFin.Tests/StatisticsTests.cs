using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.Statistics;
using Xunit;
using static Jellyfin.Plugin.HappyFin.Tests.TestSessions;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class StatisticsStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 20, 0, 0, TimeSpan.Zero);
    private static readonly Guid Anna = Guid.NewGuid();
    private static readonly Guid Bram = Guid.NewGuid();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "happyfin-stats-" + Guid.NewGuid().ToString("N"));

    private static StatisticsStore Mem() => new(null, d => d.UtcDateTime);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    [Fact]
    public void Plays_watch_time_and_viewers_are_counted_per_day()
    {
        var s = Mem();
        s.RecordPlay(T0, Anna, "Anna", "Film A");
        s.RecordPlay(T0.AddHours(1), Anna, "Anna", "Film A");
        s.RecordPlay(T0.AddHours(1), Bram, "Bram", "Film B");
        s.AddWatchTime(T0, Anna, "Anna", 600);
        s.AddWatchTime(T0, Bram, "Bram", 1200);

        var today = s.GetHistory(T0, 3).Days[^1];
        Assert.Equal(("2026-03-10", 3, 30, 2), (today.Date, today.Plays, today.WatchMinutes, today.Viewers));
        Assert.Equal(("2026-03-08", 0), (s.GetHistory(T0, 3).Days[0].Date, s.GetHistory(T0, 3).Days[0].Plays));   // empty days are present, with zeros
    }

    [Fact]
    public void Rankings_use_the_last_30_days_most_watched_first()
    {
        var s = Mem();
        s.AddWatchTime(T0, Anna, "Anna", 3600);
        s.AddWatchTime(T0.AddDays(-5), Bram, "Bram", 7200);
        s.AddWatchTime(T0.AddDays(-40), Anna, "Anna", 99999);   // too old for the ranking
        s.RecordPlay(T0, Anna, "Anna", "Show");
        s.RecordPlay(T0.AddDays(-1), Bram, "Bram", "Show");
        s.RecordPlay(T0, Bram, "Bram", "Movie");

        var h = s.GetHistory(T0);
        Assert.Equal(["Bram", "Anna"], h.TopUsers.Select(u => u.Name).ToArray());
        Assert.Equal(120, h.TopUsers[0].Minutes);
        Assert.Equal(("Show", 2), (h.TopTitles[0].Name, h.TopTitles[0].Plays));
        Assert.Equal(2, h.Last30.Viewers);
        Assert.Equal(3.0, h.Last30.WatchHours);   // 1 h + 2 h; the 40-day-old time is excluded
    }

    [Fact]
    public void Peaks_are_kept_per_day_and_all_time()
    {
        var s = Mem();
        s.RecordSample(T0, streams: 2, online: 5);
        s.RecordSample(T0.AddMinutes(1), streams: 4, online: 3);
        s.RecordSample(T0.AddMinutes(2), streams: 1, online: 1);
        s.RecordSample(T0.AddDays(1), streams: 3, online: 9);

        var h = s.GetHistory(T0.AddDays(1), 2);
        Assert.Equal(4, h.Days[0].PeakStreams);
        Assert.Equal(3, h.Days[1].PeakStreams);
        Assert.Equal((4, 9), (h.Last30.PeakStreams, h.Last30.PeakOnline));
        Assert.Equal((4, "2026-03-10", "2026-03-10"), (h.AllTimePeakStreams, h.AllTimePeakDate, h.Since));
    }

    [Fact]
    public void Old_days_are_pruned_and_the_all_time_peak_is_kept()
    {
        var s = Mem();
        s.RecordSample(T0, 7, 7);
        s.AddWatchTime(T0, Anna, "Anna", 60);
        var later = T0.AddDays(StatisticsStore.RetentionDays + 5);
        s.AddWatchTime(later, Anna, "Anna", 60);
        s.Prune(later);

        Assert.Equal(1, s.GetHistory(later, StatisticsStore.RetentionDays + 10).Days.Count(d => d.WatchMinutes > 0));
        Assert.Equal(7, s.GetHistory(later).AllTimePeakStreams);
    }

    [Fact]
    public void Garbage_input_is_bounded()
    {
        var s = Mem();
        s.AddWatchTime(T0, Anna, "Anna", 0);
        s.AddWatchTime(T0, Anna, "Anna", -50);
        for (var i = 0; i < 300; i++)
        {
            s.RecordPlay(T0, Guid.NewGuid(), "u" + i, "t" + i);
        }

        s.RecordPlay(T0, Anna, new string('x', 500), new string('y', 500));
        var h = s.GetHistory(T0);
        Assert.Equal(0, h.Days[^1].WatchMinutes);
        Assert.Equal(301, h.Days[^1].Plays);            // plays are always counted...
        Assert.True(h.TopTitles.All(t => t.Name.Length <= 80));   // ...but names are capped
    }

    [Fact]
    public void Saves_atomically_and_reloads_and_survives_a_corrupt_file()
    {
        var path = Path.Combine(_dir, "sub", "stats.json");
        var s = new StatisticsStore(path, d => d.UtcDateTime);
        s.RecordPlay(T0, Anna, "Anna", "Film A");
        s.AddWatchTime(T0, Anna, "Anna", 120);
        s.RecordSample(T0, 3, 3);
        Assert.False(File.Exists(path));   // written by SaveIfDirty (the service does that), not on every change
        s.SaveIfDirty();
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));

        var again = new StatisticsStore(path, d => d.UtcDateTime).GetHistory(T0);
        Assert.Equal((1, 2, 3), (again.Last30.Plays, again.TopUsers[0].Minutes, again.AllTimePeakStreams));
        Assert.Equal("Film A", again.TopTitles[0].Name);

        File.WriteAllText(path, "{ this is not json");
        Assert.Equal(0, new StatisticsStore(path, d => d.UtcDateTime).GetHistory(T0).Last30.Plays);
    }

    [Fact]
    public void Reset_deletes_everything_also_on_disk()
    {
        var path = Path.Combine(_dir, "stats.json");
        var s = new StatisticsStore(path, d => d.UtcDateTime);
        s.RecordPlay(T0, Anna, "Anna", "Film A");
        s.SaveIfDirty();
        s.Reset();
        Assert.Equal(0, s.GetHistory(T0).Last30.Plays);
        Assert.Equal(0, new StatisticsStore(path, d => d.UtcDateTime).GetHistory(T0).Last30.Plays);
    }

    [Fact]
    public void A_day_belongs_to_the_servers_local_date()
    {
        var plus2 = new StatisticsStore(null, d => d.UtcDateTime.AddHours(2));
        plus2.RecordPlay(new DateTimeOffset(2026, 3, 10, 23, 0, 0, TimeSpan.Zero), Anna, "Anna", "x");   // 01:00 the next local day
        Assert.Equal(1, plus2.GetHistory(new DateTimeOffset(2026, 3, 11, 0, 0, 0, TimeSpan.Zero), 1).Days[0].Plays);
    }
}

public class StatisticsServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 10, 20, 0, 0, TimeSpan.Zero);

    private sealed class Clock
    {
        public DateTimeOffset Now { get; set; } = T0;
    }

    private static (StatisticsService Service, SessionManagerFake Fake, StatisticsStore Store, Clock Clock, ISessionManagerHolder Holder) Build(
        bool enabled = true,
        params (string Id, bool Playing)[] sessions)
    {
        var (manager, fake) = SessionManagerFake.Create();
        var clock = new Clock();
        foreach (var (id, playing) in sessions)
        {
            var s = Make(manager, id, "8.8.8.8", playing);
            s.LastActivityDate = clock.Now.UtcDateTime;
            fake.SessionList.Add(s);
        }

        var store = new StatisticsStore(null, d => d.UtcDateTime);
        var config = new PluginConfiguration { StatisticsEnabled = enabled };
        var service = new StatisticsService(manager, new ListLogger<StatisticsService>(), store, () => config, () => 12, () => clock.Now);
        return (service, fake, store, clock, new ISessionManagerHolder(manager));
    }

    internal sealed record ISessionManagerHolder(MediaBrowser.Controller.Session.ISessionManager Manager);

    [Fact]
    public void Tick_credits_active_watch_time_but_not_paused_time_and_notes_peaks()
    {
        var (service, fake, store, clock, _) = Build(true, ("a", true), ("b", true), ("c", false));
        fake.SessionList.Single(s => s.Id == "b").PlayState.IsPaused = true;

        service.Tick();                       // first tick credits nothing (no interval known yet)
        clock.Now = T0.AddSeconds(30);
        service.Tick();

        var h = store.GetHistory(clock.Now);
        Assert.Equal(0, h.Days[^1].WatchMinutes);   // 30 s is under a minute, check seconds through the ranking
        Assert.Equal(2, h.Days[^1].PeakStreams);    // a and b both play (paused still holds a stream)
        Assert.Equal(3, h.Last30.PeakOnline);       // a, b and c (recent activity)
        clock.Now = T0.AddSeconds(90); service.Tick(); clock.Now = T0.AddSeconds(120); service.Tick();
        Assert.Equal(2, store.GetHistory(clock.Now).Days[^1].WatchMinutes);   // only a: 30 + 60 + 30 s = 2 minutes; paused b adds nothing
    }

    [Fact]
    public void A_long_stall_never_credits_more_than_one_bounded_step()
    {
        var (service, _, store, clock, _) = Build(true, ("a", true));
        service.Tick();
        clock.Now = T0.AddHours(5);   // e.g. the machine slept
        service.Tick();
        Assert.Equal(1, store.GetHistory(clock.Now).Days[^1].WatchMinutes);   // capped at 90 s => 1 minute
    }

    [Fact]
    public void Disabled_counts_nothing()
    {
        var (service, fake, store, clock, _) = Build(false, ("a", true));
        service.Tick();
        clock.Now = T0.AddSeconds(30);
        service.Tick();
        fake.RaisePlaybackStart(fake.SessionList[0]);

        Assert.Equal(0, store.GetHistory(clock.Now).Last30.Plays);
        Assert.Equal(0, store.GetHistory(clock.Now).AllTimePeakStreams);
        Assert.False(service.GetSnapshot().Enabled);
    }

    [Fact]
    public async Task A_playback_start_is_counted_once_per_start_with_the_title()
    {
        var (service, fake, store, clock, _) = Build(true, ("a", true));
        await service.StartAsync(CancellationToken.None);
        fake.RaisePlaybackStart(fake.SessionList[0]);
        fake.RaisePlaybackStart(fake.SessionList[0]);
        await service.StopAsync(CancellationToken.None);
        fake.RaisePlaybackStart(fake.SessionList[0]);   // after stopping: unsubscribed

        var h = store.GetHistory(clock.Now);
        Assert.Equal(2, h.Last30.Plays);
        Assert.Equal(("Movie a", 2), (h.TopTitles[0].Name, h.TopTitles[0].Plays));
        Assert.Equal(0, fake.Subscribers);
    }

    [Fact]
    public void Snapshot_has_the_live_numbers()
    {
        var (service, _, _, _, _) = Build(true, ("a", true), ("b", false), ("c", false));
        var snapshot = service.GetSnapshot();
        Assert.Equal((12, 3, 1), (snapshot.Users, snapshot.Online, snapshot.Watching));
        Assert.Equal(14, snapshot.Days.Count);
    }

    [Fact]
    public void Sessions_that_were_idle_for_a_long_time_are_not_online()
    {
        var (service, fake, _, _, _) = Build(true, ("a", false));
        fake.SessionList[0].LastActivityDate = T0.UtcDateTime.AddMinutes(-30);
        Assert.Equal(0, service.GetSnapshot().Online);
    }

    [Fact]
    public void Json_names_match_what_the_settings_page_reads()
    {
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null };
        var dto = new StatisticsDto(
            true, 1, 2, 3,
            [new StatsDayRow("2026-03-10", 4, 3, 5, 6, 7, "20:30", 8, "21:00")],
            new StatsSummary(8, 7, 9.5, 10, 11, 12),
            [new StatsTopRow("u", 1, 1, 2)],
            [new StatsTopRow("t", 3, 2, 0)],
            13, "2026-03-09", "2026-01-01", 30, 0);
        Assert.Equal(
            "{\"enabled\":true,\"users\":1,\"online\":2,\"watching\":3,\"days\":[{\"date\":\"2026-03-10\",\"plays\":4,\"watched\":3,\"watchMinutes\":5,\"viewers\":6,\"peakStreams\":7,\"peakStreamsAt\":\"20:30\",\"peakOnline\":8,\"peakOnlineAt\":\"21:00\"}],"
            + "\"last30\":{\"plays\":8,\"watched\":7,\"watchHours\":9.5,\"viewers\":10,\"peakStreams\":11,\"peakOnline\":12},"
            + "\"topUsers\":[{\"name\":\"u\",\"plays\":1,\"watched\":1,\"minutes\":2}],\"topTitles\":[{\"name\":\"t\",\"plays\":3,\"watched\":2,\"minutes\":0}],"
            + "\"allTimePeakStreams\":13,\"allTimePeakDate\":\"2026-03-09\",\"since\":\"2026-01-01\",\"watchedSeconds\":30,\"watchedPercent\":0}",
            System.Text.Json.JsonSerializer.Serialize(dto, options));

        var page = new StreamReader(typeof(StatisticsDto).Assembly
            .GetManifestResourceStream("Jellyfin.Plugin.HappyFin.Configuration.configPage.html")!).ReadToEnd();
        foreach (var name in new[] { "d.users", "d.online", "d.watching", "d.days", "d.last30", "d.topUsers", "d.topTitles", "d.allTimePeakStreams", "d.since", "x.watchMinutes", "x.plays", "x.peakStreams", "x.viewers", "x.date", "x.watched", "x.peakOnline", "x.peakStreamsAt", "d.watchedSeconds" })
        {
            Assert.Contains(name, page);
        }
    }
}
