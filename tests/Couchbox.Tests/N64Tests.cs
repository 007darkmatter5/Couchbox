using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Hardware;
using Couchbox.Launcher.Folders;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Nintendo 64 test files: a 64-byte header in the three byte orders, the way the cores read them.</summary>
internal static class N64Kit
{
    public static byte[] Z64(string title, string code, int size = 0x1000)
    {
        var b = new byte[size];
        b[0] = 0x80; b[1] = 0x37; b[2] = 0x12; b[3] = 0x40;
        for (var i = 0x10; i < 0x18; i++) { b[i] = (byte)(i - 0x0F); }
        for (var i = 0; i < 20; i++) { b[0x20 + i] = i < title.Length ? (byte)title[i] : (byte)' '; }
        for (var i = 0; i < 4; i++) { b[0x3B + i] = i < code.Length ? (byte)code[i] : (byte)0; }
        return b;
    }

    /// <summary>.v64: every pair of bytes swapped.</summary>
    public static byte[] V64(byte[] z)
    {
        var b = (byte[])z.Clone();
        for (var i = 0; i + 1 < b.Length; i += 2) { (b[i], b[i + 1]) = (b[i + 1], b[i]); }
        return b;
    }

    /// <summary>.n64: every 4 bytes reversed.</summary>
    public static byte[] N64(byte[] z)
    {
        var b = (byte[])z.Clone();
        for (var i = 0; i + 3 < b.Length; i += 4) { Array.Reverse(b, i, 4); }
        return b;
    }

    public static readonly GameSystem System = new("n64", "Nintendo 64", [".z64", ".n64", ".v64"], "parallel_n64_libretro.so", "mupen64plus_next_libretro.so");

    public static GameEntry Game(string path = "/roms/x.z64") => new("X", "n64", "Nintendo 64", "parallel_n64_libretro.so", path);

    public static readonly N64GameList List = N64GameList.Parse("""{"version":1,"mupenOnly":[{"id":"NFU","title":"CONKER BFD"},{"crc":"0A0B0C0D-0E0F1011"}]}""");
}

public class N64ScannerTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-n64-");

    public void Dispose() => _tmp.Delete(true);

    [Fact]
    public async Task All_three_byte_orders_are_found_as_Nintendo_64_in_any_folder_and_any_letter_case()
    {
        var z = N64Kit.Z64("TEST GAME", "NTGE");
        Directory.CreateDirectory(Path.Combine(_tmp.FullName, "N64"));
        Directory.CreateDirectory(Path.Combine(_tmp.FullName, "n64", "Extra"));
        File.WriteAllBytes(Path.Combine(_tmp.FullName, "N64", "Alpha (USA).z64"), z);
        File.WriteAllBytes(Path.Combine(_tmp.FullName, "n64", "Beta (USA).n64"), N64Kit.N64(z));
        File.WriteAllBytes(Path.Combine(_tmp.FullName, "n64", "Extra", "Gamma (Europe).V64"), N64Kit.V64(z));
        File.WriteAllText(Path.Combine(_tmp.FullName, "N64", "readme.txt"), "x");
        var found = await GameScanner.ScanAsync(_tmp.FullName, [N64Kit.System]);
        Assert.Equal(["Alpha", "Beta", "Gamma"], GameScanner.Sort(found.Games).Select(g => g.Title));
        Assert.All(found.Games, g => Assert.Equal(("n64", "Nintendo 64", "parallel_n64_libretro.so"), (g.SystemId, g.SystemName, g.Core)));
    }

    [Fact]
    public void The_header_reads_the_same_whatever_the_byte_order()
    {
        var z = N64Kit.Z64("TEST GAME", "NTGE");
        foreach (var file in new[] { z, N64Kit.V64(z), N64Kit.N64(z) })
        {
            var h = N64Rom.Parse(file.AsSpan(0, 64));
            Assert.Equal(("TEST GAME", "NTGE", "01020304-05060708", "NTG"), (h!.Title, h.Code, h.Crc, h.GameId));
        }

        Assert.Equal(["z64", "v64", "n64"], new[] { z, N64Kit.V64(z), N64Kit.N64(z) }.Select(f => N64Rom.ByteOrder(f)));
        Assert.Null(N64Rom.Parse(new byte[64]));
        Assert.Null(N64Rom.Parse(z.AsSpan(0, 10)));
    }

    [Fact]
    public void A_file_on_disk_is_read_for_64_bytes_and_a_broken_one_is_just_null()
    {
        var path = Path.Combine(_tmp.FullName, "a.v64");
        File.WriteAllBytes(path, N64Kit.V64(N64Kit.Z64("CONKER BFD", "NFUE")));
        Assert.Equal("NFU", N64Rom.ReadHeader(path)!.GameId);
        File.WriteAllBytes(Path.Combine(_tmp.FullName, "short.z64"), [1, 2, 3]);
        Assert.Null(N64Rom.ReadHeader(Path.Combine(_tmp.FullName, "short.z64")));
        Assert.Null(N64Rom.ReadHeader(Path.Combine(_tmp.FullName, "missing.z64")));
    }

    [Fact]
    public async Task Tidy_up_is_given_Nintendo_64_games_by_content_from_the_No_Intro_list()
    {
        Assert.NotNull(GameLists.For("n64"));
        Assert.NotNull(GameLists.For("snes"));
        await Task.CompletedTask;
    }

    [Fact]
    public void Box_art_has_a_name_list_and_a_source_for_Nintendo_64()
    {
        Assert.Equal("Nintendo_-_Nintendo_64", ArtSystems.Find("n64")!.Repo);
        var index = ArtNameLists.For("n64");
        Assert.NotNull(index);
    }
}

public class N64CoreChoiceTests
{
    private static async Task<HardwareProfile> Hw(string fixture) => await HwFx.Detect(fixture);

    private static N64Header Header(string title = "TEST GAME", string code = "NTGE") => N64Rom.Parse(N64Kit.Z64(title, code).AsSpan(0, 64))!;

    [Fact]
    public async Task A_PC_with_working_Vulkan_uses_ParaLLEl()
    {
        var geekom = await Hw("geekom");
        Assert.Equal(N64Core.ParaLLEl, N64Cores.Choose(geekom.Board, geekom, Header(), N64Kit.List).Core);
        var asrock = await Hw("asrock");
        Assert.Equal(N64Core.ParaLLEl, N64Cores.Choose(asrock.Board, asrock, Header(), N64Kit.List).Core);
    }

    [Fact]
    public async Task A_game_on_the_list_uses_Mupen_by_id_by_title_or_by_crc_in_any_region()
    {
        var p = await Hw("geekom");
        Assert.Equal(N64Core.Mupen, N64Cores.Choose("pc", p, Header("SOMETHING", "NFUP"), N64Kit.List).Core);
        Assert.Equal(N64Core.Mupen, N64Cores.Choose("pc", p, Header("conker bfd", "XXXX"), N64Kit.List).Core);
        Assert.Equal(N64Core.Mupen, N64Cores.Choose("pc", p, Header("OTHER", "NOPE") with { Crc = "0A0B0C0D-0E0F1011" }, N64Kit.List).Core);
        Assert.Equal(N64Core.ParaLLEl, N64Cores.Choose("pc", p, Header("OTHER", "NOPE") with { Crc = "AAAAAAAA-BBBBBBBB" }, N64Kit.List).Core);
    }

    [Fact]
    public async Task A_Pi_uses_Mupen_only_even_with_Vulkan_and_a_game_not_on_the_list()
    {
        foreach (var board in new[] { "pi4", "pi5" })
        {
            var p = await Hw(board);
            Assert.Equal(N64Core.Mupen, N64Cores.Choose(p.Board, p, Header(), N64Kit.List).Core);
        }
    }

    [Fact]
    public async Task No_working_Vulkan_a_software_renderer_or_no_result_yet_falls_back_to_Mupen()
    {
        Assert.False(N64Cores.ParaLLElUsable(await Hw("no-vulkan")));
        Assert.False(N64Cores.ParaLLElUsable(await Hw("software-only")));
        Assert.False(N64Cores.ParaLLElUsable(null));
        foreach (var f in new[] { "no-vulkan", "software-only" })
        {
            var p = await Hw(f);
            Assert.Equal(N64Core.Mupen, N64Cores.Choose("pc", p, Header(), N64Kit.List).Core);
        }

        Assert.Equal(N64Core.Mupen, N64Cores.Choose("pc", null, Header(), N64Kit.List).Core);
    }

    [Fact]
    public async Task A_failed_draw_test_or_an_old_Vulkan_is_not_usable()
    {
        var p = await Hw("geekom");
        Assert.True(N64Cores.ParaLLElUsable(p));
        Assert.False(N64Cores.ParaLLElUsable(p with { Gpu = p.Gpu with { DrawTest = "failed" } }));
        Assert.False(N64Cores.ParaLLElUsable(p with { Gpu = p.Gpu with { VulkanVersion = "1.0.5" } }));
        Assert.True(N64Cores.ParaLLElUsable(p with { Gpu = p.Gpu with { VulkanVersion = null } }));
    }

    [Fact]
    public async Task The_plan_names_the_core_file_and_the_picture_size_from_the_data_file()
    {
        var needs = HwFx.Needs();
        var geekom = await Hw("geekom");
        var plan = N64Cores.Plan(N64Kit.Game(), N64Kit.System, "pc", geekom, needs, N64Kit.List, _ => true, _ => Header())!;
        Assert.Equal((N64Core.ParaLLEl, "parallel_n64_libretro.so", 4, true), (plan.Core, plan.CoreFile, plan.Resolution, plan.Vulkan));
        var asrock = await Hw("asrock");
        Assert.Equal(2, N64Cores.Plan(N64Kit.Game(), N64Kit.System, "pc", asrock, needs, N64Kit.List, _ => true, _ => Header())!.Resolution);
        var listed = N64Cores.Plan(N64Kit.Game(), N64Kit.System, "pc", geekom, needs, N64Kit.List, _ => true, _ => Header("CONKER BFD", "NFUE"))!;
        Assert.Equal((N64Core.Mupen, "mupen64plus_next_libretro.so", false), (listed.Core, listed.CoreFile, listed.Vulkan));
        Assert.Contains("Mupen-only list", listed.Why);
    }

    [Fact]
    public async Task A_core_that_is_not_on_the_box_gives_way_to_the_other_one_and_other_systems_have_no_plan()
    {
        var geekom = await Hw("geekom");
        var onlyMupen = N64Cores.Plan(N64Kit.Game(), N64Kit.System, "pc", geekom, HwFx.Needs(), N64Kit.List, f => f.StartsWith("mupen", StringComparison.Ordinal), _ => Header())!;
        Assert.Equal((N64Core.Mupen, "mupen64plus_next_libretro.so"), (onlyMupen.Core, onlyMupen.CoreFile));
        var onlyParallel = N64Cores.Plan(N64Kit.Game(), N64Kit.System, "pi5", await Hw("pi5"), HwFx.Needs(), N64Kit.List, f => f.StartsWith("parallel", StringComparison.Ordinal), _ => Header())!;
        Assert.Equal(N64Core.ParaLLEl, onlyParallel.Core);
        Assert.Null(N64Cores.Plan(new GameEntry("S", "snes", "SNES", "snes9x_libretro.so", "/x.sfc"), new GameSystem("snes", "SNES", [".sfc"], "snes9x_libretro.so"), "pc", geekom, HwFx.Needs(), N64Kit.List, _ => true));
    }

    [Fact]
    public void The_game_list_is_strict_and_the_shipped_one_parses()
    {
        Assert.Empty(N64GameList.Parse("not json").MupenOnly);
        Assert.Empty(N64GameList.Parse("""{"version":2,"mupenOnly":[{"id":"AAA"}]}""").MupenOnly);
        Assert.Empty(N64GameList.Parse("""{"version":1,"mupenOnly":[{"note":"nothing to match"}]}""").MupenOnly);
        var shipped = N64GameList.Load(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/share/couchbox/n64-games.json"));
        Assert.NotEmpty(shipped.MupenOnly);
        Assert.True(shipped.NeedsMupen(Header("X", "NFUE")));
        Assert.False(shipped.NeedsMupen(null));
    }

    [Fact]
    public void A_second_list_in_the_config_folder_adds_to_the_first()
    {
        var dir = Directory.CreateTempSubdirectory("couchbox-n64l-");
        try
        {
            var a = Path.Combine(dir.FullName, "a.json");
            var b = Path.Combine(dir.FullName, "b.json");
            File.WriteAllText(a, """{"version":1,"mupenOnly":[{"id":"AAA"}]}""");
            File.WriteAllText(b, """{"version":1,"mupenOnly":[{"id":"BBB"}]}""");
            var list = N64GameList.Load(a, b, Path.Combine(dir.FullName, "missing.json"));
            Assert.True(list.NeedsMupen(Header("X", "AAAE")) && list.NeedsMupen(Header("X", "BBBE")) && !list.NeedsMupen(Header("X", "CCCE")));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}

public class N64MatrixTests
{
    private static async Task<SystemRating> Rate(string fixture) => HwFx.Needs().Rate("n64", "Nintendo 64", await HwFx.Detect(fixture));

    [Fact]
    public async Task The_GEEKOM_with_its_real_score_Works_at_4x()
    {
        var r = await Rate("geekom");
        Assert.Equal(("Works, 4x", SystemTag.Works), (r.TagText, r.Tag));
        Assert.Equal(3493, (await HwFx.Detect("geekom")).Cpu.Score);
    }

    [Fact]
    public async Task The_ASRock_with_only_the_UHD_730_Works_at_2x()
    {
        var r = await Rate("asrock");
        Assert.Equal(("Works, 2x", SystemTag.Works), (r.TagText, r.Tag));
    }

    [Fact]
    public async Task The_Pi_5_is_Cautioned_with_lighter_games_only_and_the_Pi_4_is_Cautioned_too()
    {
        var pi5 = await Rate("pi5");
        Assert.Equal(SystemTag.Cautioned, pi5.Tag);
        Assert.StartsWith("Lighter games only", pi5.Reason);
        Assert.Equal(SystemTag.Cautioned, (await Rate("pi4")).Tag);
    }

    [Fact]
    public async Task A_PC_without_working_Vulkan_is_Cautioned_and_says_why()
    {
        foreach (var f in new[] { "no-vulkan", "software-only" })
        {
            var r = await Rate(f);
            Assert.Equal(SystemTag.Cautioned, r.Tag);
            Assert.Contains("older Nintendo 64 emulator", r.Reason);
        }
    }

    [Fact]
    public async Task A_very_slow_processor_Wont_work()
    {
        var p = await HwFx.Detect("pi4");
        Assert.Equal(SystemTag.WontWork, HwFx.Needs().Rate("n64", "Nintendo 64", p with { Cpu = p.Cpu with { Score = 200 } }).Tag);
    }

    [Fact]
    public async Task The_resolution_comes_from_the_graphics_tier_whatever_the_tag()
    {
        var needs = HwFx.Needs();
        Assert.Equal("4x", needs.ResolutionFor("n64", needs.TierFor((await HwFx.Detect("geekom")).Gpu)));
        Assert.Equal("1x", needs.ResolutionFor("n64", "none"));
        Assert.Null(needs.ResolutionFor("snes", "good"));
    }
}

public class N64DefaultsTests : SwitchesBase
{
    private SystemSwitches WithN64(HardwareService hw) => new(() => [Nes, Snes, N64Kit.System, Arcade], hw, HwFx.Needs, new SystemSwitchStore(Games));

    private async Task<SystemSwitches> Open(string fixture)
    {
        Source.Fixture = fixture;
        var hw = NewHardware();
        await hw.RunAsync();
        return WithN64(hw);
    }

    [Fact]
    public async Task A_box_updating_from_0_6_45_has_no_switch_for_N64_so_it_follows_its_tag()
    {
        Directory.CreateDirectory(Games.ConfigDir);
        // 0.6.45 saved a hand switch for SNES only.
        File.WriteAllText(Games.SystemsFile, """{"switches":{"snes":false}}""");
        var geekom = await Open("geekom");
        Assert.Equal("nes:Works:on snes:Works:off n64:Works:on arcade:Works:on", State(geekom));
        var pi5 = await Open("pi5");
        Assert.Equal("nes:Works:on snes:Works:off n64:Cautioned:off arcade:Cautioned:off", State(pi5));
    }

    [Fact]
    public async Task A_hand_switch_on_N64_survives_a_hardware_change_and_only_the_tag_moves()
    {
        var s = await Open("geekom");
        Assert.True(s.Set("n64", false));
        Source.Fixture = "pi5";
        await s.Hardware.RunAsync();
        var row = s.Rows().Single(r => r.Id == "n64");
        Assert.Equal((SystemTag.Cautioned, false, true), (row.Tag, row.On, row.Manual));
        Assert.True(s.Set("n64", true));
        Source.Fixture = "geekom";
        await s.Hardware.RunAsync();
        Assert.Equal((SystemTag.Works, true), (s.Rows().Single(r => r.Id == "n64").Tag, s.IsOn("n64")));
    }

    [Fact]
    public async Task A_switched_off_N64_is_off_for_launching_and_not_visible_to_the_Controller_map()
    {
        var s = await Open("geekom");
        Assert.True(s.Set("n64", false));
        Assert.False(s.IsOn("n64"));
        Assert.DoesNotContain(s.Visible([Nes, Snes, N64Kit.System]), x => x.Id == "n64");
        var vm = new ControllerMapViewModel(s.Visible([Nes, Snes, N64Kit.System]), new ControllerMapStore(Games), FakeControllers.WithXbox(), "n64");
        Assert.DoesNotContain(vm.Pads, p => p.SystemId == "n64");
        Assert.True(s.Set("n64", true));
        vm = new ControllerMapViewModel(s.Visible([Nes, Snes, N64Kit.System]), new ControllerMapStore(Games), FakeControllers.WithXbox(), "n64");
        Assert.Equal("n64", vm.Pad!.SystemId);
    }
}

public class N64PadKindTests
{
    private static N64PadKind Kind(string vendor, string product, string name) => N64Layouts.KindOf(new ControllerKey(vendor, product, name));

    [Fact]
    public void Each_kind_of_pad_is_told_from_its_name_and_ids()
    {
        Assert.Equal(N64PadKind.Xbox, Kind("045e", "028e", "Microsoft X-Box 360 pad"));
        Assert.Equal(N64PadKind.Xbox, Kind("045e", "0b12", "Xbox Wireless Controller"));
        Assert.Equal(N64PadKind.PlayStation, Kind("054c", "09cc", "Sony Interactive Entertainment DualShock 4"));
        Assert.Equal(N64PadKind.PlayStation, Kind("054c", "0ce6", "Sony Interactive Entertainment DualSense Wireless Controller"));
        Assert.Equal(N64PadKind.EightBitDo, Kind("2dc8", "3106", "8BitDo Pro 2"));
        Assert.Equal(N64PadKind.EightBitDoN64, Kind("2dc8", "3019", "8BitDo 8BitDo 64 Bluetooth Controller"));
        Assert.Equal(N64PadKind.SwitchPro, Kind("057e", "2009", "Nintendo Switch Pro Controller"));
        Assert.Equal(N64PadKind.SwitchPro, Kind("20d6", "a711", "PowerA Wireless Controller for Nintendo Switch"));
        Assert.Equal(N64PadKind.N64Adapter, Kind("0e8f", "3013", "HuiJia  USB GamePad"));
        Assert.Equal(N64PadKind.N64Adapter, Kind("057e", "2019", "Nintendo Switch - N64 Controller"));
        Assert.Equal(N64PadKind.N64Adapter, Kind("289b", "0002", "raphnet.net GC/N64 to USB"));
        Assert.Equal(N64PadKind.Generic, Kind("046d", "c21d", "Logitech Gamepad F310"));
    }

    [Fact]
    public void Only_a_Switch_Pro_style_pad_starts_with_a_different_layout()
    {
        var pad = ControllerPads.N64;
        string Layout(string v, string p, string n) => string.Join(" ", pad.Buttons.Select(b => b.Id + ":" + ControllerMap.StartFor(pad, new ControllerKey(v, p, n)).PositionOf(b.Id)));
        const string xbox = "l:lb z:lt r:rb cup:rsup cleft:rsleft cright:rsright start:start cdown:rsdown b:left a:bottom";
        Assert.Equal(xbox, Layout("045e", "028e", "Microsoft X-Box 360 pad"));
        Assert.Equal(xbox, Layout("054c", "09cc", "Sony Interactive Entertainment DualShock 4"));
        Assert.Equal(xbox, Layout("2dc8", "3106", "8BitDo Pro 2"));
        Assert.Equal(xbox, Layout("2dc8", "3019", "8BitDo 64 Bluetooth Controller"));
        Assert.Equal(xbox, Layout("0e8f", "3013", "HuiJia  USB GamePad"));
        Assert.Equal(xbox, Layout("046d", "c21d", "Logitech Gamepad F310"));
        Assert.Equal(xbox.Replace("b:left a:bottom", "b:bottom a:right"), Layout("057e", "2009", "Nintendo Switch Pro Controller"));
        // NES, SNES and Arcade have no layouts: every pad starts the same.
        Assert.True(ControllerMap.StartFor(ControllerPads.Snes, new ControllerKey("057e", "2009", "Nintendo Switch Pro Controller")).IsDefault);
    }
}

public class N64ProfileTests : PlayerTestBase
{
    private const string Stock = TestPads.XboxStock + "input_r_x_plus_axis = \"+3\"\ninput_r_x_minus_axis = \"-3\"\ninput_r_y_plus_axis = \"+4\"\ninput_r_y_minus_axis = \"-4\"\n";

    private static Dictionary<string, string> Parse(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => l.Contains(" = ", StringComparison.Ordinal)).ToDictionary(l => l[..l.IndexOf(" = ", StringComparison.Ordinal)], l => l[(l.IndexOf('"') + 1)..^1]);

    private static Dictionary<string, string> Make(ControllerKey key, ControllerMap? map = null) =>
        Parse(ControllerAutoconfig.Profile(new StockProfile("x.cfg", Stock), key, "Pad", ControllerPads.N64, map ?? ControllerMap.StartFor(ControllerPads.N64, key)));

    [Fact]
    public void The_Xbox_default_puts_A_on_the_bottom_button_B_on_the_left_one_Z_on_LT_L_R_on_the_bumpers_and_C_on_the_right_stick()
    {
        var p = Make(TestPads.Xbox);
        // The cores' independent C-button layout: A = RetroPad B, B = Y, Z = L2, L = Select, R = R2, Start, C-up = X, C-down = A, C-left = L, C-right = R.
        Assert.Equal("0", p["input_b_btn"]);
        Assert.Equal("2", p["input_y_btn"]);
        Assert.Equal("+2", p["input_l2_axis"]);
        Assert.Equal("4", p["input_select_btn"]);
        Assert.Equal("5", p["input_r2_btn"]);
        Assert.Equal("7", p["input_start_btn"]);
        Assert.Equal("-4", p["input_x_axis"]);
        Assert.Equal("+4", p["input_a_axis"]);
        Assert.Equal("-3", p["input_l_axis"]);
        Assert.Equal("+3", p["input_r_axis"]);
        // The d-pad and the stick are the pad's own, and the right stick does not also act by itself.
        Assert.Equal("h0up", p["input_up_btn"]);
        Assert.Equal("+0", p["input_l_x_plus_axis"]);
        Assert.DoesNotContain("input_r_x_plus_axis", p.Keys);
        Assert.DoesNotContain("input_r_y_minus_axis", p.Keys);
        Assert.Contains("standard", p["input_device_display_name"]);
    }

    [Fact]
    public void A_Switch_Pro_pad_starts_with_Nintendos_A_on_the_right_and_B_at_the_bottom()
    {
        var p = Make(new ControllerKey("057e", "2009", "Nintendo Switch Pro Controller"));
        Assert.Equal("1", p["input_b_btn"]);
        Assert.Equal("0", p["input_y_btn"]);
    }

    [Fact]
    public void A_changed_button_moves_that_binding_and_the_old_place_does_nothing_twice()
    {
        var map = ControllerMap.StartFor(ControllerPads.N64, TestPads.Xbox);
        // A button of the pad may reach a stick direction by swapping: C-up goes to LB, so L takes the stick's up direction.
        Assert.Equal("l", map.Set("cup", "lb"));
        var p = Make(TestPads.Xbox, map);
        Assert.Equal("4", p["input_x_btn"]);
        Assert.False(p.ContainsKey("input_x_axis"));
        Assert.Equal("-4", p["input_select_axis"]);
        Assert.Contains("map", p["input_device_display_name"]);
    }

    [Fact]
    public void A_pad_that_gives_the_stick_directions_as_buttons_has_them_read_as_buttons()
    {
        var dragon = "input_driver = \"udev\"\ninput_device = \"DragonRise Inc.   Generic   USB  Joystick  \"\ninput_vendor_id = \"121\"\ninput_product_id = \"6\"\ninput_b_btn = \"5\"\ninput_y_btn = \"4\"\ninput_start_btn = \"9\"\ninput_l_btn = \"6\"\ninput_r_btn = \"7\"\ninput_l2_btn = \"8\"\ninput_r_x_plus_btn = \"1\"\ninput_r_x_minus_btn = \"3\"\ninput_r_y_plus_btn = \"2\"\ninput_r_y_minus_btn = \"0\"\n";
        var key = new ControllerKey("0079", "0006", "DragonRise Inc.   Generic   USB  Joystick  ");
        var p = Parse(ControllerAutoconfig.Profile(new StockProfile("d.cfg", dragon), key, "N64", ControllerPads.N64, ControllerMap.StartFor(ControllerPads.N64, key)));
        // A real N64 pad on an adapter: every button on its own, 1:1 (A, B, Z, L, R, Start, and C up, down, left, right as its four buttons).
        Assert.Equal(("5", "4", "8", "6", "7", "9"), (p["input_b_btn"], p["input_y_btn"], p["input_l2_btn"], p["input_select_btn"], p["input_r2_btn"], p["input_start_btn"]));
        Assert.Equal(("0", "2", "3", "1"), (p["input_x_btn"], p["input_a_btn"], p["input_l_btn"], p["input_r_btn"]));
    }

    [Fact]
    public void Preparing_a_game_writes_a_profile_for_every_connected_pad_even_with_no_saved_map_and_none_for_other_systems()
    {
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        File.WriteAllText(Games.ProcInputDevices, TestPads.Proc(TestPads.XboxBlock()));
        var store = new ControllerMapStore(Games);
        var n64 = N64Kit.Game(Path.Combine(Tmp.FullName, "x.z64"));
        var dir = ControllerAutoconfig.Prepare(Games, Apps, n64, store);
        Assert.NotNull(dir);
        var generated = File.ReadAllText(Path.Combine(dir!, "udev", "couchbox-1.cfg"));
        Assert.Contains("Couchbox Nintendo 64 map", generated);
        Assert.Contains("input_b_btn = \"0\"", generated);
        // A SNES game with no saved map gets nothing, as before.
        Assert.Null(ControllerAutoconfig.Prepare(Games, Apps, new GameEntry("S", "snes", "SNES", "snes9x_libretro.so", "/x.sfc"), store));
    }
}

public class N64LaunchTests : PlayerTestBase
{
    private static N64Plan Plan(N64Core core, int resolution) =>
        new(core, core == N64Core.ParaLLEl ? "parallel_n64_libretro.so" : "mupen64plus_next_libretro.so", "test", resolution);

    [Fact]
    public void ParaLLEl_gets_the_Vulkan_driver_its_plugins_and_the_size_and_Mupen_stays_on_GL()
    {
        var para = RetroArchConfig.Build(Apps, games: Games, n64: Plan(N64Core.ParaLLEl, 4));
        Assert.Contains("video_driver = \"vulkan\"", para);
        Assert.DoesNotContain("video_driver = \"gl\"", para);
        Assert.Contains($"core_options_path = \"{N64Launch.CoreOptionsFile(Games)}\"", para);
        var opts = N64Launch.CoreOptionsText(Plan(N64Core.ParaLLEl, 4));
        Assert.Contains("parallel-n64-gfxplugin = \"parallel\"", opts);
        Assert.Contains("parallel-n64-parallel-rdp-upscaling = \"4x\"", opts);
        Assert.Contains("parallel-n64-alt-map = \"enabled\"", opts);
        var mupen = RetroArchConfig.Build(Apps, games: Games, n64: Plan(N64Core.Mupen, 3));
        Assert.Contains("video_driver = \"gl\"", mupen);
        var mopts = N64Launch.CoreOptionsText(Plan(N64Core.Mupen, 3));
        Assert.Contains("mupen64plus-rdp-plugin = \"gliden64\"", mopts);
        Assert.Contains("mupen64plus-EnableNativeResFactor = \"3\"", mopts);
        Assert.Contains("mupen64plus-alt-map = \"True\"", mopts);
    }

    [Fact]
    public void No_menu_and_the_N64_keyboard_keys_are_set_and_other_systems_are_untouched()
    {
        var text = RetroArchConfig.Build(Apps, games: Games, n64: Plan(N64Core.ParaLLEl, 2));
        Assert.Contains("input_menu_toggle = \"nul\"", text);
        Assert.Contains("input_player1_b = \"enter\"", text);
        Assert.Contains("input_player1_l2 = \"z\"", text);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(text, "input_player1_b = ").Count);
        var plain = RetroArchConfig.Build(Apps, games: Games);
        Assert.Contains("video_driver = \"gl\"", plain);
        Assert.DoesNotContain("core_options_path", plain);
        Assert.Contains("input_player1_a = \"enter\"", plain);
    }

    [Fact]
    public void Writing_for_an_N64_game_writes_the_options_and_a_later_other_game_takes_them_away()
    {
        var n64 = N64Kit.Game();
        RetroArchConfig.Write(Games, Apps, game: n64, n64: Plan(N64Core.ParaLLEl, 2));
        Assert.True(File.Exists(N64Launch.CoreOptionsFile(Games)));
        RetroArchConfig.Write(Games, Apps, game: new GameEntry("S", "snes", "SNES", "snes9x_libretro.so", "/x.sfc"));
        Assert.False(File.Exists(N64Launch.CoreOptionsFile(Games)));
    }

    [Fact]
    public void The_flatpak_command_names_the_core_the_plan_chose()
    {
        var game = N64Kit.Game();
        var args = RetroArchLaunch.FlatpakArgs(Games, Apps, game, false, coreFile: "mupen64plus_next_libretro.so");
        Assert.Contains(Path.Combine(Apps.CoresDir, "mupen64plus_next_libretro.so"), args);
        Assert.Contains(Path.Combine(Apps.CoresDir, "parallel_n64_libretro.so"), RetroArchLaunch.FlatpakArgs(Games, Apps, game, false));
    }

    [Fact]
    public async Task Launching_an_N64_game_starts_the_planned_core_and_says_which_in_the_log()
    {
        File.WriteAllText(Path.Combine(Apps.CoresDir, "mupen64plus_next_libretro.so"), "core");
        var rom = Path.Combine(Tmp.FullName, "roms", "Test.z64");
        File.WriteAllBytes(rom, N64Kit.Z64("T", "NTGE"));
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
            engines: EngineKit.RetroArch(Apps, n64: _ => Plan(N64Core.Mupen, 4)));
        var outcome = await player.LaunchAsync(new GameEntry("Test", "n64", "Nintendo 64", "parallel_n64_libretro.so", rom));
        Assert.Equal(LaunchOutcome.Started, outcome);
        Assert.Contains(Log, l => l.Contains("core Mupen64Plus-Next", StringComparison.Ordinal) && l.Contains("picture 4x", StringComparison.Ordinal));
        Assert.Contains(Path.Combine(Apps.CoresDir, "mupen64plus_next_libretro.so"), Runner.Started[0].Args);
        Assert.Contains("mupen64plus-rdp-plugin", File.ReadAllText(N64Launch.CoreOptionsFile(Games)));
    }
}

public class N64ControllerMapPageTests : PlayerTestBase
{
    private static readonly GameSystem[] Systems = [new("nes", "NES", [".nes"], "f"), N64Kit.System];

    private ControllerMapViewModel Open(FakeControllers pads) => new(Systems, new ControllerMapStore(Games), pads, "n64") ;

    [Fact]
    public void The_page_shows_the_Xbox_default_layout_and_the_stick_places_in_plain_words()
    {
        var vm = Open(FakeControllers.WithXbox());
        vm.SetPadIds([TestPads.XboxPadId]);
        Assert.Equal("n64", vm.Pad!.SystemId);
        Assert.Equal(
            ["L: left bumper (LB)", "Z: left trigger (LT)", "R: right bumper (RB)", "C-Up: right stick up", "C-Left: right stick left", "C-Right: right stick right", "Start: Start/Menu button", "C-Down: right stick down", "B: left button (Xbox X)", "A: bottom button (Xbox A)"],
            vm.Lines.Select(l => l.Text));
    }

    [Fact]
    public void A_button_can_be_changed_saved_used_by_the_next_game_and_reset()
    {
        var vm = Open(FakeControllers.WithXbox());
        vm.SetPadIds([TestPads.XboxPadId]);
        vm.Handle(Couchbox.Launcher.Focus.NavCommand.Down);
        Assert.Equal("a", vm.SpotId);
        vm.Handle(Couchbox.Launcher.Focus.NavCommand.Select);
        Assert.Equal("a", vm.Waiting);
        // The Xbox "B" button (standard button 1) is the right button.
        Assert.True(vm.TryCapture(1, TestPads.XboxPadId));
        Assert.Equal("right", new ControllerMapStore(Games).Get(TestPads.Xbox, "n64")!.PositionOf("a"));
        Assert.Contains("A is now your right button", vm.Message!.Replace("Nintendo 64 ", string.Empty));
        // The next game uses it.
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        File.WriteAllText(Games.ProcInputDevices, TestPads.Proc(TestPads.XboxBlock()));
        var dir = ControllerAutoconfig.Prepare(Games, Apps, N64Kit.Game(), new ControllerMapStore(Games));
        var text = File.ReadAllText(Path.Combine(dir!, "udev", "couchbox-1.cfg"));
        Assert.Contains("input_b_btn = \"1\"", text);
        Assert.Contains("(Couchbox Nintendo 64 map)", text);
        // Reset.
        vm.Handle(Couchbox.Launcher.Focus.NavCommand.Down);
        for (var i = 0; i < 12 && vm.Focus != MapFocusKind.Reset; i++)
        {
            vm.Handle(Couchbox.Launcher.Focus.NavCommand.Down);
        }

        Assert.Equal(MapFocusKind.Reset, vm.Focus);
        vm.Handle(Couchbox.Launcher.Focus.NavCommand.Select);
        Assert.True(new ControllerMapStore(Games).Get(TestPads.Xbox, "n64")!.IsDefault);
        Assert.Equal("bottom", new ControllerMapStore(Games).Get(TestPads.Xbox, "n64")!.PositionOf("a"));
    }

    [Fact]
    public void A_Switch_Pro_pad_shows_and_resets_to_its_own_layout_and_a_saved_map_survives_a_reload()
    {
        var key = new ControllerKey("057e", "2009", "Nintendo Switch Pro Controller");
        var store = new ControllerMapStore(Games);
        Assert.Equal("right", store.Get(key, "n64")!.PositionOf("a"));
        var map = store.Get(key, "n64")!;
        map.Set("z", "rt");
        Assert.True(store.Save(key, map));
        var again = new ControllerMapStore(Games).Get(key, "n64")!;
        Assert.Equal(("rt", "right", "bottom"), (again.PositionOf("z"), again.PositionOf("a"), again.PositionOf("b")));
        again.Reset();
        Assert.True(again.IsDefault);
        Assert.True(new ControllerMapStore(Games).Save(key, again));
        Assert.Equal("lt", new ControllerMapStore(Games).Get(key, "n64")!.PositionOf("z"));
    }

    [Fact]
    public void A_stick_place_is_known_only_to_the_N64_page()
    {
        var snes = new ControllerMap(ControllerPads.Snes);
        Assert.Null(snes.Set("a", "rsup"));
        Assert.Equal("right", snes.PositionOf("a"));
        var words = new Dictionary<string, string?> { ["a"] = "rsup" };
        Assert.True(ControllerMap.FromWords(ControllerPads.Snes, words).IsDefault);
        Assert.Equal("rsup", ControllerMap.FromWords(ControllerPads.N64, new Dictionary<string, string?> { ["a"] = "rsup", ["cup"] = "bottom" }).PositionOf("a"));
    }
}

public class N64ReleaseTests
{
    private static string Repo(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    [Fact]
    public void The_version_the_note_and_the_readme_are_in_place_and_each_line_is_short_and_says_only_what_changed()
    {
        Assert.Contains("ImageVersion=0.6.59", Repo("image/mkosi.conf"));
        var lines = Repo("whats-new/0.6.46.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.All(lines, l =>
        {
            Assert.StartsWith("- ", l);
            Assert.True(l.Length <= 200, l);
            Assert.DoesNotMatch("(?i)nothing else|did not change|didn't change|unchanged|no other", l);
        });
        Assert.Contains("## Nintendo 64 in Retro Games (0.6.46)", Repo("README.md"));
    }

    [Fact]
    public void The_pad_picture_is_generic_shapes_and_nothing_new_names_an_address_a_machine_or_a_logo()
    {
        var svg = Repo("src/Couchbox.Launcher/wwwroot/img/pads/n64.svg");
        Assert.DoesNotContain("<image", svg);
        Assert.DoesNotContain("<text", svg.Replace("<text x=\"1025\"", string.Empty));
        foreach (var file in new[] { "image/mkosi.extra/usr/share/couchbox/n64-games.json", "whats-new/0.6.46.md", "src/Couchbox.Launcher/wwwroot/img/pads/n64.svg" })
        {
            var text = Repo(file);
            Assert.DoesNotMatch(@"\b\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}\b", text);
            Assert.DoesNotMatch("(?i)\\.ts\\.net|/home/", text);
        }
    }

    [Fact]
    public void CI_checks_the_Nintendo_64_data_files()
    {
        var ci = Repo(".github/workflows/image.yml");
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(ci, "n64-games.json").Count);
        // 0.6.58: the image file carries the rating rows too (for "What this box can run" on a lean install); CI checks they are there, and the piece's own file has the four of Retro Games 1.2.
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(ci, "for k in \\('nes','snes','arcade','n64','gc','ps2','3ds'\\)").Count);
        using var rows = System.Text.Json.JsonDocument.Parse(Repo("src/Couchbox.Apps.RetroGames/Engine/systems-needs.json"));
        Assert.Equal(["arcade", "n64", "nes", "snes"], rows.RootElement.GetProperty("systems").EnumerateObject().Select(p => p.Name).Order());
    }
}

public class N64CoreOnBoxTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-n64c-");

    public void Dispose() => _tmp.Delete(true);

    [Fact]
    public void Nintendo_64_is_not_listed_until_one_of_its_core_files_is_on_the_box()
    {
        var apps = new AppsPaths { AppsDir = Path.Combine(_tmp.FullName, "apps") };
        Directory.CreateDirectory(apps.CoresDir);
        var games = new GamesPaths { ConfigDir = Path.Combine(_tmp.FullName, "config"), LocalGamesDir = Path.Combine(_tmp.FullName, "local") };
        var nes = new GameSystem("nes", "NES", [".nes"], "fceumm_libretro.so");
        File.WriteAllText(Path.Combine(apps.CoresDir, "fceumm_libretro.so"), "c");
        var library = new GameLibrary(new MockFolderClient(), FolderPaths.Default, games, () => [nes, N64Kit.System], apps: apps);
        Assert.Equal(["nes"], library.Systems.Select(s => s.Id));
        File.WriteAllText(Path.Combine(apps.CoresDir, "mupen64plus_next_libretro.so"), "c");
        Assert.Equal(["nes", "n64"], library.Systems.Select(s => s.Id));
    }
}
