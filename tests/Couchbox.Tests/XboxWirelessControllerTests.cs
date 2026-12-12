using System.Diagnostics;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.36: the Microsoft "Xbox Wireless Controller" 045e:0b4f (Bluetooth LE, hid-generic, no "standard" mapping in Chromium).</summary>
public class XboxWirelessControllerJsTests
{
    private static string Js() => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/js/input.js"));

    [Fact]
    public void The_poll_loop_and_padIds_read_the_translated_view()
    {
        var js = Js();
        Assert.Contains("const pad = window.couchboxInput.standardView(raw) || raw;", js);
        Assert.Contains("pad.mapping === \"standard\" || this.standardView(pad)", js);
        Assert.Contains("ids.push(pad.id || \"\")", js);
        Assert.Contains("\"045e:0b4f\"", js);
    }

    [Fact]
    public void Standard_view_and_padIds_under_node()
    {
        var script = """
            const fs = require('fs');
            const window = { };
            const navigator = { pads: [], getGamepads() { return this.pads; } };
            new Function('window', 'document', 'navigator', fs.readFileSync(process.argv[2], 'utf8'))(window, {}, navigator);
            const c = window.couchboxInput;
            const eq = (a, b, m) => { if (a !== b) { console.log('FAIL ' + m + ': ' + a + ' != ' + b); process.exit(1); } };
            const ID = 'Xbox Wireless Controller (Vendor: 045e Product: 0b4f)';
            const raw = (over = {}) => {
              const buttons = Array.from({ length: 15 }, () => ({ pressed: false, value: 0 }));
              const axes = [0, 0, 0, 0, -1, -1, 0, 0];
              const pad = { id: ID, index: 2, connected: true, mapping: '', buttons, axes };
              for (const [k, v] of Object.entries(over)) {
                if (k[0] === 'b') { buttons[+k.slice(1)] = { pressed: true, value: 1 }; }
                else if (k[0] === 'a') { axes[+k.slice(1)] = v; }
                else { pad[k] = v; }
              }
              return pad;
            };
            const only = (v, i) => v.buttons.map((b, n) => (b.pressed ? n : -1)).filter((n) => n >= 0).join(',') === String(i);
            // Rest: nothing pressed.
            let v = c.standardView(raw());
            eq(v.mapping, 'standard', 'mapping'); eq(v.id, ID, 'id'); eq(v.index, 2, 'index');
            eq(v.buttons.length, 17, '17 buttons'); eq(v.axes.length, 4, '4 axes');
            eq(v.buttons.filter((b) => b.pressed).length, 0, 'rest');
            // Every raw button -> its standard index (raw 2, 5, 8, 9 never fire and map to nothing).
            const table = { 0: 0, 1: 1, 3: 2, 4: 3, 6: 4, 7: 5, 10: 8, 11: 9, 13: 10, 14: 11, 12: 16 };
            for (const [rawIndex, std] of Object.entries(table)) {
              v = c.standardView(raw({ ['b' + rawIndex]: 1 }));
              eq(only(v, std), true, 'raw b' + rawIndex + ' -> ' + std);
              eq(v.buttons[std].value, 1, 'value ' + std);
            }
            for (const dead of [2, 5, 8, 9]) { eq(c.standardView(raw({ ['b' + dead]: 1 })).buttons.filter((b) => b.pressed).length, 0, 'dead b' + dead); }
            // Triggers: LT = axis 5 -> 6, RT = axis 4 -> 7. Rest -1, half 0, full +1.
            for (const [axis, std] of [[5, 6], [4, 7]]) {
              v = c.standardView(raw({ ['a' + axis]: -1 })); eq(v.buttons[std].pressed, false, 'trigger rest'); eq(v.buttons[std].value, 0, 'trigger rest value');
              v = c.standardView(raw({ ['a' + axis]: 0 })); eq(v.buttons[std].pressed, false, 'trigger half is not above 0'); eq(v.buttons[std].value, 0.5, 'half value');
              v = c.standardView(raw({ ['a' + axis]: 0.2 })); eq(v.buttons[std].pressed, true, 'trigger pressed'); eq(Math.abs(v.buttons[std].value - 0.6) < 1e-9, true, 'value 0.6');
              v = c.standardView(raw({ ['a' + axis]: 1 })); eq(only(v, std), true, 'trigger full'); eq(v.buttons[std].value, 1, 'full value');
              v = c.standardView(raw({ ['a' + axis]: 1.5 })); eq(v.buttons[std].value, 1, 'clamped high');
              v = c.standardView(raw({ ['a' + axis]: -1.5 })); eq(v.buttons[std].value, 0, 'clamped low');
            }
            // D-pad: axis 7 up -1 / down +1, axis 6 left -1 / right +1; rest and below the threshold do nothing.
            for (const [axis, val, std] of [[7, -1, 12], [7, 1, 13], [6, -1, 14], [6, 1, 15], [7, -0.5, 12], [6, 0.5, 15]]) {
              eq(only(c.standardView(raw({ ['a' + axis]: val })), std), true, 'dpad a' + axis + '=' + val);
            }
            for (const [axis, val] of [[7, 0], [6, 0], [7, -0.4], [7, 0.49], [6, -0.49]]) {
              eq(c.standardView(raw({ ['a' + axis]: val })).buttons.filter((b) => b.pressed).length, 0, 'dpad rest a' + axis + '=' + val);
            }
            // Sticks are already in standard order; the triggers' axes are not copied into them.
            v = c.standardView(raw({ a0: -0.7, a1: 0.9, a2: 0.3, a3: -0.2 }));
            eq(v.axes.join(','), '-0.7,0.9,0.3,-0.2', 'axes');
            // Short or odd raw data never throws.
            v = c.standardView({ id: ID, index: 0, connected: true, mapping: '', buttons: [], axes: [] });
            eq(v.buttons.filter((b) => b.pressed).length, 0, 'empty'); eq(v.axes.join(','), '0,0,0,0', 'empty axes');
            // Not translated: already standard, another pad, no id, nothing.
            eq(c.standardView(raw({ mapping: 'standard' })), null, 'already standard');
            eq(c.standardView(raw({ id: 'Microsoft X-Box 360 pad (Vendor: 045e Product: 028e)' })), null, 'other pad');
            eq(c.standardView(raw({ id: 'Xbox Wireless Controller (Vendor: 045e Product: 0b20)' })), null, 'other product');
            eq(c.standardView(raw({ id: '' })), null, 'no id');
            eq(c.standardView(null), null, 'null');
            // Id forms: Chromium (any case, STANDARD word irrelevant) and Firefox.
            eq(c.padKey('Xbox Wireless Controller (Vendor: 045E Product: 0B4F)'), '045e:0b4f', 'upper case');
            eq(c.padKey('045e-0b4f-Xbox Wireless Controller'), '045e:0b4f', 'firefox');
            eq(c.padKey('nothing'), null, 'no key');
            eq(c.standardView(raw({ id: '045e-0b4f-Xbox Wireless Controller' })).mapping, 'standard', 'firefox id translated');
            // padIds: the translated pad counts as standard with its own id; real standard pads still do; unknown raw pads and disconnected pads do not.
            const std = { id: 'Microsoft X-Box 360 pad (STANDARD GAMEPAD Vendor: 045e Product: 028e)', index: 0, connected: true, mapping: 'standard', buttons: [], axes: [] };
            const unknown = { id: 'Odd Pad (Vendor: 1234 Product: 5678)', index: 1, connected: true, mapping: '', buttons: [], axes: [] };
            const gone = raw({ connected: false });
            const already = raw({ id: 'Xbox Wireless Controller (STANDARD GAMEPAD Vendor: 045e Product: 0b4f)', mapping: 'standard' });
            navigator.pads = [std, unknown, raw(), gone, null, already];
            eq(c.padIds().join('|'), std.id + '|' + ID + '|' + already.id, 'padIds');
            navigator.pads = [unknown];
            eq(c.padIds().length, 0, 'unknown only');
            console.log('OK');
            """;
        var dir = Path.Combine(Path.GetTempPath(), "cbx-xbox-js-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "check.js");
            File.WriteAllText(file, script);
            var jsPath = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/js/input.js");
            var info = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            info.ArgumentList.Add(file);
            info.ArgumentList.Add(jsPath);
            Process? p;
            try
            {
                p = Process.Start(info);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                return; // no node here: the text checks still run
            }

            var output = p!.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0 && output.Trim() == "OK", output);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

/// <summary>The server side with the standard numbers the page now sends for 045e:0b4f, and the built-in RetroArch profile.</summary>
public class XboxWirelessControllerTests : PlayerTestBase
{
    public static readonly ControllerKey Mini = new("045e", "0b4f", "Xbox Wireless Controller");
    public const string MiniPadId = "Xbox Wireless Controller (Vendor: 045e Product: 0b4f)";
    public const string MiniStandardPadId = "Xbox Wireless Controller (STANDARD GAMEPAD Vendor: 045e Product: 0b4f)";

    private static string Name(string name, string vendor, string product, string extra = "") =>
        "input_driver = \"udev\"\ninput_device = \"Xbox Wireless Controller\"\ninput_device_display_name = \"" + name + "\"\ninput_vendor_id = \"" + vendor + "\"\ninput_product_id = \"" + product + "\"\n"
        + "input_b_btn = \"0\"\ninput_a_btn = \"1\"\ninput_y_btn = \"2\"\ninput_x_btn = \"3\"\ninput_l_btn = \"4\"\ninput_r_btn = \"5\"\ninput_select_btn = \"6\"\ninput_start_btn = \"7\"\n" + extra;

    // The three stock RetroArch files that name "Xbox Wireless Controller" with other ids (b0 a1 y2 x3 l4 r5 select6 start7).
    private static readonly (string File, string Text)[] XboxStock =
    [
        ("Microsoft_X-Box_One_BT.cfg", Name("Xbox One Wireless Controller (Bluetooth)", "1118", "765")),
        ("Microsoft_X-Box_One_S_pad_v2.cfg", Name("Xbox One S Controller (Bluetooth)", "1118", "736")),
        ("Xbox_Wireless_Controller.cfg", Name("Xbox Wireless Controller", "1118", "2834")),
    ];

    private static (string, string)[] WithStock() => [.. TestPads.StandardStock, .. XboxStock];

    private static string MiniBlock(int ev = 7) =>
        TestPads.Block("Xbox Wireless Controller", "045e", "0b4f", $"event{ev} js0", "7cdb000000000000 0 0 0 0", bus: 5);

    private static StockProfile[] StockList() => [.. XboxStock.Select(f => new StockProfile(f.File, f.Text)), new StockProfile("Microsoft X-Box 360 pad.cfg", TestPads.XboxStock)];

    private static GameEntry Game(string system, string core) => new("T", system, system, core, "/x/t.rom");

    private void Connect(params string[] blocks) => File.WriteAllText(Games.ProcInputDevices, TestPads.Proc(blocks));

    private string Dir(string system) => Path.Combine(Games.RunDir, "autoconfig", system, "udev");

    private static List<string> Files(string dir) => Directory.GetFileSystemEntries(dir).Select(f => Path.GetFileName(f)!).OrderBy(n => n, StringComparer.Ordinal).ToList();

    private const string BuiltInFile = "Couchbox Xbox Wireless Controller 045e-0b4f.cfg";

    // ---- the built-in profile and Best() ----

    [Fact]
    public void The_built_in_profile_has_the_ids_and_the_button_numbers_of_the_pad()
    {
        var p = Assert.Single(StockProfiles.BuiltIn);
        Assert.True(p.BuiltIn);
        var v = p.Values;
        Assert.Equal("udev", v["input_driver"]);
        Assert.Equal("Xbox Wireless Controller", v["input_device"]);
        Assert.Equal("Xbox Wireless Controller", v["input_device_display_name"]);
        Assert.Equal(0x045e, int.Parse(v["input_vendor_id"]));
        Assert.Equal(0x0b4f, int.Parse(v["input_product_id"]));
        foreach (var (k, want) in new Dictionary<string, string>
        {
            ["b_btn"] = "0", ["a_btn"] = "1", ["y_btn"] = "3", ["x_btn"] = "4", ["l_btn"] = "6", ["r_btn"] = "7", ["select_btn"] = "10",
            ["start_btn"] = "11", ["l3_btn"] = "13", ["r3_btn"] = "14", ["menu_toggle_btn"] = "12", ["l2_axis"] = "+5", ["r2_axis"] = "+4",
            ["up_btn"] = "h0up", ["down_btn"] = "h0down", ["left_btn"] = "h0left", ["right_btn"] = "h0right",
            ["l_x_plus_axis"] = "+0", ["l_x_minus_axis"] = "-0", ["l_y_plus_axis"] = "+1", ["l_y_minus_axis"] = "-1",
            ["r_x_plus_axis"] = "+2", ["r_x_minus_axis"] = "-2", ["r_y_plus_axis"] = "+3", ["r_y_minus_axis"] = "-3",
        })
        {
            Assert.Equal(want, v["input_" + k]);
            Assert.True(v.ContainsKey("input_" + k + "_label"), k);
        }
    }

    [Fact]
    public void Best_picks_the_built_in_profile_for_the_mini_pad_and_the_stock_ones_for_every_other()
    {
        var all = StockProfiles.WithBuiltIn(StockList());
        Assert.Equal(BuiltInFile, StockProfiles.Best(all, Mini)!.File);
        Assert.Equal(50, StockProfiles.BuiltIn[0].Affinity(Mini));

        // Same name, other ids (the 02e0, 0b20 and 028e pads): exactly what it was without the built-in profile.
        foreach (var (vendor, product, name) in new[] { ("045e", "02e0", "Xbox Wireless Controller"), ("045e", "0b20", "Xbox Wireless Controller"), ("045e", "028e", "Microsoft X-Box 360 pad"), ("046d", "c21d", "Logitech Gamepad F310"), ("1234", "5678", "Anything") })
        {
            var key = new ControllerKey(vendor, product, name);
            Assert.Equal(StockProfiles.Best(StockList(), key)?.File, StockProfiles.Best(all, key)?.File);
            Assert.Equal(0, StockProfiles.BuiltIn[0].Affinity(key));
        }

        // (736 = 0x02e0: ids and name fit the S pad file; 0b20 fits none by ids, so the first stock file by name wins, as before.)
        Assert.Equal("Microsoft_X-Box_One_S_pad_v2.cfg", StockProfiles.Best(all, new ControllerKey("045e", "02e0", "Xbox Wireless Controller"))!.File);
        Assert.Equal("Microsoft_X-Box_One_BT.cfg", StockProfiles.Best(all, new ControllerKey("045e", "0b20", "Xbox Wireless Controller"))!.File);
        Assert.Equal("Microsoft X-Box 360 pad.cfg", StockProfiles.Best(all, TestPads.Xbox)!.File);
    }

    [Fact]
    public void Best_is_the_stock_file_by_name_without_the_built_in_profile_which_is_what_was_wrong()
    {
        Assert.Equal("Microsoft_X-Box_One_BT.cfg", StockProfiles.Best(StockList(), Mini)!.File);
    }

    [Fact]
    public void The_mini_pad_is_known_to_games_and_keeps_its_friendly_name_even_with_no_stock_files()
    {
        Assert.Equal("Xbox Wireless Controller", StockProfiles.Friendly(StockProfiles.WithBuiltIn([]), Mini));
        TestPads.WriteStock(Apps, WithStock());
        Connect(MiniBlock(), TestPads.XboxBlock(5));
        var list = new ControllerSource(Games, Apps).Connected();
        var mini = Assert.Single(list, c => c.Key == Mini);
        Assert.True(mini.KnownToGames);
        Assert.Equal("Xbox Wireless Controller", mini.Friendly);
        Assert.Equal("Xbox 360 Controller", Assert.Single(list, c => c.Key == TestPads.Xbox).Friendly);

        // No stock folder at all: the built-in profile still makes it known.
        Directory.Delete(Apps.StockAutoconfigDir, true);
        Assert.True(Assert.Single(new ControllerSource(Games, Apps).Connected(), c => c.Key == Mini).KnownToGames);
    }

    // ---- Prepare ----

    [Theory]
    [InlineData("nes", "fceumm_libretro.so")]
    [InlineData("snes", "snes9x_libretro.so")]
    [InlineData("genesis", "genesis_plus_gx_libretro.so")]
    [InlineData("arcade", "mame2010_libretro.so")]
    public void A_connected_mini_pad_gives_every_system_the_couchbox_folder_with_the_built_in_file(string system, string core)
    {
        TestPads.WriteStock(Apps, WithStock());
        Connect(MiniBlock());
        var dir = ControllerAutoconfig.Prepare(Games, Apps, Game(system, core), new ControllerMapStore(Games));
        Assert.Equal(Path.Combine(Games.RunDir, "autoconfig", system), dir);
        var files = Files(Dir(system));
        Assert.Equal([BuiltInFile, "Generic Xbox.cfg", "Logitech Gamepad F310.cfg", "Microsoft X-Box 360 pad.cfg", "Microsoft_X-Box_One_BT.cfg", "Microsoft_X-Box_One_S_pad_v2.cfg", "Unrelated.cfg", "Xbox_Wireless_Controller.cfg"], files);
        Assert.Null(new FileInfo(Path.Combine(Dir(system), BuiltInFile)).LinkTarget);
        Assert.Equal(StockProfiles.BuiltIn[0].Text, File.ReadAllText(Path.Combine(Dir(system), BuiltInFile)));
        Assert.Equal("/app/share/libretro/autoconfig/udev/Unrelated.cfg", new FileInfo(Path.Combine(Dir(system), "Unrelated.cfg")).LinkTarget);
        Assert.Equal("/app/share/libretro/autoconfig/udev/Xbox_Wireless_Controller.cfg", new FileInfo(Path.Combine(Dir(system), "Xbox_Wireless_Controller.cfg")).LinkTarget);
    }

    [Fact]
    public void The_built_in_file_is_written_even_when_the_stock_files_cannot_be_read()
    {
        Connect(MiniBlock());
        var dir = ControllerAutoconfig.Prepare(Games, Apps, Game("genesis", "genesis_plus_gx_libretro.so"), new ControllerMapStore(Games));
        Assert.Equal(Path.Combine(Games.RunDir, "autoconfig", "genesis"), dir);
        Assert.Equal([BuiltInFile], Files(Dir("genesis")));
    }

    [Fact]
    public void Without_a_mini_pad_nothing_changes_no_folder_for_a_system_without_a_map_and_the_old_folder_for_one_with()
    {
        TestPads.WriteStock(Apps, WithStock());
        Connect(TestPads.XboxBlock(5));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("genesis", "genesis_plus_gx_libretro.so"), new ControllerMapStore(Games)));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("nes", "fceumm_libretro.so"), new ControllerMapStore(Games)));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));
        Connect(MiniBlock(), TestPads.XboxBlock(5));
        Assert.NotNull(ControllerAutoconfig.Prepare(Games, Apps, Game("genesis", "genesis_plus_gx_libretro.so"), new ControllerMapStore(Games)));
        // Unplugged again: the folder of the last game is gone and nothing is written.
        Connect(TestPads.XboxBlock(5));
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, Game("genesis", "genesis_plus_gx_libretro.so"), new ControllerMapStore(Games)));
        Assert.False(Directory.Exists(Path.Combine(Games.RunDir, "autoconfig")));

        // A mapped Xbox 360 pad: the folder has no built-in file and the same files as before.
        var store = new ControllerMapStore(Games);
        var map = new ControllerMap(ControllerPads.Nes);
        map.Set("a", "bottom");
        store.Save(TestPads.Xbox, map);
        ControllerAutoconfig.Prepare(Games, Apps, Game("nes", "fceumm_libretro.so"), store);
        Assert.DoesNotContain(BuiltInFile, Files(Dir("nes")));
        Assert.Equal(8, Files(Dir("nes")).Count);
    }

    [Fact]
    public void Prepare_with_a_mini_pad_and_no_saved_map_writes_no_generated_profile_but_a_saved_map_does()
    {
        TestPads.WriteStock(Apps, WithStock());
        Connect(MiniBlock());
        ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), new ControllerMapStore(Games));
        Assert.DoesNotContain(Files(Dir("snes")), f => f.StartsWith("couchbox-", StringComparison.Ordinal));

        var store = new ControllerMapStore(Games);
        var map = new ControllerMap(ControllerPads.Snes);
        map.Set("a", "bottom"); // A reads from the bottom button, B swaps to the right one
        store.Save(Mini, map);
        ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store);
        var files = Files(Dir("snes"));
        Assert.Contains("couchbox-1.cfg", files);
        var generated = File.ReadAllText(Path.Combine(Dir("snes"), "couchbox-1.cfg"));
        Assert.Contains("input_device = \"Xbox Wireless Controller\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"2895\"\n", generated);
        Assert.Contains("(Couchbox SNES map)", generated);
        // SNES A is now read from the bottom button (the pad's A, evdev 0 = RetroPad B slot), SNES B from the right one (pad B, 1).
        Assert.Contains("input_a_btn = \"0\"\n", generated);
        Assert.Contains("input_b_btn = \"1\"\n", generated);
        Assert.Contains("input_start_btn = \"11\"\n", generated);
        Assert.Contains("input_select_btn = \"10\"\n", generated);
        Assert.Contains("input_menu_toggle_btn = \"12\"\n", generated);
        Assert.Contains("input_l2_axis = \"+5\"\n", generated);
        // The built-in file lost its input_device line so the generated one (50) can never tie with it; the rest is untouched.
        var builtIn = File.ReadAllText(Path.Combine(Dir("snes"), BuiltInFile));
        Assert.DoesNotContain("input_device = ", builtIn);
        Assert.Equal(StockProfiles.BuiltIn[0].Text.Replace("input_device = \"Xbox Wireless Controller\"\n", string.Empty), builtIn);
        // Stock files that name the pad (name only, other ids) stay links.
        Assert.Equal("/app/share/libretro/autoconfig/udev/Xbox_Wireless_Controller.cfg", new FileInfo(Path.Combine(Dir("snes"), "Xbox_Wireless_Controller.cfg")).LinkTarget);
    }

    [Fact]
    public void A_standard_snes_map_for_the_mini_pad_uses_start_11_and_select_10()
    {
        TestPads.WriteStock(Apps, WithStock());
        Connect(MiniBlock(), TestPads.XboxBlock(5));
        var store = new ControllerMapStore(Games);
        var map = new ControllerMap(ControllerPads.Snes);
        map.Set("l", "top"); // a map for the Xbox 360 pad's sake; the mini pad gets a standard profile of its own
        store.Save(TestPads.Xbox, map);
        ControllerAutoconfig.Prepare(Games, Apps, Game("snes", "snes9x_libretro.so"), store);
        var texts = Files(Dir("snes")).Where(f => f.StartsWith("couchbox-", StringComparison.Ordinal)).Select(f => File.ReadAllText(Path.Combine(Dir("snes"), f))).ToList();
        var mini = Assert.Single(texts, t => t.Contains("input_product_id = \"2895\""));
        Assert.Contains("(Couchbox SNES standard)", mini);
        Assert.Contains("input_start_btn = \"11\"\n", mini);
        Assert.Contains("input_select_btn = \"10\"\n", mini);
        Assert.Contains("input_b_btn = \"0\"\n", mini);
        Assert.Contains("input_a_btn = \"1\"\n", mini);
        Assert.Contains("input_y_btn = \"3\"\n", mini);
        Assert.Contains("input_x_btn = \"4\"\n", mini);
        Assert.Contains("input_up_btn = \"h0up\"\n", mini);
    }

    [Fact]
    public void A_generated_nes_profile_for_the_mini_pad_has_the_right_button_numbers()
    {
        // NES A on the bottom button: NES A is RetroPad A (slot "a"), the bottom place is RetroPad B (stock b_btn = 0).
        var basis = StockProfiles.BuiltIn[0];
        var map = new ControllerMap(ControllerPads.Nes);
        map.Set("a", "bottom");
        var text = ControllerAutoconfig.Profile(basis, Mini, "Xbox Wireless Controller", ControllerPads.Nes, map);
        Assert.Contains("input_a_btn = \"0\"\n", text);
        Assert.Contains("input_b_btn = \"1\"\n", text);
        Assert.Contains("input_start_btn = \"11\"\n", text);
        Assert.Contains("input_select_btn = \"10\"\n", text);
        Assert.DoesNotContain("_label", text);
    }

    [Fact]
    public void Prepare_never_throws_when_the_folder_cannot_be_written()
    {
        TestPads.WriteStock(Apps, WithStock());
        Connect(MiniBlock());
        Directory.CreateDirectory(Games.RunDir);
        File.WriteAllText(Path.Combine(Games.RunDir, "autoconfig"), "a file where the folder should go");
        // The stale entry is cleared (it is a file, so Directory.Exists is false); creating the folder under it fails and is swallowed.
        var result = ControllerAutoconfig.Prepare(Games, Apps, Game("genesis", "genesis_plus_gx_libretro.so"), new ControllerMapStore(Games));
        Assert.True(result is null || Directory.Exists(result));
    }

    // ---- the page: standard indices for this pad ----

    [Fact]
    public void The_standard_indices_work_for_the_mini_pad_with_the_browsers_own_id()
    {
        Assert.Equal("045e:0b4f", PadTable.ParseId(MiniPadId));
        Assert.True(Mini.MatchesPadId(MiniPadId));
        Assert.True(Mini.MatchesPadId(MiniStandardPadId));
        Assert.True(Mini.MatchesPadId("045e-0b4f-Xbox Wireless Controller"));
        Assert.False(TestPads.Xbox.MatchesPadId(MiniPadId));

        Assert.Equal(NavCommand.Select, GamepadMap.FromButton(0, MiniPadId, null));
        Assert.Equal(NavCommand.Back, GamepadMap.FromButton(1, MiniPadId, null));
        Assert.Equal(NavCommand.Up, GamepadMap.FromButton(12, MiniPadId, null));
        Assert.Equal(NavCommand.Down, GamepadMap.FromButton(13, MiniPadId, null));
        Assert.Equal(NavCommand.Left, GamepadMap.FromButton(14, MiniPadId, null));
        Assert.Equal(NavCommand.Right, GamepadMap.FromButton(15, MiniPadId, null));
        Assert.Equal(PadButton.Start, PadTable.Lookup(MiniPadId, 9));
        Assert.Equal(PadButton.BackView, PadTable.Lookup(MiniPadId, 8));
        Assert.Equal(PadButton.Guide, PadTable.Lookup(MiniPadId, 16));
        Assert.Equal(PadButton.LB, PadTable.Lookup(MiniPadId, 4));
        Assert.Equal("dpad-left", PadLights.NameFor(MiniPadId, 14));
        Assert.Equal("start", PadLights.NameFor(MiniPadId, 9));
        Assert.Equal("guide", PadLights.NameFor(MiniPadId, 16));
    }

    [Theory]
    [InlineData(MiniPadId)]
    [InlineData(MiniStandardPadId)]
    public void The_controller_map_page_sees_the_mini_pad_and_captures_standard_indices(string padId)
    {
        var pads = new FakeControllers().Add(Mini, "Xbox Wireless Controller", 7);
        var vm = new ControllerMapViewModel(TestCatalog.Build().Find("games")!.GameSystems, new ControllerMapStore(Games), pads, "snes", null);

        // Before the page lists the pad: asks for a press, never waits.
        vm.ClickSpot("a");
        Assert.Null(vm.Waiting);
        Assert.False(vm.PadReady);

        vm.SetPadIds([padId]);
        Assert.True(vm.PadReady);
        vm.ClickSpot("a");
        Assert.Equal("a", vm.Waiting);
        // A button of another pad is taken and ignored; the mini pad's pad-X (standard 2) sets SNES A to the left place.
        Assert.True(vm.TryCapture(2, TestPads.XboxPadId));
        Assert.Equal("a", vm.Waiting);
        Assert.True(vm.TryCapture(2, padId));
        Assert.Null(vm.Waiting);
        Assert.Equal("left", new ControllerMapStore(Games).Get(Mini, "snes")!.PositionOf("a"));
        // The trigger and the Menu button are places too (standard 6 and 9); Guide (16) is left to Home.
        vm.ClickSpot("b");
        Assert.True(vm.TryCapture(9, padId));
        Assert.Equal("start", new ControllerMapStore(Games).Get(Mini, "snes")!.PositionOf("b"));
        vm.ClickSpot("x");
        Assert.False(vm.TryCapture(16, padId));
    }

    [Fact]
    public void The_game_leave_combo_codes_fit_the_mini_pad()
    {
        // Menu is BTN_START (0x13b), View BTN_SELECT (0x13a), LB/RB BTN_TL/TR (0x136/0x137) and the Xbox button BTN_MODE (0x13c) on its evdev node.
        Assert.Equal(0x13b, LeaveCombo.BtnStart);
        Assert.Equal(0x13a, LeaveCombo.BtnSelect);
        Assert.Equal(0x136, LeaveCombo.BtnTl);
        Assert.Equal(0x137, LeaveCombo.BtnTr);
        Assert.Equal(0x13c, InputEvent.BtnMode);
    }

    // ---- release ----

    [Fact]
    public void The_0_6_36_release_has_its_version_and_one_short_plain_note()
    {
        Assert.Contains("ImageVersion=0.6.41", File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.conf")));
        var bullets = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "whats-new/0.6.36.md")).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var bullet = Assert.Single(bullets);
        Assert.StartsWith("- ", bullet);
        Assert.True(bullet.Length - 2 <= 200, bullet);
        Assert.Contains("Xbox Wireless Controller", bullet);
        Assert.DoesNotContain("Nothing else", bullet);
    }
}
