using System.Text;
using System.Xml.Linq;
using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>What is written before an arcade game, and that NES and SNES settings stay byte for byte what they were.</summary>
public class ArcadeLaunchTests : PlayerTestBase
{
    private GameEntry? _altered;

    private GameEntry Altered => _altered ??= new("Altered Beast", "arcade", "Arcade", "mame2010_libretro.so", ArcadeKit.Set(Path.Combine(Tmp.FullName, "roms", "mame"), "altbeast"));

    private GameEntry Snes => new("Zelda", "snes", "SNES", "snes9x_libretro.so", Path.Combine(Tmp.FullName, "roms", "Secret Title (USA).nes"));

    public ArcadeLaunchTests()
    {
        File.WriteAllText(Path.Combine(Apps.CoresDir, "mame2010_libretro.so"), "core");
    }

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Config", name));

    private string Remap => Path.Combine(Games.RunDir, "arcade-remaps", "MAME 2010", "MAME 2010.rmp");

    // ---- NES and SNES: nothing changes ----

    [Fact]
    public void The_settings_for_every_other_game_are_byte_for_byte_what_they_were_before_arcade()
    {
        Assert.Equal(Fixture("retroarch-before-0.6.34.cfg"), RetroArchConfig.Build(new AppsPaths()));
        Assert.Equal(Fixture("retroarch-before-0.6.34-audio.cfg"), RetroArchConfig.Build(new AppsPaths(), "plughw:CARD=Intel,DEV=0", new GamesPaths(), "/x/autoconfig", true));
        Assert.Equal(RetroArchConfig.Build(new AppsPaths()), RetroArchConfig.Build(new AppsPaths(), arcade: false));
        var text = RetroArchConfig.Build(new AppsPaths());
        Assert.Contains("auto_remaps_enable = \"false\"\n", text);
        foreach (var key in new[] { "input_remapping_directory", "global_core_options", "core_options_path", "system_directory", "remap_save_on_exit" })
        {
            Assert.DoesNotContain(key, text);
        }
    }

    [Fact]
    public async Task A_NES_or_SNES_launch_writes_the_same_file_and_none_of_the_arcade_files()
    {
        Assert.Equal(LaunchOutcome.Started, await Player.LaunchAsync(Rom));
        Assert.Equal(RetroArchConfig.Build(Apps, null, Games, loading: true), File.ReadAllText(Games.ConfigFile));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "arcade-remaps")));
        Assert.False(File.Exists(Path.Combine(Games.RunDir, "arcade-core-options.opt")));
        Assert.False(Directory.Exists(Path.Combine(Apps.SavesDir, "mame2010")));
        Assert.False(Directory.Exists(Path.Combine(Apps.SavesDir, "system")));
    }

    [Fact]
    public async Task After_an_arcade_game_a_NES_game_clears_what_arcade_left_in_the_run_folder()
    {
        Assert.Equal(LaunchOutcome.Started, await Player.LaunchAsync(Altered));
        Assert.True(File.Exists(Remap));
        await Player.EndAsync();
        await Until(() => !Player.IsPlaying);
        Assert.Equal(LaunchOutcome.Started, await Player.LaunchAsync(Rom));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "arcade-remaps")));
        Assert.False(File.Exists(Path.Combine(Games.RunDir, "arcade-core-options.opt")));
        Assert.Contains("auto_remaps_enable = \"false\"\n", File.ReadAllText(Games.ConfigFile));
        Assert.DoesNotContain("system_directory", File.ReadAllText(Games.ConfigFile));
    }

    [Fact]
    public void The_old_0_6_31_remaps_folder_is_still_deleted_for_every_launch()
    {
        foreach (var game in new[] { Altered, Snes })
        {
            var old = Path.Combine(Games.RunDir, "remaps", "Snes9x");
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "Snes9x.rmp"), "input_player1_btn_b = \"1\"\n");
            RetroArchConfig.Write(Games, Apps, null, game, null);
            Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "remaps")));
        }
    }

    // ---- the arcade settings ----

    [Fact]
    public void The_arcade_config_adds_the_remap_folder_core_options_and_system_folder_and_turns_remaps_on()
    {
        var plain = RetroArchConfig.Build(Apps, null, Games);
        var arcade = RetroArchConfig.Build(Apps, null, Games, null, false, arcade: true);
        Assert.Contains($"input_remapping_directory = \"{Path.Combine(Games.RunDir, "arcade-remaps")}\"\n", arcade);
        Assert.Contains("auto_remaps_enable = \"true\"\n", arcade);
        Assert.DoesNotContain("auto_remaps_enable = \"false\"", arcade);
        Assert.Contains("global_core_options = \"true\"\n", arcade);
        Assert.Contains($"core_options_path = \"{Path.Combine(Games.RunDir, "arcade-core-options.opt")}\"\n", arcade);
        Assert.Contains($"system_directory = \"{Path.Combine(Apps.SavesDir, "system")}\"\n", arcade);
        Assert.Contains("remap_save_on_exit = \"false\"\n", arcade);
        // Everything else (menus off, hotkeys gated, player 1's keys) is the same lines in the same order.
        var common = plain.Split('\n').Where(l => !l.StartsWith("auto_remaps_enable")).ToArray();
        Assert.Equal(common, arcade.Split('\n').Where(l => common.Contains(l)).ToArray());
        Assert.Contains("input_player1_select = \"tab\"\n", arcade);
        Assert.Contains("input_player1_start = \"space\"\n", arcade);
        Assert.Contains("input_menu_toggle = \"nul\"\n", arcade);
        Assert.Contains("input_enable_hotkey = \"f15\"\n", arcade);
    }

    [Fact]
    public async Task An_arcade_launch_writes_the_config_remap_core_options_and_default_cfg_fresh_and_starts_the_zip_with_the_mame_core()
    {
        var game = Altered;
        Assert.Equal(LaunchOutcome.Started, await Player.LaunchAsync(game));
        Assert.Equal(RetroArchConfig.Build(Apps, null, Games, null, false, arcade: true, loading: true), File.ReadAllText(Games.ConfigFile));
        var (_, args, _) = Assert.Single(Runner.Started);
        Assert.Equal(RetroArchLaunch.FlatpakArgs(Games, Apps, game, false).ToArray(), args.Skip(3).ToArray());
        var tail = args.TakeLast(3).ToArray();
        Assert.Equal(["-L", Path.Combine(Apps.CoresDir, "mame2010_libretro.so"), game.Path], tail);
        Assert.Contains($"--filesystem={Apps.SavesDir}", args);
        Assert.Contains($"--filesystem={Games.RunDir}:ro", args);
        Assert.Contains($"--filesystem={game.Folder}:ro", args);

        Assert.Equal(
            "mame_current_skip_gameinfo = \"enabled\"\nmame_current_skip_nagscreen = \"enabled\"\nmame_current_skip_warnings = \"enabled\"\n",
            File.ReadAllText(Path.Combine(Games.RunDir, "arcade-core-options.opt")));
        Assert.True(Directory.Exists(Path.Combine(Apps.SavesDir, "system")));
        Assert.True(File.Exists(Path.Combine(Apps.SavesDir, "mame2010", "cfg", "default.cfg")));
    }

    [Fact]
    public void The_remap_file_gives_players_1_to_4_the_arcade_layout()
    {
        // The file's KEY is the RetroPad button RetroArch gets from the pad (bottom = b, right = a, left = y, top = x);
        // the VALUE is the button the core reads (MAME 2010: a = Button 1, b = Button 2, x = Button 3, y = Button 4).
        var ids = new Dictionary<string, int>
        {
            ["b"] = 0, ["y"] = 1, ["select"] = 2, ["start"] = 3, ["up"] = 4, ["down"] = 5, ["left"] = 6, ["right"] = 7,
            ["a"] = 8, ["x"] = 9, ["l"] = 10, ["r"] = 11, ["l2"] = 12, ["r2"] = 13, ["l3"] = 14, ["r3"] = 15,
        };
        var changed = new Dictionary<string, int> { ["b"] = 8, ["a"] = 0, ["y"] = 9, ["x"] = 1 };
        var expected = new StringBuilder();
        for (var p = 1; p <= 4; p++)
        {
            expected.Append($"input_libretro_device_p{p} = \"1\"\n").Append($"input_remap_port_p{p} = \"{p - 1}\"\n");
        }

        for (var p = 1; p <= 4; p++)
        {
            foreach (var (name, id) in ids)
            {
                expected.Append($"input_player{p}_btn_{name} = \"{changed.GetValueOrDefault(name, id)}\"\n");
            }
        }

        Assert.Equal(expected.ToString(), ArcadeLaunch.RemapText());
        var text = ArcadeLaunch.RemapText();
        Assert.StartsWith("input_libretro_device_p1 = \"1\"\ninput_remap_port_p1 = \"0\"\ninput_libretro_device_p2 = \"1\"\n", text);
        Assert.Contains("input_player1_btn_b = \"8\"\n", text);
        Assert.Contains("input_player1_btn_a = \"0\"\n", text);
        Assert.Contains("input_player4_btn_x = \"1\"\n", text);
        // Select (coin) and Start stay where they are, and the bumpers are Buttons 5 and 6 (L and R).
        Assert.Contains("input_player3_btn_select = \"2\"\n", text);
        Assert.Contains("input_player2_btn_start = \"3\"\n", text);
        Assert.Contains("input_player1_btn_l = \"10\"\n", text);
        Assert.Contains("input_player1_btn_r = \"11\"\n", text);
        Assert.Equal(8 + 64, text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void The_remap_and_the_core_options_are_written_fresh_each_time_in_the_run_folder()
    {
        RetroArchConfig.Write(Games, Apps, null, Altered, null);
        Assert.Equal(ArcadeLaunch.RemapText(), File.ReadAllText(Remap));
        File.WriteAllText(Remap, "someone changed me");
        File.WriteAllText(Path.Combine(Games.RunDir, "arcade-remaps", "stray.txt"), "x");
        RetroArchConfig.Write(Games, Apps, null, Altered, null);
        Assert.Equal(ArcadeLaunch.RemapText(), File.ReadAllText(Remap));
        Assert.False(File.Exists(Path.Combine(Games.RunDir, "arcade-remaps", "stray.txt")));
    }

    [Fact]
    public void An_arcade_game_ignores_the_NES_map_and_uses_the_stock_profiles_while_its_own_map_is_standard()
    {
        var store = new ControllerMapStore(Games);
        var map = new ControllerMap(ControllerPads.For("nes")!);
        map.Set("a", "bottom");
        store.Save(TestPads.Xbox, map);
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        File.WriteAllText(Games.ProcInputDevices, TestPads.Proc(TestPads.XboxBlock(5)));
        Directory.CreateDirectory(Path.Combine(Games.RunDir, "autoconfig", "nes"));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Altered, store));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));
        RetroArchConfig.Write(Games, Apps, null, Altered, store);
        Assert.Contains("joypad_autoconfig_dir = \"/app/share/libretro/autoconfig\"\n", File.ReadAllText(Games.ConfigFile));
        Assert.Same(ControllerPads.Arcade, ControllerPads.For("arcade"));
    }

    // ---- MAME's own keys ----

    [Fact]
    public void The_default_cfg_turns_off_every_interface_service_and_tilt_key_and_nothing_of_the_games_own()
    {
        var text = ArcadeLaunch.DefaultCfgText();
        var doc = XDocument.Parse(text);
        var root = doc.Root!;
        Assert.Equal("mameconfig", root.Name.LocalName);
        Assert.Equal("10", (string?)root.Attribute("version"));
        var system = Assert.Single(root.Elements("system"));
        Assert.Equal("default", (string?)system.Attribute("name"));
        var ports = system.Element("input")!.Elements("port").ToList();
        var types = ports.Select(p => (string?)p.Attribute("type")!).ToArray();
        string[] required =
        [
            "UI_CONFIGURE", "UI_CANCEL", "UI_PAUSE", "UI_ON_SCREEN_DISPLAY", "UI_DEBUG_BREAK", "UI_RESET_MACHINE", "UI_SOFT_RESET", "UI_SHOW_GFX",
            "UI_FRAMESKIP_DEC", "UI_FRAMESKIP_INC", "UI_THROTTLE", "UI_FAST_FORWARD", "UI_SHOW_FPS", "UI_SNAPSHOT", "UI_TOGGLE_CHEAT",
            "UI_SHOW_PROFILER", "UI_TOGGLE_UI", "UI_TOGGLE_DEBUG", "UI_SAVE_STATE", "UI_LOAD_STATE", "UI_RECORD_MOVIE", "UI_TOGGLE_CROSSHAIR",
            "UI_PASTE", "UI_HOME", "UI_END", "SERVICE", "SERVICE1", "SERVICE2", "SERVICE3", "SERVICE4", "TILT", "TILT1", "TILT2", "TILT3", "TILT4",
        ];
        Assert.Equal(required.Order().ToArray(), types.Order().ToArray());
        Assert.Equal(types.Length, types.Distinct().Count());
        foreach (var port in ports)
        {
            var seq = Assert.Single(port.Elements("newseq"));
            Assert.Equal("standard", (string?)seq.Attribute("type"));
            Assert.Equal("NONE", seq.Value.Trim());
        }

        // The game's own ports are not in it: coins, starts, sticks and buttons keep MAME's defaults.
        foreach (var own in new[] { "COIN1", "START1", "P1_BUTTON1", "P1_JOYSTICK_UP", "UI_UP", "UI_SELECT" })
        {
            Assert.DoesNotContain($"\"{own}\"", text);
        }

        Assert.True(text.Length < 8000);
    }

    [Fact]
    public void The_default_cfg_is_written_in_the_saves_folder_the_player_owns_and_rewritten_every_launch()
    {
        var cfg = Path.Combine(Apps.SavesDir, "mame2010", "cfg", "default.cfg");
        RetroArchConfig.Write(Games, Apps, null, Altered, null);
        Assert.Equal(ArcadeLaunch.DefaultCfgText(), File.ReadAllText(cfg));
        File.WriteAllText(cfg, "<mameconfig version=\"10\"><system name=\"default\"/></mameconfig>");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(cfg)!, "altbeast.cfg"), "the game's own settings");
        RetroArchConfig.Write(Games, Apps, null, Altered, null);
        Assert.Equal(ArcadeLaunch.DefaultCfgText(), File.ReadAllText(cfg));
        // MAME's own saved settings and scores stay.
        Assert.Equal("the game's own settings", File.ReadAllText(Path.Combine(Path.GetDirectoryName(cfg)!, "altbeast.cfg")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.None, File.GetUnixFileMode(cfg) & UnixFileMode.OtherWrite);
        }
    }

    [Fact]
    public void A_link_where_default_cfg_belongs_is_replaced_never_followed()
    {
        var victim = Path.Combine(Tmp.FullName, "victim.txt");
        File.WriteAllText(victim, "keep me");
        var cfgDir = Path.Combine(Apps.SavesDir, "mame2010", "cfg");
        Directory.CreateDirectory(cfgDir);
        File.CreateSymbolicLink(Path.Combine(cfgDir, "default.cfg"), victim);
        RetroArchConfig.Write(Games, Apps, null, Altered, null);
        Assert.Equal("keep me", File.ReadAllText(victim));
        Assert.Null(new FileInfo(Path.Combine(cfgDir, "default.cfg")).LinkTarget);
        Assert.Equal(ArcadeLaunch.DefaultCfgText(), File.ReadAllText(Path.Combine(cfgDir, "default.cfg")));
    }

    [Fact]
    public void A_link_where_a_mame_or_system_folder_belongs_is_replaced_never_followed()
    {
        var elsewhere = Path.Combine(Tmp.FullName, "elsewhere");
        Directory.CreateDirectory(Path.Combine(elsewhere, "cfg"));
        File.WriteAllText(Path.Combine(elsewhere, "cfg", "default.cfg"), "not ours");
        Directory.CreateDirectory(Apps.SavesDir);
        Directory.CreateSymbolicLink(Path.Combine(Apps.SavesDir, "mame2010"), elsewhere);
        Directory.CreateSymbolicLink(Path.Combine(Apps.SavesDir, "system"), elsewhere);
        RetroArchConfig.Write(Games, Apps, null, Altered, null);
        Assert.Equal("not ours", File.ReadAllText(Path.Combine(elsewhere, "cfg", "default.cfg")));
        Assert.Empty(Directory.GetFileSystemEntries(elsewhere).Where(e => !e.EndsWith("cfg")));
        Assert.Null(new DirectoryInfo(Path.Combine(Apps.SavesDir, "mame2010")).LinkTarget);
        Assert.Null(new DirectoryInfo(Path.Combine(Apps.SavesDir, "system")).LinkTarget);
        Assert.True(File.Exists(Path.Combine(Apps.SavesDir, "mame2010", "cfg", "default.cfg")));
    }

    [Fact]
    public async Task An_arcade_game_does_not_start_when_its_settings_cannot_be_written()
    {
        Directory.CreateDirectory(Apps.GamesDir);
        File.WriteAllText(Apps.SavesDir, "a file where the saves folder should be");
        Assert.Equal(LaunchOutcome.Unavailable, await Player.LaunchAsync(Altered));
        Assert.Empty(Runner.Started);
        Assert.False(Player.IsPlaying);
    }
}

public class ArcadeCatalogTests
{
    private static CatalogApp Games(string? arcade = null) => TestCatalog.BuildWithArcade(arcade).Find("games")!;

    [Fact]
    public void A_valid_arcade_object_gives_the_arcade_system_and_leaves_systems_alone()
    {
        var games = Games();
        var arcade = games.ArcadeSystem!;
        Assert.Equal(("arcade", "Arcade", "mame2010_libretro.so"), (arcade.Id, arcade.Name, arcade.Core));
        Assert.Empty(arcade.Extensions);
        Assert.Equal(["nes", "snes"], games.GameSystems.Select(s => s.Id));
        Assert.Equal([".nes"], games.GameSystems[0].Extensions);
        Assert.Equal([".sfc", ".smc"], games.GameSystems[1].Extensions);
        Assert.Equal(3, games.Cores!.Files!.Count);
        Assert.Contains(games.Cores.Files, f => f.Name == "mame2010_libretro.so");
    }

    [Fact]
    public void A_list_without_an_arcade_object_has_no_arcade()
    {
        Assert.Null(TestCatalog.Build().Find("games")!.ArcadeSystem);
        Assert.Null(TestCatalog.Build().Find("games")!.Arcade);
    }

    [Theory]
    [InlineData("\"arcade\": { \"id\": \"arcade\", \"name\": \"Arcade\", \"core\": \"other_libretro.so\" },")]
    [InlineData("\"arcade\": { \"id\": \"arcade\", \"name\": \"Arcade\" },")]
    [InlineData("\"arcade\": { \"id\": \"mame\", \"name\": \"Arcade\", \"core\": \"mame2010_libretro.so\" },")]
    [InlineData("\"arcade\": { \"id\": \"arcade\", \"name\": \"\", \"core\": \"mame2010_libretro.so\" },")]
    [InlineData("\"arcade\": { \"id\": \"arcade\", \"name\": \"A very very very long name for a chip\", \"core\": \"mame2010_libretro.so\" },")]
    [InlineData("\"arcade\": \"yes\",")]
    [InlineData("\"arcade\": [],")]
    public void An_invalid_arcade_object_is_ignored_and_the_rest_of_the_app_stays(string arcade)
    {
        var catalog = TestCatalog.BuildWithArcade(arcade);
        var games = Assert.Single(catalog.Apps);
        Assert.Equal("games", games.Id);
        Assert.Null(games.Arcade);
        Assert.Null(games.ArcadeSystem);
        Assert.Equal(["nes", "snes"], games.GameSystems.Select(s => s.Id));
    }

    [Fact]
    public void Unknown_fields_inside_the_arcade_object_and_beside_it_are_ignored()
    {
        var catalog = TestCatalog.BuildWithArcade("\"arcade\": { \"id\": \"arcade\", \"name\": \"Arcade\", \"core\": \"mame2010_libretro.so\", \"later\": [1] },");
        Assert.NotNull(Assert.Single(catalog.Apps).ArcadeSystem);
    }

    [Fact]
    public void The_arcade_core_must_be_one_of_the_cores_files()
    {
        // Same object, but the file list has no mame core.
        var catalog = Catalog.Parse(TestCatalog.Json(extra: "\"arcade\": { \"id\": \"arcade\", \"name\": \"Arcade\", \"core\": \"mame2010_libretro.so\" },"));
        var games = Assert.Single(catalog.Apps);
        Assert.Null(games.ArcadeSystem);
    }

    [Fact]
    public void A_system_app_never_has_arcade()
    {
        var json = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json"))
            .Replace("\"note\": \"Off until you sign in", "\"arcade\": { \"id\": \"arcade\", \"name\": \"Arcade\", \"core\": \"mame2010_libretro.so\" }, \"note\": \"Off until you sign in");
        var tailscale = Catalog.Parse(json).Find("tailscale")!;
        Assert.Null(tailscale.Arcade);
    }

    [Fact]
    public void The_shipped_lists_name_arcade_and_the_mame_core_the_same_way_and_systems_stay_as_they_were()
    {
        foreach (var path in new[] { "store/catalog.json", "image/mkosi.extra/usr/lib/couchbox/store/catalog.json" })
        {
            var catalog = Catalog.Parse(File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), path)));
            Assert.Equal(12, catalog.Serial);
            var games = catalog.Find("games")!;
            Assert.Equal("Play your NES, SNES, Nintendo 64 and arcade games", games.Short);
            Assert.Equal(["nes", "snes", "n64"], games.GameSystems.Select(s => s.Id));
            Assert.Equal(["fceumm_libretro.so", "snes9x_libretro.so", "parallel_n64_libretro.so"], games.GameSystems.Select(s => s.Core));
            Assert.Equal("mame2010_libretro.so", games.ArcadeSystem!.Core);
            var mame = Assert.Single(games.Cores!.Files!, f => f.Name == "mame2010_libretro.so");
            Assert.Equal("36f248ec49b8c58559bb7a5cf11cfcb89320b0f08c657cf9f733a0636727269f", mame.Sha256);
            // The download is the one it has always been.
            Assert.Equal("https://buildbot.libretro.com/stable/1.22.2/linux/x86_64/RetroArch_cores.7z", games.Cores.Url);
            Assert.Equal(274237400, games.Cores.Size);
            Assert.Equal("4b7ed8dc97d4bf035fce182c64b5658c7662e2e9e5d42129538afbd4b6096307", games.Cores.Sha256);
            Assert.Equal(["x86_64"], games.Architectures);
        }

        Assert.Equal(
            File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json")),
            File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/store/catalog.json")));
    }

    [Fact]
    public void The_pi_images_still_cannot_install_games_and_never_see_an_arcade_difference()
    {
        var games = Games();
        Assert.True(games.SupportsArch("x86_64"));
        Assert.False(games.SupportsArch("aarch64"));
    }
}
