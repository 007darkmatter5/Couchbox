using System.Text.RegularExpressions;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Bluetooth;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// Settings > Bluetooth rendered inside the real layout: every screen and its wording, arrows / D-pad / Enter / A /
/// Esc / B, the Forget question, cancel on leave, and no addresses or jargon anywhere in the markup.
/// </summary>
public class BluetoothUiTests : TestContext
{
    private static readonly Regex Mac = new(@"(?i)\b[0-9a-f]{2}([:\-_])[0-9a-f]{2}(\1[0-9a-f]{2}){4}\b", RegexOptions.Compiled);
    private static readonly Regex Jargon = new(@"(?i)bluez|bluetoothctl|hci0|org\.bluez|/dev_|mock-", RegexOptions.Compiled);

    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-btui-");
    private MockBtClient _client = new() { PollsPerDevice = 1000 };
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private FakeNavigationManager _fake = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private IRenderedComponent<MainLayout> Render(string path = "/settings/bluetooth", MockBtClient? client = null, bool unlock = true)
    {
        _client = client ?? _client;
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var store = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        store.Create("1234");
        _session = new PinSession();
        Services.AddSingleton(store);
        Services.AddSingleton(_session);
        Services.AddSingleton<IFolderClient>(new MockFolderClient());
        Services.AddSingleton<IBtClient>(_client);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<SettingsBluetooth>(0);
                b.CloseComponent();
            })));
        if (unlock)
        {
            _session.Unlock();
            layout.Render();
        }

        return layout;
    }

    private BluetoothViewModel Vm => (BluetoothViewModel)_nav.Page!;

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static Task Pad(IRenderedComponent<MainLayout> layout, int button) =>
        layout.InvokeAsync(() => layout.Instance.OnPadButton(button));

    private static string[] Buttons(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".net-scroll button").Select(b => Collapse(b.TextContent)).ToArray();

    private static string Focused(IRenderedComponent<MainLayout> layout) => Collapse(layout.Find(".net-scroll .setting-button.focused").TextContent);

    private static string Collapse(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static string Body(IRenderedComponent<MainLayout> layout) => Collapse(layout.Find(".net-scroll").TextContent);

    private async Task Open(IRenderedComponent<MainLayout> layout)
    {
        await layout.InvokeAsync(() => Vm.TickAsync());
        layout.Render();
    }

    private async Task Tick(IRenderedComponent<MainLayout> layout, int count = 1)
    {
        for (var i = 0; i < count; i++)
        {
            await layout.InvokeAsync(() => Vm.TickAsync());
        }

        layout.Render();
    }

    private static void AssertClean(IRenderedComponent<MainLayout> layout)
    {
        var markup = layout.Markup;
        Assert.DoesNotMatch(Mac, markup);
        Assert.DoesNotMatch(Jargon, markup);
    }

    // ---- Screens

    [Fact]
    public async Task The_list_has_the_heading_add_a_device_first_and_a_row_per_device_with_kind_state_and_battery()
    {
        var layout = Render();
        await Open(layout);
        Assert.Equal("Bluetooth", layout.Find("h1").TextContent.Trim());
        Assert.Equal("Add a device", Focused(layout));
        var buttons = Buttons(layout);
        Assert.Equal("Add a device", buttons[0]);
        Assert.Equal("Xbox Wireless Controller controller · Connected · Battery 80%", buttons[1]);
        Assert.Equal("DualSense Wireless Controller controller · Connected · Battery 40%", buttons[2]);
        Assert.Equal("Logitech K380 keyboard · Not connected", buttons[3]);
        AssertClean(layout);
    }

    [Fact]
    public async Task An_empty_list_says_so_and_a_pad_and_a_keyboard_are_only_kinds_in_words()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1000 });
        await layout.InvokeAsync(async () =>
        {
            foreach (var id in new[] { "mock-xbox", "mock-dualsense", "mock-k380" })
            {
                await _client.ForgetAsync(id);
            }
        });
        await Open(layout);
        Assert.Equal(new[] { "Add a device" }, Buttons(layout));
        Assert.Contains("No devices yet. Choose Add a device.", Body(layout));
    }

    [Fact]
    public async Task No_radio_shows_the_two_sentences_and_back_only()
    {
        var layout = Render(client: new MockBtClient(radio: false));
        await Open(layout);
        Assert.Contains("This box has no Bluetooth, or it isn't ready.", Body(layout));
        Assert.Contains("Wired controllers and USB receivers still work.", Body(layout));
        Assert.Equal(new[] { "Back" }, Buttons(layout));
        Assert.Equal("Back", Focused(layout));
        AssertClean(layout);
    }

    [Fact]
    public async Task Back_on_the_no_radio_screen_goes_to_settings_with_enter_with_a_click_and_with_escape()
    {
        var layout = Render(client: new MockBtClient(radio: false));
        await Open(layout);
        await Key(layout, "Enter");
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);

        var clicked = new BluetoothUiTests();
        try
        {
            var other = clicked.Render(client: new MockBtClient(radio: false));
            await clicked.Open(other);
            await other.InvokeAsync(() => other.Find(".net-scroll button").Click());
            Assert.Equal(LauncherScreen.Settings, clicked._nav.Screen);
        }
        finally
        {
            clicked.Dispose();
        }

        var third = new BluetoothUiTests();
        try
        {
            var l3 = third.Render(client: new MockBtClient(radio: false));
            await third.Open(l3);
            await Key(l3, "Escape");
            Assert.Equal(LauncherScreen.Settings, third._nav.Screen);
        }
        finally
        {
            third.Dispose();
        }
    }

    [Fact]
    public async Task Add_a_device_shows_the_help_the_looking_line_and_cancel_focused_until_something_shows_up()
    {
        var layout = Render();
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        layout.Render();

        var body = Body(layout);
        Assert.Contains("Put your device in pairing mode, then wait. This box is looking for devices.", body);
        Assert.Contains("Xbox: hold the pairing button on the front until the light blinks fast. PlayStation: hold the PlayStation and Share buttons together. 8BitDo and others: use the device's own pairing switch.", body);
        Assert.Contains("Looking for devices…", body);
        Assert.Equal(new[] { "Cancel" }, Buttons(layout));
        Assert.Equal("Cancel", Focused(layout));
        AssertClean(layout);
    }

    [Fact]
    public async Task Add_card_scrolls_only_the_found_list_and_keeps_cancel_outside_it()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 5);

        var card = layout.Find("section.bt-add-card");
        var list = card.QuerySelector(".bt-found-list")!;
        Assert.Equal(5, list.QuerySelectorAll("button").Length);
        Assert.DoesNotContain("Cancel", Collapse(list.TextContent));
        var cancel = card.QuerySelectorAll("button").Last();
        Assert.Equal("Cancel", Collapse(cancel.TextContent));
        Assert.False(list.Contains(cancel));
    }

    [Fact]
    public async Task Add_a_device_row_sits_in_its_own_bt_add_block_above_the_list()
    {
        var layout = Render();
        await Open(layout);
        var add = layout.Find(".net-buttons.bt-add");
        Assert.Equal("Add a device", Collapse(add.TextContent));
    }

    [Fact]
    public async Task Found_devices_appear_as_rows_with_their_kind_and_cancel_stays_last()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 5);

        Assert.Equal(
            new[]
            {
                "Wireless Keyboard keyboard", "Sony WH-1000XM5 headphones", "Smart TV Remote remote",
                "Kitchen Speaker speaker", "Game Pad controller", "Cancel",
            },
            Buttons(layout));
        Assert.Equal("Wireless Keyboard keyboard", Focused(layout));
        AssertClean(layout);
    }

    [Fact]
    public async Task Choosing_the_keyboard_shows_pairing_then_the_big_number_to_type()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 1);
        await Key(layout, "Enter");
        await Vm.Work;
        layout.Render();
        Assert.Contains("Pairing with Wireless Keyboard…", Body(layout));
        Assert.Equal(new[] { "Cancel" }, Buttons(layout));

        await Tick(layout, 2);
        Assert.Contains("Type this number on the keyboard, then press Enter.", Body(layout));
        Assert.Equal("482913", layout.Find(".bt-code").TextContent.Trim());
        Assert.Equal(new[] { "Cancel" }, Buttons(layout));
        AssertClean(layout);
    }

    [Fact]
    public async Task A_device_that_shows_a_number_gets_the_question_with_yes_and_no_and_both_work_with_the_keys()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 5);
        for (var i = 0; i < 3; i++)
        {
            await Key(layout, "ArrowDown");
        }

        Assert.Equal("Kitchen Speaker speaker", Focused(layout));
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 2);

        Assert.Contains("Does the device show this number?", Body(layout));
        Assert.Equal("730264", layout.Find(".bt-code").TextContent.Trim());
        Assert.Equal(new[] { "Yes", "No" }, Buttons(layout));
        Assert.Equal("Yes", Focused(layout));
        await Key(layout, "ArrowRight");
        Assert.Equal("No", Focused(layout));
        await Key(layout, "ArrowLeft");
        await Key(layout, "Enter");
        await Vm.Work;
        layout.Render();
        Assert.Contains("Paired. You can use it now.", Body(layout));
    }

    [Fact]
    public async Task Success_for_headphones_warns_about_lag_and_says_sound_is_not_ready_but_never_claims_it_works()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 2);
        await Key(layout, "ArrowDown");
        Assert.Equal("Sony WH-1000XM5 headphones", Focused(layout));
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 2);

        var body = Body(layout);
        Assert.Contains("Paired. You can use it now.", body);
        Assert.Contains("Bluetooth sound can lag in games. For play, a cable or the TV speakers is better.", body);
        Assert.Contains("Sound over Bluetooth isn't ready on this box yet.", body);
        Assert.Equal(new[] { "OK" }, Buttons(layout));
        AssertClean(layout);

        await Key(layout, "Enter");
        await Vm.Work;
        layout.Render();
        Assert.Contains("Sony WH-1000XM5 headphones · Connected", Body(layout));
        Assert.Contains("Bluetooth sound can lag in games.", Body(layout));
    }

    [Fact]
    public async Task Success_for_a_remote_has_no_lag_warning_and_the_list_has_none_either()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        Assert.DoesNotContain("can lag", Body(layout));
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 3);
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        Assert.Equal("Smart TV Remote remote", Focused(layout));
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 2);
        Assert.Contains("Paired. You can use it now.", Body(layout));
        Assert.DoesNotContain("can lag", Body(layout));
        Assert.DoesNotContain("Sound over Bluetooth", Body(layout));
        await Key(layout, "Enter");
        await Vm.Work;
        layout.Render();
        Assert.DoesNotContain("can lag", Body(layout));
    }

    [Fact]
    public async Task A_failure_and_a_timeout_show_the_same_sentence_with_try_again_and_back()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1, SessionPolls = 4 });
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 4);
        Assert.Contains("Couldn't pair. Move the device closer and try again.", Body(layout));
        Assert.Equal(new[] { "Try again", "Back" }, Buttons(layout));
        Assert.Equal("Try again", Focused(layout));
        AssertClean(layout);

        await Key(layout, "Escape");
        Assert.Equal(BluetoothView.List, Vm.View);
        Assert.Equal(LauncherScreen.Bluetooth, _nav.Screen);
    }

    [Fact]
    public async Task The_pad_that_fails_ends_on_the_failure_screen()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 5);
        for (var i = 0; i < 4; i++)
        {
            await Key(layout, "ArrowDown");
        }

        Assert.Equal("Game Pad controller", Focused(layout));
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 2);
        Assert.Contains("Couldn't pair.", Body(layout));
    }

    // ---- Forget

    [Fact]
    public async Task Activating_a_row_asks_forget_this_device_with_forget_and_keep_and_keep_is_focused()
    {
        var layout = Render();
        await Open(layout);
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.Contains("Forget this device?", Body(layout));
        Assert.Contains("Xbox Wireless Controller", Body(layout));
        Assert.Equal(new[] { "Forget", "Keep" }, Buttons(layout));
        Assert.Equal("Keep", Focused(layout));
        AssertClean(layout);

        await Key(layout, "Enter"); // Keep
        Assert.Equal(4, Buttons(layout).Length);
        Assert.DoesNotContain("Forgotten.", Body(layout));
    }

    [Fact]
    public async Task Forgetting_says_forgotten_and_the_row_is_gone()
    {
        var layout = Render();
        await Open(layout);
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        await Key(layout, "ArrowLeft");
        Assert.Equal("Forget", Focused(layout));
        await Key(layout, "Enter");
        await Vm.Work;
        layout.Render();

        Assert.Contains("Forgotten.", layout.Find(".net-message").TextContent);
        Assert.DoesNotContain("Xbox Wireless Controller", Body(layout));
        Assert.Contains("forget:mock-xbox", _client.Calls);
        Assert.Equal("Add a device", Focused(layout));
    }

    [Fact]
    public async Task A_gamepad_can_forget_with_a_and_keep_with_b()
    {
        var layout = Render();
        await Open(layout);
        await Pad(layout, 13); // down
        await Pad(layout, 0); // A
        Assert.Contains("Forget this device?", Body(layout));
        await Pad(layout, 1); // B keeps it
        Assert.Equal(4, Buttons(layout).Length);

        await Pad(layout, 15); // right: next row
        await Pad(layout, 0);
        await Pad(layout, 14); // left: Forget
        await Pad(layout, 0);
        await Vm.Work;
        layout.Render();
        Assert.Contains("Forgotten.", Body(layout));
    }

    // ---- Keys, gamepad, leaving

    [Fact]
    public async Task Escape_and_B_go_back_one_step_and_then_leave_for_settings()
    {
        var layout = Render();
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        Assert.Equal(BluetoothView.Add, Vm.View);
        await Key(layout, "Escape");
        await Vm.Work;
        Assert.Equal(BluetoothView.List, Vm.View);
        Assert.Equal(LauncherScreen.Bluetooth, _nav.Screen);

        await Pad(layout, 1);
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
    }

    [Fact]
    public async Task A_cancel_from_the_pad_ends_pairing_mode()
    {
        var layout = Render();
        await Open(layout);
        await Pad(layout, 0);
        await Vm.Work;
        Assert.True(_client.SessionActive);
        await Pad(layout, 0); // Cancel is the only button
        await Vm.Work;
        Assert.False(_client.SessionActive);
        Assert.Equal(BluetoothView.List, Vm.View);
    }

    [Fact]
    public async Task Leaving_with_back_sends_cancel_while_adding()
    {
        var layout = Render();
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        Assert.True(_client.SessionActive);

        // Back out of Settings: the router removes the page, which disposes it.
        RemovePage(layout);
        Assert.False(_client.SessionActive);
    }

    // The layout in these tests holds one fixed page; swapping its body for nothing is what the router does on leaving.
    private static void RemovePage(IRenderedComponent<MainLayout> layout) =>
        layout.SetParametersAndRender(p => p.Add(l => l.Body, (RenderFragment)(_ => { })));

    [Fact]
    public async Task Disposing_the_page_or_closing_the_circuit_sends_cancel()
    {
        var layout = Render();
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        Assert.True(_client.SessionActive);

        DisposeComponents();
        await Task.Delay(50);
        Assert.False(_client.SessionActive);
        Assert.Contains("cancel", _client.Calls);
    }

    [Fact]
    public async Task Home_while_pairing_ends_pairing_mode()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 1);
        await Key(layout, "Enter");
        await Vm.Work;
        Assert.Equal(BluetoothView.Pairing, Vm.View);

        await layout.InvokeAsync(() => _nav.Go(LauncherScreen.Home));
        RemovePage(layout);
        Assert.False(_client.SessionActive);
    }

    // ---- Menu, deep link, PIN

    [Fact]
    public async Task The_route_opens_behind_the_one_pin_and_nothing_inside_asks_again()
    {
        var layout = Render(unlock: false);
        Assert.Empty(layout.FindAll(".net-scroll"));
        Assert.Equal("Enter your PIN to open Settings", layout.Find(".pin-prompt").TextContent.Trim());

        foreach (var digit in "1234")
        {
            await layout.InvokeAsync(() => layout.Instance.OnText(digit.ToString()));
        }

        Assert.NotEmpty(layout.FindAll(".net-scroll"));
        await Open(layout);

        // Add, pair, cancel, forget: never a PIN pad.
        await Key(layout, "Enter");
        await Vm.Work;
        Assert.Empty(layout.FindAll(".pin-prompt"));
        await Key(layout, "Escape");
        await Vm.Work;
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        await Key(layout, "ArrowLeft");
        await Key(layout, "Enter");
        await Vm.Work;
        layout.Render();
        Assert.Empty(layout.FindAll(".pin-prompt"));
        Assert.Contains("Forgotten.", Body(layout));
        Assert.False(_nav.NeedsPin && !_session.IsUnlocked);
    }

    [Fact]
    public async Task The_page_markup_never_contains_a_pin_pad_on_any_screen()
    {
        var layout = Render(client: new MockBtClient { PollsPerDevice = 1 });
        await Open(layout);
        Assert.Empty(layout.FindAll(".pin-prompt, .pin-pad, .pin-digit"));
        await Key(layout, "Enter");
        await Vm.Work;
        await Tick(layout, 2);
        Assert.Empty(layout.FindAll(".pin-prompt, .pin-pad, .pin-digit"));
        Assert.DoesNotContain("PIN", layout.Find(".net-scroll").InnerHtml);
    }

    [Fact]
    public async Task Settings_lists_bluetooth_after_network_folders_and_enter_opens_it()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var store = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin2") });
        store.Create("1234");
        _session = new PinSession();
        Services.AddSingleton(store);
        Services.AddSingleton(_session);
        Services.AddSingleton<IFolderClient>(new MockFolderClient());
        Services.AddSingleton<IBtClient>(_client);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo("/settings");
        var layout = RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<Settings>(0);
            b.CloseComponent();
        })));
        _session.Unlock();
        layout.Render();

        var labels = layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()).ToArray();
        Assert.Equal(new[] { "Updates", "Network", "Network folders", "Bluetooth", "Controls", "Box art", "Background", "Help improve Couchbox", "Parental PIN", "Diagnostic mode", "Web settings" }, labels);

        for (var i = 0; i < 3; i++)
        {
            await Key(layout, "ArrowDown");
        }

        Assert.Equal("Bluetooth", layout.Find(".setting-button.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/bluetooth", _fake.Uri);
        Assert.Equal(LauncherScreen.Bluetooth, _nav.Screen);
    }

    [Fact]
    public async Task The_gamepad_reaches_bluetooth_in_settings_with_the_dpad_and_a()
    {
        var layout = Render("/settings", unlock: true);
        // Rendered with the Bluetooth page as the body; the menu model is what the pad drives.
        _nav.SyncFromPath("/settings");
        for (var i = 0; i < 3; i++)
        {
            await Pad(layout, 13);
        }

        Assert.Equal(LauncherNavigation.BluetoothMenuId, _nav.MenuFocusId);
        await Pad(layout, 0);
        Assert.Equal(LauncherScreen.Bluetooth, _nav.Screen);
    }

    [Fact]
    public void Deep_links_and_the_menu_know_bluetooth()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/bluetooth");
        Assert.Equal(LauncherScreen.Bluetooth, nav.Screen);
        Assert.Equal(LauncherNavigation.BluetoothMenuIndex, nav.MenuIndex);
        Assert.Equal(LauncherNavigation.BluetoothMenuId, nav.MenuFocusId);
        Assert.Equal("/settings/bluetooth", nav.Path);
        Assert.Equal(["updates", "network", "folders", "bluetooth", "controls", "boxart", "background", "help", "pin", "diagnostic", "web"], LauncherNavigation.MenuEntries);
        Assert.Equal(3, LauncherNavigation.BluetoothMenuIndex);

        // Right and Enter open it from the menu, like the others.
        var menu = new LauncherNavigation();
        menu.SyncFromPath("/settings");
        menu.Apply(NavCommand.Right);
        menu.Apply(NavCommand.Right);
        menu.Apply(NavCommand.Right);
        Assert.Equal(LauncherNavigation.BluetoothMenuId, menu.MenuFocusId);
        menu.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Bluetooth, menu.Screen);
    }

    [Fact]
    public void Bluetooth_is_behind_the_pin_like_the_other_settings_pages()
    {
        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/settings/bluetooth");
        Assert.True(nav.NeedsPin);
    }

    [Fact]
    public void A_remote_deep_link_after_bluetooth_does_not_move_the_other_entries()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings/help");
        Assert.Equal(LauncherNavigation.HelpMenuIndex, nav.MenuIndex);
        Assert.Equal(LauncherNavigation.HelpMenuId, nav.MenuFocusId);
        nav.SyncFromPath("/settings/web");
        Assert.Equal(LauncherNavigation.WebMenuIndex, nav.MenuIndex);
        Assert.Equal(LauncherNavigation.WebMenuId, nav.MenuFocusId);
    }
}
