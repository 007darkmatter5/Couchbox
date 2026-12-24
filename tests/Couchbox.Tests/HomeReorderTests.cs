using Couchbox.Launcher.Focus;
using Couchbox.Launcher.HomeTiles;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Home tile reordering (0.6.68): order merge, persistence, reorder state machine, tap vs hold.</summary>
public class HomeReorderTests
{
    private static LauncherNavigation Nav(int count, IReadOnlyList<string>? saved = null, List<IReadOnlyList<string>>? saves = null)
    {
        var pieces = Enumerable.Range(1, Math.Max(0, count - 2))
            .Select(i => new LauncherNavigation.PieceAppInfo($"app{i}", $"App {i}", $"/app{i}")).ToList();
        var nav = new LauncherNavigation
        {
            PieceAppsSource = () => pieces,
            HomeOrderSource = () => saved ?? [],
            HomeOrderSink = t => saves?.Add(t),
        };
        nav.RefreshPieceApps();
        return nav;
    }

    private static void Press(LauncherNavigation nav, params NavCommand[] commands)
    {
        foreach (var c in commands)
        {
            nav.Apply(c);
        }
    }

    // ---- HomeOrder.Merge ----

    [Fact]
    public void Merge_without_saved_keeps_natural_order()
        => Assert.Equal(["store", "a", "settings"], HomeOrder.Merge(null, ["store", "a", "settings"]));

    [Fact]
    public void Merge_follows_saved_order_and_Store_and_Settings_are_movable()
        => Assert.Equal(["settings", "a", "store"], HomeOrder.Merge(["settings", "a", "store"], ["store", "a", "settings"]));

    [Fact]
    public void Merge_appends_new_apps_to_the_end_without_scrambling()
        => Assert.Equal(["settings", "store", "a", "new"], HomeOrder.Merge(["settings", "store", "a"], ["store", "a", "new", "settings"]));

    [Fact]
    public void Merge_drops_removed_apps_and_ignores_unknown_and_repeated_ids()
        => Assert.Equal(["store", "settings"], HomeOrder.Merge(["gone", "store", "store", "", "settings", "nope"], ["store", "settings"]));

    [Fact]
    public void Merge_puts_missing_Store_and_Settings_back()
        => Assert.Equal(["a", "store", "settings"], HomeOrder.Merge(["a"], ["store", "a", "settings"]));

    [Fact]
    public void Merge_works_with_only_Store_and_Settings()
        => Assert.Equal(["settings", "store"], HomeOrder.Merge(["settings", "store"], ["store", "settings"]));

    // ---- Target / Move ----

    [Theory]
    [InlineData(0, 6, "left", 0)]
    [InlineData(0, 6, "right", 1)]
    [InlineData(5, 6, "right", 5)]
    [InlineData(1, 6, "down", 5)]
    [InlineData(3, 6, "down", 5)]
    [InlineData(4, 6, "up", 0)]
    [InlineData(1, 6, "up", 1)]
    [InlineData(4, 6, "down", 4)]
    [InlineData(0, 2, "down", 0)]
    public void Target_clamps_at_the_edges(int index, int count, string direction, int expected)
        => Assert.Equal(expected, HomeOrder.Target(index, count, 4, direction));

    [Fact]
    public void Move_shifts_the_tiles_between()
    {
        var tiles = new List<string> { "a", "b", "c", "d" };
        HomeOrder.Move(tiles, 0, 2);
        Assert.Equal(["b", "c", "a", "d"], tiles);
        HomeOrder.Move(tiles, 3, 0);
        Assert.Equal(["d", "b", "c", "a"], tiles);
    }

    // ---- Store: persistence ----

    [Fact]
    public void Store_round_trips_and_survives_a_new_instance()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbx-home-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new HomeOrderPaths { Directory = dir };
            Assert.Empty(new HomeOrderStore(paths).Load());
            new HomeOrderStore(paths).Save(["settings", "app1", "store"]);
            Assert.Equal(["settings", "app1", "store"], new HomeOrderStore(paths).Load());
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"tiles\":5}")]
    [InlineData("{}")]
    public void Store_reads_garbage_as_no_saved_order(string text)
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbx-home-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "home-order.json"), text);
            Assert.Empty(new HomeOrderStore(new HomeOrderPaths { Directory = dir }).Load());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Store_skips_non_string_entries()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbx-home-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "home-order.json"), "{\"tiles\":[\"store\",3,null,\"settings\"]}");
            Assert.Equal(["store", "settings"], new HomeOrderStore(new HomeOrderPaths { Directory = dir }).Load());
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    // ---- Navigation state machine ----

    [Fact]
    public void Saved_order_is_used_and_new_apps_append()
    {
        var nav = Nav(4, ["settings", "app1", "store"]);
        Assert.Equal(["settings", "app1", "store", "app2"], nav.Tiles);
    }

    [Fact]
    public void Select_without_reorder_still_opens_the_tile()
    {
        var nav = Nav(3);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Store, nav.Screen);
        Assert.False(nav.Reordering);
    }

    [Fact]
    public void Grab_move_right_then_Back_saves_and_exits_even_while_grabbed()
    {
        var saves = new List<IReadOnlyList<string>>();
        var nav = Nav(3, null, saves);
        nav.BeginReorder();
        Assert.True(nav.Reordering);
        Assert.Equal("store", nav.GrabbedId);
        Press(nav, NavCommand.Right);
        Assert.Equal(["app1", "store", "settings"], nav.Tiles);
        Assert.Equal("store", nav.FocusId);
        nav.Apply(NavCommand.Back);
        Assert.False(nav.Reordering);
        Assert.Null(nav.GrabbedId);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(["app1", "store", "settings"], Assert.Single(saves));
    }

    [Fact]
    public void Settings_can_move_before_Store_with_two_tiles()
    {
        var saves = new List<IReadOnlyList<string>>();
        var nav = Nav(2, null, saves);
        Press(nav, NavCommand.Right);
        Assert.Equal("settings", nav.FocusId);
        nav.BeginReorder();
        Press(nav, NavCommand.Left, NavCommand.Left, NavCommand.Down, NavCommand.Up);
        Assert.Equal(["settings", "store"], nav.Tiles);
        nav.Apply(NavCommand.Home);
        Assert.False(nav.Reordering);
        Assert.Equal(["settings", "store"], Assert.Single(saves));
    }

    [Fact]
    public void Select_drops_stays_in_reorder_mode_and_picks_up_another_tile()
    {
        var nav = Nav(4);
        nav.BeginReorder();
        Press(nav, NavCommand.Right);                 // store -> position 1
        nav.Apply(NavCommand.Select);                 // drop
        Assert.True(nav.Reordering);
        Assert.Null(nav.GrabbedId);
        Press(nav, NavCommand.Right);                 // focus moves, nothing is dragged
        Assert.Equal(["app1", "store", "app2", "settings"], nav.Tiles);
        Assert.Equal("app2", nav.FocusId);
        nav.Apply(NavCommand.Select);                 // pick up app2
        Assert.Equal("app2", nav.GrabbedId);
        Press(nav, NavCommand.Left, NavCommand.Left);
        Assert.Equal(["app2", "app1", "store", "settings"], nav.Tiles);
    }

    [Fact]
    public void Up_and_Down_move_a_tile_through_rows()
    {
        var nav = Nav(6);
        nav.BeginReorder();
        Press(nav, NavCommand.Down);
        Assert.Equal("store", nav.Tiles[4]);
        Press(nav, NavCommand.Up);
        Assert.Equal("store", nav.Tiles[0]);
    }

    [Fact]
    public void Reorder_does_not_open_tiles_or_settings()
    {
        var nav = Nav(3);
        nav.BeginReorder();
        Press(nav, NavCommand.OpenSettings, NavCommand.PageNext);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.True(nav.Reordering);
    }

    [Fact]
    public void Order_survives_a_new_navigation_through_the_store()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbx-home-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new HomeOrderStore(new HomeOrderPaths { Directory = dir });
            var nav = new LauncherNavigation { HomeOrderSource = store.Load, HomeOrderSink = store.Save };
            nav.RefreshPieceApps();
            nav.BeginReorder();
            Press(nav, NavCommand.Right, NavCommand.Back);
            var after = new LauncherNavigation { HomeOrderSource = store.Load };
            after.RefreshPieceApps();
            Assert.Equal(["settings", "store"], after.Tiles);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void BeginReorder_only_works_on_Home()
    {
        var nav = Nav(3);
        nav.Apply(NavCommand.Select);
        nav.BeginReorder();
        Assert.False(nav.Reordering);
    }

    // ---- SelectHold: tap vs hold ----

    private sealed class Manual : IDisposable
    {
        public Action? Fire;
        public bool Disposed;

        public IDisposable Schedule(TimeSpan span, Action action)
        {
            Fire = action;
            return this;
        }

        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void Short_press_is_a_tap_and_never_holds()
    {
        var holds = 0;
        var timer = new Manual();
        using var hold = new SelectHold(() => holds++, null, timer.Schedule);
        Assert.True(hold.Press("key:Enter"));
        Assert.Equal(HoldResult.Tap, hold.Release("key:Enter"));
        Assert.Equal(0, holds);
        Assert.True(timer.Disposed);
        Assert.False(hold.IsDown);
    }

    [Fact]
    public void Long_press_fires_once_and_the_release_is_not_a_tap()
    {
        var holds = 0;
        var timer = new Manual();
        using var hold = new SelectHold(() => holds++, null, timer.Schedule);
        hold.Press("key:Enter");
        timer.Fire!();
        timer.Fire!();
        Assert.Equal(1, holds);
        Assert.Equal(HoldResult.Held, hold.Release("key:Enter"));
    }

    [Fact]
    public void Key_repeat_and_other_sources_are_ignored_while_down()
    {
        var timer = new Manual();
        using var hold = new SelectHold(() => { }, null, timer.Schedule);
        Assert.True(hold.Press("pad:x:0"));
        Assert.False(hold.Press("pad:x:0"));
        Assert.False(hold.Press("key:Enter"));
        Assert.Equal(HoldResult.None, hold.Release("key:Enter"));
        Assert.Equal(HoldResult.Tap, hold.Release("pad:x:0"));
    }

    [Fact]
    public void Real_timer_fires_after_the_delay_and_not_before_a_quick_release()
    {
        using var fired = new ManualResetEventSlim();
        using var hold = new SelectHold(fired.Set, TimeSpan.FromMilliseconds(80));
        hold.Press("a");
        Assert.True(fired.Wait(2000));
        Assert.Equal(HoldResult.Held, hold.Release("a"));

        using var quick = new ManualResetEventSlim();
        using var tap = new SelectHold(quick.Set, TimeSpan.FromMilliseconds(300));
        tap.Press("b");
        Assert.Equal(HoldResult.Tap, tap.Release("b"));
        Assert.False(quick.Wait(500));
    }

    [Fact]
    public void Default_delay_is_about_600_ms()
        => Assert.Equal(600, SelectHold.DefaultDelay.TotalMilliseconds);

    // ---- Keys and files ----

    [Fact]
    public void Space_enter_and_numpad_enter_are_Select()
    {
        Assert.Equal(NavCommand.Select, KeyMap.FromKey(" "));
        Assert.Equal(NavCommand.Select, KeyMap.FromKey("Enter"));
        Assert.Equal(NavCommand.Select, KeyMap.FromKey("NumpadEnter"));
    }

    [Fact]
    public void Input_js_sends_key_up_and_gates_space_to_Home()
    {
        var js = File.ReadAllText(Path.Combine(Repo.Root(), "src/Couchbox.Launcher/wwwroot/js/input.js"));
        Assert.Contains("invokeMethodAsync(\"OnHold\")", js);
        Assert.Contains("HOLD_MS: 600", js);
        Assert.Contains("addEventListener(\"keyup\"", js);
        Assert.Contains("querySelector(\".tiles\")", js);
    }

    [Fact]
    public void Home_page_marks_the_grabbed_tile_and_shows_the_hint()
    {
        var razor = File.ReadAllText(Path.Combine(Repo.Root(), "src/Couchbox.Launcher/Components/Pages/Home.razor"));
        Assert.Contains("grabbed", razor);
        Assert.Contains("Select to drop or pick up", razor);
        Assert.Contains("Back to save", razor);
    }

    [Fact]
    public void Image_creates_the_home_state_directory()
    {
        var tmp = File.ReadAllText(Path.Combine(Repo.Root(), "image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        Assert.Contains("d /var/lib/couchbox/home 0700 couch couch -", tmp);
    }
}
