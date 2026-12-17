using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Finding the game controllers in /proc/bus/input/devices.</summary>
public class ControllerDevicesTests
{
    private static string Bit8(string name, string vendor, string product, int ev, int bus) =>
        TestPads.Block(name, vendor, product, $"event{ev} js2", "7cdb000000000000 0 0 0 0", bus);

    [Fact]
    public void Only_game_controllers_are_found_not_keyboards_mice_tablets_power_buttons_or_CEC_remotes()
    {
        var text = TestPads.Proc(
            TestPads.KeyboardBlock, TestPads.PowerBlock, TestPads.TabletBlock, TestPads.CecBlock, TestPads.XboxBlock(5), TestPads.F310Block(6));
        var found = ControllerDevices.Parse(text);
        Assert.Equal([TestPads.Xbox, TestPads.F310], found.Select(c => c.Key));
        Assert.Equal([5, 6], found.Select(c => c.Event));
    }

    [Fact]
    public void A_CEC_remote_is_out_by_its_keys_alone()
    {
        // Even with an unremarkable name: no key in BTN_JOYSTICK..BTN_THUMBR or BTN_TRIGGER_HAPPY, no controller.
        var text = TestPads.Block("Some Remote", "2548", "1002", "kbd event8", "1000000000007 ff9f207ac14057ff febeffdfffefffff fffffffffffffffe");
        Assert.Empty(ControllerDevices.Parse(text));
    }

    [Fact]
    public void A_pad_with_a_name_that_says_CEC_or_HDMI_is_not_one()
    {
        Assert.Empty(ControllerDevices.Parse(TestPads.Block("vc4-hdmi-0", "0000", "0000", "event2 js0", "7cdb000000000000 0 0 0 0")));
        Assert.Empty(ControllerDevices.Parse(TestPads.Block("Pulse-Eight CEC", "2548", "1002", "event2 js0", "7cdb000000000000 0 0 0 0")));
    }

    [Fact]
    public void The_key_ranges_are_BTN_JOYSTICK_to_BTN_THUMBR_and_BTN_TRIGGER_HAPPY()
    {
        // Bit 0x120 = 288: word 4 (bits 256..319) bit 32. Bit 0x13e = 318: bit 62. Bit 0x13f = 319 (BTN_THUMBR is 0x13e; 0x13f is not a button) is out.
        Assert.Single(ControllerDevices.Parse(TestPads.Block("Low", "1111", "2222", "event1", "100000000 0 0 0 0")));
        Assert.Single(ControllerDevices.Parse(TestPads.Block("High", "1111", "2222", "event1", "4000000000000000 0 0 0 0")));
        Assert.Empty(ControllerDevices.Parse(TestPads.Block("Out", "1111", "2222", "event1", "8000000000000000 0 0 0 0")));
        Assert.Empty(ControllerDevices.Parse(TestPads.Block("Below", "1111", "2222", "event1", "80000000 0 0 0 0")));
        // BTN_TRIGGER_HAPPY1 = 0x2c0 = 704: word 11 bit 0.
        Assert.Single(ControllerDevices.Parse(TestPads.Block("Happy", "1111", "2222", "event1", "1 0 0 0 0 0 0 0 0 0 0 0")));
        // A mouse's BTN_LEFT (0x110) and a tablet's BTN_TOUCH (0x14a) are not controllers.
        Assert.Empty(ControllerDevices.Parse(TestPads.Block("Mouse", "1111", "2222", "event1", "70000 0 0 0 0")));
        // BTN_TOUCH = 0x14a = 330: word 5 bit 10.
        Assert.Empty(ControllerDevices.Parse(TestPads.Block("Touch", "1111", "2222", "event1", "400 0 0 0 0 0")));
    }

    [Fact]
    public void Two_identical_controllers_are_one_entry_with_the_lowest_event()
    {
        var text = TestPads.Proc(TestPads.XboxBlock(9), TestPads.F310Block(7), TestPads.XboxBlock(4));
        var found = ControllerDevices.Parse(text);
        Assert.Equal(2, found.Count);
        Assert.Equal(new DetectedController(TestPads.Xbox, 2, 4, "usb-0000:00:14.0-1/input0"), found[0]);
        Assert.Equal(new DetectedController(TestPads.F310, 1, 7, "usb-0000:00:14.0-1/input0"), found[1]);
    }

    [Fact]
    public void The_physical_location_is_read_from_the_lowest_event()
    {
        var a = TestPads.XboxBlock(9).Replace("usb-0000:00:14.0-1/input0", "usb-0000:00:14.0-2/input0");
        var b = TestPads.XboxBlock(4).Replace("usb-0000:00:14.0-1/input0", "usb-0000:00:14.0-3/input0");
        Assert.Equal("usb-0000:00:14.0-3/input0", ControllerDevices.Parse(a + b).Single().Phys);
        Assert.Equal(string.Empty, ControllerDevices.Parse(TestPads.XboxBlock().Replace("P: Phys=usb-0000:00:14.0-1/input0\n", string.Empty)).Single().Phys);
    }

    [Fact]
    public void The_8BitDo_over_USB_and_over_Bluetooth_are_two_kinds_with_their_own_ids()
    {
        var text = TestPads.Proc(Bit8("8BitDo Pro 2", "2dc8", "3106", 10, 3), Bit8("8BitDo Pro 2", "2dc8", "6006", 11, 5));
        Assert.Equal([TestPads.BitDoUsb, TestPads.BitDoBt], ControllerDevices.Parse(text).Select(c => c.Key));
    }

    [Fact]
    public void Ids_are_lower_case_four_digit_hex_and_a_device_needs_an_event_handler()
    {
        var upper = TestPads.Block("Pad", "ABCD", "00FF", "event3 js0", "7cdb000000000000 0 0 0 0");
        Assert.Equal(new ControllerKey("abcd", "00ff", "Pad"), ControllerDevices.Parse(upper).Single().Key);
        Assert.Empty(ControllerDevices.Parse(TestPads.Block("Pad", "abcd", "00ff", "js0", "7cdb000000000000 0 0 0 0")));
    }

    [Fact]
    public void Hostile_names_never_get_through()
    {
        var keys = "7cdb000000000000 0 0 0 0";
        // A quote, a backslash, a name over 80 characters.
        var text = TestPads.Block("Evil\"name", "1111", "0001", "event1", keys)
            + TestPads.Block("Evil\\name", "1111", "0002", "event2", keys)
            + TestPads.Block(new string('n', 81), "1111", "0003", "event3", keys)
            // A name with a line break in it: the first half has no closing quote, the rest is not a line of the file.
            + "I: Bus=0003 Vendor=1111 Product=0004 Version=0001\nN: Name=\"Evil\nname\"\nH: Handlers=event4 js0\nB: KEY=" + keys + "\n\n"
            // A name that tries to add a second device: it is cut at its own line and nothing it adds is believed.
            + "I: Bus=0003 Vendor=1111 Product=0005 Version=0001\nN: Name=\"x\n\nI: Bus=0003 Vendor=dead Product=beef Version=0001\nN: Name=\"Fake\"\nH: Handlers=event5\nB: KEY=" + keys + "\n\n"
            + TestPads.XboxBlock(6);
        var found = ControllerDevices.Parse(text);
        Assert.DoesNotContain(found, c => c.Key.Name.Contains('"') || c.Key.Name.Contains('\\') || c.Key.Name.Length > 80 || c.Key.Name.Contains('\n'));
        Assert.Contains(found, c => c.Key == TestPads.Xbox);
        Assert.DoesNotContain(found, c => c.Key.Vendor == "1111");
    }

    [Fact]
    public void Garbage_and_empty_input_find_nothing_and_a_missing_file_too()
    {
        Assert.Empty(ControllerDevices.Parse(string.Empty));
        Assert.Empty(ControllerDevices.Parse("garbage\nN: Name=\"x\"\nB: KEY=zzzz\n\n"));
        Assert.Empty(ControllerDevices.Scan(Path.Combine(Path.GetTempPath(), "couchbox-no-such-file-" + Guid.NewGuid())));
    }

    [Fact]
    public void A_file_on_disk_is_read()
    {
        var path = Path.Combine(Path.GetTempPath(), "couchbox-proc-" + Guid.NewGuid());
        try
        {
            File.WriteAllText(path, TestPads.Proc(TestPads.XboxBlock()));
            Assert.Equal([TestPads.Xbox], ControllerDevices.Scan(path).Select(c => c.Key));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("Microsoft X-Box 360 pad (STANDARD GAMEPAD Vendor: 045e Product: 028e)", true)]
    [InlineData("Microsoft X-Box 360 pad (STANDARD GAMEPAD Vendor: 045E Product: 028E)", true)]
    [InlineData("045e-028e-Microsoft X-Box 360 pad", true)]
    [InlineData("Logitech Gamepad F310 (STANDARD GAMEPAD Vendor: 046d Product: c21d)", false)]
    [InlineData("Microsoft X-Box 360 pad (Vendor: 045e Product: 02e0)", false)]
    [InlineData("microsoft x-box 360 pad", true)]
    [InlineData("Microsoft X-Box 360 pad v2", true)]
    [InlineData("Logitech Gamepad F310", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void The_browsers_pad_id_is_matched_by_vendor_and_product_or_else_by_the_start_of_the_name(string? id, bool expected)
    {
        Assert.Equal(expected, TestPads.Xbox.MatchesPadId(id));
    }
}

/// <summary>The stock profiles, their score (RetroArch 1.22.2), the generated profile, the per-game folder and the config.</summary>
public class ControllerAutoconfigTests : PlayerTestBase
{
    private static GameEntry Game(string system, string core) => new("T", system, system, core, "/x/t.sfc");

    private static StockProfile Stock(string text, string file = "x.cfg") => new(file, text);

    private ControllerMapStore SaveMap(ControllerKey key, string system, params (string Button, string Place)[] sets)
    {
        var store = new ControllerMapStore(Games);
        var map = new ControllerMap(ControllerPads.For(system)!);
        foreach (var (button, place) in sets)
        {
            map.Set(button, place);
        }

        store.Save(key, map);
        return store;
    }

    private void Connect(params string[] blocks) => File.WriteAllText(Games.ProcInputDevices, TestPads.Proc(blocks));

    private string Udev(string system) => Path.Combine(Games.RunDir, "autoconfig", system, "udev");

    // ---- scoring ----

    [Theory]
    [InlineData("input_device = \"Microsoft X-Box 360 pad\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\n", 50)]
    [InlineData("input_device = \"Other Name\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\n", 30)]
    [InlineData("input_device = \"Microsoft X-Box 360 pad\"\ninput_vendor_id = \"1\"\ninput_product_id = \"2\"\n", 20)]
    [InlineData("input_device = \"Microsoft X-Box 360 pad\"\n", 20)]
    [InlineData("input_device = \"Nope\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"655\"\n", 0)]
    [InlineData("input_device = \"Nope\"\ninput_vendor_id = \"1118\"\n", 0)]
    [InlineData("input_device = \"Nope\"\ninput_vendor_id = \"0\"\ninput_product_id = \"0\"\n", 0)]
    [InlineData("# nothing here\n", 0)]
    public void The_score_is_30_for_the_ids_and_20_for_the_exact_name(string text, int expected)
    {
        Assert.Equal(expected, Stock(text).Affinity(TestPads.Xbox));
    }

    [Fact]
    public void Alternatives_add_their_number_and_the_best_one_counts()
    {
        var text = "input_device = \"Nope\"\ninput_vendor_id = \"1\"\ninput_product_id = \"2\"\n"
            + "input_device_alt1 = \"Microsoft X-Box 360 pad\"\ninput_vendor_id_alt1 = \"9\"\ninput_product_id_alt1 = \"9\"\n"
            + "input_device_alt3 = \"Microsoft X-Box 360 pad\"\ninput_vendor_id_alt3 = \"1118\"\ninput_product_id_alt3 = \"654\"\n";
        Assert.Equal(53, Stock(text).Affinity(TestPads.Xbox));
        Assert.Equal(0, Stock(text).Affinity(TestPads.F310));
        Assert.Equal(21, Stock("input_device = \"No\"\ninput_device_alt1 = \"Microsoft X-Box 360 pad\"\n").Affinity(TestPads.Xbox));
        // The base entry still counts when an alternative does not match.
        Assert.Equal(50, Stock(TestPads.XboxStock).Affinity(TestPads.Xbox));
    }

    [Fact]
    public void Only_the_profile_and_alternatives_1_to_9_are_tried()
    {
        var alt = (int n) => "input_device_alt" + n + " = \"Microsoft X-Box 360 pad\"\ninput_vendor_id_alt" + n + " = \"1118\"\ninput_product_id_alt" + n + " = \"654\"\n";
        Assert.Equal(59, Stock(alt(9)).Affinity(TestPads.Xbox));
        Assert.Equal(0, Stock(alt(10)).Affinity(TestPads.Xbox));
        Assert.Equal(0, Stock(alt(12)).Affinity(TestPads.Xbox));
        Assert.Equal(51, Stock(alt(10) + alt(1)).Affinity(TestPads.Xbox));
    }

    [Theory]
    [InlineData("usb-0000:00:14.0-1/input0", 60)]
    [InlineData("usb-0000:00:14.0", 60)]
    [InlineData("bluetooth", 40)]
    [InlineData("", 40)]
    public void A_physical_location_in_the_profile_adds_10_when_the_device_has_it_and_takes_10_otherwise(string phys, int expected)
    {
        var text = TestPads.XboxStock.Split('\n')[0] + "\ninput_device = \"Microsoft X-Box 360 pad\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\ninput_phys = \"usb-0000:00:14.0\"\n";
        Assert.Equal(expected, Stock(text).Affinity(TestPads.Xbox, phys));
        // Without the key (or with an empty value) nothing changes; the default phys is empty.
        Assert.Equal(50, Stock(text.Replace("input_phys = \"usb-0000:00:14.0\"\n", string.Empty)).Affinity(TestPads.Xbox, phys));
        Assert.Equal(50, Stock(text.Replace("usb-0000:00:14.0\"\n", "\"\n")).Affinity(TestPads.Xbox, phys));
    }

    [Fact]
    public void The_physical_location_needs_a_name_or_id_match_first_and_an_alternatives_own_key()
    {
        // Ids and name both wrong: no adjustment (it would only go below 0).
        Assert.Equal(0, Stock("input_device = \"No\"\ninput_phys = \"x\"\n").Affinity(TestPads.Xbox, "x"));
        // Alt 2 has its own input_phys_alt2: 50 + 10 + 2.
        var text = "input_device = \"No\"\ninput_phys = \"zzz\"\ninput_device_alt2 = \"Microsoft X-Box 360 pad\"\ninput_vendor_id_alt2 = \"1118\"\ninput_product_id_alt2 = \"654\"\ninput_phys_alt2 = \"usb-\"\n";
        Assert.Equal(62, Stock(text).Affinity(TestPads.Xbox, "usb-0000:00:14.0-1/input0"));
        Assert.Equal(42, Stock(text).Affinity(TestPads.Xbox, "bt"));
    }

    [Fact]
    public void Values_without_quotes_and_odd_spacing_are_read_like_RetroArch_does()
    {
        var p = Stock("  input_device   =   \"Microsoft X-Box 360 pad\"  \ninput_vendor_id = 1118\ninput_product_id=\"654\"\r\n");
        Assert.Equal(50, p.Affinity(TestPads.Xbox));
    }

    [Fact]
    public void The_best_profile_is_the_highest_score_and_needs_at_least_20_and_the_first_by_name_when_equal()
    {
        var stock = new[]
        {
            new StockProfile("b.cfg", "input_device = \"Other\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\n"),
            new StockProfile("a.cfg", "input_device = \"Other\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\n"),
            new StockProfile("c.cfg", "input_device = \"Microsoft X-Box 360 pad\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\n"),
        };
        Assert.Equal("c.cfg", StockProfiles.Best(stock, TestPads.Xbox)!.File);
        Assert.Equal("a.cfg", StockProfiles.Best(stock.Take(2).OrderBy(p => p.File).ToList(), TestPads.Xbox)!.File);
        Assert.Null(StockProfiles.Best(stock, TestPads.F310));
    }

    [Fact]
    public void The_friendly_name_is_the_profiles_else_the_kernels_tidied_and_never_the_ids()
    {
        var stock = new[] { Stock(TestPads.XboxStock) };
        Assert.Equal("Xbox 360 Controller", StockProfiles.Friendly(stock, TestPads.Xbox));
        Assert.Equal("Some Odd Pad", StockProfiles.Friendly(stock, new ControllerKey("1234", "5678", "  Some   Odd  Pad ")));
        Assert.DoesNotContain("1234", StockProfiles.Friendly(stock, new ControllerKey("1234", "5678", "Some Odd Pad")));
        // A profile name that is not safe is not used.
        var bad = new[] { Stock("input_device = \"Microsoft X-Box 360 pad\"\ninput_device_display_name = \"Bad\\\\Name\"\n") };
        Assert.Equal("Microsoft X-Box 360 pad", StockProfiles.Friendly(bad, TestPads.Xbox));
    }

    [Fact]
    public void The_stock_profiles_are_listed_from_the_flatpaks_deploy_folder_under_the_apps_folder()
    {
        Assert.Equal(
            Path.Combine(Apps.AppsDir, "flatpak", "app", "org.libretro.RetroArch", "current", "active", "files", "share", "libretro", "autoconfig", "udev"),
            Apps.StockAutoconfigDir);
        Assert.StartsWith("/var/lib/couchbox/apps/flatpak/app/org.libretro.RetroArch/current/active/files/share/libretro/autoconfig/udev", new AppsPaths().StockAutoconfigDir);
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        TestPads.WriteStock(Apps, ("sub/Nested.cfg", "input_device = \"Nested\"\n"));
        var list = StockProfiles.Load(Apps.StockAutoconfigDir);
        Assert.Equal(5, list.Count);
        Assert.Contains(list, p => p.File == "sub/Nested.cfg");
        Assert.Empty(StockProfiles.Load(Path.Combine(Tmp.FullName, "nothing")));
    }

    // ---- the generated profile ----

    private static ControllerMap Map(SystemPad pad, params (string Button, string Place)[] sets)
    {
        var map = new ControllerMap(pad);
        foreach (var (button, place) in sets)
        {
            map.Set(button, place);
        }

        return map;
    }

    [Fact]
    public void An_Xbox_360_pad_with_the_SNES_A_and_B_swapped_gets_this_exact_profile()
    {
        var text = ControllerAutoconfig.Profile(Stock(TestPads.XboxStock), TestPads.Xbox, "Xbox 360 Controller", ControllerPads.Snes, Map(ControllerPads.Snes, ("a", "bottom")));
        Assert.Equal(
            "# Couchbox SNES map\n"
            + "input_driver = \"udev\"\n"
            + "input_device = \"Microsoft X-Box 360 pad\"\n"
            + "input_vendor_id = \"1118\"\n"
            + "input_product_id = \"654\"\n"
            + "input_device_display_name = \"Xbox 360 Controller (Couchbox SNES map)\"\n"
            + "input_b_btn = \"1\"\n"
            + "input_y_btn = \"2\"\n"
            + "input_select_btn = \"6\"\n"
            + "input_start_btn = \"7\"\n"
            + "input_up_btn = \"h0up\"\n"
            + "input_down_btn = \"h0down\"\n"
            + "input_left_btn = \"h0left\"\n"
            + "input_right_btn = \"h0right\"\n"
            + "input_a_btn = \"0\"\n"
            + "input_x_btn = \"3\"\n"
            + "input_l_btn = \"4\"\n"
            + "input_r_btn = \"5\"\n"
            + "input_l2_axis = \"+2\"\n"
            + "input_r2_axis = \"+5\"\n"
            + "input_l3_btn = \"9\"\n"
            + "input_r3_btn = \"10\"\n"
            + "input_l_x_plus_axis = \"+0\"\n"
            + "input_l_x_minus_axis = \"-0\"\n"
            + "input_menu_toggle_btn = \"8\"\n",
            text);
    }

    [Fact]
    public void The_generated_profile_has_no_alternatives_no_labels_and_keeps_every_other_key()
    {
        var text = ControllerAutoconfig.Profile(Stock(TestPads.XboxStock), TestPads.Xbox, "Xbox 360 Controller", ControllerPads.Snes, Map(ControllerPads.Snes, ("a", "bottom")));
        Assert.DoesNotContain("_alt", text);
        Assert.DoesNotContain("_label", text);
        Assert.Contains("input_menu_toggle_btn = \"8\"\n", text);
        Assert.Contains("input_l_x_plus_axis = \"+0\"\n", text);
        Assert.Single(text.Split('\n'), l => l.StartsWith("input_device = ", StringComparison.Ordinal));
        Assert.Single(text.Split('\n'), l => l.StartsWith("input_driver = ", StringComparison.Ordinal));
        // The ids are decimal.
        var f = ControllerAutoconfig.Profile(Stock(TestPads.F310Stock), TestPads.F310, "Logitech F310", ControllerPads.Nes, null);
        Assert.Contains("input_vendor_id = \"1133\"\ninput_product_id = \"49693\"\n", f);
    }

    [Fact]
    public void A_trigger_axis_moves_with_its_place_and_the_place_it_left_is_empty()
    {
        // SNES L now reads the left trigger (an axis on this pad); the left bumper is free.
        var text = ControllerAutoconfig.Profile(Stock(TestPads.XboxStock), TestPads.Xbox, "X", ControllerPads.Snes, Map(ControllerPads.Snes, ("l", "lt")));
        Assert.Contains("input_l_axis = \"+2\"\n", text);
        Assert.DoesNotContain("input_l_btn", text);
        // The trigger's own RetroPad id (L2) is not a target any more: nothing, so one press does one thing.
        Assert.DoesNotContain("input_l2_", text);
        Assert.Contains("input_r2_axis = \"+5\"\n", text);
        Assert.Contains("input_r_btn = \"5\"\n", text);
    }

    [Fact]
    public void A_button_moved_to_a_free_place_displaces_that_places_own_binding_and_the_old_place_is_free()
    {
        // NES A on the left button: RetroPad A takes the left button's set (button 2), RetroPad Y (the left place's id) gets nothing.
        var text = ControllerAutoconfig.Profile(Stock(TestPads.XboxStock), TestPads.Xbox, "X", ControllerPads.Nes, Map(ControllerPads.Nes, ("a", "left")));
        Assert.Contains("input_a_btn = \"2\"\n", text);
        Assert.DoesNotContain("input_y_btn", text);
        // B, Select, Start stay.
        Assert.Contains("input_b_btn = \"0\"\n", text);
        Assert.Contains("input_select_btn = \"6\"\n", text);
        Assert.Contains("input_start_btn = \"7\"\n", text);
        // The d-pad, shoulders and sticks are as in the stock file.
        Assert.Contains("input_up_btn = \"h0up\"\n", text);
        Assert.Contains("input_x_btn = \"3\"\n", text);
        Assert.Contains("input_l_btn = \"4\"\n", text);
        Assert.Contains("input_l3_btn = \"9\"\n", text);
    }

    [Fact]
    public void No_RetroPad_id_ends_up_with_two_places_and_no_place_feeds_two_ids()
    {
        // Walk many maps: each stock button value (0..10 or the axes) appears at most once among the bindings.
        var stock = Stock(TestPads.XboxStock);
        string[] places = ["bottom", "right", "left", "top", "lb", "rb", "lt", "rt", "back", "start", "l3", "r3"];
        foreach (var pad in ControllerPads.All)
        {
            foreach (var button in pad.Buttons)
            {
                foreach (var place in places)
                {
                    var text = ControllerAutoconfig.Profile(stock, TestPads.Xbox, "X", pad, Map(pad, (button.Id, place)));
                    var values = text.Split('\n')
                        .Where(l => ControllerPads.RetroNames.Any(n => l.StartsWith("input_" + n + "_btn = ", StringComparison.Ordinal) || l.StartsWith("input_" + n + "_axis = ", StringComparison.Ordinal)))
                        .Where(l => !l.Contains("h0"))
                        .Select(l => l[(l.IndexOf('"') + 1)..])
                        .ToList();
                    Assert.Equal(values.Count, values.Distinct().Count());
                }
            }
        }
    }

    [Fact]
    public void The_standard_layout_profile_is_the_stock_bindings_unchanged_with_the_standard_name()
    {
        var text = ControllerAutoconfig.Profile(Stock(TestPads.XboxStock), TestPads.Xbox, "Xbox 360 Controller", ControllerPads.Nes, null);
        Assert.Contains("input_device_display_name = \"Xbox 360 Controller (Couchbox NES standard)\"\n", text);
        Assert.Contains("input_b_btn = \"0\"\ninput_y_btn = \"2\"\n", text);
        Assert.Contains("input_a_btn = \"1\"\n", text);
        Assert.Contains("input_l2_axis = \"+2\"\n", text);
    }

    [Fact]
    public void A_stock_profile_with_quotes_or_odd_values_cannot_inject_lines()
    {
        var hostile = "input_device = \"Microsoft X-Box 360 pad\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\n"
            + "input_b_btn = \"0\" \"\ninput_menu_toggle_btn = \"8\\\"\ninput_evil = \"a\\\\b\"\ninput_ok = \"fine\"\n";
        var text = ControllerAutoconfig.Profile(Stock(hostile), TestPads.Xbox, "Bad\"Name\\x", ControllerPads.Nes, null);
        Assert.Contains("input_ok = \"fine\"\n", text);
        Assert.DoesNotContain("input_evil", text);
        Assert.Contains("input_device_display_name = \"BadNamex (Couchbox NES standard)\"\n", text);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.True(line.StartsWith('#') || System.Text.RegularExpressions.Regex.IsMatch(line, "^[A-Za-z0-9_]+ = \"[^\"\\\\]*\"$"), line);
        }
    }

    // ---- the per-system folder ----

    [Fact]
    public void A_system_with_a_mapped_controller_gets_its_own_folder_of_symlinks_and_copies_minus_the_matching_lines_plus_generated_files()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5), TestPads.F310Block(6));
        var store = SaveMap(TestPads.Xbox, "snes", ("a", "bottom"));
        var dir = ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store);
        Assert.Equal(Path.Combine(Games.RunDir, "autoconfig", "snes"), dir);
        var files = Directory.GetFileSystemEntries(Udev("snes")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        // Every stock file stays; the Xbox's and the F310's (it gets its own standard profile below) are copies without the matching input_device line.
        Assert.Equal(["Generic Xbox.cfg", "Logitech Gamepad F310.cfg", "Microsoft X-Box 360 pad.cfg", "Unrelated.cfg", "couchbox-1.cfg", "couchbox-2.cfg"], files);
        var link = new FileInfo(Path.Combine(Udev("snes"), "Unrelated.cfg"));
        Assert.Equal("/app/share/libretro/autoconfig/udev/Unrelated.cfg", link.LinkTarget);
        Assert.Equal("/app/share/libretro/autoconfig/udev/Generic Xbox.cfg", new FileInfo(Path.Combine(Udev("snes"), "Generic Xbox.cfg")).LinkTarget);
        Assert.Null(new FileInfo(Path.Combine(Udev("snes"), "Microsoft X-Box 360 pad.cfg")).LinkTarget);
        Assert.Equal(TestPads.XboxStock.Replace("input_device = \"Microsoft X-Box 360 pad\"\n", string.Empty), File.ReadAllText(Path.Combine(Udev("snes"), "Microsoft X-Box 360 pad.cfg")));
        Assert.Contains("input_device_display_name = \"Xbox 360 Controller (Couchbox SNES map)\"", File.ReadAllText(Path.Combine(Udev("snes"), "couchbox-1.cfg")));
        Assert.Contains("input_b_btn = \"1\"", File.ReadAllText(Path.Combine(Udev("snes"), "couchbox-1.cfg")));
        Assert.Contains("(Couchbox SNES standard)", File.ReadAllText(Path.Combine(Udev("snes"), "couchbox-2.cfg")));
    }

    [Fact]
    public void Only_the_stock_file_that_fits_the_mapped_controller_is_a_copy_when_nothing_else_is_connected()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "nes", ("a", "bottom"));
        ControllerAutoconfig.Prepare(Games, Apps, Game("nes", "fceumm_libretro.so"), store);
        var files = Directory.GetFileSystemEntries(Udev("nes")).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal(["Generic Xbox.cfg", "Logitech Gamepad F310.cfg", "Microsoft X-Box 360 pad.cfg", "Unrelated.cfg", "couchbox-1.cfg"], files);
        Assert.All(files.Where(f => !f!.StartsWith("couchbox", StringComparison.Ordinal) && f != "Microsoft X-Box 360 pad.cfg"), f => Assert.Equal("/app/share/libretro/autoconfig/udev/" + f, new FileInfo(Path.Combine(Udev("nes"), f!)).LinkTarget));
        Assert.Null(new FileInfo(Path.Combine(Udev("nes"), "Microsoft X-Box 360 pad.cfg")).LinkTarget);
    }

    [Fact]
    public void A_mapped_controller_that_is_not_connected_still_gets_its_profile()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect();
        var store = SaveMap(TestPads.Xbox, "nes", ("a", "bottom"));
        ControllerAutoconfig.Prepare(Games, Apps, Game("nes", "fceumm_libretro.so"), store);
        Assert.True(File.Exists(Path.Combine(Udev("nes"), "couchbox-1.cfg")));
        Assert.DoesNotContain("input_device = ", File.ReadAllText(Path.Combine(Udev("nes"), "Microsoft X-Box 360 pad.cfg")));
    }

    [Fact]
    public void Without_a_map_for_the_system_nothing_is_written_and_stock_is_used()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "snes", ("a", "bottom"));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("nes", "fceumm_libretro.so"), store));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("genesis", "x_libretro.so"), store));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, null, store));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), null));
    }

    [Fact]
    public void An_unreadable_stock_folder_or_a_controller_without_a_stock_profile_means_stock()
    {
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "snes", ("a", "bottom"));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store));
        TestPads.WriteStock(Apps, ("Unrelated.cfg", TestPads.UnrelatedStock));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));
    }

    [Fact]
    public void An_earlier_games_folder_never_stays()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "snes", ("a", "bottom"));
        Assert.NotNull(ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store));
        Assert.True(Directory.Exists(Udev("snes")));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("nes", "fceumm_libretro.so"), store));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));
    }

    [Fact]
    public void An_IO_problem_means_stock_and_no_half_written_folder()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "snes", ("a", "bottom"));
        // The run folder's autoconfig name is a file: the folder can't be made.
        Directory.CreateDirectory(Games.RunDir);
        File.WriteAllText(Path.Combine(Games.RunDir, "autoconfig"), "in the way");
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store));
    }

    /// <summary>What RetroArch would read from the folder: a real file as it is, a link as the stock file it points to.</summary>
    private List<StockProfile> FolderProfiles(string system) =>
        Directory.GetFiles(Udev(system), "*.cfg", SearchOption.AllDirectories)
            .Select(f =>
            {
                var relative = Path.GetRelativePath(Udev(system), f).Replace(Path.DirectorySeparatorChar, '/');
                var text = new FileInfo(f).LinkTarget is { } target ? File.ReadAllText(Path.Combine(Apps.StockAutoconfigDir, Path.GetRelativePath("/app/share/libretro/autoconfig/udev", target))) : File.ReadAllText(f);
                return new StockProfile(relative, text);
            })
            .ToList();

    private const string MultiStock =
        "input_driver = \"udev\"\ninput_device = \"Model A Pad\"\ninput_vendor_id = \"4660\"\ninput_product_id = \"1\"\ninput_phys = \"usb-0000:00:14.0\"\ninput_b_btn = \"0\"\ninput_b_btn_label = \"Cross\"\n"
        + "input_device_alt1 = \"Microsoft X-Box 360 pad\"\ninput_vendor_id_alt1 = \"1118\"\ninput_product_id_alt1 = \"654\"\ninput_phys_alt1 = \"usb-0000:00:14.0\"\ninput_b_btn_alt1 = \"1\"\n"
        + "input_device_alt2 = \"Model C Pad\"\ninput_vendor_id_alt2 = \"4660\"\ninput_product_id_alt2 = \"3\"\ninput_b_btn_alt2 = \"2\"\n";

    private static readonly ControllerKey ModelA = new("1234", "0001", "Model A Pad");
    private static readonly ControllerKey ModelC = new("1234", "0003", "Model C Pad");

    [Fact]
    public void No_stock_entry_can_tie_or_beat_the_generated_profile_of_a_controller_with_one()
    {
        TestPads.WriteStock(Apps, [.. TestPads.StandardStock, ("Multi/Multi.cfg", MultiStock)]);
        // The Xbox, an Xbox-by-ids lookalike with another name, the F310 and Model A (all connected; the Xbox is mapped).
        var lookalike = new ControllerKey("045e", "028e", "Some Other Xbox Name");
        Connect(TestPads.XboxBlock(5), TestPads.Block("Some Other Xbox Name", "045e", "028e", "event7 js1", "7cdb000000000000 0 0 0 0"), TestPads.F310Block(6),
            TestPads.Block("Model A Pad", "1234", "0001", "event8 js2", "7cdb000000000000 0 0 0 0"));
        var store = SaveMap(TestPads.Xbox, "snes", ("a", "bottom"));
        ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store);
        var profiles = FolderProfiles("snes");
        const string phys = "usb-0000:00:14.0-1/input0";
        foreach (var key in new[] { TestPads.Xbox, lookalike, TestPads.F310, ModelA })
        {
            var scores = profiles.Select(p => (p.File, Score: p.Affinity(key, phys))).OrderByDescending(p => p.Score).ToList();
            Assert.True(scores[0].File.StartsWith("couchbox-", StringComparison.Ordinal) && scores[0].Score == 50, key.Name + ": " + string.Join(",", scores));
            Assert.True(scores[1].Score < 50, key.Name + ": " + string.Join(",", scores));
        }

        // The lookalike keeps the standard layout instead of getting the Xbox's map by its ids.
        var own = profiles.First(p => p.File.StartsWith("couchbox-", StringComparison.Ordinal) && p.Affinity(lookalike, phys) == 50);
        Assert.Contains("input_b_btn = \"0\"", File.ReadAllText(Path.Combine(Udev("snes"), own.File)));
        // The lookalike only shares the ids: it still matches the Xbox file (30 + its alt1's number) as in stock.
        Assert.Equal(31, profiles.First(p => p.File == "Microsoft X-Box 360 pad.cfg").Affinity(lookalike, phys));
        Assert.Equal(31, new StockProfile("x", TestPads.XboxStock).Affinity(lookalike, phys));
    }

    [Fact]
    public void A_multi_model_file_loses_only_the_line_of_the_mapped_model_and_keeps_serving_the_others()
    {
        TestPads.WriteStock(Apps, [.. TestPads.StandardStock, ("Multi/Multi.cfg", MultiStock)]);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "snes", ("a", "bottom"));
        ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store);
        var path = Path.Combine(Udev("snes"), "Multi", "Multi.cfg");
        Assert.Null(new FileInfo(path).LinkTarget);
        var copy = File.ReadAllText(path);
        Assert.Equal(MultiStock.Replace("input_device_alt1 = \"Microsoft X-Box 360 pad\"\n", string.Empty), copy);
        // Exactly one line differs from stock, and it is that one.
        var removed = MultiStock.Split('\n').Except(copy.Split('\n')).ToList();
        Assert.Equal(["input_device_alt1 = \"Microsoft X-Box 360 pad\""], removed);
        Assert.Equal(MultiStock.Split('\n').Length - 1, copy.Split('\n').Length);

        // Model C is not connected at launch: plugged in mid-game it scores its stock score on the file, and matches alt2 as before.
        var stock = new StockProfile("Multi.cfg", MultiStock);
        var rewritten = new StockProfile("Multi.cfg", copy);
        Assert.Equal(52, stock.Affinity(ModelC));
        Assert.Equal(52, rewritten.Affinity(ModelC, "usb-0000:00:14.0-5/input0"));
        Assert.Equal(StockProfiles.Best([stock], ModelC)!.File, StockProfiles.Best([rewritten], ModelC)!.File);
        // Model A (main) is untouched too. The Xbox on this file: 61 in stock (phys), at most 41 now; its own profile has 50.
        Assert.Equal(60, stock.Affinity(ModelA, "usb-0000:00:14.0-5/input0"));
        Assert.Equal(61, stock.Affinity(TestPads.Xbox, "usb-0000:00:14.0-1/input0"));
        Assert.Equal(41, rewritten.Affinity(TestPads.Xbox, "usb-0000:00:14.0-1/input0"));
        // The generated profiles never carry the stock input_phys (it would make them score above or below 50 by location).
        Assert.DoesNotContain("input_phys", FolderProfiles("snes").Where(p => p.File.StartsWith("couchbox-", StringComparison.Ordinal)).SelectMany(p => p.Values.Keys).Distinct().Aggregate(string.Empty, (a, k) => a + k + "\n"));
    }

    [Fact]
    public void The_first_legacy_map_is_given_to_the_pad_on_the_lowest_event_when_a_game_starts()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Directory.CreateDirectory(Games.ConfigDir);
        File.WriteAllText(Games.ControllerMapFile, "{\"maps\":{\"snes\":{\"a\":\"bottom\",\"b\":\"right\"}}}");
        Connect(TestPads.F310Block(9), TestPads.XboxBlock(4));
        var store = new ControllerMapStore(Games);
        var dir = ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store);
        Assert.NotNull(dir);
        Assert.False(store.LegacyPending);
        Assert.Equal("bottom", store.Get(TestPads.Xbox, "snes")!.PositionOf("a"));
        Assert.True(store.Get(TestPads.F310, "snes")!.IsDefault);
        Assert.Contains("input_b_btn = \"1\"", File.ReadAllText(Path.Combine(Udev("snes"), "couchbox-1.cfg")));
    }

    [Fact]
    public void Legacy_maps_stay_put_and_are_not_applied_when_no_controller_is_connected_at_game_start()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Directory.CreateDirectory(Games.ConfigDir);
        var legacy = "{\"maps\":{\"snes\":{\"a\":\"bottom\",\"b\":\"right\"}}}";
        File.WriteAllText(Games.ControllerMapFile, legacy);
        var store = new ControllerMapStore(Games);
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store));
        Assert.Equal(legacy, File.ReadAllText(Games.ControllerMapFile));
    }

    // ---- the settings file ----

    [Fact]
    public void The_config_points_RetroArch_at_the_game_folder_when_one_was_written_else_the_stock_one()
    {
        Assert.Contains("joypad_autoconfig_dir = \"/app/share/libretro/autoconfig\"\n", RetroArchConfig.Build(Apps, null, Games));
        var dir = Path.Combine(Games.RunDir, "autoconfig", "snes");
        Assert.Contains("joypad_autoconfig_dir = \"" + dir + "\"\n", RetroArchConfig.Build(Apps, null, Games, dir));

        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "snes", ("a", "bottom"));
        RetroArchConfig.Write(Games, Apps, null, Game("snes", "snes9x_libretro.so"), store);
        Assert.Contains("joypad_autoconfig_dir = \"" + dir + "\"\n", File.ReadAllText(Games.ConfigFile));
        RetroArchConfig.Write(Games, Apps, null, Game("nes", "fceumm_libretro.so"), store);
        Assert.Contains("joypad_autoconfig_dir = \"/app/share/libretro/autoconfig\"\n", File.ReadAllText(Games.ConfigFile));
        RetroArchConfig.Write(Games, Apps);
        Assert.Contains("joypad_autoconfig_dir = \"/app/share/libretro/autoconfig\"\n", File.ReadAllText(Games.ConfigFile));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));
    }

    [Fact]
    public void The_core_remap_mechanism_is_off_and_an_old_remaps_folder_is_removed()
    {
        var cfg = RetroArchConfig.Build(Apps, null, Games);
        Assert.Contains("auto_remaps_enable = \"false\"\n", cfg);
        Assert.DoesNotContain("auto_remaps_enable = \"true\"", cfg);
        Assert.DoesNotContain("remap_save_on_exit", cfg);
        Assert.DoesNotContain("input_remap_sort_by_controller_enable", cfg);
        Assert.DoesNotContain("input_remapping_directory", cfg);

        var stale = Path.Combine(Games.RunDir, "remaps", "Snes9x", "Snes9x.rmp");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        File.WriteAllText(stale, "old");
        RetroArchConfig.Write(Games, Apps, null, Game("snes", "snes9x_libretro.so"), new ControllerMapStore(Games));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "remaps")));
        Assert.True(File.Exists(Games.ConfigFile));
    }

    [Fact]
    public void The_autoconfig_notification_is_on_only_in_diagnostic_mode()
    {
        Assert.Contains("notification_show_autoconfig = \"false\"\n", RetroArchConfig.Build(Apps, null, Games));
        Assert.Contains("notification_show_autoconfig = \"false\"\n", RetroArchConfig.Build(Apps, null, Games, null, verbose: false));
        var verbose = RetroArchConfig.Build(Apps, null, Games, null, verbose: true);
        Assert.Contains("notification_show_autoconfig = \"true\"\n", verbose);
        Assert.Contains("notification_show_screenshot = \"false\"\n", verbose);
        Assert.Contains("notification_show_save_state = \"false\"\n", verbose);
    }

    [Fact]
    public void Everything_else_in_the_config_is_as_before()
    {
        var cfg = RetroArchConfig.Build(Apps, null, Games);
        Assert.Contains("video_vsync = \"false\"\n", cfg);
        Assert.Contains("audio_latency = \"96\"\n", cfg);
        Assert.Contains("video_driver = \"gl\"\n", cfg);
        Assert.Contains("input_player1_a = \"enter\"\n", cfg);
        foreach (var line in new[] { "input_menu_toggle_gamepad_combo = \"0\"", "input_menu_toggle = \"nul\"", "input_enable_hotkey = \"f15\"", "config_save_on_exit = \"false\"", "input_enable_hotkey_btn = \"nul\"" })
        {
            Assert.Contains(line + "\n", cfg);
        }
    }

    [Fact]
    public async Task A_game_start_writes_the_folder_and_the_config_and_a_diagnostic_start_logs_autoconfig()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        Connect(TestPads.XboxBlock(5));
        var store = SaveMap(TestPads.Xbox, "nes", ("a", "bottom"));
        var diagnostics = false;
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true, engines: EngineKit.RetroArch(Apps, store), diagnosticsOn: () => diagnostics);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(Rom));
        Assert.True(File.Exists(Path.Combine(Udev("nes"), "couchbox-1.cfg")));
        Assert.Contains("joypad_autoconfig_dir = \"" + Path.Combine(Games.RunDir, "autoconfig", "nes") + "\"\n", File.ReadAllText(Games.ConfigFile));
        Assert.Contains("notification_show_autoconfig = \"false\"\n", File.ReadAllText(Games.ConfigFile));
        Assert.DoesNotContain("--verbose", Runner.Started.Last().Args);
        player.Dispose();

        diagnostics = true;
        var again = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true, engines: EngineKit.RetroArch(Apps, store), diagnosticsOn: () => diagnostics);
        Assert.Equal(LaunchOutcome.Started, await again.LaunchAsync(Rom));
        Assert.Contains("notification_show_autoconfig = \"true\"\n", File.ReadAllText(Games.ConfigFile));
        Assert.Contains("--verbose", Runner.Started.Last().Args);
        again.Dispose();
        Assert.Equal("[Autoconf] Xbox 360 Controller configured in port 1", GameLog.Keep("[Autoconf] Xbox 360 Controller configured in port 1"));
    }
}
