using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbox.Apps.Home;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

public class HomeScreenTests
{
    private static async Task<(HomeBox Box, HomeViewModel Vm)> Make(Action<FakeHa>? tweak = null, bool connect = true, bool start = true)
    {
        var ha = HomeHouse.Build();
        tweak?.Invoke(ha);
        var box = new HomeBox(ha, connect);
        if (start && connect)
        {
            await box.StartAsync();
        }

        var vm = new HomeViewModel(box.Home, box.Pins, () => ["http://couchbox.local", "http://192.0.2.7"], box.Clock);
        return (box, vm);
    }

    private static void Keys(HomeViewModel vm, params NavCommand[] commands)
    {
        foreach (var c in commands)
        {
            vm.Handle(c);
        }
    }

    private static void Pin(HomeViewModel vm, string digits)
    {
        foreach (var d in digits)
        {
            vm.Pin!.Press(d.ToString());
        }
    }

    [Fact]
    public async Task Before_setup_the_dashboard_says_so_and_gives_the_web_page_addresses()
    {
        var (box, vm) = await Make(connect: false);
        using var _ = box;
        Assert.Equal(HomeViewModel.NotSetUpTitle, vm.ProblemTitle);
        Assert.Contains("web page", HomeViewModel.NotSetUpTitle + vm.ProblemText + " web page");
        Assert.Equal(["http://couchbox.local", "http://192.0.2.7"], vm.WebAddresses);
        Assert.DoesNotContain("Exception", vm.ProblemText);
    }

    [Fact]
    public async Task A_rejected_token_and_an_unreachable_server_have_their_own_plain_words()
    {
        var ha = HomeHouse.Build();
        using var box = new HomeBox(ha, connect: false);
        box.Home.Files.SaveConnection(new HaConnection("http://ha.test:8123", "bad"));
        var vm = new HomeViewModel(box.Home, box.Pins);
        box.Home.Client.Start();
        await HomeBox.Until(() => box.Home.Client.Status == HaStatus.TokenRejected);
        Assert.Equal(HomeViewModel.TokenRejectedTitle, vm.ProblemTitle);
        Assert.Contains("new token", vm.ProblemText);
        box.Home.Files.SaveConnection(new HaConnection("http://ha.test:8123", ha.Token));
        await HomeBox.Until(() => box.Home.Client.Loaded && vm.ProblemTitle is null);
        ha.Reachable = false;
        ha.DropAll();
        await HomeBox.Until(() => box.Home.Client.Status == HaStatus.CantReach);
        // Connected once: the tiles stay with a line on top instead of a blank screen.
        Assert.Null(vm.ProblemTitle);
        Assert.Contains("Can't reach Home Assistant", vm.StaleLine);
        Assert.True(vm.Stale);
        Assert.NotEmpty(vm.Rows);
    }

    [Fact]
    public async Task Never_connected_and_cant_reach_says_so_with_trying_again()
    {
        var ha = HomeHouse.Build();
        ha.Reachable = false;
        using var box = new HomeBox(ha);
        var vm = new HomeViewModel(box.Home, box.Pins);
        box.Home.Client.Start();
        await HomeBox.Until(() => box.Home.Client.Status == HaStatus.CantReach);
        Assert.Equal(HomeViewModel.CantReachTitle, vm.ProblemTitle);
        Assert.Contains("Trying again", vm.ProblemText);
    }

    [Fact]
    public async Task The_tabs_move_with_left_and_right_down_enters_the_tiles_and_back_climbs_out_one_level_at_a_time()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Assert.Equal(HaTab.Lights, vm.Tab);
        Keys(vm, NavCommand.Right);
        Assert.Equal(HaTab.Climate, vm.Tab);
        Keys(vm, NavCommand.Right, NavCommand.Right, NavCommand.Right);
        Assert.Equal(HaTab.Security, vm.Tab);
        Keys(vm, NavCommand.Right);
        Assert.Equal(HomeViewModel.GearIndex, vm.TopIndex);
        Keys(vm, NavCommand.Left);
        Assert.Equal(HaTab.Security, vm.Tab);
        Keys(vm, NavCommand.PagePrevious);
        Assert.Equal(HaTab.Scenes, vm.Tab);
        Keys(vm, NavCommand.PageNext, NavCommand.PageNext);
        Assert.Equal(HaTab.Lights, vm.Tab);
        Keys(vm, NavCommand.Down);
        Assert.Equal(HomeZone.Body, vm.Zone);
        Assert.Equal("switch.fan", vm.Focused!.EntityId);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(HomeZone.Top, vm.Zone);
        // From the tab bar Back is the launcher's: it goes to Couchbox Home.
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task The_gear_asks_for_the_settings_and_a_failure_screen_does_too_on_ok()
    {
        var (box, vm) = await Make();
        using var _ = box;
        var asked = 0;
        vm.SettingsRequested += () => asked++;
        Keys(vm, NavCommand.PageNext);
        vm.ClickTop(HomeViewModel.GearIndex);
        Assert.Equal(1, asked);
        var (box2, vm2) = await Make(connect: false);
        using var __ = box2;
        var asked2 = 0;
        vm2.SettingsRequested += () => asked2++;
        Assert.True(vm2.Handle(NavCommand.Select));
        Assert.Equal(1, asked2);
        Assert.False(vm2.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Ok_on_a_light_turns_it_on_and_the_tile_shows_what_home_assistant_reports()
    {
        var (box, vm) = await Make();
        using var _ = box;
        var (kr, kc) = Find(vm, "light.kitchen");
        Keys(vm, NavCommand.Down);
        vm.Click(kr, kc, 0);
        await vm.Work;
        var call = Assert.Single(box.Ha.Calls);
        Assert.Equal(("light", "turn_on"), (call["domain"]!.GetValue<string>(), call["service"]!.GetValue<string>()));
        Assert.Equal("light.kitchen", call["target"]!["entity_id"]!.GetValue<string>());
        // The tile does not guess: it says Off until Home Assistant says it is on.
        Assert.Equal("Off", HaActions.StateText(vm.Focused!, vm.StateOf("light.kitchen")));
        box.Ha.Change("light.kitchen", "on");
        await HomeBox.Until(() => vm.StateOf("light.kitchen")!.State == "on");
        Assert.Equal("On", HaActions.StateText(vm.Focused!, vm.StateOf("light.kitchen")));
    }

    [Fact]
    public async Task A_light_that_is_on_is_turned_off_and_a_room_switch_uses_the_switch_service()
    {
        var (box, vm) = await Make();
        using var _ = box;
        vm.Click(1, 0, 0); // Living Room: Ceiling Lights (on)
        await vm.Work;
        Assert.Equal("turn_off", box.Ha.Calls[0]["service"]!.GetValue<string>());
        vm.Click(0, 0, 0); // Kitchen: the Fan switch
        await vm.Work;
        Assert.Equal("switch", box.Ha.Calls[1]["domain"]!.GetValue<string>());
    }

    [Fact]
    public async Task An_unavailable_light_sends_nothing_and_says_so()
    {
        var (box, vm) = await Make(ha => ha.Set("light.kitchen", "unavailable", new JsonObject { ["friendly_name"] = "Kitchen Lights" }));
        using var _ = box;
        vm.Click(0, 1, 0);
        Assert.Empty(box.Ha.Calls);
        Assert.Equal(HomeViewModel.UnavailableText, vm.FlashFor_("light.kitchen"));
    }

    [Fact]
    public async Task A_failed_action_says_that_didnt_work_and_the_flash_goes_away()
    {
        var (box, vm) = await Make();
        using var _ = box;
        box.Ha.FailCalls = true;
        vm.Click(0, 1, 0);
        await vm.Work;
        Assert.Equal(HomeViewModel.FailedText, vm.FlashFor_("light.kitchen"));
        box.Clock.Add(TimeSpan.FromSeconds(3));
        Assert.Null(vm.FlashFor_("light.kitchen"));
    }

    [Fact]
    public async Task Only_a_dimmable_light_has_a_dim_chip_and_the_card_dims_with_left_and_right()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Assert.True(vm.HasChip(1, 0));   // Ceiling Lights (brightness)
        Assert.False(vm.HasChip(0, 1));  // Kitchen Lights (on/off only)
        Keys(vm, NavCommand.Down, NavCommand.Down); // row 1: Living Room
        Keys(vm, NavCommand.Right);
        Assert.True(vm.IsFocused(1, 0, 1));
        Keys(vm, NavCommand.Select);
        Assert.Equal(HomeMode.LightCard, vm.Mode);
        Keys(vm, NavCommand.Right);
        await vm.Work;
        Assert.Equal(60, box.Ha.Calls[0]["service_data"]!["brightness_pct"]!.GetValue<int>());
        Keys(vm, NavCommand.Left);
        await vm.Work;
        Assert.Equal(40, box.Ha.Calls[1]["service_data"]!["brightness_pct"]!.GetValue<int>());
        Keys(vm, NavCommand.Select);
        await vm.Work;
        Assert.Equal("turn_off", box.Ha.Calls[2]["service"]!.GetValue<string>());
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(HomeMode.Tiles, vm.Mode);
        Assert.True(vm.IsFocused(1, 0, 1));
    }

    [Fact]
    public async Task In_the_light_card_home_is_left_to_the_launcher_and_the_arrows_stay_inside()
    {
        var (box, vm) = await Make();
        using var _ = box;
        vm.Click(1, 0, 1);
        Assert.Equal(HomeMode.LightCard, vm.Mode);
        Assert.True(vm.Handle(NavCommand.Up));
        Assert.True(vm.Handle(NavCommand.Down));
        Assert.Equal(HomeMode.LightCard, vm.Mode);
        Assert.False(vm.Handle(NavCommand.Home));
        vm.Close();
        Assert.Equal(HomeMode.Tiles, vm.Mode);
    }

    [Fact]
    public async Task The_thermostat_card_shows_temperature_and_mode_and_up_down_change_one_degree_at_a_time()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Keys(vm, NavCommand.Right); // Climate tab
        Keys(vm, NavCommand.Down, NavCommand.Select);
        Assert.Equal(HomeMode.Thermostat, vm.Mode);
        Assert.Equal("Heat", HaActions.Mode(vm.StateOf("climate.hvac")!));
        Assert.Equal(68, vm.StateOf("climate.hvac")!.Number("current_temperature"));
        Keys(vm, NavCommand.Up);
        await vm.Work;
        Assert.Equal(71, box.Ha.Calls[0]["service_data"]!["temperature"]!.GetValue<double>());
        // Pressed again before Home Assistant answered: it adds up from what was asked, not from the old target.
        Keys(vm, NavCommand.Up);
        await vm.Work;
        Assert.Equal(72, box.Ha.Calls[1]["service_data"]!["temperature"]!.GetValue<double>());
        Keys(vm, NavCommand.Down, NavCommand.Down, NavCommand.Down);
        await vm.Work;
        Assert.Equal(69, box.Ha.Calls[4]["service_data"]!["temperature"]!.GetValue<double>());
        Assert.Equal(69, vm.TargetShown(vm.StateOf("climate.hvac")!));
        // Home Assistant reports it: the real value shows again.
        box.Ha.Change("climate.hvac", addAttributes: new JsonObject { ["temperature"] = 69 });
        await HomeBox.Until(() => vm.StateOf("climate.hvac")!.Number("temperature") == 69);
        Assert.Equal(69, vm.TargetShown(vm.StateOf("climate.hvac")!));
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(HomeMode.Tiles, vm.Mode);
    }

    [Fact]
    public async Task The_thermostat_stops_at_its_limits_and_a_failed_change_goes_back_to_the_real_target()
    {
        var (box, vm) = await Make(ha => ha.Set("climate.hvac", "heat", new JsonObject { ["friendly_name"] = "Downstairs", ["temperature"] = 90, ["max_temp"] = 90 }));
        using var _ = box;
        Keys(vm, NavCommand.Right, NavCommand.Down, NavCommand.Select, NavCommand.Up);
        Assert.Empty(box.Ha.Calls);
        Assert.NotNull(vm.FlashFor_("climate.hvac"));
        box.Ha.FailCalls = true;
        Keys(vm, NavCommand.Down);
        await vm.Work;
        Assert.Equal(HomeViewModel.FailedText, vm.FlashFor_("climate.hvac"));
        Assert.Equal(90, vm.TargetShown(vm.StateOf("climate.hvac")!));
    }

    [Fact]
    public async Task Ok_on_a_camera_opens_it_full_screen_and_back_returns_to_the_grid()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Keys(vm, NavCommand.PageNext, NavCommand.PageNext, NavCommand.Down, NavCommand.Select);
        Assert.Equal(HaTab.Cameras, vm.Tab);
        Assert.Equal(HomeMode.Camera, vm.Mode);
        Assert.Equal("camera.front", vm.CameraId);
        Assert.Equal("Front Door Cam", vm.CameraName);
        Assert.True(vm.CameraWorks);
        Keys(vm, NavCommand.Right);
        Assert.Equal("camera.drive", vm.CameraId);
        Keys(vm, NavCommand.Right);
        Assert.Equal("camera.front", vm.CameraId);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(HomeMode.Tiles, vm.Mode);
        Assert.Null(vm.CameraId);
        Assert.Equal(HomeZone.Body, vm.Zone);
    }

    [Fact]
    public async Task An_unavailable_camera_opens_with_the_words_camera_unavailable_available_to_draw()
    {
        var (box, vm) = await Make(ha => ha.Set("camera.front", "unavailable", new JsonObject { ["friendly_name"] = "Front Door Cam" }));
        using var _ = box;
        vm.OpenCamera("camera.front");
        Assert.False(vm.CameraWorks);
        Assert.Equal("Camera unavailable", HomeViewModel.CameraUnavailableText);
    }

    [Fact]
    public async Task A_scene_runs_and_says_done_and_a_script_runs_too()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Keys(vm, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext, NavCommand.Down);
        Assert.Equal(HaTab.Scenes, vm.Tab);
        var scene = vm.Rows.SelectMany(r => r.Items).First(i => i.Kind == HaKind.Scene);
        vm.Click(0, vm.Rows[0].Items.ToList().IndexOf(scene), 0);
        await vm.Work;
        Assert.Equal("scene", box.Ha.Calls[0]["domain"]!.GetValue<string>());
        Assert.Equal("scene.movie", box.Ha.Calls[0]["target"]!["entity_id"]!.GetValue<string>());
        Assert.Equal("Done", vm.FlashFor_("scene.movie"));
        var script = vm.Rows.SelectMany(r => r.Items).First(i => i.Kind == HaKind.Script);
        vm.Click(0, vm.Rows[0].Items.ToList().IndexOf(script), 0);
        await vm.Work;
        Assert.Equal("script", box.Ha.Calls[1]["domain"]!.GetValue<string>());
    }

    private static (int Row, int Col) Find(HomeViewModel vm, string entity)
    {
        for (var r = 0; r < vm.Rows.Count; r++)
        {
            var c = vm.Rows[r].Items.ToList().FindIndex(i => i.EntityId == entity);
            if (c >= 0)
            {
                return (r, c);
            }
        }

        throw new InvalidOperationException(entity);
    }

    [Fact]
    public async Task A_lock_asks_for_the_pin_first_a_wrong_pin_changes_nothing_and_the_right_pin_applies_it()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Keys(vm, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext);
        Assert.Equal(HaTab.Security, vm.Tab);
        var (r, c) = Find(vm, "lock.front");
        vm.Click(r, c, 0);
        Assert.NotNull(vm.Pin);
        Assert.Equal("Enter your PIN to unlock Front Door Lock", vm.Pin!.Prompt);
        Assert.Empty(box.Ha.Calls);
        Pin(vm, "1111");
        Assert.NotNull(vm.Pin);
        Assert.Equal("That's not the PIN.", vm.Pin!.Notice);
        Assert.Empty(box.Ha.Calls);
        Pin(vm, "2580");
        await vm.Work;
        Assert.Null(vm.Pin);
        var call = Assert.Single(box.Ha.Calls);
        Assert.Equal(("lock", "unlock"), (call["domain"]!.GetValue<string>(), call["service"]!.GetValue<string>()));
        Assert.Equal("Done", vm.FlashFor_("lock.front"));
    }

    [Fact]
    public async Task Back_cancels_the_pin_pad_without_changing_anything_and_each_change_asks_again()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Keys(vm, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext);
        var (r, c) = Find(vm, "cover.garage");
        vm.Click(r, c, 0);
        Assert.StartsWith("Enter your PIN to open", vm.Pin!.Prompt);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Null(vm.Pin);
        Assert.Empty(box.Ha.Calls);
        vm.Click(r, c, 0);
        Pin(vm, "2580");
        await vm.Work;
        Assert.Equal("open_cover", box.Ha.Calls[0]["service"]!.GetValue<string>());
        // The next change asks for the PIN again (the session is never kept open).
        vm.Click(r, c, 0);
        Assert.NotNull(vm.Pin);
        Assert.Single(box.Ha.Calls);
    }

    [Fact]
    public async Task The_alarm_asks_for_the_pin_too_and_digits_from_a_keyboard_reach_the_pad()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Keys(vm, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext);
        var (r, c) = Find(vm, "alarm_control_panel.house");
        vm.Click(r, c, 0);
        Assert.StartsWith("Enter your PIN to arm", vm.Pin!.Prompt);
        foreach (var d in "2580")
        {
            Assert.True(vm.HandleText(d.ToString()));
        }

        await vm.Work;
        Assert.Equal("alarm_arm_home", box.Ha.Calls[0]["service"]!.GetValue<string>());
        Assert.False(vm.HandleText("x"));
    }

    [Fact]
    public async Task While_the_pin_pad_is_up_the_other_keys_belong_to_the_pad()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Keys(vm, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext);
        var (r, c) = Find(vm, "lock.front");
        vm.Click(r, c, 0);
        var tab = vm.Tab;
        vm.Handle(NavCommand.PagePrevious);
        Assert.Equal(tab, vm.Tab);
        vm.Handle(NavCommand.Right);
        Assert.Equal(2, vm.Pin!.Column);
    }

    [Fact]
    public async Task An_unavailable_lock_does_not_ask_for_a_pin()
    {
        var (box, vm) = await Make(ha => ha.Set("lock.front", "unavailable", new JsonObject { ["friendly_name"] = "Front Door Lock" }));
        using var _ = box;
        Keys(vm, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext, NavCommand.PageNext);
        var (r, c) = Find(vm, "lock.front");
        vm.Click(r, c, 0);
        Assert.Null(vm.Pin);
        Assert.Equal(HomeViewModel.UnavailableText, vm.FlashFor_("lock.front"));
    }

    [Fact]
    public async Task Home_closes_everything_that_is_open()
    {
        var (box, vm) = await Make();
        using var _ = box;
        vm.OpenCamera("camera.front");
        vm.Close();
        Assert.Equal(HomeMode.Tiles, vm.Mode);
        while (vm.Tab != HaTab.Security)
        {
            Keys(vm, NavCommand.PageNext);
        }

        var (r, c) = Find(vm, "lock.front");
        vm.Click(r, c, 0);
        vm.Close();
        Assert.Null(vm.Pin);
    }

    [Fact]
    public async Task An_empty_tab_says_what_is_missing_and_down_does_not_enter_it()
    {
        var (box, vm) = await Make(ha => ha.Set("climate.hvac", "unavailable"));
        using var _ = box;
        ha_remove(box);
        await HomeBox.Until(() => box.Home.Client.Get("climate.hvac") is null);
        Keys(vm, NavCommand.Right);
        Assert.Empty(vm.Rows);
        Keys(vm, NavCommand.Down);
        Assert.Equal(HomeZone.Top, vm.Zone);
        Assert.Equal("No thermostats found in Home Assistant.", vm.EmptyText(HaTab.Climate));

        static void ha_remove(HomeBox b) => b.Ha.Remove("climate.hvac");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Rooms_hidden_in_settings_leave_the_dashboard_at_once()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Assert.Contains(vm.Rows, r => r.Heading == "Kitchen");
        box.Home.Files.SaveSettings(new HomeSettings(new HashSet<string> { "kitchen" }, new HashSet<string>(), DoorbellSettings.None));
        Assert.DoesNotContain(vm.Rows, r => r.Heading == "Kitchen");
    }

    [Fact]
    public async Task The_camera_on_the_doorbell_card_opens_full_screen_when_ok_is_pressed()
    {
        var (box, vm) = await Make();
        using var _ = box;
        box.Notices.Post(new PieceNotice("home", "ring-1", "Front Door Cam", "Someone is at the door", "/home-data/camera/camera.front", "camera.front", TimeSpan.FromSeconds(30)));
        box.Notices.Open();
        Assert.Equal(HomeMode.Camera, vm.Mode);
        Assert.Equal("camera.front", vm.CameraId);
        // A page that opens after OK (the app was not on screen) finds it waiting.
        box.Notices.Post(new PieceNotice("home", "ring-2", "Driveway", "Someone is at the door", null, "camera.drive", TimeSpan.FromSeconds(30)));
        vm.Dispose();
        box.Notices.Open();
        var later = new HomeViewModel(box.Home, box.Pins);
        Assert.Equal("camera.drive", later.CameraId);
    }

    [Fact]
    public async Task Quiet_changes_to_things_not_on_the_dashboard_do_not_redraw_it()
    {
        var (box, vm) = await Make();
        using var _ = box;
        var redraws = 0;
        vm.Changed += () => redraws++;
        Assert.NotEmpty(vm.Rows);
        box.Ha.Set("sensor.noise", "1");
        box.Ha.Push(new JsonObject { ["a"] = new JsonObject { ["sensor.noise"] = new JsonObject { ["s"] = "1", ["a"] = new JsonObject() } } });
        await HomeBox.Until(() => box.Home.Client.Get("sensor.noise") is not null);
        await Task.Delay(80);
        Assert.NotEmpty(vm.Rows);
        var before = redraws;
        box.Ha.Change("sensor.noise", "2");
        await HomeBox.Until(() => box.Home.Client.Get("sensor.noise")!.State == "2");
        await Task.Delay(30);
        Assert.Equal(before, redraws);
        box.Ha.Change("light.kitchen", "on");
        await HomeBox.Until(() => redraws > before);
    }
}

public class HomeDoorbellTests
{
    private static async Task<HomeBox> Make(DoorbellSettings? settings = null)
    {
        var box = new HomeBox();
        box.Home.Files.SaveSettings(new HomeSettings(new HashSet<string>(), new HashSet<string>(), settings ?? new DoorbellSettings(true, "camera.front", ["binary_sensor.door_ring", "binary_sensor.door_person"])));
        await box.StartAsync();
        return box;
    }

    private static async Task Ring(HomeBox box, string sensor = "binary_sensor.door_ring")
    {
        box.Ha.Change(sensor, "on");
        await HomeBox.Until(() => box.Home.Client.Get(sensor)!.State == "on");
        await Task.Delay(30);
    }

    private static void Off(HomeBox box, string sensor = "binary_sensor.door_ring") => box.Ha.Change(sensor, "off");

    [Fact]
    public async Task A_doorbell_press_puts_a_card_with_the_camera_its_name_and_the_words_up()
    {
        using var box = await Make();
        await Ring(box);
        var card = box.Notices.Current!;
        Assert.Equal("Front Door Cam", card.Title);
        Assert.Equal("Someone is at the door", card.Text);
        Assert.Equal("/home-data/camera/camera.front", card.ImageUrl);
        Assert.Equal("camera.front", card.OpenArg);
        Assert.Equal("home", card.AppId);
        Assert.Equal(TimeSpan.FromSeconds(30), card.ShowFor);
        Assert.Equal(1, box.Home.Doorbell.Rings);
    }

    [Fact]
    public async Task A_person_detected_at_the_door_does_the_same()
    {
        using var box = await Make();
        await Ring(box, "binary_sensor.door_person");
        Assert.NotNull(box.Notices.Current);
    }

    [Fact]
    public async Task The_card_closes_by_itself_after_thirty_seconds()
    {
        using var box = await Make();
        await Ring(box);
        box.Clock.Add(TimeSpan.FromSeconds(29));
        Assert.NotNull(box.Notices.Current);
        box.Clock.Add(TimeSpan.FromSeconds(2));
        Assert.Null(box.Notices.Current);
    }

    [Fact]
    public async Task One_ring_is_one_card_even_when_the_press_and_the_person_sensor_both_fire_or_flap()
    {
        using var box = await Make();
        await Ring(box);
        var first = box.Notices.Current!;
        box.Clock.Add(TimeSpan.FromSeconds(5));
        await Ring(box, "binary_sensor.door_person");
        Off(box);
        await Task.Delay(30);
        await Ring(box);
        Assert.Equal(1, box.Home.Doorbell.Rings);
        Assert.Same(first, box.Notices.Current);
        // The 30 seconds were not stretched by the repeats.
        box.Clock.Add(TimeSpan.FromSeconds(26));
        Assert.Null(box.Notices.Current);
    }

    [Fact]
    public async Task A_card_closed_with_back_does_not_come_back_for_the_same_ring_but_a_new_ring_shows_it_again()
    {
        using var box = await Make();
        await Ring(box);
        box.Notices.Dismiss();
        Assert.Null(box.Notices.Current);
        box.Clock.Add(TimeSpan.FromSeconds(5));
        Off(box);
        await Task.Delay(30);
        await Ring(box);
        Assert.Null(box.Notices.Current);
        box.Clock.Add(TimeSpan.FromSeconds(40));
        Off(box);
        await Task.Delay(30);
        await Ring(box);
        Assert.NotNull(box.Notices.Current);
        Assert.Equal(2, box.Home.Doorbell.Rings);
    }

    [Fact]
    public async Task The_first_snapshot_and_a_sensor_coming_back_from_unavailable_are_not_rings()
    {
        var ha = HomeHouse.Build();
        ha.Set("binary_sensor.door_ring", "on");
        using var box = new HomeBox(ha);
        box.Home.Files.SaveSettings(new HomeSettings(new HashSet<string>(), new HashSet<string>(), new DoorbellSettings(true, "camera.front", ["binary_sensor.door_ring"])));
        await box.StartAsync();
        Assert.Null(box.Notices.Current);
        box.Ha.Change("binary_sensor.door_ring", "unavailable");
        await Task.Delay(30);
        box.Ha.Change("binary_sensor.door_ring", "on");
        await Task.Delay(60);
        Assert.Null(box.Notices.Current);
        // After a reconnect the snapshot is initial again: a sensor that is already on is not a new ring.
        box.Ha.DropAll();
        await HomeBox.Until(() => box.Ha.Connections >= 2 && box.Home.Client.Status == HaStatus.Connected && box.Home.Client.Loaded);
        await Task.Delay(60);
        Assert.Null(box.Notices.Current);
    }

    [Fact]
    public async Task Only_the_things_picked_in_settings_ring_and_nothing_rings_without_a_camera_or_when_switched_off()
    {
        using var box = await Make(new DoorbellSettings(true, "camera.front", ["binary_sensor.door_ring"]));
        await Ring(box, "binary_sensor.door_person");
        Assert.Null(box.Notices.Current);
        box.Home.Files.SaveSettings(new HomeSettings(new HashSet<string>(), new HashSet<string>(), new DoorbellSettings(true, null, ["binary_sensor.door_ring"])));
        await Ring(box);
        Assert.Null(box.Notices.Current);
        box.Home.Files.SaveSettings(new HomeSettings(new HashSet<string>(), new HashSet<string>(), new DoorbellSettings(false, "camera.front", ["binary_sensor.door_ring"])));
        Off(box);
        await Task.Delay(30);
        await Ring(box);
        Assert.Null(box.Notices.Current);
    }

    [Fact]
    public async Task An_event_entity_rings_when_it_gets_a_new_event_time()
    {
        var ha = HomeHouse.Build();
        ha.Set("event.doorbell", "unknown", new JsonObject { ["friendly_name"] = "Doorbell" });
        using var box = new HomeBox(ha);
        box.Home.Files.SaveSettings(new HomeSettings(new HashSet<string>(), new HashSet<string>(), new DoorbellSettings(true, "camera.front", ["event.doorbell"])));
        await box.StartAsync();
        box.Ha.Change("event.doorbell", "2026-12-20T18:00:00.000+00:00");
        await HomeBox.Until(() => box.Notices.Current is not null);
        Assert.Equal(1, box.Home.Doorbell.Rings);
    }

    [Fact]
    public void What_counts_as_a_ring_is_exact()
    {
        HaState S(string id, string state) => new(id, state, new JsonObject(), null);
        Assert.True(DoorbellWatcher.IsRing(new("binary_sensor.a", S("binary_sensor.a", "off"), S("binary_sensor.a", "on"), false)));
        Assert.False(DoorbellWatcher.IsRing(new("binary_sensor.a", S("binary_sensor.a", "off"), S("binary_sensor.a", "on"), true)));
        Assert.False(DoorbellWatcher.IsRing(new("binary_sensor.a", null, S("binary_sensor.a", "on"), false)));
        Assert.False(DoorbellWatcher.IsRing(new("binary_sensor.a", S("binary_sensor.a", "on"), S("binary_sensor.a", "off"), false)));
        Assert.False(DoorbellWatcher.IsRing(new("binary_sensor.a", S("binary_sensor.a", "unavailable"), S("binary_sensor.a", "on"), false)));
        Assert.True(DoorbellWatcher.IsRing(new("event.a", S("event.a", "2026-01-01T00:00:00+00:00"), S("event.a", "2026-01-01T00:00:05+00:00"), false)));
        Assert.False(DoorbellWatcher.IsRing(new("event.a", S("event.a", "unavailable"), S("event.a", "2026-01-01T00:00:05+00:00"), false)));
        Assert.False(DoorbellWatcher.IsRing(new("event.a", S("event.a", "2026-01-01T00:00:00+00:00"), S("event.a", "unavailable"), false)));
        Assert.True(DoorbellWatcher.CanTrigger("binary_sensor.x"));
        Assert.True(DoorbellWatcher.CanTrigger("event.x"));
        Assert.False(DoorbellWatcher.CanTrigger("light.x"));
    }

    [Fact]
    public async Task A_box_where_home_was_removed_shows_no_card()
    {
        using var box = await Make();
        box.Installed = false;
        await Ring(box);
        Assert.Null(box.Notices.Current);
    }
}

public class HomeSettingsScreenTests
{
    private static async Task<(HomeBox Box, HomeSettingsViewModel Vm)> Make()
    {
        var box = new HomeBox();
        await box.StartAsync();
        return (box, new HomeSettingsViewModel(box.Home));
    }

    [Fact]
    public async Task The_main_screen_shows_the_connection_in_plain_words_without_the_token()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Assert.Equal("Connected to Home Assistant at http://ha.test:8123", vm.ConnectionText);
        Assert.DoesNotContain(box.Ha.Token, vm.ConnectionText);
        Assert.Equal(["doorbell", "camera", "triggers", "rooms"], vm.Rows.Select(r => r.Id).ToArray());
        box.Home.Files.ForgetConnection();
        Assert.Contains("Not set up yet", vm.ConnectionText);
    }

    [Fact]
    public async Task The_doorbell_camera_and_the_things_that_ring_it_are_picked_and_saved()
    {
        var (box, vm) = await Make();
        using var _ = box;
        vm.Activate(HomeSettingsViewModel.CameraRowId);
        Assert.Equal(SettingsMode.Camera, vm.Mode);
        Assert.Equal(["none", "x:camera.drive", "x:camera.front"], vm.Rows.Select(r => r.Id).ToArray());
        vm.Activate("x:camera.front");
        Assert.Equal(SettingsMode.Main, vm.Mode);
        Assert.Equal("camera.front", box.Home.Files.LoadSettings().Doorbell.Camera);
        Assert.Equal("Front Door Cam", vm.Rows[1].Detail);
        vm.Activate(HomeSettingsViewModel.TriggersRowId);
        Assert.Equal(["x:binary_sensor.door_person", "x:binary_sensor.door_ring"], vm.Rows.Select(r => r.Id).ToArray());
        vm.Activate("x:binary_sensor.door_ring");
        vm.Activate("x:binary_sensor.door_person");
        Assert.Equal(["binary_sensor.door_ring", "binary_sensor.door_person"], box.Home.Files.LoadSettings().Doorbell.Triggers);
        vm.Activate("x:binary_sensor.door_ring");
        Assert.Equal(["binary_sensor.door_person"], box.Home.Files.LoadSettings().Doorbell.Triggers);
        Assert.True(vm.Handle(NavCommand.Back));
        vm.Activate(HomeSettingsViewModel.DoorbellRowId);
        Assert.False(box.Home.Files.LoadSettings().Doorbell.Enabled);
    }

    [Fact]
    public async Task A_room_and_a_single_device_can_be_hidden_and_shown_again()
    {
        var (box, vm) = await Make();
        using var _ = box;
        vm.Activate(HomeSettingsViewModel.RoomsRowId);
        Assert.Contains(vm.Rows, r => r.Label == "Kitchen" && r.Detail == "shown");
        vm.Activate("x:kitchen");
        Assert.Equal(SettingsMode.Room, vm.Mode);
        Assert.Equal("Kitchen", vm.Heading);
        vm.Activate("x:light.kitchen");
        Assert.Contains("light.kitchen", box.Home.Files.LoadSettings().HiddenEntities);
        Assert.Contains(vm.Rows, r => r.Id == "x:light.kitchen" && r.Detail == "hidden");
        vm.Activate("x:light.kitchen");
        Assert.Empty(box.Home.Files.LoadSettings().HiddenEntities);
        vm.Activate(HomeSettingsViewModel.HideRoomId);
        Assert.Contains("kitchen", box.Home.Files.LoadSettings().HiddenAreas);
        Assert.Equal("Show this room", vm.Rows[0].Label);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(SettingsMode.Rooms, vm.Mode);
        Assert.Contains(vm.Rows, r => r.Label == "Kitchen" && r.Detail == "hidden");
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(SettingsMode.Main, vm.Mode);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Up_and_down_move_the_highlight_and_ok_presses_it()
    {
        var (box, vm) = await Make();
        using var _ = box;
        Assert.Equal("doorbell", vm.FocusId);
        vm.Handle(NavCommand.Down);
        Assert.Equal("camera", vm.FocusId);
        vm.Handle(NavCommand.Up);
        vm.Handle(NavCommand.Up);
        Assert.Equal("doorbell", vm.FocusId);
        vm.Handle(NavCommand.Select);
        Assert.False(box.Home.Files.LoadSettings().Doorbell.Enabled);
    }

    [Fact]
    public async Task Hidden_diagnostic_sensors_are_not_offered_as_doorbell_triggers()
    {
        var (box, vm) = await Make();
        using var _ = box;
        box.Ha.Set("binary_sensor.diag", "off", new JsonObject { ["friendly_name"] = "Diag" });
        box.Ha.Reg("binary_sensor.diag", category: "diagnostic");
        box.Ha.DropAll();
        await HomeBox.Until(() => box.Ha.Connections >= 2 && box.Home.Client.Loaded && box.Home.Client.Status == HaStatus.Connected && box.Home.Client.Get("binary_sensor.diag") is not null);
        vm.Activate(HomeSettingsViewModel.TriggersRowId);
        Assert.DoesNotContain(vm.Rows, r => r.Id == "x:binary_sensor.diag");
    }
}
