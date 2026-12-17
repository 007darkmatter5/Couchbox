using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.40: the controller that started a game is player 1 (RetroArch's own device reservation), and the service that remembers it.</summary>
public class LastPadTests
{
    private const string Mini = "Xbox Wireless Controller (Vendor: 045e Product: 0b4f)";
    private const string F310 = "Logitech Gamepad F310 (STANDARD GAMEPAD Vendor: 046d Product: c21d)";

    [Fact]
    public void It_records_the_last_id_and_ignores_empty_ones()
    {
        var last = new LastPad();
        Assert.Null(last.Id);
        Assert.Null(last.PlayerOne);
        last.Note(Mini);
        last.Note(F310);
        Assert.Equal(F310, last.Id);
        last.Note(null);
        last.Note("");
        last.Note("   ");
        Assert.Equal(F310, last.Id);
        Assert.Equal("046d:c21d", last.PlayerOne!.Ids);
    }

    [Fact]
    public async Task It_is_safe_to_use_from_many_threads()
    {
        var last = new LastPad();
        var ids = new[] { Mini, F310, TestPads.XboxPadId };
        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 2000; i++)
            {
                last.Note(ids[(t + i) % 3]);
                Assert.Contains(last.Id, ids);
                Assert.NotNull(last.PlayerOne);
            }
        })));
    }

    [Theory]
    [InlineData("Xbox Wireless Controller (Vendor: 045e Product: 0b4f)", "045e:0b4f", "Xbox Wireless Controller", "045e:0b4f Xbox Wireless Controller")]
    [InlineData("Logitech Gamepad F310 (STANDARD GAMEPAD Vendor: 046d Product: c21d)", "046d:c21d", "Logitech Gamepad F310", "046d:c21d Logitech Gamepad F310")]
    [InlineData("Microsoft X-Box 360 pad (STANDARD GAMEPAD Vendor: 045e Product: 028e)", "045e:028e", "Microsoft X-Box 360 pad", "045e:028e Microsoft X-Box 360 pad")]
    [InlineData("Xbox Wireless Controller (Vendor: 045E Product: 0B4F)", "045e:0b4f", "Xbox Wireless Controller", "045e:0b4f Xbox Wireless Controller")]
    public void The_ids_come_from_the_browsers_gamepad_id(string id, string ids, string name, string reserved)
    {
        var pad = PlayerOnePad.From(id)!;
        Assert.Equal(ids, pad.Ids);
        Assert.Equal(name, pad.Name);
        Assert.Equal(reserved, pad.ReservedDevice);
        Assert.Equal(ids, pad.Describe);
    }

    [Fact]
    public void An_id_without_ids_is_the_name_only_and_one_that_is_not_safe_gives_nothing()
    {
        var named = PlayerOnePad.From("Some Pad")!;
        Assert.Null(named.Ids);
        Assert.Equal("Some Pad", named.ReservedDevice);
        Assert.Equal("name only", named.Describe);

        Assert.Null(PlayerOnePad.From(null));
        Assert.Null(PlayerOnePad.From(""));
        Assert.Null(PlayerOnePad.From("Bad \"Pad\""));
        Assert.Null(PlayerOnePad.From("Bad\\Pad"));
        Assert.Null(PlayerOnePad.From("Bad\nPad"));
        Assert.Null(PlayerOnePad.From(new string('x', 81)));
        // Ids that are not four hex digits are no ids; such an id has a "Vendor:" in it, so it is not a name either.
        Assert.Null(PlayerOnePad.From("Pad (Vendor: 45e Product: 0b4f)"));
        Assert.Null(PlayerOnePad.From("Pad (Vendor: zzzz Product: 0b4f)"));
    }

    [Fact]
    public void Good_ids_with_an_unsafe_name_still_reserve_by_the_ids_alone()
    {
        var pad = PlayerOnePad.From("Bad \"Pad\" (Vendor: 045e Product: 0b4f)")!;
        Assert.Equal("045e:0b4f", pad.ReservedDevice);
        Assert.Null(pad.Name);
    }
}

public class PlayerOneConfigTests
{
    private const string Key = "input_player1_device_reservation_type";

    private static readonly string[] Keyboard =
    [
        "input_player1_up = \"up\"", "input_player1_down = \"down\"", "input_player1_left = \"left\"", "input_player1_right = \"right\"",
        "input_player1_a = \"enter\"", "input_player1_b = \"backspace\"", "input_player1_y = \"a\"", "input_player1_x = \"s\"",
        "input_player1_start = \"space\"", "input_player1_select = \"tab\"", "input_player1_l = \"q\"", "input_player1_r = \"w\"",
    ];

    [Theory]
    [InlineData(XboxWirelessControllerTests.MiniPadId, "045e:0b4f Xbox Wireless Controller")]
    [InlineData(TestPads.F310PadId, "046d:c21d Logitech Gamepad F310")]
    [InlineData(TestPads.XboxPadId, "045e:028e Microsoft X-Box 360 pad")]
    public void A_known_pad_is_written_as_the_preferred_device_for_player_1_and_the_keyboard_keys_stay(string padId, string reserved)
    {
        var text = RetroArchConfig.Build(new AppsPaths(), playerOne: PlayerOnePad.From(padId));
        Assert.Contains(Key + " = \"1\"\n", text);
        Assert.Contains("input_player1_reserved_device = \"" + reserved + "\"\n", text);
        foreach (var line in Keyboard)
        {
            Assert.Contains(line + "\n", text);
        }

        // Nothing else moves: with the two lines taken out, the file is the one without a pad.
        var rest = text.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(l => !l.StartsWith("input_player1_device_reservation_type") && !l.StartsWith("input_player1_reserved_device"));
        Assert.Equal(RetroArchConfig.Build(new AppsPaths()), string.Concat(rest.Select(l => l + "\n")));
    }

    [Fact]
    public void No_pad_known_writes_neither_key_and_the_text_is_what_it_was()
    {
        var text = RetroArchConfig.Build(new AppsPaths());
        Assert.DoesNotContain("reservation_type", text);
        Assert.DoesNotContain("reserved_device", text);
        Assert.Equal(text, RetroArchConfig.Build(new AppsPaths(), playerOne: null));
        Assert.Equal(text, RetroArchConfig.Build(new AppsPaths(), playerOne: PlayerOnePad.From("Bad \"Pad\"")));
    }

    [Fact]
    public void The_name_only_path_writes_the_exact_name()
    {
        var text = RetroArchConfig.Build(new AppsPaths(), playerOne: PlayerOnePad.From("Some Pad"));
        Assert.Contains(Key + " = \"1\"\ninput_player1_reserved_device = \"Some Pad\"\n", text);
    }
}

/// <summary>
/// RetroArch 1.22.2's port assignment for the udev joypad driver, as far as it matters here, and the files Couchbox writes.
/// </summary>
internal static class RetroArchModel
{
    public sealed record Pad(ControllerKey Key, string Sysfs, int Event);

    private const string Keys = "7cdb000000000000 0 0 0 0";

    public static string Block(string name, string vendor, string product, string handlers, string keys, int bus, string sysfs) =>
        TestPads.Block(name, vendor, product, handlers, keys, bus).Replace("S: Sysfs=/devices/fake", "S: Sysfs=" + sysfs);

    public const string UsbPath = "/devices/pci0000:00/0000:00:14.0/usb1/1-{0}/1-{0}:1.0/input/input{1}";

    public const string UhidPath = "/devices/virtual/misc/uhid/0005:045E:0B4F.0003/input/input{0}";

    public static string F310(int ev, int usbPort = 1) =>
        Block("Logitech Gamepad F310", "046d", "c21d", $"event{ev} js0", Keys, 3, string.Format(UsbPath, usbPort, ev));

    public static string Mini(int ev, bool onUsbPort = false, int usbPort = 1) =>
        Block("Xbox Wireless Controller", "045e", "0b4f", $"event{ev} js1", Keys, 5, onUsbPort ? string.Format(UsbPath, usbPort, ev) : string.Format(UhidPath, ev));

    /// <summary>The second input node the same Bluetooth pad has: no joystick keys and no js handler. It is not a game controller.</summary>
    public static string MiniExtraNode(int ev) =>
        Block("Xbox Wireless Controller", "045e", "0b4f", $"kbd event{ev}", "10000000000000 0", 5, string.Format(UhidPath, ev + 100));

    public const string Plain =
        "I: Bus=0011 Vendor=0001 Product=0001 Version=ab41\nN: Name=\"AT Translated Set 2 keyboard\"\nP: Phys=isa0060/serio0/input0\nS: Sysfs=/devices/platform/i8042/serio0/input/input1\nU: Uniq=\nH: Handlers=sysrq kbd event0 leds\nB: PROP=0\nB: EV=120013\nB: KEY=402000000 3803078f800d001 feffffdfffefffff fffffffffffffffe\n\n"
        + "I: Bus=0003 Vendor=0627 Product=0001 Version=0001\nN: Name=\"Generic USB Mouse\"\nP: Phys=usb-0000:00:14.0-3/input0\nS: Sysfs=/devices/pci0000:00/0000:00:14.0/usb1/1-3/1-3:1.0/input/input4\nU: Uniq=\nH: Handlers=mouse0 event4\nB: PROP=0\nB: EV=17\nB: KEY=70000 0 0 0 0\nB: REL=103\n\n";

    /// <summary>The pads the udev driver finds, in the order udev lists them (by sysfs path); one entry per device.</summary>
    public static List<Pad> Enumerate(string proc)
    {
        var pads = new List<Pad>();
        foreach (var block in proc.Replace("\r", string.Empty).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            // The same filter the launcher uses: a key in the joystick or gamepad ranges, and an event node.
            if (ControllerDevices.Parse(block + "\n\n").SingleOrDefault() is not { } found)
            {
                continue;
            }

            var sysfs = Regex.Match(block, @"^S: Sysfs=(.+)$", RegexOptions.Multiline).Groups[1].Value;
            pads.Add(new Pad(found.Key, sysfs, found.Event));
        }

        return [.. pads.OrderBy(p => p.Sysfs, StringComparer.Ordinal)];
    }

    public static Dictionary<string, string> ReadConfig(string text) =>
        text.Split('\n').Select(l => Regex.Match(l, "^([a-z0-9_]+) = \"(.*)\"$")).Where(m => m.Success).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

    public static bool Reserved(string? type, string? device, ControllerKey key)
    {
        if (type is null or "0" || string.IsNullOrEmpty(device))
        {
            return false;
        }

        // tasks/task_autodetect.c: sscanf(reserved_device, "%04x:%04x ", &vid, &pid) == 2 compares the ids, else the name is compared.
        var m = Regex.Match(device, @"^([0-9a-fA-F]{1,4}):([0-9a-fA-F]{1,4})(?:\s|$)");
        return m.Success
            ? Convert.ToInt32(m.Groups[1].Value, 16) == key.VendorNumber && Convert.ToInt32(m.Groups[2].Value, 16) == key.ProductNumber
            : device == key.Name;
    }

    /// <summary>
    /// The pads by port: each pad takes the first free port as it is found (input/drivers_joypad/udev_joypad.c), then
    /// reallocate_port_if_needed (tasks/task_autodetect.c) moves a pad that the configuration reserves or prefers for player 1
    /// into port 1 and the pad that was there to the port it came from. (Modelled for PREFERRED, the only type Couchbox writes.)
    /// </summary>
    public static List<Pad> Ports(IReadOnlyList<Pad> pads, IReadOnlyDictionary<string, string> config, List<string>? log = null)
    {
        config.TryGetValue("input_player1_device_reservation_type", out var type);
        config.TryGetValue("input_player1_reserved_device", out var device);
        var ports = new List<Pad>();
        foreach (var pad in pads)
        {
            ports.Add(pad);
            var port = ports.Count - 1;
            if (port > 0 && Reserved(type, device, pad.Key) && !Reserved(type, device, ports[0].Key))
            {
                (ports[0], ports[port]) = (ports[port], ports[0]);
                log?.Add($"[Autoconf] Device \"{pad.Key.Name}\" ({pad.Key.Vendor}:{pad.Key.Product}) is reserved for player 1, updating.");
            }
        }

        return ports;
    }

    /// <summary>The profile RetroArch takes for a pad from the folder Couchbox gave it (symlinks to the stock folder followed), or null.</summary>
    public static (string File, StockProfile Profile)? ProfileFor(ControllerKey key, string autoconfigDir, AppsPaths apps)
    {
        // No folder of ours (no map and no built-in profile): RetroArch reads its own stock folder.
        var udev = autoconfigDir == ControllerAutoconfig.StockDirInApp ? apps.StockAutoconfigDir : Path.Combine(autoconfigDir, "udev");
        var found = new List<StockProfile>();
        foreach (var path in Directory.EnumerateFiles(udev, "*.cfg", SearchOption.AllDirectories))
        {
            var target = new FileInfo(path).LinkTarget;
            var real = target is null ? path : Path.Combine(apps.StockAutoconfigDir, target[(ControllerAutoconfig.StockDirInApp + "/udev/").Length..]);
            if (!File.Exists(real))
            {
                continue;
            }

            var name = Path.GetRelativePath(udev, path);
            found.Add(new StockProfile(name, File.ReadAllText(real)) { BuiltIn = name.StartsWith("Couchbox ", StringComparison.Ordinal) });
        }

        found.Sort((a, b) => string.CompareOrdinal(a.File, b.File));
        return StockProfiles.Best(found, key) is { } best ? (best.File, best) : null;
    }

    /// <summary>The RetroPad buttons (input_X_btn) a pad's physical button number feeds in a profile.</summary>
    public static List<string> ButtonsFor(StockProfile profile, int button) =>
        ControllerPads.RetroNames.Where(n => profile.Values.TryGetValue("input_" + n + "_btn", out var v) && v == button.ToString()).ToList();
}

public class PlayerOnePortTests : PlayerTestBase, IDisposable
{
    private static readonly ControllerKey Mini = XboxWirelessControllerTests.Mini;
    private const string BuiltInFile = "Couchbox Xbox Wireless Controller 045e-0b4f.cfg";

    private readonly LastPad _last = new();
    private readonly ControllerMapStore _store;
    private readonly GamePlayer _player;

    public PlayerOnePortTests()
    {
        File.WriteAllText(Path.Combine(Apps.CoresDir, "mame2010_libretro.so"), "core");
        TestPads.WriteStock(Apps, TestPads.StandardStock);
        _store = new ControllerMapStore(Games);
        _player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true, engines: EngineKit.RetroArch(Apps, _store), lastPad: _last);
    }

    private GameEntry Game(string system) => system switch
    {
        "nes" => Rom,
        "snes" => new("Zelda", "snes", "SNES", "snes9x_libretro.so", Path.Combine(Tmp.FullName, "roms", "Secret Title (USA).nes")),
        _ => new("Altered Beast", "arcade", "Arcade", "mame2010_libretro.so", ArcadeKit.Set(Path.Combine(Tmp.FullName, "roms", "mame"), "altbeast")),
    };

    private void Connect(params string[] blocks) => File.WriteAllText(Games.ProcInputDevices, RetroArchModel.Plain + string.Concat(blocks));

    private async Task<(Dictionary<string, string> Config, List<string> Log)> Play(string system)
    {
        Log.Clear();
        Assert.Equal(LaunchOutcome.Started, await _player.LaunchAsync(Game(system)));
        var config = RetroArchModel.ReadConfig(File.ReadAllText(Games.ConfigFile));
        await _player.EndAsync();
        await Until(() => !_player.IsPlaying);
        Time.Advance(GamePlayer.IgnoreAfter + TimeSpan.FromSeconds(1));
        return (config, [.. Log]);
    }

    private (string File, StockProfile Profile) Profile(ControllerKey key, Dictionary<string, string> config)
    {
        var dir = config["joypad_autoconfig_dir"];
        return RetroArchModel.ProfileFor(key, dir, Apps) ?? throw new Xunit.Sdk.XunitException("no profile for " + key.Name);
    }

    public new void Dispose()
    {
        _player.Dispose();
        base.Dispose();
    }

    // ---- what is written ----

    [Theory]
    [InlineData("nes", XboxWirelessControllerTests.MiniPadId, "045e:0b4f Xbox Wireless Controller")]
    [InlineData("snes", XboxWirelessControllerTests.MiniPadId, "045e:0b4f Xbox Wireless Controller")]
    [InlineData("arcade", XboxWirelessControllerTests.MiniPadId, "045e:0b4f Xbox Wireless Controller")]
    [InlineData("nes", TestPads.F310PadId, "046d:c21d Logitech Gamepad F310")]
    [InlineData("snes", TestPads.F310PadId, "046d:c21d Logitech Gamepad F310")]
    [InlineData("arcade", TestPads.F310PadId, "046d:c21d Logitech Gamepad F310")]
    [InlineData("nes", TestPads.XboxPadId, "045e:028e Microsoft X-Box 360 pad")]
    [InlineData("snes", TestPads.XboxPadId, "045e:028e Microsoft X-Box 360 pad")]
    [InlineData("arcade", TestPads.XboxPadId, "045e:028e Microsoft X-Box 360 pad")]
    public async Task The_pad_that_started_the_game_is_the_preferred_device_for_player_1(string system, string padId, string reserved)
    {
        Connect(RetroArchModel.F310(5), RetroArchModel.Mini(12));
        _last.Note(padId);
        var (config, log) = await Play(system);
        Assert.Equal("1", config["input_player1_device_reservation_type"]);
        Assert.StartsWith(reserved[..10], config["input_player1_reserved_device"]);
        Assert.Equal(reserved, config["input_player1_reserved_device"]);
        Assert.Equal("enter", config["input_player1_a"]);
        Assert.Equal("up", config["input_player1_up"]);
        Assert.Contains($"couchbox-games: player 1 is the controller that started the game ({reserved[..9]})", log);
    }

    [Fact]
    public async Task With_no_pad_pressed_yet_nothing_is_written_and_the_log_says_so()
    {
        Connect(RetroArchModel.F310(5), RetroArchModel.Mini(12));
        var (config, log) = await Play("snes");
        Assert.DoesNotContain("input_player1_device_reservation_type", config.Keys);
        Assert.DoesNotContain("input_player1_reserved_device", config.Keys);
        Assert.Contains("couchbox-games: no controller pressed yet; RetroArch picks player 1", log);
        Assert.DoesNotContain(log, l => l.Contains("player 1 is the controller"));
    }

    [Fact]
    public async Task A_pad_id_that_is_not_safe_writes_nothing_and_the_log_says_so()
    {
        _last.Note("Bad \"Pad\"");
        var (config, log) = await Play("nes");
        Assert.DoesNotContain("input_player1_reserved_device", config.Keys);
        Assert.Contains("couchbox-games: the last controller could not be identified; RetroArch picks player 1", log);
    }

    [Fact]
    public async Task The_latest_press_wins_for_the_next_game()
    {
        _last.Note(XboxWirelessControllerTests.MiniPadId);
        Assert.StartsWith("045e:0b4f", (await Play("nes")).Config["input_player1_reserved_device"]);
        _last.Note(TestPads.F310PadId);
        Assert.StartsWith("046d:c21d", (await Play("nes")).Config["input_player1_reserved_device"]);
    }

    // ---- what RetroArch does with it (the bug: the pad in hand was player 2) ----

    /// <summary>The two-pad box: the F310 on USB (pci path) is found before the Bluetooth pad (virtual/uhid path), whatever order /proc lists them in.</summary>
    private static string[] RealBox() => [RetroArchModel.MiniExtraNode(13), RetroArchModel.Mini(12), RetroArchModel.F310(5)];

    /// <summary>The same two pads with the Bluetooth pad on a USB port that sorts first.</summary>
    private static string[] MiniFirstBox() => [RetroArchModel.F310(5, usbPort: 2), RetroArchModel.Mini(12, onUsbPort: true, usbPort: 1)];

    [Theory]
    [InlineData("nes")]
    [InlineData("snes")]
    [InlineData("arcade")]
    public async Task The_mini_pad_in_hand_is_player_1_with_its_own_profile_and_the_old_way_made_it_player_2(string system)
    {
        Connect(RealBox());
        var pads = RetroArchModel.Enumerate(File.ReadAllText(Games.ProcInputDevices));
        // The non-joystick node is not a pad; the F310 is listed first (pci before virtual), the Mini second.
        Assert.Equal([TestPads.F310, Mini], pads.Select(p => p.Key));

        // Before 0.6.40: no reservation, first come first served. The Mini is player 2: its buttons did nothing in a one-player game.
        var old = RetroArchModel.Ports(pads, new Dictionary<string, string>());
        Assert.Equal([TestPads.F310, Mini], old.Select(p => p.Key));

        _last.Note(XboxWirelessControllerTests.MiniPadId);
        var (config, _) = await Play(system);
        var log = new List<string>();
        var ports = RetroArchModel.Ports(pads, config, log);
        Assert.Equal([Mini, TestPads.F310], ports.Select(p => p.Key));
        Assert.Contains("[Autoconf] Device \"Xbox Wireless Controller\" (045e:0b4f) is reserved for player 1, updating.", log);

        var (file, one) = Profile(ports[0].Key, config);
        Assert.Equal(BuiltInFile, file);
        // A press of the pad's A (button 0) is RetroPad B: the face button that does something in NES and SNES.
        Assert.Equal(["b"], RetroArchModel.ButtonsFor(one, 0));
        Assert.Equal("0", one.Values["input_b_btn"]);
        Assert.Equal("h0up", one.Values["input_up_btn"]);

        // Player 2 is the F310 with its own stock profile, untouched.
        var (file2, two) = Profile(ports[1].Key, config);
        Assert.Equal("Logitech Gamepad F310.cfg", file2);
        Assert.Equal(["b"], RetroArchModel.ButtonsFor(two, 0));
    }

    [Fact]
    public async Task A_pad_in_hand_that_is_already_first_stays_player_1()
    {
        Connect(RealBox());
        var pads = RetroArchModel.Enumerate(File.ReadAllText(Games.ProcInputDevices));
        _last.Note(TestPads.F310PadId);
        var (config, _) = await Play("snes");
        var ports = RetroArchModel.Ports(pads, config);
        Assert.Equal([TestPads.F310, Mini], ports.Select(p => p.Key));
        Assert.Equal("Logitech Gamepad F310.cfg", Profile(ports[0].Key, config).File);
        Assert.Equal(BuiltInFile, Profile(ports[1].Key, config).File);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whichever_pad_the_kernel_lists_first_the_pad_in_hand_is_player_1(bool miniInHand)
    {
        Connect(MiniFirstBox());
        var pads = RetroArchModel.Enumerate(File.ReadAllText(Games.ProcInputDevices));
        // Listed in /proc with the F310 first, but the Mini's sysfs path sorts first.
        Assert.Equal([Mini, TestPads.F310], pads.Select(p => p.Key));
        Assert.Equal([Mini, TestPads.F310], RetroArchModel.Ports(pads, new Dictionary<string, string>()).Select(p => p.Key));

        _last.Note(miniInHand ? XboxWirelessControllerTests.MiniPadId : TestPads.F310PadId);
        var (config, _) = await Play("nes");
        var ports = RetroArchModel.Ports(pads, config);
        Assert.Equal(miniInHand ? Mini : TestPads.F310, ports[0].Key);
        Assert.Equal(miniInHand ? BuiltInFile : "Logitech Gamepad F310.cfg", Profile(ports[0].Key, config).File);
        Assert.Equal(["b"], RetroArchModel.ButtonsFor(Profile(ports[0].Key, config).Profile, 0));
    }

    [Fact]
    public async Task The_F310_in_hand_with_the_mini_found_first_was_player_2_before_and_is_player_1_now()
    {
        Connect(MiniFirstBox());
        var pads = RetroArchModel.Enumerate(File.ReadAllText(Games.ProcInputDevices));
        Assert.Equal(TestPads.F310, RetroArchModel.Ports(pads, new Dictionary<string, string>())[1].Key);
        _last.Note(TestPads.F310PadId);
        var (config, _) = await Play("snes");
        Assert.Equal(TestPads.F310, RetroArchModel.Ports(pads, config)[0].Key);
    }

    [Fact]
    public async Task A_single_pad_is_player_1_with_or_without_the_reservation_and_a_pad_that_is_off_blocks_nothing()
    {
        Connect(RetroArchModel.F310(5));
        var pads = RetroArchModel.Enumerate(File.ReadAllText(Games.ProcInputDevices));
        Assert.Equal([TestPads.F310], RetroArchModel.Ports(pads, new Dictionary<string, string>()).Select(p => p.Key));
        _last.Note(TestPads.F310PadId);
        var (config, _) = await Play("nes");
        Assert.Equal([TestPads.F310], RetroArchModel.Ports(pads, config).Select(p => p.Key));
        Assert.Equal("Logitech Gamepad F310.cfg", Profile(TestPads.F310, config).File);

        // The Mini was in hand, then switched off: preferred, so the F310 stays player 1.
        _last.Note(XboxWirelessControllerTests.MiniPadId);
        var (off, _) = await Play("nes");
        Assert.Equal("1", off["input_player1_device_reservation_type"]);
        Assert.Equal([TestPads.F310], RetroArchModel.Ports(pads, off).Select(p => p.Key));
    }

    [Fact]
    public async Task Two_identical_pads_both_keep_a_port_and_the_same_profile()
    {
        Connect(RetroArchModel.F310(5, usbPort: 1), RetroArchModel.F310(7, usbPort: 2));
        var pads = RetroArchModel.Enumerate(File.ReadAllText(Games.ProcInputDevices));
        Assert.Equal(2, pads.Count);
        _last.Note(TestPads.F310PadId);
        var (config, _) = await Play("snes");
        var ports = RetroArchModel.Ports(pads, config);
        Assert.Equal([TestPads.F310, TestPads.F310], ports.Select(p => p.Key));
        Assert.Equal(["5", "7"], ports.Select(p => p.Event.ToString()).Order());
        Assert.All(ports, p => Assert.Equal("Logitech Gamepad F310.cfg", Profile(p.Key, config).File));
    }

    // ---- the per-controller maps are per device, not per port ----

    [Fact]
    public async Task A_saved_snes_map_goes_with_the_mini_pad_into_port_1()
    {
        Connect(RealBox());
        var map = new ControllerMap(ControllerPads.Snes);
        map.Set("a", "bottom");
        _store.Save(Mini, map);
        var pads = RetroArchModel.Enumerate(File.ReadAllText(Games.ProcInputDevices));
        _last.Note(XboxWirelessControllerTests.MiniPadId);
        var (config, _) = await Play("snes");
        var ports = RetroArchModel.Ports(pads, config);
        Assert.Equal(Mini, ports[0].Key);
        var (file, one) = Profile(ports[0].Key, config);
        Assert.StartsWith("couchbox-", file);
        Assert.Contains("(Couchbox SNES map)", one.Values["input_device_display_name"]);
        Assert.Equal("Xbox Wireless Controller", one.Values["input_device"]);
        // Pad button 0 now presses SNES A, as the saved map says.
        Assert.Equal(["a"], RetroArchModel.ButtonsFor(one, 0));
        // The F310 has no map: its own standard profile, in port 2.
        var (file2, two) = Profile(ports[1].Key, config);
        Assert.StartsWith("couchbox-", file2);
        Assert.Contains("(Couchbox SNES standard)", two.Values["input_device_display_name"]);
        Assert.Equal(["b"], RetroArchModel.ButtonsFor(two, 0));
    }

    [Fact]
    public async Task A_saved_arcade_map_goes_with_the_mini_pad_into_port_1()
    {
        Connect(RealBox());
        var map = new ControllerMap(ControllerPads.Arcade);
        map.Set("b1", "right");
        _store.Save(Mini, map);
        var pads = RetroArchModel.Enumerate(File.ReadAllText(Games.ProcInputDevices));
        _last.Note(XboxWirelessControllerTests.MiniPadId);
        var (config, _) = await Play("arcade");
        var ports = RetroArchModel.Ports(pads, config);
        Assert.Equal(Mini, ports[0].Key);
        var (file, one) = Profile(ports[0].Key, config);
        Assert.StartsWith("couchbox-", file);
        Assert.Contains("(Couchbox Arcade map)", one.Values["input_device_display_name"]);
        // Button 1 now reads the right button; the bottom button (0) is Button 2 (RetroPad A before the core remap).
        Assert.Equal(["a"], RetroArchModel.ButtonsFor(one, 0));
    }

    [Fact]
    public async Task The_reservation_changes_nothing_in_the_profiles_written()
    {
        Connect(RealBox());
        var map = new ControllerMap(ControllerPads.Snes);
        map.Set("a", "bottom");
        _store.Save(Mini, map);
        Assert.Equal(LaunchOutcome.Started, await _player.LaunchAsync(Game("snes")));
        var before = Snapshot();
        await _player.EndAsync();
        await Until(() => !_player.IsPlaying);
        Time.Advance(GamePlayer.IgnoreAfter + TimeSpan.FromSeconds(1));
        _last.Note(XboxWirelessControllerTests.MiniPadId);
        Assert.Equal(LaunchOutcome.Started, await _player.LaunchAsync(Game("snes")));
        Assert.Equal(before, Snapshot());
    }

    private Dictionary<string, string> Snapshot() =>
        Directory.EnumerateFiles(Path.Combine(Games.RunDir, "autoconfig"), "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(Games.RunDir, f), f => new FileInfo(f).LinkTarget ?? File.ReadAllText(f));
}
