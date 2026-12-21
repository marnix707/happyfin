using Jellyfin.Plugin.HappyFin.Services.StreamLimit;
using Xunit;

namespace Jellyfin.Plugin.HappyFin.Tests;

public class StreamLimitEnforcerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 20, 0, 0, TimeSpan.Zero);

    private static ActiveStream Ext(string id) => new(id, true);
    private static ActiveStream Loc(string id) => new(id, false);

    /// <summary>Start de streams in volgorde, elk 1 minuut na de vorige.</summary>
    private static StreamLimitEnforcer StartedInOrder(params string[] ids)
    {
        var e = new StreamLimitEnforcer();
        for (var i = 0; i < ids.Length; i++)
        {
            e.NotePlaybackStarted(ids[i], T0.AddMinutes(i));
        }

        return e;
    }

    private static DateTimeOffset Later => T0.AddHours(1);

    [Fact]
    public void At_or_below_limit_nothing_happens()
    {
        var e = StartedInOrder("a", "b");
        var r = e.Evaluate([Ext("a"), Ext("b")], limit: 2, dryRun: false, Later);
        Assert.Equal(EnforcementAction.None, r.Action);
        Assert.Equal(2, r.CountedExternalStreams);
    }

    [Fact]
    public void Over_limit_stops_the_newest_external_stream_only()
    {
        var e = StartedInOrder("a", "b", "c");
        var r = e.Evaluate([Ext("a"), Ext("b"), Ext("c")], 2, false, Later);
        Assert.Equal(EnforcementAction.Stop, r.Action);
        Assert.Equal("c", r.SessionId);
        Assert.Equal(1, r.Attempt);
    }

    [Fact]
    public void Newest_is_decided_by_start_time_not_by_list_order()
    {
        var e = StartedInOrder("a", "b", "c");
        var r = e.Evaluate([Ext("c"), Ext("a"), Ext("b")], 2, false, Later);
        Assert.Equal("c", r.SessionId);
    }

    [Fact]
    public void Local_streams_never_count_and_are_never_stopped()
    {
        var e = StartedInOrder("l1", "l2", "l3", "a", "b");
        var playing = new[] { Loc("l1"), Loc("l2"), Loc("l3"), Ext("a"), Ext("b") };

        Assert.Equal(EnforcementAction.None, e.Evaluate(playing, 2, false, Later).Action);

        var r = e.Evaluate(playing, 1, false, Later);   // nu 2 externe bij limiet 1
        Assert.Equal("b", r.SessionId);                  // nooit een lokale, ook al is die nieuwer
    }

    [Fact]
    public void A_newer_local_stream_is_not_stopped_even_if_it_is_the_newest_overall()
    {
        var e = StartedInOrder("a", "b", "local");
        var r = e.Evaluate([Ext("a"), Ext("b"), Loc("local")], 1, false, Later);
        Assert.Equal("b", r.SessionId);
    }

    [Fact]
    public void Stream_with_stop_in_flight_does_not_count_so_no_second_stream_is_stopped()
    {
        var e = StartedInOrder("a", "b", "c");
        var playing = new[] { Ext("a"), Ext("b"), Ext("c") };

        Assert.Equal("c", e.Evaluate(playing, 2, false, Later).SessionId);

        // 5 s later: client c meldt nog niet dat hij gestopt is. Zonder de rem zou nu "b" sneuvelen.
        var again = e.Evaluate(playing, 2, false, Later.AddSeconds(5));
        Assert.Equal(EnforcementAction.None, again.Action);
        Assert.Equal(2, again.CountedExternalStreams);
    }

    [Fact]
    public void Only_one_stop_per_evaluation_even_when_limit_was_lowered_a_lot()
    {
        var e = StartedInOrder("a", "b", "c", "d", "e");
        var playing = new[] { Ext("a"), Ext("b"), Ext("c"), Ext("d"), Ext("e") };

        var order = new List<string>();
        var now = Later;
        for (var i = 0; i < 4; i++)
        {
            var r = e.Evaluate(playing, 1, false, now);
            Assert.Equal(EnforcementAction.Stop, r.Action);
            order.Add(r.SessionId!);
            now = now.AddSeconds(5);
        }

        Assert.Equal(["e", "d", "c", "b"], order);   // nieuwste eerst; "a" (oudste) blijft staan
        Assert.Equal(EnforcementAction.None, e.Evaluate(playing, 1, false, now).Action);
    }

    [Fact]
    public void Ignored_stop_is_retried_after_ttl_then_given_up_after_max_attempts()
    {
        var e = StartedInOrder("a", "b");
        var playing = new[] { Ext("a"), Ext("b") };
        var now = Later;

        for (var attempt = 1; attempt <= StreamLimitEnforcer.MaxStopAttempts; attempt++)
        {
            var r = e.Evaluate(playing, 1, false, now);
            Assert.Equal(EnforcementAction.Stop, r.Action);
            Assert.Equal("b", r.SessionId);
            Assert.Equal(attempt, r.Attempt);
            now = now + StreamLimitEnforcer.PendingStopTtl + TimeSpan.FromSeconds(1);
        }

        var giveUp = e.Evaluate(playing, 1, false, now);
        Assert.Equal(EnforcementAction.GiveUp, giveUp.Action);
        Assert.Equal("b", giveUp.SessionId);

        // Daarna: rust. En vooral: NIET alsnog de oudere stream "a" stoppen.
        for (var i = 0; i < 5; i++)
        {
            now = now.AddSeconds(5);
            Assert.Equal(EnforcementAction.None, e.Evaluate(playing, 1, false, now).Action);
        }
    }

    [Fact]
    public void A_stream_that_ignores_us_does_not_get_an_older_innocent_stream_stopped()
    {
        var e = StartedInOrder("a", "b", "c");
        var playing = new[] { Ext("a"), Ext("b"), Ext("c") };
        var now = Later;

        // c negeert alle stops → opgegeven
        for (var i = 0; i <= StreamLimitEnforcer.MaxStopAttempts; i++)
        {
            e.Evaluate(playing, 2, false, now);
            now = now + StreamLimitEnforcer.PendingStopTtl + TimeSpan.FromSeconds(1);
        }

        var r = e.Evaluate(playing, 2, false, now);
        Assert.Equal(EnforcementAction.None, r.Action);
        Assert.DoesNotContain(r.SessionId ?? string.Empty, new[] { "a", "b" });
    }

    [Fact]
    public void A_stopped_stream_that_really_stopped_frees_its_slot_and_state()
    {
        var e = StartedInOrder("a", "b", "c");
        Assert.Equal("c", e.Evaluate([Ext("a"), Ext("b"), Ext("c")], 2, false, Later).SessionId);

        e.NotePlaybackStopped("c");
        var r = e.Evaluate([Ext("a"), Ext("b")], 2, false, Later.AddSeconds(5));
        Assert.Equal(EnforcementAction.None, r.Action);
        Assert.Equal(2, r.CountedExternalStreams);
    }

    [Fact]
    public void Pressing_play_again_gives_a_clean_slate()
    {
        var e = StartedInOrder("a", "b");
        var playing = new[] { Ext("a"), Ext("b") };
        var now = Later;

        e.Evaluate(playing, 1, false, now);          // poging 1 op b
        e.NotePlaybackStopped("b");
        e.NotePlaybackStarted("b", now.AddSeconds(10));   // kijker probeert opnieuw

        var r = e.Evaluate(playing, 1, false, now.AddSeconds(11));
        Assert.Equal(EnforcementAction.Stop, r.Action);
        Assert.Equal(1, r.Attempt);                  // teller is gereset
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Limit_below_one_is_treated_as_one_not_as_block_everything(int limit)
    {
        var e = StartedInOrder("a");
        var r = e.Evaluate([Ext("a")], limit, false, Later);
        Assert.Equal(EnforcementAction.None, r.Action);   // 1 externe stream is bij limiet 1 toegestaan
        Assert.Equal(1, r.Limit);
    }

    [Fact]
    public void Streams_unknown_to_the_enforcer_get_a_start_time_of_now_and_ties_are_deterministic()
    {
        var e = new StreamLimitEnforcer();   // geen NotePlaybackStarted: plugin net herstart
        var playing = new[] { Ext("x"), Ext("y"), Ext("z") };

        var first = e.Evaluate(playing, 2, false, Later);
        Assert.Equal(EnforcementAction.Stop, first.Action);

        var e2 = new StreamLimitEnforcer();
        var second = e2.Evaluate(playing.Reverse().ToArray(), 2, false, Later);
        Assert.Equal(first.SessionId, second.SessionId);   // volgorde van de lijst doet er niet toe
    }

    [Fact]
    public void Sessions_that_stop_playing_are_forgotten_without_an_explicit_stop_event()
    {
        var e = StartedInOrder("a", "b");
        e.Evaluate([Ext("a"), Ext("b")], 1, false, Later);    // b krijgt stop + pending

        e.Evaluate([Ext("a")], 1, false, Later.AddSeconds(5)); // b is weg uit de lijst → opgeruimd

        // b begint later opnieuw zonder dat wij het event zagen: moet als nieuwe stream tellen
        var r = e.Evaluate([Ext("a"), Ext("b")], 1, false, Later.AddSeconds(10));
        Assert.Equal("b", r.SessionId);
        Assert.Equal(1, r.Attempt);
    }

    // ---------------- proefdraaien ----------------

    [Fact]
    public void Dry_run_reports_each_excess_stream_once_and_builds_no_state()
    {
        var e = StartedInOrder("a", "b", "c");
        var playing = new[] { Ext("a"), Ext("b"), Ext("c") };

        var r1 = e.Evaluate(playing, 2, dryRun: true, Later);
        Assert.Equal(EnforcementAction.Stop, r1.Action);
        Assert.Equal("c", r1.SessionId);

        // Volgende rondes: niet opnieuw dezelfde melding (geen logspam elke 5 s)...
        for (var i = 1; i <= 5; i++)
        {
            Assert.Equal(EnforcementAction.None, e.Evaluate(playing, 2, true, Later.AddSeconds(5 * i)).Action);
        }

        // ...en er is niets "gepland": de stream telt nog gewoon mee.
        Assert.Equal(3, e.Evaluate(playing, 2, true, Later.AddMinutes(5)).CountedExternalStreams);
    }

    [Fact]
    public void Dry_run_reports_again_after_the_situation_normalised_and_got_exceeded_again()
    {
        var e = StartedInOrder("a", "b", "c");
        var three = new[] { Ext("a"), Ext("b"), Ext("c") };
        var two = new[] { Ext("a"), Ext("b") };

        Assert.Equal(EnforcementAction.Stop, e.Evaluate(three, 2, true, Later).Action);
        Assert.Equal(EnforcementAction.None, e.Evaluate(two, 2, true, Later.AddSeconds(5)).Action);
        e.NotePlaybackStarted("c", Later.AddSeconds(6));
        Assert.Equal(EnforcementAction.Stop, e.Evaluate(three, 2, true, Later.AddSeconds(10)).Action);
    }

    [Fact]
    public void Reset_forgets_everything()
    {
        var e = StartedInOrder("a", "b");
        var playing = new[] { Ext("a"), Ext("b") };
        e.Evaluate(playing, 1, false, Later);   // b pending
        e.Reset();

        var r = e.Evaluate(playing, 1, false, Later.AddSeconds(1));
        Assert.Equal(EnforcementAction.Stop, r.Action);
        Assert.Equal(1, r.Attempt);
    }

    [Fact]
    public void A_stream_that_cannot_be_controlled_burns_no_attempts_and_is_reported_once()
    {
        var e = StartedInOrder("a", "b");
        var now = Later;
        var loose = new[] { Ext("a"), new ActiveStream("b", true, CanStop: false) };

        Assert.Equal(EnforcementAction.NotControllable, e.Evaluate(loose, 1, false, now).Action);
        for (var i = 0; i < 20; i++)   // way more than MaxStopAttempts checks
        {
            now = now.AddSeconds(5);
            Assert.Equal(EnforcementAction.None, e.Evaluate(loose, 1, false, now).Action);
        }

        // as soon as it can be controlled: a normal first attempt (not "given up", not "pending")
        var r = e.Evaluate([Ext("a"), Ext("b")], 1, false, now.AddSeconds(5));
        Assert.Equal(EnforcementAction.Stop, r.Action);
        Assert.Equal("b", r.SessionId);
        Assert.Equal(1, r.Attempt);
    }

    [Fact]
    public void An_uncontrollable_newest_stream_never_gets_an_older_innocent_stream_stopped()
    {
        var e = StartedInOrder("a", "b");
        var loose = new[] { Ext("a"), new ActiveStream("b", true, CanStop: false) };
        for (var i = 0; i < 5; i++)
        {
            var r = e.Evaluate(loose, 1, false, Later.AddSeconds(5 * i));
            Assert.NotEqual("a", r.SessionId);
        }
    }

    [Fact]
    public void Given_up_stream_that_keeps_playing_gets_a_new_round_after_the_give_up_ttl()
    {
        var e = StartedInOrder("a", "b");
        var playing = new[] { Ext("a"), Ext("b") };
        var now = Later;
        for (var attempt = 1; attempt <= StreamLimitEnforcer.MaxStopAttempts; attempt++)
        {
            Assert.Equal(EnforcementAction.Stop, e.Evaluate(playing, 1, false, now).Action);
            now = now + StreamLimitEnforcer.PendingStopTtl + TimeSpan.FromSeconds(1);
        }

        Assert.Equal(EnforcementAction.GiveUp, e.Evaluate(playing, 1, false, now).Action);
        Assert.Equal(EnforcementAction.None, e.Evaluate(playing, 1, false, now.AddMinutes(1)).Action);   // quiet for a while

        var again = e.Evaluate(playing, 1, false, now + StreamLimitEnforcer.GiveUpTtl + TimeSpan.FromSeconds(1));
        Assert.Equal(EnforcementAction.Stop, again.Action);
        Assert.Equal(1, again.Attempt);   // fresh round of attempts
    }
}
