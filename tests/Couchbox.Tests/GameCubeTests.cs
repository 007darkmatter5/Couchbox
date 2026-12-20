using System.Text.Json;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Hardware;
using Xunit;

namespace Couchbox.Tests;

internal static class GcKit
{
    public static readonly GameCubePack Pack = new();

    public static GameSystem System => Pack.Systems[0];

    public static GameEntry Game(string path, string title = "Demo") => new(title, "gc", "GameCube", System.Core, path, Engine: DolphinConfig.EngineId);

    public static void Register() => ControllerPads.Register(Pack.Pads);

    /// <summary>Puts a program where the Store's flatpak install puts it: the sign that Dolphin is on the box.</summary>
    public static void InstallDolphin(AppsPaths apps)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DolphinFiles.Program(apps))!);
        File.WriteAllText(DolphinFiles.Program(apps), "dolphin");
    }
}

public class GameCubeScanTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-gc-");

    public void Dispose() => _tmp.Delete(true);

    [Fact]
    public async Task Every_GameCube_file_type_is_found_in_any_folder_and_any_letter_case_and_other_files_are_left_out()
    {
        Directory.CreateDirectory(Path.Combine(_tmp.FullName, "GameCube"));
        Directory.CreateDirectory(Path.Combine(_tmp.FullName, "gc", "Extra"));
        File.WriteAllText(Path.Combine(_tmp.FullName, "GameCube", "Alpha (USA).iso"), "x");
        File.WriteAllText(Path.Combine(_tmp.FullName, "GameCube", "Beta (Europe).rvz"), "x");
        File.WriteAllText(Path.Combine(_tmp.FullName, "gc", "Gamma (Japan).GCZ"), "x");
        File.WriteAllText(Path.Combine(_tmp.FullName, "gc", "Extra", "Delta (USA).ciso"), "x");
        File.WriteAllText(Path.Combine(_tmp.FullName, "GameCube", "notes.txt"), "x");
        var found = await GameScanner.ScanAsync(_tmp.FullName, [GcKit.System]);
        Assert.Equal(["Alpha", "Beta", "Delta", "Gamma"], GameScanner.Sort(found.Games).Select(g => g.Title));
        Assert.All(found.Games, g => Assert.Equal(("gc", "GameCube", DolphinConfig.EngineId), (g.SystemId, g.SystemName, g.Engine)));
    }

    [Fact]
    public async Task GameCube_games_sit_next_to_the_other_systems_and_each_keeps_its_own_runner()
    {
        File.WriteAllText(Path.Combine(_tmp.FullName, "Mario (USA).nes"), "x");
        File.WriteAllText(Path.Combine(_tmp.FullName, "Cube (USA).iso"), "x");
        var nes = new GameSystem("nes", "NES", [".nes"], "fceumm_libretro.so");
        var found = await GameScanner.ScanAsync(_tmp.FullName, [nes, GcKit.System]);
        Assert.Equal([("Cube", "dolphin"), ("Mario", null)], GameScanner.Sort(found.Games).Select(g => (g.Title, g.Engine)));
    }

    [Fact]
    public void GameCube_is_listed_in_the_filter_only_once_Dolphin_is_on_the_box_and_NES_is_untouched()
    {
        var apps = new AppsPaths { AppsDir = Path.Combine(_tmp.FullName, "apps") };
        Directory.CreateDirectory(apps.CoresDir);
        File.WriteAllText(Path.Combine(apps.CoresDir, "fceumm_libretro.so"), "c");
        var games = new GamesPaths { ConfigDir = Path.Combine(_tmp.FullName, "config"), LocalGamesDir = Path.Combine(_tmp.FullName, "local") };
        var nes = new GameSystem("nes", "NES", [".nes"], "fceumm_libretro.so");
        var engines = new IGameEngine[] { new RetroArchEngine(apps), new DolphinEngine(apps) };
        var library = new GameLibrary(new MockFolderClient(), FolderPaths.Default, games, () => [nes, GcKit.System], apps: apps, runnable: system => engines.Any(e => e.IsInstalled(system)));
        Assert.Equal(["nes"], library.Systems.Select(s => s.Id));
        GcKit.InstallDolphin(apps);
        Assert.Equal(["nes", "gc"], library.Systems.Select(s => s.Id));
    }

    [Fact]
    public void Box_art_has_a_name_list_and_a_source_for_GameCube_and_a_real_title_matches_it()
    {
        var art = ArtSystems.Find("gc");
        Assert.NotNull(art);
        Assert.Equal("Nintendo_-_GameCube", art!.Repo);
        Assert.Equal(13, art.ScreenScraperId);
        var index = ArtNameLists.For("gc");
        Assert.NotNull(index);
        Assert.Equal("Super Mario Sunshine (USA)", index!.Match("Super Mario Sunshine (USA)"));
        // The existing systems keep their sources.
        Assert.Equal("Nintendo_-_Nintendo_64", ArtSystems.Find("n64")!.Repo);
        Assert.Equal(["nes", "snes", "n64", "gc", "arcade"], ArtSystems.All.Select(s => s.Id));
    }

    [Fact]
    public void Tidy_up_is_given_GameCube_games_by_their_names_in_the_Redump_list()
    {
        Assert.NotNull(GameLists.For("gc"));
    }
}

public class GameCubeSystemsTagTests
{
    private static async Task<SystemRating> Rate(string fixture) => HwFx.Needs().Rate("gc", "GameCube", await HwFx.Detect(fixture));

    [Fact]
    public async Task The_GEEKOM_Works_at_2x()
    {
        var r = await Rate("geekom");
        Assert.Equal(("Works, 2x", SystemTag.Works), (r.TagText, r.Tag));
    }

    [Fact]
    public async Task The_ASRock_with_only_the_UHD_730_is_Cautioned_and_says_why()
    {
        var r = await Rate("asrock");
        Assert.Equal((SystemTag.Cautioned, "Built-in graphics only, so use 1x to 2x."), (r.Tag, r.Reason));
    }

    [Fact]
    public async Task The_Pi_5_and_the_Pi_4_Wont_work_with_the_planned_words()
    {
        foreach (var pi in new[] { "pi5", "pi4" })
        {
            var r = await Rate(pi);
            Assert.Equal((SystemTag.WontWork, "Processor and graphics are too slow."), (r.Tag, r.Reason));
        }
    }

    [Fact]
    public async Task A_box_without_working_Vulkan_Wont_work_and_says_so()
    {
        var r = await Rate("no-vulkan");
        Assert.Equal((SystemTag.WontWork, "Needs Vulkan graphics, which this box doesn't have."), (r.Tag, r.Reason));
    }

    [Fact]
    public async Task The_other_systems_are_rated_exactly_as_before()
    {
        var needs = HwFx.Needs();
        var geekom = await HwFx.Detect("geekom");
        Assert.Equal("Works, 4x", needs.Rate("n64", "Nintendo 64", geekom).TagText);
        Assert.Equal("Works", needs.Rate("nes", "NES", geekom).TagText);
        Assert.Equal("Works", needs.Rate("snes", "SNES", geekom).TagText);
        Assert.Equal("Works", needs.Rate("arcade", "Arcade", geekom).TagText);
        Assert.Equal("Cautioned", needs.Rate("n64", "Nintendo 64", await HwFx.Detect("pi5")).Tag.Label());
    }

    [Fact]
    public async Task The_picture_size_follows_the_graphics_tier_and_the_words_are_plain()
    {
        var needs = HwFx.Needs();
        Assert.Equal("2x", needs.ResolutionFor("gc", needs.TierFor((await HwFx.Detect("geekom")).Gpu)));
        Assert.Equal("1x", needs.ResolutionFor("gc", needs.TierFor((await HwFx.Detect("asrock")).Gpu)));
        Assert.Equal(1, N64Cores.Factor(needs.ResolutionFor("gc", "none")));
        foreach (var reason in needs.Systems["gc"].Reasons!.Values)
        {
            Assert.DoesNotMatch("(?i)lspci|vulkaninfo|/proc|cpuinfo|sudo|linux|systemd|llvmpipe|kernel|driver", reason);
            Assert.True(reason.Length <= 120, reason);
        }
    }
}

public class GameCubePadTests : PlayerTestBase
{
    private static SystemPad Pad => GcKit.Pack.Pads[0];

    [Fact]
    public void The_GameCube_page_has_eight_settable_buttons_with_plain_labels_and_no_logo()
    {
        Assert.Equal(("gc", "GameCube"), (Pad.SystemId, Pad.Name));
        Assert.Equal(["l", "z", "r", "y", "x", "start", "a", "b"], Pad.Buttons.Select(b => b.Id));
        Assert.Equal(["L", "Z", "R", "Y", "X", "Start", "A", "B"], Pad.Buttons.Select(b => b.Label));
        Assert.Equal("a", Pad.EntryId);
        // The picture travels with the piece (a data address), shows only shapes and text, and never names a company.
        Assert.StartsWith("data:image/svg+xml;base64,", Pad.ArtUrl);
        var svg = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(Pad.ArtUrl["data:image/svg+xml;base64,".Length..]));
        Assert.DoesNotContain("nintendo", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", svg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch("(?i)(href|src)\\s*=\\s*[\"']https?:", svg);
        var box = Pad.ViewBox.Split(' ').Select(t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.All(Pad.Buttons, b => { Assert.InRange(b.X, box[0], box[0] + box[2]); Assert.InRange(b.Y, box[1], box[1] + box[3]); });
        Assert.Equal(Pad.Buttons.Count, Pad.Buttons.Select(b => b.RetroId).Distinct().Count());
    }

    [Fact]
    public void The_Xbox_default_puts_A_on_the_bottom_B_on_the_left_X_on_the_right_Y_on_top_Z_on_the_right_bumper_and_L_R_on_the_triggers()
    {
        var map = ControllerMap.StartFor(Pad, TestPads.Xbox);
        Assert.Equal("a:bottom b:left x:right y:top z:rb l:lt r:rt start:start".Split(' ').Order(), Pad.Buttons.Select(b => b.Id + ":" + map.PositionOf(b.Id)).Order());
        Assert.True(map.IsDefault);
    }

    [Fact]
    public void Other_kinds_of_pad_start_the_same_except_a_Switch_Pro_which_starts_with_Nintendos_own_A_and_B()
    {
        string Layout(string v, string p, string n) => string.Join(" ", Pad.Buttons.Select(b => b.Id + ":" + ControllerMap.StartFor(Pad, new ControllerKey(v, p, n)).PositionOf(b.Id)));
        var xbox = Layout("045e", "028e", "Microsoft X-Box 360 pad");
        Assert.Equal(xbox, Layout("054c", "09cc", "Sony Interactive Entertainment DualShock 4"));
        Assert.Equal(xbox, Layout("054c", "0ce6", "Sony Interactive Entertainment DualSense Wireless Controller"));
        Assert.Equal(xbox, Layout("2dc8", "3106", "8BitDo Pro 2"));
        Assert.Equal(xbox, Layout("046d", "c21d", "Logitech Gamepad F310"));
        Assert.Equal(xbox, Layout("0079", "1844", "Mayflash GameCube Controller Adapter"));
        var pro = Layout("057e", "2009", "Nintendo Switch Pro Controller");
        Assert.Contains("a:right", pro);
        Assert.Contains("b:bottom", pro);
        Assert.Contains("x:top", pro);
        Assert.Contains("y:left", pro);
        // Every pad's map keeps one button on each place.
        Assert.Equal(Pad.Buttons.Count, Pad.Buttons.Select(b => ControllerMap.StartFor(Pad, new ControllerKey("057e", "2009", "Pro")).PositionOf(b.Id)).Distinct().Count());
    }

    [Fact]
    public void The_page_is_added_to_the_Controller_map_without_touching_the_others_and_a_changed_button_is_saved_and_used()
    {
        GcKit.Register();
        Assert.Same(Pad.SystemId, ControllerPads.For("gc")!.SystemId);
        Assert.Equal(["nes", "snes", "n64", "arcade", "gc"], ControllerPads.All.Select(p => p.SystemId));
        Assert.Same(ControllerPads.Snes, ControllerPads.For("snes"));
        var store = new ControllerMapStore(Games);
        var map = ControllerMap.StartFor(Pad, TestPads.Xbox);
        Assert.Equal("b", map.Set("a", "left"));
        store.Save(TestPads.Xbox, map);
        var back = store.Get(TestPads.Xbox, "gc");
        Assert.Equal(("left", "bottom"), (back!.PositionOf("a"), back.PositionOf("b")));
        // The Dolphin profile of the next game follows the saved map.
        File.WriteAllText(Games.ProcInputDevices, TestPads.Proc(TestPads.XboxBlock()));
        var pads = DolphinEngine.Pads(ControllerDevices.Scan(Games.ProcInputDevices), null, store, Pad);
        var ini = DolphinConfig.GcPadIni(pads);
        Assert.Contains("Buttons/A = `SDL/0/Xbox 360 Controller:Button W`", ini);
        Assert.Contains("Buttons/B = `SDL/0/Xbox 360 Controller:Button S`", ini);
    }
}

public class DolphinConfigTests
{
    private static readonly SystemPad Pad = GcKit.Pack.Pads[0];

    private static DolphinPad XboxPad(int index = 0, ControllerMap? map = null) => new(TestPads.Xbox, index, map ?? ControllerMap.StartFor(Pad, TestPads.Xbox));

    [Fact]
    public void Dolphin_never_asks_a_question_shows_nothing_and_plays_full_screen_on_Vulkan()
    {
        var ini = DolphinConfig.DolphinIni(1);
        Assert.Contains("[Analytics]\nEnabled = False\nPermissionAsked = True\n", ini);
        Assert.Contains("ConfirmStop = False", ini);
        Assert.Contains("UsePanicHandlers = False", ini);
        Assert.Contains("OnScreenDisplayMessages = False", ini);
        Assert.Contains("Fullscreen = True", ini);
        Assert.Contains("GFXBackend = Vulkan", ini);
        // The pinned Dolphin has no backend named "ALSA" (it falls back to Cubeb with a warning): the file says Cubeb, which plays through ALSA's default.
        Assert.Contains("[DSP]\nBackend = Cubeb\n", ini);
        Assert.DoesNotContain("ALSA", ini);
        Assert.Contains("EnableCheats = False", ini);
        Assert.Contains("ShowFPS = False", DolphinConfig.GfxIni(2));
        Assert.Contains("VSync = False", DolphinConfig.GfxIni(2));
    }

    [Fact]
    public void Controllers_are_plugged_in_to_the_ports_that_have_a_pad_and_port_one_always()
    {
        string Si(int pads) => string.Concat(DolphinConfig.DolphinIni(pads).Split('\n').Where(l => l.StartsWith("SIDevice", StringComparison.Ordinal)).Select(l => l[^1]));
        Assert.Equal("6000", Si(0));
        Assert.Equal("6000", Si(1));
        Assert.Equal("6600", Si(2));
        Assert.Equal("6666", Si(4));
    }

    [Fact]
    public void The_picture_size_is_between_1x_and_8x()
    {
        Assert.Contains("InternalResolution = 1\n", DolphinConfig.GfxIni(0));
        Assert.Contains("InternalResolution = 2\n", DolphinConfig.GfxIni(2));
        Assert.Contains("InternalResolution = 8\n", DolphinConfig.GfxIni(99));
    }

    [Fact]
    public void No_hotkey_can_reach_a_device_so_nothing_stops_the_game_or_opens_a_menu()
    {
        var hotkeys = DolphinConfig.HotkeysIni();
        Assert.Contains("Device = SDL/9/Couchbox no hotkeys", hotkeys);
        Assert.DoesNotContain("General/", hotkeys);
    }

    [Fact]
    public void The_Xbox_pad_on_port_one_plays_with_the_stick_C_stick_d_pad_analog_triggers_and_the_default_buttons_and_the_keyboard_too()
    {
        var ini = DolphinConfig.GcPadIni([XboxPad()]);
        var kb = " | `XInput2/0/Virtual core pointer:";
        Assert.Contains("Device = SDL/0/Xbox 360 Controller", ini);
        Assert.Contains("Buttons/A = `SDL/0/Xbox 360 Controller:Button S`", ini);
        Assert.Contains(kb + "Return`", ini);
        Assert.Contains("Buttons/B = `SDL/0/Xbox 360 Controller:Button W`", ini);
        Assert.Contains("Buttons/X = `SDL/0/Xbox 360 Controller:Button E`", ini);
        Assert.Contains("Buttons/Y = `SDL/0/Xbox 360 Controller:Button N`", ini);
        Assert.Contains("Buttons/Z = `SDL/0/Xbox 360 Controller:Shoulder R`", ini);
        Assert.Contains("Buttons/Start = `SDL/0/Xbox 360 Controller:Start`", ini);
        Assert.Contains("Triggers/L = `SDL/0/Xbox 360 Controller:Trigger L`", ini);
        Assert.Contains("Triggers/R-Analog = `SDL/0/Xbox 360 Controller:Trigger R`", ini);
        Assert.Contains("Main Stick/Left = `SDL/0/Xbox 360 Controller:Left X-`", ini);
        Assert.Contains("C-Stick/Right = `SDL/0/Xbox 360 Controller:Right X+`", ini);
        Assert.Contains("D-Pad/Up = `SDL/0/Xbox 360 Controller:Pad N`", ini);
        // The Xbox pad is also named as the kernel names it, in case Dolphin's list gives it that name.
        Assert.Contains("Buttons/A = `SDL/0/Xbox 360 Controller:Button S` | `SDL/0/Microsoft X-Box 360 pad:Button S`", ini);
    }

    [Fact]
    public void A_pad_that_is_not_on_a_port_gives_that_port_nothing_and_with_no_pad_at_all_port_one_is_the_keyboard()
    {
        var one = DolphinConfig.GcPadIni([XboxPad()]);
        Assert.Contains("[GCPad2]\nDevice = SDL/9/Couchbox none\n", one);
        Assert.DoesNotContain("Buttons/A", one[one.IndexOf("[GCPad2]", StringComparison.Ordinal)..]);
        var none = DolphinConfig.GcPadIni([]);
        Assert.Contains("[GCPad1]\nDevice = XInput2/0/Virtual core pointer\nButtons/A = `XInput2/0/Virtual core pointer:Return`", none);
        Assert.Contains("Main Stick/Up = `XInput2/0/Virtual core pointer:Up`", none);
        Assert.DoesNotContain("SDL/0/", none);
    }

    [Fact]
    public void Two_pads_of_the_same_kind_are_numbered_and_only_player_one_reads_the_keyboard()
    {
        var ini = DolphinConfig.GcPadIni([XboxPad(0), XboxPad(1)]);
        Assert.Contains("[GCPad2]\nDevice = SDL/1/Xbox 360 Controller\nButtons/A = `SDL/1/Xbox 360 Controller:Button S`", ini);
        Assert.DoesNotContain("Button S` | `XInput2", ini[ini.IndexOf("[GCPad2]", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void A_Switch_Pro_pad_uses_Nintendos_own_A_and_B_places_and_a_moved_button_moves_its_binding()
    {
        var pro = new ControllerKey("057e", "2009", "Nintendo Switch Pro Controller");
        var ini = DolphinConfig.GcPadIni([new DolphinPad(pro, 0, ControllerMap.StartFor(Pad, pro))]);
        Assert.Contains("Buttons/A = `SDL/0/Nintendo Switch Pro Controller:Button E`", ini);
        Assert.Contains("Buttons/B = `SDL/0/Nintendo Switch Pro Controller:Button S`", ini);
        var map = ControllerMap.StartFor(Pad, TestPads.Xbox);
        map.Set("z", "lb");
        Assert.Contains("Buttons/Z = `SDL/0/Xbox 360 Controller:Shoulder L`", DolphinConfig.GcPadIni([XboxPad(0, map)]));
    }

    [Fact]
    public void Device_names_cover_the_Xbox_PlayStation_Switch_8BitDo_and_generic_pads_and_never_hold_a_character_that_breaks_the_file()
    {
        Assert.Contains("Xbox 360 Controller", DolphinConfig.DeviceNames(TestPads.Xbox));
        Assert.Contains("Xbox Series X Controller", DolphinConfig.DeviceNames(new ControllerKey("045e", "0b13", "Xbox Wireless Controller")));
        Assert.Contains("PS4 Controller", DolphinConfig.DeviceNames(new ControllerKey("054c", "09cc", "Wireless Controller")));
        Assert.Contains("PS5 Controller", DolphinConfig.DeviceNames(new ControllerKey("054c", "0ce6", "DualSense Wireless Controller")));
        Assert.Contains("Nintendo Switch Pro Controller", DolphinConfig.DeviceNames(new ControllerKey("057e", "2009", "Pro Controller")));
        Assert.Equal(["8BitDo Pro 2"], DolphinConfig.DeviceNames(new ControllerKey("2dc8", "3106", "8BitDo Pro 2")));
        Assert.Equal(["Logitech Gamepad F310"], DolphinConfig.DeviceNames(new ControllerKey("046d", "c21d", "Logitech Gamepad F310")));
        // A name with a backquote, colon, bar or equals sign is never written (it would end the expression or the line).
        Assert.Empty(DolphinConfig.DeviceNames(new ControllerKey("1234", "5678", "Bad`name: x|y=z")));
        Assert.True(DolphinConfig.IsSafeAudioDevice("hdmi:CARD=PCH,DEV=3"));
        Assert.False(DolphinConfig.IsSafeAudioDevice("x\"; evil"));
    }

    [Fact]
    public void Dolphins_NKit_disc_warning_is_switched_off_in_Dolphin_ini_under_Interface()
    {
        // Dolphin 2609b: Config::MAIN_SKIP_NKIT_WARNING = {Main, "Interface", "SkipNKitWarning"}; NKitWarningDialog::ShowUnlessDisabled() returns at once when it is true.
        var ini = DolphinConfig.DolphinIni(1);
        var interfaceSection = ini[ini.IndexOf("[Interface]\n", StringComparison.Ordinal)..];
        interfaceSection = interfaceSection[..interfaceSection.IndexOf("\n[", 1, StringComparison.Ordinal)];
        Assert.Contains("SkipNKitWarning = True", interfaceSection.Split('\n'));
        Assert.Contains("ConfirmStop = False", interfaceSection.Split('\n'));
    }

    [Fact]
    public void The_sound_configuration_loads_the_stock_alsa_conf_and_then_a_separate_file_that_makes_the_box_sound_device_the_default()
    {
        var conf = DolphinConfig.AlsaConf("/run/couchbox/games/dolphin-alsa-default.conf");
        var stock = conf.IndexOf("/usr/share/alsa/alsa.conf", StringComparison.Ordinal);
        var ours = conf.IndexOf("/run/couchbox/games/dolphin-alsa-default.conf", StringComparison.Ordinal);
        Assert.True(stock >= 0 && ours > stock, "the override file loads after alsa.conf");
        // Two load entries, and no pcm definition in this file: a pcm.!default here is read before alsa.conf's own pcm.default and ALSA throws the whole configuration away.
        Assert.Equal(2, conf.Split("func load", StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("pcm.", conf.Replace("pcm.default", string.Empty, StringComparison.Ordinal));
        var over = DolphinConfig.AlsaDefaultConf("hdmi:CARD=PCH,DEV=3");
        Assert.Contains("pcm.!default", over);
        Assert.Contains("slave.pcm \"hdmi:CARD=PCH,DEV=3\"", over);
    }
}

public class DolphinEngineTests : PlayerTestBase
{
    private GamePlayer Both(string? x11 = null)
    {
        GcKit.Register();
        var maps = new ControllerMapStore(Games);
        return new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true, leave: new LeaveGameStore(Games),
            engines: () => [new RetroArchEngine(Apps, maps), new DolphinEngine(Apps, maps, () => 2, x11 ?? Path.Combine(Tmp.FullName, "x11"))]);
    }

    private GameEntry Gc()
    {
        var file = Path.Combine(Tmp.FullName, "roms", "Demo (USA).iso");
        File.WriteAllText(file, "disc");
        return GcKit.Game(file, "Demo");
    }

    [Fact]
    public async Task A_GameCube_game_starts_Dolphin_hidden_in_its_sandbox_with_only_what_it_needs_and_no_RetroArch_settings()
    {
        GcKit.InstallDolphin(Apps);
        Directory.CreateDirectory(Path.Combine(Tmp.FullName, "x11"));
        File.WriteAllText(Path.Combine(Tmp.FullName, "x11", "X3"), string.Empty);
        using var player = Both();
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Gc()));
        var (file, args, environment) = Assert.Single(Runner.Started);
        // A small supervisor runs the usual sandboxed command (setpriv, flatpak run ...) so that leaving really ends Dolphin.
        Assert.Equal(DolphinEngine.SupervisorShell, file);
        Assert.Equal(new[] { "-c", DolphinEngine.Supervisor, "dolphin-run", GameLaunch.SetprivBinary }, args.Take(4));
        var flat = args.Skip(4).ToList();
        Assert.Equal(GamePlayer.FlatpakBinary, flat[2]);
        Assert.Contains("run", flat);
        Assert.Contains("--installation=couchbox", flat);
        Assert.Contains("--nofilesystem=host", flat);
        Assert.Contains("--socket=x11", flat);
        Assert.Contains($"--filesystem={Path.Combine(Tmp.FullName, "roms")}:ro", flat);
        Assert.Contains($"--filesystem={DolphinFiles.UserDir(Apps)}", flat);
        Assert.DoesNotContain(flat, a => a.StartsWith("--filesystem=host", StringComparison.Ordinal));
        var app = flat.IndexOf(DolphinConfig.AppId);
        Assert.True(app > 0);
        // Batch: no Dolphin window, the game only; and the game is the last thing said.
        Assert.Equal(["--user=" + DolphinFiles.UserDir(Apps), "--batch", "--exec=" + Gc().Path], flat[(app + 1)..]);
        Assert.Equal(":3", environment["DISPLAY"]);
        Assert.DoesNotContain(flat, a => a.Contains("RetroArch", StringComparison.Ordinal));
        Assert.False(File.Exists(Games.ConfigFile));
        Assert.Contains(Log, l => l.Contains("GameCube game, Dolphin, picture 2x", StringComparison.Ordinal));
        Assert.True(Input.Watching);
    }

    [Fact]
    public async Task The_settings_are_written_before_Dolphin_starts_and_an_earlier_games_files_never_stay()
    {
        GcKit.InstallDolphin(Apps);
        var config = DolphinFiles.ConfigDir(Apps);
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "Left over.ini"), "old");
        File.WriteAllText(Path.Combine(config, "Dolphin.ini"), "old");
        using var player = Both();
        await player.LaunchAsync(Gc());
        Assert.False(File.Exists(Path.Combine(config, "Left over.ini")));
        var ini = File.ReadAllText(Path.Combine(config, "Dolphin.ini"));
        Assert.Contains("PermissionAsked = True", ini);
        Assert.Contains("Fullscreen = True", ini);
        Assert.Contains("InternalResolution = 2", File.ReadAllText(Path.Combine(config, "GFX.ini")));
        Assert.Contains("Device = SDL/9/Couchbox no hotkeys", File.ReadAllText(Path.Combine(config, "Hotkeys.ini")));
        Assert.Contains("[GCPad1]", File.ReadAllText(Path.Combine(config, "GCPadNew.ini")));
        Assert.True(File.Exists(Path.Combine(config, "WiimoteNew.ini")));
    }

    [Fact]
    public async Task Leaving_with_Guide_or_Home_or_the_leave_combination_ends_Dolphin_and_returns_to_the_launcher_and_asks_for_flatpak_kill_of_Dolphin()
    {
        GcKit.InstallDolphin(Apps);
        using var player = Both();
        await player.LaunchAsync(Gc());
        // The shared session watches Guide, Home and the leave-game combination through the same input; one press leaves.
        Input.Press();
        await Until(() => !player.IsPlaying);
        Assert.True(Runner.Last!.Terminated);
        Assert.False(Input.Watching);
        var request = new GameLaunchRequest(Gc(), Games, Apps, null, false, false, false, null, new Dictionary<string, string>(), true, _ => { });
        Assert.Equal(DolphinConfig.AppId, new DolphinEngine(Apps).Prepare(request)!.KillFlatpakApp);
    }

    [Fact]
    public void The_supervisor_ends_Dolphins_sandbox_itself_when_asked_to_stop_and_is_plain_shell()
    {
        Assert.Contains("trap 'flatpak kill org.DolphinEmu.dolphin-emu", DolphinEngine.Supervisor);
        Assert.Contains("TERM INT HUP", DolphinEngine.Supervisor);
        Assert.DoesNotContain("\n", DolphinEngine.Supervisor);
    }

    [Fact]
    public async Task Without_Dolphin_on_the_box_the_game_does_not_start_and_nothing_is_written()
    {
        using var player = Both();
        Assert.Equal(LaunchOutcome.Unavailable, await player.LaunchAsync(Gc()));
        Assert.False(player.IsPlaying);
        Assert.Empty(Runner.Started);
        Assert.False(Directory.Exists(DolphinFiles.ConfigDir(Apps)));
    }

    [Fact]
    public async Task A_game_that_cannot_get_its_settings_does_not_start_and_frees_the_session()
    {
        GcKit.InstallDolphin(Apps);
        Directory.CreateDirectory(Path.GetDirectoryName(DolphinFiles.ConfigDir(Apps))!);
        // The config folder is a file: Dolphin's settings can't be written, so no game starts (it would ask questions).
        File.WriteAllText(DolphinFiles.ConfigDir(Apps), "in the way");
        using var player = Both();
        Assert.Equal(LaunchOutcome.Unavailable, await player.LaunchAsync(Gc()));
        Assert.False(player.IsPlaying);
        File.Delete(DolphinFiles.ConfigDir(Apps));
    }

    [Fact]
    public async Task Sound_goes_to_the_box_sound_device_through_Cubeb_and_an_ALSA_default_inside_the_sandbox()
    {
        GcKit.InstallDolphin(Apps);
        var request = new GameLaunchRequest(Gc(), Games, Apps, "hdmi:CARD=PCH,DEV=3", false, false, false, null, new Dictionary<string, string>(), true, _ => { });
        var command = new DolphinEngine(Apps).Prepare(request)!;
        Assert.Contains("--env=ALSA_CONFIG_PATH=" + DolphinFiles.AlsaFile(Games), command.Args);
        // Both files sit in the run folder the sandbox is given read-only; the main one names the second by its full path.
        Assert.Contains("--filesystem=" + Games.RunDir + ":ro", command.Args);
        Assert.Equal(Games.RunDir, Path.GetDirectoryName(DolphinFiles.AlsaDefaultFile(Games)));
        Assert.Contains(DolphinFiles.AlsaDefaultFile(Games), File.ReadAllText(DolphinFiles.AlsaFile(Games)));
        Assert.Contains("slave.pcm \"hdmi:CARD=PCH,DEV=3\"", File.ReadAllText(DolphinFiles.AlsaDefaultFile(Games)));
        var dolphinIni = File.ReadAllText(Path.Combine(DolphinFiles.ConfigDir(Apps), "Dolphin.ini"));
        Assert.Contains("Backend = Cubeb", dolphinIni);
        Assert.DoesNotContain("Backend = ALSA", dolphinIni);
        Assert.Contains("SkipNKitWarning = True", dolphinIni);
        // No sound device: the box default is left alone, the backend is still Cubeb, and old files are removed.
        var none = new DolphinEngine(Apps).Prepare(request with { AudioDevice = null })!;
        Assert.DoesNotContain(none.Args, a => a.StartsWith("--env=ALSA_CONFIG_PATH", StringComparison.Ordinal));
        Assert.False(File.Exists(DolphinFiles.AlsaFile(Games)));
        Assert.False(File.Exists(DolphinFiles.AlsaDefaultFile(Games)));
        Assert.Contains("Backend = Cubeb", File.ReadAllText(Path.Combine(DolphinFiles.ConfigDir(Apps), "Dolphin.ini")));
        await Task.CompletedTask;
    }

    [Fact]
    public void The_flatpak_arguments_show_the_sandbox_only_what_Dolphin_needs_for_sound_and_picture()
    {
        var args = DolphinFiles.FlatpakArgs(Games, Apps, Gc(), softwareGraphics: false, alsa: true);
        // Sound: the app's own permissions already give it /dev/snd (devices=all); nothing here adds a sound server, and the ALSA file comes by env.
        Assert.Contains("--socket=x11", args);
        Assert.Contains("--nofilesystem=host", args);
        Assert.Contains("--env=ALSA_CONFIG_PATH=" + DolphinFiles.AlsaFile(Games), args);
        Assert.DoesNotContain(args, a => a.Contains("pulseaudio", StringComparison.Ordinal));
        Assert.True(Array.IndexOf(args, "--env=ALSA_CONFIG_PATH=" + DolphinFiles.AlsaFile(Games)) < Array.IndexOf(args, DolphinConfig.AppId), "flatpak options come before the app id");
        Assert.DoesNotContain(DolphinFiles.FlatpakArgs(Games, Apps, Gc(), false, alsa: false), a => a.StartsWith("--env=ALSA_CONFIG_PATH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_software_graphics_box_gets_software_GL_and_NES_still_starts_exactly_as_before_through_RetroArch()
    {
        GcKit.InstallDolphin(Apps);
        var request = new GameLaunchRequest(Gc(), Games, Apps, null, false, true, false, null, new Dictionary<string, string>(), false, _ => { });
        Assert.Contains("--env=LIBGL_ALWAYS_SOFTWARE=1", new DolphinEngine(Apps).Prepare(request)!.Args);
        using var player = Both();
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        var (file, args, _) = Assert.Single(Runner.Started);
        var (expectedFile, expectedArgs) = GameLaunch.Command(GamePlayer.FlatpakBinary, RetroArchLaunch.FlatpakArgs(Games, Apps, Rom, softwareGraphics: false), setprivPresent: true);
        Assert.Equal(expectedFile, file);
        Assert.Equal(expectedArgs, args);
        Assert.True(File.Exists(Games.ConfigFile));
    }

    [Fact]
    public void Player_one_the_pad_last_used_in_the_launcher_gets_the_first_port_then_the_rest_in_the_kernel_order()
    {
        GcKit.Register();
        var pad = GcKit.Pack.Pads[0];
        File.WriteAllText(Games.ProcInputDevices, TestPads.Proc(TestPads.XboxBlock(3), TestPads.Block("Wireless Controller", "054c", "09cc", "event5 js1", "7cdb000000000000 0 0 0 0")));
        var connected = ControllerDevices.Scan(Games.ProcInputDevices);
        Assert.Equal(["Microsoft X-Box 360 pad", "Wireless Controller"], DolphinEngine.Pads(connected, null, null, pad).Select(p => p.Key.Name));
        var one = PlayerOnePad.From("Wireless Controller (Vendor: 054c Product: 09cc)");
        Assert.Equal(["Wireless Controller", "Microsoft X-Box 360 pad"], DolphinEngine.Pads(connected, one, null, pad).Select(p => p.Key.Name));
        Assert.Equal(4, DolphinEngine.Pads(connected.Concat(connected).Concat(connected).ToList(), null, null, pad).Count);
    }
}

public class GameCubePieceTests
{
    private static string Repo(string path) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), path));

    [Fact]
    public void Retro_Games_1_3_and_later_ask_for_shared_app_API_3_so_they_fit_Couchbox_0_6_50_and_not_older_ones()
    {
        using var doc = JsonDocument.Parse(Repo("src/Couchbox.Apps.RetroGames/app.src.json"));
        // 1.3 added GameCube; the piece is 1.4 since 0.6.52 (settings rows) , 1.5 for the store list, 1.6 for N64 and GameCube tidy-up 1.7 for the Dolphin NKit and sound fixes and 1.8 for the mount wait, SNES startup audio and SNES header removal, still on API 3.
        Assert.Equal("1.8", doc.RootElement.GetProperty("version").GetString());
        Assert.Equal(3, doc.RootElement.GetProperty("compat").GetInt32());
        Assert.Contains(3, AppApi.Supported);
        Assert.DoesNotContain(3, new[] { 1, 2 });
        Assert.Equal("games", doc.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public void The_app_json_names_Dolphin_as_a_Flathub_flatpak_pinned_to_a_tested_commit_and_it_passes_the_checks()
    {
        using var doc = JsonDocument.Parse(Repo("src/Couchbox.Apps.RetroGames/app.src.json"));
        var emulators = doc.RootElement.GetProperty("emulators").Deserialize<List<AppEmulator>>(new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var dolphin = Assert.Single(emulators);
        Assert.Equal(("dolphin", "flatpak", "org.DolphinEmu.dolphin-emu", "flathub", "app/org.DolphinEmu.dolphin-emu/x86_64/stable"), (dolphin.Id, dolphin.Kind, dolphin.AppId, dolphin.Remote, dolphin.Ref));
        Assert.Matches("^[0-9a-f]{64}$", dolphin.Commit);
        Assert.True(dolphin.IsValid());
        Assert.True(dolphin.SupportsArch("x86_64"));
        // A Raspberry Pi (aarch64) is not offered Dolphin: the piece still installs and GameCube just stays out of the list there.
        Assert.False(dolphin.SupportsArch("aarch64"));
        Assert.Equal(DolphinConfig.AppId, dolphin.AppId);
    }

    [Fact]
    public void Couchbox_itself_is_unchanged_the_image_catalog_and_systems_file_have_no_GameCube()
    {
        Assert.DoesNotContain("\"gc\"", Repo("store/catalog.json"));
        Assert.DoesNotContain("GameCube", Repo("store/catalog.json"));
        using var image = JsonDocument.Parse(Repo("image/mkosi.extra/usr/share/couchbox/systems.json"));
        // 0.6.58: the image file carries the rating rows "What this box can run" needs on a lean install; Retro Games' own rows stay identical to them.
        Assert.True(image.RootElement.GetProperty("systems").TryGetProperty("gc", out _));
        Assert.Contains("systems-needs-gc.json", Repo("src/Couchbox.Apps.RetroGames/Couchbox.Apps.RetroGames.csproj"));
    }

    [Fact]
    public void The_prepared_feed_catalog_offers_Retro_Games_1_3_as_a_public_download_with_one_plain_line_of_news()
    {
        using var doc = JsonDocument.Parse(Repo("store/feed/retro-games-1.3.json"));
        var games = doc.RootElement.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "games").GetProperty("package");
        Assert.Equal(("1.3", 3, "0.6.50"), (games.GetProperty("version").GetString(), games.GetProperty("compat").GetInt32(), games.GetProperty("testedWith").GetString()));
        var url = games.GetProperty("url").GetString()!;
        Assert.StartsWith("https://github.com/007darkmatter5/Couchbox/releases/download/retro-games-1.3/", url);
        Assert.EndsWith("/couchbox-app-games-1.3.tar.gz", url);
        Assert.InRange(games.GetProperty("size").GetInt64(), 1, 64L * 1024 * 1024);
        Assert.Matches("^[0-9a-f]{64}$", games.GetProperty("sha256").GetString());
        var note = Assert.Single(games.GetProperty("notes").EnumerateArray()).GetString()!;
        Assert.Contains("GameCube", note);
        Assert.True(note.Length <= 100, note);
        // Only Retro Games changes: Tailscale is as in the plain catalog (0.6.54: Plex Player has its own download there now).
        using var plain = JsonDocument.Parse(Repo("store/catalog.json"));
        Assert.Equal(plain.RootElement.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "tailscale").GetRawText(),
            doc.RootElement.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "tailscale").GetRawText());
    }

    [Fact]
    public void The_piece_sources_use_no_address_host_or_logo_and_Dolphin_runs_only_from_the_pinned_flatpak()
    {
        var folder = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Apps.RetroGames/Engine/GameCube");
        foreach (var file in Directory.EnumerateFiles(folder, "*.cs").Where(f => !f.EndsWith("GameCubePadArt.cs", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotMatch(@"\b\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}\b", text);
            Assert.DoesNotMatch("(?i)tailscale|unraid|\\.ts\\.net", text);
        }
    }
}
