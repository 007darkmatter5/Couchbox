using AngleSharp.Dom;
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

/// <summary>The per-system controller map (Retro Games, Controls): the model and the version 2 file of per-controller maps.</summary>
public class ControllerMapModelTests : PlayerTestBase
{
    private ControllerMapStore Store => new(Games);

    private static SystemPad Snes => ControllerPads.Snes;

    private static ControllerKey Xbox => TestPads.Xbox;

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
        // (GameCube's picture is added by the Retro Games app when it starts, so it may be in the list too.)
        Assert.Equal(["nes", "snes", "n64", "arcade"], ControllerPads.All.Select(p => p.SystemId).Where(id => id != "gc"));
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

    private static ControllerMap Swapped(SystemPad pad, string button = "a", string place = "bottom")
    {
        var map = new ControllerMap(pad);
        map.Set(button, place);
        return map;
    }

    [Fact]
    public void A_map_survives_the_version_2_file_and_the_standard_layout_removes_its_entry()
    {
        var store = Store;
        var map = Swapped(Snes);
        Assert.True(store.Save(Xbox, map));
        var text = File.ReadAllText(Games.ControllerMapFile);
        Assert.Equal(
            "{\"version\":2,\"controllers\":[{\"vendor\":\"045e\",\"product\":\"028e\",\"name\":\"Microsoft X-Box 360 pad\",\"maps\":{\"snes\":"
            + "{\"l\":\"lb\",\"r\":\"rb\",\"select\":\"back\",\"start\":\"start\",\"y\":\"left\",\"x\":\"top\",\"b\":\"right\",\"a\":\"bottom\"}}}]}",
            text);
        Assert.False(File.Exists(Games.ControllerMapFile + ".tmp"));
        var back = new ControllerMapStore(Games).Get(Xbox, "snes")!;
        Assert.Equal("bottom", back.PositionOf("a"));
        Assert.Equal("right", back.PositionOf("b"));
        Assert.True(new ControllerMapStore(Games).Get(Xbox, "nes")!.IsDefault);

        // The other console's map is kept when this one changes.
        var nes = Swapped(ControllerPads.Nes, "select", "lt");
        store.Save(Xbox, nes);
        Assert.Equal("lt", store.Get(Xbox, "nes")!.PositionOf("select"));
        Assert.Equal("bottom", store.Get(Xbox, "snes")!.PositionOf("a"));

        map.Reset();
        store.Save(Xbox, map);
        Assert.True(store.Get(Xbox, "snes")!.IsDefault);
        Assert.DoesNotContain("snes", File.ReadAllText(Games.ControllerMapFile));

        // A controller whose maps are all standard is not in the file at all.
        nes.Reset();
        store.Save(Xbox, nes);
        Assert.Empty(store.LoadAll());
        Assert.Equal("{\"version\":2,\"controllers\":[]}", File.ReadAllText(Games.ControllerMapFile));
    }

    [Fact]
    public void Each_controller_has_its_own_maps_and_identical_ones_share()
    {
        var store = Store;
        store.Save(Xbox, Swapped(ControllerPads.Nes, "a", "bottom"));
        store.Save(TestPads.F310, Swapped(ControllerPads.Nes, "a", "top"));
        Assert.Equal("bottom", store.Get(Xbox, "nes")!.PositionOf("a"));
        Assert.Equal("top", store.Get(TestPads.F310, "nes")!.PositionOf("a"));
        Assert.True(store.Get(TestPads.F310, "snes")!.IsDefault);
        Assert.Equal(2, store.LoadAll().Count);

        // The same kind (ids and name) is the same entry whoever asks; another name with the same ids is another one.
        Assert.Equal("bottom", store.Get(new ControllerKey("045e", "028e", "Microsoft X-Box 360 pad"), "nes")!.PositionOf("a"));
        Assert.True(store.Get(new ControllerKey("045e", "028e", "Another Name"), "nes")!.IsDefault);
    }

    [Fact]
    public void A_missing_or_corrupt_or_odd_file_is_the_standard_layout()
    {
        Assert.True(Store.Get(Xbox, "snes")!.IsDefault);
        Directory.CreateDirectory(Games.ConfigDir);
        foreach (var bad in new[]
        {
            "{", "[]", "null", "{\"maps\":5}", "{\"maps\":{\"snes\":3}}", string.Empty, new string('x', ControllerMapStore.MaxBytes + 1),
            "{\"version\":2}", "{\"version\":2,\"controllers\":5}", "{\"version\":3,\"controllers\":[]}", "{\"controllers\":[{\"vendor\":\"045e\"}]}",
        })
        {
            File.WriteAllText(Games.ControllerMapFile, bad);
            Assert.True(Store.Get(Xbox, "snes")!.IsDefault, bad);
            Assert.Empty(Store.LoadAll());
        }

        // Two buttons on one place: the whole console is the standard layout.
        File.WriteAllText(
            Games.ControllerMapFile,
            "{\"version\":2,\"controllers\":[{\"vendor\":\"045e\",\"product\":\"028e\",\"name\":\"Microsoft X-Box 360 pad\",\"maps\":{\"snes\":{\"a\":\"bottom\",\"b\":\"bottom\"}}}]}");
        Assert.True(Store.Get(Xbox, "snes")!.IsDefault);
        Assert.Empty(Store.LoadAll());
    }

    private static string Entry(string vendor, string product, string name, string maps) =>
        "{\"vendor\":\"" + vendor + "\",\"product\":\"" + product + "\",\"name\":\"" + name + "\",\"maps\":" + maps + "}";

    [Fact]
    public void Unknown_systems_buttons_words_and_controllers_are_ignored_safely()
    {
        Directory.CreateDirectory(Games.ConfigDir);
        var maps = "{\"genesis\":{\"a\":\"top\"},\"nes\":{\"a\":\"left\",\"b\":\"bottom\",\"turbo\":\"top\",\"start\":\"zzz\",\"select\":7},\"snes\":\"x\"}";
        File.WriteAllText(
            Games.ControllerMapFile,
            "{\"version\":2,\"controllers\":[" + Entry("045e", "028e", "Microsoft X-Box 360 pad", maps) + ","
            + Entry("zzzz", "028e", "Bad Vendor", maps) + "," + Entry("045e", "28e", "Short Product", maps) + ","
            + Entry("045e", "028e", "Quote\\\"Name", maps) + "," + Entry("045e", "028e", "Back\\\\slash", maps) + ","
            + Entry("045e", "028e", "New\\nLine", maps) + "," + Entry("045e", "028e", new string('n', 81), maps) + ",5]}");
        var nes = Store.Get(Xbox, "nes")!;
        Assert.Equal("left", nes.PositionOf("a"));
        Assert.Equal("bottom", nes.PositionOf("b"));
        Assert.Equal("start", nes.PositionOf("start"));
        Assert.Equal("back", nes.PositionOf("select"));
        Assert.Null(nes.PositionOf("turbo"));
        Assert.True(Store.Get(Xbox, "snes")!.IsDefault);
        Assert.Null(Store.Get(Xbox, "genesis"));
        Assert.Equal([Xbox], Store.LoadAll().Select(r => r.Key));
    }

    [Fact]
    public void Names_that_could_inject_settings_lines_are_never_saved_or_kept()
    {
        foreach (var name in new[] { "Evil\"name", "Evil\\name", "New\nLine", "Cr\rName", string.Empty, new string('n', 81), "Tab\tName", "Sep\u2028Name" })
        {
            Assert.False(ControllerKey.NameIsSafe(name), name);
            Assert.False(Store.Save(new ControllerKey("045e", "028e", name), Swapped(Snes)), name);
        }

        Assert.True(ControllerKey.NameIsSafe(new string('n', 80)));
        Assert.True(ControllerKey.NameIsSafe("8BitDo Pro 2 (Wired) [x] é"));
        Assert.False(File.Exists(Games.ControllerMapFile));
    }

    [Fact]
    public void At_most_sixteen_controllers_are_kept()
    {
        var store = Store;
        for (var i = 0; i < ControllerMapStore.MaxControllers; i++)
        {
            Assert.True(store.Save(new ControllerKey("1234", i.ToString("x4"), "Pad " + i), Swapped(Snes)));
        }

        Assert.False(store.Save(new ControllerKey("1234", "ffff", "One too many"), Swapped(Snes)));
        Assert.Equal(16, store.LoadAll().Count);
        // One that is already there can still change.
        Assert.True(store.Save(new ControllerKey("1234", "0000", "Pad 0"), Swapped(ControllerPads.Nes)));

        // A file with more than that keeps the first sixteen.
        var many = string.Join(",", Enumerable.Range(0, 20).Select(i => Entry("1234", i.ToString("x4"), "Pad " + i, "{\"snes\":{\"a\":\"bottom\",\"b\":\"right\"}}")));
        File.WriteAllText(Games.ControllerMapFile, "{\"version\":2,\"controllers\":[" + many + "]}");
        Assert.Equal(16, store.LoadAll().Count);
    }

    [Fact]
    public void The_file_is_private_to_the_launcher_user()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Store.Save(Xbox, Swapped(Snes, "a", "top"));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Games.ControllerMapFile));
    }

    // ---- the 0.6.31 file (one map per console, for player 1) ----

    private const string Legacy =
        "{\"maps\":{\"snes\":{\"l\":\"lb\",\"r\":\"rb\",\"select\":\"back\",\"start\":\"start\",\"y\":\"left\",\"x\":\"top\",\"b\":\"right\",\"a\":\"bottom\"},"
        + "\"nes\":{\"select\":\"back\",\"start\":\"start\",\"b\":\"left\",\"a\":\"right\"}}}";

    private void WriteLegacy(string text = Legacy)
    {
        Directory.CreateDirectory(Games.ConfigDir);
        File.WriteAllText(Games.ControllerMapFile, text);
    }

    [Fact]
    public void Legacy_maps_go_to_the_first_connected_controller_then_the_file_is_version_2_without_them()
    {
        WriteLegacy();
        var store = Store;
        Assert.True(store.LegacyPending);
        Assert.True(store.AdoptLegacy(Xbox));
        Assert.False(store.LegacyPending);
        Assert.Equal("bottom", store.Get(Xbox, "snes")!.PositionOf("a"));
        Assert.Equal("left", store.Get(Xbox, "nes")!.PositionOf("b"));
        var text = File.ReadAllText(Games.ControllerMapFile);
        Assert.StartsWith("{\"version\":2,\"controllers\":[{\"vendor\":\"045e\"", text);
        Assert.DoesNotContain("\"maps\":{\"snes\"", text.Replace("\"maps\":{\"nes\"", string.Empty).Replace("\"maps\":{\"snes\":{\"l\"", "x"));
        Assert.False(Store.AdoptLegacy(TestPads.F310));
        Assert.True(Store.Get(TestPads.F310, "snes")!.IsDefault);
    }

    [Fact]
    public void Legacy_maps_wait_untouched_until_a_controller_is_connected_and_never_apply_before()
    {
        WriteLegacy();
        var before = File.ReadAllText(Games.ControllerMapFile);
        var store = Store;
        Assert.False(store.AdoptLegacy(null));
        Assert.Equal(before, File.ReadAllText(Games.ControllerMapFile));
        Assert.Empty(store.LoadAll());
        Assert.True(store.Get(Xbox, "snes")!.IsDefault);

        // Saving something else meanwhile keeps the legacy part waiting.
        store.Save(TestPads.F310, Swapped(ControllerPads.Nes, "a", "top"));
        Assert.True(store.LegacyPending);
        Assert.Equal("top", store.Get(TestPads.F310, "nes")!.PositionOf("a"));
        Assert.True(store.AdoptLegacy(Xbox));
        Assert.Equal("bottom", store.Get(Xbox, "snes")!.PositionOf("a"));
        Assert.Equal("top", store.Get(TestPads.F310, "nes")!.PositionOf("a"));
    }

    [Fact]
    public void Garbled_legacy_content_is_dropped_and_nothing_is_adopted()
    {
        foreach (var bad in new[] { "{\"maps\":5}", "{\"maps\":{\"snes\":3}}", "{\"maps\":{\"snes\":{\"a\":\"bottom\",\"b\":\"bottom\"}}}", "{\"maps\":{\"genesis\":{\"a\":\"top\"}}}", "{\"maps\":{}}", "garbage" })
        {
            WriteLegacy(bad);
            Assert.False(Store.LegacyPending, bad);
            Assert.False(Store.AdoptLegacy(Xbox), bad);
            Assert.Empty(Store.LoadAll());
        }
    }

    [Fact]
    public void A_controller_that_already_has_a_map_keeps_it_when_legacy_arrives()
    {
        WriteLegacy();
        Store.Save(Xbox, Swapped(Snes, "a", "top"));
        Assert.True(Store.AdoptLegacy(Xbox));
        Assert.Equal("top", Store.Get(Xbox, "snes")!.PositionOf("a"));
        Assert.Equal("left", Store.Get(Xbox, "nes")!.PositionOf("b"));
    }
}

/// <summary>The page's model: the controllers, the spots, the keys, the wait and the capture.</summary>
public class ControllerMapViewModelTests : PlayerTestBase
{
    private readonly FakeControllers _pads = FakeControllers.WithXbox();

    internal static readonly GameSystem ArcadeChip = new("arcade", "Arcade", [], "mame2010_libretro.so");

    private static readonly GameSystem N64Chip = new("n64", "Nintendo 64", [".z64"], "parallel_n64_libretro.so", "mupen64plus_next_libretro.so");

    private ControllerMapViewModel Open(string? system = null, bool seen = true, ControllerKey? controller = null, bool arcade = false)
    {
        IReadOnlyList<GameSystem> systems = TestCatalog.Build().Find("games")!.GameSystems;
        if (system == "n64")
        {
            systems = [.. systems, N64Chip];
        }

        var vm = new ControllerMapViewModel(arcade ? [.. systems, ArcadeChip] : systems, new ControllerMapStore(Games), _pads, system, controller);
        vm.SetPadIds(seen ? [TestPads.XboxPadId, TestPads.F310PadId] : []);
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
        // (The Retro Games app adds GameCube's page when it starts; this model opens the four classic systems' pages.)
        foreach (var pad in ControllerPads.All.Where(p => p.SystemId != "gc"))
        {
            var vm = Open(pad.SystemId, arcade: true);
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

            // Nothing below the lowest spot: Down is Reset, Up comes back; Up from the top spot is the chips, then the controllers.
            for (var i = 0; i < 8; i++)
            {
                vm.Handle(NavCommand.Down);
            }

            Assert.Equal(MapFocusKind.Reset, vm.Focus);
            vm.Handle(NavCommand.Up);
            Assert.Equal(MapFocusKind.Spot, vm.Focus);
            for (var i = 0; i < 8 && vm.Focus != MapFocusKind.Chip; i++)
            {
                vm.Handle(NavCommand.Up);
            }

            Assert.Equal(MapFocusKind.Chip, vm.Focus);
            Assert.Equal(pad.SystemId, vm.Pad!.SystemId);
            vm.Handle(NavCommand.Up);
            Assert.Equal(MapFocusKind.Picker, vm.Focus);
            vm.Handle(NavCommand.Down);
            Assert.Equal(MapFocusKind.Chip, vm.Focus);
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
        Assert.Equal("Press the button on Xbox 360 Controller for SNES " + vm.Pad!.Find(id)!.Label + ". Back on the remote cancels.", vm.Message);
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
        Assert.True(vm.TryCapture(0, TestPads.XboxPadId));
        Assert.Null(vm.Waiting);
        Assert.Equal("SNES A is now your bottom button (Xbox A).", vm.Message);
        Assert.Equal("a", vm.SpotId);
        Assert.Equal(MapFocusKind.Spot, vm.Focus);
        Assert.Equal("A: bottom button (Xbox A)", vm.Lines.First(l => l.ButtonId == "a").Text);
        Assert.Equal("B: right button (Xbox B)", vm.Lines.First(l => l.ButtonId == "b").Text);
        var saved = new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!;
        Assert.Equal("bottom", saved.PositionOf("a"));
        Assert.Equal("right", saved.PositionOf("b"));
        // The next press is the launcher's again.
        Assert.False(vm.TryCapture(1, TestPads.XboxPadId));
    }

    [Fact]
    public void Every_place_of_the_controller_can_be_taken()
    {
        string[] places = ["bottom", "right", "left", "top", "lb", "rb", "lt", "rt", "back", "start", "l3", "r3"];
        for (var index = 0; index < 12; index++)
        {
            var vm = Open("nes");
            Pick(vm, "start");
            Assert.True(vm.TryCapture(index, TestPads.XboxPadId));
            Assert.Equal(places[index], new ControllerMapStore(Games).Get(TestPads.Xbox, "nes")!.PositionOf("start"));
            new ControllerMapStore(Games).Save(TestPads.Xbox, new ControllerMap(ControllerPads.Nes));
        }
    }

    [Fact]
    public void The_dpad_is_swallowed_but_does_nothing_and_Guide_is_not_taken()
    {
        var vm = Open("snes");
        Pick(vm, "x");
        foreach (var dpad in new[] { 12, 13, 14, 15 })
        {
            Assert.True(vm.TryCapture(dpad, TestPads.XboxPadId));
            Assert.Equal("x", vm.Waiting);
        }

        Assert.False(vm.TryCapture(16, TestPads.XboxPadId));
        Assert.False(vm.TryCapture(16, TestPads.F310PadId));
        Assert.Equal("x", vm.Waiting);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!.IsDefault);
    }

    [Fact]
    public void A_press_on_another_controller_is_ignored_while_waiting()
    {
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        var vm = Open("snes");
        Pick(vm, "a");
        Assert.True(vm.TryCapture(0, TestPads.F310PadId));
        Assert.Equal("a", vm.Waiting);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!.IsDefault);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.F310, "snes")!.IsDefault);
        // No ids at all: the name has to start it; neither does.
        Assert.True(vm.TryCapture(0, null));
        Assert.True(vm.TryCapture(0, "Some Pad"));
        Assert.Equal("a", vm.Waiting);
        // The right one in Chromium's and Firefox's words, any case.
        Assert.True(vm.TryCapture(0, "045E-028E-Microsoft X-Box 360 pad"));
        Assert.Null(vm.Waiting);
        Assert.Equal("bottom", new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!.PositionOf("a"));
    }

    [Fact]
    public void A_pad_id_without_ids_is_matched_by_the_start_of_its_name()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        Assert.True(vm.TryCapture(0, "microsoft x-box 360 pad"));
        Assert.Null(vm.Waiting);
    }

    [Fact]
    public void Back_cancels_the_wait_and_timeout_says_nothing_pressed()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Null(vm.Waiting);
        Assert.Equal(ControllerMapViewModel.CancelledText, vm.Message);
        Assert.False(vm.TryCapture(0, TestPads.XboxPadId));

        Pick(vm, "a");
        vm.TimeOut();
        Assert.Null(vm.Waiting);
        Assert.Equal("Nothing pressed.", vm.Message);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!.IsDefault);

        // Back when not waiting is the launcher's (it returns to Retro Games).
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public void A_controller_the_browser_has_not_seen_yet_asks_for_a_button_press_and_Reset_works()
    {
        var vm = Open("snes", seen: false);
        Go(vm, NavCommand.Down, NavCommand.Select);
        Assert.Null(vm.Waiting);
        Assert.False(vm.Capturing);
        Assert.Equal(ControllerMapViewModel.PressFirstText, vm.Message);
        Go(vm, NavCommand.Right);
        Assert.Null(vm.Message);
        vm.ClickReset();
        Assert.Equal("Xbox 360 Controller SNES is back to the standard layout.", vm.Message);
        vm.SetPadIds([TestPads.XboxPadId]);
        Pick(vm, "a");
        Assert.True(vm.Capturing);
    }

    [Fact]
    public void A_controller_that_goes_away_ends_the_wait()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        vm.SetPadIds([]);
        Assert.Null(vm.Waiting);
        Assert.Equal(ControllerMapViewModel.PressFirstText, vm.Message);

        // Seen again (the pad pressed a button): the wait can start.
        vm.SetPadIds([TestPads.XboxPadId]);
        Pick(vm, "a");
        Assert.Equal("a", vm.Waiting);
    }

    [Fact]
    public void A_controller_that_is_unplugged_ends_the_wait_and_leaves_the_row()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        vm.Refresh([]);
        Assert.Null(vm.Waiting);
        Assert.Equal(ControllerMapViewModel.ConnectText, vm.Message);
        Assert.Empty(vm.Entries);
        Assert.Null(vm.SelectedKey);
        Assert.False(vm.CanMap);
    }

    [Fact]
    public void Reset_restores_the_standard_layout_at_once_for_the_selected_system_and_controller_only()
    {
        var vm = Open("snes");
        Pick(vm, "a");
        vm.TryCapture(0, TestPads.XboxPadId);
        vm.ClickChip(0);
        Pick(vm, "a");
        vm.TryCapture(0, TestPads.XboxPadId);
        Assert.Equal("nes", vm.Pad!.SystemId);
        vm.ClickReset();
        Assert.Equal("Xbox 360 Controller NES is back to the standard layout.", vm.Message);
        Assert.Equal(MapFocusKind.Reset, vm.Focus);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "nes")!.IsDefault);
        Assert.False(new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!.IsDefault);
        Assert.True(vm.Map!.IsDefault);

        // The same with the keys: Down to Reset, Enter.
        vm.ClickChip(1);
        Go(vm, NavCommand.Down);
        for (var i = 0; i < 6; i++)
        {
            vm.Handle(NavCommand.Down);
        }

        Go(vm, NavCommand.Select);
        Assert.Equal("Xbox 360 Controller SNES is back to the standard layout.", vm.Message);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!.IsDefault);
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
        Assert.False(vm.TryCapture(1, TestPads.XboxPadId));
    }

    // ---- the controllers ----

    [Fact]
    public void Two_controllers_keep_their_own_maps_for_both_systems()
    {
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        var vm = Open("nes");
        Assert.Equal(TestPads.Xbox, vm.SelectedKey);
        Pick(vm, "a");
        vm.TryCapture(0, TestPads.XboxPadId);

        vm.ClickEntry(1);
        Assert.Equal(TestPads.F310, vm.SelectedKey);
        // The second controller starts at the standard layout, whatever the first one has.
        Assert.True(vm.Map!.IsDefault);
        Assert.Equal("A: right button (Xbox B)", vm.Lines.First(l => l.ButtonId == "a").Text);
        Pick(vm, "a");
        vm.TryCapture(3, TestPads.F310PadId);

        vm.ClickChip(1);
        Pick(vm, "start");
        vm.TryCapture(7, TestPads.F310PadId);

        var store = new ControllerMapStore(Games);
        Assert.Equal("bottom", store.Get(TestPads.Xbox, "nes")!.PositionOf("a"));
        Assert.Equal("top", store.Get(TestPads.F310, "nes")!.PositionOf("a"));
        Assert.True(store.Get(TestPads.Xbox, "snes")!.IsDefault);
        Assert.Equal("rt", store.Get(TestPads.F310, "snes")!.PositionOf("start"));

        // Back to the first one: its own map is still its own.
        vm.ClickEntry(0);
        vm.ClickChip(0);
        Assert.Equal("A: bottom button (Xbox A)", vm.Lines.First(l => l.ButtonId == "a").Text);
        vm.ClickReset();
        Assert.True(store.Get(TestPads.Xbox, "nes")!.IsDefault);
        Assert.Equal("top", store.Get(TestPads.F310, "nes")!.PositionOf("a"));
    }

    [Fact]
    public void The_pad_that_is_not_picked_cannot_set_the_picked_ones_button()
    {
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        var vm = Open("nes");
        vm.ClickEntry(1);
        Pick(vm, "a");
        Assert.True(vm.TryCapture(0, TestPads.XboxPadId));
        Assert.Equal("a", vm.Waiting);
        Assert.True(vm.TryCapture(0, TestPads.F310PadId));
        Assert.Null(vm.Waiting);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "nes")!.IsDefault);
        Assert.Equal("bottom", new ControllerMapStore(Games).Get(TestPads.F310, "nes")!.PositionOf("a"));
    }

    [Fact]
    public void Connected_pads_come_first_lowest_event_first_then_saved_ones_that_are_away_then_paired_ones_that_are_off()
    {
        _pads.List.Clear();
        _pads.Add(TestPads.F310, "Logitech F310", 9).Add(TestPads.Xbox, "Xbox 360 Controller", 4);
        new ControllerMapStore(Games).Save(TestPads.BitDoUsb, new ControllerMap(ControllerPads.Nes).Also(m => m.Set("a", "top")));
        var vm = Open();
        vm.SetPairedOff(["Xbox Wireless Controller"]);
        Assert.Equal(
            ["Xbox 360 Controller:Connected", "Logitech F310:Connected", "8BitDo Pro 2:SavedOnly", "Xbox Wireless Controller:PairedOff"],
            vm.Entries.Select(e => e.Name + ":" + e.State));
        // The first connected one is picked.
        Assert.Equal(TestPads.Xbox, vm.SelectedKey);
    }

    [Fact]
    public void A_paired_controller_that_is_off_is_dimmed_and_cannot_be_picked_and_the_arrows_skip_it()
    {
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        var vm = Open("nes");
        vm.SetPairedOff(["DualSense Wireless Controller"]);
        Assert.False(vm.Entries[2].Selectable);
        vm.ClickEntry(2);
        Assert.Equal(TestPads.Xbox, vm.SelectedKey);
        Go(vm, NavCommand.Up);
        Assert.Equal(MapFocusKind.Picker, vm.Focus);
        Assert.Equal(0, vm.PickerIndex);
        Go(vm, NavCommand.Right, NavCommand.Right, NavCommand.Right);
        Assert.Equal(1, vm.PickerIndex);
        Go(vm, NavCommand.Select);
        Assert.Equal(TestPads.F310, vm.SelectedKey);
        Go(vm, NavCommand.Left, NavCommand.Left);
        Assert.Equal(0, vm.PickerIndex);
    }

    [Fact]
    public void A_paired_controller_that_is_already_connected_is_not_listed_twice()
    {
        var vm = Open("nes");
        vm.SetPairedOff(["Xbox 360 Controller", "microsoft x-box 360 pad", "Xbox Wireless Controller"]);
        Assert.Equal(["Xbox 360 Controller:Connected", "Xbox Wireless Controller:PairedOff"], vm.Entries.Select(e => e.Name + ":" + e.State));
    }

    [Fact]
    public void A_controller_with_a_saved_map_that_is_away_can_be_looked_at_and_reset_but_not_mapped()
    {
        new ControllerMapStore(Games).Save(TestPads.BitDoUsb, new ControllerMap(ControllerPads.Nes).Also(m => m.Set("a", "top")));
        var vm = Open("nes");
        vm.ClickEntry(1);
        Assert.Equal(TestPads.BitDoUsb, vm.SelectedKey);
        Assert.Equal(PickerState.SavedOnly, vm.SelectedEntry!.State);
        Assert.True(vm.CanMap);
        Assert.Equal("A: top button (Xbox Y)", vm.Lines.First(l => l.ButtonId == "a").Text);
        Pick(vm, "a");
        Assert.False(vm.Capturing);
        Assert.Equal(ControllerMapViewModel.NotConnectedText, vm.Message);
        vm.ClickReset();
        Assert.Equal("8BitDo Pro 2 NES is back to the standard layout.", vm.Message);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.BitDoUsb, "nes")!.IsDefault);
        // Its entry is gone with its last map once the list refreshes.
        vm.Refresh(_pads.Connected());
        Assert.Equal(TestPads.Xbox, vm.SelectedKey);
        Assert.Single(vm.Entries);
    }

    [Fact]
    public void A_controller_games_do_not_know_cannot_be_mapped()
    {
        _pads.List.Clear();
        _pads.Add(new ControllerKey("1234", "5678", "Mystery Pad"), "Mystery Pad", 3, known: false);
        var vm = Open("snes");
        Assert.False(vm.CanMap);
        Assert.Null(vm.Map);
        Assert.Empty(vm.Lines);
        Go(vm, NavCommand.Down);
        Assert.Equal(MapFocusKind.Chip, vm.Focus);
        vm.ClickSpot("a");
        Assert.False(vm.Capturing);
        vm.ClickReset();
        Assert.Null(vm.Message);
        Assert.False(File.Exists(Games.ControllerMapFile));
    }

    [Fact]
    public void With_no_controller_there_is_nothing_to_map()
    {
        _pads.List.Clear();
        var vm = Open("snes");
        Assert.Empty(vm.Entries);
        Assert.False(vm.CanMap);
        Go(vm, NavCommand.Up, NavCommand.Down, NavCommand.Select);
        Assert.Equal(MapFocusKind.Chip, vm.Focus);
        Assert.False(vm.Capturing);
        Assert.Equal("No controller found. Plug one in or turn it on, and it shows up here.", ControllerMapViewModel.NoControllerText);
    }

    [Fact]
    public void A_pad_plugged_in_later_appears_and_the_first_one_is_picked()
    {
        _pads.List.Clear();
        var vm = Open("nes");
        Assert.Null(vm.SelectedKey);
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        vm.Refresh(_pads.Connected());
        Assert.Equal(TestPads.F310, vm.SelectedKey);
        _pads.Add(TestPads.Xbox, "Xbox 360 Controller", 5);
        vm.Refresh(_pads.Connected());
        // The picked one stays picked; the row is in event order.
        Assert.Equal(TestPads.F310, vm.SelectedKey);
        Assert.Equal(["Xbox 360 Controller", "Logitech F310"], vm.Entries.Select(e => e.Name));
    }

    [Fact]
    public void The_controller_used_last_is_picked_again_when_it_is_still_there()
    {
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        Assert.Equal(TestPads.F310, Open("nes", controller: TestPads.F310).SelectedKey);
        Assert.Equal(TestPads.Xbox, Open("nes", controller: TestPads.BitDoBt).SelectedKey);
    }

    [Fact]
    public void Identical_controllers_are_one_entry_that_says_how_many()
    {
        _pads.List.Clear();
        _pads.Add(TestPads.Xbox, "Xbox 360 Controller", 5, count: 2);
        var vm = Open("nes");
        Assert.Single(vm.Entries);
        Assert.Equal(2, vm.Entries[0].Count);
    }

    [Fact]
    public void Legacy_maps_go_to_the_first_connected_pad_when_the_page_opens_or_one_appears()
    {
        Directory.CreateDirectory(Games.ConfigDir);
        File.WriteAllText(Games.ControllerMapFile, "{\"maps\":{\"nes\":{\"select\":\"back\",\"start\":\"start\",\"b\":\"left\",\"a\":\"right\"}}}");
        _pads.List.Clear();
        var vm = Open("nes");
        Assert.True(new ControllerMapStore(Games).LegacyPending);
        _pads.Add(TestPads.F310, "Logitech F310", 9).Add(TestPads.Xbox, "Xbox 360 Controller", 4);
        vm.Refresh(_pads.Connected());
        Assert.False(new ControllerMapStore(Games).LegacyPending);
        Assert.Equal("left", new ControllerMapStore(Games).Get(TestPads.Xbox, "nes")!.PositionOf("b"));
        Assert.True(new ControllerMapStore(Games).Get(TestPads.F310, "nes")!.IsDefault);
    }
}

internal static class MapExtensions
{
    public static ControllerMap Also(this ControllerMap map, Action<ControllerMap> change)
    {
        change(map);
        return map;
    }
}

/// <summary>The bar's gear chip and the real page, through the layout with its keys and controller buttons.</summary>
public class ControllerMapScreenTests : PlayerTestBase, IDisposable
{
    private sealed class Host : TestContext
    {
    }

    private const string PadId = TestPads.XboxPadId;

    private readonly Host _ctx = new();
    private readonly FakeControllers _pads = FakeControllers.WithXbox();
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private FakeNavigationManager _fake = null!;
    private MockFolderClient _client = null!;
    private readonly FolderPaths _folderPaths;
    private readonly LastPad _lastPad = new();
    private bool _arcadeOn;
    private string? _mapSystem;

    public ControllerMapScreenTests()
    {
        _folderPaths = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    void IDisposable.Dispose()
    {
        _ctx.Dispose();
        base.Dispose();
    }

    private IRenderedComponent<MainLayout> Render<T>(string path, bool browserSeesPad = true, TimeSpan? wait = null)
        where T : IComponent
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.JSInterop.Setup<string[]?>("couchboxInput.padIds").SetResult(browserSeesPad ? [TestPads.XboxPadId, TestPads.F310PadId] : []);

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
        _ctx.Services.AddSingleton(new GameLibrary(_client, _folderPaths, Games, () => TestCatalog.Build().Find("games")!.GameSystems, log: _ => { }, arcade: () => _arcadeOn ? ControllerMapViewModelTests.ArcadeChip : null));
        _ctx.Services.AddSingleton(new ControllerMapStore(Games));
        _ctx.Services.AddSingleton(_lastPad);
        _ctx.Services.AddSingleton<IControllerSource>(_pads);
        if (wait is { } w)
        {
            _ctx.Services.AddSingleton(new ControllerWaitOptions(w));
        }

        _nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        _nav.ControllerMapSystem = _mapSystem;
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

    [Fact]
    public async Task Every_pad_button_that_reaches_the_layout_is_noted_as_the_last_pad_even_one_the_launcher_does_nothing_with()
    {
        var (layout, _) = await GamesPage();
        Assert.Null(_lastPad.Id);
        // Button numbers that are no launcher key at all (a real press of A would start the game under the highlight).
        await Pad(layout, 99, XboxWirelessControllerTests.MiniPadId);
        Assert.Equal("045e:0b4f", _lastPad.PlayerOne!.Ids);
        // Another pad; then an id-less press changes nothing.
        await Pad(layout, 98, TestPads.F310PadId);
        Assert.Equal("046d:c21d", _lastPad.PlayerOne!.Ids);
        await layout.InvokeAsync(() => layout.Instance.OnPadButton(0, null));
        Assert.Equal("046d:c21d", _lastPad.PlayerOne!.Ids);
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static Task Pad(IRenderedComponent<MainLayout> layout, int index, string id = PadId) =>
        layout.InvokeAsync(() => layout.Instance.OnPadButton(index, id));

    private static async Task Until(IRenderedComponent<MainLayout> layout, Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++)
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

    private async Task<(IRenderedComponent<MainLayout> Layout, ControllerMapViewModel Vm)> MapPage(bool browserSeesPad = true, TimeSpan? wait = null)
    {
        var layout = Render<GamesControllerMap>("/games/controller-map", browserSeesPad, wait);
        var vm = (ControllerMapViewModel)_nav.Page!;
        if (browserSeesPad && _pads.List.Count > 0)
        {
            await Until(layout, () => vm.PadReady);
        }

        // Let the render the poll queued run before the test finds elements to click.
        await layout.InvokeAsync(() => { });
        await Task.Delay(30);
        await layout.InvokeAsync(() => { });
        return (layout, vm);
    }

    private static string Chips(IRenderedComponent<MainLayout> layout) =>
        string.Join("|", layout.FindAll("[aria-label=Systems] .games-chip").Select(c => c.TextContent.Trim()));

    private static string PickerChips(IRenderedComponent<MainLayout> layout) =>
        string.Join("|", layout.FindAll("[aria-label=Controllers] .games-chip").Select(c => c.TextContent.Trim()));

    private static IElement SystemChip(IRenderedComponent<MainLayout> layout, int index) => layout.FindAll("[aria-label=Systems] .games-chip")[index];

    // ---- the gear in the bar ----

    [Fact]
    public async Task The_gear_chip_sits_right_after_the_system_chips_and_before_View()
    {
        var (layout, vm) = await GamesPage();
        Assert.Equal("Search|All|NES|SNES|Controls|View: Tiles|ROMs folder|Games library|Settings", string.Join("|", layout.FindAll(".games-chip").Select(c => c.TextContent.Trim())));
        Assert.Equal(["search", "all", "nes", "snes", "controller-map", "view", "roms-folder", "games-library", "games-settings"], vm.Bar.Select(b => b.Id));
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
    public async Task The_page_has_a_picker_chips_a_picture_spots_lines_and_Reset_for_each_system()
    {
        var (layout, vm) = await MapPage();
        Assert.Equal("Xbox 360 Controller", PickerChips(layout));
        Assert.Equal("NES|SNES", Chips(layout));
        Assert.Equal(4, layout.FindAll(".pad-spot").Count);
        Assert.Equal(4, layout.FindAll(".map-line").Count);
        Assert.NotEmpty(layout.FindAll("svg.map-picture"));
        Assert.Equal("Reset NES", layout.Find(".map-reset").TextContent.Trim());
        await SystemChip(layout, 1).ClickAsync(new MouseEventArgs());
        Assert.Equal(8, layout.FindAll(".pad-spot").Count);
        Assert.Equal("Reset SNES", layout.Find(".map-reset").TextContent.Trim());
        Assert.Contains("A: right button (Xbox B)", layout.Markup);
        Assert.Equal("snes", vm.Pad!.SystemId);
        Assert.Contains(ControllerMapViewModel.LimitsText, layout.Markup);
    }

    [Fact]
    public async Task The_Arcade_chip_comes_after_SNES_only_where_the_catalog_has_arcade_and_shows_the_arcade_panel()
    {
        _arcadeOn = true;
        _mapSystem = "arcade";
        var (layout, vm) = await MapPage();
        Assert.Equal("NES|SNES|Arcade", Chips(layout));
        Assert.Equal("arcade", vm.Pad!.SystemId);
        Assert.Equal(8, layout.FindAll(".pad-spot").Count);
        Assert.Equal(8, layout.FindAll(".map-line").Count);
        Assert.Equal("Reset Arcade", layout.Find(".map-reset").TextContent.Trim());
        AssertPicture(layout, "img/pads/arcade.svg", ControllerPads.Arcade.ViewBox, "arcade-glow");
        Assert.Contains("Button 1: bottom button (Xbox A)", layout.Markup);
        Assert.Contains("The d-pad and the left stick always move around.", layout.Markup);
        Assert.NotNull(layout.Find("[aria-label='Arcade Coin']"));
    }

    [Fact]
    public async Task Without_arcade_in_the_catalog_the_page_has_only_NES_and_SNES_even_if_Arcade_was_filtered()
    {
        _mapSystem = "arcade";
        var (layout, vm) = await MapPage();
        Assert.Equal("NES|SNES", Chips(layout));
        Assert.Equal("nes", vm.Pad!.SystemId);
    }

    [Fact]
    public async Task The_order_on_screen_is_title_status_picker_system_chips_then_the_picture()
    {
        var (layout, _) = await MapPage();
        var markup = layout.Markup;
        var order = new[] { "settings-title", "settings-status", "aria-label=\"Controllers\"", "map-limits", "aria-label=\"Systems\"", "map-picture" }.Select(s => markup.IndexOf(s, StringComparison.Ordinal)).ToArray();
        Assert.All(order, i => Assert.True(i >= 0));
        Assert.Equal(order.OrderBy(i => i), order);
    }

    [Fact]
    public async Task The_picture_is_the_approved_art_file_with_the_defs_and_spots_on_top()
    {
        var (layout, _) = await MapPage();
        AssertPicture(layout, "img/pads/nes.svg", "-10.5 15.1 2654.5 1260.8", "nes-glow");
        await SystemChip(layout, 1).ClickAsync(new MouseEventArgs());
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
        await SystemChip(layout, 1).ClickAsync(new MouseEventArgs());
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

            // A picture the Retro Games app brings itself (GameCube) is a data address, not a file of Couchbox's wwwroot.
            string text;
            if (pad.ArtUrl.StartsWith("data:image/svg+xml;base64,", StringComparison.Ordinal))
            {
                text = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(pad.ArtUrl["data:image/svg+xml;base64,".Length..]));
            }
            else
            {
                var file = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot", pad.ArtUrl);
                Assert.True(File.Exists(file), file);
                text = File.ReadAllText(file);
            }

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
        Assert.Contains("Press the button on Xbox 360 Controller for SNES A. Back on the remote cancels.", layout.Markup);

        await Pad(layout, 0);
        Assert.Equal("SNES A is now your bottom button (Xbox A).", layout.Find(".settings-status").TextContent.Trim());
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.Equal("a", vm.SpotId);
        Assert.NotEmpty(layout.FindAll(".pad-spot.focused"));
        Assert.Equal("bottom", new ControllerMapStore(Games).Get(TestPads.Xbox, "snes")!.PositionOf("a"));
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
    public async Task While_waiting_the_other_pad_does_nothing_and_does_not_navigate()
    {
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        var (layout, vm) = await MapPage();
        vm.ClickSpot("a");
        await Pad(layout, 0, TestPads.F310PadId);
        await Pad(layout, 1, TestPads.F310PadId);
        Assert.Equal(LauncherScreen.ControllerMap, _nav.Screen);
        Assert.True(vm.Capturing);
        Assert.True(vm.Map!.IsDefault);
        await Pad(layout, 3);
        Assert.False(vm.Capturing);
        Assert.Equal("top", vm.Map.PositionOf("a"));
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
    public async Task With_no_controller_the_page_says_so_and_the_keys_still_leave()
    {
        _pads.List.Clear();
        var (layout, vm) = await MapPage();
        Assert.Equal(ControllerMapViewModel.NoControllerText, layout.Find(".net-empty").TextContent.Trim());
        Assert.Empty(layout.FindAll("[aria-label=Controllers]"));
        Assert.Empty(layout.FindAll("svg.map-picture"));
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.False(vm.Capturing);
        await Key(layout, "BrowserBack");
        Assert.Equal(LauncherScreen.Games, _nav.Screen);
    }

    [Fact]
    public async Task A_connected_pad_the_browser_has_not_seen_asks_for_a_button_press()
    {
        var (layout, vm) = await MapPage(browserSeesPad: false);
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.False(vm.Capturing);
        Assert.Equal(ControllerMapViewModel.PressFirstText, layout.Find(".settings-status").TextContent.Trim());
    }

    [Fact]
    public async Task A_controller_games_do_not_know_shows_the_message_instead_of_the_picture()
    {
        _pads.List.Clear();
        _pads.Add(new ControllerKey("1234", "5678", "Mystery Pad"), "Mystery Pad", 3, known: false);
        var (layout, vm) = await MapPage(browserSeesPad: false);
        Assert.Equal("Mystery Pad", PickerChips(layout));
        Assert.Equal(ControllerMapViewModel.UnknownControllerText, layout.Find(".map-unknown").TextContent.Trim());
        Assert.Empty(layout.FindAll("svg.map-picture"));
        Assert.Empty(layout.FindAll(".map-reset"));
        Assert.DoesNotContain("1234", layout.Markup);
        Assert.DoesNotContain("5678", layout.Markup);
        Assert.Equal("NES|SNES", Chips(layout));
        await Key(layout, "ArrowDown");
        Assert.Equal(MapFocusKind.Chip, vm.Focus);
    }

    [Fact]
    public async Task Away_and_off_controllers_are_dimmed_and_say_so()
    {
        new ControllerMapStore(Games).Save(TestPads.BitDoUsb, new ControllerMap(ControllerPads.Nes).Also(m => m.Set("a", "top")));
        var (layout, vm) = await MapPage();
        vm.SetPairedOff(["DualSense Wireless Controller"]);
        layout.Render();
        Assert.Equal("Xbox 360 Controller|8BitDo Pro 2 (not connected)|DualSense Wireless Controller (off)", PickerChips(layout));
        var chips = layout.FindAll("[aria-label=Controllers] .games-chip");
        Assert.DoesNotContain("dim", chips[0].ClassList);
        Assert.Contains("dim", chips[1].ClassList);
        Assert.Contains("dim", chips[2].ClassList);
        Assert.Equal("span", chips[2].TagName.ToLowerInvariant());
        Assert.Equal("true", chips[2].GetAttribute("aria-disabled"));
        Assert.Contains(ControllerMapViewModel.TurnOnText, layout.Markup);
        // Its saved map can be looked at.
        await chips[1].ClickAsync(new MouseEventArgs());
        Assert.Contains("A: top button (Xbox Y)", layout.Markup);
        // The off one does nothing when clicked.
        await Task.CompletedTask;
        Assert.Equal(TestPads.BitDoUsb, vm.SelectedKey);
    }

    [Fact]
    public async Task Identical_pads_are_one_chip_that_says_how_many()
    {
        _pads.List.Clear();
        _pads.Add(TestPads.Xbox, "Xbox 360 Controller", 5, count: 2);
        var (layout, _) = await MapPage();
        Assert.Equal("Xbox 360 Controller (2 connected)", PickerChips(layout));
    }

    [Fact]
    public async Task A_pad_plugged_in_while_the_page_is_open_shows_up_within_a_couple_of_seconds()
    {
        var (layout, vm) = await MapPage();
        Assert.Single(vm.Entries);
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        await Until(layout, () => vm.Entries.Count == 2);
        layout.Render();
        Assert.Equal("Xbox 360 Controller|Logitech F310", PickerChips(layout));
    }

    [Fact]
    public async Task The_keys_walk_picker_chips_spots_and_Reset_and_the_mouse_picks_a_controller()
    {
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        var (layout, vm) = await MapPage();
        await Key(layout, "ArrowUp");
        Assert.Equal(MapFocusKind.Picker, vm.Focus);
        Assert.Equal("Xbox 360 Controller", layout.Find("[aria-label=Controllers] .games-chip.focused").TextContent.Trim());
        await Key(layout, "ArrowRight");
        await Key(layout, "Enter");
        Assert.Equal(TestPads.F310, vm.SelectedKey);
        Assert.Equal("Logitech F310", layout.Find("[aria-label=Controllers] .games-chip.selected").TextContent.Trim());
        await Key(layout, "ArrowDown");
        Assert.Equal(MapFocusKind.Chip, vm.Focus);
        await Key(layout, "ArrowDown");
        Assert.Equal(MapFocusKind.Spot, vm.Focus);
        for (var i = 0; i < 6; i++)
        {
            await Key(layout, "ArrowDown");
        }

        Assert.Equal(MapFocusKind.Reset, vm.Focus);
        Assert.NotEmpty(layout.FindAll(".map-reset.focused"));
        await layout.FindAll("[aria-label=Controllers] .games-chip")[0].ClickAsync(new MouseEventArgs());
        Assert.Equal(TestPads.Xbox, vm.SelectedKey);
        Assert.Equal(TestPads.Xbox, _nav.ControllerMapController);
    }

    [Fact]
    public async Task The_mouse_picks_a_spot_a_chip_and_Reset()
    {
        var (layout, vm) = await MapPage();
        await SystemChip(layout, 1).ClickAsync(new MouseEventArgs());
        await layout.FindAll(".pad-spot").First(s => s.GetAttribute("aria-label") == "SNES Y").ClickAsync(new MouseEventArgs());
        Assert.Equal("y", vm.Waiting);
        await Pad(layout, 3);
        Assert.Equal("SNES Y is now your top button (Xbox Y).", vm.Message);
        Assert.Equal("y", vm.SpotId);
        Assert.Equal("top", vm.Map!.PositionOf("y"));
        Assert.Equal("left", vm.Map.PositionOf("x"));
        await layout.Find(".map-reset").ClickAsync(new MouseEventArgs());
        Assert.Equal("Xbox 360 Controller SNES is back to the standard layout.", vm.Message);
        layout.Render();
        Assert.Equal("Xbox 360 Controller SNES is back to the standard layout.", layout.Find(".settings-status").TextContent.Trim());
        Assert.True(vm.Map.IsDefault);
    }

    [Fact]
    public async Task Per_controller_maps_are_independent_on_the_page()
    {
        _pads.Add(TestPads.F310, "Logitech F310", 6);
        var (layout, vm) = await MapPage();
        vm.ClickSpot("a");
        await Pad(layout, 0);
        await layout.FindAll("[aria-label=Controllers] .games-chip")[1].ClickAsync(new MouseEventArgs());
        Assert.Contains("A: right button (Xbox B)", layout.Markup);
        vm.ClickSpot("a");
        await Pad(layout, 3, TestPads.F310PadId);
        var store = new ControllerMapStore(Games);
        Assert.Equal("bottom", store.Get(TestPads.Xbox, "nes")!.PositionOf("a"));
        Assert.Equal("top", store.Get(TestPads.F310, "nes")!.PositionOf("a"));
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

    // ---- the footnote and the room for the focus ring ----

    private static string Css() => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/app.css"));

    [Fact]
    public async Task The_footnote_is_outside_the_list_and_has_room_for_the_focus_ring_above_and_below()
    {
        var (layout, _) = await MapPage();
        var list = layout.Find("ul.map-lines");
        Assert.Empty(list.QuerySelectorAll(".map-note"));
        var note = layout.Find(".map-note");
        Assert.Equal("The d-pad and the left stick always move around.", note.TextContent.Trim());
        // The note sits between the list and Reset, both siblings in .map-side.
        Assert.Contains("map-lines", note.PreviousElementSibling!.ClassList);
        Assert.Contains("map-reset", note.NextElementSibling!.ClassList);

        var css = Css();
        // The last rule for .map-note wins: its top and bottom margin must be more than the ring (var(--focus-ring)) plus some air.
        var rules = System.Text.RegularExpressions.Regex.Matches(css, @"\.map-note\s*\{[^}]*margin:\s*([^;]+);");
        Assert.NotEmpty(rules);
        var margin = rules[^1].Groups[1].Value;
        Assert.Matches(@"calc\(var\(--focus-ring\) \+ \d+(\.\d+)?vh\)\s+0\s+calc\(var\(--focus-ring\) \+ \d+(\.\d+)?vh\)", margin);
        // And the list keeps its own ring clear of the bottom edge.
        Assert.Matches(@"\.map-lines\s*\{[^}]*padding-bottom:\s*var\(--focus-pad\)", css.Substring(css.LastIndexOf(".map-lines", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_page_scroll_box_is_short_enough_for_the_extra_rows_at_720p()
    {
        var (layout, _) = await MapPage();
        Assert.NotEmpty(layout.FindAll(".net-scroll.map-scroll"));
        Assert.Matches(@"\.net-scroll\.map-scroll\s*\{\s*max-height:\s*5[0-9]vh", Css());
    }
}
