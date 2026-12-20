using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbox.Apps.Home;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

public class HomeClientTests
{
    [Fact]
    public async Task It_signs_in_with_the_token_once_reads_everything_and_follows_updates()
    {
        using var box = new HomeBox();
        await box.StartAsync();
        Assert.Equal(1, box.Ha.Connections);
        Assert.Equal([box.Ha.Token], box.Ha.TokensSeen);
        Assert.Equal("2026.12.1", box.Home.Client.Version);
        Assert.Equal("°F", box.Home.Client.TemperatureUnit);
        Assert.NotNull(box.Home.Client.Registry);
        Assert.Equal("on", box.Home.Client.Get("light.ceiling")!.State);
        Assert.Equal(128, box.Home.Client.Get("light.ceiling")!.Number("brightness"));
        Assert.Contains("subscribe_entities", box.Ha.Commands);
        Assert.Contains("config/area_registry/list", box.Ha.Commands);
        Assert.Contains("config/device_registry/list", box.Ha.Commands);
        Assert.Contains("config/entity_registry/list", box.Ha.Commands);
    }

    [Fact]
    public async Task The_first_snapshot_is_marked_initial_and_later_changes_are_not()
    {
        using var box = new HomeBox();
        var seen = new List<HaStateChange>();
        box.Home.Client.StateChanged += seen.Add;
        await box.StartAsync();
        Assert.All(seen, c => Assert.True(c.Initial));
        Assert.NotEmpty(seen);
        seen.Clear();
        box.Ha.Change("light.kitchen", "on");
        await HomeBox.Until(() => seen.Count >= 1);
        var change = Assert.Single(seen);
        Assert.False(change.Initial);
        Assert.Equal("off", change.Old!.State);
        Assert.Equal("on", change.New!.State);
    }

    [Fact]
    public async Task Compressed_updates_change_state_add_and_remove_attributes_and_remove_entities()
    {
        using var box = new HomeBox();
        await box.StartAsync();
        box.Ha.Change("light.ceiling", "on", new JsonObject { ["brightness"] = 255, ["color_mode"] = "brightness" });
        await HomeBox.Until(() => box.Home.Client.Get("light.ceiling")!.Number("brightness") == 255);
        var light = box.Home.Client.Get("light.ceiling")!;
        Assert.Equal("Ceiling Lights", light.Text("friendly_name"));
        Assert.Equal("brightness", light.Text("color_mode"));
        box.Ha.Change("light.ceiling", removeAttributes: ["color_mode"]);
        await HomeBox.Until(() => box.Home.Client.Get("light.ceiling")!.Text("color_mode") is null);
        box.Ha.Push(new JsonObject { ["a"] = new JsonObject { ["light.new"] = new JsonObject { ["s"] = "on", ["a"] = new JsonObject() } } });
        await HomeBox.Until(() => box.Home.Client.Get("light.new") is not null);
        box.Ha.Remove("light.new");
        await HomeBox.Until(() => box.Home.Client.Get("light.new") is null);
    }

    [Fact]
    public async Task A_rejected_token_is_reported_and_not_retried_until_a_new_one_is_saved()
    {
        using var box = new HomeBox(connect: false);
        box.Home.Files.SaveConnection(new HaConnection("http://ha.test:8123", "wrong-token-ZZZ"));
        box.Home.Client.Start();
        await HomeBox.Until(() => box.Home.Client.Status == HaStatus.TokenRejected);
        await Task.Delay(150);
        Assert.Equal(1, box.Ha.Auths);
        box.Home.Files.SaveConnection(new HaConnection("http://ha.test:8123", box.Ha.Token));
        await HomeBox.Until(() => box.Home.Client.Status == HaStatus.Connected && box.Home.Client.Loaded);
        Assert.Equal(2, box.Ha.Auths);
    }

    [Fact]
    public async Task When_home_assistant_cannot_be_reached_it_retries_with_growing_waits_then_connects_and_starts_over()
    {
        using var box = new HomeBox();
        box.Ha.Reachable = false;
        box.Home.Client.Start();
        await HomeBox.Until(() => box.Delays.Count >= 4 && box.Home.Client.Status == HaStatus.CantReach);
        lock (box.Delays)
        {
            Assert.Equal([1, 2, 4, 8], box.Delays.Take(4).Select(d => (int)d.TotalSeconds).ToArray());
        }

        box.Ha.Reachable = true;
        await HomeBox.Until(() => box.Home.Client.Status == HaStatus.Connected && box.Home.Client.Loaded);
        // After a good connection the next drop waits the shortest time again.
        box.Delays.Clear();
        box.Ha.Reachable = false;
        box.Ha.DropAll();
        await HomeBox.Until(() => box.Delays.Count >= 1);
        Assert.Equal(TimeSpan.FromSeconds(1), box.Delays[0]);
    }

    [Fact]
    public void The_waits_grow_and_stop_at_thirty_seconds()
    {
        Assert.Equal([1, 2, 4, 8, 15, 30], HaClient.Backoff.Select(b => (int)b.TotalSeconds).ToArray());
    }

    [Fact]
    public async Task A_dropped_connection_comes_back_by_itself_with_fresh_states()
    {
        using var box = new HomeBox();
        await box.StartAsync();
        box.Ha.Set("light.kitchen", "on", new JsonObject { ["friendly_name"] = "Kitchen Lights" });
        box.Ha.DropAll();
        await HomeBox.Until(() => box.Ha.Connections >= 2 && box.Home.Client.Status == HaStatus.Connected && box.Home.Client.Get("light.kitchen")?.State == "on");
    }

    [Fact]
    public async Task A_server_that_does_not_answer_pings_is_dropped_and_reconnected()
    {
        var ha = HomeHouse.Build();
        var delays = 0;
        using var box = new HomeBox(ha);
        var client = new HaClient(ha, () => new HaConnection("http://ha.test:8123", ha.Token), (span, ct) =>
        {
            if (span == HaClient.PingEvery)
            {
                return Interlocked.Increment(ref delays) == 1 ? Task.CompletedTask : Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }

            return Task.Delay(1, ct);
        }, pongWithin: TimeSpan.FromMilliseconds(100));
        ha.IgnorePings = true;
        client.Start();
        await HomeBox.Until(() => ha.Connections >= 2);
        ha.IgnorePings = false;
        await HomeBox.Until(() => client.Status == HaStatus.Connected);
        await client.DisposeAsync();
    }

    [Fact]
    public async Task A_sign_in_that_may_not_read_rooms_still_connects_and_has_no_registry()
    {
        var ha = HomeHouse.Build();
        ha.AdminRegistry = false;
        using var box = new HomeBox(ha);
        await box.StartAsync();
        Assert.Null(box.Home.Client.Registry);
        Assert.Equal(HaStatus.Connected, box.Home.Client.Status);
    }

    [Fact]
    public async Task With_nothing_saved_it_says_not_set_up_and_never_connects()
    {
        using var box = new HomeBox(connect: false);
        box.Home.Client.Start();
        await Task.Delay(200);
        Assert.Equal(HaStatus.NotSetUp, box.Home.Client.Status);
        Assert.Equal(0, box.Ha.Connections);
    }

    [Fact]
    public async Task Saving_a_connection_later_connects_without_a_restart_and_forgetting_it_goes_quiet()
    {
        using var box = new HomeBox(connect: false);
        box.Home.Client.Start();
        await Task.Delay(100);
        box.Home.Files.SaveConnection(new HaConnection("http://ha.test:8123", box.Ha.Token));
        await HomeBox.Until(() => box.Home.Client.Status == HaStatus.Connected && box.Home.Client.Loaded);
        box.Home.Files.ForgetConnection();
        await HomeBox.Until(() => box.Home.Client.Status == HaStatus.NotSetUp);
        Assert.Empty(box.Home.Client.States);
    }

    [Fact]
    public async Task Call_service_sends_domain_service_target_and_data_and_reports_the_answer()
    {
        using var box = new HomeBox();
        await box.StartAsync();
        var ok = await box.Home.Client.CallServiceAsync("light", "turn_on", "light.ceiling", new JsonObject { ["brightness_pct"] = 40 });
        Assert.True(ok.Ok);
        var call = Assert.Single(box.Ha.Calls);
        Assert.Equal("light", call["domain"]!.GetValue<string>());
        Assert.Equal("turn_on", call["service"]!.GetValue<string>());
        Assert.Equal("light.ceiling", call["target"]!["entity_id"]!.GetValue<string>());
        Assert.Equal(40, call["service_data"]!["brightness_pct"]!.GetValue<int>());
        box.Ha.FailCalls = true;
        var bad = await box.Home.Client.CallServiceAsync("scene", "turn_on", "scene.movie");
        Assert.False(bad.Ok);
        Assert.Equal("Service blew up", bad.Error);
    }

    [Fact]
    public async Task Call_service_says_it_cannot_reach_home_assistant_when_not_connected()
    {
        using var box = new HomeBox(connect: false);
        var result = await box.Home.Client.CallServiceAsync("light", "turn_on", "light.ceiling");
        Assert.False(result.Ok);
        Assert.Equal("Can't reach Home Assistant.", result.Error);
        Assert.Empty(box.Ha.Calls);
    }

    [Fact]
    public async Task The_token_is_only_ever_in_the_sign_in_message_never_in_logs_or_to_string()
    {
        var log = new List<string>();
        var ha = HomeHouse.Build();
        var secret = "SECRET-TOKEN-do-not-leak-0123456789";
        ha.Token = "another";
        var client = new HaClient(ha, () => new HaConnection("http://ha.test:8123", secret), (s, ct) => s == HaClient.PingEvery ? Task.Delay(Timeout.InfiniteTimeSpan, ct) : Task.Delay(1, ct), log.Add);
        client.Start();
        await HomeBox.Until(() => client.Status == HaStatus.TokenRejected);
        ha.Reachable = false;
        ha.Token = secret;
        client.CredentialsChanged();
        await HomeBox.Until(() => client.Status == HaStatus.CantReach);
        await client.DisposeAsync();
        Assert.DoesNotContain(log, l => l.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(secret, new HaConnection("http://x:1", secret).ToString(), StringComparison.Ordinal);
        Assert.Contains("hidden", new HaConnection("http://x:1", secret).ToString());
        Assert.Null(client.Address is { } a && a.Contains(secret) ? a : null);
    }
}

public class HomeDashboardTests
{
    private static async Task<(HomeBox Box, HaDashboard Dash)> Make(Action<FakeHa>? tweak = null, HomeSettings? settings = null)
    {
        var ha = HomeHouse.Build();
        tweak?.Invoke(ha);
        var box = new HomeBox(ha);
        await box.StartAsync();
        return (box, HaDashboard.Build(box.Home.Client.States, box.Home.Client.Registry, settings ?? HomeSettings.Empty));
    }

    private static string[] Names(HaRoom room) => room.Items.Select(i => i.Name).ToArray();

    [Fact]
    public async Task Lights_are_grouped_by_room_with_room_switches_and_other_last()
    {
        var (box, dash) = await Make();
        using var _ = box;
        Assert.True(dash.Grouped);
        var rooms = dash.Rooms(HaTab.Lights);
        Assert.Equal(["Kitchen", "Living Room", "Other"], rooms.Select(r => r.Name).ToArray());
        Assert.Equal(["Fan", "Kitchen Lights"], Names(rooms[0]));
        // The lamp is in the living room through its device; the ceiling light by itself. The hidden one is gone.
        Assert.Equal(["Ceiling Lights", "Lamp"], Names(rooms[1]));
        // A light with no registry entry has no room: Other. A switch with no room is not a lamp and is left out.
        Assert.Equal(["Hall Light"], Names(rooms[2]));
        Assert.DoesNotContain(rooms.SelectMany(r => r.Items), i => i.EntityId == "switch.mystery");
    }

    [Fact]
    public async Task Hidden_disabled_diagnostic_and_config_entities_are_left_out()
    {
        var (box, dash) = await Make(ha =>
        {
            ha.Set("light.disabled", "off", new JsonObject { ["friendly_name"] = "Disabled" });
            ha.Reg("light.disabled", area: "living", disabledBy: "user");
            ha.Set("light.config", "off", new JsonObject { ["friendly_name"] = "Config" });
            ha.Reg("light.config", area: "living", category: "config");
        });
        using var _ = box;
        var all = dash.ByTab.Values.SelectMany(r => r).SelectMany(r => r.Items).Select(i => i.EntityId).ToHashSet();
        Assert.DoesNotContain("light.hidden_one", all);
        Assert.DoesNotContain("light.disabled", all);
        Assert.DoesNotContain("light.config", all);
        Assert.DoesNotContain("sensor.battery", all);
    }

    [Fact]
    public async Task The_other_tabs_hold_climate_cameras_scenes_and_the_security_things()
    {
        var (box, dash) = await Make();
        using var _ = box;
        Assert.Equal(["Downstairs"], Names(dash.Rooms(HaTab.Climate).Single()));
        Assert.Equal(["Front Door Cam"], Names(dash.Rooms(HaTab.Cameras).Single(r => r.Name == "Garage")));
        Assert.Equal(["Driveway"], Names(dash.Rooms(HaTab.Cameras).Single(r => r.Name == "Other")));
        var scenes = dash.Rooms(HaTab.Scenes).Single().Items;
        Assert.Equal([HaKind.Script, HaKind.Scene], scenes.OrderBy(i => i.Name, StringComparer.Ordinal).Select(i => i.Kind).ToArray());
        var security = dash.Rooms(HaTab.Security).SelectMany(r => r.Items).Select(i => (i.EntityId, i.Kind)).OrderBy(x => x.EntityId).ToArray();
        Assert.Equal([("alarm_control_panel.house", HaKind.Alarm), ("cover.garage", HaKind.Garage), ("lock.front", HaKind.Lock)], security);
    }

    [Fact]
    public async Task Only_garage_covers_count_as_garage_doors()
    {
        var (box, dash) = await Make();
        using var _ = box;
        Assert.DoesNotContain(dash.ByTab.Values.SelectMany(r => r).SelectMany(r => r.Items), i => i.EntityId == "cover.blind");
    }

    [Fact]
    public async Task Rooms_that_cannot_be_read_give_flat_lists_sorted_by_name()
    {
        var (box, dash) = await Make(ha => ha.AdminRegistry = false);
        using var _ = box;
        Assert.False(dash.Grouped);
        var lights = dash.Rooms(HaTab.Lights).Single();
        Assert.Equal(["Ceiling Lights", "Fan", "Hall Light", "Hidden One", "Kitchen Lights", "Lamp", "Mystery Plug"], Names(lights));
        Assert.Equal(HaDashboard.AllName, lights.Name);
    }

    [Fact]
    public async Task What_the_person_hid_is_left_out_and_the_all_view_still_has_it()
    {
        var settings = new HomeSettings(new HashSet<string> { "kitchen" }, new HashSet<string> { "light.lamp" }, DoorbellSettings.None);
        var (box, dash) = await Make(settings: settings);
        using var _ = box;
        var lights = dash.Rooms(HaTab.Lights);
        Assert.Equal(["Living Room", "Other"], lights.Select(r => r.Name).ToArray());
        Assert.Equal(["Ceiling Lights"], Names(lights[0]));
        var all = HaDashboard.BuildAll(box.Home.Client.States, box.Home.Client.Registry);
        Assert.Contains(all.Rooms(HaTab.Lights), r => r.Name == "Kitchen");
        Assert.Contains(all.Rooms(HaTab.Lights).SelectMany(r => r.Items), i => i.EntityId == "light.lamp");
    }

    [Fact]
    public async Task The_other_group_can_be_hidden_too()
    {
        var settings = new HomeSettings(new HashSet<string> { HomeSettings.OtherArea }, new HashSet<string>(), DoorbellSettings.None);
        var (box, dash) = await Make(settings: settings);
        using var _ = box;
        Assert.DoesNotContain(dash.Rooms(HaTab.Lights), r => r.Name == "Other");
        Assert.DoesNotContain(dash.Rooms(HaTab.Cameras), r => r.Name == "Other");
    }

    [Fact]
    public void A_name_comes_from_friendly_name_then_the_registry_then_the_entity_id()
    {
        var states = new[] { new HaState("light.big_lamp", "on", new JsonObject(), null) };
        var reg = new HaRegistry([], [], [new HaRegistryEntity("light.big_lamp", null, null, null, null, null, "Registry Lamp")]);
        Assert.Equal("Registry Lamp", HaDashboard.Build(states, reg, HomeSettings.Empty).Rooms(HaTab.Lights).Single().Items.Single().Name);
        Assert.Equal("Big lamp", HaDashboard.Build(states, null, HomeSettings.Empty).Rooms(HaTab.Lights).Single().Items.Single().Name);
    }
}

public class HomeActionsTests
{
    private static HaItem Item(string id, HaKind kind) => new(id, kind, id, null, "x");

    private static HaState State(string id, string state, JsonObject? a = null) => new(id, state, a ?? new JsonObject(), null);

    [Fact]
    public void Ok_toggles_lights_and_switches_by_their_state_and_ignores_unavailable_ones()
    {
        var light = Item("light.a", HaKind.Light);
        Assert.Equal("turn_off", HaActions.Toggle(light, State("light.a", "on"))!.Service);
        Assert.Equal("turn_on", HaActions.Toggle(light, State("light.a", "off"))!.Service);
        Assert.Null(HaActions.Toggle(light, State("light.a", "unavailable")));
        Assert.Null(HaActions.Toggle(light, null));
        Assert.Equal("switch", HaActions.Toggle(Item("switch.a", HaKind.Switch), State("switch.a", "off"))!.Domain);
        Assert.Null(HaActions.Toggle(Item("scene.a", HaKind.Scene), State("scene.a", "x")));
    }

    [Fact]
    public void Only_lights_with_more_than_on_off_can_be_dimmed_and_steps_are_ten_percent_never_zero()
    {
        var light = Item("light.a", HaKind.Light);
        var dim = State("light.a", "on", new JsonObject { ["brightness"] = 128, ["supported_color_modes"] = new JsonArray("brightness") });
        Assert.True(HaActions.Dimmable(light, dim));
        Assert.False(HaActions.Dimmable(light, State("light.a", "on", new JsonObject { ["supported_color_modes"] = new JsonArray("onoff") })));
        Assert.False(HaActions.Dimmable(Item("switch.a", HaKind.Switch), dim));
        Assert.Equal(50, HaActions.Percent(dim));
        Assert.Equal(40, HaActions.Dim(light, dim, -1)!.Data!["brightness_pct"]!.GetValue<int>());
        Assert.Equal(60, HaActions.Dim(light, dim, 1)!.Data!["brightness_pct"]!.GetValue<int>());
        var low = State("light.a", "on", new JsonObject { ["brightness"] = 5, ["supported_color_modes"] = new JsonArray("brightness") });
        Assert.Equal(1, HaActions.Dim(light, low, -1)!.Data!["brightness_pct"]!.GetValue<int>());
        var full = State("light.a", "on", new JsonObject { ["brightness"] = 255, ["supported_color_modes"] = new JsonArray("brightness") });
        Assert.Equal(100, HaActions.Dim(light, full, 1)!.Data!["brightness_pct"]!.GetValue<int>());
        // A light that is off starts from nothing: brighter gives 10 percent.
        var off = State("light.a", "off", new JsonObject { ["supported_color_modes"] = new JsonArray("brightness") });
        Assert.Equal(10, HaActions.Dim(light, off, 1)!.Data!["brightness_pct"]!.GetValue<int>());
    }

    [Fact]
    public void The_thermostat_moves_one_degree_inside_its_limits_and_never_without_a_single_target()
    {
        var item = Item("climate.a", HaKind.Climate);
        var heat = State("climate.a", "heat", new JsonObject { ["temperature"] = 70, ["min_temp"] = 50, ["max_temp"] = 72 });
        Assert.Equal(71, HaActions.Warmer(item, heat, 1)!.Data!["temperature"]!.GetValue<double>());
        Assert.Equal(69, HaActions.Warmer(item, heat, -1)!.Data!["temperature"]!.GetValue<double>());
        Assert.Equal("climate", HaActions.Warmer(item, heat, 1)!.Domain);
        Assert.Equal("set_temperature", HaActions.Warmer(item, heat, 1)!.Service);
        Assert.Null(HaActions.Warmer(item, State("climate.a", "heat", new JsonObject { ["temperature"] = 72, ["max_temp"] = 72 }), 1));
        Assert.Null(HaActions.Warmer(item, State("climate.a", "heat_cool", new JsonObject { ["target_temp_low"] = 66, ["target_temp_high"] = 72 }), 1));
        Assert.Null(HaActions.Warmer(item, State("climate.a", "unavailable"), 1));
    }

    [Fact]
    public void A_heat_cool_range_reads_as_a_range_and_no_target_as_a_dash()
    {
        var range = State("c", "heat_cool", new JsonObject { ["target_temp_low"] = 66, ["target_temp_high"] = 72 });
        Assert.Equal("66–72°F", HaActions.TargetText(range, "°F", null));
        Assert.Equal("70°F", HaActions.TargetText(State("c", "heat", new JsonObject { ["temperature"] = 70 }), "°F", 70));
        Assert.Equal("–", HaActions.TargetText(State("c", "off"), "°F", null));
    }

    [Fact]
    public void Modes_read_in_plain_words()
    {
        Assert.Equal("Heat", HaActions.Mode(State("c", "heat")));
        Assert.Equal("Heat / Cool", HaActions.Mode(State("c", "heat_cool")));
        Assert.Equal("Fan only", HaActions.Mode(State("c", "fan_only")));
        Assert.Equal("Unavailable", HaActions.Mode(State("c", "unavailable")));
        Assert.Equal("Heating now", HaActions.Action(State("c", "heat", new JsonObject { ["hvac_action"] = "heating" })));
    }

    [Fact]
    public void Locks_garage_doors_and_the_alarm_need_the_pin_and_nothing_else_does()
    {
        foreach (var kind in new[] { HaKind.Lock, HaKind.Garage, HaKind.Alarm })
        {
            Assert.True(HaActions.NeedsPin(kind));
        }

        foreach (var kind in new[] { HaKind.Light, HaKind.Switch, HaKind.Climate, HaKind.Camera, HaKind.Scene, HaKind.Script })
        {
            Assert.False(HaActions.NeedsPin(kind));
        }
    }

    [Fact]
    public void What_a_secure_tile_does_follows_its_state()
    {
        var lockItem = Item("lock.a", HaKind.Lock);
        Assert.Equal(("unlock", "unlock"), (HaActions.Secure(lockItem, State("lock.a", "locked"))!.Value.Call.Service, HaActions.Secure(lockItem, State("lock.a", "locked"))!.Value.Verb));
        Assert.Equal("lock", HaActions.Secure(lockItem, State("lock.a", "unlocked"))!.Value.Call.Service);
        var garage = Item("cover.g", HaKind.Garage);
        Assert.Equal("open_cover", HaActions.Secure(garage, State("cover.g", "closed"))!.Value.Call.Service);
        Assert.Equal("close_cover", HaActions.Secure(garage, State("cover.g", "open"))!.Value.Call.Service);
        Assert.Equal("stop_cover", HaActions.Secure(garage, State("cover.g", "opening"))!.Value.Call.Service);
        var alarm = Item("alarm_control_panel.a", HaKind.Alarm);
        Assert.Equal("alarm_arm_home", HaActions.Secure(alarm, State("alarm_control_panel.a", "disarmed"))!.Value.Call.Service);
        Assert.Equal("alarm_disarm", HaActions.Secure(alarm, State("alarm_control_panel.a", "armed_away"))!.Value.Call.Service);
        Assert.Null(HaActions.Secure(lockItem, State("lock.a", "unavailable")));
        Assert.Null(HaActions.Secure(lockItem, null));
    }

    [Fact]
    public void A_scene_that_has_never_run_reports_unknown_and_can_still_be_pressed()
    {
        var item = Item("scene.a", HaKind.Scene);
        Assert.False(State("scene.a", "unknown").Unavailable);
        Assert.NotNull(HaActions.RunScene(item, State("scene.a", "unknown")));
        Assert.True(State("scene.a", "unavailable").Unavailable);
    }

    [Fact]
    public void Scenes_and_scripts_run_with_their_own_service()
    {
        Assert.Equal(("scene", "turn_on"), (HaActions.RunScene(Item("scene.a", HaKind.Scene), State("scene.a", "x"))!.Domain, HaActions.RunScene(Item("scene.a", HaKind.Scene), State("scene.a", "x"))!.Service));
        Assert.Equal("script", HaActions.RunScene(Item("script.a", HaKind.Script), State("script.a", "off"))!.Domain);
        Assert.Null(HaActions.RunScene(Item("scene.a", HaKind.Scene), State("scene.a", "unavailable")));
    }

    [Fact]
    public void Tiles_say_their_state_in_plain_words()
    {
        var light = Item("light.a", HaKind.Light);
        var dim = new JsonObject { ["brightness"] = 128, ["supported_color_modes"] = new JsonArray("brightness") };
        Assert.Equal("On · 50%", HaActions.StateText(light, State("light.a", "on", dim)));
        Assert.Equal("Off", HaActions.StateText(light, State("light.a", "off")));
        Assert.Equal("Unavailable", HaActions.StateText(light, State("light.a", "unavailable")));
        Assert.Equal("Locked", HaActions.StateText(Item("lock.a", HaKind.Lock), State("lock.a", "locked")));
        Assert.Equal("Armed away", HaActions.StateText(Item("alarm_control_panel.a", HaKind.Alarm), State("alarm_control_panel.a", "armed_away")));
        Assert.Equal("70°F", HaActions.Temp(70, "°F"));
        Assert.Equal("21.5°C", HaActions.Temp(21.5, "°C"));
    }
}

public class HomeInputAndFilesTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-homefiles-");

    public void Dispose() => _dir.Delete(true);

    [Theory]
    [InlineData("http://192.168.1.50:8123", "http://192.168.1.50:8123")]
    [InlineData("  HTTP://Home.Local:8123/  ", "http://home.local:8123")]
    [InlineData("https://ha.example.com", "https://ha.example.com")]
    [InlineData("http://homeassistant.local", "http://homeassistant.local")]
    public void Good_addresses_are_cleaned_up(string typed, string expected)
    {
        Assert.True(HaInput.TryUrl(typed, out var url, out _));
        Assert.Equal(expected, url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("192.168.1.50:8123")]
    [InlineData("ftp://192.168.1.50")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://")]
    [InlineData("http://user:pass@host:8123")]
    [InlineData("http://host:8123/api/websocket")]
    [InlineData("http://host:8123?x=1")]
    [InlineData("http://host :8123")]
    [InlineData("http://host:99999")]
    public void Bad_addresses_are_refused_with_a_plain_sentence(string typed)
    {
        Assert.False(HaInput.TryUrl(typed, out var url, out var message));
        Assert.Equal("", url);
        Assert.False(string.IsNullOrWhiteSpace(message));
        Assert.DoesNotContain("Exception", message);
    }

    [Fact]
    public void An_address_that_is_far_too_long_is_refused()
    {
        Assert.False(HaInput.TryUrl("http://" + new string('a', 300), out _, out _));
    }

    [Fact]
    public void A_token_must_be_typed_and_be_one_line_without_spaces()
    {
        Assert.True(HaInput.TryToken("  abc.DEF-123  ", out var token, out _));
        Assert.Equal("abc.DEF-123", token);
        Assert.False(HaInput.TryToken("", out _, out var empty));
        Assert.Equal(HaInput.TokenMessage, empty);
        Assert.False(HaInput.TryToken("   ", out _, out _));
        Assert.False(HaInput.TryToken("two words", out _, out var bad));
        Assert.Equal(HaInput.TokenBadMessage, bad);
        Assert.False(HaInput.TryToken("line\nbreak", out _, out _));
        Assert.False(HaInput.TryToken(new string('a', 5000), out _, out _));
    }

    [Fact]
    public void The_connection_is_saved_privately_and_read_back_and_forgotten()
    {
        var files = new HomeFiles(_dir.FullName);
        Assert.Null(files.LoadConnection());
        Assert.True(files.SaveConnection(new HaConnection("http://ha.test:8123", "tok-123")));
        var back = files.LoadConnection()!;
        Assert.Equal(("http://ha.test:8123", "tok-123"), (back.Url, back.Token));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(files.Dir, HomeFiles.ConnectionFile)));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(files.Dir));
        }

        Assert.False(File.Exists(Path.Combine(files.Dir, HomeFiles.ConnectionFile + ".tmp")));
        Assert.True(files.ForgetConnection());
        Assert.Null(files.LoadConnection());
        Assert.False(files.HasConnection);
    }

    [Fact]
    public void A_damaged_or_hand_edited_file_is_ignored_not_trusted()
    {
        var files = new HomeFiles(_dir.FullName);
        Directory.CreateDirectory(files.Dir);
        File.WriteAllText(Path.Combine(files.Dir, HomeFiles.ConnectionFile), "{ not json");
        Assert.Null(files.LoadConnection());
        File.WriteAllText(Path.Combine(files.Dir, HomeFiles.ConnectionFile), """{"url":"file:///etc/passwd","token":"x"}""");
        Assert.Null(files.LoadConnection());
        File.WriteAllText(Path.Combine(files.Dir, HomeFiles.ConnectionFile), """{"url":"http://ha:8123","token":""}""");
        Assert.Null(files.LoadConnection());
        File.WriteAllText(Path.Combine(files.Dir, HomeFiles.SettingsFile), "garbage");
        Assert.Equal(HomeSettings.Empty.Doorbell, files.LoadSettings().Doorbell);
    }

    [Fact]
    public void Settings_round_trip_and_forgetting_everything_removes_the_keep_folder()
    {
        var files = new HomeFiles(_dir.FullName);
        var saved = new HomeSettings(new HashSet<string> { "kitchen" }, new HashSet<string> { "light.a", "light.b" }, new DoorbellSettings(false, "camera.front", ["binary_sensor.ring", "binary_sensor.person"]));
        Assert.True(files.SaveSettings(saved));
        var back = files.LoadSettings();
        Assert.Equal(["kitchen"], back.HiddenAreas.ToArray());
        Assert.Equal(["light.a", "light.b"], back.HiddenEntities.Order().ToArray());
        Assert.False(back.Doorbell.Enabled);
        Assert.Equal("camera.front", back.Doorbell.Camera);
        Assert.Equal(["binary_sensor.ring", "binary_sensor.person"], back.Doorbell.Triggers);
        files.SaveConnection(new HaConnection("http://ha.test:8123", "tok"));
        files.ForgetAll();
        Assert.False(Directory.Exists(files.Dir));
        Assert.Null(files.LoadConnection());
    }

    [Fact]
    public void The_doorbell_is_ready_only_with_a_camera_a_trigger_and_the_switch_on()
    {
        Assert.False(DoorbellSettings.None.Ready);
        Assert.False(new DoorbellSettings(true, "camera.a", []).Ready);
        Assert.False(new DoorbellSettings(true, null, ["binary_sensor.a"]).Ready);
        Assert.False(new DoorbellSettings(false, "camera.a", ["binary_sensor.a"]).Ready);
        Assert.True(new DoorbellSettings(true, "camera.a", ["binary_sensor.a"]).Ready);
    }
}

public class HomeProbeTests
{
    [Fact]
    public async Task A_good_address_and_token_report_what_was_found_in_plain_words()
    {
        var ha = HomeHouse.Build();
        var result = await HaProbe.TestAsync(new HaConnection("http://ha.test:8123", ha.Token), ha);
        Assert.True(result.Ok);
        Assert.Equal(new HaCounts(5, 1, 2, 1, 1, 1, 1), result.Counts);
        Assert.Equal("Connected to Home Assistant 2026.12.1. Found 5 lights, 1 thermostat, 2 cameras, 1 scene, 1 lock, 1 garage door and 1 alarm.", result.Message);
    }

    [Fact]
    public async Task An_address_that_cannot_be_reached_says_so()
    {
        var ha = HomeHouse.Build();
        ha.Reachable = false;
        var result = await HaProbe.TestAsync(new HaConnection("http://ha.test:8123", ha.Token), ha);
        Assert.Equal(ProbeKind.CantReach, result.Kind);
        Assert.Equal(HaProbe.CantReachText, result.Message);
        Assert.Contains("Couldn't reach Home Assistant", result.Message);
    }

    [Fact]
    public async Task Something_that_is_not_home_assistant_is_a_cant_reach_too()
    {
        var ha = HomeHouse.Build();
        ha.NotHomeAssistant = true;
        var result = await HaProbe.TestAsync(new HaConnection("http://ha.test:8123", ha.Token), ha);
        Assert.Equal(ProbeKind.CantReach, result.Kind);
    }

    [Fact]
    public async Task A_bad_token_says_the_token_was_turned_down_not_that_nothing_was_reachable()
    {
        var ha = HomeHouse.Build();
        var result = await HaProbe.TestAsync(new HaConnection("http://ha.test:8123", "nope"), ha);
        Assert.Equal(ProbeKind.TokenRejected, result.Kind);
        Assert.Equal(HaProbe.TokenRejectedText, result.Message);
        Assert.DoesNotContain("nope", result.Message);
    }

    [Fact]
    public void Counts_read_naturally_with_one_and_many()
    {
        Assert.Equal("0 lights, 1 thermostat, 0 cameras, 0 scenes, 0 locks, 0 garage doors and 0 alarms", new HaCounts(0, 1, 0, 0, 0, 0, 0).Sentence());
        Assert.Equal("2 lights, 2 thermostats, 2 cameras, 2 scenes, 2 locks, 2 garage doors and 2 alarms", new HaCounts(2, 2, 2, 2, 2, 2, 2).Sentence());
    }

    [Fact]
    public async Task The_web_page_never_contains_the_token_only_whether_one_is_saved()
    {
        using var box = new HomeBox();
        var part = new HomeWebPart(box.Home, new AppsPaths());
        var html = part.Render("<input type=\"hidden\" name=\"csrf\" value=\"c\">", "http://ha.test:8123", (true, "Connected."));
        Assert.DoesNotContain(box.Ha.Token, html);
        Assert.Contains("A token is saved. Leave this empty to keep it.", html);
        Assert.Contains("type=\"password\"", html);
        Assert.Contains("value=\"http://ha.test:8123\"", html);
        Assert.Contains("Forget this connection", html);
        box.Home.Files.ForgetConnection();
        var fresh = part.Render("", null, null);
        Assert.Contains("Paste the token here", fresh);
        Assert.DoesNotContain("Forget this connection", fresh);
        Assert.Contains("Not set up yet", fresh);
        await Task.CompletedTask;
    }

    [Fact]
    public void The_web_page_escapes_what_was_typed()
    {
        using var box = new HomeBox(connect: false);
        var part = new HomeWebPart(box.Home, new AppsPaths());
        var html = part.Render("", "\"><script>alert(1)</script>", (false, "<b>bad</b>"));
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<b>bad</b>", html);
    }
}

public class HomeCameraProxyTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Seen = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add(request);
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Image(byte[] bytes, string type = "image/jpeg") =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) { Headers = { ContentType = new(type) } } };

    [Fact]
    public async Task A_picture_is_fetched_with_the_token_on_the_server_side_and_handed_back_without_it()
    {
        var handler = new Handler(_ => Image([1, 2, 3, 4]));
        var proxy = new CameraProxy(() => new HaConnection("http://ha.test:8123", "tok-ABC"), handler);
        var still = await proxy.StillAsync("camera.front_door", default);
        Assert.Equal([1, 2, 3, 4], still!.Value.Bytes);
        Assert.Equal("image/jpeg", still.Value.Type);
        var request = Assert.Single(handler.Seen);
        Assert.Equal("http://ha.test:8123/api/camera_proxy/camera.front_door", request.RequestUri!.ToString());
        Assert.Equal("Bearer tok-ABC", request.Headers.Authorization!.ToString());
        Assert.DoesNotContain("tok-ABC", request.RequestUri.ToString());
        Assert.Equal("/home-data/camera/camera.front_door", HomeEndpoints.CameraUrl("camera.front_door"));
        Assert.DoesNotContain("tok", HomeEndpoints.CameraUrl("camera.front_door"));
    }

    [Theory]
    [InlineData("light.kitchen")]
    [InlineData("camera.")]
    [InlineData("camera.a/../../../etc")]
    [InlineData("camera.A")]
    [InlineData("camera.a b")]
    [InlineData("../camera.a")]
    [InlineData("")]
    public async Task Only_real_camera_names_are_ever_asked_for(string name)
    {
        var handler = new Handler(_ => Image([1]));
        var proxy = new CameraProxy(() => new HaConnection("http://ha.test:8123", "t"), handler);
        Assert.Null(await proxy.StillAsync(name, default));
        Assert.Empty(handler.Seen);
    }

    [Fact]
    public async Task No_picture_comes_back_when_not_set_up_when_home_assistant_says_no_or_when_it_is_not_a_picture()
    {
        var none = new CameraProxy(() => null, new Handler(_ => Image([1])));
        Assert.Null(await none.StillAsync("camera.a", default));
        var gone = new CameraProxy(() => new HaConnection("http://ha.test:8123", "t"), new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Assert.Null(await gone.StillAsync("camera.a", default));
        var html = new CameraProxy(() => new HaConnection("http://ha.test:8123", "t"), new Handler(_ => Image([60, 104], "text/html")));
        Assert.Null(await html.StillAsync("camera.a", default));
        var down = new CameraProxy(() => new HaConnection("http://ha.test:8123", "t"), new Handler(_ => throw new HttpRequestException("down")));
        Assert.Null(await down.StillAsync("camera.a", default));
    }

    [Fact]
    public async Task A_picture_that_is_too_big_is_refused()
    {
        var proxy = new CameraProxy(() => new HaConnection("http://ha.test:8123", "t"), new Handler(_ => Image(new byte[CameraProxy.MaxStillBytes + 10])));
        Assert.Null(await proxy.StillAsync("camera.a", default));
    }
}
