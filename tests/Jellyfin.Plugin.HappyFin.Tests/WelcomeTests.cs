using Jellyfin.Plugin.HappyFin.Configuration;
using Jellyfin.Plugin.HappyFin.Services.Welcome;
using Xunit;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class WelcomeServiceTests
{
    private static readonly Guid Existing = Guid.NewGuid();
    private static readonly Guid Newcomer = Guid.NewGuid();

    private static (WelcomeService Service, PluginConfiguration Config, List<Guid> Users) Build(
        Action<PluginConfiguration>? tweak = null, WelcomeStore? store = null)
    {
        var config = new PluginConfiguration { WelcomeEnabled = true };
        tweak?.Invoke(config);
        var users = new List<Guid> { Existing };
        var service = new WelcomeService(store ?? new WelcomeStore(null), () => config, () => users.ToList());
        return (service, config, users);
    }

    [Fact]
    public void Disabled_shows_nothing()
    {
        var (service, _, _) = Build(c => c.WelcomeEnabled = false);
        Assert.False(service.Evaluate(Newcomer, "Sam", "en").Show);
    }

    [Fact]
    public void Missing_configuration_or_empty_user_shows_nothing()
    {
        var store = new WelcomeStore(null);
        Assert.False(new WelcomeService(store, () => null, () => []).Evaluate(Newcomer, "Sam", "en").Show);
        Assert.False(Build().Service.Evaluate(Guid.Empty, "Sam", "en").Show);
    }

    [Fact]
    public void Switching_from_everyone_to_new_users_still_treats_existing_accounts_as_old()
    {
        var config = new PluginConfiguration { WelcomeVisibility = "everyone" };
        var service = new WelcomeService(new WelcomeStore(null), () => config, () => [Existing]);
        Assert.True(service.Evaluate(Guid.NewGuid(), "A", "en").Show);

        config.WelcomeVisibility = "new";
        Assert.False(service.Evaluate(Existing, "Old", "en").Show);
    }

    [Fact]
    public void Existing_users_count_as_welcomed_but_new_users_see_it_until_they_close_it()
    {
        var (service, _, users) = Build();

        Assert.False(service.Evaluate(Existing, "Old", "en").Show);   // baseline: already had an account

        users.Add(Newcomer);                                           // created later
        Assert.True(service.Evaluate(Newcomer, "Sam", "en").Show);
        Assert.True(service.Evaluate(Newcomer, "Sam", "en").Show);     // not dismissed yet: still shown (page reload, TV restart)

        service.Dismiss(Newcomer);
        Assert.False(service.Evaluate(Newcomer, "Sam", "en").Show);
        Assert.False(service.Evaluate(Existing, "Old", "en").Show);
    }

    [Fact]
    public void Everybody_sees_it_when_only_new_users_is_off()
    {
        var (service, _, _) = Build(c => c.WelcomeOnlyNewUsers = false);
        Assert.True(service.Evaluate(Existing, "Old", "en").Show);
        service.Dismiss(Existing);
        Assert.False(service.Evaluate(Existing, "Old", "en").Show);
    }

    [Fact]
    public void Raising_the_revision_shows_it_to_everybody_again()
    {
        var (service, config, _) = Build(c => c.WelcomeOnlyNewUsers = false);
        service.Dismiss(Existing);
        Assert.False(service.Evaluate(Existing, "Old", "en").Show);

        config.WelcomeRevision = 2;
        Assert.True(service.Evaluate(Existing, "Old", "en").Show);
        service.Dismiss(Existing);
        Assert.False(service.Evaluate(Existing, "Old", "en").Show);
    }

    [Fact]
    public void A_stale_revision_below_one_is_treated_as_one()
    {
        var (service, _, _) = Build(c => { c.WelcomeOnlyNewUsers = false; c.WelcomeRevision = 0; });
        Assert.True(service.Evaluate(Existing, "Old", "en").Show);
        service.Dismiss(Existing);
        Assert.False(service.Evaluate(Existing, "Old", "en").Show);
    }

    [Theory]
    [InlineData("en", "Welcome, Sam!", "Let's go")]
    [InlineData("nl", "Welkom, Sam!", "Aan de slag")]
    [InlineData("nl-NL", "Welkom, Sam!", "Aan de slag")]
    [InlineData("de-DE", "Welcome, Sam!", "Let's go")]
    [InlineData(null, "Welcome, Sam!", "Let's go")]
    public void Default_text_follows_the_viewers_language(string? language, string title, string button)
    {
        var (service, _, _) = Build(c => c.WelcomeOnlyNewUsers = false);
        var decision = service.Evaluate(Newcomer, "Sam", language);
        Assert.Equal(title, decision.Title);
        Assert.Equal(button, decision.Button);
        Assert.False(string.IsNullOrWhiteSpace(decision.Text));
    }

    [Fact]
    public void Server_language_is_used_when_the_client_sends_none()
    {
        var config = new PluginConfiguration { WelcomeEnabled = true, WelcomeOnlyNewUsers = false };
        var service = new WelcomeService(new WelcomeStore(null), () => config, () => [], () => "nl-NL");
        Assert.Equal("Welkom, Sam!", service.Evaluate(Newcomer, "Sam", null).Title);
        Assert.Equal("Welcome, Sam!", service.Evaluate(Newcomer, "Sam", "en").Title);   // the client language wins
    }

    [Fact]
    public void Custom_text_is_used_as_typed_with_the_name_filled_in()
    {
        var (service, _, _) = Build(c =>
        {
            c.WelcomeOnlyNewUsers = false;
            c.WelcomeTitle = "Hi {name}";
            c.WelcomeText = "Line 1\nLine 2 for {name}";
            c.WelcomeButton = "OK!";
        });

        var d = service.Evaluate(Newcomer, "  Sam ", "nl");
        Assert.Equal("Hi Sam", d.Title);
        Assert.Equal("Line 1\nLine 2 for Sam", d.Text);
        Assert.Equal("OK!", d.Button);
    }

    [Fact]
    public void Missing_name_does_not_leave_a_dangling_comma()
    {
        var (service, _, _) = Build(c => c.WelcomeOnlyNewUsers = false);
        Assert.Equal("Welcome!", service.Evaluate(Newcomer, null, "en").Title);
        Assert.Equal("Welkom!", service.Evaluate(Newcomer, "  ", "nl").Title);
    }

    [Fact]
    public void An_absurdly_long_text_is_cut_off()
    {
        var (service, _, _) = Build(c => { c.WelcomeOnlyNewUsers = false; c.WelcomeText = new string('x', 20_000); });
        Assert.Equal(5000, service.Evaluate(Newcomer, "Sam", "en").Text.Length);
    }

    [Fact]
    public void Markup_in_the_text_is_returned_untouched_for_the_client_to_treat_as_plain_text()
    {
        var (service, _, _) = Build(c => { c.WelcomeOnlyNewUsers = false; c.WelcomeText = "<img src=x onerror=alert(1)>"; });
        Assert.Equal("<img src=x onerror=alert(1)>", service.Evaluate(Newcomer, "Sam", "en").Text);
    }
}

public class WelcomeVisibilityTests
{
    private static readonly Guid Existing = Guid.NewGuid();
    private static readonly Guid Newcomer = Guid.NewGuid();

    private static WelcomeService Build(string visibility, PluginConfiguration? config = null)
    {
        config ??= new PluginConfiguration();
        config.WelcomeVisibility = visibility;
        return new WelcomeService(new WelcomeStore(null), () => config, () => [Existing]);
    }

    [Theory]
    [InlineData("off", WelcomeMode.Off)]
    [InlineData("new", WelcomeMode.NewUsers)]
    [InlineData("everyone", WelcomeMode.Everyone)]
    [InlineData("always", WelcomeMode.Always)]
    [InlineData(" Always ", WelcomeMode.Always)]
    [InlineData("EVERYONE", WelcomeMode.Everyone)]
    [InlineData("typo", WelcomeMode.Off)]      // a typo must never switch the message on for everybody
    public void Visibility_values_are_read_forgivingly_and_unknown_means_off(string value, WelcomeMode expected) =>
        Assert.Equal(expected, WelcomeModes.Of(new PluginConfiguration { WelcomeVisibility = value }));

    [Theory]
    [InlineData(false, true, WelcomeMode.Off)]
    [InlineData(false, false, WelcomeMode.Off)]
    [InlineData(true, true, WelcomeMode.NewUsers)]
    [InlineData(true, false, WelcomeMode.Everyone)]
    public void Settings_saved_by_the_two_checkbox_version_keep_working(bool enabled, bool onlyNew, WelcomeMode expected) =>
        Assert.Equal(expected, WelcomeModes.Of(new PluginConfiguration { WelcomeEnabled = enabled, WelcomeOnlyNewUsers = onlyNew }));

    [Fact]
    public void An_explicit_visibility_wins_over_the_old_checkboxes() =>
        Assert.Equal(WelcomeMode.Off, WelcomeModes.Of(new PluginConfiguration { WelcomeVisibility = "off", WelcomeEnabled = true }));

    [Theory]
    [InlineData(WelcomeMode.Off)]
    [InlineData(WelcomeMode.NewUsers)]
    [InlineData(WelcomeMode.Everyone)]
    [InlineData(WelcomeMode.Always)]
    public void Value_round_trips(WelcomeMode mode) =>
        Assert.Equal(mode, WelcomeModes.Of(new PluginConfiguration { WelcomeVisibility = WelcomeModes.ToValue(mode) }));

    [Fact]
    public void Off_shows_nothing_to_anybody()
    {
        var service = Build("off");
        Assert.False(service.Evaluate(Existing, "A", "en").Show);
        Assert.False(service.Evaluate(Newcomer, "B", "en").Show);
    }

    [Fact]
    public void New_users_only_skips_existing_accounts_and_shows_once()
    {
        var service = Build("new");
        Assert.False(service.Evaluate(Existing, "A", "en").Show);
        Assert.True(service.Evaluate(Newcomer, "B", "en").Show);
        service.Dismiss(Newcomer);
        Assert.False(service.Evaluate(Newcomer, "B", "en").Show);
    }

    [Fact]
    public void Everyone_shows_to_existing_accounts_once()
    {
        var service = Build("everyone");
        Assert.True(service.Evaluate(Existing, "A", "en").Show);
        service.Dismiss(Existing);
        Assert.False(service.Evaluate(Existing, "A", "en").Show);
    }

    [Fact]
    public void Always_shows_every_time_and_closing_it_is_never_remembered()
    {
        var service = Build("always");
        for (var i = 0; i < 3; i++)
        {
            Assert.True(service.Evaluate(Existing, "A", "en").Show);
            service.Dismiss(Existing);   // the web client reports the close; Always ignores it
        }

        Assert.True(service.Evaluate(Newcomer, "B", "en").Show);
    }

    [Fact]
    public void Always_leaves_no_state_behind_so_switching_to_once_only_starts_clean()
    {
        var config = new PluginConfiguration();
        var service = Build("always", config);
        service.Evaluate(Existing, "A", "en");
        service.Dismiss(Existing);

        config.WelcomeVisibility = "everyone";
        Assert.True(service.Evaluate(Existing, "A", "en").Show);   // never marked as seen while on Always
    }
}

public class WelcomeStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "happyfin-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void State_survives_a_restart()
    {
        var path = Path.Combine(_dir, "sub", "welcome.json");
        var user = Guid.NewGuid();

        var first = new WelcomeStore(path);
        first.MarkSeen([user], 3, completeBaseline: true);

        var second = new WelcomeStore(path);
        Assert.True(second.BaselineDone);
        Assert.Equal(3, second.SeenRevision(user));
        Assert.Equal(0, second.SeenRevision(Guid.NewGuid()));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void A_lower_revision_never_replaces_a_higher_one()
    {
        var store = new WelcomeStore(null);
        var user = Guid.NewGuid();
        store.MarkSeen([user], 5);
        store.MarkSeen([user], 2);
        Assert.Equal(5, store.SeenRevision(user));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("{\"Seen\": 5}")]
    public void A_corrupt_file_starts_empty_instead_of_crashing(string content)
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "welcome.json");
        File.WriteAllText(path, content);

        var store = new WelcomeStore(path);
        Assert.False(store.BaselineDone);
        Assert.Equal(0, store.SeenRevision(Guid.NewGuid()));
    }

    [Fact]
    public void An_unwritable_location_keeps_working_in_memory()
    {
        var blocker = Path.Combine(Path.GetTempPath(), "happyfin-file-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(blocker, "x");   // a FILE where a directory is needed
        try
        {
            var store = new WelcomeStore(Path.Combine(blocker, "welcome.json"));
            var user = Guid.NewGuid();
            store.MarkSeen([user], 1);
            Assert.Equal(1, store.SeenRevision(user));
        }
        finally
        {
            File.Delete(blocker);
        }
    }
}

public class IndexHtmlPatcherTests
{
    private const string Page = "<html><head></head><body dir=\"ltr\"><div id=\"reactRoot\"></div></body></html><script defer src=\"x.js\"></script>";

    [Fact]
    public void Add_puts_one_marked_tag_before_the_body_end()
    {
        var patched = IndexHtmlPatcher.Add(Page);
        Assert.True(IndexHtmlPatcher.IsPatched(patched));
        Assert.Contains("client.js\"></script><!--happyfin:welcome:end--></body>", patched);
        Assert.Contains("../HappyFin/Welcome/client.js", patched);
    }

    [Fact]
    public void Add_twice_changes_nothing_the_second_time()
    {
        var once = IndexHtmlPatcher.Add(Page);
        Assert.Equal(once, IndexHtmlPatcher.Add(once));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(once, "happyfin:welcome:start"));
    }

    [Fact]
    public void Remove_restores_the_original_exactly()
    {
        Assert.Equal(Page, IndexHtmlPatcher.Remove(IndexHtmlPatcher.Add(Page)));
        Assert.Equal(Page, IndexHtmlPatcher.Remove(Page));   // nothing to remove: unchanged
    }

    [Fact]
    public void A_document_without_a_body_is_left_alone()
    {
        const string odd = "<html>no body here</html>";
        Assert.Equal(odd, IndexHtmlPatcher.Add(odd));
    }

    [Fact]
    public void Only_the_last_body_end_is_used()
    {
        const string twice = "<body>a</body> text <body>b</body>";
        var patched = IndexHtmlPatcher.Add(twice);
        Assert.StartsWith("<body>a</body> text <body>b<!--happyfin", patched);
    }
}

public class WelcomeJsonTests
{
    [Fact]
    public void Json_names_are_the_ones_welcome_js_reads_regardless_of_naming_policy()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(
            new WelcomeDecision(true, "T", "X", "B"),
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = null });
        Assert.Equal("{\"show\":true,\"title\":\"T\",\"text\":\"X\",\"button\":\"B\"}", json);

        // ...and welcome.js really uses those names.
        var js = new StreamReader(typeof(WelcomeController).Assembly
            .GetManifestResourceStream("Jellyfin.Plugin.HappyFin.Services.Welcome.welcome.js")!).ReadToEnd();
        foreach (var name in new[] { "data.show", "data.title", "data.text", "data.button" })
        {
            Assert.Contains(name, js);
        }
    }
}
