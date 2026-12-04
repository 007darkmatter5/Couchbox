using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

public class LauncherNavigationTests
{
    [Fact]
    public void Home_starts_on_status()
    {
        var nav = new LauncherNavigation();

        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(LauncherNavigation.StatusId, nav.FocusId);
        Assert.Equal("/", nav.Path);
    }

    [Fact]
    public void Arrows_move_between_the_tiles()
    {
        var nav = new LauncherNavigation();

        nav.Apply(NavCommand.Right);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);

        nav.Apply(NavCommand.Right);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);

        // Games has no tile until it is installed.
        nav.Apply(NavCommand.Right);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);

        nav.Apply(NavCommand.Left);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);

        nav.Apply(NavCommand.Left);
        Assert.Equal(LauncherNavigation.StatusId, nav.FocusId);

        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);

        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.StatusId, nav.FocusId);
    }

    [Fact]
    public void Select_opens_the_focused_tile()
    {
        var nav = new LauncherNavigation();

        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Status, nav.Screen);
        Assert.Equal("/status", nav.Path);

        nav.Apply(NavCommand.Back);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal("/settings", nav.Path);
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
        Assert.Equal(LauncherNavigation.StatusId, nav.FocusId);
    }

    [Fact]
    public void Arrows_on_a_page_do_not_leave_it()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Select);

        nav.Apply(NavCommand.Left);
        nav.Apply(NavCommand.Right);

        Assert.Equal(LauncherScreen.Status, nav.Screen);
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
