using Couchbox.Launcher.Apps;

namespace Couchbox.Tests;

/// <summary>Controllers, /proc text and RetroArch profile fixtures the per-controller map tests share.</summary>
internal static class TestPads
{
    public static readonly ControllerKey Xbox = new("045e", "028e", "Microsoft X-Box 360 pad");
    public static readonly ControllerKey F310 = new("046d", "c21d", "Logitech Gamepad F310");
    public static readonly ControllerKey BitDoUsb = new("2dc8", "3106", "8BitDo Pro 2");
    public static readonly ControllerKey BitDoBt = new("2dc8", "6006", "8BitDo Pro 2");

    public const string XboxPadId = "Microsoft X-Box 360 pad (STANDARD GAMEPAD Vendor: 045e Product: 028e)";
    public const string F310PadId = "Logitech Gamepad F310 (STANDARD GAMEPAD Vendor: 046d Product: c21d)";

    // KEY words (64 bits each, the highest first): BTN_SOUTH..BTN_THUMBR for the pads, BTN_LEFT..MIDDLE for a tablet.
    private const string PadKeys = "7cdb000000000000 0 0 0 0";

    public static string Block(string name, string vendor, string product, string handlers, string keys, int bus = 3) =>
        $"I: Bus={bus:D4} Vendor={vendor} Product={product} Version=0114\nN: Name=\"{name}\"\nP: Phys=usb-0000:00:14.0-1/input0\nS: Sysfs=/devices/fake\nU: Uniq=\nH: Handlers={handlers}\nB: PROP=0\nB: EV=20000b\nB: KEY={keys}\nB: ABS=3003f\n\n";

    public static string XboxBlock(int ev = 5) => Block("Microsoft X-Box 360 pad", "045e", "028e", $"event{ev} js0", PadKeys);

    public static string F310Block(int ev = 6) => Block("Logitech Gamepad F310", "046d", "c21d", $"event{ev} js1", PadKeys);

    public const string KeyboardBlock =
        "I: Bus=0011 Vendor=0001 Product=0001 Version=ab41\nN: Name=\"AT Translated Set 2 keyboard\"\nP: Phys=isa0060/serio0/input0\nH: Handlers=sysrq kbd event0 leds\nB: PROP=0\nB: EV=120013\nB: KEY=402000000 3803078f800d001 feffffdfffefffff fffffffffffffffe\nB: MSC=10\nB: LED=7\n\n";

    public const string TabletBlock =
        "I: Bus=0003 Vendor=0627 Product=0001 Version=0001\nN: Name=\"QEMU QEMU USB Tablet\"\nP: Phys=usb-0000:00:04.0-1/input0\nH: Handlers=mouse0 event3 js0\nB: PROP=0\nB: EV=1f\nB: KEY=70000 0 0 0 0\nB: REL=100\nB: ABS=3\nB: MSC=10\n\n";

    public const string PowerBlock =
        "I: Bus=0019 Vendor=0000 Product=0001 Version=0000\nN: Name=\"Power Button\"\nP: Phys=PNP0C0C/button/input0\nH: Handlers=kbd event1\nB: PROP=0\nB: EV=3\nB: KEY=10000000000000 0\n\n";

    // A Raspberry Pi's HDMI CEC remote input and a USB CEC adapter's: keys only, no game button.
    public const string CecBlock =
        "I: Bus=0000 Vendor=0000 Product=0000 Version=0000\nN: Name=\"vc4-hdmi-0\"\nP: Phys=vc4-hdmi-0/input0\nH: Handlers=kbd event2\nB: PROP=0\nB: EV=100003\nB: KEY=1000000000007 ff9f207ac14057ff febeffdfffefffff fffffffffffffffe\n\n"
        + "I: Bus=0003 Vendor=2548 Product=1002 Version=0100\nN: Name=\"RC for cec0\"\nP: Phys=cec0/input0\nH: Handlers=kbd event8\nB: PROP=0\nB: EV=3\nB: KEY=1000000000007 ff9f207ac14057ff febeffdfffefffff fffffffffffffffe\n\n";

    public static string Proc(params string[] blocks) => string.Concat(blocks);

    /// <summary>A stock RetroArch profile for an Xbox 360 pad the way the udev autoconfig has it (positional ids as ControllerPads says).</summary>
    public const string XboxStock =
        "input_driver = \"udev\"\ninput_device = \"Microsoft X-Box 360 pad\"\ninput_device_display_name = \"Xbox 360 Controller\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\n"
        + "input_b_btn = \"0\"\ninput_y_btn = \"2\"\ninput_select_btn = \"6\"\ninput_start_btn = \"7\"\ninput_up_btn = \"h0up\"\ninput_down_btn = \"h0down\"\ninput_left_btn = \"h0left\"\ninput_right_btn = \"h0right\"\n"
        + "input_a_btn = \"1\"\ninput_x_btn = \"3\"\ninput_l_btn = \"4\"\ninput_r_btn = \"5\"\ninput_l2_axis = \"+2\"\ninput_r2_axis = \"+5\"\ninput_l3_btn = \"9\"\ninput_r3_btn = \"10\"\n"
        + "input_l_x_plus_axis = \"+0\"\ninput_l_x_minus_axis = \"-0\"\ninput_menu_toggle_btn = \"8\"\n"
        + "input_b_btn_label = \"A\"\ninput_a_btn_label = \"B\"\n"
        + "input_device_alt1 = \"Xbox 360 Wired\"\ninput_vendor_id_alt1 = \"1118\"\ninput_product_id_alt1 = \"654\"\ninput_b_btn_alt1 = \"7\"\n";

    public static string F310Stock =>
        "input_driver = \"udev\"\ninput_device = \"Logitech Gamepad F310\"\ninput_vendor_id = \"1133\"\ninput_product_id = \"49693\"\n"
        + "input_b_btn = \"0\"\ninput_y_btn = \"2\"\ninput_select_btn = \"6\"\ninput_start_btn = \"7\"\ninput_a_btn = \"1\"\ninput_x_btn = \"3\"\ninput_l_btn = \"4\"\ninput_r_btn = \"5\"\n"
        + "input_l2_axis = \"+2\"\ninput_r2_axis = \"+5\"\n";

    /// <summary>A generic profile that fits the Xbox pad by its ids only (another name), as a family profile does.</summary>
    public const string GenericXboxStock =
        "input_driver = \"udev\"\ninput_device = \"Some Other Xbox Name\"\ninput_vendor_id = \"1118\"\ninput_product_id = \"654\"\ninput_b_btn = \"0\"\ninput_a_btn = \"1\"\n";

    public const string UnrelatedStock =
        "input_driver = \"udev\"\ninput_device = \"Totally Different Pad\"\ninput_vendor_id = \"1\"\ninput_product_id = \"2\"\ninput_b_btn = \"0\"\n";

    public static void WriteStock(AppsPaths apps, params (string File, string Text)[] files)
    {
        var dir = apps.StockAutoconfigDir;
        Directory.CreateDirectory(dir);
        foreach (var (file, text) in files)
        {
            var path = Path.Combine(dir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
    }

    public static readonly (string File, string Text)[] StandardStock =
    [
        ("Microsoft X-Box 360 pad.cfg", XboxStock),
        ("Logitech Gamepad F310.cfg", F310Stock),
        ("Generic Xbox.cfg", GenericXboxStock),
        ("Unrelated.cfg", UnrelatedStock),
    ];
}

/// <summary>A controller list the tests change by hand.</summary>
internal sealed class FakeControllers : IControllerSource
{
    public List<ConnectedController> List { get; } = [];

    public IReadOnlyList<ConnectedController> Connected() => [.. List];

    public string FriendlyName(ControllerKey key) => key == TestPads.Xbox ? "Xbox 360 Controller" : key.Name;

    public FakeControllers Add(ControllerKey key, string friendly, int ev, int count = 1, bool known = true)
    {
        List.Add(new ConnectedController(key, count, ev, friendly, known));
        return this;
    }

    public static FakeControllers WithXbox() => new FakeControllers().Add(TestPads.Xbox, "Xbox 360 Controller", 5);

    public static FakeControllers WithBoth() => WithXbox().Add(TestPads.F310, "Logitech F310", 6);
}
