using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The per-system controller map (Retro Games, Controls, 0.6.31): the model, the file, the RetroArch remap.</summary>
public class ControllerMapModelTests : PlayerTestBase
{
    private ControllerMapStore Store => new(Games);

    private static SystemPad Snes => ControllerPads.Snes;

    [Fact]
    public void The_defaults_are_what_RetroArch_does_for_an_Xbox_style_pad()
    {
        var snes = new ControllerMap(ControllerPads.Snes);
        Assert.True(snes.IsDefault);
        Assert.Equal(
            ["l:lb", "r:rb", "select:back", "start:start", "y:left", "x:top", "b:bottom", "a:right"],
            ControllerPads.Snes.Buttons.Select(b => b.Id + ":" + snes.PositionOf(b.Id)));
        var nes = new ControllerMap(ControllerPads.Nes);
        Assert.Equal(["select:back", "start:start", "b:bottom", "a:right"], ControllerPads.Nes.Buttons.Select(b => b.Id + ":" + nes.PositionOf(b.Id)));
        Assert.Equal(["nes", "snes"], ControllerPads.All.Select(p => p.SystemId));
    }

    [Fact]
    public void Setting_a_button_that_another_spot_has_swaps_the_two()
    {
        var map = new ControllerMap(Snes);
        Assert.Equal("b", map.Set("a", "bottom"));
        Assert.Equal("bottom", map.PositionOf("a"));
        Assert.Equal("right", map.PositionOf("b"));
        Assert.Null(map.Set("a", "bottom"));
        // Nothing lost, nothing twice.
        Assert.Equal(Snes.Buttons.Count, Snes.Buttons.Select(b => map.PositionOf(b.Id)).Distinct().Count());
    }

    [Fact]
    public void Setting_to_a_free_place_just_moves_it_and_the_old_place_is_free()
    {
        var map = new ControllerMap(Snes);
        Assert.Null(map.Set("a", "lt"));
        Assert.Equal("lt", map.PositionOf("a"));
        Assert.Equal(8, Snes.Buttons.Select(b => map.PositionOf(b.Id)).Distinct().Count());
        Assert.DoesNotContain("right", Snes.Buttons.Select(b => map.PositionOf(b.Id)));
        // A button or a place that does not exist changes nothing.
        Assert.Null(map.Set("zzz", "top"));
        Assert.Null(map.Set("b", "nowhere"));
        Assert.Equal("bottom", map.PositionOf("b"));
    }

    [Fact]
    public void Reset_puts_the_defaults_back()
    {
        var map = new ControllerMap(Snes);
        map.Set("a", "bottom");
        map.Set("start", "rt");
        Assert.False(map.IsDefault);
        map.Reset();
        Assert.True(map.IsDefault);
    }

    [Fact]
    public void A_map_survives_the_file_and_the_standard_layout_removes_its_entry()
    {
        var store = Store;
        var map = new ControllerMap(Snes);
        map.Set("a", "bottom");
        Assert.True(store.Save(map));
        var text = File.ReadAllText(Games.ControllerMapFile);
        Assert.Equal(
            "{\"maps\":{\"snes\":{\"l\":\"lb\",\"r\":\"rb\",\"select\":\"back\",\"start\":\"start\",\"y\":\"left\",\"x\":\"top\",\"b\":\"right\",\"a\":\"bottom\"}}}",
            text);
        Assert.False(File.Exists(Games.ControllerMapFile + ".tmp"));
        var back = new ControllerMapStore(Games).Get("snes")!;
        Assert.Equal("bottom", back.PositionOf("a"));
        Assert.Equal("right", back.PositionOf("b"));
        Assert.True(new ControllerMapStore(Games).Get("nes")!.IsDefault);

        // The other console's map is kept when this one changes.
        var nes = new ControllerMap(ControllerPads.Nes);
        nes.Set("select", "lt");
        store.Save(nes);
        Assert.Equal("lt", store.Get("nes")!.PositionOf("select"));
        Assert.Equal("bottom", store.Get("snes")!.PositionOf("a"));

        map.Reset();
        store.Save(map);
        Assert.True(store.Get("snes")!.IsDefault);
        Assert.DoesNotContain("snes", File.ReadAllText(Games.ControllerMapFile));
    }

    [Fact]
    public void A_missing_or_corrupt_or_odd_file_is_the_standard_layout()
    {
        Assert.True(Store.Get("snes")!.IsDefault);
        Directory.CreateDirectory(Games.ConfigDir);
        foreach (var bad in new[] { "{", "[]", "null", "{\"maps\":5}", "{\"maps\":{\"snes\":3}}", string.Empty, new string('x', ControllerMapStore.MaxBytes + 1) })
        {
            File.WriteAllText(Games.ControllerMapFile, bad);
            Assert.True(Store.Get("snes")!.IsDefault, bad);
            Assert.Empty(Store.LoadAll());
        }

        // Two buttons on one place: the whole console is the standard layout.
        File.WriteAllText(Games.ControllerMapFile, "{\"maps\":{\"snes\":{\"a\":\"bottom\",\"b\":\"bottom\"}}}");
        Assert.True(Store.Get("snes")!.IsDefault);
    }

    [Fact]
    public void Unknown_systems_buttons_and_words_are_ignored_safely()
    {
        Directory.CreateDirectory(Games.ConfigDir);
        File.WriteAllText(
            Games.ControllerMapFile,
            "{\"maps\":{\"genesis\":{\"a\":\"top\"},\"nes\":{\"a\":\"left\",\"b\":\"bottom\",\"turbo\":\"top\",\"start\":\"zzz\",\"select\":7},\"snes\":\"x\"}}");
        var nes = Store.Get("nes")!;
        Assert.Equal("left", nes.PositionOf("a"));
        Assert.Equal("bottom", nes.PositionOf("b"));
        Assert.Equal("start", nes.PositionOf("start"));
        Assert.Equal("back", nes.PositionOf("select"));
        Assert.Null(nes.PositionOf("turbo"));
        Assert.True(Store.Get("snes")!.IsDefault);
        Assert.Null(Store.Get("genesis"));
        Assert.Equal(["nes"], Store.LoadAll().Keys);
    }

    [Fact]
    public void The_file_is_private_to_the_launcher_user()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var map = new ControllerMap(Snes);
        map.Set("a", "top");
        Store.Save(map);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Games.ControllerMapFile));
    }
}

public class ControllerRemapTests : PlayerTestBase
{
    private static GameEntry Game(string system, string core) => new("T", system, system, core, "/x/t.sfc");

    private ControllerMapStore SaveMap(string system, params (string Button, string Place)[] sets)
    {
        var store = new ControllerMapStore(Games);
        var map = new ControllerMap(ControllerPads.For(system)!);
        foreach (var (button, place) in sets)
        {
            map.Set(button, place);
        }

        store.Save(map);
        return store;
    }

    private string Rmp(string library) => Path.Combine(Games.RunDir, "remaps", library, library + ".rmp");

    [Fact]
    public void The_standard_layout_writes_no_remap_and_clears_an_old_one()
    {
        var stale = Rmp("Snes9x");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        File.WriteAllText(stale, "old");
        RetroArchConfig.Write(Games, Apps, null, Game("snes", "snes9x_libretro.so"), new ControllerMapStore(Games));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "remaps")));
        Assert.True(File.Exists(Games.ConfigFile));
    }

    [Fact]
    public void A_swapped_SNES_A_and_B_is_this_exact_file()
    {
        var store = SaveMap("snes", ("a", "bottom"));
        RetroArchConfig.Write(Games, Apps, null, Game("snes", "snes9x_libretro.so"), store);
        Assert.Equal(
            "input_libretro_device_p1 = \"1\"\n"
            + "input_remap_port_p1 = \"0\"\n"
            + "input_player1_btn_b = \"8\"\n"
            + "input_player1_btn_y = \"1\"\n"
            + "input_player1_btn_select = \"2\"\n"
            + "input_player1_btn_start = \"3\"\n"
            + "input_player1_btn_up = \"4\"\n"
            + "input_player1_btn_down = \"5\"\n"
            + "input_player1_btn_left = \"6\"\n"
            + "input_player1_btn_right = \"7\"\n"
            + "input_player1_btn_a = \"0\"\n"
            + "input_player1_btn_x = \"9\"\n"
            + "input_player1_btn_l = \"10\"\n"
            + "input_player1_btn_r = \"11\"\n"
            + "input_player1_btn_l2 = \"12\"\n"
            + "input_player1_btn_r2 = \"13\"\n"
            + "input_player1_btn_l3 = \"14\"\n"
            + "input_player1_btn_r3 = \"15\"\n",
            File.ReadAllText(Rmp("Snes9x")));
    }

    [Fact]
    public void A_button_on_a_free_place_empties_the_place_it_left_and_feeds_the_new_one()
    {
        var store = SaveMap("snes", ("a", "lt"));
        RetroArchConfig.Write(Games, Apps, null, Game("snes", "snes9x_libretro.so"), store);
        var rmp = File.ReadAllText(Rmp("Snes9x"));
        Assert.Contains("input_player1_btn_a = \"-1\"\n", rmp);
        Assert.Contains("input_player1_btn_l2 = \"8\"\n", rmp);
        Assert.Contains("input_player1_btn_b = \"0\"\n", rmp);
        Assert.Contains("input_player1_btn_r2 = \"13\"\n", rmp);
        Assert.Contains("input_player1_btn_up = \"4\"\n", rmp);
        Assert.Contains("input_player1_btn_right = \"7\"\n", rmp);
    }

    [Fact]
    public void NES_uses_the_FCEUmm_path()
    {
        var store = SaveMap("nes", ("a", "bottom"));
        RetroArchConfig.Write(Games, Apps, null, Game("nes", "fceumm_libretro.so"), store);
        Assert.True(File.Exists(Rmp("FCEUmm")));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "remaps", "Snes9x")));
        var rmp = File.ReadAllText(Rmp("FCEUmm"));
        Assert.Contains("input_player1_btn_b = \"8\"\n", rmp);
        Assert.Contains("input_player1_btn_a = \"0\"\n", rmp);
    }

    [Fact]
    public void An_unknown_core_or_an_unknown_system_gets_no_remap()
    {
        var store = SaveMap("snes", ("a", "bottom"));
        RetroArchConfig.Write(Games, Apps, null, Game("snes", "other_libretro.so"), store);
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "remaps")));
        RetroArchConfig.Write(Games, Apps, null, Game("genesis", "snes9x_libretro.so"), store);
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "remaps")));
        RetroArchConfig.Write(Games, Apps);
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "remaps")));
    }

    [Fact]
    public void An_earlier_games_remap_never_leaks_into_the_next_game()
    {
        var store = SaveMap("snes", ("a", "bottom"));
        RetroArchConfig.Write(Games, Apps, null, Game("snes", "snes9x_libretro.so"), store);
        Assert.True(File.Exists(Rmp("Snes9x")));
        RetroArchConfig.Write(Games, Apps, null, Game("nes", "fceumm_libretro.so"), store);
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "remaps")));
    }

    [Fact]
    public async Task A_game_start_writes_the_remap_for_its_system()
    {
        var store = SaveMap("nes", ("a", "bottom"));
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true, padMaps: store);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Assert.True(File.Exists(Rmp("FCEUmm")));
        player.Dispose();
    }

    [Fact]
    public void The_config_has_the_four_remap_lines_and_everything_else_is_as_before()
    {
        var cfg = RetroArchConfig.Build(Apps, null, Games);
        Assert.Contains("input_remapping_directory = \"" + Path.Combine(Games.RunDir, "remaps") + "\"\n", cfg);
        Assert.Contains("auto_remaps_enable = \"true\"\n", cfg);
        Assert.Contains("remap_save_on_exit = \"false\"\n", cfg);
        Assert.Contains("input_remap_sort_by_controller_enable = \"false\"\n", cfg);
        Assert.Contains("video_vsync = \"false\"\n", cfg);
        Assert.Contains("audio_latency = \"96\"\n", cfg);
        Assert.Contains("video_driver = \"gl\"\n", cfg);
        foreach (var line in new[] { "input_menu_toggle_gamepad_combo = \"0\"", "input_menu_toggle = \"nul\"", "input_enable_hotkey = \"f15\"", "config_save_on_exit = \"false\"", "input_enable_hotkey_btn = \"nul\"" })
        {
            Assert.Contains(line + "\n", cfg);
        }
    }
}

/// <summary>The page's model: the spots, the keys, the wait and the capture.</summary>
public class ControllerMapViewModelTests : PlayerTestBase
{
    private ControllerMapViewModel Open(string? system = null, bool pad = true)
    {
        var vm = new ControllerMapViewModel(TestCatalog.Build().Find("games")!.GameSystems, new ControllerMapStore(Games), system);
        vm.SetPadReady(pad);
        return vm;
    }

    private static void Go(ControllerMapViewModel vm, params NavCommand[] commands)
    {
        foreach (var c in commands)
        {
            vm.Handle(c);
        }
    }

    [Fact]
    public void It_starts_on_the_system_filtered_in_Retro_Games_else_the_first()
    {
        Assert.Equal(["NES", "SNES"], Open().Pads.Select(p => p.Name));
        Assert.Equal("nes", Open().Pad!.SystemId);
        Assert.Equal("snes", Open("snes").Pad!.SystemId);
        Assert.Equal("nes", Open("genesis").Pad!.SystemId);
    }

    [Fact]
    public void The_lines_say_where_each_spot_reads_from()
    {
        var vm = Open("snes");
        Assert.Equal(
            ["L: left bumper (LB)", "R: right bumper (RB)", "Select: Back/View button", "Start: Start/Menu button", "Y: left button (Xbox X)", "X: top button (Xbox Y)", "B: bottom button (Xbox A)", "A: right button (Xbox B)"],
            vm.Lines.Select(l => l.Text));
        Assert.Equal(["Select: Back/View button", "Start: Start/Menu button", "B: bottom button (Xbox A)", "A: right button (Xbox B)"], Open("nes").Lines.Select(l => l.Text));
    }

    [Fact]
    public void The_nes_pad_is_entered_at_B_as_in_0_6_31()
    {
        var vm = Open("nes");
        Go(vm, NavCommand.Down);
        Assert.Equal("b", vm.SpotId);
    }

    // The arrows that walk from one spot to another, found by a breadth first search over the model's own neighbours.
    internal static List<NavCommand>? PathTo(SystemPad pad, string from, string to)
    {
        var dirs = new[] { NavCommand.Left, NavCommand.Right, NavCommand.Up, NavCommand.Down };
        var seen = new HashSet<string> { from };
        var queue = new Queue<(string Id, List<NavCommand> Path)>();
        queue.Enqueue((from, []));
        while (queue.Count > 0)
        {
            var (id, path) = queue.Dequeue();
            if (id == to)
            {
                return path;
            }

            foreach (var d in dirs)
            {
                if (ControllerMapViewModel.Neighbor(pad, id, d) is { } next && seen.Add(next.Id))
                {
                    queue.Enqueue((next.Id, [.. path, d]));
                }
            }
        }

        return null;
    }

    [Fact]
    public void Arrows_reach_every_spot_the_chips_and_Reset_on_both_pads()
    {
        foreach (var pad in ControllerPads.All)
        {
            var vm = Open(pad.SystemId);
            Go(vm, NavCommand.Down);
            var first = vm.SpotId!;
            foreach (var spot in pad.Buttons)
            {
                Assert.NotNull(PathTo(pad, first, spot.Id));
                Assert.NotNull(PathTo(pad, spot.Id, first));
            }

            // Walk the model itself over every spot with the keys.
            foreach (var spot in pad.Buttons)
            {
                foreach (var d in PathTo(pad, vm.SpotId!, spot.Id)!)
                {
                    vm.Handle(d);
                }

                Assert.Equal(spot.Id, vm.SpotId);
            }

            // Nothing below the lowest spot: Down is Reset, Up comes back; Up from the top spot is the chips.
            for (var i = 0; i < 8; i++)
            {
                vm.Handle(NavCommand.Down);
            }

            Assert.Equal(MapFocusKind.Reset, vm.Focus);
            vm.Handle(NavCommand.Up);
            Assert.Equal(MapFocusKind.Spot, vm.Focus);
            for (var i = 0; i < 8; i++)
            {
                vm.Handle(NavCommand.Up);
            }

            Assert.Equal(MapFocusKind.Chip, vm.Focus);
            Assert.Equal(pad.SystemId, vm.Pad!.SystemId);
        }
    }

    [Fact]
    public void Left_and_Right_move_between_the_chips_and_Enter_picks_one()
    {
        var vm = Open();
        Go(vm, NavCommand.Right);
        Assert.Equal(1, vm.ChipIndex);
        Assert.Equal(0, vm.SelectedIndex);
        Go(vm, NavCommand.Select);
        Assert.Equal("snes", vm.Pad!.SystemId);
        Go(vm, NavCommand.Right, NavCommand.Right);
        Assert.Equal(1, vm.ChipIndex);
        Go(vm, NavCommand.Left, NavCommand.Left);
        Assert.Equal(0, vm.ChipIndex);
        Assert.Equal("Reset SNES", vm.ResetText);
    }

    [Fact]
    public void Enter_on_a_spot_waits_and_says_what_to_press()
    {
        var vm = Open("snes");
        Go(vm, NavCommand.Down);
        var id = vm.SpotId!;
        Go(vm, NavCommand.Select);
        Assert.Equal(id, vm.Waiting);
        Assert.True(vm.Capturing);
        Assert.Equal("Press the button on your controller for SNES " + vm.Pad!.Find(id)!.Label + ". Back on the remote cancels.", vm.Message);
        // Other keys do nothing while it waits, and the prompt stays.
        Assert.True(vm.Handle(NavCommand.Down));
        Assert.True(vm.Handle(NavCommand.Select));
        Assert.Equal(id, vm.Waiting);
        Assert.Contains("Press the button", vm.Message);
    }

    private static void Pick(ControllerMapViewModel vm, string button)
    {
        vm.ClickSpot(button);
    }

    [Fact]
    public void A_pad_button_sets_the_spot_swaps_and_is_saved_with_the_focus_kept()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        Assert.True(vm.TryCapture(0, null));
        Assert.Null(vm.Waiting);
        Assert.Equal("SNES A is now your bottom button (Xbox A).", vm.Message);
        Assert.Equal("a", vm.SpotId);
        Assert.Equal(MapFocusKind.Spot, vm.Focus);
        Assert.Equal("A: bottom button (Xbox A)", vm.Lines.First(l => l.ButtonId == "a").Text);
        Assert.Equal("B: right button (Xbox B)", vm.Lines.First(l => l.ButtonId == "b").Text);
        var saved = new ControllerMapStore(Games).Get("snes")!;
        Assert.Equal("bottom", saved.PositionOf("a"));
        Assert.Equal("right", saved.PositionOf("b"));
        // The next press is the launcher's again.
        Assert.False(vm.TryCapture(1, null));
    }

    [Fact]
    public void Every_place_of_the_controller_can_be_taken()
    {
        string[] places = ["bottom", "right", "left", "top", "lb", "rb", "lt", "rt", "back", "start", "l3", "r3"];
        for (var index = 0; index < 12; index++)
        {
            var vm = Open("nes");
            Pick(vm, "start");
            Assert.True(vm.TryCapture(index, null));
            Assert.Equal(places[index], new ControllerMapStore(Games).Get("nes")!.PositionOf("start"));
            new ControllerMapStore(Games).Save(new ControllerMap(ControllerPads.Nes));
        }
    }

    [Fact]
    public void The_dpad_is_swallowed_but_does_nothing_and_Guide_is_not_taken()
    {
        var vm = Open("snes");
        Pick(vm, "x");
        foreach (var dpad in new[] { 12, 13, 14, 15 })
        {
            Assert.True(vm.TryCapture(dpad, null));
            Assert.Equal("x", vm.Waiting);
        }

        Assert.False(vm.TryCapture(16, null));
        Assert.Equal("x", vm.Waiting);
        Assert.True(new ControllerMapStore(Games).Get("snes")!.IsDefault);
    }

    [Fact]
    public void Back_cancels_the_wait_and_timeout_says_nothing_pressed()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Null(vm.Waiting);
        Assert.Equal(ControllerMapViewModel.CancelledText, vm.Message);
        Assert.False(vm.TryCapture(0, null));

        Pick(vm, "a");
        vm.TimeOut();
        Assert.Null(vm.Waiting);
        Assert.Equal("Nothing pressed.", vm.Message);
        Assert.True(new ControllerMapStore(Games).Get("snes")!.IsDefault);

        // Back when not waiting is the launcher's (it returns to Retro Games).
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public void Without_a_controller_Enter_says_connect_one_and_the_remote_still_moves_and_Reset_works()
    {
        var vm = Open("snes", pad: false);
        Go(vm, NavCommand.Down, NavCommand.Select);
        Assert.Null(vm.Waiting);
        Assert.False(vm.Capturing);
        Assert.Equal("Connect a controller to set buttons.", vm.Message);
        Go(vm, NavCommand.Right);
        Assert.Null(vm.Message);
        vm.ClickReset();
        Assert.Equal("SNES is back to the standard layout.", vm.Message);
    }

    [Fact]
    public void A_controller_that_goes_away_ends_the_wait()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        vm.SetPadReady(false);
        Assert.Null(vm.Waiting);
        Assert.Equal(ControllerMapViewModel.ConnectText, vm.Message);
    }

    [Fact]
    public void Reset_restores_the_standard_layout_at_once_for_the_selected_system_only()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        vm.TryCapture(0, null);
        vm.ClickChip(0);
        Pick(vm, "a");
        vm.TryCapture(0, null);
        Assert.Equal("nes", vm.Pad!.SystemId);
        vm.ClickReset();
        Assert.Equal("NES is back to the standard layout.", vm.Message);
        Assert.Equal(MapFocusKind.Reset, vm.Focus);
        Assert.True(new ControllerMapStore(Games).Get("nes")!.IsDefault);
        Assert.False(new ControllerMapStore(Games).Get("snes")!.IsDefault);
        Assert.True(vm.Map!.IsDefault);

        // The same with the keys: Down to Reset, Enter.
        vm.ClickChip(1);
        Go(vm, NavCommand.Down);
        for (var i = 0; i < 6; i++)
        {
            vm.Handle(NavCommand.Down);
        }

        Go(vm, NavCommand.Select);
        Assert.Equal("SNES is back to the standard layout.", vm.Message);
        Assert.True(new ControllerMapStore(Games).Get("snes")!.IsDefault);
    }

    [Fact]
    public void Closing_the_page_lets_go_of_a_wait()
    {
        var vm = Open("snes");
        var ended = false;
        vm.WaitChanged += w => ended |= !w;
        Pick(vm, "a");
        vm.Close();
        Assert.False(vm.Capturing);
        Assert.True(ended);
        Assert.False(vm.TryCapture(1, null));
    }
}

/// <summary>The bar's gear chip and the real page, through the layout with its keys and controller buttons.</summary>
public class ControllerMapScreenTests : PlayerTestBase, IDisposable
{
    private sealed class Host : TestContext
    {
    }

    private const string PadId = "Xbox Controller (STANDARD GAMEPAD Vendor: 045e Product: 02e0)";

    private readonly Host _ctx = new();
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private FakeNavigationManager _fake = null!;
    private MockFolderClient _client = null!;
    private readonly FolderPaths _folderPaths;

    public ControllerMapScreenTests()
    {
        _folderPaths = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    void IDisposable.Dispose()
    {
        _ctx.Dispose();
        base.Dispose();
    }

    private IRenderedComponent<MainLayout> Render<T>(string path, bool padConnected = true, TimeSpan? wait = null)
        where T : IComponent
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        if (padConnected)
        {
            _ctx.JSInterop.Setup<bool>("couchboxInput.padReady").SetResult(true);
        }

        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(Tmp.FullName, "home"));
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        _client = new MockFolderClient(new FolderItem("games", "games", FolderTypes.Smb, FolderAccess.ReadOnly, "ROMs", FolderState.Online, null, true));
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(_session);
        _ctx.Services.AddSingleton(Player);
        _ctx.Services.AddSingleton(new GameLibrary(_client, _folderPaths, Games, () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { }));
        _ctx.Services.AddSingleton(new ControllerMapStore(Games));
        if (wait is { } w)
        {
            _ctx.Services.AddSingleton(new ControllerWaitOptions(w));
        }

        _nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        _fake = _ctx.Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        var layout = _ctx.RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<T>(0);
            b.CloseComponent();
        })));
        _nav.SyncFromPath(path);
        return layout;
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static Task Pad(IRenderedComponent<MainLayout> layout, int index) =>
        layout.InvokeAsync(() => layout.Instance.OnPadButton(index, PadId));

    private static async Task Until(IRenderedComponent<MainLayout> layout, Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++)
        {
            await Task.Delay(10);
            layout.Render();
        }

        Assert.True(done());
    }

    private void LocalGames()
    {
        Directory.CreateDirectory(Games.LocalGamesDir);
        File.WriteAllText(Path.Combine(Games.LocalGamesDir, "Alpha.smc"), "x");
        File.WriteAllText(Path.Combine(Games.LocalGamesDir, "Beta.nes"), "x");
    }

    private async Task<(IRenderedComponent<MainLayout> Layout, GamesViewModel Vm)> GamesPage()
    {
        LocalGames();
        var layout = Render<Games>("/games");
        await Until(layout, () => _nav.Page is GamesViewModel { Scanning: false });
        layout.Render();
        return (layout, (GamesViewModel)_nav.Page!);
    }

    private async Task<(IRenderedComponent<MainLayout> Layout, ControllerMapViewModel Vm)> MapPage(string? system = null, bool padConnected = true, TimeSpan? wait = null)
    {
        _ = system;
        var layout = Render<GamesControllerMap>("/games/controller-map", padConnected, wait);
        var vm = (ControllerMapViewModel)_nav.Page!;
        if (padConnected)
        {
            await Until(layout, () => vm.PadReady);
        }

        return (layout, vm);
    }

    private static string Chips(IRenderedComponent<MainLayout> layout) =>
        string.Join("|", layout.FindAll(".games-chip").Select(c => c.TextContent.Trim()));

    // ---- the gear in the bar ----

    [Fact]
    public async Task The_gear_chip_sits_right_after_the_system_chips_and_before_View()
    {
        var (layout, vm) = await GamesPage();
        Assert.Equal("Search|All|NES|SNES|Controls|View: Tiles|ROMs folder|Games library", Chips(layout));
        Assert.Equal(["search", "all", "nes", "snes", "controller-map", "view", "roms-folder", "games-library"], vm.Bar.Select(b => b.Id));
        var gear = layout.FindAll(".games-chip")[4];
        Assert.Equal("Controller map", gear.GetAttribute("aria-label"));
        Assert.NotEmpty(gear.QuerySelectorAll("svg"));
        Assert.Equal("Controls", gear.TextContent.Trim());
        Assert.Null(gear.GetAttribute("aria-pressed"));
    }

    [Fact]
    public async Task The_keys_reach_the_gear_and_Enter_opens_the_map_with_no_pin()
    {
        var (layout, _) = await GamesPage();
        Assert.False(_session.IsUnlocked);
        await Key(layout, "ArrowUp");
        for (var i = 0; i < 4; i++)
        {
            await Key(layout, "ArrowRight");
        }

        Assert.Equal("Controls", layout.Find(".games-chip.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.EndsWith("/games/controller-map", _fake.Uri);
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.False(_nav.NeedsPin);
        Assert.Empty(layout.FindAll(".pin-pad"));
    }

    [Fact]
    public async Task The_pad_reaches_the_gear_with_the_dpad_and_A()
    {
        var (layout, _) = await GamesPage();
        await Pad(layout, 12);
        for (var i = 0; i < 4; i++)
        {
            await Pad(layout, 15);
        }

        Assert.Equal("Controls", layout.Find(".games-chip.focused").TextContent.Trim());
        await Pad(layout, 0);
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.False(_nav.NeedsPin);
    }

    [Fact]
    public async Task The_mouse_opens_the_map_and_it_starts_on_the_filtered_system()
    {
        var (layout, vm) = await GamesPage();
        await layout.FindAll(".games-chip").First(c => c.TextContent.Trim() == "SNES").ClickAsync(new MouseEventArgs());
        Assert.Equal("snes", vm.SystemFilter);
        await layout.FindAll(".games-chip").First(c => c.TextContent.Trim() == "Controls").ClickAsync(new MouseEventArgs());
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.False(_nav.NeedsPin);
        Assert.Equal("snes", _nav.TakeControllerMapSystem());
        Assert.Null(_nav.TakeControllerMapSystem());
    }

    [Fact]
    public async Task The_gear_is_not_a_filter()
    {
        var (_, vm) = await GamesPage();
        vm.Handle(NavCommand.Up);
        for (var i = 0; i < 4; i++)
        {
            vm.Handle(NavCommand.Right);
        }

        var asked = 0;
        vm.ControllerMapRequested += () => asked++;
        vm.Handle(NavCommand.Select);
        Assert.Equal(1, asked);
        Assert.Null(vm.SystemFilter);
        Assert.False(vm.Filtered);
    }

    // ---- leaving ----

    [Fact]
    public void Back_and_Esc_return_to_Retro_Games_with_the_gear_focused_and_Home_goes_Home_even_locked()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.Go(LauncherScreen.ControllerMap);
        Assert.Equal("/games/controller-map", nav.Path);
        Assert.False(nav.NeedsPin);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal("/games", nav.Path);
        Assert.Equal(GamesViewModel.ControllerMapId, nav.TakeGamesReturnEntry());

        nav.Go(LauncherScreen.ControllerMap);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Null(nav.TakeGamesReturnEntry());

        nav.SyncFromPath("/games/controller-map");
        Assert.Equal(LauncherScreen.ControllerMap, nav.Screen);
        Assert.False(nav.NeedsPin);
    }

    [Fact]
    public async Task Back_from_the_page_by_Esc_lands_on_Retro_Games_and_the_gear_is_highlighted()
    {
        LocalGames();
        var layout = Render<GamesControllerMap>("/games/controller-map");
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Games, _nav.Screen);
        Assert.Equal("/games", _nav.Path);

        // The Games page that opens next takes the entry and the scan puts the highlight on it.
        var vm = new GamesViewModel(new GameLibrary(_client, _folderPaths, Games, () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { }), Player);
        vm.FocusEntry(_nav.TakeGamesReturnEntry()!);
        await vm.ScanAsync();
        Assert.True(vm.InBar);
        Assert.Equal(GamesViewModel.ControllerMapId, vm.Bar[vm.BarIndex].Id);
    }

    // ---- the page ----

    [Fact]
    public async Task The_page_has_chips_a_picture_spots_lines_and_Reset_for_each_system()
    {
        var (layout, vm) = await MapPage();
        Assert.Equal("NES|SNES", Chips(layout));
        Assert.Equal(4, layout.FindAll(".pad-spot").Count);
        Assert.Equal(4, layout.FindAll(".map-line").Count);
        Assert.NotEmpty(layout.FindAll("svg.map-picture"));
        Assert.Equal("Reset NES", layout.Find(".map-reset").TextContent.Trim());
        await layout.FindAll(".games-chip")[1].ClickAsync(new MouseEventArgs());
        Assert.Equal(8, layout.FindAll(".pad-spot").Count);
        Assert.Equal("Reset SNES", layout.Find(".map-reset").TextContent.Trim());
        Assert.Contains("A: right button (Xbox B)", layout.Markup);
        Assert.Equal("snes", vm.Pad!.SystemId);
    }

    [Fact]
    public async Task The_picture_is_the_approved_art_file_with_the_defs_and_spots_on_top()
    {
        var (layout, _) = await MapPage();
        AssertPicture(layout, "img/pads/nes.svg", "-10.5 15.1 2654.5 1260.8", "nes-glow");
        await layout.FindAll(".games-chip")[1].ClickAsync(new MouseEventArgs());
        AssertPicture(layout, "img/pads/snes.svg", "-48 -48 2360 1076", "snes-glow", "snes-silClip");
    }

    private static void AssertPicture(IRenderedComponent<MainLayout> layout, string url, string box, params string[] defs)
    {
        var svg = layout.Find("svg.map-picture");
        Assert.Equal(box, svg.GetAttribute("viewBox"));
        var image = svg.QuerySelector("image")!;
        Assert.Equal(url, image.GetAttribute("href"));
        var parts = box.Split(' ');
        Assert.Equal(parts[0], image.GetAttribute("x"));
        Assert.Equal(parts[1], image.GetAttribute("y"));
        Assert.Equal(parts[2], image.GetAttribute("width"));
        Assert.Equal(parts[3], image.GetAttribute("height"));
        foreach (var id in defs)
        {
            Assert.NotNull(svg.QuerySelector("defs #" + id));
        }
    }

    [Fact]
    public async Task A_focused_spot_shows_the_focus_art_and_the_others_do_not()
    {
        var (layout, vm) = await MapPage();
        Assert.DoesNotContain("#8eb6ff", layout.Find("svg.map-picture").InnerHtml);
        await Key(layout, "ArrowDown");
        var focused = layout.Find(".pad-spot.focused");
        Assert.Contains("stroke=\"#8eb6ff\"", focused.InnerHtml);
        foreach (var other in layout.FindAll(".pad-spot").Where(g => !g.ClassList.Contains("focused")))
        {
            Assert.DoesNotContain("#8eb6ff", other.InnerHtml);
        }

        vm.ClickSpot("a");
        Assert.NotEmpty(layout.FindAll(".pad-spot.waiting"));
        Assert.Contains("stroke=\"#8eb6ff\"", layout.Find(".pad-spot.waiting").InnerHtml);
    }

    [Fact]
    public async Task The_snes_shoulder_spots_carry_their_clip()
    {
        var (layout, _) = await MapPage();
        await layout.FindAll(".games-chip")[1].ClickAsync(new MouseEventArgs());
        Assert.Equal("url(#snes-silClip)", layout.FindAll(".pad-spot").First(g => g.GetAttribute("aria-label") == "SNES L").GetAttribute("clip-path"));
        Assert.Null(layout.FindAll(".pad-spot").First(g => g.GetAttribute("aria-label") == "SNES A").GetAttribute("clip-path"));
    }

    [Fact]
    public void Every_spot_centre_is_inside_its_view_box_and_the_art_files_are_safe()
    {
        foreach (var pad in ControllerPads.All)
        {
            var v = pad.ViewBox.Split(' ').Select(t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            foreach (var b in pad.Buttons)
            {
                Assert.InRange(b.X, v[0], v[0] + v[2]);
                Assert.InRange(b.Y, v[1], v[1] + v[3]);
            }

            var file = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot", pad.ArtUrl);
            Assert.True(File.Exists(file), file);
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("nintendo", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("<script", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch("(?i)(href|src)\\s*=\\s*[\"']https?:", text);
            Assert.DoesNotMatch("(?i)url\\(\\s*[\"']?https?:", text);
            Assert.DoesNotContain("Narrow", text);
            foreach (var b in pad.Buttons)
            {
                // The image ships Liberation Sans (not Narrow): labels that need another face are outlines, not text.
                Assert.DoesNotContain("Narrow", b.Art);
                Assert.DoesNotContain("Narrow", b.FocusArt);
            }
        }
    }

    [Fact]
    public async Task Arrows_and_Enter_set_a_button_from_the_pad_and_the_press_does_not_navigate()
    {
        var (layout, vm) = await MapPage();
        // Chip row: Right then Enter picks SNES, Down enters the picture.
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        Assert.Equal("snes", vm.Pad!.SystemId);
        await Key(layout, "ArrowDown");
        Assert.NotEmpty(layout.FindAll(".pad-spot.focused"));
        foreach (var d in ControllerMapViewModelTests.PathTo(vm.Pad!, vm.SpotId!, "a")!)
        {
            await Key(layout, d == NavCommand.Left ? "ArrowLeft" : d == NavCommand.Right ? "ArrowRight" : d == NavCommand.Up ? "ArrowUp" : "ArrowDown");
        }

        Assert.Equal("a", vm.SpotId);
        await Key(layout, "Enter");
        Assert.Equal("a", vm.Waiting);
        Assert.Contains("Press the button on your controller for SNES A. Back on the remote cancels.", layout.Markup);

        await Pad(layout, 0);
        Assert.Equal("SNES A is now your bottom button (Xbox A).", layout.Find(".settings-status").TextContent.Trim());
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.Equal("a", vm.SpotId);
        Assert.NotEmpty(layout.FindAll(".pad-spot.focused"));
        Assert.Equal("bottom", new ControllerMapStore(Games).Get("snes")!.PositionOf("a"));
    }

    [Fact]
    public async Task Pad_B_is_taken_while_waiting_and_does_not_go_Back_and_Start_does_not_open_Settings()
    {
        var (layout, vm) = await MapPage();
        vm.ClickSpot("a");
        Assert.True(vm.Capturing);
        await Pad(layout, 1);
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.Equal("NES A is now your right button (Xbox B).", vm.Message);

        vm.ClickSpot("start");
        await Pad(layout, 9);
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.Equal("bottom", vm.Map!.PositionOf("b"));
        Assert.Equal("start", vm.Map.PositionOf("start"));

        // Pad A while waiting does not re-open the wait.
        vm.ClickSpot("select");
        await Pad(layout, 0);
        Assert.False(vm.Capturing);
        Assert.Equal("bottom", vm.Map.PositionOf("select"));
        Assert.Equal("back", vm.Map.PositionOf("b"));
    }

    [Fact]
    public async Task The_dpad_and_the_stick_do_not_move_things_while_waiting_and_Guide_still_goes_Home()
    {
        var (layout, vm) = await MapPage();
        vm.ClickSpot("a");
        var at = vm.SpotId;
        await Pad(layout, 14);
        await layout.InvokeAsync(() => layout.Instance.OnPadStick(1, 0));
        Assert.Equal(at, vm.SpotId);
        Assert.True(vm.Capturing);

        await Pad(layout, 16);
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
        Assert.False(vm.Capturing);
    }

    [Fact]
    public async Task Remote_Back_cancels_the_wait_and_the_page_stays_then_Back_leaves()
    {
        var (layout, vm) = await MapPage();
        vm.ClickSpot("a");
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.False(vm.Capturing);
        Assert.Equal("Cancelled.", layout.Find(".settings-status").TextContent.Trim());
        await Key(layout, "BrowserBack");
        Assert.Equal(LauncherScreen.Games, _nav.Screen);
    }

    [Fact]
    public async Task Home_goes_Home_while_waiting()
    {
        var (layout, vm) = await MapPage();
        vm.ClickSpot("a");
        await Key(layout, "BrowserHome");
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
        Assert.False(vm.Capturing);
    }

    [Fact]
    public async Task Ten_seconds_with_nothing_pressed_cancels()
    {
        var (layout, vm) = await MapPage(wait: TimeSpan.FromMilliseconds(80));
        vm.ClickSpot("a");
        Assert.True(vm.Capturing);
        await Until(layout, () => !vm.Capturing);
        Assert.Equal("Nothing pressed.", vm.Message);
        layout.Render();
        Assert.Equal("Nothing pressed.", layout.Find(".settings-status").TextContent.Trim());
        Assert.True(vm.Map!.IsDefault);
    }

    [Fact]
    public async Task A_press_stops_the_clock()
    {
        var (layout, vm) = await MapPage(wait: TimeSpan.FromMilliseconds(120));
        vm.ClickSpot("a");
        await Pad(layout, 0);
        await Task.Delay(300);
        Assert.StartsWith("NES A is now", vm.Message);
    }

    [Fact]
    public async Task With_no_controller_Enter_says_connect_one_and_Reset_still_works()
    {
        var (layout, vm) = await MapPage(padConnected: false);
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.False(vm.Capturing);
        Assert.Equal("Connect a controller to set buttons.", layout.Find(".settings-status").TextContent.Trim());
        await Key(layout, "ArrowRight");
        Assert.Equal(MapFocusKind.Spot, vm.Focus);
        for (var i = 0; i < 6; i++)
        {
            await Key(layout, "ArrowDown");
        }

        Assert.Equal(MapFocusKind.Reset, vm.Focus);
        await Key(layout, "Enter");
        Assert.Equal("NES is back to the standard layout.", layout.Find(".settings-status").TextContent.Trim());
    }

    [Fact]
    public async Task The_mouse_picks_a_spot_a_chip_and_Reset()
    {
        var (layout, vm) = await MapPage();
        await layout.FindAll(".games-chip")[1].ClickAsync(new MouseEventArgs());
        await layout.FindAll(".pad-spot").First(s => s.GetAttribute("aria-label") == "SNES Y").ClickAsync(new MouseEventArgs());
        Assert.Equal("y", vm.Waiting);
        await Pad(layout, 3);
        Assert.Equal("SNES Y is now your top button (Xbox Y).", vm.Message);
        Assert.Equal("y", vm.SpotId);
        Assert.Equal("top", vm.Map!.PositionOf("y"));
        Assert.Equal("left", vm.Map.PositionOf("x"));
        await layout.Find(".map-reset").ClickAsync(new MouseEventArgs());
        Assert.Equal("SNES is back to the standard layout.", vm.Message);
        layout.Render();
        Assert.Equal("SNES is back to the standard layout.", layout.Find(".settings-status").TextContent.Trim());
        Assert.True(vm.Map.IsDefault);
    }

    [Fact]
    public async Task Leaving_the_page_lets_go_of_the_capture_and_the_launchers_own_map_is_untouched()
    {
        var (layout, vm) = await MapPage();
        vm.ClickSpot("a");
        Assert.True(_nav.Page is IPadCapture { Capturing: true });
        _ctx.DisposeComponents();
        Assert.False(vm.Capturing);
        Assert.Null(_nav.Page);

        // The launcher's own pad buttons still do what Settings > Controls says.
        Assert.Equal(NavCommand.Select, GamepadMap.FromButton(0, PadId, new ControlsMap()));
        Assert.Equal(NavCommand.Back, GamepadMap.FromButton(1, PadId, new ControlsMap()));
        Assert.Equal(NavCommand.OpenSettings, GamepadMap.FromButton(9, PadId, new ControlsMap()));
        Assert.Equal(NavCommand.Home, GamepadMap.FromButton(16, PadId, new ControlsMap()));
    }
}
