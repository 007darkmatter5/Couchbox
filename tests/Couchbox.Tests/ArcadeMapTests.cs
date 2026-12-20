using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.38: Arcade as a system in the Retro Games Controller map (pad definition, the saved map, the per-controller profile).</summary>
public class ArcadeMapPadTests
{
    private static SystemPad Arcade => ControllerPads.Arcade;

    [Fact]
    public void The_arcade_pad_has_eight_buttons_in_this_order_with_these_ids_labels_and_RetroPad_ids()
    {
        Assert.Equal("arcade", Arcade.SystemId);
        Assert.Equal("Arcade", Arcade.Name);
        Assert.Same(Arcade, ControllerPads.For("arcade"));
        Assert.Equal(["b1", "b2", "b3", "b4", "b5", "b6", "coin", "start"], Arcade.Buttons.Select(b => b.Id));
        Assert.Equal(["Button 1", "Button 2", "Button 3", "Button 4", "Button 5", "Button 6", "Coin", "Start"], Arcade.Buttons.Select(b => b.Label));
        Assert.Equal([0, 8, 1, 9, 10, 11, 2, 3], Arcade.Buttons.Select(b => b.RetroId));
        Assert.Equal("b1", Arcade.EntryId);
        Assert.Equal(["nes", "snes", "n64", "arcade"], ControllerPads.All.Select(p => p.SystemId).Where(id => id != "gc"));
    }

    [Fact]
    public void The_defaults_are_Xbox_A_B_X_Y_LB_RB_View_and_Menu_and_tie_to_the_positions()
    {
        var map = new ControllerMap(Arcade);
        Assert.True(map.IsDefault);
        Assert.Equal(
            ["b1:bottom", "b2:right", "b3:left", "b4:top", "b5:lb", "b6:rb", "coin:back", "start:start"],
            Arcade.Buttons.Select(b => b.Id + ":" + map.PositionOf(b.Id)));
        // A default is exactly what RetroArch's autoconfig already gives: the button's RetroPad id is its default place's.
        foreach (var b in Arcade.Buttons)
        {
            Assert.Equal(ControllerPads.Position(b.DefaultPosition)!.RetroId, b.RetroId);
        }

        Assert.Equal(8, Arcade.Buttons.Select(b => b.DefaultPosition).Distinct().Count());
    }

    [Fact]
    public void Every_button_ends_up_as_the_core_id_the_MAME_2010_source_gives_that_button_through_the_fixed_remap()
    {
        // From the MAME 2010 libretro core (libretro/mame2010-libretro master 16a9093, src/osd/retro/retromain.c, the RetroPad -> MAME
        // port table): JOYPAD_A = Button 1, B = Button 2, X = Button 3, Y = Button 4, L = Button 5, R = Button 6, L2 = Button 7,
        // L3 = Button 8, R3 = Button 9, R2 = Turbo, SELECT = Insert Coin, START = Start. RETRO_DEVICE_ID_JOYPAD_* numbers:
        // B 0, Y 1, SELECT 2, START 3, A 8, X 9, L 10, R 11.
        var core = new Dictionary<string, int>
        {
            ["b1"] = 8, // JOYPAD_A
            ["b2"] = 0, // JOYPAD_B
            ["b3"] = 9, // JOYPAD_X
            ["b4"] = 1, // JOYPAD_Y
            ["b5"] = 10, // JOYPAD_L
            ["b6"] = 11, // JOYPAD_R
            ["coin"] = 2, // JOYPAD_SELECT
            ["start"] = 3, // JOYPAD_START
        };
        Assert.Equal(core.Keys.Order(), Arcade.Buttons.Select(b => b.Id).Order());
        foreach (var b in Arcade.Buttons)
        {
            // The button's RetroId is what the autoconfig profile produces; the core's remap file (unchanged) turns it into the core's id.
            Assert.Equal(core[b.Id], ArcadeLaunch.ButtonTargets[b.RetroId]);
            Assert.Contains("input_player1_btn_" + ControllerPads.RetroNames[b.RetroId] + " = \"" + core[b.Id] + "\"\n", ArcadeLaunch.RemapText());
        }
    }

    [Fact]
    public void The_spots_sit_where_the_picture_shows_them_for_arrow_moves()
    {
        double X(string id) => Arcade.Find(id)!.X;
        double Y(string id) => Arcade.Find(id)!.Y;
        // Top row 1, 2, 3 left to right; bottom row 4, 5, 6 left to right, each under its top neighbour.
        Assert.True(X("b1") < X("b2") && X("b2") < X("b3"));
        Assert.True(X("b4") < X("b5") && X("b5") < X("b6"));
        Assert.True(Y("b4") > Y("b1") && Y("b5") > Y("b2") && Y("b6") > Y("b3"));
        Assert.True(Math.Abs(X("b4") - X("b1")) < 150 && Math.Abs(X("b5") - X("b2")) < 150 && Math.Abs(X("b6") - X("b3")) < 150);
        // Coin and Start: lower left, left of the buttons and below the top row.
        Assert.True(X("coin") < X("start") && X("start") < X("b4"));
        Assert.True(Y("coin") > Y("b1") && Y("start") > Y("b1"));
        Assert.True(Arcade.Buttons.All(b => !b.Wide && b.Clip is null));
        var box = Arcade.ViewBox.Split(' ').Select(double.Parse).ToArray();
        Assert.All(Arcade.Buttons, b => Assert.True(b.X > box[0] && b.X < box[0] + box[2] && b.Y > box[1] && b.Y < box[1] + box[3]));
    }

    [Fact]
    public void A_swap_a_free_place_and_a_reset_work_on_the_arcade_map()
    {
        var map = new ControllerMap(Arcade);
        Assert.Equal("b3", map.Set("b1", "left"));
        Assert.Equal("left", map.PositionOf("b1"));
        Assert.Equal("bottom", map.PositionOf("b3"));
        Assert.Null(map.Set("coin", "lt"));
        Assert.Equal("lt", map.PositionOf("coin"));
        Assert.Equal(8, Arcade.Buttons.Select(b => map.PositionOf(b.Id)).Distinct().Count());
        map.Reset();
        Assert.True(map.IsDefault);
    }

    [Fact]
    public void The_art_consts_name_the_glow_filter_once_and_every_focus_art_uses_the_focus_colour()
    {
        Assert.Equal(1, Regex.Matches(Arcade.Defs, "id=\"").Count);
        Assert.Contains("id=\"arcade-glow\"", Arcade.Defs);
        Assert.DoesNotContain("snes-", Arcade.Defs);
        Assert.DoesNotContain("nes-glow", Arcade.Defs.Replace("arcade-glow", string.Empty));
        foreach (var b in Arcade.Buttons)
        {
            Assert.DoesNotContain("id=\"", b.Art);
            Assert.Contains("stroke=\"#8eb6ff\"", b.FocusArt);
            Assert.DoesNotContain("#8eb6ff", b.Art);
            Assert.DoesNotContain("url(#", b.Art);
            foreach (Match m in Regex.Matches(b.FocusArt, "url\\(#([^)]+)\\)"))
            {
                Assert.Equal("arcade-glow", m.Groups[1].Value);
            }

            Assert.Contains("font-family=\"Liberation Sans", b.Art);
        }

        // The labels in the picture: 1 to 6, COIN, START.
        var labels = Arcade.Buttons.Select(b => Regex.Match(b.Art, ">([^<]+)</text>").Groups[1].Value);
        Assert.Equal(["1", "2", "3", "4", "5", "6", "COIN", "START"], labels);
        // Also unique against the other pictures' ids when they share one page (they never do, but ids stay unique).
        Assert.DoesNotContain(ControllerPads.All.Where(p => p != Arcade), p => p.Defs.Contains("arcade-glow"));
    }

    private static string RepoFile(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "image", "mkosi.conf")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, relative);
    }

    [Fact]
    public void The_release_is_0_6_38_with_one_short_whats_new_bullet_and_a_readme_section()
    {
        Assert.Contains("ImageVersion=0.6.59", File.ReadAllText(RepoFile("image/mkosi.conf")));
        var bullets = File.ReadAllLines(RepoFile("whats-new/0.6.38.md")).Where(l => l.Trim().Length > 0).ToList();
        Assert.NotEmpty(bullets);
        Assert.All(bullets, b =>
        {
            Assert.StartsWith("- ", b);
            Assert.True(b.Length <= 200, b);
            Assert.DoesNotContain("Nothing else", b, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains("## Arcade in the Controller map (0.6.38)", File.ReadAllText(RepoFile("README.md")));
    }

    [Fact]
    public void The_static_picture_exists_and_is_plain_self_contained_art()
    {
        var path = RepoFile("src/Couchbox.Launcher/wwwroot/img/pads/arcade.svg");
        Assert.True(File.Exists(path));
        Assert.Equal("img/pads/arcade.svg", Arcade.ArtUrl);
        var text = File.ReadAllText(path);
        var doc = System.Xml.Linq.XDocument.Parse(text);
        Assert.Equal("svg", doc.Root!.Name.LocalName);
        var box = Arcade.ViewBox.Split(' ');
        Assert.Equal(Arcade.ViewBox, doc.Root.Attribute("viewBox")!.Value);
        Assert.Equal(box[2], doc.Root.Attribute("width")!.Value);
        Assert.Equal(box[3], doc.Root.Attribute("height")!.Value);
        Assert.DoesNotContain("<image", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<use", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<text", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href", text, StringComparison.OrdinalIgnoreCase);
        // The only http text is the namespace.
        Assert.Equal(["http://www.w3.org/2000/svg"], Regex.Matches(text, "https?://[^\"' )]+").Select(m => m.Value).Distinct());
        // Every url(#id) points at an id of its own.
        var ids = Regex.Matches(text, "id=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        foreach (Match m in Regex.Matches(text, "url\\(#([^)]+)\\)"))
        {
            Assert.Contains(m.Groups[1].Value, ids);
        }
    }
}

/// <summary>The saved map for arcade, in controller-map.json version 2.</summary>
public class ArcadeMapStoreTests : PlayerTestBase
{
    private ControllerMapStore Store => new(Games);

    private static ControllerMap Changed(params (string Button, string Place)[] sets)
    {
        var map = new ControllerMap(ControllerPads.Arcade);
        foreach (var (button, place) in sets)
        {
            map.Set(button, place);
        }

        return map;
    }

    [Fact]
    public void A_map_round_trips_under_arcade_in_the_version_2_file_and_Reset_removes_the_entry()
    {
        var store = Store;
        Assert.True(store.Save(TestPads.Xbox, Changed(("b1", "left"), ("coin", "lt"))));
        var text = File.ReadAllText(Games.ControllerMapFile);
        Assert.StartsWith("{\"version\":2,", text);
        Assert.Contains("\"arcade\":{\"b1\":\"left\",\"b2\":\"right\",\"b3\":\"bottom\",\"b4\":\"top\",\"b5\":\"lb\",\"b6\":\"rb\",\"coin\":\"lt\",\"start\":\"start\"}", text);
        var back = new ControllerMapStore(Games).Get(TestPads.Xbox, "arcade")!;
        Assert.Equal("left", back.PositionOf("b1"));
        Assert.Equal("bottom", back.PositionOf("b3"));
        Assert.Equal("lt", back.PositionOf("coin"));
        Assert.False(back.IsDefault);

        // Other systems and other controllers stay as they are.
        Assert.True(store.Get(TestPads.Xbox, "snes")!.IsDefault);
        Assert.True(store.Get(TestPads.F310, "arcade")!.IsDefault);

        var reset = Changed();
        Assert.True(store.Save(TestPads.Xbox, reset));
        Assert.True(Store.Get(TestPads.Xbox, "arcade")!.IsDefault);
        Assert.DoesNotContain("arcade", File.ReadAllText(Games.ControllerMapFile));
        Assert.Equal("{\"version\":2,\"controllers\":[]}", File.ReadAllText(Games.ControllerMapFile));
    }

    [Fact]
    public void Arcade_sits_next_to_NES_and_SNES_maps_of_the_same_controller()
    {
        var store = Store;
        var nes = new ControllerMap(ControllerPads.Nes);
        nes.Set("a", "bottom");
        store.Save(TestPads.Xbox, nes);
        store.Save(TestPads.Xbox, Changed(("start", "rt")));
        var record = Assert.Single(Store.LoadAll());
        Assert.Equal(["arcade", "nes"], record.Maps.Keys.Order());
        Assert.Equal("rt", Store.Get(TestPads.Xbox, "arcade")!.PositionOf("start"));
        Assert.Equal("bottom", Store.Get(TestPads.Xbox, "nes")!.PositionOf("a"));
        Assert.True(Store.Get(TestPads.Xbox, "snes")!.IsDefault);
    }

    private void Write(string text)
    {
        Directory.CreateDirectory(Games.ConfigDir);
        File.WriteAllText(Games.ControllerMapFile, text);
    }

    [Fact]
    public void A_0_6_37_file_without_an_arcade_entry_loads_and_arcade_is_standard()
    {
        Write("{\"version\":2,\"controllers\":[{\"vendor\":\"045e\",\"product\":\"028e\",\"name\":\"Microsoft X-Box 360 pad\",\"maps\":{\"snes\":{\"l\":\"lb\",\"r\":\"rb\",\"select\":\"back\",\"start\":\"start\",\"y\":\"left\",\"x\":\"top\",\"b\":\"right\",\"a\":\"bottom\"}}}]}");
        var store = Store;
        Assert.Equal("bottom", store.Get(TestPads.Xbox, "snes")!.PositionOf("a"));
        Assert.True(store.Get(TestPads.Xbox, "arcade")!.IsDefault);
        // Saving an arcade map afterwards keeps the SNES one.
        store.Save(TestPads.Xbox, Changed(("b2", "top")));
        Assert.Equal("bottom", Store.Get(TestPads.Xbox, "snes")!.PositionOf("a"));
        Assert.Equal("top", Store.Get(TestPads.Xbox, "arcade")!.PositionOf("b2"));
    }

    [Fact]
    public void A_damaged_arcade_entry_is_the_standard_map_and_a_missing_word_keeps_its_default()
    {
        Write("{\"version\":2,\"controllers\":[{\"vendor\":\"045e\",\"product\":\"028e\",\"name\":\"Microsoft X-Box 360 pad\",\"maps\":{\"arcade\":{\"b1\":\"top\"}}}]}");
        // b1 on top is also b4's place: two buttons on one place, so the whole map is standard.
        Assert.True(Store.Get(TestPads.Xbox, "arcade")!.IsDefault);
        Write("{\"version\":2,\"controllers\":[{\"vendor\":\"045e\",\"product\":\"028e\",\"name\":\"Microsoft X-Box 360 pad\",\"maps\":{\"arcade\":{\"coin\":\"lt\",\"b9\":\"top\"}}}]}");
        var map = Store.Get(TestPads.Xbox, "arcade")!;
        Assert.Equal("lt", map.PositionOf("coin"));
        Assert.Equal("bottom", map.PositionOf("b1"));
        Assert.Null(map.PositionOf("b9"));
    }

    [Fact]
    public void A_0_6_31_file_still_adopts_its_maps_and_has_nothing_for_arcade()
    {
        Write("{\"maps\":{\"snes\":{\"l\":\"lb\",\"r\":\"rb\",\"select\":\"back\",\"start\":\"start\",\"y\":\"left\",\"x\":\"top\",\"b\":\"right\",\"a\":\"bottom\"}}}");
        var store = Store;
        Assert.True(store.AdoptLegacy(TestPads.Xbox));
        Assert.Equal("bottom", store.Get(TestPads.Xbox, "snes")!.PositionOf("a"));
        Assert.True(store.Get(TestPads.Xbox, "arcade")!.IsDefault);
    }

    [Fact]
    public void A_legacy_file_with_an_arcade_entry_is_read_like_any_system()
    {
        Write("{\"maps\":{\"arcade\":{\"b1\":\"left\",\"b3\":\"bottom\"}}}");
        var store = Store;
        Assert.True(store.AdoptLegacy(TestPads.Xbox));
        Assert.Equal("left", store.Get(TestPads.Xbox, "arcade")!.PositionOf("b1"));
    }
}

/// <summary>The screen's model with Arcade as a chip.</summary>
public class ArcadeMapViewModelTests : PlayerTestBase
{
    private readonly FakeControllers _pads = FakeControllers.WithXbox();

    private ControllerMapViewModel Open(string? system = null, bool arcade = true)
    {
        IReadOnlyList<GameSystem> systems = TestCatalog.Build().Find("games")!.GameSystems;
        var vm = new ControllerMapViewModel(arcade ? [.. systems, ControllerMapViewModelTests.ArcadeChip] : systems, new ControllerMapStore(Games), _pads, system);
        vm.SetPadIds([TestPads.XboxPadId, TestPads.F310PadId]);
        return vm;
    }

    [Fact]
    public void The_chips_are_NES_SNES_Arcade_and_Arcade_is_absent_without_it_in_the_catalog()
    {
        Assert.Equal(["NES", "SNES", "Arcade"], Open().Pads.Select(p => p.Name));
        Assert.Equal(["NES", "SNES"], Open(arcade: false).Pads.Select(p => p.Name));
        Assert.Equal("arcade", Open("arcade").Pad!.SystemId);
        Assert.Equal(2, Open("arcade").SelectedIndex);
        // The filter of the Games page was Arcade but this box has no arcade: it starts on the first.
        Assert.Equal("nes", Open("arcade", arcade: false).Pad!.SystemId);
        Assert.Equal("Reset Arcade", Open("arcade").ResetText);
    }

    [Fact]
    public void The_chip_systems_of_the_library_have_arcade_last_only_when_the_catalog_has_it()
    {
        var catalog = TestCatalog.Build().Find("games")!;
        var folders = new MockFolderClient(new Couchbox.Launcher.Folders.FolderItem("games", "games", Couchbox.Launcher.Folders.FolderTypes.Smb, Couchbox.Launcher.Folders.FolderAccess.ReadOnly, "ROMs", Couchbox.Launcher.Folders.FolderState.Online, null, true));
        var paths = new Couchbox.Launcher.Folders.FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
        var with = new GameLibrary(folders, paths, Games, () => catalog.GameSystems, log: _ => { }, arcade: () => ControllerMapViewModelTests.ArcadeChip);
        Assert.Equal(["nes", "snes", "arcade"], with.ChipSystems.Select(s => s.Id));
        var without = new GameLibrary(folders, paths, Games, () => catalog.GameSystems, log: _ => { });
        Assert.Equal(["nes", "snes"], without.ChipSystems.Select(s => s.Id));
    }

    [Fact]
    public void The_lines_say_where_each_button_reads_from()
    {
        var vm = Open("arcade");
        Assert.Equal(
            [
                "Button 1: bottom button (Xbox A)", "Button 2: right button (Xbox B)", "Button 3: left button (Xbox X)", "Button 4: top button (Xbox Y)",
                "Button 5: left bumper (LB)", "Button 6: right bumper (RB)", "Coin: Back/View button", "Start: Start/Menu button",
            ],
            vm.Lines.Select(l => l.Text));
    }

    [Fact]
    public void Entering_the_arcade_pad_starts_at_Button_1_and_the_arrows_move_across_down_and_to_the_bottom_left()
    {
        var vm = Open("arcade");
        vm.Handle(NavCommand.Down);
        Assert.Equal(MapFocusKind.Spot, vm.Focus);
        Assert.Equal("b1", vm.SpotId);
        vm.Handle(NavCommand.Right);
        Assert.Equal("b2", vm.SpotId);
        vm.Handle(NavCommand.Right);
        Assert.Equal("b3", vm.SpotId);
        vm.Handle(NavCommand.Left);
        vm.Handle(NavCommand.Left);
        Assert.Equal("b1", vm.SpotId);
        vm.Handle(NavCommand.Down);
        Assert.Equal("b4", vm.SpotId);
        vm.Handle(NavCommand.Up);
        Assert.Equal("b1", vm.SpotId);
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Right);
        Assert.Equal("b5", vm.SpotId);
        vm.Handle(NavCommand.Left);
        vm.Handle(NavCommand.Left);
        Assert.True(vm.SpotId is "start" or "coin", vm.SpotId);
        vm.Handle(NavCommand.Left);
        Assert.Equal("coin", vm.SpotId);
        vm.Handle(NavCommand.Right);
        Assert.Equal("start", vm.SpotId);
    }

    [Fact]
    public void A_pad_button_sets_a_button_swaps_on_conflict_and_is_saved_with_a_plain_message()
    {
        var vm = Open("arcade");
        vm.ClickSpot("b1");
        Assert.Equal("b1", vm.Waiting);
        Assert.Equal("Press the button on Xbox 360 Controller for Arcade Button 1. Back on the remote cancels.", vm.Message);
        // Xbox X is "left" (Gamepad API 2): Button 3 had it, so the two swap.
        Assert.True(vm.TryCapture(2, TestPads.XboxPadId));
        Assert.Null(vm.Waiting);
        Assert.Equal("Arcade Button 1 is now your left button (Xbox X).", vm.Message);
        Assert.Equal("left", vm.Map!.PositionOf("b1"));
        Assert.Equal("bottom", vm.Map!.PositionOf("b3"));
        Assert.Equal("left", new ControllerMapStore(Games).Get(TestPads.Xbox, "arcade")!.PositionOf("b1"));
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!.IsDefault);

        vm.ClickSpot("coin");
        Assert.True(vm.TryCapture(6, TestPads.XboxPadId));
        Assert.Equal("Arcade Coin is now your left trigger (LT).", vm.Message);
        // The d-pad (12) is never taken; Guide (16) is not captured.
        vm.ClickSpot("start");
        Assert.True(vm.TryCapture(12, TestPads.XboxPadId));
        Assert.Equal("start", vm.Waiting);
        Assert.False(vm.TryCapture(16, TestPads.XboxPadId));
        // A button of another controller does nothing.
        Assert.True(vm.TryCapture(0, TestPads.F310PadId));
        Assert.Equal("start", vm.Waiting);
    }

    [Fact]
    public void Back_and_the_10_seconds_end_a_wait_and_Reset_puts_the_defaults_back()
    {
        var vm = Open("arcade");
        Assert.Equal(10, ControllerMapViewModel.WaitSeconds);
        vm.ClickSpot("b2");
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(ControllerMapViewModel.CancelledText, vm.Message);
        vm.ClickSpot("b2");
        vm.TimeOut();
        Assert.Null(vm.Waiting);
        Assert.Equal("Nothing pressed.", vm.Message);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "arcade")!.IsDefault);

        vm.ClickSpot("b2");
        vm.TryCapture(3, TestPads.XboxPadId);
        Assert.False(vm.Map!.IsDefault);
        vm.ClickReset();
        Assert.True(vm.Map!.IsDefault);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "arcade")!.IsDefault);
        Assert.DoesNotContain("arcade", File.ReadAllText(Games.ControllerMapFile));
    }
}

/// <summary>The generated profile and the per-game folder for an arcade game.</summary>
public class ArcadeMapAutoconfigTests : PlayerTestBase
{
    private static GameEntry ArcadeGame => new("Altered Beast", "arcade", "Arcade", "mame2010_libretro.so", "/x/altbeast.zip");

    private static StockProfile Stock(string text, string file = "x.cfg") => new(file, text);

    private static Dictionary<string, string> Parse(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#')).Select(l => Regex.Match(l, "^([A-Za-z0-9_]+) = \"(.*)\"$"))
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

    private static ControllerMap Map(params (string Button, string Place)[] sets)
    {
        var map = new ControllerMap(ControllerPads.Arcade);
        foreach (var (button, place) in sets)
        {
            map.Set(button, place);
        }

        return map;
    }

    [Fact]
    public void Button_1_on_Xbox_X_swaps_with_Button_3_on_a_stock_style_Xbox_profile()
    {
        var text = ControllerAutoconfig.Profile(Stock(TestPads.XboxStock), TestPads.Xbox, "Xbox 360 Controller", ControllerPads.Arcade, Map(("b1", "left")));
        Assert.StartsWith("# Couchbox Arcade map\ninput_driver = \"udev\"\ninput_device = \"Microsoft X-Box 360 pad\"\n", text);
        Assert.Contains("input_device_display_name = \"Xbox 360 Controller (Couchbox Arcade map)\"\n", text);
        var v = Parse(text);
        // Xbox A is stock b = 0 and Xbox X is stock y = 2. Button 1 (RetroPad B) now reads the X button, Button 3 (RetroPad Y) the A button.
        Assert.Equal("2", v["input_b_btn"]);
        Assert.Equal("0", v["input_y_btn"]);
        Assert.Equal("1", v["input_a_btn"]);
        Assert.Equal("3", v["input_x_btn"]);
        Assert.Equal("6", v["input_select_btn"]);
        Assert.Equal("7", v["input_start_btn"]);
        Assert.Equal("4", v["input_l_btn"]);
        Assert.Equal("5", v["input_r_btn"]);
    }

    [Fact]
    public void The_same_swap_on_a_Logitech_F310_stock_profile()
    {
        var text = ControllerAutoconfig.Profile(Stock(TestPads.F310Stock), TestPads.F310, "Logitech F310", ControllerPads.Arcade, Map(("b1", "left")));
        var v = Parse(text);
        Assert.Equal("2", v["input_b_btn"]);
        Assert.Equal("0", v["input_y_btn"]);
        Assert.Equal("1", v["input_a_btn"]);
        Assert.Equal("3", v["input_x_btn"]);
        Assert.Contains("(Couchbox Arcade map)", text);
    }

    [Fact]
    public void The_same_swap_on_the_built_in_0b4f_profile_moves_its_own_numbers()
    {
        var stock = Assert.Single(StockProfiles.BuiltIn);
        var key = new ControllerKey("045e", "0b4f", "Xbox Wireless Controller");
        var s = stock.Values;
        var v = Parse(ControllerAutoconfig.Profile(stock, key, "Xbox Wireless Controller", ControllerPads.Arcade, Map(("b1", "left"))));
        Assert.Equal(s["input_y_btn"], v["input_b_btn"]);
        Assert.Equal(s["input_b_btn"], v["input_y_btn"]);
        Assert.Equal(s["input_a_btn"], v["input_a_btn"]);
        Assert.Equal(s["input_x_btn"], v["input_x_btn"]);
        Assert.Equal(s["input_select_btn"], v["input_select_btn"]);
        Assert.Equal(s["input_start_btn"], v["input_start_btn"]);
    }

    [Fact]
    public void Several_maps_never_write_a_binding_twice_and_one_press_never_does_two_things()
    {
        var maps = new[]
        {
            Map(),
            Map(("b1", "left")),
            Map(("b2", "bottom")),
            Map(("b5", "rb")),
            Map(("coin", "start")),
            Map(("b1", "lt")),
            Map(("b6", "lt"), ("b4", "rt")),
            Map(("coin", "l3"), ("start", "r3"), ("b1", "back")),
            Map(("b1", "right"), ("b2", "top"), ("b4", "lb")),
        };
        foreach (var stock in new[] { TestPads.XboxStock, TestPads.F310Stock })
        {
            foreach (var map in maps)
            {
                var text = ControllerAutoconfig.Profile(Stock(stock), TestPads.Xbox, "Pad", ControllerPads.Arcade, map);
                var keys = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith('#')).Select(l => l[..l.IndexOf(' ')]).ToList();
                Assert.Equal(keys.Count, keys.Distinct().Count());
                var buttons = Parse(text).Where(p => Regex.IsMatch(p.Key, "^input_(b|y|select|start|a|x|l|r|l2|r2|l3|r3)_(btn|axis)$")).ToList();
                // The same physical number is never on two RetroPad ids (one press never does two things).
                Assert.Equal(buttons.Count, buttons.Select(p => p.Key.EndsWith("_axis", StringComparison.Ordinal) ? "a" + p.Value : "b" + p.Value).Distinct().Count());
            }
        }
    }

    [Fact]
    public void A_standard_map_says_standard_in_the_name()
    {
        var text = ControllerAutoconfig.Profile(Stock(TestPads.XboxStock), TestPads.Xbox, "Xbox 360 Controller", ControllerPads.Arcade, null);
        Assert.Contains("(Couchbox Arcade standard)", text);
        var v = Parse(text);
        Assert.Equal("0", v["input_b_btn"]);
        Assert.Equal("2", v["input_y_btn"]);
    }

    private ControllerMapStore SaveMap(ControllerKey key, string system, params (string Button, string Place)[] sets)
    {
        var store = new ControllerMapStore(Games);
        var map = new ControllerMap(ControllerPads.For(system)!);
        foreach (var (button, place) in sets)
        {
            map.Set(button, place);
        }

        store.Save(key, map);
        return store;
    }

    private void Connect(params string[] blocks) => File.WriteAllText(Games.ProcInputDevices, TestPads.Proc(blocks));

    private string Udev(string system) => Path.Combine(Games.RunDir, "autoconfig", system, "udev");

    [Fact]
    public void An_arcade_game_with_a_saved_map_gets_arcade_udev_couchbox_cfg_on_top_of_the_stock_profile()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "arcade", ("b1", "left"));
        var dir = ControllerAutoconfig.Prepare(Games, Apps, ArcadeGame, store);
        Assert.Equal(Path.Combine(Games.RunDir, "autoconfig", "arcade"), dir);
        var cfg = File.ReadAllText(Path.Combine(Udev("arcade"), "couchbox-1.cfg"));
        Assert.StartsWith("# Couchbox Arcade map\n", cfg);
        Assert.Contains("input_device_display_name = \"Xbox 360 Controller (Couchbox Arcade map)\"", cfg);
        Assert.Contains("input_b_btn = \"2\"", cfg);
        Assert.Contains("input_y_btn = \"0\"", cfg);
        // The stock profiles are all there (links or copies without the matching input_device line).
        Assert.Contains("Microsoft X-Box 360 pad.cfg", Directory.GetFileSystemEntries(Udev("arcade")).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig", "snes")));
    }

    [Fact]
    public void A_standard_arcade_map_and_games_of_other_systems_are_unaffected()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "arcade", ("b1", "left"));
        // An NES or SNES game does not see the arcade map.
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, new("T", "nes", "NES", "fceumm_libretro.so", "/x/t.nes"), store));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, new("T", "snes", "SNES", "snes9x_libretro.so", "/x/t.sfc"), store));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));

        // A standard arcade map (and a NES map) writes nothing for arcade.
        var plain = new ControllerMapStore(Games);
        plain.Save(TestPads.Xbox, new ControllerMap(ControllerPads.Arcade));
        SaveMap(TestPads.Xbox, "nes", ("a", "bottom"));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, ArcadeGame, new ControllerMapStore(Games)));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));

        // The NES game still gets its own folder from the NES map.
        var dir = ControllerAutoconfig.Prepare(Games, Apps, new("T", "nes", "NES", "fceumm_libretro.so", "/x/t.nes"), new ControllerMapStore(Games));
        Assert.Equal(Path.Combine(Games.RunDir, "autoconfig", "nes"), dir);
        Assert.True(File.Exists(Path.Combine(Udev("nes"), "couchbox-1.cfg")));
    }

    [Fact]
    public void The_arcade_game_with_a_saved_map_still_gets_the_remap_core_options_default_cfg_and_the_map_folder()
    {
        File.WriteAllText(Path.Combine(Apps.CoresDir, "mame2010_libretro.so"), "core");
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "arcade", ("b1", "left"), ("coin", "lt"));
        RetroArchConfig.Write(Games, Apps, null, ArcadeGame, store);
        Assert.Equal(ArcadeLaunch.RemapText(), File.ReadAllText(Path.Combine(Games.RunDir, "arcade-remaps", "MAME 2010", "MAME 2010.rmp")));
        Assert.Equal(ArcadeLaunch.CoreOptionsText(), File.ReadAllText(ArcadeLaunch.CoreOptionsFile(Games)));
        Assert.Equal(ArcadeLaunch.DefaultCfgText(), File.ReadAllText(ArcadeLaunch.DefaultCfgFile(Apps)));
        var config = File.ReadAllText(Games.ConfigFile);
        Assert.Contains("joypad_autoconfig_dir = \"" + Path.Combine(Games.RunDir, "autoconfig", "arcade") + "\"\n", config);
        Assert.True(File.Exists(Path.Combine(Udev("arcade"), "couchbox-1.cfg")));
        // Coin now reads the left trigger (stock axis +2), so the Back/View button feeds nothing.
        var cfg = File.ReadAllText(Path.Combine(Udev("arcade"), "couchbox-1.cfg"));
        Assert.Contains("input_select_axis = \"+2\"\n", cfg);
        Assert.DoesNotContain("input_select_btn", cfg);
    }
}
