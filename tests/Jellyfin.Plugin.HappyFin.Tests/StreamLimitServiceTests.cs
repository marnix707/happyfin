using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;
using Xunit;
using static Jellyfin.Plugin.HappyFin.Tests.TestSessions;

namespace Jellyfin.Plugin.HappyFin.Tests;

/// <summary>
/// End-to-end tests van de Jellyfin-koppeling: echte <c>SessionInfo</c>-objecten, een
/// fake <c>ISessionManager</c>, and the real service. Proves what is actually sent to the
/// clients.
/// </summary>
public class StreamLimitServiceTests
{
    private const string External1 = "8.8.8.8";
    private const string External2 = "1.1.1.1";
    private const string External3 = "9.9.9.9";
    private const string Lan = "192.168.1.20";

    private static (StreamLimitService Service, SessionManagerFake Fake, ListLogger<StreamLimitService> Log, Microsoft.Extensions.Logging.ILogger Logger)
        Build(PluginConfiguration? config, params (string Id, string? Ip)[] sessions)
    {
        var (manager, fake) = SessionManagerFake.Create();
        foreach (var (id, ip) in sessions)
        {
            fake.SessionList.Add(Make(manager, id, ip));
        }

        var log = new ListLogger<StreamLimitService>();
        return (new StreamLimitService(manager, log, () => config), fake, log, log);
    }

    private static async Task Eval(StreamLimitService service) =>
        await service.EvaluateAsync(CancellationToken.None);

    [Fact]
    public void Dependency_injection_sees_exactly_one_public_constructor()
    {
        // Twee publieke constructors zou DI dubbelzinnig of fout kunnen laten kiezen.
        Assert.Single(typeof(StreamLimitService).GetConstructors());
    }

    [Fact]
    public async Task Active_mode_sends_message_then_stop_to_the_newest_external_stream_only()
    {
        var (service, fake, _, _) = Build(ActiveConfig(limit: 2), ("a", External1), ("b", External2), ("c", External3));

        // Tijden bepalen "nieuwste": a, b, c komen in die volgorde binnen.
        await StartInOrder(service, fake);
        await WaitFor(() => fake.SentSnapshot().Any(c => c.Kind == "playstate"));
        await service.StopAsync(CancellationToken.None);

        var sent = fake.SentSnapshot();
        Assert.Equal(2, sent.Count);                                   // 1 melding + 1 stop, niet meer
        Assert.Equal(["message", "playstate"], sent.Select(c => c.Kind).ToArray());   // eerst melden, dan stoppen
        Assert.All(sent, c => Assert.Equal("c", c.TargetSessionId));   // alleen de nieuwste
        Assert.All(sent, c => Assert.Equal("c", c.ControllingSessionId));

        var stop = Assert.IsType<PlaystateRequest>(sent[1].Command);
        Assert.Equal(PlaystateCommand.Stop, stop.Command);

        var message = Assert.IsType<MessageCommand>(sent[0].Command);
        Assert.Contains("2", message.Text);               // {limit} is ingevuld
        Assert.DoesNotContain("{limit}", message.Text);
        Assert.False(string.IsNullOrWhiteSpace(message.Header));
    }

    private static async Task<MessageCommand> NotificationFor(string? culture, Action<PluginConfiguration>? tweak = null)
    {
        var config = ActiveConfig(1);
        tweak?.Invoke(config);
        var (manager, fake) = SessionManagerFake.Create();
        fake.SessionList.Add(Make(manager, "a", External1));
        fake.SessionList.Add(Make(manager, "b", External2));
        var service = new StreamLimitService(manager, new ListLogger<StreamLimitService>(), () => config, () => culture);
        await StartInOrder(service, fake);
        await WaitFor(() => fake.SentSnapshot().Any(c => c.Kind == "message"));
        await service.StopAsync(CancellationToken.None);
        return Assert.IsType<MessageCommand>(fake.SentSnapshot().First(c => c.Kind == "message").Command);
    }

    [Theory]
    [InlineData("nl", "Helaas, het is vol", "Joh, deze mensen zijn nu aan het kijken")]
    [InlineData("nl-NL", "Helaas, het is vol", "Joh, deze mensen zijn nu aan het kijken")]
    [InlineData("en-US", "Sorry, we're full", "These people are watching right now")]
    [InlineData("de-DE", "Sorry, we're full", "These people are watching right now")]   // unsupported -> English
    [InlineData(null, "Sorry, we're full", "These people are watching right now")]
    public async Task Default_notification_follows_the_server_language(string? culture, string header, string textStart)
    {
        var m = await NotificationFor(culture);
        Assert.Equal(header, m.Header);
        Assert.StartsWith(textStart, m.Text);
        Assert.DoesNotContain("{limit}", m.Text);
    }

    [Fact]
    public async Task Custom_notification_text_is_sent_as_typed_regardless_of_language()
    {
        var m = await NotificationFor("nl", c => { c.StreamLimitMessageHeader = "Custom header"; c.StreamLimitMessageText = "Max {limit} please"; });
        Assert.Equal("Custom header", m.Header);
        Assert.StartsWith("Max 1 please", m.Text);
        Assert.Contains("\u2022 user-a \u2014 Movie a", m.Text);   // plain pop-up: the list of watchers is added below the text
    }

    [Fact]
    public async Task Dry_run_sends_nothing_and_logs_what_would_happen_exactly_once()
    {
        var config = ActiveConfig(limit: 1);
        config.StreamLimitDryRun = true;
        var (service, fake, log, _) = Build(config, ("a", External1), ("b", External2));

        await StartInOrder(service, fake);
        await WaitFor(() => log.Entries.Any(e => e.Message.Contains("DRY RUN: this stream would")));

        for (var i = 0; i < 3; i++)
        {
            await Eval(service);   // meer controle-rondes: geen herhaling
        }

        await service.StopAsync(CancellationToken.None);

        Assert.Empty(fake.SentSnapshot());
        Assert.Single(log.Entries, e => e.Message.Contains("DRY RUN: this stream would"));
        Assert.Contains(log.Entries, e => e.Message.Contains("DRY RUN (nothing is stopped)"));
    }

    [Fact]
    public async Task Disabled_does_nothing_even_with_far_too_many_streams()
    {
        var config = ActiveConfig(limit: 1);
        config.StreamLimitEnabled = false;
        var (service, fake, _, _) = Build(config, ("a", External1), ("b", External2), ("c", External3));

        await Eval(service);

        Assert.Empty(fake.SentSnapshot());
    }

    [Fact]
    public async Task Missing_configuration_does_nothing()
    {
        var (service, fake, _, _) = Build(null, ("a", External1), ("b", External2));
        await Eval(service);
        Assert.Empty(fake.SentSnapshot());
    }

    [Fact]
    public async Task Local_streams_are_never_stopped()
    {
        var (service, fake, _, _) = Build(
            ActiveConfig(limit: 1),
            ("l1", Lan), ("l2", "10.0.0.5"), ("l3", "192.168.50.9"), ("l4", "fd12::5"), ("l5", "::1"));

        await Eval(service);

        Assert.Empty(fake.SentSnapshot());
    }

    [Fact]
    public async Task Behind_a_reverse_proxy_the_proxy_address_counts_as_external_by_default()
    {
        // Pangolin/Newt: Jellyfin only sees the tunnel/Docker address, not the viewer's IP.
        var (service, fake, _, _) = Build(
            ActiveConfig(limit: 1),
            ("viewer1", "172.18.0.1"), ("viewer2", "100.89.0.2"), ("home", Lan));

        await Eval(service);

        Assert.Single(fake.SentSnapshot(), c => c.Kind == "playstate");
    }

    [Fact]
    public async Task Sessions_with_unknown_or_unreadable_ip_are_treated_as_local_and_never_stopped()
    {
        var (service, fake, log, _) = Build(
            ActiveConfig(limit: 1),
            ("n1", null), ("n2", ""), ("n3", "garbage"), ("a", External1));

        await Eval(service);

        Assert.Empty(fake.SentSnapshot());   // alleen "a" is extern, en dat is er 1 bij limiet 1
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task Sessions_that_are_not_playing_are_ignored()
    {
        var (manager, fake) = SessionManagerFake.Create();
        fake.SessionList.Add(Make(manager, "a", External1));
        fake.SessionList.Add(Make(manager, "idle1", External2, playing: false));
        fake.SessionList.Add(Make(manager, "idle2", External3, playing: false));
        var service = new StreamLimitService(manager, new ListLogger<StreamLimitService>(), () => ActiveConfig(1));

        await Eval(service);

        Assert.Empty(fake.SentSnapshot());
    }

    [Fact]
    public async Task Ip_with_port_and_ipv4_mapped_ipv6_are_classified_correctly()
    {
        var (service, fake, _, _) = Build(
            ActiveConfig(limit: 1),
            ("lan-port", "192.168.1.9:51234"), ("lan-mapped", "::ffff:10.1.2.3"), ("ext", "[2606:4700:4700::1111]:443"));

        await Eval(service);

        Assert.Empty(fake.SentSnapshot());   // 2 lokale + 1 externe bij limiet 1 → binnen de limiet
    }

    [Fact]
    public async Task Extra_local_networks_from_config_are_honoured()
    {
        var config = ActiveConfig(limit: 1);
        config.StreamLimitExtraLocalNetworks = "100.64.0.0/10";
        config.StreamLimitProxyNetworks = string.Empty;   // no proxy: Tailscale clients are really local
        var (service, fake, _, _) = Build(config, ("ts1", "100.101.102.103"), ("ts2", "100.64.0.9"), ("ext", External1));

        await Eval(service);

        Assert.Empty(fake.SentSnapshot());   // tailscale-IP's zijn lokaal; "ext" is de enige externe
    }

    [Fact]
    public async Task Client_without_remote_control_is_not_messaged_and_is_logged_not_silently_ignored()
    {
        var (manager, fake) = SessionManagerFake.Create();
        fake.SessionList.Add(Make(manager, "a", External1));
        fake.SessionList.Add(Make(manager, "b", External2, controllable: false));
        var log = new ListLogger<StreamLimitService>();
        var service = new StreamLimitService(manager, log, () => ActiveConfig(1));
        await StartInOrder(service, fake);
        await WaitFor(() => log.Entries.Any(e => e.Message.Contains("cannot be controlled right now")));
        await service.StopAsync(CancellationToken.None);

        Assert.Empty(fake.SentSnapshot());
        Assert.Contains(log.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("cannot be controlled right now"));
    }

    [Fact]
    public async Task Notification_can_be_turned_off_and_only_the_stop_is_sent()
    {
        var config = ActiveConfig(1);
        config.StreamLimitNotifyViewer = false;
        var (service, fake, _, _) = Build(config, ("a", External1), ("b", External2));
        await StartInOrder(service, fake);
        await WaitFor(() => fake.SentSnapshot().Any());
        await service.StopAsync(CancellationToken.None);

        var sent = fake.SentSnapshot();
        Assert.Equal("playstate", Assert.Single(sent).Kind);
    }

    [Fact]
    public async Task Failing_notification_does_not_prevent_the_stop()
    {
        var (service, fake, log, _) = Build(ActiveConfig(1), ("a", External1), ("b", External2));
        fake.ThrowOnMessage = true;
        await StartInOrder(service, fake);
        await WaitFor(() => fake.SentSnapshot().Any(c => c.Kind == "playstate"));
        await service.StopAsync(CancellationToken.None);

        Assert.Equal("playstate", Assert.Single(fake.SentSnapshot()).Kind);
        Assert.Contains(log.Entries, e => e.Message.Contains("notifying the viewer failed"));
    }

    [Fact]
    public async Task Repeated_evaluations_do_not_stop_a_second_stream_while_the_first_stop_is_in_flight()
    {
        var (service, fake, _, _) = Build(ActiveConfig(2), ("a", External1), ("b", External2), ("c", External3));
        await StartInOrder(service, fake);
        await WaitFor(() => fake.SentSnapshot().Any(c => c.Kind == "playstate"));

        // c blijft in de sessielijst staan (client meldt nog niet dat hij gestopt is)
        for (var i = 0; i < 5; i++)
        {
            await Eval(service);
        }

        await service.StopAsync(CancellationToken.None);

        var stops = fake.SentSnapshot().Where(c => c.Kind == "playstate").ToList();
        Assert.Equal("c", Assert.Single(stops).TargetSessionId);
    }

    [Fact]
    public async Task Event_triggers_an_immediate_check_and_the_handlers_are_removed_on_stop()
    {
        var (service, fake, _, _) = Build(ActiveConfig(1), ("a", External1), ("b", External2));

        var started = DateTime.UtcNow;
        await StartInOrder(service, fake);
        Assert.Equal(2, fake.Subscribers);   // PlaybackStart + PlaybackStopped

        await WaitFor(() => fake.SentSnapshot().Any(c => c.Kind == "playstate"), timeoutMs: 3000);

        // Sneller dan het 5-seconden-interval → het was het event, niet de periodieke controle.
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));

        await service.StopAsync(CancellationToken.None);
        Assert.Equal(0, fake.Subscribers);
    }

    [Fact]
    public async Task Service_survives_an_exception_in_a_round()
    {
        var (manager, fake) = SessionManagerFake.Create();
        fake.SessionList.Add(Make(manager, "a", External1));
        var calls = 0;
        var log = new ListLogger<StreamLimitService>();
        var service = new StreamLimitService(manager, log, () =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                throw new InvalidOperationException("config stuk (test)");
            }

            return ActiveConfig(1);
        });

        await service.StartAsync(CancellationToken.None);
        fake.RaisePlaybackStart(fake.SessionList[0]);   // eerste ronde faalt
        await WaitFor(() => log.Entries.Any(e => e.Level == LogLevel.Error), timeoutMs: 3000);
        fake.RaisePlaybackStart(fake.SessionList[0]);   // tweede ronde moet gewoon draaien
        await WaitFor(() => Volatile.Read(ref calls) >= 3, timeoutMs: 3000);
        await service.StopAsync(CancellationToken.None);

        Assert.Contains(log.Entries, e => e.Level == LogLevel.Error);
        Assert.True(calls >= 3);
    }

    // ---------------------------------------------------------------------------------

    /// <summary>
    /// Start de service en laat de sessies één voor één binnenkomen, zoals in het echt:
    /// eerst staat er niemand te kijken, dan start a, dan b, dan c.
    /// </summary>
    [Fact]
    public async Task A_stream_without_control_is_stopped_as_soon_as_it_becomes_controllable_and_no_attempts_are_burned()
    {
        // The reported bug: right after a page refresh the session has no controller yet. Every check used to burn
        // an attempt, and after three the stream was left alone for good.
        var (manager, fake) = SessionManagerFake.Create();
        fake.SessionList.Add(Make(manager, "a", External1));
        var loose = Make(manager, "b", External2, controllable: false);
        fake.SessionList.Add(loose);
        var log = new ListLogger<StreamLimitService>();
        var service = new StreamLimitService(manager, log, () => ActiveConfig(1));
        await StartInOrder(service, fake);

        for (var i = 0; i < 6; i++)
        {
            await Eval(service);   // many checks while the session cannot be controlled
        }

        Assert.Empty(fake.SentSnapshot());
        Assert.Single(log.Entries, e => e.Message.Contains("cannot be controlled right now"));   // logged once, not every check

        loose.AddController(ControllerFake.Create());
        loose.Capabilities = new ClientCapabilities { SupportsMediaControl = true };
        await Eval(service);

        var sent = fake.SentSnapshot();
        Assert.Equal(["message", "playstate"], sent.Select(c => c.Kind).ToArray());
        Assert.All(sent, c => Assert.Equal("b", c.TargetSessionId));
        Assert.Contains(log.Entries, e => e.Message.Contains("attempt 1/"));   // the first real attempt
        await service.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_device_that_runs_the_web_script_gets_the_styled_notice_instead_of_a_plain_message()
    {
        var (manager, fake) = SessionManagerFake.Create();
        var a = Make(manager, "a", External1);
        var b = Make(manager, "b", External2);
        fake.SessionList.Add(a);
        fake.SessionList.Add(b);
        var notices = new StreamLimitNoticeStore();
        var service = new StreamLimitService(manager, new ListLogger<StreamLimitService>(), () => ActiveConfig(1), null, notices);
        var key = StreamLimitNoticeStore.Key(b.UserId, b.DeviceId);
        notices.NotePoll(key, DateTimeOffset.UtcNow);   // the script on b's device asked recently
        await StartInOrder(service, fake);
        await WaitFor(() => fake.SentSnapshot().Any(c => c.Kind == "playstate"));
        await service.StopAsync(CancellationToken.None);

        Assert.DoesNotContain(fake.SentSnapshot(), c => c.Kind == "message");   // no duplicate plain pop-up
        var notice = notices.Take(key, DateTimeOffset.UtcNow);
        Assert.NotNull(notice);
        Assert.Equal(1, notice!.Limit);
        var watcher = Assert.Single(notice.Watchers);
        Assert.Equal(("user-a", "Movie a", "device-a"), (watcher.Name, watcher.Title, watcher.Device));
        Assert.Null(notices.Take(key, DateTimeOffset.UtcNow));   // handed over once
    }

    [Fact]
    public async Task Live_overview_lists_what_plays_with_extern_local_and_control()
    {
        var (service, fake, _, _) = Build(ActiveConfig(2), ("a", External1), ("l", Lan));
        var snapshot = service.GetSnapshot();
        Assert.True(snapshot.Enabled);
        Assert.Equal(2, snapshot.Limit);
        Assert.Equal(1, snapshot.External);
        Assert.Equal([("user-a", true), ("user-l", false)], snapshot.Rows.Select(r => (r.User, r.External)).OrderBy(x => x.Item1).ToArray());
        Assert.All(snapshot.Rows, r => Assert.True(r.Controllable));
        await service.StopAsync(CancellationToken.None);
    }

    private static async Task StartInOrder(StreamLimitService service, SessionManagerFake fake)
    {
        var all = fake.SessionList.ToList();
        fake.SessionList.Clear();
        await service.StartAsync(CancellationToken.None);

        foreach (var s in all)
        {
            fake.Join(s);
            fake.RaisePlaybackStart(s);
            await Task.Delay(20);   // zodat de starttijden verschillen
        }
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Voorwaarde niet bereikt binnen " + timeoutMs + " ms.");
            }

            await Task.Delay(15);
        }
    }
}
