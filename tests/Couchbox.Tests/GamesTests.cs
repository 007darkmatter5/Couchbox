using System.Buffers.Binary;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Xunit;

namespace Couchbox.Tests;

public class GameTitleTests
{
    private static readonly IReadOnlyList<GameSystem> Systems = TestCatalog.Build().Find("games")!.GameSystems;

    [Theory]
    [InlineData("Super Mario World (USA).sfc", "Super Mario World")]
    [InlineData("zelda_ii_[!].nes", "zelda ii")]
    [InlineData("Super.Mario.Bros.nes", "Super Mario Bros")]
    [InlineData("Donkey Kong Country (Europe) (Rev 1) [!].smc", "Donkey Kong Country")]
    [InlineData("  Metroid   (JU)  .NES", "Metroid")]
    [InlineData("Contra.nes", "Contra")]
    [InlineData("Mega_Man_2_(U).nes", "Mega Man 2")]
    public void Titles_are_cleaned_and_keep_their_case(string file, string title)
    {
        Assert.Equal(title, GameTitles.Clean(file));
    }

    [Theory]
    [InlineData("(USA).nes", "(USA)")]
    [InlineData("[!].sfc", "[!]")]
    [InlineData("....nes", "...")]
    public void A_name_with_nothing_left_falls_back_to_the_file_name(string file, string expected)
    {
        Assert.Equal(expected, GameTitles.Clean(file));
    }

    [Theory]
    [InlineData("a.nes", "nes")]
    [InlineData("a.NES", "nes")]
    [InlineData("a.sfc", "snes")]
    [InlineData("a.smc", "snes")]
    [InlineData("a.SMC", "snes")]
    [InlineData("A.Sfc", "snes")]
    public void The_system_comes_from_the_extension_ignoring_case(string file, string system)
    {
        Assert.Equal(system, GameTitles.SystemFor(file, Systems)?.Id);
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData("noextension")]
    [InlineData("game.nes.bak")]
    [InlineData("nes")]
    [InlineData("a.zip")]
    public void Other_files_are_not_games(string file)
    {
        Assert.Null(GameTitles.SystemFor(file, Systems));
    }
}

public class GameScannerTests : IDisposable
{
    private static readonly IReadOnlyList<GameSystem> Systems = TestCatalog.Build().Find("games")!.GameSystems;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("couchbox-scan-");

    public void Dispose() => _root.Delete(true);

    private void Touch(string relative)
    {
        var path = Path.Combine(_root.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    [Fact]
    public async Task It_finds_games_below_the_top_by_extension_ignoring_case_and_skips_other_files()
    {
        Touch("Contra.nes");
        Touch("snes/Super Mario World (USA).sfc");
        Touch("snes/F-Zero.SMC");
        Touch("notes.txt");
        var result = await GameScanner.ScanAsync(_root.FullName, Systems);
        Assert.Equal(["Contra", "F-Zero", "Super Mario World"], GameScanner.Sort(result.Games).Select(g => g.Title));
        var snes = result.Games.Single(g => g.Title == "F-Zero");
        Assert.Equal("SNES", snes.SystemName);
        Assert.Equal("snes9x_libretro.so", snes.Core);
        Assert.Equal(Path.Combine(_root.FullName, "snes"), snes.Folder);
        Assert.False(result.TimedOut);
        Assert.False(result.Truncated);
    }

    [Fact]
    public async Task It_goes_four_folders_deep_and_no_further()
    {
        Touch("d1/d2/d3/d4/deep enough.sfc");
        Touch("d1/d2/d3/d4/d5/too deep.sfc");
        var result = await GameScanner.ScanAsync(_root.FullName, Systems);
        Assert.Equal(["deep enough"], result.Games.Select(g => g.Title));
    }

    [Fact]
    public async Task Hidden_files_and_folders_are_skipped()
    {
        Touch(".hidden/inside.nes");
        Touch(".dot.nes");
        Touch("visible/.also.nes");
        Touch("visible/shown.nes");
        var result = await GameScanner.ScanAsync(_root.FullName, Systems);
        Assert.Equal(["shown"], result.Games.Select(g => g.Title));
    }

    [Fact]
    public async Task It_looks_at_no_more_than_the_entry_limit()
    {
        for (var i = 0; i < 50; i++)
        {
            Touch($"g{i:00}.nes");
        }

        var result = await GameScanner.ScanAsync(_root.FullName, Systems, new ScanLimits { MaxEntries = 10 });
        Assert.True(result.Truncated);
        Assert.Equal(10, result.Games.Count);
    }

    [Fact]
    public async Task It_stops_at_the_time_limit_and_says_so()
    {
        for (var i = 0; i < 20; i++)
        {
            Touch($"g{i:00}.nes");
        }

        var result = await GameScanner.ScanAsync(_root.FullName, Systems, new ScanLimits { TimeLimit = TimeSpan.Zero });
        Assert.True(result.TimedOut);
    }

    [Fact]
    public async Task A_folder_that_is_not_there_gives_nothing_and_no_error()
    {
        var result = await GameScanner.ScanAsync(Path.Combine(_root.FullName, "gone"), Systems);
        Assert.Empty(result.Games);
    }

    [Fact]
    public void Games_are_sorted_by_title_without_regard_to_case()
    {
        var games = new[] { "banjo", "Alpha", "alpha", "Zelda" }.Select(t => new GameEntry(t, "nes", "NES", "c", "/x/" + t + ".nes"));
        Assert.Equal(["Alpha", "alpha", "banjo", "Zelda"], GameScanner.Sort(games).Select(g => g.Title));
    }
}

public class RetroArchConfigTests
{
    private static readonly AppsPaths Apps = new();

    [Fact]
    public void The_menus_and_hotkeys_can_not_be_reached()
    {
        var cfg = RetroArchConfig.Build(Apps);
        foreach (var line in new[]
        {
            "input_menu_toggle_gamepad_combo = \"0\"",
            "input_menu_toggle = \"nul\"",
            "input_menu_toggle_btn = \"nul\"",
            "input_enable_hotkey = \"f15\"",
            "config_save_on_exit = \"false\"",
            "quit_press_twice = \"false\"",
            "pause_nonactive = \"false\"",
            "menu_enable_widgets = \"false\"",
            "video_font_enable = \"false\"",
            "menu_show_load_content_animation = \"false\"",
            "savestate_auto_load = \"false\"",
            "savestate_auto_save = \"false\"",
            "menu_show_core_updater = \"false\"",
            "cheevos_enable = \"false\"",
            "discord_enable = \"false\"",
            "notification_show_autoconfig = \"false\"",
            "notification_show_screenshot = \"false\"",
        })
        {
            Assert.Contains(line + "\n", cfg);
        }

        Assert.Equal("f15", RetroArchConfig.HotkeyGate);
        Assert.DoesNotContain("aspect_ratio_index", cfg);
        Assert.Contains("video_aspect_ratio_auto = \"true\"\n", cfg);
    }

    [Fact]
    public void Saves_go_to_the_saves_folder_and_nowhere_near_the_games()
    {
        var cfg = RetroArchConfig.Build(Apps);
        Assert.Contains("savefile_directory = \"/var/lib/couchbox/apps/games/saves\"\n", cfg);
        Assert.Contains("savestate_directory = \"/var/lib/couchbox/apps/games/saves\"\n", cfg);
        Assert.DoesNotContain("/var/lib/couchbox/games", cfg);
    }

    [Fact]
    public void The_video_audio_and_pad_settings_are_the_agreed_ones()
    {
        var cfg = RetroArchConfig.Build(Apps);
        foreach (var line in new[]
        {
            "video_fullscreen = \"true\"", "video_windowed_fullscreen = \"true\"", "video_driver = \"gl\"",
            "video_smooth = \"false\"", "video_shader_enable = \"false\"", "audio_driver = \"alsa\"",
            "input_driver = \"wayland\"", "input_joypad_driver = \"udev\"", "input_autodetect_enable = \"true\"",
            "joypad_autoconfig_dir = \"/app/share/libretro/autoconfig\"", "libretro_info_path = \"/app/share/libretro/info\"",
            "assets_directory = \"/app/share/libretro/assets/\"",
        })
        {
            Assert.Contains(line + "\n", cfg);
        }
    }

    [Fact]
    public void A_keyboard_or_remote_plays_player_one()
    {
        var cfg = RetroArchConfig.Build(Apps);
        foreach (var (pad, key) in new[]
        {
            ("up", "up"), ("down", "down"), ("left", "left"), ("right", "right"), ("a", "enter"), ("b", "backspace"),
            ("y", "a"), ("x", "s"), ("start", "space"), ("select", "tab"), ("l", "q"), ("r", "w"),
        })
        {
            Assert.Contains($"input_player1_{pad} = \"{key}\"\n", cfg);
        }
    }

    [Fact]
    public void Every_line_is_a_plain_key_and_quoted_value()
    {
        foreach (var line in RetroArchConfig.Build(Apps).TrimEnd('\n').Split('\n'))
        {
            Assert.Matches("^[a-z0-9_]+ = \"[^\"]*\"$", line);
        }
    }

    [Fact]
    public void It_is_written_fresh_each_time()
    {
        var dir = Directory.CreateTempSubdirectory("couchbox-cfg-");
        try
        {
            var games = new GamesPaths { RunDir = Path.Combine(dir.FullName, "games") };
            RetroArchConfig.Write(games, Apps);
            File.WriteAllText(games.ConfigFile, "tampered");
            RetroArchConfig.Write(games, Apps);
            Assert.Equal(RetroArchConfig.Build(Apps, null, games), File.ReadAllText(games.ConfigFile));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}

public class GameLaunchTests
{
    private static readonly GameEntry Mario = new("Mario", "snes", "SNES", "snes9x_libretro.so", "/var/lib/couchbox/shares/games/snes/Mario.sfc");

    [Fact]
    public void The_command_takes_the_whole_box_away_then_gives_back_exactly_four_folders()
    {
        var args = RetroArchLaunch.FlatpakArgs(new GamesPaths(), new AppsPaths(), Mario, softwareGraphics: false);
        Assert.Equal(
            [
                "run",
                "--installation=couchbox",
                "--nofilesystem=host",
                "--filesystem=/var/lib/couchbox/shares/games/snes:ro",
                "--filesystem=/var/lib/couchbox/apps/games/cores:ro",
                "--filesystem=/var/lib/couchbox/apps/games/saves",
                "--filesystem=/run/couchbox/games:ro",
                "--env=XCURSOR_THEME=couchbox-blank",
                "--env=XCURSOR_PATH=/run/host/share/icons",
                "org.libretro.RetroArch",
                "-f",
                "--config",
                "/run/couchbox/games/retroarch.cfg",
                "-L",
                "/var/lib/couchbox/apps/games/cores/snes9x_libretro.so",
                "/var/lib/couchbox/shares/games/snes/Mario.sfc",
            ],
            args);
    }

    [Fact]
    public void Only_the_expected_grants_are_given_and_the_games_folder_is_read_only()
    {
        var args = RetroArchLaunch.FlatpakArgs(new GamesPaths(), new AppsPaths(), Mario, softwareGraphics: false);
        var grants = args.Where(a => a.StartsWith("--filesystem", StringComparison.Ordinal) || a.StartsWith("--nofilesystem", StringComparison.Ordinal)).ToList();
        Assert.Equal(5, grants.Count);
        Assert.Contains("--nofilesystem=host", grants);
        Assert.Single(grants, g => g.EndsWith("/saves", StringComparison.Ordinal));
        Assert.All(grants.Where(g => !g.EndsWith("/saves", StringComparison.Ordinal) && g != "--nofilesystem=host"), g => Assert.EndsWith(":ro", g));
        Assert.DoesNotContain(args, a => a.StartsWith("--device") || a.StartsWith("--socket") || a.StartsWith("--share") || a.StartsWith("--talk"));
        Assert.DoesNotContain(args, a => a is "--filesystem=host" or "--filesystem=home" or "--filesystem=/");
    }

    [Fact]
    public void On_software_graphics_the_emulator_is_told_so()
    {
        var args = RetroArchLaunch.FlatpakArgs(new GamesPaths(), new AppsPaths(), Mario, softwareGraphics: true);
        Assert.Contains("--env=LIBGL_ALWAYS_SOFTWARE=1", args);
        Assert.True(Array.IndexOf(args, "--env=LIBGL_ALWAYS_SOFTWARE=1") < Array.IndexOf(args, "org.libretro.RetroArch"));
    }
}

public class GameInputTests
{
    private static byte[] Event(ushort type, ushort code, int value)
    {
        var b = new byte[24];
        BinaryPrimitives.WriteInt64LittleEndian(b, 1_700_000_000);
        BinaryPrimitives.WriteInt64LittleEndian(b.AsSpan(8), 123456);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(16), type);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(18), code);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(20), value);
        return b;
    }

    [Fact]
    public void Events_are_read_as_24_byte_records()
    {
        var buffer = Event(1, 0x13c, 1).Concat(Event(0, 0, 0)).Concat(Event(1, 30, -1)).ToArray();
        var events = InputEvent.Parse(buffer, out var consumed);
        Assert.Equal(72, consumed);
        Assert.Equal(new InputEvent(1, 0x13c, 1), events[0]);
        Assert.Equal(new InputEvent(0, 0, 0), events[1]);
        Assert.Equal(new InputEvent(1, 30, -1), events[2]);
    }

    [Fact]
    public void A_partial_record_at_the_end_is_left_alone()
    {
        var buffer = Event(1, 1, 1).Concat(new byte[10]).ToArray();
        var events = InputEvent.Parse(buffer, out var consumed);
        Assert.Single(events);
        Assert.Equal(24, consumed);
        Assert.Empty(InputEvent.Parse(new byte[23], out consumed));
        Assert.Equal(0, consumed);
    }

    [Theory]
    [InlineData(0x13c)]
    [InlineData(172)]
    [InlineData(88)]
    public void These_keys_going_down_end_the_game(ushort code)
    {
        Assert.True(new InputEvent(1, code, 1).EndsGame);
        Assert.False(new InputEvent(1, code, 0).EndsGame);
        Assert.False(new InputEvent(1, code, 2).EndsGame);
        Assert.False(new InputEvent(4, code, 1).EndsGame);
    }

    [Theory]
    [InlineData(1)] // Esc
    [InlineData(158)] // Back
    [InlineData(28)]
    [InlineData(14)]
    [InlineData(30)]
    [InlineData(0x130)]
    [InlineData(0x13b)]
    [InlineData(0x13d)]
    [InlineData(57)]
    public void Other_keys_and_buttons_never_do(ushort code)
    {
        Assert.False(new InputEvent(1, code, 1).EndsGame);
        Assert.False(InputEvent.IsEndGameKey(code));
    }

    [Fact]
    public void The_end_game_keys_are_exactly_these_three()
    {
        var all = Enumerable.Range(0, 0x300).Select(i => (ushort)i).Where(InputEvent.IsEndGameKey).ToList();
        Assert.Equal([88, 172, 0x13c], all);
    }

    [Fact]
    public void The_input_code_never_takes_a_device_over()
    {
        var path = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Apps/GameInput.cs");
        var source = string.Join('\n', File.ReadAllLines(path).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.TrimStart().StartsWith("///", StringComparison.Ordinal)));
        Assert.DoesNotContain("EVIOCGRAB", source);
        // The only questions asked of a device are the two read-only ones: its key bits and its id.
        var calls = System.Text.RegularExpressions.Regex.Matches(source, @"\bioctl\(fd, (\w+),").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["EviocGbitKey", "EviocGid"], calls);
    }

    [Fact]
    public void Process_trees_come_from_the_parent_ids()
    {
        var parents = new Dictionary<int, int> { [10] = 1, [11] = 10, [12] = 11, [13] = 10, [20] = 1, [21] = 20 };
        Assert.Equal([10, 11, 13, 12], ProcessTree.Descendants(parents, 10));
        Assert.Equal([20, 21], ProcessTree.Descendants(parents, 20));
        Assert.Equal([99], ProcessTree.Descendants(parents, 99));
        Assert.Equal(7, ProcessTree.ParentOf("123 (my (odd) name) S 7 123 123 0 -1"));
        Assert.Null(ProcessTree.ParentOf("garbage"));
        Assert.Contains(Environment.ProcessId, ProcessTree.ReadParents().Keys);
    }
}

public sealed class GameClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

public sealed class FakeGame : IRunningGame
{
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool Terminated { get; private set; }

    /// <summary>The lines written to the game's stdin, in order. A test can set Accept to refuse some.</summary>
    public List<string> Lines { get; } = [];

    public Func<string, bool>? Accept { get; set; }

    public Task<int> Exited => _exit.Task;

    public bool TryWriteLine(string line)
    {
        lock (Lines)
        {
            if (Accept is not null && !Accept(line))
            {
                return false;
            }

            Lines.Add(line);
            return true;
        }
    }

    public string[] Written()
    {
        lock (Lines)
        {
            return [.. Lines];
        }
    }

    public Task TerminateAsync()
    {
        Terminated = true;
        _exit.TrySetResult(143);
        return Task.CompletedTask;
    }

    public void Exit(int code) => _exit.TrySetResult(code);
}

public sealed class FakeGameRunner : IGameRunner
{
    public List<(string File, string[] Args, Dictionary<string, string> Environment)> Started { get; } = [];

    public FakeGame? Last { get; private set; }

    /// <summary>Called with each new fake game before Start returns (a test can make it answer stdin lines).</summary>
    public Action<FakeGame>? OnStart { get; set; }

    public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment)
    {
        Last = new FakeGame();
        OnStart?.Invoke(Last);
        Started.Add((file, args.ToArray(), new Dictionary<string, string>(environment)));
        return Last;
    }
}

public sealed class FakeInput : IGameInput
{
    private Action? _callback;

    public bool Watching { get; private set; }

    public LeaveGameSetting? LastSetting { get; private set; }

    public IDisposable Watch(Action endKeyPressed, LeaveGameSetting leave)
    {
        LastSetting = leave;
        _callback = endKeyPressed;
        Watching = true;
        return new Stop(this);
    }

    public void Press() => _callback?.Invoke();

    private sealed class Stop(FakeInput owner) : IDisposable
    {
        public void Dispose() => owner.Watching = false;
    }
}

public abstract class PlayerTestBase : IDisposable
{
    protected readonly DirectoryInfo Tmp = Directory.CreateTempSubdirectory("couchbox-play-");
    protected readonly FakeGameRunner Runner = new();
    protected readonly FakeInput Input = new();
    protected readonly GameClock Time = new();
    protected readonly List<string> Log = [];

    protected PlayerTestBase()
    {
        Apps = new AppsPaths { AppsDir = Path.Combine(Tmp.FullName, "apps") };
        Games = new GamesPaths
        {
            RunDir = Path.Combine(Tmp.FullName, "run/games"),
            RuntimeDir = Path.Combine(Tmp.FullName, "xdg"),
            GraphicsFile = Path.Combine(Tmp.FullName, "graphics"),
            LocalGamesDir = Path.Combine(Tmp.FullName, "local"),
            ConfigDir = Path.Combine(Tmp.FullName, "config"),
            ProcInputDevices = Path.Combine(Tmp.FullName, "proc-input-devices"),
        };
        Directory.CreateDirectory(Apps.CoresDir);
        Directory.CreateDirectory(Games.RuntimeDir!);
        File.WriteAllText(Path.Combine(Apps.CoresDir, "fceumm_libretro.so"), "core");
        File.WriteAllText(Path.Combine(Apps.CoresDir, "snes9x_libretro.so"), "core");
        File.WriteAllText(Path.Combine(Games.RuntimeDir!, "wayland-0"), string.Empty);
        Directory.CreateDirectory(Path.Combine(Tmp.FullName, "roms"));
        File.WriteAllText(Path.Combine(Tmp.FullName, "roms", "Secret Title (USA).nes"), "rom");
        Player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true, leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") }, engines: EngineKit.RetroArch(Apps));
    }

    protected AppsPaths Apps { get; }

    protected GamesPaths Games { get; }

    protected GamePlayer Player { get; }

    protected GameEntry Rom => new("Secret Title", "nes", "NES", "fceumm_libretro.so", Path.Combine(Tmp.FullName, "roms", "Secret Title (USA).nes"));

    protected static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done(), "timed out");
    }

    public void Dispose()
    {
        Player.Dispose();
        // The player's game-ended cleanup may delete <run>/loading concurrently; retry and never throw.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(Tmp.FullName)) Tmp.Delete(true);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}

public class GamePlayerTests : PlayerTestBase
{
    [Fact]
    public async Task A_game_starts_with_the_agreed_command_and_environment()
    {
        Assert.Equal(LaunchOutcome.Started, await Player.LaunchAsync(Rom));
        var (file, args, env) = Assert.Single(Runner.Started);
        Assert.Equal("/usr/bin/setpriv", file);
        Assert.Equal(["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak", .. RetroArchLaunch.FlatpakArgs(Games, Apps, Rom, softwareGraphics: false)], args);
        Assert.Equal(Games.RuntimeDir, env["XDG_RUNTIME_DIR"]);
        Assert.Equal("wayland-0", env["WAYLAND_DISPLAY"]);
        Assert.True(Player.IsPlaying);
        Assert.Equal("Secret Title", Player.Current!.Title);
        Assert.True(Input.Watching);
        // The Loading card is written with every launch, so its overlay keys are in the file (the fixtures cover the no-card text).
        Assert.Equal(RetroArchConfig.Build(Apps, null, Games, loading: true), File.ReadAllText(Games.ConfigFile));
    }

    [Fact]
    public async Task The_emulator_is_asked_for_its_log_only_if_Diagnostic_mode_is_on_when_the_game_starts()
    {
        Assert.DoesNotContain("--verbose", RetroArchLaunch.FlatpakArgs(Games, Apps, Rom, softwareGraphics: false));
        Assert.Equal(LaunchOutcome.Started, await Player.LaunchAsync(Rom));
        Assert.DoesNotContain("--verbose", Runner.Started[0].Args);
        await Player.EndAsync();

        var on = false;
        using var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true, diagnosticsOn: () => on, engines: EngineKit.RetroArch(Apps));
        on = true;
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        var args = Runner.Started[1].Args;
        Assert.Contains("--verbose", args);
        Assert.True(Array.IndexOf(args, "--verbose") > Array.IndexOf(args, "-f") && Array.IndexOf(args, "--verbose") < Array.IndexOf(args, "--config"));
        Assert.Equal([.. RetroArchLaunch.FlatpakArgs(Games, Apps, Rom, softwareGraphics: false, verbose: true)], args.Skip(args.Length - RetroArchLaunch.FlatpakArgs(Games, Apps, Rom, false, true).Length));

        // Turning it off mid-game changes nothing until the next game.
        on = false;
        await player.EndAsync();
        await Until(() => !player.IsPlaying);
        Time.Advance(GamePlayer.IgnoreAfter + TimeSpan.FromSeconds(1));
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Assert.DoesNotContain("--verbose", Runner.Started[2].Args);
    }

    [Fact]
    public async Task Without_setpriv_the_game_starts_with_flatpak_directly()
    {
        using var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => false, engines: EngineKit.RetroArch(Apps));
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        var (file, args, _) = Assert.Single(Runner.Started);
        Assert.Equal("/usr/bin/flatpak", file);
        Assert.Equal(RetroArchLaunch.FlatpakArgs(Games, Apps, Rom, softwareGraphics: false), args);
    }

    [Fact]
    public async Task The_game_drops_the_launchers_capabilities_while_the_service_keeps_one()
    {
        var unit = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/systemd/system/couchbox-launcher.service"));
        Assert.Contains("AmbientCapabilities=", unit);
        await Player.LaunchAsync(Rom);
        var (file, args, _) = Assert.Single(Runner.Started);
        Assert.Equal("/usr/bin/setpriv", file);
        Assert.Equal(["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak", "run"], args.Take(4));
    }

    [Fact]
    public async Task Software_graphics_from_the_kiosk_are_passed_on()
    {
        File.WriteAllText(Games.GraphicsFile, "renderer=software reason=default virt=none\n");
        await Player.LaunchAsync(Rom);
        Assert.Contains("--env=LIBGL_ALWAYS_SOFTWARE=1", Runner.Started[0].Args);
    }

    [Theory]
    [InlineData("renderer=gpu reason=auto driver=i915 virt=none")]
    [InlineData("renderer=gpu reason=cmdline driver=none virt=none")]
    public async Task GPU_graphics_from_the_kiosk_add_no_software_switch(string line)
    {
        File.WriteAllText(Games.GraphicsFile, line + "\n");
        await Player.LaunchAsync(Rom);
        Assert.DoesNotContain("--env=LIBGL_ALWAYS_SOFTWARE=1", Runner.Started[0].Args);
    }

    [Fact]
    public async Task The_new_software_line_still_counts_as_software()
    {
        File.WriteAllText(Games.GraphicsFile, "renderer=software reason=fallback driver=i915 virt=none failed=page\n");
        await Player.LaunchAsync(Rom);
        Assert.Contains("--env=LIBGL_ALWAYS_SOFTWARE=1", Runner.Started[0].Args);
    }

    [Fact]
    public async Task The_launcher_ignores_input_while_playing_and_for_a_second_after()
    {
        Assert.False(Player.IgnoreInput);
        await Player.LaunchAsync(Rom);
        Assert.True(Player.IgnoreInput);

        Runner.Last!.Exit(0);
        await Until(() => !Player.IsPlaying);
        Assert.False(Input.Watching);
        Assert.True(Player.IgnoreInput);
        Time.Advance(TimeSpan.FromMilliseconds(900));
        Assert.True(Player.IgnoreInput);
        Time.Advance(TimeSpan.FromMilliseconds(200));
        Assert.False(Player.IgnoreInput);
        Assert.Equal(Rom.Path, Player.LastPath);
    }

    [Fact]
    public async Task The_end_key_stops_the_game_and_that_is_not_a_failure()
    {
        await Player.LaunchAsync(Rom);
        Input.Press();
        await Until(() => !Player.IsPlaying);
        Assert.True(Runner.Last!.Terminated);
        Assert.False(Player.DidNotStart);
    }

    [Fact]
    public async Task Pressing_the_end_key_twice_stops_it_once()
    {
        await Player.LaunchAsync(Rom);
        await Task.WhenAll(Player.EndAsync(), Player.EndAsync());
        await Until(() => !Player.IsPlaying);
        Assert.True(Runner.Last!.Terminated);
    }

    [Fact]
    public async Task A_game_that_fails_within_five_seconds_didnt_start()
    {
        await Player.LaunchAsync(Rom);
        Time.Advance(TimeSpan.FromSeconds(2));
        Runner.Last!.Exit(1);
        await Until(() => !Player.IsPlaying);
        Assert.True(Player.DidNotStart);
        Player.ClearNotice();
        Assert.False(Player.DidNotStart);
    }

    [Fact]
    public async Task A_game_that_fails_later_or_ends_cleanly_did_start()
    {
        await Player.LaunchAsync(Rom);
        Time.Advance(TimeSpan.FromSeconds(30));
        Runner.Last!.Exit(1);
        await Until(() => !Player.IsPlaying);
        Assert.False(Player.DidNotStart);

        await Player.LaunchAsync(Rom);
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsPlaying);
        Assert.False(Player.DidNotStart);
    }

    [Fact]
    public async Task A_folder_that_does_not_answer_means_no_launch()
    {
        var gone = new GameEntry("Gone", "nes", "NES", "fceumm_libretro.so", Path.Combine(Tmp.FullName, "missing", "Gone.nes"));
        Assert.Equal(LaunchOutcome.Offline, await Player.LaunchAsync(gone));
        Assert.Empty(Runner.Started);
        Assert.False(Player.IsPlaying);
        Assert.False(Player.IgnoreInput);
    }

    [Fact]
    public async Task Only_one_game_at_a_time()
    {
        var first = await Player.LaunchAsync(Rom);
        var second = await Player.LaunchAsync(Rom);
        Assert.Equal(LaunchOutcome.Started, first);
        Assert.Equal(LaunchOutcome.Busy, second);
        Assert.Single(Runner.Started);
    }

    [Fact]
    public async Task Without_the_screen_or_the_emulator_files_nothing_starts()
    {
        File.Delete(Path.Combine(Games.RuntimeDir!, "wayland-0"));
        Assert.Equal(LaunchOutcome.Unavailable, await Player.LaunchAsync(Rom));
        File.WriteAllText(Path.Combine(Games.RuntimeDir!, "wayland-0"), string.Empty);
        File.Delete(Path.Combine(Apps.CoresDir, "fceumm_libretro.so"));
        Assert.Equal(LaunchOutcome.Unavailable, await Player.LaunchAsync(Rom));
        Assert.Empty(Runner.Started);
        Assert.False(Player.IsPlaying);
    }

    [Fact]
    public async Task The_log_never_holds_a_game_name_or_a_path()
    {
        await Player.LaunchAsync(Rom);
        Runner.Last!.Exit(3);
        await Until(() => !Player.IsPlaying);
        Assert.NotEmpty(Log);
        Assert.All(Log, line =>
        {
            Assert.StartsWith("couchbox-games: ", line);
            Assert.DoesNotContain("Secret", line);
            Assert.DoesNotContain(Tmp.FullName, line);
            Assert.DoesNotContain(".nes", line);
        });
    }

    [Fact]
    public void No_log_line_in_the_games_code_can_print_a_title_a_path_or_a_folder()
    {
        var root = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Apps");
        foreach (var file in Directory.EnumerateFiles(root, "*.cs"))
        {
            foreach (var line in File.ReadLines(file).Where(l => l.Contains("_log(", StringComparison.Ordinal) || l.Contains("Console.", StringComparison.Ordinal)))
            {
                Assert.DoesNotMatch(@"\b(Title|Path|Folder|FullName|game\.|Rom)\b", line);
            }
        }
    }
}

public class GameLibraryTests : PlayerTestBase
{
    private readonly FolderPaths _folderPaths;

    public GameLibraryTests()
    {
        _folderPaths = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    private static FolderItem Folder(string id, string? usedFor, FolderState state = FolderState.Online) =>
        new(id, id, FolderTypes.Smb, FolderAccess.ReadOnly, usedFor, state, null, true);

    private GameLibrary Library(params FolderItem[] folders) =>
        new(new MockFolderClient(folders), _folderPaths, Games, () => TestCatalog.Build().Find("games")!.GameSystems);

    private void Rom(string relative)
    {
        var path = Path.Combine(Tmp.FullName, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
    }

    [Fact]
    public async Task Games_come_from_games_folders_and_the_local_folder_sorted_by_title()
    {
        // Only the picked ROMs folder is scanned (not the Games folder's top, not a sibling), plus the local folder.
        Rom("shares/rom/ROMs/Mario (USA).nes");
        Rom("shares/rom/ROMs/Zelda.sfc");
        Rom("shares/rom/Top.nes");
        Rom("shares/rom/Other/Side.nes");
        Rom("shares/media/Movie.nes");
        Rom("local/Alpha.smc");
        var result = await Library(Folder("rom", "games"), Folder("media", "Movies, shows and music")).ScanAsync();
        Assert.Equal(LibraryState.Found, result.State);
        Assert.Equal(["Alpha", "Mario", "Zelda"], result.Games.Select(g => g.Title));
        Assert.Equal(["SNES", "NES", "SNES"], result.Games.Select(g => g.SystemName));
    }

    [Fact]
    public async Task No_games_folder_anywhere_says_to_add_one()
    {
        var result = await Library(Folder("media", "Movies, shows and music")).ScanAsync();
        Assert.Equal(LibraryState.NoFolder, result.State);
        Assert.Empty(result.Games);
        Assert.Equal(LibraryState.NoFolder, (await Library().ScanAsync()).State);
    }

    [Fact]
    public async Task An_offline_folder_says_offline()
    {
        Rom("shares/games/ROMs/Zelda.sfc");
        var result = await Library(Folder("games", "ROMs", FolderState.Offline)).ScanAsync();
        Assert.Equal(LibraryState.Offline, result.State);
        var wrong = await Library(Folder("games", "ROMs", FolderState.WrongPassword)).ScanAsync();
        Assert.Equal(LibraryState.Offline, wrong.State);
        var denied = await Library(Folder("games", "ROMs", FolderState.AccessDenied)).ScanAsync();
        Assert.Equal(LibraryState.Offline, denied.State);
    }

    [Fact]
    public async Task A_folder_that_will_not_open_counts_as_offline()
    {
        var result = await Library(Folder("games", "ROMs")).ScanAsync();
        Assert.Equal(LibraryState.Offline, result.State);
    }

    [Fact]
    public async Task A_folder_with_no_games_says_so()
    {
        Rom("shares/games/ROMs/readme.txt");
        var result = await Library(Folder("games", "ROMs")).ScanAsync();
        Assert.Equal(LibraryState.Empty, result.State);
    }

    [Fact]
    public async Task The_games_page_shows_its_empty_sentences_and_plays_a_tile()
    {
        Rom("shares/games/ROMs/Zelda.sfc");
        Rom("shares/games/ROMs/Contra.nes");
        var vm = new GamesViewModel(Library(Folder("games", "ROMs")), Player);
        Assert.True(vm.Scanning);
        await vm.ScanAsync();
        Assert.False(vm.Scanning);
        Assert.Equal(["Contra", "Zelda"], vm.Games.Select(g => g.Title));
        Assert.Null(vm.EmptyMessage);

        // Move to the second tile and play it.
        Assert.True(vm.Handle(NavCommand.Right));
        Assert.Equal(1, vm.Index);
        Assert.True(vm.Handle(NavCommand.Select));
        await vm.Work;
        Assert.True(vm.Playing);
        Assert.Equal("Zelda", vm.PlayingTitle);
        Assert.EndsWith("Zelda.sfc", Runner.Started[0].Args[^1]);
        Assert.Contains(Runner.Started[0].Args, a => a.EndsWith("/snes9x_libretro.so", StringComparison.Ordinal));

        // While it plays, keys are not the page's.
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.True(vm.Playing);

        // When it ends, the same tile still has the highlight.
        Time.Advance(TimeSpan.FromSeconds(60));
        Runner.Last!.Exit(0);
        await Until(() => !vm.Playing);
        await vm.ScanAsync();
        Assert.Equal(1, vm.Index);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task The_empty_pages_have_one_plain_sentence_each()
    {
        var none = new GamesViewModel(Library(), Player);
        await none.ScanAsync();
        Assert.Equal("Add a Games folder in Settings, Network folders.", none.EmptyMessage);
        Assert.True(none.ShowAddFolder);
        var asked = false;
        none.AddFolderRequested += () => asked = true;
        none.Handle(NavCommand.Select);
        Assert.True(asked);

        var offline = new GamesViewModel(Library(Folder("games", "ROMs", FolderState.Offline)), Player);
        await offline.ScanAsync();
        Assert.Equal("Your Games folder is offline right now.", offline.EmptyMessage);
        Assert.False(offline.ShowAddFolder);

        Rom("shares/games/ROMs/readme.txt");
        var empty = new GamesViewModel(Library(Folder("games", "ROMs")), Player);
        await empty.ScanAsync();
        Assert.Equal("No NES or SNES games in your Games folder yet.", empty.EmptyMessage);
    }

    [Fact]
    public async Task Playing_a_game_whose_folder_went_away_says_offline_and_does_not_launch()
    {
        Rom("shares/games/ROMs/Zelda.sfc");
        var vm = new GamesViewModel(Library(Folder("games", "ROMs")), Player);
        await vm.ScanAsync();
        Directory.Delete(Path.Combine(Tmp.FullName, "shares/games/ROMs"), true);
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Assert.Equal("Your Games folder is offline right now.", vm.Notice);
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public async Task A_game_that_does_not_start_says_so_in_plain_words()
    {
        Rom("shares/games/ROMs/Zelda.sfc");
        var vm = new GamesViewModel(Library(Folder("games", "ROMs")), Player);
        await vm.ScanAsync();
        vm.Handle(NavCommand.Select);
        await vm.Work;
        Runner.Last!.Exit(1);
        await Until(() => !vm.Playing);
        Assert.Equal("That game didn't start.", vm.Notice);
        vm.Handle(NavCommand.Down);
        Assert.Null(vm.Notice);
    }

    [Fact]
    public void The_grid_moves_by_rows_and_columns()
    {
        var grid = new TileGrid(4);
        grid.Reset(10);
        grid.Move(NavCommand.Down);
        Assert.Equal(4, grid.Index);
        grid.Move(NavCommand.Down);
        Assert.Equal(8, grid.Index);
        grid.Move(NavCommand.Down);
        Assert.Equal(8, grid.Index);
        grid.Move(NavCommand.Right);
        grid.Move(NavCommand.Right);
        Assert.Equal(9, grid.Index);
        grid.Move(NavCommand.Up);
        Assert.Equal(5, grid.Index);
        grid.Reset(10, 5);
        grid.Move(NavCommand.Down);
        Assert.Equal(9, grid.Index);
        Assert.False(grid.Move(NavCommand.Back));
        Assert.True(grid.Move(NavCommand.Left));
    }
}
