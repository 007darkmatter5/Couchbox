using System.Text.Json;
using Couchbox.Launcher.Toast;
using Xunit;

namespace Couchbox.Tests.Toast;

internal sealed class FakePresenter : IToastPresenter
{
    public List<ToastCard> Shown { get; } = [];

    public int Hides { get; private set; }

    public ToastCard? Last => Shown.LastOrDefault();

    public void Show(ToastCard card) => Shown.Add(card);

    public void Hide() => Hides++;
}

internal sealed class FakeChime : IToastChime
{
    public int Plays { get; private set; }

    public void Play() => Plays++;
}

internal sealed class FakePause : IToastPauseSource
{
    public PauseKind Current { get; set; }
}

public class ToastEngineTests
{
    private readonly FakePresenter _screen = new();
    private readonly FakeChime _chime = new();
    private readonly FakePause _pause = new();
    private readonly PinClock _clock = new(new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero));
    private TimeSpan _localTime = TimeSpan.FromHours(18);

    private ToastService Make(ToastSettings? settings = null)
    {
        var service = new ToastService(_screen, _chime, _pause, _clock, _ => _localTime);
        service.Apply(settings ?? new ToastSettings { Enabled = true });
        return service;
    }

    private void Tick(ToastService s, double seconds)
    {
        _clock.Advance(TimeSpan.FromSeconds(seconds));
        s.Pump();
    }

    private static ToastRequest Msg(string text, ToastSource source = ToastSource.HomeAssistant, string? key = null) =>
        new("Home", text, source, key);

    private static ToastRequest Episode(string name, int count = 1, string? key = null, ToastKind kind = ToastKind.NewItem) =>
        new("Sonarr", "New Episode: " + name, ToastSource.Sonarr, key ?? "k:" + name, Kind: kind, Noun: "episode", Name: name, Count: count);

    private static ToastRequest Movie(string name) =>
        new("Radarr", "New Movie: " + name, ToastSource.Radarr, "k:" + name, Kind: ToastKind.NewItem, Noun: "movie", Name: name);

    [Fact]
    public void Off_by_default_nothing_is_shown_or_kept()
    {
        var service = new ToastService(_screen, _chime, _pause, _clock, _ => _localTime);
        Assert.False(service.Settings.Enabled);
        var result = service.Post(Msg("hello"));
        Assert.Equal(ToastStatus.Suppressed, result.Status);
        Assert.Equal("off", result.Reason);
        Assert.Empty(_screen.Shown);
        Assert.Equal(0, service.Waiting);
    }

    [Fact]
    public void A_plain_message_shows_at_once_with_a_chime_and_the_settings_corner_and_duration()
    {
        var s = Make(new ToastSettings { Enabled = true, Corner = ToastCorner.BottomLeft, DurationSeconds = 10 });
        var result = s.Post(Msg("Someone is at the door"));
        Assert.True(result.Shown);
        var card = Assert.Single(_screen.Shown);
        Assert.Equal("Someone is at the door", card.Message);
        Assert.Equal(ToastCorner.BottomLeft, card.Corner);
        Assert.Equal(10, card.Seconds);
        Assert.Equal(1, _chime.Plays);
    }

    [Fact]
    public void The_chime_toggle_off_means_no_chime()
    {
        var s = Make(new ToastSettings { Enabled = true, Chime = false });
        s.Post(Msg("quiet please"));
        Assert.Single(_screen.Shown);
        Assert.Equal(0, _chime.Plays);
    }

    [Fact]
    public void The_chime_default_is_on()
    {
        Assert.True(new ToastSettings().Chime);
    }

    [Fact]
    public void A_request_can_ask_for_its_own_duration_and_the_card_goes_away_after_it()
    {
        var s = Make();
        s.Post(new ToastRequest("T", "m", ToastSource.Other, DurationSeconds: 3));
        Assert.Equal(3, _screen.Last!.Seconds);
        Tick(s, 2);
        Assert.Equal(0, _screen.Hides);
        Tick(s, 1.5);
        Assert.Equal(1, _screen.Hides);
        Assert.False(s.IsShowing);
    }

    [Fact]
    public void Cards_show_one_at_a_time_in_order()
    {
        var s = Make();
        s.Post(Msg("one"));
        s.Post(Msg("two"));
        s.Post(Msg("three"));
        Assert.Equal(["one"], _screen.Shown.Select(c => c.Message));
        Assert.Equal(2, s.Waiting);
        Tick(s, 7);
        Assert.Equal(["one", "two"], _screen.Shown.Select(c => c.Message));
        Tick(s, 7);
        Assert.Equal(["one", "two", "three"], _screen.Shown.Select(c => c.Message));
    }

    [Fact]
    public void The_queue_holds_at_most_20_and_the_rest_become_one_more_things_card()
    {
        var s = Make();
        s.Post(Msg("first"));
        for (var i = 0; i < 30; i++)
        {
            s.Post(Msg("m" + i));
        }

        Assert.Equal(ToastService.QueueMax, s.Waiting);
        for (var i = 0; i < 21; i++)
        {
            Tick(s, 7);
        }

        Assert.Equal(22, _screen.Shown.Count);
        Assert.Equal("Notifications", _screen.Last!.Title);
        Assert.Equal("10 more new things", _screen.Last.Message);
    }

    [Fact]
    public void The_same_key_inside_10_minutes_is_shown_once_and_again_after()
    {
        var s = Make();
        Assert.True(s.Post(Msg("door", key: "door-1")).Shown);
        var again = s.Post(Msg("door", key: "door-1"));
        Assert.Equal(ToastStatus.Suppressed, again.Status);
        Assert.Equal("duplicate", again.Reason);
        Tick(s, 9 * 60);
        Assert.Equal("duplicate", s.Post(Msg("door", key: "door-1")).Reason);
        Tick(s, 61);
        Assert.True(s.Post(Msg("door", key: "door-1")).Shown);
    }

    [Fact]
    public void Without_a_key_the_same_words_from_the_same_source_count_as_a_repeat()
    {
        var s = Make();
        Assert.True(s.Post(Msg("Washer done")).Shown);
        Assert.Equal("duplicate", s.Post(Msg("Washer done")).Reason);
        Assert.True(s.Post(Msg("Dryer done")).Shown);
        Assert.True(s.Post(Msg("Washer done", ToastSource.Other)).Shown);
    }

    [Fact]
    public void A_source_that_is_switched_off_is_suppressed()
    {
        var s = Make(new ToastSettings { Enabled = true, Radarr = false, Apps = false, HomeAssistant = false });
        Assert.Equal("source-off", s.Post(Movie("A")).Reason);
        Assert.Equal("source-off", s.Post(Msg("x", ToastSource.HomeAssistant)).Reason);
        Assert.Equal("source-off", s.Post(new ToastRequest("App", "x", ToastSource.App, AppId: "weather")).Reason);
        Assert.True(s.Post(Msg("y", ToastSource.Sonarr)).Shown);
    }

    [Fact]
    public void Upgrades_can_be_switched_off()
    {
        var s = Make(new ToastSettings { Enabled = true, Upgrades = false });
        Assert.Equal("upgrades-off", s.Post(Episode("A S01E01", kind: ToastKind.Upgrade)).Reason);
        Assert.True(s.Post(Msg("fine")).Shown);
    }

    [Fact]
    public void A_burst_of_50_episodes_becomes_one_summary_card()
    {
        var s = Make();
        for (var i = 0; i < 50; i++)
        {
            Assert.True(s.Post(Episode($"Show S01E{i:00}")).Shown);
            Tick(s, 0.05);
        }

        Assert.Empty(_screen.Shown);
        Tick(s, 3);
        var card = Assert.Single(_screen.Shown);
        Assert.Equal("Sonarr", card.Title);
        Assert.Equal("50 new episodes added", card.Message);
    }

    [Fact]
    public void A_single_import_shows_its_own_text_after_the_short_wait()
    {
        var s = Make();
        s.Post(Movie("Alien (1979)"));
        Assert.Empty(_screen.Shown);
        Tick(s, 3);
        Assert.Equal("New Movie: Alien (1979)", Assert.Single(_screen.Shown).Message);
    }

    [Fact]
    public void A_few_movies_are_listed_and_many_are_counted()
    {
        var s = Make();
        s.Post(Movie("Alien (1979)"));
        s.Post(Movie("Heat (1995)"));
        Tick(s, 3);
        Assert.Equal("New Movies: Alien (1979), Heat (1995)", _screen.Last!.Message);
        Tick(s, 7);
        for (var i = 0; i < 6; i++)
        {
            s.Post(Movie("Film " + i));
        }

        Tick(s, 3);
        Assert.Equal("6 new movies added", _screen.Last!.Message);
    }

    [Fact]
    public void A_season_pack_of_ten_counts_ten_in_the_summary()
    {
        var s = Make();
        s.Post(Episode("Show Season 2", count: 10));
        s.Post(Episode("Other S01E01"));
        Tick(s, 3);
        Assert.Equal("11 new episodes added", _screen.Last!.Message);
    }

    [Fact]
    public void A_burst_that_never_goes_quiet_is_still_shown_after_the_maximum_wait()
    {
        var s = Make();
        for (var i = 0; i < 40; i++)
        {
            s.Post(Episode("Show S01E" + i));
            Tick(s, 1);
        }

        Assert.NotEmpty(_screen.Shown);
    }

    [Fact]
    public void Upgrades_are_merged_separately_from_new_things()
    {
        var s = Make();
        s.Post(new ToastRequest("Radarr", "Upgraded: Alien (1979) (Bluray-1080p)", ToastSource.Radarr, "u1", Kind: ToastKind.Upgrade, Noun: "movie", Name: "Alien (1979)"));
        s.Post(Movie("Heat (1995)"));
        Tick(s, 3);
        Assert.Equal(2, _screen.Shown.Count + s.Waiting);
        Assert.Contains(_screen.Shown, c => c.Message.StartsWith("Upgraded:", StringComparison.Ordinal) || c.Message.StartsWith("New Movie", StringComparison.Ordinal));
    }

    [Fact]
    public void While_plex_plays_things_are_held_and_one_catch_up_card_follows()
    {
        var s = Make();
        _pause.Current = PauseKind.Plex;
        var held = s.Post(Msg("one"));
        Assert.Equal(ToastStatus.Held, held.Status);
        Assert.Equal("paused-plex", held.Reason);
        s.Post(Msg("two"));
        s.Post(Movie("A"));
        Tick(s, 10);
        Assert.Empty(_screen.Shown);
        _pause.Current = PauseKind.None;
        Tick(s, 1);
        var card = Assert.Single(_screen.Shown);
        Assert.Equal("While you were watching", card.Title);
        Assert.Equal("3 new things", card.Message);
        Assert.Equal(4, card.Seconds);
        Tick(s, 10);
        Assert.Single(_screen.Shown);
    }

    [Fact]
    public void While_a_game_runs_the_catch_up_says_playing_and_one_thing_is_singular()
    {
        var s = Make();
        _pause.Current = PauseKind.Game;
        s.Post(Msg("one"));
        _pause.Current = PauseKind.None;
        Tick(s, 1);
        var card = Assert.Single(_screen.Shown);
        Assert.Equal("While you were playing", card.Title);
        Assert.Equal("1 new thing", card.Message);
    }

    [Fact]
    public void Nothing_held_means_no_catch_up_card()
    {
        var s = Make();
        _pause.Current = PauseKind.Plex;
        Tick(s, 5);
        _pause.Current = PauseKind.None;
        Tick(s, 5);
        Assert.Empty(_screen.Shown);
    }

    [Fact]
    public void The_hide_switches_are_independent()
    {
        var s = Make(new ToastSettings { Enabled = true, HideWhilePlexPlaying = false, HideWhileGame = true });
        _pause.Current = PauseKind.Plex;
        Assert.True(s.Post(Msg("plex is on, switch is off")).Shown);
        _pause.Current = PauseKind.Game;
        Assert.Equal(ToastStatus.Held, s.Post(Msg("game")).Status);
    }

    [Fact]
    public void A_card_on_screen_when_playback_starts_is_hidden_and_counted_for_the_catch_up()
    {
        var s = Make();
        s.Post(Msg("on screen"));
        Assert.True(s.IsShowing);
        _pause.Current = PauseKind.Plex;
        Tick(s, 1);
        Assert.False(s.IsShowing);
        Assert.Equal(1, _screen.Hides);
        _pause.Current = PauseKind.None;
        Tick(s, 1);
        Assert.Equal("1 new thing", _screen.Last!.Message);
    }

    [Fact]
    public void Things_waiting_in_the_queue_when_playback_starts_are_held_not_lost()
    {
        var s = Make();
        s.Post(Msg("a"));
        s.Post(Msg("b"));
        s.Post(Msg("c"));
        _pause.Current = PauseKind.Game;
        Tick(s, 1);
        _pause.Current = PauseKind.None;
        Tick(s, 1);
        Assert.Equal("3 new things", _screen.Last!.Message);
    }

    [Fact]
    public void A_burst_still_merging_when_playback_starts_is_held_by_its_size()
    {
        var s = Make();
        for (var i = 0; i < 5; i++)
        {
            s.Post(Episode("S01E0" + i));
        }

        _pause.Current = PauseKind.Plex;
        Tick(s, 1);
        _pause.Current = PauseKind.None;
        Tick(s, 1);
        Assert.Equal("5 new things", _screen.Last!.Message);
    }

    [Fact]
    public void A_test_toast_is_not_counted_for_the_catch_up_and_says_why_it_was_hidden()
    {
        var s = Make();
        _pause.Current = PauseKind.Game;
        var result = s.Post(new ToastRequest("Couchbox", "test", Kind: ToastKind.Test, Key: "t1"));
        Assert.Equal(ToastStatus.Suppressed, result.Status);
        Assert.Equal("Hidden because a game is running.", ToastService.Describe(result));
        _pause.Current = PauseKind.None;
        Tick(s, 2);
        Assert.Empty(_screen.Shown);
    }

    [Fact]
    public void A_test_toast_is_never_a_duplicate()
    {
        var s = Make();
        Assert.True(s.Post(new ToastRequest("Couchbox", "test", Kind: ToastKind.Test)).Shown);
        Tick(s, 7);
        Assert.True(s.Post(new ToastRequest("Couchbox", "test", Kind: ToastKind.Test)).Shown);
    }

    [Fact]
    public void Quiet_hours_suppress_and_do_not_replay_later()
    {
        var s = Make(new ToastSettings { Enabled = true, QuietHours = true, QuietFromMinutes = 22 * 60, QuietToMinutes = 7 * 60 });
        _localTime = TimeSpan.FromHours(23);
        var r = s.Post(Msg("at night"));
        Assert.Equal(ToastStatus.Suppressed, r.Status);
        Assert.Equal("quiet-hours", r.Reason);
        _localTime = TimeSpan.FromHours(8);
        Tick(s, 5);
        Assert.Empty(_screen.Shown);
        Assert.True(s.Post(Msg("in the morning")).Shown);
    }

    [Fact]
    public void Quiet_hours_use_the_local_clock_not_utc()
    {
        // 18:00 UTC is noon in Chicago: not quiet there even though 18:00 is inside a 17:00-23:00 window in UTC.
        var s = Make(new ToastSettings { Enabled = true, QuietHours = true, QuietFromMinutes = 17 * 60, QuietToMinutes = 23 * 60 });
        _localTime = TimeSpan.FromHours(12);
        Assert.True(s.Post(Msg("lunch")).Shown);
        var zone = Couchbox.Launcher.Apps.OvernightWindow.ResolveZone();
        Assert.Equal("America/Chicago", zone.Id == "Central Standard Time" ? "America/Chicago" : zone.Id);
    }

    [Fact]
    public void Quiet_hours_across_midnight_and_the_edges()
    {
        var q = new ToastSettings { QuietHours = true, QuietFromMinutes = 22 * 60, QuietToMinutes = 7 * 60 };
        Assert.True(q.InQuietHours(TimeSpan.FromHours(22)));
        Assert.True(q.InQuietHours(TimeSpan.FromHours(3)));
        Assert.False(q.InQuietHours(TimeSpan.FromHours(7)));
        Assert.False(q.InQuietHours(TimeSpan.FromHours(12)));
        var day = new ToastSettings { QuietHours = true, QuietFromMinutes = 13 * 60, QuietToMinutes = 15 * 60 };
        Assert.True(day.InQuietHours(TimeSpan.FromHours(14)));
        Assert.False(day.InQuietHours(TimeSpan.FromHours(16)));
        Assert.False(new ToastSettings { QuietHours = true, QuietFromMinutes = 600, QuietToMinutes = 600 }.InQuietHours(TimeSpan.FromHours(10)));
        Assert.False(new ToastSettings { QuietHours = false }.InQuietHours(TimeSpan.FromHours(23)));
    }

    [Fact]
    public void Turning_it_off_clears_a_card_and_everything_waiting()
    {
        var s = Make();
        s.Post(Msg("a"));
        s.Post(Msg("b"));
        s.Apply(new ToastSettings { Enabled = false });
        Assert.False(s.IsShowing);
        Assert.Equal(0, s.Waiting);
        Assert.Equal(1, _screen.Hides);
    }

    [Fact]
    public void The_log_keeps_the_last_20_newest_first_with_status_and_reason()
    {
        var s = Make();
        for (var i = 0; i < 25; i++)
        {
            s.Post(Msg("m" + i));
        }

        var history = s.History;
        Assert.Equal(20, history.Count);
        Assert.Equal("m24", history[0].Message);
        _pause.Current = PauseKind.Plex;
        s.Post(Msg("held one"));
        Assert.Equal(ToastStatus.Held, s.History[0].Status);
        Assert.Equal("paused-plex", s.History[0].Reason);
        s.Post(Msg("held one"));
        Assert.Equal("duplicate", s.History[0].Reason);
    }

    [Fact]
    public void Plain_text_is_cleaned_and_capped_the_same_everywhere()
    {
        Assert.Equal("a b c", ToastText.Cap("a\n\tb\u0007 c  ", 60));
        var long160 = ToastText.Cap(new string('x', 500), ToastText.MaxMessage);
        Assert.Equal(160, long160.Length);
        Assert.EndsWith("…", long160);
        Assert.Equal("", ToastText.Cap(null, 10));
    }

    [Fact]
    public void Generic_payload_title_or_message_is_enough_and_the_rest_is_lenient()
    {
        var req = GenericPayload.Parse(JsonDocument.Parse("""{"title":"Front door","message":"Someone is at the door","source":"homeassistant","duration":"8","key":"door-1","icon":"door","priority":"high"}""").RootElement, out _);
        Assert.NotNull(req);
        Assert.Equal(ToastSource.HomeAssistant, req!.Source);
        Assert.Equal(8, req.DurationSeconds);
        Assert.Equal("door-1", req.Key);
        Assert.Equal(3, GenericPayload.Parse(JsonDocument.Parse("""{"message":"x","duration":0}""").RootElement, out _)!.DurationSeconds);
        Assert.Equal(15, GenericPayload.Parse(JsonDocument.Parse("""{"message":"x","duration":99}""").RootElement, out _)!.DurationSeconds);
        Assert.Equal("app:weather".Length, "app:weather".Length);
        var app = GenericPayload.Parse(JsonDocument.Parse("""{"title":"Rain","source":"app:weather"}""").RootElement, out _);
        Assert.Equal(ToastSource.App, app!.Source);
        Assert.Equal("weather", app.AppId);
        Assert.Null(GenericPayload.Parse(JsonDocument.Parse("""{"source":"x"}""").RootElement, out var why));
        Assert.NotEmpty(why);
        Assert.Null(GenericPayload.Parse(JsonDocument.Parse("[1,2]").RootElement, out _));
        Assert.Equal(ToastSource.Other, GenericPayload.Parse(JsonDocument.Parse("""{"message":"x","source":"banana"}""").RootElement, out _)!.Source);
    }
}
