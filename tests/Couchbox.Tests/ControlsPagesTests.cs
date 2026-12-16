using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public class ControlsNavigationTests
{
    private static LauncherNavigation Nav(bool install, bool tailscale)
    {
        var nav = new LauncherNavigation();
        nav.SetInstallOffered(install);
        nav.SetTailscaleInstalled(tailscale);
        return nav;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Controls_comes_after_sound_output_which_follows_bluetooth_in_every_menu_variant(bool install, bool tailscale)
    {
        var nav = Nav(install, tailscale);
        var menu = nav.Menu.ToList();
        Assert.Equal(menu.IndexOf("bluetooth") + 1, menu.IndexOf("sound"));
        Assert.Equal(menu.IndexOf("sound") + 1, menu.IndexOf("controls"));
        Assert.Equal("background", menu[menu.IndexOf("controls") + 1]);
        Assert.Equal("help", menu[menu.IndexOf("controls") + 2]);
        Assert.Equal("pin", menu[menu.IndexOf("controls") + 3]);
        Assert.Equal(LauncherNavigation.ControlsMenuIndex, nav.MenuIndexOf("controls"));

        // Every entry after it still opens its own screen from its (shifted) position.
        nav.SyncFromPath("/settings");
        nav.FocusMenu(nav.MenuIndexOf("controls"));
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Controls, nav.Screen);
        Assert.Equal("/settings/controls", nav.Path);
    }

    [Fact]
    public void The_three_routes_are_settings_screens_behind_the_pin_with_controls_highlighted()
    {
        foreach (var path in new[] { "/settings/controls", "/settings/controls/mouse", "/settings/controls/controller" })
        {
            var nav = new LauncherNavigation(new PinSession());
            nav.SyncFromPath(path);
            Assert.True(nav.NeedsPin, path);
            Assert.Equal(path, nav.Path);
            Assert.Equal(LauncherNavigation.ControlsMenuId, nav.MenuFocusId);
        }
    }

    private static (LauncherNavigation Nav, ControlsPageModel Model) OnPage(string path, ControlsPageKind kind)
    {
        var dir = Path.Combine(Path.GetTempPath(), "cbx-ctlnav-" + Guid.NewGuid().ToString("N"));
        var nav = new LauncherNavigation();
        nav.SyncFromPath(path);
        var model = new ControlsPageModel(kind, new ControlsStore(new ControlsPaths { Directory = dir }), nav);
        nav.Page = model;
        return (nav, model);
    }

    [Fact]
    public void Back_goes_buttons_page_to_controls_to_the_settings_list()
    {
        var (nav, _) = OnPage("/settings/controls/controller", ControlsPageKind.Controller);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Controls, nav.Screen);
        Assert.Equal(1, nav.ControlsIndex);

        // The Controls page opens with that page's button highlighted.
        var store = new ControlsStore(new ControlsPaths { Directory = Path.Combine(Path.GetTempPath(), "cbx-ctlnav-" + Guid.NewGuid().ToString("N")) });
        Assert.Equal(1, new ControlsPageModel(ControlsPageKind.Menu, store, nav).Focus);

        var (mouseNav, _) = OnPage("/settings/controls/mouse", ControlsPageKind.Mouse);
        mouseNav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Controls, mouseNav.Screen);
        Assert.Equal(0, mouseNav.ControlsIndex);

        mouseNav.Page = new ControlsPageModel(ControlsPageKind.Menu, store, mouseNav);
        mouseNav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, mouseNav.Screen);
        Assert.Equal(LauncherNavigation.ControlsMenuId, mouseNav.MenuFocusId);
    }

    [Fact]
    public void Home_goes_to_the_tiles_and_menu_goes_to_the_settings_list()
    {
        var (nav, _) = OnPage("/settings/controls/mouse", ControlsPageKind.Mouse);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);

        var (nav2, _) = OnPage("/settings/controls/controller", ControlsPageKind.Controller);
        nav2.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Settings, nav2.Screen);
    }

    [Fact]
    public void Selecting_a_controls_button_opens_its_page()
    {
        var (nav, model) = OnPage("/settings/controls", ControlsPageKind.Menu);
        nav.Apply(NavCommand.Down);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.ControlsController, nav.Screen);
        Assert.Equal("/settings/controls/controller", nav.Path);
        Assert.Equal(1, model.Focus);
    }
}

public class ControlsPagesUiTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-controlsui-");

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private ControlsStore _store = null!;
    private FakeNavigationManager _fake = null!;

    private IRenderedComponent<MainLayout> Render<TPage>(string path, bool unlock = true)
        where TPage : IComponent
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddScoped<PadLights>();
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        _store = new ControlsStore(new ControlsPaths { Directory = Path.Combine(_tmp.FullName, "controls") });
        Services.AddSingleton(pins);
        Services.AddSingleton(_session);
        Services.AddSingleton(_store);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<TPage>(0);
                b.CloseComponent();
            })));
        if (unlock)
        {
            _session.Unlock();
            layout.Render();
        }

        return layout;
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static string[] Rows(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()).ToArray();

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    [Fact]
    public async Task Settings_opens_controls_from_its_entry_after_bluetooth()
    {
        var layout = Render<Settings>("/settings");
        // 0.6.26: a tile grid, eight to a page; Controls is the third tile of the second row (Sound output sits between Bluetooth and it).
        Assert.Equal(["Status", "Updates", "Network", "Network folders", "Bluetooth", "Sound output", "Controls", "Background"], layout.FindAll(".settings-tile").Select(b => b.TextContent.Trim()).ToArray());
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");

        Assert.Equal("Controls", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/controls", _fake.Uri);
        Assert.Equal(LauncherScreen.Controls, _nav.Screen);
    }

    [Fact]
    public void The_controls_page_has_three_buttons_and_the_settings_title()
    {
        var layout = Render<SettingsControls>("/settings/controls");
        Assert.Equal("Settings", layout.Find("h1.settings-title").TextContent.Trim());
        Assert.Equal(["Mouse buttons", "Controller buttons", "Remote buttons"], Rows(layout));
        Assert.Equal("Mouse buttons", Focused(layout));
    }

    [Fact]
    public async Task A_controls_button_opens_its_page_and_back_highlights_it_again()
    {
        var layout = Render<SettingsControls>("/settings/controls");
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/controls/controller", _fake.Uri);
        Assert.Equal(LauncherScreen.ControlsController, _nav.Screen);

        await Key(layout, "Escape");
        Assert.EndsWith("/settings/controls", _fake.Uri);
        Assert.Equal(1, _nav.ControlsIndex);
        await Key(layout, "Escape");
        Assert.EndsWith("/settings", _fake.Uri);
        Assert.Equal(LauncherNavigation.ControlsMenuId, _nav.MenuFocusId);
    }

    [Fact]
    public void The_mouse_page_lists_each_button_with_its_action_then_reset()
    {
        var layout = Render<SettingsControlsMouse>("/settings/controls/mouse");
        Assert.Equal(
            ["Left click: Select", "Right click: Back", "Middle click: Home", "Back button (side): Back", "Forward button (side): Nothing", "Reset to defaults"],
            Rows(layout));
        Assert.Equal("Left click: Select", Focused(layout));
        Assert.Empty(layout.FindAll("svg.pad-picture"));
    }

    [Fact]
    public void The_controller_page_lists_the_buttons_a_read_only_dpad_line_and_reset()
    {
        var layout = Render<SettingsControlsController>("/settings/controls/controller");
        Assert.Equal(
            ["A: Select", "B: Back", "X: Nothing", "Y: Nothing", "LB: Nothing", "RB: Nothing", "Back / View: Nothing", "Start: Settings", "Guide: Home", "Reset to defaults"],
            Rows(layout));
        Assert.Equal("D-pad: Moves the highlight", layout.Find(".controls-note").TextContent.Trim());
        Assert.Contains("D-pad: Moves the highlight", layout.Markup);
    }

    [Theory]
    [InlineData("/settings/controls", typeof(SettingsControls))]
    [InlineData("/settings/controls/mouse", typeof(SettingsControlsMouse))]
    [InlineData("/settings/controls/controller", typeof(SettingsControlsController))]
    public async Task Each_page_needs_the_pin_and_it_is_asked_once_per_visit(string path, Type page)
    {
        var layout = (IRenderedComponent<MainLayout>)typeof(ControlsPagesUiTests)
            .GetMethod(nameof(Render), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .MakeGenericMethod(page)
            .Invoke(this, [path, false])!;
        Assert.True(_nav.NeedsPin);
        Assert.Empty(layout.FindAll(".controls-row"));
        Assert.Empty(layout.FindAll(".controls-layout"));

        foreach (var digit in "1234")
        {
            await layout.InvokeAsync(() => layout.Instance.OnText(digit.ToString()));
        }

        Assert.True(_session.IsUnlocked);
        Assert.NotEmpty(layout.FindAll(".setting-button"));

        // Moving to another Settings page in the same visit does not ask again.
        _nav.SyncFromPath("/settings/controls/mouse");
        Assert.True(_session.IsUnlocked);

        // Home ends the visit.
        await Key(layout, "BrowserHome");
        Assert.False(_session.IsUnlocked);
    }

    [Fact]
    public async Task Select_steps_the_action_forward_and_wraps_and_saves_at_once()
    {
        var layout = Render<SettingsControlsMouse>("/settings/controls/mouse");
        await Key(layout, "ArrowDown"); // Right click: Back
        await Key(layout, "Enter");
        Assert.Equal("Right click: Home", Focused(layout));
        await Key(layout, "Enter");
        Assert.Equal("Right click: Settings", Focused(layout));
        await Key(layout, "Enter");
        Assert.Equal("Right click: Nothing", Focused(layout));
        await Key(layout, "Enter");
        Assert.Equal("Right click: Select", Focused(layout));
        await Key(layout, "Enter");
        Assert.Equal("Right click: Back", Focused(layout));

        await Key(layout, "Enter");
        Assert.Equal(ControlAction.Home, _store.Current.Get(MouseButton.Right));
        Assert.Contains("\"right\": \"home\"", File.ReadAllText(Path.Combine(_tmp.FullName, "controls", "controls.json")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Left_and_right_step_the_action_back_and_forward_and_up_down_move_between_rows()
    {
        var layout = Render<SettingsControlsMouse>("/settings/controls/mouse");
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown"); // Middle click: Home
        await Key(layout, "ArrowRight");
        Assert.Equal("Middle click: Settings", Focused(layout));
        await Key(layout, "ArrowLeft");
        await Key(layout, "ArrowLeft");
        Assert.Equal("Middle click: Back", Focused(layout));
        await Key(layout, "ArrowLeft");
        Assert.Equal("Middle click: Select", Focused(layout));
        await Key(layout, "ArrowLeft");
        Assert.Equal("Middle click: Nothing", Focused(layout));
        await Key(layout, "ArrowUp");
        Assert.Equal("Right click: Back", Focused(layout));
    }

    [Fact]
    public async Task A_change_that_leaves_no_back_or_select_is_refused_with_a_line_until_the_next_move()
    {
        var layout = Render<SettingsControlsController>("/settings/controls/controller");
        // A: Select -> Back -> Home -> Settings -> Nothing (B still has Back).
        for (var i = 0; i < 4; i++)
        {
            await Key(layout, "Enter");
        }

        Assert.Equal("A: Nothing", Focused(layout));
        Assert.Empty(layout.FindAll(".settings-status"));

        await Key(layout, "ArrowDown"); // B: Back, the last way out
        await Key(layout, "Enter");
        Assert.Equal("B: Back", Focused(layout));
        Assert.Equal(ControlAction.Back, _store.Current.Get(PadButton.B));
        Assert.Equal("Keep at least one button for Back or Select.", layout.Find(".settings-status").TextContent.Trim());

        await Key(layout, "ArrowDown");
        Assert.Empty(layout.FindAll(".settings-status"));
    }

    [Fact]
    public async Task Reset_to_defaults_resets_only_that_pages_device()
    {
        var layout = Render<SettingsControlsController>("/settings/controls/controller");
        var map = _store.Current.Clone();
        Assert.True(map.TrySet(MouseButton.Forward, ControlAction.Home));
        _store.Save(map);

        await Key(layout, "Enter"); // A -> Back
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter"); // X: Nothing -> Select
        Assert.Equal(ControlAction.Back, _store.Current.Get(PadButton.A));
        Assert.Equal(ControlAction.Select, _store.Current.Get(PadButton.X));

        for (var i = 0; i < 9; i++)
        {
            await Key(layout, "ArrowDown");
        }

        Assert.Equal("Reset to defaults", Focused(layout));
        await Key(layout, "Enter");
        Assert.Equal(ControlAction.Select, _store.Current.Get(PadButton.A));
        Assert.Equal(ControlAction.Nothing, _store.Current.Get(PadButton.X));
        Assert.Equal(ControlAction.Home, _store.Current.Get(MouseButton.Forward));
        Assert.Equal("A: Select", Rows(layout)[0]);
    }

    [Fact]
    public void A_left_click_on_a_row_steps_it_too()
    {
        var layout = Render<SettingsControlsMouse>("/settings/controls/mouse");
        layout.FindAll(".controls-row")[2].Click();
        Assert.Equal(ControlAction.Settings, _store.Current.Get(MouseButton.Middle));
        Assert.Equal("Middle click: Settings", Focused(layout));
    }

    [Fact]
    public void The_controller_page_draws_our_own_picture_with_no_wordmarks()
    {
        var layout = Render<SettingsControlsController>("/settings/controls/controller");
        var svg = layout.Find("svg.pad-picture");
        foreach (var id in new[] { "a", "b", "x", "y", "lb", "rb", "back", "start", "guide", "dpad-up", "dpad-down", "dpad-left", "dpad-right" })
        {
            Assert.NotEmpty(svg.QuerySelectorAll("#pad-" + id));
        }

        var text = svg.TextContent.Replace(" ", "").Replace("\n", "");
        Assert.Equal("YAXB", text);
        Assert.DoesNotContain("xbox", svg.OuterHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("microsoft", svg.OuterHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_pressed_pad_button_lights_its_shape_until_it_is_released()
    {
        var layout = Render<SettingsControlsController>("/settings/controls/controller");
        const string id = "STANDARD GAMEPAD Vendor: 045e Product: 02e0";
        await layout.InvokeAsync(() => layout.Instance.OnPadState(9, true, id)); // Start
        await layout.InvokeAsync(() => layout.Instance.OnPadState(12, true, id)); // d-pad up
        Assert.Contains("lit", layout.Find("#pad-start").ClassList);
        Assert.Contains("lit", layout.Find("#pad-dpad-up").ClassList);
        Assert.DoesNotContain("lit", layout.Find("#pad-a").ClassList);

        await layout.InvokeAsync(() => layout.Instance.OnPadState(9, false, id));
        Assert.DoesNotContain("lit", layout.Find("#pad-start").ClassList);
        Assert.Contains("lit", layout.Find("#pad-dpad-up").ClassList);
    }

    [Fact]
    public void The_pad_states_go_through_the_per_controller_table()
    {
        Assert.Equal("a", PadLights.NameFor(null, 0));
        Assert.Equal("back", PadLights.NameFor(null, 8));
        Assert.Equal("guide", PadLights.NameFor("Vendor: 045e Product: 02e0", 16));
        Assert.Equal("dpad-right", PadLights.NameFor(null, 15));
        Assert.Null(PadLights.NameFor(null, 6));
    }

    [Fact]
    public void Input_js_sends_release_as_well_as_press()
    {
        var js = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/js/input.js"));
        Assert.Contains("\"OnPadState\", i, down", js);
    }
}
