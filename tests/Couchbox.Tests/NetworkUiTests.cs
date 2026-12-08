using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Network;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public class KeyboardModelTests
{
    private static KeyboardModel Letters(string initial = "", bool secret = false) =>
        new("Test", initial, numeric: false, secret: secret);

    [Fact]
    public void Arrows_move_over_the_keys_and_stop_at_the_edges()
    {
        var kb = Letters();
        Assert.Equal("1", kb.Focused.Label);

        kb.Apply(NavCommand.Right);
        Assert.Equal("2", kb.Focused.Label);
        kb.Apply(NavCommand.Down);
        Assert.Equal("w", kb.Focused.Label);
        kb.Apply(NavCommand.Left);
        kb.Apply(NavCommand.Left);
        kb.Apply(NavCommand.Left);
        Assert.Equal("q", kb.Focused.Label);
        kb.Apply(NavCommand.Up);
        kb.Apply(NavCommand.Up);
        Assert.Equal("1", kb.Focused.Label);
    }

    [Fact]
    public void Enter_types_the_focused_key_and_backspace_deletes()
    {
        var kb = Letters();
        kb.Apply(NavCommand.Down);
        kb.Apply(NavCommand.Select);
        kb.Apply(NavCommand.Right);
        kb.Apply(NavCommand.Select);
        Assert.Equal("qw", kb.Text);

        kb.Click(3, 8); // backspace sits at the end of the fourth row
        Assert.Equal("q", kb.Text);
    }

    [Fact]
    public void Shift_gives_capitals_and_symbols_page_gives_symbols_and_space_works()
    {
        var kb = Letters();
        kb.Click(3, 0);
        kb.Click(1, 0);
        Assert.Equal("Q", kb.Text);

        kb.Click(3, 0);
        var bottom = kb.Rows.Count - 1;
        kb.Click(bottom, 0); // ?123
        Assert.Equal(KeyboardLayout.Symbols, kb.Layout);
        kb.Click(1, 1);
        Assert.EndsWith("@", kb.Text);

        var space = kb.Rows[kb.Rows.Count - 1].ToList().FindIndex(k => k.Action == KeyAction.Space);
        kb.Click(kb.Rows.Count - 1, space);
        Assert.EndsWith(" ", kb.Text);
        kb.Click(kb.Rows.Count - 1, 0); // ABC
        Assert.Equal(KeyboardLayout.Letters, kb.Layout);
    }

    [Fact]
    public void Password_keyboard_hides_text_until_show_is_pressed()
    {
        var kb = Letters("secret1!", secret: true);
        Assert.Equal("••••••••", kb.Display);

        var last = kb.Rows.Count - 1;
        kb.Click(last, kb.Rows[last].ToList().FindIndex(k => k.Action == KeyAction.Reveal));

        Assert.Equal("secret1!", kb.Display);
        Assert.Contains(kb.Rows[last], k => k.Label == "Hide");
    }

    [Fact]
    public void Non_password_keyboards_have_no_show_key()
    {
        Assert.DoesNotContain(Letters().Rows[^1], k => k.Action == KeyAction.Reveal);
    }

    [Fact]
    public void Numeric_layout_has_digits_dot_backspace_and_done_only()
    {
        var kb = new KeyboardModel("IP", "", numeric: true, secret: false);

        var labels = kb.Rows.SelectMany(r => r).Select(k => k.Label).ToArray();

        Assert.Equal(new[] { "1", "2", "3", "4", "5", "6", "7", "8", "9", ".", "0", "⌫", "Done" }, labels);
        Assert.False(kb.TypeFromKeyboard("a"));
        Assert.True(kb.TypeFromKeyboard("7"));
        Assert.True(kb.TypeFromKeyboard("."));
        Assert.Equal("7.", kb.Text);
    }

    [Fact]
    public void Physical_keyboard_types_and_backspaces()
    {
        var kb = Letters("ab");

        Assert.True(kb.TypeFromKeyboard("C"));
        Assert.True(kb.TypeFromKeyboard("Backspace"));
        Assert.True(kb.TypeFromKeyboard("!"));
        Assert.False(kb.TypeFromKeyboard("Tab"));

        Assert.Equal("ab!", kb.Text);
    }

    [Fact]
    public void Done_and_Esc_are_reported()
    {
        var kb = Letters();
        Assert.Equal(KeyboardOutcome.Cancelled, kb.Apply(NavCommand.Back));

        var kb2 = Letters();
        var last = kb2.Rows.Count - 1;
        Assert.Equal(KeyboardOutcome.Done, kb2.Click(last, kb2.Rows[last].Count - 1));
    }
}

public class SettingsMenuNavigationTests
{
    [Fact]
    public void Menu_arrows_move_between_updates_network_and_help()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);

        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.UpdatesMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.NetworkMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.FoldersMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.BluetoothMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.ControlsMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.BoxArtMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.BackgroundMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.HelpMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.PinMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.DiagnosticMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.WebMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.WebMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.DiagnosticMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.PinMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.HelpMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.BackgroundMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.BoxArtMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.ControlsMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.BluetoothMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.FoldersMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.NetworkMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Up);
        Assert.Equal(LauncherNavigation.UpdatesMenuId, nav.MenuFocusId);
    }

    [Fact]
    public void Enter_opens_the_entry_and_Esc_returns_with_the_same_entry_highlighted()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        nav.Apply(NavCommand.Down);

        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Network, nav.Screen);
        Assert.Equal("/settings/network", nav.Path);

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.NetworkMenuId, nav.MenuFocusId);

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);
    }

    [Fact]
    public void Updates_keeps_its_buttons_and_path()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        nav.Apply(NavCommand.Select);

        Assert.Equal("/settings/updates", nav.Path);
        nav.Apply(NavCommand.Down);
        Assert.Equal(LauncherNavigation.UpdateButtonId, nav.SettingsFocusId);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.UpdatesMenuId, nav.MenuFocusId);
    }

    [Fact]
    public void Opening_settings_again_starts_on_updates()
    {
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Select);
        nav.Apply(NavCommand.Down);
        nav.Apply(NavCommand.Back);

        nav.Apply(NavCommand.Select);

        Assert.Equal(LauncherNavigation.UpdatesMenuId, nav.MenuFocusId);
    }

    [Fact]
    public void Paths_set_the_menu_highlight()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/network");
        Assert.Equal(LauncherScreen.Network, nav.Screen);
        Assert.Equal(LauncherNavigation.NetworkMenuId, nav.MenuFocusId);
        nav.SyncFromPath("/settings/updates");
        Assert.Equal(LauncherNavigation.UpdatesMenuId, nav.MenuFocusId);
    }
}

public class NetworkViewModelTests
{
    private readonly ManualTime _time = new();
    private readonly MockNetClient _client;
    private readonly NetworkViewModel _vm;

    public NetworkViewModelTests()
    {
        _client = new MockNetClient(_time);
        _vm = new NetworkViewModel(_client);
        _vm.RefreshAsync().GetAwaiter().GetResult();
    }

    private async Task Go(string id)
    {
        for (var i = 0; i < 30 && _vm.FocusId != id; i++)
        {
            _vm.Handle(NavCommand.Down);
        }

        Assert.Equal(id, _vm.FocusId);
        _vm.Handle(NavCommand.Select);
        await _vm.Work;
    }

    private void Type(string text)
    {
        foreach (var c in text)
        {
            Assert.True(_vm.HandleText(c.ToString()));
        }
    }

    private async Task Done()
    {
        var kb = _vm.Keyboard!;
        for (var r = 0; r < kb.Rows.Count; r++)
        {
            var c = kb.Rows[r].ToList().FindIndex(k => k.Action == KeyAction.Done);
            if (c >= 0)
            {
                _vm.ClickKey(r, c);
                break;
            }
        }

        await _vm.Work;
    }

    [Fact]
    public void Overview_has_one_set_of_buttons_per_connection()
    {
        Assert.Equal(
            new[] { "settings:eth0", "choose:wlan0", "forget:wlan0", "settings:wlan0" },
            _vm.Items.Select(i => i.Id).ToArray());
        Assert.Equal("settings:eth0", _vm.FocusId);
    }

    [Fact]
    public async Task Wifi_list_then_password_keyboard_then_join()
    {
        await Go("choose:wlan0");
        Assert.Equal(NetView.Wifi, _vm.View);
        Assert.Equal(5, _vm.Scan!.Networks.Length);

        await Go("net:1"); // Neighbor 5G, secured, not saved
        Assert.NotNull(_vm.Keyboard);
        Assert.True(_vm.Keyboard!.Secret);
        Type("goodpassword");
        await Done();

        Assert.Equal(NetView.Overview, _vm.View);
        Assert.Equal("Connected", _vm.Message);
        Assert.Equal("Neighbor 5G", _vm.Interface("wlan0")!.Ssid);
    }

    [Fact]
    public async Task Wrong_password_says_so_and_asks_again()
    {
        await Go("choose:wlan0");
        await Go("net:1");
        Type("wrongpass");
        await Done();

        Assert.Equal("Wrong password, try again.", _vm.Message);
        Assert.True(_vm.MessageIsError);
        Assert.NotNull(_vm.Keyboard);
        Assert.Equal(string.Empty, _vm.Keyboard!.Text);
    }

    [Fact]
    public async Task A_short_password_is_caught_before_asking_the_service()
    {
        await Go("choose:wlan0");
        await Go("net:1");
        Type("abc");
        await Done();

        Assert.Equal("Wi-Fi passwords are 8 to 63 characters.", _vm.Message);
        Assert.Equal("abc", _vm.Keyboard!.Text);
    }

    [Fact]
    public async Task Open_and_saved_networks_join_without_a_password_and_failures_are_friendly()
    {
        await Go("choose:wlan0");
        await Go("net:2"); // CoffeeShop Guest: open
        Assert.Null(_vm.Keyboard);
        Assert.Equal("Connected", _vm.Message);

        await Go("choose:wlan0");
        await Go("net:3"); // Hallway: secured, so it asks for a password first
        Type("longenough1");
        await Done();
        Assert.Equal("Couldn't connect.", _vm.Message);
        Assert.Equal(NetView.Wifi, _vm.View);

        await Go("net:4"); // Corp (work)
        Assert.Equal("Couchbox can't join this kind of network.", _vm.Message);
    }

    [Fact]
    public async Task Forget_this_network_signs_out_of_it()
    {
        await Go("forget:wlan0");

        Assert.Null(_vm.Interface("wlan0")!.Ssid);
        Assert.DoesNotContain(_vm.Items, i => i.Id == "forget:wlan0");
    }

    [Fact]
    public async Task Esc_leaves_one_level_at_a_time_and_the_keyboard_keeps_the_old_value()
    {
        await Go("settings:eth0");
        Assert.Equal(NetView.Connection, _vm.View);
        await Go("manual");
        Assert.Equal(NetView.Manual, _vm.View);
        Assert.Equal("192.168.1.42", _vm.Fields["address"]);

        _vm.Handle(NavCommand.Select); // open the IP address keyboard
        Assert.NotNull(_vm.Keyboard);
        Type("9");
        Assert.True(_vm.Handle(NavCommand.Back));
        Assert.Null(_vm.Keyboard);
        Assert.Equal("192.168.1.42", _vm.Fields["address"]);
        Assert.Equal(NetView.Manual, _vm.View);

        Assert.True(_vm.Handle(NavCommand.Back));
        Assert.Equal(NetView.Overview, _vm.View);
        Assert.False(_vm.Handle(NavCommand.Back)); // the page itself is left by the launcher
    }

    [Fact]
    public async Task Done_on_the_keyboard_changes_the_field()
    {
        await Go("settings:eth0");
        await Go("manual");
        _vm.Handle(NavCommand.Select);
        for (var i = 0; i < 20; i++)
        {
            _vm.HandleText("Backspace");
        }

        Type("192.168.1.77");
        await Done();

        Assert.Null(_vm.Keyboard);
        Assert.Equal("192.168.1.77", _vm.Fields["address"]);
        Assert.Equal("f:address", _vm.FocusId);
    }

    [Fact]
    public async Task Bad_manual_values_show_errors_next_to_the_fields_and_nothing_is_sent()
    {
        await Go("settings:eth0");
        await Go("manual");
        _vm.Fields["gateway"] = "10.0.0.1";

        await Go("apply");

        Assert.Equal(NetView.Manual, _vm.View);
        Assert.Equal("The gateway has to be on the same network as the IP address.", _vm.FieldErrors["gateway"]);
        Assert.Equal("f:gateway", _vm.FocusId);
        Assert.Null((await _client.GetStatusAsync())!.Pending);
    }

    [Fact]
    public async Task A_manual_change_that_does_not_work_goes_back_by_itself()
    {
        await Go("settings:eth0");
        await Go("manual");
        _vm.Fields["address"] = "192.168.1.60";
        _vm.Fields["gateway"] = "192.168.1.254";
        await Go("apply");

        await _vm.RefreshAsync();
        Assert.NotNull(_vm.Status!.Pending);
        Assert.Equal("keep", _vm.FocusId);
        Assert.Equal("192.168.1.60", _vm.Interface("eth0")!.Address);

        _time.Advance(TimeSpan.FromSeconds(61));
        await _vm.RefreshAsync();

        Assert.Null(_vm.Status!.Pending);
        Assert.True(_vm.Status.Reverted);
        Assert.Equal(ConnectionMode.Automatic, _vm.Interface("eth0")!.Mode);
        Assert.Equal("192.168.1.42", _vm.Interface("eth0")!.Address);
    }

    [Fact]
    public async Task Settings_that_look_fine_still_go_back_if_nobody_presses_keep()
    {
        await Go("settings:eth0");
        await Go("manual");
        _vm.Fields["address"] = "192.168.1.60"; // same gateway and DNS as before: everything would work
        await Go("apply");
        await _vm.RefreshAsync();
        Assert.Equal(60, _vm.Status!.Pending!.SecondsLeft);
        Assert.Equal("Trying the new settings…", _vm.Message);

        _time.Advance(TimeSpan.FromSeconds(30));
        await _vm.RefreshAsync();
        Assert.Equal(30, _vm.Status!.Pending!.SecondsLeft);

        _time.Advance(TimeSpan.FromSeconds(31));
        await _vm.RefreshAsync();

        Assert.Null(_vm.Status!.Pending);
        Assert.True(_vm.Status.Reverted);
        Assert.Equal(ConnectionMode.Automatic, _vm.Interface("eth0")!.Mode);
        Assert.Null(_vm.Message); // "Trying the new settings…" goes away once the trial is over
    }

    [Fact]
    public async Task Keep_these_settings_confirms()
    {
        await Go("settings:eth0");
        await Go("manual");
        _vm.Fields["address"] = "192.168.1.60";
        await Go("apply");
        await _vm.RefreshAsync();

        await Go("keep");

        Assert.Null(_vm.Status!.Pending);
        _time.Advance(TimeSpan.FromMinutes(2));
        await _vm.RefreshAsync();
        Assert.Equal(ConnectionMode.Manual, _vm.Interface("eth0")!.Mode);
    }

    [Fact]
    public async Task Automatic_is_one_press_away()
    {
        await Go("settings:eth0");
        await Go("manual");
        _vm.Fields["address"] = "192.168.1.60";
        await Go("apply");
        await _vm.RefreshAsync();

        await Go("settings:eth0");
        _vm.Handle(NavCommand.Up); // the highlight starts on Manual, the current setting
        await Go("auto");

        Assert.Equal(ConnectionMode.Automatic, _vm.Interface("eth0")!.Mode);
        Assert.Null(_vm.Status!.Pending);
    }

    [Fact]
    public async Task Mouse_clicks_work_like_Enter()
    {
        _vm.Activate("choose:wlan0");
        await _vm.Work;

        Assert.Equal(NetView.Wifi, _vm.View);
        Assert.Equal("net:0", _vm.FocusId);
    }

    [Fact]
    public async Task No_wifi_adapter()
    {
        var vm = new NetworkViewModel(new MockNetClient(_time, wifi: false));
        await vm.RefreshAsync();

        Assert.False(vm.Status!.HasWifi);
        Assert.Equal(new[] { "settings:eth0" }, vm.Items.Select(i => i.Id).ToArray());
    }

    [Fact]
    public async Task A_missing_service_is_handled()
    {
        var vm = new NetworkViewModel(new SocketNetClient(new NetPaths { SocketDir = "/nonexistent-couchbox" }));
        await vm.RefreshAsync();

        Assert.True(vm.Unavailable);
        Assert.Equal(new[] { "retry" }, vm.Items.Select(i => i.Id).ToArray());
    }
}

public class NetworkPagesTests : TestContext
{
    private static readonly NavCommand[] ToMenu = [NavCommand.Right, NavCommand.Select];

    private static readonly NavCommand[] ToNetwork = [NavCommand.Right, NavCommand.Select, NavCommand.Down, NavCommand.Select];

    // Arrive the way a person does: press keys on the tiles, then the router shows the page.
    private (IRenderedComponent<MainLayout> layout, FakeNavigationManager nav, LauncherNavigation tiles) Render<TPage>(
        MockNetClient client, string path, NavCommand[] steps)
        where TPage : IComponent
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton<INetClient>(client);
        var tiles = Services.GetRequiredService<LauncherNavigation>();
        foreach (var step in steps)
        {
            tiles.Apply(step);
        }

        var nav = Services.GetRequiredService<FakeNavigationManager>();
        nav.NavigateTo(path);
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<TPage>(0);
                b.CloseComponent();
            })));
        return (layout, nav, tiles);
    }

    [Fact]
    public async Task The_settings_menu_lists_updates_and_network_and_opens_them()
    {
        var (layout, nav, tiles) = Render<Settings>(new MockNetClient(), "/settings", ToMenu);

        Assert.Equal(new[] { "Updates", "Network", "Network folders", "Bluetooth", "Controls", "Box art", "Background", "Help improve Couchbox", "Parental PIN", "Diagnostic mode", "Web settings" }, layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()).ToArray());
        Assert.Equal("Updates", layout.Find(".setting-button.focused").TextContent.Trim());

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        Assert.Equal("Network", layout.Find(".setting-button.focused").TextContent.Trim());
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        Assert.EndsWith("/settings/network", nav.Uri);
        Assert.Equal(LauncherScreen.Network, tiles.Screen);
    }

    [Fact]
    public void Clicking_a_menu_entry_opens_it()
    {
        var (layout, nav, _) = Render<Settings>(new MockNetClient(), "/settings", ToMenu);

        layout.FindAll(".setting-button")[0].Click();

        Assert.EndsWith("/settings/updates", nav.Uri);
    }

    [Fact]
    public void The_network_page_shows_each_connection_with_all_its_numbers()
    {
        var (layout, _, _) = Render<SettingsNetwork>(new MockNetClient(), "/settings/network", ToNetwork);

        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".net-card").Count));
        var text = layout.Markup;
        Assert.Contains("Wired", text);
        Assert.Contains("Wi-Fi", text);
        Assert.Contains("Home Wi-Fi", text);
        Assert.Contains("192.168.1.42", text);
        Assert.Contains("255.255.255.0", text);
        Assert.Contains("Automatic", text);
        Assert.Contains("Connected", text);
        Assert.DoesNotContain("wlan0", text);
        Assert.DoesNotContain("eth0", text);
        Assert.DoesNotContain("DHCP", text);
    }

    [Fact]
    public void Without_a_wifi_adapter_the_page_says_so_plainly()
    {
        var (layout, _, _) = Render<SettingsNetwork>(new MockNetClient(wifi: false), "/settings/network", ToNetwork);

        layout.WaitForAssertion(() => Assert.Contains("This Couchbox has no Wi-Fi.", layout.Markup));
        Assert.DoesNotContain("Choose a Wi-Fi network", layout.Markup);
    }

    [Fact]
    public async Task Arrows_and_Enter_drive_the_page_and_Esc_goes_back_a_level_then_to_the_menu()
    {
        var (layout, _, tiles) = Render<SettingsNetwork>(new MockNetClient(), "/settings/network", ToNetwork);
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".net-card").Count));

        Assert.Equal("Change settings", layout.Find(".setting-button.focused").TextContent.Trim());
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.Contains("Automatic gets everything", layout.Markup));

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".net-card").Count));
        Assert.Equal(LauncherScreen.Network, tiles.Screen);

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));
        Assert.Equal(LauncherScreen.Settings, tiles.Screen);
        Assert.Equal(LauncherNavigation.NetworkMenuId, tiles.MenuFocusId);
    }

    [Fact]
    public async Task The_on_screen_keyboard_opens_highlights_a_key_and_types_with_Enter()
    {
        var (layout, _, _) = Render<SettingsNetwork>(new MockNetClient(), "/settings/network", ToNetwork);
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".net-card").Count));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false)); // wired: Change settings
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false)); // Manual
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        layout.WaitForAssertion(() => Assert.Contains("Subnet mask", layout.Markup));

        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false)); // IP address field

        Assert.Equal("1", layout.Find(".osk-key.focused").TextContent.Trim());
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        Assert.Contains("1", layout.Find(".osk-text").TextContent);
        await layout.InvokeAsync(() => layout.Instance.OnText("Backspace"));
        await layout.InvokeAsync(() => layout.Instance.OnText("5"));
        Assert.Contains("192.168.1.425", layout.Find(".osk-text").TextContent);

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));
        Assert.Empty(layout.FindAll(".osk"));
        Assert.Contains("192.168.1.42", layout.Markup);
    }
}
