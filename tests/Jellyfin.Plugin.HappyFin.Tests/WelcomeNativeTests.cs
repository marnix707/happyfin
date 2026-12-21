using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.Welcome;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class WelcomeMarkupTests
{
    [Theory]
    [InlineData("**bold** and *italic* and `code`", "bold and italic and code")]
    [InlineData("[red]warning[/red] now", "warning now")]
    [InlineData("[#ff8800]x[/#ff8800]", "x")]
    [InlineData("[green]**both**[/green]", "both")]
    [InlineData("[nope]x[/nope]", "[nope]x[/nope]")]              // unknown colour: as typed
    [InlineData("2 * 3 * 4", "2 * 3 * 4")]                        // not emphasis
    [InlineData("# Title", "Title")]
    [InlineData("### small", "small")]
    [InlineData("> quoted **text**", "quoted text")]
    [InlineData("- one\n- two", "\u2022 one\n\u2022 two")]
    [InlineData("* star bullet", "\u2022 star bullet")]
    [InlineData("1. first\n2) second", "1. first\n2. second")]
    [InlineData("a\n---\nb", "a\n\u2014\u2014\u2014\nb")]
    [InlineData("a\r\nb", "a\nb")]
    [InlineData("<b>html</b> stays text", "<b>html</b> stays text")]
    [InlineData("", "")]
    public void Markup_becomes_plain_text(string markup, string expected) =>
        Assert.Equal(expected, WelcomeMarkup.ToPlainText(markup));

    [Fact]
    public void Null_is_empty() => Assert.Equal(string.Empty, WelcomeMarkup.ToPlainText(null));

    [Fact]
    public void The_real_welcome_text_reads_well_as_plain_text()
    {
        const string markup = "## Voor nu is het belangrijk\n1. **Wijzig je wachtwoord** zodra je het hebt gekregen, anders wordt je account [red]automatisch verwijderd[/red].\n2. **Deel je gegevens niet.**\n\n> Vertel **nooit** wie dit host.";
        Assert.Equal(
            "Voor nu is het belangrijk\n1. Wijzig je wachtwoord zodra je het hebt gekregen, anders wordt je account automatisch verwijderd.\n2. Deel je gegevens niet.\n\nVertel nooit wie dit host.",
            WelcomeMarkup.ToPlainText(markup));
    }
}

public class WelcomeNativeNotifierTests
{
    private static readonly Guid User = Guid.NewGuid();
    private static DateTime _now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static (WelcomeNativeNotifier Notifier, SessionManagerFake Fake, PluginConfiguration Config, ISessionManager Manager) Build(
        Action<PluginConfiguration>? tweak = null)
    {
        _now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var config = new PluginConfiguration { WelcomeVisibility = "everyone" };
        tweak?.Invoke(config);
        var (manager, fake) = SessionManagerFake.Create();
        var welcome = new WelcomeService(new WelcomeStore(null), () => config, () => []);
        var notifier = new WelcomeNativeNotifier(manager, welcome, () => config, () => _now, NullLogger<WelcomeNativeNotifier>.Instance);
        return (notifier, fake, config, manager);
    }

    private static SessionInfo Streamyfin(ISessionManager manager, string id = "s1", bool playing = false, bool controllable = true, string client = "Streamyfin", Guid? user = null)
    {
        var session = TestSessions.Make(manager, id, "203.0.113.5", playing, controllable);
        session.Client = client;
        session.UserId = user ?? User;
        return session;
    }

    [Fact]
    public async Task A_listed_native_app_gets_the_message_as_plain_text_with_its_title()
    {
        var (notifier, fake, config, manager) = Build(c =>
        {
            c.WelcomeTitle = "Hi {name}!";
            c.WelcomeText = "## Rules\n1. **Be nice**\n2. [red]No sharing[/red]";
        });

        Assert.True(await notifier.HandleAsync(Streamyfin(manager), CancellationToken.None));

        var sent = Assert.Single(fake.SentSnapshot());
        Assert.Equal("message", sent.Kind);
        Assert.Equal("s1", sent.TargetSessionId);
        var message = Assert.IsType<MessageCommand>(sent.Command);
        Assert.Equal("Hi user-s1!", message.Header);
        Assert.Equal("Rules\n1. Be nice\n2. No sharing", message.Text);
        Assert.NotNull(config);
    }

    [Fact]
    public async Task Once_only_modes_send_it_once_and_remember_it()
    {
        var (notifier, fake, _, manager) = Build();
        var session = Streamyfin(manager);

        Assert.True(await notifier.HandleAsync(session, CancellationToken.None));
        _now += TimeSpan.FromHours(5);
        Assert.False(await notifier.HandleAsync(session, CancellationToken.None));   // reconnect later: already welcomed
        Assert.Single(fake.SentSnapshot());
    }

    [Fact]
    public async Task Always_sends_again_after_the_pause_but_not_for_quick_reconnects()
    {
        var (notifier, fake, _, manager) = Build(c => c.WelcomeVisibility = "always");
        var session = Streamyfin(manager);

        Assert.True(await notifier.HandleAsync(session, CancellationToken.None));
        _now += TimeSpan.FromMinutes(5);
        Assert.False(await notifier.HandleAsync(session, CancellationToken.None));   // socket flapping
        _now += TimeSpan.FromMinutes(40);
        Assert.True(await notifier.HandleAsync(session, CancellationToken.None));    // app opened again later
        Assert.Equal(2, fake.SentSnapshot().Count);
    }

    [Fact]
    public async Task New_users_mode_skips_accounts_that_already_existed()
    {
        _now = DateTime.UtcNow;
        var config = new PluginConfiguration { WelcomeVisibility = "new" };
        var (manager, fake) = SessionManagerFake.Create();
        var welcome = new WelcomeService(new WelcomeStore(null), () => config, () => [User]);   // User already exists
        var notifier = new WelcomeNativeNotifier(manager, welcome, () => config, () => _now, NullLogger<WelcomeNativeNotifier>.Instance);

        Assert.False(await notifier.HandleAsync(Streamyfin(manager), CancellationToken.None));
        Assert.True(await notifier.HandleAsync(Streamyfin(manager, "s2", user: Guid.NewGuid()), CancellationToken.None));
        Assert.Single(fake.SentSnapshot());
    }

    [Theory]
    [InlineData("Jellyfin Web")]        // gets the web screen instead
    [InlineData("Swiftfin")]            // not in the list
    [InlineData("")]
    public async Task Clients_that_are_not_listed_get_nothing(string client)
    {
        var (notifier, fake, _, manager) = Build();
        Assert.False(await notifier.HandleAsync(Streamyfin(manager, client: client), CancellationToken.None));
        Assert.Empty(fake.SentSnapshot());
    }

    [Theory]
    [InlineData("streamyfin")]
    [InlineData("Streamy")]            // a part of the name is enough
    [InlineData("Findroid; Streamyfin")]
    [InlineData("Swiftfin,\nStreamyfin")]
    public async Task The_client_list_is_forgiving(string list)
    {
        var (notifier, _, _, manager) = Build(c => c.WelcomeNativeClients = list);
        Assert.True(await notifier.HandleAsync(Streamyfin(manager), CancellationToken.None));
    }

    [Fact]
    public async Task An_empty_client_list_switches_native_messages_off()
    {
        var (notifier, fake, _, manager) = Build(c => c.WelcomeNativeClients = "");
        Assert.False(await notifier.HandleAsync(Streamyfin(manager), CancellationToken.None));
        Assert.Empty(fake.SentSnapshot());
    }

    [Fact]
    public async Task Off_sends_nothing()
    {
        var (notifier, fake, _, manager) = Build(c => c.WelcomeVisibility = "off");
        Assert.False(await notifier.HandleAsync(Streamyfin(manager), CancellationToken.None));
        Assert.Empty(fake.SentSnapshot());
    }

    [Fact]
    public async Task Never_while_something_is_playing_and_it_is_still_sent_afterwards()
    {
        var (notifier, fake, _, manager) = Build();
        Assert.False(await notifier.HandleAsync(Streamyfin(manager, playing: true), CancellationToken.None));
        Assert.Empty(fake.SentSnapshot());
        Assert.True(await notifier.HandleAsync(Streamyfin(manager, playing: false), CancellationToken.None));   // next connect, nothing playing
    }

    [Fact]
    public async Task Sessions_without_a_user_or_without_remote_control_are_skipped()
    {
        var (notifier, fake, _, manager) = Build();
        var anonymous = Streamyfin(manager, "a");
        anonymous.UserId = Guid.Empty;
        Assert.False(await notifier.HandleAsync(anonymous, CancellationToken.None));
        Assert.False(await notifier.HandleAsync(Streamyfin(manager, "b", controllable: false), CancellationToken.None));
        Assert.Empty(fake.SentSnapshot());
    }

    [Fact]
    public async Task A_failed_send_is_not_remembered_as_seen_so_the_next_connect_tries_again()
    {
        var (notifier, fake, _, manager) = Build();
        var session = Streamyfin(manager);

        fake.ThrowOnMessage = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => notifier.HandleAsync(session, CancellationToken.None));

        fake.ThrowOnMessage = false;
        Assert.True(await notifier.HandleAsync(session, CancellationToken.None));
    }

    [Fact]
    public async Task Two_events_at_the_same_moment_send_it_only_once()
    {
        var (notifier, fake, _, manager) = Build();
        var session = Streamyfin(manager);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => notifier.HandleAsync(session, CancellationToken.None))));

        Assert.Equal(1, results.Count(r => r));
        Assert.Single(fake.SentSnapshot());
    }

    [Fact]
    public async Task It_subscribes_at_start_reacts_to_the_event_and_unsubscribes_at_stop()
    {
        var (notifier, fake, _, manager) = Build();
        await notifier.StartAsync(CancellationToken.None);
        Assert.NotNull(fake.ConnectedHandlers);

        fake.RaiseControllerConnected(Streamyfin(manager));
        for (var i = 0; i < 100 && fake.SentSnapshot().Count == 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Single(fake.SentSnapshot());

        await notifier.StopAsync(CancellationToken.None);
        Assert.Null(fake.ConnectedHandlers);
        Assert.Null(fake.CapabilitiesHandlers);
    }

    [Fact]
    public async Task Capabilities_reported_after_the_websocket_connected_still_trigger_the_message()
    {
        // Real order seen with Streamyfin: websocket first (cannot be controlled yet), capabilities a moment later.
        var (notifier, fake, _, manager) = Build();
        await notifier.StartAsync(CancellationToken.None);

        fake.RaiseControllerConnected(Streamyfin(manager, controllable: false));   // not controllable yet: skipped
        await Task.Delay(150);
        Assert.Empty(fake.SentSnapshot());

        fake.RaiseCapabilitiesChanged(Streamyfin(manager));                        // now it can be controlled
        for (var i = 0; i < 100 && fake.SentSnapshot().Count == 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Single(fake.SentSnapshot());
        await notifier.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_other_order_works_too_and_both_events_together_send_it_only_once()
    {
        var (notifier, fake, _, manager) = Build();
        await notifier.StartAsync(CancellationToken.None);

        var session = Streamyfin(manager);
        fake.RaiseCapabilitiesChanged(session);
        fake.RaiseControllerConnected(session);
        await Task.Delay(300);

        Assert.Single(fake.SentSnapshot());
        await notifier.StopAsync(CancellationToken.None);
    }
}
