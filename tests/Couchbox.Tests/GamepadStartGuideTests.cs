using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Controller Start opens Settings and Guide goes Home.</summary>
public class GamepadStartGuideTests
{
    private static string Js() =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/js/input.js"));

    [Theory]
    [InlineData(0, NavCommand.Select)]
    [InlineData(1, NavCommand.Back)]
    [InlineData(9, NavCommand.OpenSettings)]
    [InlineData(12, NavCommand.Up)]
    [InlineData(13, NavCommand.Down)]
    [InlineData(14, NavCommand.Left)]
    [InlineData(15, NavCommand.Right)]
    [InlineData(16, NavCommand.Home)]
    public void Buttons_map(int index, NavCommand expected) =>
        Assert.Equal(expected, GamepadMap.FromButton(index));

    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(17)]
    [InlineData(-1)]
    public void Other_buttons_do_nothing(int index) => Assert.Null(GamepadMap.FromButton(index));

    [Fact]
    public void Start_from_the_tiles_asks_for_the_pin()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.Apply(GamepadMap.FromButton(9)!.Value);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.True(nav.NeedsPin);
    }

    [Fact]
    public void Start_inside_settings_goes_to_the_menu_without_a_new_pin()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath("/settings");
        session.Unlock();
        nav.SyncFromPath("/settings/updates");
        nav.Apply(GamepadMap.FromButton(9)!.Value);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.True(session.IsUnlocked);
    }

    [Fact]
    public void Guide_from_a_settings_page_goes_to_the_tiles()
    {
        var nav = new LauncherNavigation(null);
        nav.SyncFromPath("/settings/network");
        nav.Apply(GamepadMap.FromButton(16)!.Value);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Js_only_uses_extra_buttons_on_standard_pads_and_no_longer_drops_start_on_the_8bitdo()
    {
        var js = Js();
        Assert.Contains("pad.mapping === \"standard\"", js);
        Assert.DoesNotContain("Start not mapped", js);
        Assert.DoesNotContain("045e Product: 02e0", js);
        Assert.DoesNotContain("warned045e", js);
        Assert.Contains("pad.id", js);
        // Edge detection: a held button is sent once.
        Assert.Contains("down && !was", js);
    }
}
