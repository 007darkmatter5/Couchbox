using System.Diagnostics;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Diagnostics;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The card's files, the settings with and without it.</summary>
public sealed class LoadingCardFilesTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-card-");

    private GamesPaths Games => new() { RunDir = Path.Combine(_tmp.FullName, "run/games") };

    private AppsPaths Apps => new() { AppsDir = Path.Combine(_tmp.FullName, "apps") };

    private string CardDir => Path.Combine(Games.RunDir, "loading");

    public void Dispose() => _tmp.Delete(true);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Config", name));

    [Fact]
    public void The_overlay_file_is_what_RetroArch_needs_two_full_screen_pictures_and_no_buttons()
    {
        Assert.Equal(
            "overlays = 2\n"
            + "overlay0_overlay = \"card.png\"\n"
            + "overlay0_full_screen = true\n"
            + "overlay0_normalized = true\n"
            + "overlay0_descs = 0\n"
            + "overlay1_overlay = \"blank.png\"\n"
            + "overlay1_full_screen = true\n"
            + "overlay1_normalized = true\n"
            + "overlay1_descs = 0\n",
            LoadingCardFiles.OverlayText());
    }

    [Fact]
    public async Task The_three_files_and_the_screenshot_folder_are_written()
    {
        Assert.True(await LoadingCardFiles.PrepareAsync(Games, Apps, "Alien vs. Predator", null));
        Assert.Equal(LoadingCardFiles.OverlayText(), File.ReadAllText(Path.Combine(CardDir, "overlay.cfg")));
        var card = CardKit.Decode(File.ReadAllBytes(Path.Combine(CardDir, "card.png")));
        Assert.Equal((1280, 720), (card.Width, card.Height));
        var blank = CardKit.Decode(File.ReadAllBytes(Path.Combine(CardDir, "blank.png")), StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.Equal((1, 1), (blank.Width, blank.Height));
        Assert.Equal(0, blank.Data[3]);
        Assert.Equal(["blank.png", "card.png", "overlay.cfg"], Directory.GetFiles(CardDir).Select(Path.GetFileName).Order().ToArray());
        var shots = LoadingCardFiles.ShotsDir(Apps);
        Assert.Equal(Path.Combine(Apps.SavesDir, ".loading"), shots);
        Assert.True(Directory.Exists(shots));
        Assert.Empty(Directory.GetFileSystemEntries(shots));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(shots));
    }

    [Fact]
    public async Task The_card_has_the_box_art_when_there_is_a_picture_file()
    {
        var art = Path.Combine(_tmp.FullName, "box.png");
        File.WriteAllBytes(art, CardKit.Solid(300, 400, 220, 20, 20));
        Assert.True(await LoadingCardFiles.PrepareAsync(Games, Apps, "X", art));
        var card = CardKit.Decode(File.ReadAllBytes(Path.Combine(CardDir, "card.png")));
        Assert.Equal(((byte)220, (byte)20, (byte)20), CardKit.At(card, 640, 56 + 150));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("junk")]
    [InlineData("empty")]
    public async Task A_picture_that_is_missing_or_broken_gives_a_card_without_art_not_a_failure(string kind)
    {
        var art = Path.Combine(_tmp.FullName, "box.png");
        if (kind == "junk")
        {
            File.WriteAllText(art, "not a picture");
        }
        else if (kind == "empty")
        {
            File.WriteAllBytes(art, []);
        }

        Assert.True(await LoadingCardFiles.PrepareAsync(Games, Apps, "X", art));
        var card = CardKit.Decode(File.ReadAllBytes(Path.Combine(CardDir, "card.png")));
        Assert.Equal(((byte)6, (byte)8, (byte)13), CardKit.At(card, 640, 56 + 150));
    }

    [Fact]
    public async Task Everything_is_written_fresh_and_old_files_are_gone()
    {
        Directory.CreateDirectory(CardDir);
        File.WriteAllText(Path.Combine(CardDir, "old.txt"), "old");
        File.WriteAllText(Path.Combine(CardDir, "card.png"), "stale");
        Directory.CreateDirectory(LoadingCardFiles.ShotsDir(Apps));
        File.WriteAllText(Path.Combine(LoadingCardFiles.ShotsDir(Apps), "avsp.png"), "stale");
        Assert.True(await LoadingCardFiles.PrepareAsync(Games, Apps, "Second", null));
        Assert.False(File.Exists(Path.Combine(CardDir, "old.txt")));
        Assert.NotEqual("stale", File.ReadAllText(Path.Combine(CardDir, "card.png")));
        Assert.Empty(Directory.GetFileSystemEntries(LoadingCardFiles.ShotsDir(Apps)));
    }

    [Fact]
    public async Task Clear_removes_the_card_files_and_the_screenshots_and_is_safe_to_repeat()
    {
        await LoadingCardFiles.PrepareAsync(Games, Apps, "X", null);
        var shots = LoadingCardFiles.ShotsDir(Apps);
        File.WriteAllBytes(Path.Combine(shots, "avsp.png"), CardKit.Black());
        Directory.CreateDirectory(Path.Combine(shots, "sub"));
        File.WriteAllText(Path.Combine(shots, "sub", "x"), "x");
        LoadingCardFiles.Clear(Games);
        LoadingCardFiles.ClearShots(Apps);
        Assert.False(Directory.Exists(CardDir));
        Assert.True(Directory.Exists(shots));
        Assert.Empty(Directory.GetFileSystemEntries(shots));
        LoadingCardFiles.Clear(Games);
        LoadingCardFiles.ClearShots(Apps);
        LoadingCardFiles.ClearShots(new AppsPaths { AppsDir = Path.Combine(_tmp.FullName, "nowhere") });
    }

    [Fact]
    public async Task A_link_standing_where_the_screenshot_folder_goes_is_replaced_and_what_it_pointed_at_is_untouched()
    {
        var elsewhere = Directory.CreateDirectory(Path.Combine(_tmp.FullName, "elsewhere"));
        File.WriteAllText(Path.Combine(elsewhere.FullName, "keep.txt"), "keep");
        Directory.CreateDirectory(Apps.SavesDir);
        File.CreateSymbolicLink(LoadingCardFiles.ShotsDir(Apps), elsewhere.FullName);

        Assert.True(await LoadingCardFiles.PrepareAsync(Games, Apps, "X", null));
        Assert.Null(new DirectoryInfo(LoadingCardFiles.ShotsDir(Apps)).LinkTarget);
        Assert.True(Directory.Exists(LoadingCardFiles.ShotsDir(Apps)));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(elsewhere.FullName, "keep.txt")));

        // A link put there during the game: cleaning removes the link only.
        Directory.Delete(LoadingCardFiles.ShotsDir(Apps));
        File.CreateSymbolicLink(LoadingCardFiles.ShotsDir(Apps), elsewhere.FullName);
        LoadingCardFiles.ClearShots(Apps);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(elsewhere.FullName, "keep.txt")));
        Assert.False(Directory.Exists(LoadingCardFiles.ShotsDir(Apps)));
    }

    [Fact]
    public async Task A_link_inside_the_screenshot_folder_is_deleted_not_followed()
    {
        await LoadingCardFiles.PrepareAsync(Games, Apps, "X", null);
        var elsewhere = Directory.CreateDirectory(Path.Combine(_tmp.FullName, "elsewhere"));
        File.WriteAllText(Path.Combine(elsewhere.FullName, "keep.txt"), "keep");
        File.CreateSymbolicLink(Path.Combine(LoadingCardFiles.ShotsDir(Apps), "dir"), elsewhere.FullName);
        File.CreateSymbolicLink(Path.Combine(LoadingCardFiles.ShotsDir(Apps), "file.png"), Path.Combine(elsewhere.FullName, "keep.txt"));
        LoadingCardFiles.ClearShots(Apps);
        Assert.Empty(Directory.GetFileSystemEntries(LoadingCardFiles.ShotsDir(Apps)));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(elsewhere.FullName, "keep.txt")));
    }

    [Fact]
    public async Task Any_failure_means_no_card_and_nothing_left_behind_and_never_an_exception()
    {
        // The run folder is under a plain file: it can't be made.
        var blocker = Path.Combine(_tmp.FullName, "blocker");
        File.WriteAllText(blocker, "x");
        var badRun = new GamesPaths { RunDir = Path.Combine(blocker, "games") };
        Assert.False(await LoadingCardFiles.PrepareAsync(badRun, Apps, "X", null));
        Assert.False(Directory.Exists(Path.Combine(badRun.RunDir, "loading")));

        // The saves folder is under a plain file: the screenshot folder can't be made, so the card files are taken away again.
        var badApps = new AppsPaths { AppsDir = Path.Combine(blocker, "apps") };
        Assert.False(await LoadingCardFiles.PrepareAsync(Games, badApps, "X", null));
        Assert.False(Directory.Exists(CardDir));
    }

    [Fact]
    public async Task A_font_that_fails_while_drawing_means_no_card()
    {
        // An atlas that is too small for what its metrics say: drawing "?" reads outside it.
        var font = new LoadingCardFont(new byte[4], 1024, 100, "size 64\nascent 58\ndescent 14\ng 32 18 0 0 0 0 3 3\ng 63 30 2 -40 20 40 3 3\n");
        Assert.False(await LoadingCardFiles.PrepareAsync(Games, Apps, "?", null, font));
        Assert.False(Directory.Exists(CardDir));
    }

    [Fact]
    public async Task Making_the_card_is_quick()
    {
        var art = Path.Combine(_tmp.FullName, "box.png");
        File.WriteAllBytes(art, CardKit.Png(500, 700, (x, y) => ((byte)(x / 2), (byte)(y / 3), (byte)((x + y) / 5))));
        await LoadingCardFiles.PrepareAsync(Games, Apps, "Warm up", art);
        var watch = Stopwatch.StartNew();
        Assert.True(await LoadingCardFiles.PrepareAsync(Games, Apps, "Alien vs. Predator", art));
        // The aim is under 100 ms on a PC; the limit here is loose so a busy test machine doesn't fail it.
        Assert.True(watch.ElapsedMilliseconds < 2000, watch.ElapsedMilliseconds + " ms");
    }

    // ---- the settings ----

    [Fact]
    public void Without_the_card_the_settings_are_byte_for_byte_the_old_ones()
    {
        Assert.Equal(Fixture("retroarch-before-0.6.34.cfg"), RetroArchConfig.Build(new AppsPaths(), loading: false));
        Assert.Equal(Fixture("retroarch-before-0.6.34.cfg"), RetroArchConfig.Build(new AppsPaths()));
        foreach (var key in new[] { "input_overlay", "stdin_cmd_enable", "screenshot_directory", "video_gpu_screenshot", "auto_screenshot_filename" })
        {
            Assert.DoesNotContain(key, RetroArchConfig.Build(new AppsPaths()));
        }
    }

    [Fact]
    public void With_the_card_NES_and_SNES_get_exactly_the_seven_overlay_lines_more()
    {
        var plain = Fixture("retroarch-before-0.6.34.cfg");
        foreach (var name in new[] { "retroarch-0.6.34-loading-nes.cfg", "retroarch-0.6.34-loading-snes.cfg" })
        {
            var with = Fixture(name);
            Assert.Equal(with, RetroArchConfig.Build(new AppsPaths(), null, new GamesPaths(), null, false, false, true));
            AssertOnlyTheCardLinesAdded(plain, with);
        }
    }

    [Fact]
    public void With_the_card_arcade_keeps_its_own_keys_and_gets_the_same_seven_lines()
    {
        var arcadeWithout = RetroArchConfig.Build(new AppsPaths(), "plughw:CARD=Intel,DEV=0", new GamesPaths(), null, false, true, false);
        var with = Fixture("retroarch-0.6.34-loading-arcade.cfg");
        Assert.Equal(with, RetroArchConfig.Build(new AppsPaths(), "plughw:CARD=Intel,DEV=0", new GamesPaths(), null, false, true, true));
        AssertOnlyTheCardLinesAdded(arcadeWithout, with);
        Assert.Contains("system_directory = \"/var/lib/couchbox/apps/games/saves/system\"\n", with);
    }

    private static void AssertOnlyTheCardLinesAdded(string without, string with)
    {
        var added = with.TrimEnd('\n').Split('\n').Except(without.TrimEnd('\n').Split('\n')).ToArray();
        Assert.Equal(
            [
                "input_overlay_enable = \"true\"",
                "input_overlay = \"/run/couchbox/games/loading/overlay.cfg\"",
                "input_overlay_opacity = \"1.0\"",
                "stdin_cmd_enable = \"true\"",
                "video_gpu_screenshot = \"false\"",
                "auto_screenshot_filename = \"false\"",
                "screenshot_directory = \"/var/lib/couchbox/apps/games/saves/.loading\"",
            ],
            added);
        // Everything else is where it was, in the same order.
        Assert.Equal(without.TrimEnd('\n').Split('\n'), with.TrimEnd('\n').Split('\n').Where(l => !added.Contains(l)).ToArray());
        // The network command port stays off; only stdin takes commands, and the hotkey gate is still in place.
        Assert.Contains("network_cmd_enable = \"false\"\n", with);
        Assert.Contains("input_enable_hotkey = \"f15\"\n", with);
        Assert.Contains("notification_show_screenshot = \"false\"\n", with);
    }
}

/// <summary>The card in a real launch: files, watcher, cleanup, and a launch that survives any failure of it.</summary>
public sealed class LoadingCardPlayerTests : PlayerTestBase, IDisposable
{
    private readonly List<GamePlayer> _players = [];

    private string CardDir => Path.Combine(Games.RunDir, "loading");

    private string Shots => LoadingCardFiles.ShotsDir(Apps);

    private GameEntry Snes => new("Super Mario World", "snes", "SNES", "snes9x_libretro.so", Path.Combine(Tmp.FullName, "roms", "Secret Title (USA).nes"));

    private GamePlayer Make(CardClock clock, Func<GameEntry, string?>? art = null)
    {
        var player = new GamePlayer(Runner, Input, Games, Apps, clock, line => { lock (Log) { Log.Add(line); } }, TimeSpan.FromHours(1), fileExists: _ => true, sound: new SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") }, art: art, engines: EngineKit.RetroArch(Apps));
        _players.Add(player);
        return player;
    }

    private string[] Logged()
    {
        lock (Log)
        {
            return [.. Log];
        }
    }

    private static async Task Wait(CardClock clock, Func<bool> done)
    {
        for (var i = 0; i < 4000 && !done(); i++)
        {
            await clock.StepAsync(TimeSpan.FromSeconds(100), done);
        }

        Assert.True(done(), "timed out");
    }

    [Fact]
    public async Task A_launch_writes_the_card_turns_the_overlay_on_and_logs_it_without_paths()
    {
        var clock = new CardClock();
        var player = Make(clock);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Assert.True(File.Exists(Path.Combine(CardDir, "card.png")));
        Assert.True(File.Exists(Path.Combine(CardDir, "overlay.cfg")));
        Assert.True(Directory.Exists(Shots));
        var config = File.ReadAllText(Games.ConfigFile);
        Assert.Contains("input_overlay = \"" + Path.Combine(CardDir, "overlay.cfg") + "\"\n", config);
        Assert.Contains("screenshot_directory = \"" + Shots + "\"\n", config);
        Assert.Contains("stdin_cmd_enable = \"true\"\n", config);
        Assert.Contains("couchbox-games: loading card shown", Logged());
        Assert.DoesNotContain(Logged(), l => l.Contains(Tmp.FullName, StringComparison.Ordinal) || l.Contains("Secret", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("nes")]
    [InlineData("snes")]
    public async Task A_picture_hides_the_card_once_and_the_screenshots_are_cleaned_up(string system)
    {
        var clock = new CardClock();
        var player = Make(clock);
        var game = system == "nes" ? Rom : Snes;
        Runner.OnStart = g => g.Accept = line =>
        {
            if (line == "SCREENSHOT")
            {
                File.WriteAllBytes(Path.Combine(Shots, "frame.png"), clock.Now > TimeSpan.FromSeconds(1) ? CardKit.Real() : CardKit.Black());
            }

            return true;
        };
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(game));
        var fake = Runner.Last!;
        await Wait(clock, () => fake.Written().Contains("OVERLAY_NEXT"));
        Assert.Equal(1, fake.Written().Count(l => l == "OVERLAY_NEXT"));
        Assert.Matches(@"loading card hidden after \d+ ms \(picture\)", string.Join("\n", Logged()));
        await Until(() => Directory.GetFileSystemEntries(Shots).Length == 0);

        fake.Exit(0);
        await Until(() => !player.IsPlaying);
        Assert.False(Directory.Exists(CardDir));
        Assert.Empty(Directory.GetFileSystemEntries(Shots));
        Assert.Equal(1, fake.Written().Count(l => l == "OVERLAY_NEXT"));
    }

    [Fact]
    public async Task An_arcade_game_gets_the_card_too()
    {
        File.WriteAllText(Path.Combine(Apps.CoresDir, "mame2010_libretro.so"), "core");
        var set = ArcadeKit.Set(Path.Combine(Tmp.FullName, "roms", "mame"), "avsp");
        var game = new GameEntry("Alien vs. Predator", "arcade", "Arcade", "mame2010_libretro.so", set);
        var clock = new CardClock();
        var player = Make(clock);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(game));
        var config = File.ReadAllText(Games.ConfigFile);
        Assert.Contains("auto_remaps_enable = \"true\"\n", config);
        Assert.Contains("stdin_cmd_enable = \"true\"\n", config);
        Assert.Contains("input_overlay_opacity = \"1.0\"\n", config);
        Runner.Last!.Exit(0);
        await Until(() => !player.IsPlaying);
        Assert.False(Directory.Exists(CardDir));
    }

    [Fact]
    public async Task The_box_art_the_page_shows_is_on_the_card()
    {
        var art = Path.Combine(Tmp.FullName, "box.png");
        File.WriteAllBytes(art, CardKit.Solid(300, 400, 20, 200, 20));
        GameEntry? asked = null;
        var player = Make(new CardClock(), g =>
        {
            asked = g;
            return art;
        });
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Assert.Equal(Rom.Path, asked!.Path);
        var card = CardKit.Decode(File.ReadAllBytes(Path.Combine(CardDir, "card.png")));
        Assert.Equal(((byte)20, (byte)200, (byte)20), CardKit.At(card, 640, 200));
    }

    [Fact]
    public async Task A_picture_lookup_that_throws_still_gives_a_card_without_art()
    {
        var player = Make(new CardClock(), _ => throw new InvalidOperationException("no resolver"));
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Assert.True(File.Exists(Path.Combine(CardDir, "card.png")));
        Assert.Contains("input_overlay_enable = \"true\"\n", File.ReadAllText(Games.ConfigFile));
    }

    [Fact]
    public async Task When_the_card_cannot_be_written_the_game_still_starts_exactly_as_before()
    {
        // The saves folder is a plain file, so the screenshot folder can't be made.
        Directory.CreateDirectory(Path.GetDirectoryName(Apps.SavesDir)!);
        File.WriteAllText(Apps.SavesDir, "in the way");
        var player = Make(new CardClock());
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Assert.True(player.IsPlaying);
        Assert.Equal(RetroArchConfig.Build(Apps, null, Games), File.ReadAllText(Games.ConfigFile));
        Assert.DoesNotContain("input_overlay", File.ReadAllText(Games.ConfigFile));
        Assert.False(Directory.Exists(CardDir));
        Assert.DoesNotContain("couchbox-games: loading card shown", Logged());
        Assert.Empty(Runner.Last!.Written());
        Assert.Single(Runner.Started);
        Runner.Last.Exit(0);
        await Until(() => !player.IsPlaying);
    }

    [Fact]
    public async Task The_game_ending_while_the_card_is_up_sends_nothing_and_cleans_up()
    {
        var clock = new CardClock();
        var player = Make(clock);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Runner.Last!.Exit(0);
        await Until(() => !player.IsPlaying);
        Assert.Empty(Runner.Last.Written().Where(l => l == "OVERLAY_NEXT"));
        Assert.False(Directory.Exists(CardDir));
        Assert.Empty(Directory.GetFileSystemEntries(Shots));
        Assert.Equal(0, clock.Pending);
        Assert.Contains(Logged(), l => l.EndsWith("(game ended)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Back_while_the_card_shows_ends_the_game_cleanly()
    {
        var clock = new CardClock();
        var player = Make(clock);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        await player.EndAsync();
        await Until(() => !player.IsPlaying);
        Assert.True(Runner.Last!.Terminated);
        Assert.False(Directory.Exists(CardDir));
        Assert.Empty(Runner.Last.Written().Where(l => l == "OVERLAY_NEXT"));
        Assert.False(player.DidNotStart);
    }

    [Fact]
    public async Task Disposing_the_player_stops_the_watcher_without_sending_anything()
    {
        var clock = new CardClock();
        var player = Make(clock);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        player.Dispose();
        await Until(() => clock.Pending == 0);
        Assert.Empty(Runner.Last!.Written());
        Runner.Last.Exit(0);
    }

    [Fact]
    public async Task The_next_game_gets_a_fresh_card_and_the_old_watcher_cannot_touch_it()
    {
        var clock = new CardClock();
        var player = Make(clock);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Runner.Last!.Exit(0);
        await Until(() => !player.IsPlaying);
        Assert.False(Directory.Exists(CardDir));

        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Snes));
        Assert.True(File.Exists(Path.Combine(CardDir, "card.png")));
        Assert.Equal(2, Runner.Started.Count);
        Runner.Last!.Exit(0);
        await Until(() => !player.IsPlaying);
    }

    [Fact]
    public async Task A_game_that_never_started_leaves_no_card_files()
    {
        var player = Make(new CardClock());
        var broken = new GameEntry("X", "nes", "NES", "missing_libretro.so", Rom.Path);
        Assert.Equal(LaunchOutcome.Unavailable, await player.LaunchAsync(broken));
        Assert.False(Directory.Exists(CardDir));
    }

    public new void Dispose()
    {
        foreach (var p in _players)
        {
            p.Dispose();
        }

        Runner.Last?.Exit(0);
        base.Dispose();
    }
}

/// <summary>The real runner's stdin: lines reach the process, and nothing can block the launcher.</summary>
public class FlatpakGameRunnerStdinTests
{
    private static IRunningGame Start(FlatpakGameRunner runner, string script) =>
        runner.Start("/bin/sh", ["-c", script], new Dictionary<string, string>())!;

    [Fact]
    public void Lines_written_reach_the_process_in_order_with_a_newline()
    {
        var game = Start(new FlatpakGameRunner(keepErrors: true, stdinCommands: true), "read a; read b; echo \"got:$a:$b\" >&2");
        Assert.True(game.TryWriteLine("SCREENSHOT"));
        Assert.True(game.TryWriteLine("OVERLAY_NEXT"));
        Assert.True(game.Exited.Wait(5000));
        CardKit.Until(() => game.ErrorText.Contains("got:SCREENSHOT:OVERLAY_NEXT", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_stdin_commands_nothing_is_written_and_the_input_is_closed_as_before()
    {
        var game = Start(new FlatpakGameRunner(keepErrors: true), "if read a; then echo \"line:$a\" >&2; else echo eof >&2; fi");
        Assert.False(game.TryWriteLine("SCREENSHOT"));
        Assert.True(game.Exited.Wait(5000));
        CardKit.Until(() => game.ErrorText.Contains("eof", StringComparison.Ordinal));
    }

    [Fact]
    public void After_the_process_is_over_a_write_is_refused_and_never_throws()
    {
        var game = Start(new FlatpakGameRunner(stdinCommands: true), "exit 0");
        Assert.True(game.Exited.Wait(5000));
        Assert.False(game.TryWriteLine("SCREENSHOT"));
        Assert.False(game.TryWriteLine("OVERLAY_NEXT"));
    }

    [Fact]
    public void A_process_that_closes_its_input_makes_writes_fail_without_throwing()
    {
        var game = Start(new FlatpakGameRunner(stdinCommands: true), "exec 0<&-; sleep 2");
        var line = new string('x', 5000);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
        {
            _ = game.TryWriteLine(line);
        }

        Assert.True(watch.ElapsedMilliseconds < 2000, "a write waited on the process");
        CardKit.Until(() => !game.TryWriteLine("x"));
        game.TerminateAsync().Wait(10_000);
        Assert.True(game.Exited.Wait(10_000));
    }

    [Fact]
    public void A_process_that_never_reads_cannot_hold_the_caller_up_when_the_pipe_is_full()
    {
        var game = Start(new FlatpakGameRunner(stdinCommands: true), "sleep 30");
        var line = new string('x', 8000);
        var watch = Stopwatch.StartNew();
        var accepted = 0;
        for (var i = 0; i < 300; i++)
        {
            if (game.TryWriteLine(line))
            {
                accepted++;
            }
        }

        Assert.True(watch.ElapsedMilliseconds < 2000, "a write waited on the process: " + watch.ElapsedMilliseconds + " ms");
        Assert.InRange(accepted, 1, 299);
        CardKit.Until(() => !game.TryWriteLine(line));
        game.TerminateAsync().Wait(10_000);
        Assert.True(game.Exited.Wait(10_000));
        Assert.False(game.TryWriteLine("late"));
    }

    [Fact]
    public async Task Writes_from_many_threads_are_all_delivered_without_mixing_lines()
    {
        var game = Start(new FlatpakGameRunner(keepErrors: true, stdinCommands: true), "n=0; while read l; do n=$((n+1)); [ \"$l\" = \"SCREENSHOT\" ] || echo BAD >&2; [ $n -ge 12 ] && break; done; echo \"count:$n\" >&2");
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < 3; i++)
            {
                Assert.True(game.TryWriteLine("SCREENSHOT"));
            }
        })));
        Assert.True(game.Exited.Wait(5000));
        // Exited can fire before the asynchronous stderr reader has drained: wait for the line, then check for BAD.
        CardKit.Until(() => game.ErrorText.Contains("count:12", StringComparison.Ordinal), 3000);
        Assert.Contains("count:12", game.ErrorText);
        Assert.DoesNotContain("BAD", game.ErrorText);
    }

    [Fact]
    public void The_default_interface_member_refuses_so_other_runners_are_unaffected()
    {
        IRunningGame plain = new Plain();
        Assert.False(plain.TryWriteLine("SCREENSHOT"));
    }

    private sealed class Plain : IRunningGame
    {
        public Task<int> Exited => Task.FromResult(0);

        public Task TerminateAsync() => Task.CompletedTask;
    }
}

/// <summary>The pieces Program.cs wires together.</summary>
public sealed class LoadingCardWiringTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-wire-");

    public void Dispose() => _tmp.Delete(true);

    [Fact]
    public void The_game_runner_and_player_are_built_the_way_Program_builds_them_without_throwing()
    {
        var games = new GamesPaths { RunDir = Path.Combine(_tmp.FullName, "run") };
        var apps = new AppsPaths { AppsDir = Path.Combine(_tmp.FullName, "apps") };
        var resolver = new GameArtResolver(games, new ScreenScraperLoginStore(Path.Combine(_tmp.FullName, "ss", "login.json")), new HttpClient(new NoNetwork()));
        using var player = new GamePlayer(new FlatpakGameRunner(log: _ => { }, stdinCommands: true), new FakeInput(), games, apps, art: resolver.LocalFile, engines: EngineKit.RetroArch(apps));
        Assert.False(player.IsPlaying);
        Assert.Null(resolver.LocalFile(new GameEntry("X", "nes", "NES", "core", "/nowhere/X.nes")));
        resolver.Dispose();
    }

    [Fact]
    public async Task The_resolver_gives_the_file_the_games_page_shows_and_nothing_for_an_unknown_game()
    {
        var roms = Directory.CreateDirectory(Path.Combine(_tmp.FullName, "roms")).FullName;
        Directory.CreateDirectory(Path.Combine(roms, "boxart"));
        var rom = Path.Combine(roms, "Super Mario World (USA).sfc");
        File.WriteAllBytes(rom, [1, 2, 3, 4, 5, 6, 7, 8, 9]);
        var png = Path.Combine(roms, "boxart", "Super Mario World (USA).png");
        File.WriteAllBytes(png, CardKit.Solid(40, 50, 1, 2, 3));
        var game = new GameEntry("Super Mario World", "snes", "SNES", "core", rom);
        var games = new GamesPaths { ArtDir = Path.Combine(_tmp.FullName, "art"), RunDir = Path.Combine(_tmp.FullName, "run") };
        using var resolver = new GameArtResolver(games, new ScreenScraperLoginStore(Path.Combine(_tmp.FullName, "ss", "login.json")), new HttpClient(new NoNetwork()), log: _ => { });
        Assert.Null(resolver.LocalFile(game));
        resolver.Request([game]);
        for (var i = 0; i < 500 && resolver.LocalFile(game) is null; i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal(png, resolver.LocalFile(game));
        Assert.True(resolver.TryGet(GameArtResolver.KeyFor(game), out var tile));
        Assert.Equal(tile.Path, resolver.LocalFile(game));
    }

    // Any request would be a fetch from the internet, which the card must never do.
    private sealed class NoNetwork : HttpMessageHandler
    {
        public static int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }
}
