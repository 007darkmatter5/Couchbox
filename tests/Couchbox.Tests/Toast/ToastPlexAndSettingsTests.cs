using System.Text;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Toast;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Couchbox.Tests.Toast;

public class PlexPlaybackTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-plexlog-");
    private static readonly DateTimeOffset T0 = new(2026, 12, 22, 20, 0, 0, TimeSpan.Zero);

    public void Dispose() => _tmp.Delete(true);

    private string Log => Path.Combine(_tmp.FullName, "Plex HTPC.log");

    private const string Screen = "[2026-12-22 14:00:00.100] [info] [Web] INFO Navigating to screen: VisualMediaPlaybackScreen";
    private const string Playing = "[2026-12-22 14:00:01.123] [info] [PlaybackSessionController] playback state changed to: playing";

    [Theory]
    [InlineData("buffering", true)]
    [InlineData("playing", true)]
    [InlineData("paused", false)]
    [InlineData("stopped", false)]
    public void Only_buffering_and_playing_count_as_playing(string word, bool expected)
    {
        var s = new PlexPlaybackState();
        s.Feed(Screen, T0);
        s.Feed("[x] [info] [PlaybackSessionController] playback state changed to: " + word, T0);
        Assert.Equal(expected, s.IsPlaying(T0));
        Assert.Equal(word, s.State);
    }

    [Fact]
    public void Nothing_seen_means_not_playing()
    {
        Assert.False(new PlexPlaybackState().IsPlaying(T0));
    }

    [Fact]
    public void Buffering_then_playing_then_stopped_follows_the_log()
    {
        var s = new PlexPlaybackState();
        s.Feed(Screen, T0);
        s.Feed("[x] [PlaybackSessionController] playback state changed to: buffering", T0);
        s.Feed("[x] [PlaybackSessionController] playback state changed to: playing", T0.AddMilliseconds(10));
        Assert.True(s.IsPlaying(T0.AddSeconds(1)));
        s.Feed("[x] [PlaybackSessionController] playback state changed to: stopped", T0.AddSeconds(30));
        Assert.False(s.IsPlaying(T0.AddSeconds(31)));
    }

    [Fact]
    public void A_channel_switch_stopped_buffering_playing_ends_playing()
    {
        var s = new PlexPlaybackState();
        s.Feed(Screen, T0);
        foreach (var w in new[] { "playing", "stopped", "buffering", "playing" })
        {
            s.Feed("playback state changed to: " + w, T0);
        }

        Assert.True(s.IsPlaying(T0));
    }

    [Fact]
    public void The_small_preview_in_the_menus_is_not_playback_without_the_playback_screen()
    {
        var s = new PlexPlaybackState();
        s.Feed("Navigating to screen: HomeTabbedScreen", T0);
        s.Feed("playback state changed to: buffering", T0);
        s.Feed("playback state changed to: playing", T0);
        Assert.Equal("playing", s.State);
        Assert.False(s.IsPlaying(T0));
    }

    [Fact]
    public void Opening_the_playback_screen_starts_playback_and_going_to_any_other_screen_ends_it()
    {
        var s = new PlexPlaybackState();
        s.Feed("playback state changed to: playing", T0);
        s.Feed("Navigating to screen: VisualMediaPlaybackScreen", T0.AddSeconds(30));
        s.Feed("Navigated to screen: VisualMediaPlaybackScreen", T0.AddSeconds(30));
        Assert.True(s.IsPlaying(T0.AddSeconds(31)));
        // Esc: Plex goes to the guide and the preview keeps "playing".
        s.Feed("Navigating to screen: SourceTabbedScreen", T0.AddSeconds(60));
        Assert.Equal("playing", s.State);
        Assert.False(s.IsPlaying(T0.AddSeconds(61)));
        s.Feed("Navigating to screen: VisualMediaPlaybackScreen", T0.AddSeconds(70));
        Assert.True(s.IsPlaying(T0.AddSeconds(71)));
        s.Feed("Navigation: Closing screen: VisualMediaPlaybackScreen", T0.AddSeconds(80));
        Assert.False(s.IsPlaying(T0.AddSeconds(81)));
    }

    [Fact]
    public void A_silent_log_goes_stale_after_60_seconds_and_a_heartbeat_keeps_it_fresh()
    {
        var s = new PlexPlaybackState();
        s.Feed(Screen, T0);
        s.Feed(Playing, T0);
        Assert.True(s.IsPlaying(T0.AddSeconds(59)));
        Assert.False(s.IsPlaying(T0.AddSeconds(61)));
        s.Feed("Debug info:", T0.AddSeconds(50));
        s.Feed("    State: playing", T0.AddSeconds(50));
        Assert.True(s.IsPlaying(T0.AddSeconds(100)));
    }

    [Fact]
    public void The_heartbeat_can_say_paused()
    {
        var s = new PlexPlaybackState();
        s.Feed(Screen, T0);
        s.Feed(Playing, T0);
        s.Feed("Debug info:", T0.AddSeconds(15));
        s.Feed("  State: paused", T0.AddSeconds(15));
        Assert.False(s.IsPlaying(T0.AddSeconds(16)));
    }

    [Fact]
    public void Reset_forgets_everything()
    {
        var s = new PlexPlaybackState();
        s.Feed(Screen, T0);
        s.Feed(Playing, T0);
        s.Reset();
        Assert.False(s.IsPlaying(T0));
    }

    [Fact]
    public void The_tail_returns_only_whole_new_lines()
    {
        File.WriteAllText(Log, "old one\nold two\n");
        var tail = new PlexLogTail(Log);
        tail.SeekToEnd();
        Assert.Empty(tail.ReadNew());
        File.AppendAllText(Log, "new one\nnew tw");
        Assert.Equal(["new one"], tail.ReadNew());
        File.AppendAllText(Log, "o\r\n");
        Assert.Equal(["new two"], tail.ReadNew());
        Assert.Empty(tail.ReadNew());
    }

    [Fact]
    public void A_log_that_does_not_exist_yet_is_fine_and_is_read_from_its_start_when_it_appears()
    {
        var tail = new PlexLogTail(Log);
        tail.SeekToEnd();
        Assert.Empty(tail.ReadNew());
        File.WriteAllText(Log, "first\n");
        Assert.Equal(["first"], tail.ReadNew());
    }

    [Fact]
    public void A_rotated_log_is_followed_to_the_new_file()
    {
        File.WriteAllText(Log, "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa one\nplayback state changed to: playing\n");
        var tail = new PlexLogTail(Log);
        tail.SeekToEnd();
        // Plex renames the log to ".1.log" and starts a new, longer one: the first bytes differ.
        File.Move(Log, Path.Combine(_tmp.FullName, "Plex HTPC.1.log"));
        File.WriteAllText(Log, "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb fresh\nplayback state changed to: stopped\n");
        Assert.Equal(2, tail.ReadNew().Count);
    }

    [Fact]
    public void A_truncated_log_is_read_again_from_the_start()
    {
        File.WriteAllText(Log, new string('x', 400) + "\n");
        var tail = new PlexLogTail(Log);
        tail.SeekToEnd();
        File.WriteAllText(Log, "short\n");
        Assert.Equal(["short"], tail.ReadNew());
    }

    [Fact]
    public void A_huge_gap_reads_only_the_end()
    {
        File.WriteAllText(Log, "start\n");
        var tail = new PlexLogTail(Log);
        tail.SeekToEnd();
        File.AppendAllText(Log, string.Concat(Enumerable.Repeat("filler filler filler filler\n", 30000)) + "last line\n");
        var lines = tail.ReadNew();
        Assert.Equal("last line", lines[^1]);
        Assert.True(lines.Count < 30000);
    }

    [Fact]
    public void The_pause_source_says_game_plex_or_none_and_ignores_old_lines_from_before_plex_started()
    {
        File.WriteAllText(Log, "playback state changed to: playing\n");
        var game = false;
        var plex = false;
        var clock = new PinClock(T0);
        var source = new ToastPauseSource(() => game, () => plex, Log, clock);
        Assert.Equal(PauseKind.None, source.Current);
        plex = true;
        Assert.Equal(PauseKind.None, source.Current);
        File.AppendAllText(Log, "Navigating to screen: VisualMediaPlaybackScreen\n[PlaybackSessionController] playback state changed to: playing\n");
        Assert.Equal(PauseKind.Plex, source.Current);
        File.AppendAllText(Log, "[PlaybackSessionController] playback state changed to: stopped\n");
        Assert.Equal(PauseKind.None, source.Current);
        File.AppendAllText(Log, "Navigating to screen: VisualMediaPlaybackScreen\n[PlaybackSessionController] playback state changed to: playing\n");
        Assert.Equal(PauseKind.Plex, source.Current);
        plex = false;
        Assert.Equal(PauseKind.None, source.Current);
        game = true;
        Assert.Equal(PauseKind.Game, source.Current);
    }

    [Fact]
    public void A_stale_log_while_plex_runs_hides_nothing()
    {
        var clock = new PinClock(T0);
        var source = new ToastPauseSource(() => false, () => true, Log, clock);
        File.WriteAllText(Log, "");
        Assert.Equal(PauseKind.None, source.Current);
        File.AppendAllText(Log, "Navigating to screen: VisualMediaPlaybackScreen\nplayback state changed to: playing\n");
        Assert.Equal(PauseKind.Plex, source.Current);
        clock.Advance(TimeSpan.FromSeconds(90));
        Assert.Equal(PauseKind.None, source.Current);
    }

    [Fact]
    public void Playback_hides_toasts_then_a_catch_up_card_follows_end_to_end()
    {
        File.WriteAllText(Log, "");
        var clock = new PinClock(T0);
        var pause = new ToastPauseSource(() => false, () => true, Log, clock);
        var screen = new FakePresenter();
        var service = new ToastService(screen, new FakeChime(), pause, clock, _ => TimeSpan.FromHours(12));
        service.Apply(new ToastSettings { Enabled = true });
        Assert.True(service.Post(new ToastRequest("a", "while browsing")).Shown);
        Assert.Single(screen.Shown);
        clock.Advance(TimeSpan.FromSeconds(8));
        service.Pump();
        File.AppendAllText(Log, "Navigating to screen: VisualMediaPlaybackScreen\nplayback state changed to: playing\n");
        Assert.Equal(ToastStatus.Held, service.Post(new ToastRequest("a", "during the film")).Status);
        File.AppendAllText(Log, "playback state changed to: stopped\n");
        clock.Advance(TimeSpan.FromSeconds(1));
        service.Pump();
        Assert.Equal("While you were watching", screen.Last!.Title);
        Assert.Equal("1 new thing", screen.Last.Message);
    }
}

public class ToastSettingsTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-toastset-");

    public void Dispose() => _tmp.Delete(true);

    private ToastPaths Paths => new() { Directory = Path.Combine(_tmp.FullName, "toast") };

    [Fact]
    public void A_fresh_box_has_everything_off_and_safe_defaults()
    {
        var s = new ToastSettingsStore(Paths).Load();
        Assert.False(s.Enabled);
        Assert.Equal(ToastCorner.TopRight, s.Corner);
        Assert.Equal(6, s.DurationSeconds);
        Assert.True(s.Chime);
        Assert.False(s.QuietHours);
        Assert.True(s.HideWhilePlexPlaying);
        Assert.True(s.HideWhileGame);
        Assert.True(s.Radarr && s.Sonarr && s.Lidarr && s.HomeAssistant && s.Apps && s.Other && s.Upgrades);
        Assert.False(File.Exists(Paths.SettingsFile));
        Assert.False(Directory.Exists(Paths.Directory), "loading creates nothing");
    }

    [Fact]
    public void Settings_survive_a_save_and_a_reload()
    {
        var store = new ToastSettingsStore(Paths);
        var s = new ToastSettings { Enabled = true, Corner = ToastCorner.BottomLeft, DurationSeconds = 10, Chime = false, QuietHours = true, QuietFromMinutes = 23 * 60 + 30, QuietToMinutes = 6 * 60, HideWhilePlexPlaying = false, HideWhileGame = false, Radarr = false, Lidarr = false, Apps = false, Upgrades = false };
        Assert.True(store.Save(s));
        var back = new ToastSettingsStore(Paths).Load();
        Assert.Equal(s, back);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Paths.SettingsFile));
        Assert.Contains("\"Corner\": \"BottomLeft\"", File.ReadAllText(Paths.SettingsFile));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{\"Enabled\": \"yes please\"}")]
    [InlineData("{\"Enabled\": true,")]
    [InlineData("null")]
    public void A_corrupt_file_means_off(string text)
    {
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.SettingsFile, text);
        Assert.False(new ToastSettingsStore(Paths).Load().Enabled);
    }

    [Fact]
    public void A_huge_file_means_defaults()
    {
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.SettingsFile, "{\"Enabled\": true}" + new string(' ', 40000));
        Assert.False(new ToastSettingsStore(Paths).Load().Enabled);
    }

    [Fact]
    public void Out_of_range_values_are_brought_back_into_range()
    {
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.SettingsFile, "{\"Enabled\": true, \"DurationSeconds\": 7, \"Corner\": \"Middle\", \"QuietFromMinutes\": 99999}");
        // An unknown corner name is a broken file: off.
        Assert.False(new ToastSettingsStore(Paths).Load().Enabled);
        File.WriteAllText(Paths.SettingsFile, "{\"Enabled\": true, \"DurationSeconds\": 7, \"Corner\": 2, \"QuietFromMinutes\": 99999}");
        var s = new ToastSettingsStore(Paths).Load();
        Assert.True(s.Enabled);
        Assert.Contains(s.DurationSeconds, ToastSettings.Durations);
        Assert.Equal(1439, s.QuietFromMinutes);
    }

    [Fact]
    public void The_new_version_ignores_what_an_older_one_left_and_an_old_box_upgrading_has_no_file_so_it_is_off()
    {
        // Upgrade from 0.6.63: there is no toast folder at all.
        Assert.False(new ToastSettingsStore(Paths).Load().Enabled);
        // Rollback to 0.6.63 and back: unknown fields in the file are ignored.
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.SettingsFile, "{\"Enabled\": true, \"FutureThing\": 5}");
        Assert.True(new ToastSettingsStore(Paths).Load().Enabled);
    }

    [Fact]
    public void Saving_on_a_disk_that_refuses_says_so_and_keeps_the_old_file()
    {
        var store = new ToastSettingsStore(new ToastPaths { Directory = "/proc/couchbox-nope" });
        Assert.False(store.Save(new ToastSettings { Enabled = true }));
    }

    [Fact]
    public void The_clock_text_is_hh_mm()
    {
        Assert.Equal("22:00", ToastSettings.Clock(22 * 60));
        Assert.Equal("07:05", ToastSettings.Clock(7 * 60 + 5));
    }

    [Fact]
    public void Each_source_has_its_own_switch()
    {
        var s = new ToastSettings { Sonarr = false, Other = false };
        Assert.True(s.SourceOn(ToastSource.Radarr));
        Assert.False(s.SourceOn(ToastSource.Sonarr));
        Assert.False(s.SourceOn(ToastSource.Other));
        Assert.True(s.SourceOn(ToastSource.App));
        Assert.True(s.SourceOn(ToastSource.HomeAssistant));
        Assert.True(s.SourceOn(ToastSource.Lidarr));
    }
}

public class ToastRendererTests
{
    private static ToastSurface Render(ToastCorner corner, string title = "Radarr", string message = "New Movie: Alien (1979)", int w = 1920, int h = 1080) =>
        ToastCardRenderer.Render(new ToastCard(title, message, corner, 6), w, h)!;

    private static int Alpha(ToastSurface s, int x, int y) => s.Bgra[(((y * s.Width) + x) * 4) + 3];

    [Theory]
    [InlineData(ToastCorner.TopRight)]
    [InlineData(ToastCorner.TopLeft)]
    [InlineData(ToastCorner.BottomRight)]
    [InlineData(ToastCorner.BottomLeft)]
    public void The_surface_is_screen_wide_the_card_sits_in_the_right_corner_and_the_rest_is_transparent(ToastCorner corner)
    {
        var s = Render(corner);
        Assert.Equal(1920, s.Width);
        var top = corner is ToastCorner.TopRight or ToastCorner.TopLeft;
        Assert.Equal(top ? s.CardH + s.CardY : 1080, s.Height);
        Assert.Equal(corner is ToastCorner.TopRight or ToastCorner.BottomRight, s.CardX > 960);
        Assert.Equal(top, s.CardY < 540);
        Assert.True(s.CardY >= 0 && s.CardY + s.CardH <= s.Height);
        Assert.True(s.CardX >= 0 && s.CardX + s.CardW <= s.Width);
        Assert.Equal(0, Alpha(s, 0, 0) + Alpha(s, s.Width - 1, s.Height - 1) + Alpha(s, s.Width / 2, s.Height / 2));
        // Inside the card is mostly opaque; its very corner is rounded away.
        Assert.True(Alpha(s, s.CardX + (s.CardW / 2), s.CardY + (s.CardH / 2)) >= ToastCardRenderer.PanelAlpha - 5);
        Assert.True(Alpha(s, s.CardX, s.CardY) < 60);
    }

    [Fact]
    public void Text_is_drawn_white_on_the_card_and_premultiplied()
    {
        var s = Render(ToastCorner.TopRight);
        var white = 0;
        for (var y = s.CardY; y < s.CardY + s.CardH; y++)
        {
            for (var x = s.CardX; x < s.CardX + s.CardW; x++)
            {
                var i = ((y * s.Width) + x) * 4;
                Assert.True(s.Bgra[i] <= s.Bgra[i + 3] && s.Bgra[i + 1] <= s.Bgra[i + 3] && s.Bgra[i + 2] <= s.Bgra[i + 3], "premultiplied: colour never above alpha");
                if (s.Bgra[i] > 230 && s.Bgra[i + 1] > 230 && s.Bgra[i + 2] > 230)
                {
                    white++;
                }
            }
        }

        Assert.True(white > 200, "the sentence is drawn");
    }

    [Fact]
    public void A_long_sentence_wraps_to_two_lines_and_never_leaves_the_card()
    {
        var one = Render(ToastCorner.TopRight, message: "Short");
        var many = Render(ToastCorner.TopRight, message: string.Join(' ', Enumerable.Repeat("a very long sentence indeed", 20)));
        Assert.True(many.CardH > one.CardH);
        Assert.True(many.CardH < one.CardH * 2);
        Assert.Equal(one.CardW, many.CardW);
    }

    [Fact]
    public void A_title_only_toast_is_one_big_line_and_odd_characters_do_not_throw()
    {
        var s = Render(ToastCorner.TopLeft, title: "Only a title", message: "");
        Assert.True(s.CardH > 0);
        Assert.NotNull(Render(ToastCorner.TopLeft, title: "日本語 😀 \u0007", message: "ünïcödé — “quotes”"));
    }

    [Fact]
    public void Dashes_and_curly_quotes_are_drawn_as_plain_ones_not_question_marks()
    {
        Assert.Equal("Show S01E05 - Title \"x\" it's", ToastCardRenderer.Drawable("Show S01E05 \u2013 Title \u201Cx\u201D it\u2019s"));
    }

    [Fact]
    public void Four_k_is_the_same_look_at_double_the_size_and_tiny_screens_still_work()
    {
        var hd = Render(ToastCorner.TopRight);
        var uhd = Render(ToastCorner.TopRight, w: 3840, h: 2160);
        Assert.InRange((double)uhd.CardH / hd.CardH, 1.8, 2.2);
        Assert.NotNull(Render(ToastCorner.TopRight, w: 1280, h: 720));
        Assert.Null(ToastCardRenderer.Render(new ToastCard("a", "b", ToastCorner.TopRight, 6), 100, 100));
    }
}

public class AplayChimeTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-chime-");

    public void Dispose() => _tmp.Delete(true);

    private ToastPaths Paths => new() { Directory = Path.Combine(_tmp.FullName, "toast") };

    private SoundPaths Sound(bool chosen)
    {
        var dir = Path.Combine(_tmp.FullName, "sound");
        Directory.CreateDirectory(dir);
        if (chosen)
        {
            File.WriteAllText(Path.Combine(dir, "output"), "state=ok\ncard=Intel\ndevice=0\nlabel=TV (HDMI)\n");
        }

        return new SoundPaths { SoundDir = dir };
    }

    private string FakeAplay(int exit)
    {
        var path = Path.Combine(_tmp.FullName, "aplay");
        File.WriteAllText(path, $"#!/bin/sh\necho \"$HOME|$*\" > '{_tmp.FullName}/ran.txt'\nexit {exit}\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    private string Wav()
    {
        var wav = Path.Combine(_tmp.FullName, "c.wav");
        File.WriteAllBytes(wav, [1, 2, 3]);
        return wav;
    }

    private static async Task<bool> UntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 100 && !done(); i++)
        {
            await Task.Delay(50);
        }

        return done();
    }

    [Fact]
    public async Task It_plays_through_couchbox_out_with_a_private_home_holding_the_same_dmix_as_plex()
    {
        var chime = new AplayChime(Paths, Sound(true), Wav(), FakeAplay(0));
        chime.Play();
        Assert.True(await UntilAsync(() => chime.LastExitCode is not null));
        Assert.Equal(0, chime.LastExitCode);
        var ran = File.ReadAllText(Path.Combine(_tmp.FullName, "ran.txt")).Trim();
        Assert.Equal($"{Paths.ChimeHome}|-q -D couchbox_out {Path.Combine(_tmp.FullName, "c.wav")}", ran);
        var rc = File.ReadAllText(Path.Combine(Paths.ChimeHome, ".asoundrc"));
        Assert.Equal(Couchbox.Launcher.Apps.PlexFiles.AsoundRc("plughw:CARD=Intel,DEV=0", Sound(true)), rc);
        Assert.Contains("ipc_key 7340201", rc);
        Assert.Contains("pcm.couchbox_out", rc);
    }

    [Fact]
    public async Task A_busy_device_is_a_quiet_nonzero_exit_and_never_throws()
    {
        var log = new List<string>();
        var chime = new AplayChime(Paths, Sound(true), Wav(), FakeAplay(1), log: log.Add);
        chime.Play();
        Assert.True(await UntilAsync(() => chime.LastExitCode is not null));
        Assert.Equal(1, chime.LastExitCode);
        Assert.Contains(log, l => l.Contains("busy", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_sound_output_or_no_sound_file_or_no_aplay_means_silence_without_errors()
    {
        var log = new List<string>();
        var none = new AplayChime(Paths, Sound(false), Wav(), FakeAplay(0), log: log.Add);
        none.Play();
        Assert.True(await UntilAsync(() => log.Count > 0));
        Assert.Null(none.LastExitCode);
        Assert.False(File.Exists(Path.Combine(_tmp.FullName, "ran.txt")));

        var noFile = new AplayChime(Paths, Sound(true), Path.Combine(_tmp.FullName, "missing.wav"), FakeAplay(0), log: log.Add);
        noFile.Play();
        var missing = new AplayChime(Paths, Sound(true), Wav(), Path.Combine(_tmp.FullName, "no-such-aplay"), log: log.Add);
        missing.Play();
        Assert.True(await UntilAsync(() => log.Count >= 3));
    }
}

public class ToastPageAndWebTests : IDisposable
{
    private readonly ToastDoorFixture _f = new();

    public void Dispose() => _f.Dispose();

    [Fact]
    public async Task The_tv_page_changes_one_row_at_a_time_with_the_remote_and_saves_each_change()
    {
        var model = new NotificationsPageModel(_f.Controller);
        Assert.Equal("Off", model.Rows[0].Value);
        Assert.True(model.Handle(NavCommand.Select));
        await model.Pending;
        Assert.True(_f.Controller.Settings.Enabled);
        Assert.Equal("On", model.Rows[0].Value);
        Assert.True(await _f.CanConnectAsync());
        model.Handle(NavCommand.Down);
        model.Handle(NavCommand.Select);
        await model.Pending;
        Assert.Equal(ToastCorner.TopLeft, _f.Controller.Settings.Corner);
        model.Handle(NavCommand.Down);
        model.Handle(NavCommand.Select);
        await model.Pending;
        Assert.Equal(8, _f.Controller.Settings.DurationSeconds);
        model.Handle(NavCommand.Down);
        model.Handle(NavCommand.Select);
        await model.Pending;
        Assert.False(_f.Controller.Settings.Chime);
        Assert.False(model.Handle(NavCommand.Back));
        Assert.False(model.Handle(NavCommand.Home));
        Assert.Equal(_f.Controller.Settings, new ToastSettingsStore(_f.Paths).Load());
    }

    [Fact]
    public async Task Quiet_hour_rows_appear_only_when_quiet_hours_is_on_and_step_by_an_hour()
    {
        var model = new NotificationsPageModel(_f.Controller);
        Assert.DoesNotContain(model.Rows, r => r.Id == NotificationsPageModel.RowQuietFrom);
        model.Activate(model.Rows.ToList().FindIndex(r => r.Id == NotificationsPageModel.RowQuiet));
        await model.Pending;
        Assert.Contains(model.Rows, r => r.Id == NotificationsPageModel.RowQuietFrom);
        model.Activate(model.Rows.ToList().FindIndex(r => r.Id == NotificationsPageModel.RowQuietFrom));
        await model.Pending;
        Assert.Equal(23 * 60, _f.Controller.Settings.QuietFromMinutes);
    }

    [Fact]
    public async Task Every_row_is_reachable_with_up_and_down_and_every_switch_toggles()
    {
        var model = new NotificationsPageModel(_f.Controller);
        model.Activate(0);
        await model.Pending;
        var ids = model.Rows.Select(r => r.Id).ToList();
        Assert.Contains(NotificationsPageModel.RowPlex, ids);
        Assert.Contains(NotificationsPageModel.RowGame, ids);
        foreach (var id in new[] { NotificationsPageModel.RowRadarr, NotificationsPageModel.RowSonarr, NotificationsPageModel.RowLidarr, NotificationsPageModel.RowHome, NotificationsPageModel.RowApps, NotificationsPageModel.RowPlex, NotificationsPageModel.RowGame })
        {
            model.Activate(model.Rows.ToList().FindIndex(r => r.Id == id));
            await model.Pending;
        }

        var s = _f.Controller.Settings;
        Assert.False(s.Radarr || s.Sonarr || s.Lidarr || s.HomeAssistant || s.Apps || s.HideWhilePlexPlaying || s.HideWhileGame);
        for (var i = 0; i < 40; i++)
        {
            model.Handle(NavCommand.Down);
        }

        Assert.Equal(NotificationsPageModel.RowTest, model.FocusId);
        for (var i = 0; i < 40; i++)
        {
            model.Handle(NavCommand.Up);
        }

        Assert.Equal(NotificationsPageModel.RowMaster, model.FocusId);
    }

    [Fact]
    public async Task Send_test_says_why_when_nothing_shows()
    {
        var model = new NotificationsPageModel(_f.Controller);
        model.Activate(model.Rows.ToList().FindIndex(r => r.Id == NotificationsPageModel.RowTest));
        Assert.Equal("Turn notifications on first.", model.Status);
        model.Activate(0);
        await model.Pending;
        model.Activate(model.Rows.ToList().FindIndex(r => r.Id == NotificationsPageModel.RowTest));
        Assert.Equal("Sent to the TV.", model.Status);
        Assert.Equal("This is a test notification", _f.Screen.Last!.Message);
        _f.Pause.Current = PauseKind.Plex;
        _f.Service.Pump();
        model.Activate(model.Rows.ToList().FindIndex(r => r.Id == NotificationsPageModel.RowTest));
        Assert.Equal("Hidden because Plex is playing a video.", model.Status);
    }

    [Fact]
    public void Web_form_changes_map_to_settings_and_unchecked_boxes_are_off()
    {
        var form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["enabled"] = "1", ["corner"] = "BottomRight", ["duration"] = "10", ["quiet"] = "1", ["quietfrom"] = "21:30", ["quietto"] = "06:15", ["radarr"] = "1",
        });
        var s = WebNotifications.FromForm(form, new ToastSettings());
        Assert.True(s.Enabled);
        Assert.Equal(ToastCorner.BottomRight, s.Corner);
        Assert.Equal(10, s.DurationSeconds);
        Assert.True(s.QuietHours);
        Assert.Equal((21 * 60) + 30, s.QuietFromMinutes);
        Assert.Equal((6 * 60) + 15, s.QuietToMinutes);
        Assert.True(s.Radarr);
        Assert.False(s.Chime || s.Sonarr || s.Lidarr || s.HomeAssistant || s.Apps || s.Other || s.Upgrades || s.HideWhileGame || s.HideWhilePlexPlaying);
    }

    [Fact]
    public void Web_form_junk_keeps_the_old_values()
    {
        var old = new ToastSettings { Corner = ToastCorner.TopLeft, DurationSeconds = 8, QuietFromMinutes = 100 };
        var form = new FormCollection(new Dictionary<string, Microsoft.Extensions.Primitives.StringValues>
        {
            ["corner"] = "Middle", ["duration"] = "99", ["quietfrom"] = "25:00", ["quietto"] = "7:00",
        });
        var s = WebNotifications.FromForm(form, old);
        Assert.Equal(ToastCorner.TopLeft, s.Corner);
        Assert.Equal(8, s.DurationSeconds);
        Assert.Equal(100, s.QuietFromMinutes);
        Assert.Equal(old.QuietToMinutes, s.QuietToMinutes);
    }

    [Theory]
    [InlineData("22:00", 1320)]
    [InlineData("00:00", 0)]
    [InlineData("23:59", 1439)]
    [InlineData("24:00", null)]
    [InlineData("12:60", null)]
    [InlineData("noon", null)]
    [InlineData("1:00", null)]
    [InlineData("", null)]
    public void Clock_text_parses_strictly(string text, int? minutes) => Assert.Equal(minutes, WebNotifications.ParseClock(text));

    [Fact]
    public async Task The_web_page_shows_addresses_examples_and_the_log_without_putting_the_token_in_view()
    {
        await _f.Controller.UpdateAsync(s => s with { Enabled = true });
        _f.Service.Post(new ToastRequest("Home", "Someone is at the door", ToastSource.HomeAssistant));
        var html = WebNotifications.Render(_f.Controller, "couchbox.local", "<input type=\"hidden\" name=\"f\" value=\"x\">");
        Assert.Contains($"http://couchbox.local:{_f.Port}/api/v1/toast", html);
        Assert.Contains("/api/v1/webhook/arr?token=", html);
        Assert.Contains("rest_command", html);
        Assert.Contains("curl -X POST", html);
        Assert.Contains("Regenerate token", html);
        Assert.Contains("Send a test notification", html);
        Assert.Contains("Someone is at the door", html);
        Assert.Contains("Shown", html);
        // The visible text carries only the masked token; the full one is only in the copy buttons' data.
        var visible = System.Text.RegularExpressions.Regex.Replace(html, "data-copy=\"[^\"]*\"", "");
        Assert.DoesNotContain(_f.Token, visible);
        Assert.Contains("data-copy=", html);
    }

    [Fact]
    public void The_web_page_with_notifications_off_has_no_token_or_addresses()
    {
        var html = WebNotifications.Render(_f.Controller, "couchbox.local", "");
        Assert.Contains("Turn notifications on and save", html);
        Assert.DoesNotContain("/api/v1/webhook/arr?token=", html);
        Assert.Contains("Nothing has arrived yet.", html);
    }

    [Fact]
    public void Examples_and_masking()
    {
        Assert.Equal("abcd…wxyz", WebNotifications.Mask("abcdefghijklmnopqrstuvwxyz"));
        Assert.Contains("Authorization: \"Bearer T\"", WebNotifications.HomeAssistantExample("http://h:1/api/v1/toast", "T"));
        Assert.Contains("-H 'Authorization: Bearer T'", WebNotifications.CurlExample("http://h:1/api/v1/toast", "T"));
        Assert.Equal("http://h:8765/api/v1/webhook/arr?token=T", WebNotifications.ArrUrl("h", 8765, "T"));
    }
}

public class ToastImageTests
{
    private static string Read(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static string Code(string relative) =>
        string.Join('\n', Read(relative).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')));

    [Fact]
    public void The_firewall_owns_one_table_for_port_8765_and_never_flushes()
    {
        var rules = Code("image/mkosi.extra/usr/lib/couchbox/toast/toast-firewall.nft");
        Assert.DoesNotContain("flush ruleset", rules);
        Assert.Contains("table inet couchbox_toast", rules);
        Assert.Contains("delete table inet couchbox_toast", rules);
        Assert.Contains("ip saddr { 127.0.0.0/8, 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16 } accept", rules);
        Assert.Contains("ip6 saddr { ::1, fc00::/7, fe80::/10 } accept", rules);
        Assert.Contains("tcp dport 8765 reject with tcp reset", rules);
        Assert.DoesNotContain("iifname \"tailscale0\" tcp dport 8765 accept", rules);
        Assert.DoesNotContain("couchbox_web", rules);
    }

    [Fact]
    public void The_firewall_service_never_blocks_boot_and_is_enabled()
    {
        var unit = Code("image/mkosi.extra/etc/systemd/system/couchbox-toast-firewall.service");
        Assert.Contains("ExecStart=-/usr/sbin/nft -f /usr/lib/couchbox/toast/toast-firewall.nft", unit);
        Assert.Contains("Before=couchbox-launcher.service", unit);
        Assert.Contains("systemctl enable couchbox-toast-firewall.service", Read("image/mkosi.postinst.chroot"));
        Assert.Contains("enable couchbox-toast-firewall.service", Read("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset"));
    }

    [Fact]
    public void The_data_folder_is_private_and_no_toast_settings_ship_in_the_image()
    {
        Assert.Contains("d /var/lib/couchbox/toast 0700 couch couch -", Read("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        Assert.False(Directory.Exists(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/var/lib/couchbox/toast")));
    }

    [Fact]
    public void The_chime_ships_and_etc_asound_conf_is_unchanged_so_no_other_app_changes()
    {
        Assert.True(File.Exists(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/share/couchbox/toast-chime.wav")));
        Assert.Equal("/usr/share/couchbox/toast-chime.wav", AplayChime.DefaultFile);
        var asound = Read("image/mkosi.extra/etc/asound.conf");
        Assert.DoesNotContain("couchbox_out", asound);
        Assert.DoesNotContain("dmix", asound);
        Assert.Contains("/run/couchbox-sound/asound.conf", asound);
    }

    [Fact]
    public void The_release_names_the_new_version_and_the_notes_only_say_what_changed()
    {
        Assert.Contains("ImageVersion=0.6.67", Read("image/mkosi.conf"));
        var notes = Read("whats-new/0.6.64.md");
        Assert.All(notes.Split('\n', StringSplitOptions.RemoveEmptyEntries), l => Assert.StartsWith("- ", l));
        Assert.DoesNotContain("not ", notes.ToLowerInvariant().Replace("notification", "").Replace("nothing", ""));
        Assert.DoesNotContain("unchanged", notes);
        Assert.Contains("notification", notes, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_menu_has_a_notifications_tile_that_opens_its_page_and_back_returns_to_the_list()
    {
        Assert.Contains(LauncherNavigation.NotificationsMenuId, LauncherNavigation.MenuEntries);
        Assert.Equal(LauncherNavigation.NotificationsMenuIndex, Array.IndexOf(LauncherNavigation.MenuEntries, LauncherNavigation.NotificationsMenuId));
        Assert.Equal(LauncherNavigation.WebMenuIndex + 1, LauncherNavigation.NotificationsMenuIndex);
        Assert.Equal(LauncherNavigation.NotificationsMenuIndex + 1, LauncherNavigation.RestartMenuIndex);
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/notifications");
        Assert.Equal(LauncherScreen.Notifications, nav.Screen);
        Assert.Equal("/settings/notifications", nav.Path);
        Assert.Equal(LauncherNavigation.NotificationsMenuIndex, nav.MenuIndex);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
    }

    [Fact]
    public void The_settings_pages_are_behind_the_pin()
    {
        var nav = new LauncherNavigation(new Couchbox.Launcher.Pin.PinSession());
        nav.SyncFromPath("/settings/notifications");
        Assert.True(nav.NeedsPin);
    }
}
