using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

public class ControlsMapTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-controls-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, true);
        }
    }

    private ControlsStore Store() => new(new ControlsPaths { Directory = _dir });

    private string File => Path.Combine(_dir, "controls.json");

    private void Put(string json)
    {
        Directory.CreateDirectory(_dir);
        System.IO.File.WriteAllText(File, json);
    }

    [Theory]
    [InlineData(MouseButton.Left, ControlAction.Select)]
    [InlineData(MouseButton.Right, ControlAction.Back)]
    [InlineData(MouseButton.Middle, ControlAction.Home)]
    [InlineData(MouseButton.Back, ControlAction.Back)]
    [InlineData(MouseButton.Forward, ControlAction.Nothing)]
    public void Mouse_defaults(MouseButton button, ControlAction expected) =>
        Assert.Equal(expected, new ControlsMap().Get(button));

    [Theory]
    [InlineData(PadButton.A, ControlAction.Select)]
    [InlineData(PadButton.B, ControlAction.Back)]
    [InlineData(PadButton.X, ControlAction.Nothing)]
    [InlineData(PadButton.Y, ControlAction.Nothing)]
    [InlineData(PadButton.LB, ControlAction.Nothing)]
    [InlineData(PadButton.RB, ControlAction.Nothing)]
    [InlineData(PadButton.BackView, ControlAction.Nothing)]
    [InlineData(PadButton.Start, ControlAction.Settings)]
    [InlineData(PadButton.Guide, ControlAction.Home)]
    public void Controller_defaults(PadButton button, ControlAction expected) =>
        Assert.Equal(expected, new ControlsMap().Get(button));

    [Fact]
    public void Action_to_nav()
    {
        Assert.Equal(NavCommand.Select, ControlAction.Select.ToNav());
        Assert.Equal(NavCommand.Back, ControlAction.Back.ToNav());
        Assert.Equal(NavCommand.Home, ControlAction.Home.ToNav());
        Assert.Equal(NavCommand.OpenSettings, ControlAction.Settings.ToNav());
        Assert.Null(ControlAction.Nothing.ToNav());
    }

    [Fact]
    public void Every_action_on_every_button_unless_refused()
    {
        foreach (var button in Enum.GetValues<MouseButton>())
        {
            foreach (var action in Enum.GetValues<ControlAction>())
            {
                var map = new ControlsMap();
                var ok = map.TrySet(button, action);
                Assert.Equal(ok, map.Get(button) == action);
                Assert.True(ok || ControlsMap.DefaultMouse().Count(p => p.Key != button && p.Value is ControlAction.Back or ControlAction.Select) == 0);
            }
        }

        foreach (var button in Enum.GetValues<PadButton>())
        {
            foreach (var action in Enum.GetValues<ControlAction>())
            {
                var map = new ControlsMap();
                var ok = map.TrySet(button, action);
                Assert.Equal(ok, map.Get(button) == action);
                // Defaults hold A=Select and B=Back, so one change is never refused.
                Assert.True(ok);
            }
        }
    }

    [Fact]
    public void Mouse_way_out_rule()
    {
        var map = new ControlsMap();
        Assert.True(map.TrySet(MouseButton.Right, ControlAction.Nothing));
        Assert.True(map.TrySet(MouseButton.Back, ControlAction.Nothing)); // Left = Select remains
        Assert.False(map.TrySet(MouseButton.Left, ControlAction.Home)); // would leave none
        Assert.Equal(ControlAction.Select, map.Get(MouseButton.Left));
        Assert.True(map.TrySet(MouseButton.Forward, ControlAction.Back));
        Assert.True(map.TrySet(MouseButton.Left, ControlAction.Home)); // Forward = Back remains
        Assert.False(map.TrySet(MouseButton.Forward, ControlAction.Settings));
        Assert.Equal(ControlAction.Back, map.Get(MouseButton.Forward));
        map.ResetMouse();
        foreach (var (b, a) in ControlsMap.DefaultMouse())
        {
            Assert.Equal(a, map.Get(b));
        }
    }

    [Fact]
    public void Controller_way_out_rule_is_separate_from_the_mouse()
    {
        var map = new ControlsMap();
        Assert.True(map.TrySet(PadButton.B, ControlAction.Nothing));
        Assert.False(map.TrySet(PadButton.A, ControlAction.Home));
        Assert.Equal(ControlAction.Select, map.Get(PadButton.A));
        Assert.True(map.TrySet(PadButton.X, ControlAction.Back));
        Assert.True(map.TrySet(PadButton.A, ControlAction.Home));
        Assert.Equal(ControlAction.Select, map.Get(MouseButton.Left)); // mouse untouched
        map.ResetController();
        foreach (var (b, a) in ControlsMap.DefaultController())
        {
            Assert.Equal(a, map.Get(b));
        }
    }

    [Fact]
    public void Reset_of_one_device_leaves_the_other()
    {
        var map = new ControlsMap();
        map.TrySet(MouseButton.Middle, ControlAction.Settings);
        map.TrySet(PadButton.X, ControlAction.Home);
        map.ResetController();
        Assert.Equal(ControlAction.Settings, map.Get(MouseButton.Middle));
        Assert.Equal(ControlAction.Nothing, map.Get(PadButton.X));
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var map = Store().Current;
        Assert.Equal(ControlAction.Back, map.Get(MouseButton.Right));
        Assert.Equal(ControlAction.Settings, map.Get(PadButton.Start));
    }

    [Fact]
    public void Round_trip_and_changed_event_and_json_shape()
    {
        var store = Store();
        var raised = 0;
        store.Changed += () => raised++;
        var map = store.Current.Clone();
        map.TrySet(MouseButton.Right, ControlAction.Home);
        map.TrySet(PadButton.BackView, ControlAction.Settings);
        store.Save(map);
        Assert.Equal(1, raised);
        Assert.False(System.IO.File.Exists(File + ".tmp"));
        var text = System.IO.File.ReadAllText(File);
        Assert.Contains("\"version\": 1", text);
        Assert.Contains("\"backView\": \"settings\"", text);
        Assert.Contains("\"right\": \"home\"", text);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, System.IO.File.GetUnixFileMode(File));
        }

        var loaded = Store().Current;
        Assert.Equal(ControlAction.Home, loaded.Get(MouseButton.Right));
        Assert.Equal(ControlAction.Settings, loaded.Get(PadButton.BackView));
        Assert.Equal(ControlAction.Select, loaded.Get(PadButton.A));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("null")]
    public void Corrupt_file_gives_defaults(string json)
    {
        Put(json);
        var map = Store().Current;
        Assert.Equal(ControlAction.Back, map.Get(MouseButton.Right));
        Assert.Equal(ControlAction.Home, map.Get(PadButton.Guide));
    }

    [Fact]
    public void Unknown_words_use_the_default_for_that_entry_only()
    {
        Put("""{"version":1,"mouse":{"left":"dance","right":"home","middle":5},"controller":{"a":"SELECT","x":"settings","y":"flip"}}""");
        var map = Store().Current;
        Assert.Equal(ControlAction.Select, map.Get(MouseButton.Left));
        Assert.Equal(ControlAction.Home, map.Get(MouseButton.Right));
        Assert.Equal(ControlAction.Home, map.Get(MouseButton.Middle));
        Assert.Equal(ControlAction.Select, map.Get(PadButton.A));
        Assert.Equal(ControlAction.Settings, map.Get(PadButton.X));
        Assert.Equal(ControlAction.Nothing, map.Get(PadButton.Y));
    }

    [Fact]
    public void Stored_map_without_a_way_out_gives_defaults_for_that_device_only()
    {
        Put("""
            {"version":1,
             "mouse":{"left":"home","right":"home","middle":"home","back":"nothing","forward":"nothing"},
             "controller":{"a":"nothing","b":"nothing","x":"back","y":"nothing","lb":"nothing","rb":"nothing","backView":"nothing","start":"settings","guide":"home"}}
            """);
        var map = Store().Current;
        Assert.Equal(ControlAction.Select, map.Get(MouseButton.Left));
        Assert.Equal(ControlAction.Back, map.Get(MouseButton.Right));
        Assert.Equal(ControlAction.Back, map.Get(PadButton.X)); // controller map had a Back: kept
        Assert.Equal(ControlAction.Nothing, map.Get(PadButton.A));

        Put("""{"controller":{"a":"home","b":"home","x":"nothing"}}""");
        map = Store().Current;
        Assert.Equal(ControlAction.Select, map.Get(PadButton.A));
        Assert.Equal(ControlAction.Back, map.Get(PadButton.B));
    }

    [Fact]
    public void Save_failure_does_not_throw_and_keeps_the_map()
    {
        var blocker = Path.Combine(Path.GetTempPath(), "cbx-controls-file-" + Guid.NewGuid().ToString("N"));
        System.IO.File.WriteAllText(blocker, "x");
        try
        {
            var store = new ControlsStore(new ControlsPaths { Directory = Path.Combine(blocker, "sub") });
            var map = store.Current.Clone();
            map.TrySet(PadButton.X, ControlAction.Home);
            store.Save(map);
            Assert.Equal(ControlAction.Home, store.Current.Get(PadButton.X));
        }
        finally
        {
            System.IO.File.Delete(blocker);
        }
    }

    [Fact]
    public void Tmpfiles_has_the_controls_lines()
    {
        var text = System.IO.File.ReadAllText(
            Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        Assert.Contains("d /var/lib/couchbox/controls 0700 couch couch -", text);
        Assert.Contains("Z /var/lib/couchbox/controls - couch couch -", text);
        Assert.Contains("(0.6.19): mouse and controller button maps", text);
    }

    // ---- per-controller table ----

    private const string Pro2 = "Xbox Wireless Controller (STANDARD GAMEPAD Vendor: 045e Product: 02e0)";

    [Fact]
    public void Id_is_parsed()
    {
        Assert.Equal("045e:02e0", PadTable.ParseId(Pro2));
        Assert.Equal("045e:02e0", PadTable.ParseId("x (Vendor: 045E Product: 02E0)"));
        Assert.Null(PadTable.ParseId("045e-02e0-Xbox"));
        Assert.Null(PadTable.ParseId(null));
    }

    [Theory]
    [InlineData(0, PadButton.A)]
    [InlineData(1, PadButton.B)]
    [InlineData(2, PadButton.X)]
    [InlineData(3, PadButton.Y)]
    [InlineData(4, PadButton.LB)]
    [InlineData(5, PadButton.RB)]
    [InlineData(8, PadButton.BackView)]
    [InlineData(9, PadButton.Start)]
    [InlineData(16, PadButton.Guide)]
    public void Pro2_and_other_standard_pads_use_the_standard_table(int index, PadButton expected)
    {
        Assert.Equal(expected, PadTable.Lookup(Pro2, index));
        Assert.Equal(expected, PadTable.Lookup("Some Pad (STANDARD GAMEPAD Vendor: 1234 Product: abcd)", index));
        Assert.Equal(expected, PadTable.Lookup(null, index));
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(10)]
    [InlineData(12)]
    [InlineData(15)]
    [InlineData(17)]
    public void Other_indices_are_not_logical_buttons(int index) => Assert.Null(PadTable.Lookup(Pro2, index));

    [Fact]
    public void Pro2_start_opens_settings_and_rb_turns_the_settings_page_while_it_is_nothing()
    {
        var map = new ControlsMap();
        Assert.Equal(NavCommand.OpenSettings, GamepadMap.FromButton(9, Pro2, map));
        Assert.Equal(NavCommand.Home, GamepadMap.FromButton(16, Pro2, map));
        // 0.6.26: LB and RB page the Settings grid while their saved action is the default, Nothing.
        Assert.Equal(NavCommand.PageNext, GamepadMap.FromButton(5, Pro2, map));
        Assert.Equal(NavCommand.PagePrevious, GamepadMap.FromButton(4, Pro2, map));
    }

    [Fact]
    public void Saved_map_changes_pad_buttons_but_the_dpad_always_moves()
    {
        var map = new ControlsMap();
        map.TrySet(PadButton.RB, ControlAction.Back);
        map.TrySet(PadButton.Start, ControlAction.Nothing);
        Assert.Equal(NavCommand.Back, GamepadMap.FromButton(5, Pro2, map));
        Assert.Null(GamepadMap.FromButton(9, Pro2, map));
        Assert.Equal(NavCommand.Up, GamepadMap.FromButton(12, Pro2, map));
        Assert.Equal(NavCommand.Down, GamepadMap.FromButton(13, Pro2, map));
        Assert.Equal(NavCommand.Left, GamepadMap.FromButton(14, Pro2, map));
        Assert.Equal(NavCommand.Right, GamepadMap.FromButton(15, Pro2, map));
    }

    [Fact]
    public void Js_has_no_8bitdo_drop_and_no_start_not_mapped_log()
    {
        var js = System.IO.File.ReadAllText(
            Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/js/input.js"));
        Assert.DoesNotContain("Start not mapped", js);
        Assert.DoesNotContain("02e0 Start", js);
        Assert.DoesNotContain("return false;\n      }\n      if (i === 9", js);
        Assert.Contains("BTN_TR", js);
        Assert.Contains("KEY_MENU", js);
    }
}
