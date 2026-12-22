using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

public class LauncherNavigationTests
{
    private static LauncherNavigation AtStatus()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right); // Store -> Settings
        nav.Apply(NavCommand.Select); // Settings grid, Status is the first tile
        nav.Apply(NavCommand.Select);
        return nav;
    }

    [Fact]
    public void Home_starts_on_store()
    {
        var nav = new LauncherNavigation();

        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);
        Assert.Equal("/", nav.Path);
    }

    [Fact]
    public void Arrows_move_between_the_tiles()
    {
        var nav = new LauncherNavigation();

        nav.Apply(NavCommand.Right);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);

        // Settings is the last tile; Games has no tile until it is installed.
        nav.Apply(NavCommand.Right);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);

        nav.Apply(NavCommand.Left);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);

        nav.Apply(NavCommand.Left);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);

        // One row only: Up and Down stay put (see HomeGridTests for the grid).
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);

        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);
    }

    [Fact]
    public void Select_opens_the_focused_tile()
    {
        var nav = new LauncherNavigation();

        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Store, nav.Screen);
        Assert.Equal("/store", nav.Path);

        nav.Apply(NavCommand.Back);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal("/settings", nav.Path);
        Assert.Equal(LauncherNavigation.StatusMenuId, nav.MenuFocusId);

        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Status, nav.Screen);
        Assert.Equal("/status", nav.Path);
    }

    [Fact]
    public void Back_returns_home_and_keeps_the_highlight()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);

        nav.Apply(NavCommand.Back);

        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);
    }

    [Fact]
    public void Back_on_home_does_nothing()
    {
        var nav = new LauncherNavigation();

        nav.Apply(NavCommand.Back);

        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);
    }

    [Fact]
    public void Arrows_on_a_page_do_not_leave_it()
    {
        var nav = AtStatus();

        nav.Apply(NavCommand.Left);
        nav.Apply(NavCommand.Right);

        Assert.Equal(LauncherScreen.Status, nav.Screen);
    }

    [Fact]
    public void Home_order_is_store_then_retro_games_then_settings_last_and_no_status()
    {
        var nav = new LauncherNavigation();
        Assert.Equal(["store", "settings"], nav.Tiles);
        nav.SetGamesInstalled(true);
        Assert.Equal(["store", "games", "settings"], nav.Tiles);
        Assert.Equal(LauncherNavigation.SettingsId, nav.Tiles[^1]);
        Assert.DoesNotContain("status", nav.Tiles);
    }

    [Fact]
    public void Settings_grid_has_status_first_on_page_1_row_1_column_1()
    {
        var nav = new LauncherNavigation();
        Assert.Equal("status", nav.Menu[0]);
        Assert.Equal(["status", "updates", "network", "folders", "bluetooth", "sound", "controls", "background", "help", "pin", "diagnostic", "web", "notifications", "restart"], nav.Menu);
        Assert.Equal(0, SettingsGrid.PageOf(0));
        Assert.Equal(0, SettingsGrid.RowOf(0));
        Assert.Equal(0, SettingsGrid.ColOf(0));
        Assert.Equal(2, nav.MenuPageCount);
        Assert.Equal(LauncherNavigation.PinMenuIndex, nav.MenuIndexOf("pin"));
        Assert.Equal(LauncherNavigation.WebMenuIndex, nav.MenuIndexOf("web"));
    }

    [Fact]
    public void Esc_from_status_lands_on_the_settings_grid_with_status_focused()
    {
        var nav = AtStatus();

        nav.Apply(NavCommand.Back);

        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.StatusMenuId, nav.MenuFocusId);
    }

    [Fact]
    public void Home_key_from_status_goes_home()
    {
        var nav = AtStatus();

        nav.Apply(NavCommand.Home);

        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Status_is_not_reachable_without_the_pin()
    {
        var pin = new Couchbox.Launcher.Pin.PinSession();
        var nav = new LauncherNavigation(pin);
        Assert.False(pin.IsUnlocked);

        nav.SyncFromPath("/status");
        Assert.True(nav.NeedsPin);
        nav.SyncFromPath("/status/can-run");
        Assert.True(nav.NeedsPin);

        // Home does not need it; going to Status from the Settings grid does, like every Settings page.
        nav.SyncFromPath("/");
        Assert.False(nav.NeedsPin);
        nav.SyncFromPath("/settings");
        Assert.True(nav.NeedsPin);
    }

    [Fact]
    public void Status_asks_for_the_pin_again_after_a_visit_to_home()
    {
        var pin = new Couchbox.Launcher.Pin.PinSession();
        var nav = new LauncherNavigation(pin);
        nav.SyncFromPath("/status");
        nav.SyncFromPath("/");
        Assert.False(pin.IsUnlocked);
    }

    [Fact]
    public void Focus_saved_on_the_old_status_tile_or_a_stale_index_falls_back_to_a_valid_tile()
    {
        var nav = new LauncherNavigation();
        nav.SetGamesInstalled(true);
        nav.FocusTile(2); // Settings with games installed
        nav.SetGamesInstalled(false); // an install that goes away: index must be clamped
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);

        nav.FocusTile(99);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);
        nav.FocusTile(-5);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);

        // The old "status" id is gone from the home tiles and from the saved-path restore.
        Assert.DoesNotContain("status", nav.Tiles);
    }

    [Fact]
    public void Path_round_trip()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings");

        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal("/settings", nav.Path);

        nav.SyncFromPath("/");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }
}

public class InputMapTests
{
    [Theory]
    [InlineData("ArrowLeft", NavCommand.Left)]
    [InlineData("ArrowRight", NavCommand.Right)]
    [InlineData("ArrowUp", NavCommand.Up)]
    [InlineData("ArrowDown", NavCommand.Down)]
    [InlineData("Enter", NavCommand.Select)]
    [InlineData("NumpadEnter", NavCommand.Select)]
    [InlineData("Escape", NavCommand.Back)]
    public void Keyboard(string key, NavCommand expected)
    {
        Assert.Equal(expected, KeyMap.FromKey(key));
    }

    [Fact]
    public void Unknown_key_is_ignored()
    {
        Assert.Null(KeyMap.FromKey("a"));
        Assert.Null(KeyMap.FromKey(null));
    }

    [Fact]
    public void Xbox_buttons()
    {
        Assert.Equal(NavCommand.Select, GamepadMap.FromButton(0));
        Assert.Equal(NavCommand.Back, GamepadMap.FromButton(1));
        Assert.Equal(NavCommand.Up, GamepadMap.FromButton(12));
        Assert.Equal(NavCommand.Down, GamepadMap.FromButton(13));
        Assert.Equal(NavCommand.Left, GamepadMap.FromButton(14));
        Assert.Equal(NavCommand.Right, GamepadMap.FromButton(15));
        Assert.Null(GamepadMap.FromButton(2));
        Assert.Null(GamepadMap.FromButton(3));
    }

    [Fact]
    public void Left_stick_uses_a_dead_zone()
    {
        Assert.Null(GamepadMap.FromStick(0.2, -0.2));
        Assert.Equal(NavCommand.Left, GamepadMap.FromStick(-0.8, 0.1));
        Assert.Equal(NavCommand.Right, GamepadMap.FromStick(0.9, -0.1));
        Assert.Equal(NavCommand.Up, GamepadMap.FromStick(0.1, -0.9));
        Assert.Equal(NavCommand.Down, GamepadMap.FromStick(-0.1, 0.9));
    }

    [Fact]
    public void Held_input_fires_once()
    {
        var edge = new InputEdge();

        Assert.True(edge.Pressed("a", true));
        Assert.False(edge.Pressed("a", true));
        Assert.False(edge.Pressed("a", false));
        Assert.True(edge.Pressed("a", true));
    }
}
