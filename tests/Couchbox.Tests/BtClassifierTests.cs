using Couchbox.Launcher.Bluetooth;
using Xunit;

namespace Couchbox.Tests;

public class BtClassifierTests
{
    private const string A2dpFull = "0000110b-0000-1000-8000-00805f9b34fb";
    private const string HidFull = "00001124-0000-1000-8000-00805f9b34fb";
    private const string HogpFull = "00001812-0000-1000-8000-00805f9b34fb";

    private static object[] R(string label, BtKind expected, uint? cod = null, ushort? appearance = null, string? icon = null, string[]? uuids = null, string? name = null) =>
        [label, expected, cod, appearance, icon, uuids, name];

    public static IEnumerable<object[]> Cases() =>
    [
        // Class of Device: peripherals
        R("DualSense CoD", BtKind.Controller, cod: 0x002508, uuids: ["1124"], name: "Wireless Controller"),
        R("DualShock 4 CoD", BtKind.Controller, cod: 0x002508, name: "Wireless Controller"),
        R("Switch Pro Controller CoD", BtKind.Controller, cod: 0x002508, uuids: ["1124"], name: "Pro Controller"),
        R("joystick minor", BtKind.Controller, cod: 0x002504),
        R("Logitech K380 CoD", BtKind.Keyboard, cod: 0x002540, name: "Keyboard K380"),
        R("Magic Mouse CoD", BtKind.Mouse, cod: 0x002580, name: "Magic Mouse"),
        R("keyboard + touchpad combo is a keyboard", BtKind.Keyboard, cod: 0x0025C0),
        R("cheap remote CoD", BtKind.Remote, cod: 0x00250C),
        R("keyboard bit beats a gamepad minor", BtKind.Keyboard, cod: 0x002548),
        R("peripheral with no minor falls through to the name", BtKind.Controller, cod: 0x002500, uuids: ["1124"], name: "Xbox Wireless Controller"),
        R("peripheral with no minor and no clue", BtKind.Other, cod: 0x002500, uuids: ["1124"]),
        // Class of Device: audio / video
        R("AirPods CoD", BtKind.Headphones, cod: 0x240404, name: "AirPods"),
        R("Sony WH-1000XM5 CoD", BtKind.Headphones, cod: 0x240404, name: "WH-1000XM5"),
        R("JBL speaker CoD", BtKind.Speaker, cod: 0x240414, name: "JBL Flip 5"),
        R("hands-free minor", BtKind.Headphones, cod: 0x240408),
        R("headphones minor", BtKind.Headphones, cod: 0x240418),
        R("portable audio minor", BtKind.Headphones, cod: 0x24041C),
        R("car audio minor", BtKind.Speaker, cod: 0x240420),
        R("hi-fi audio minor", BtKind.Speaker, cod: 0x240428),
        R("microphone minor is other", BtKind.Other, cod: 0x240410, uuids: ["110b"]),
        R("set-top box is other", BtKind.Other, cod: 0x240424),
        R("video display is other", BtKind.Other, cod: 0x240440),
        R("audio with no minor falls to UUIDs", BtKind.Headphones, cod: 0x240400, uuids: ["110b"]),
        R("audio with no minor and a speaker name", BtKind.Speaker, cod: 0x240400, uuids: ["110b"], name: "Boom 3"),
        R("laptop CoD falls through to other", BtKind.Other, cod: 0x00010C, name: "Laptop"),
        R("phone CoD falls through to other", BtKind.Other, cod: 0x5A020C, name: "Pixel 8"),
        R("zero CoD is no CoD", BtKind.Controller, cod: 0, name: "Xbox Wireless Controller"),
        R("CoD beats appearance", BtKind.Speaker, cod: 0x240414, appearance: 0x03C1),
        R("CoD beats the name", BtKind.Keyboard, cod: 0x002540, name: "Xbox Controller"),
        R("CoD beats the icon", BtKind.Mouse, cod: 0x002580, icon: "input-keyboard"),
        // Appearance
        R("Xbox BLE appearance + HOGP", BtKind.Controller, appearance: 0x03C4, uuids: ["1812"], name: "Xbox Wireless Controller"),
        R("BLE keyboard appearance", BtKind.Keyboard, appearance: 0x03C1),
        R("BLE mouse appearance", BtKind.Mouse, appearance: 0x03C2),
        R("BLE joystick appearance", BtKind.Controller, appearance: 0x03C3),
        R("BLE gamepad appearance", BtKind.Controller, appearance: 0x03C4),
        R("touchpad appearance is a mouse", BtKind.Mouse, appearance: 0x03C9),
        R("presentation remote appearance", BtKind.Remote, appearance: 0x03CA),
        R("remote control category start", BtKind.Remote, appearance: 0x0840),
        R("remote control category middle", BtKind.Remote, appearance: 0x0850),
        R("remote control category end", BtKind.Remote, appearance: 0x087F),
        R("just past the remote category", BtKind.Other, appearance: 0x0880),
        R("generic HID falls to the name", BtKind.Controller, appearance: 0x03C0, uuids: ["1812"], name: "8BitDo Pro 2"),
        R("generic HID with no clue", BtKind.Other, appearance: 0x03C0, uuids: ["1812"]),
        R("digitizer tablet is other", BtKind.Other, appearance: 0x03C5, name: "Wacom"),
        R("appearance 0 means unknown", BtKind.Controller, appearance: 0, name: "Gamepad"),
        R("appearance beats the icon", BtKind.Mouse, appearance: 0x03C2, icon: "input-keyboard"),
        R("appearance beats the name", BtKind.Keyboard, appearance: 0x03C1, name: "Xbox Controller"),
        R("generic tag appearance is other", BtKind.Other, appearance: 0x0200, name: "Tile"),
        // Icon
        R("icon gaming", BtKind.Controller, icon: "input-gaming"),
        R("icon keyboard", BtKind.Keyboard, icon: "input-keyboard"),
        R("icon mouse", BtKind.Mouse, icon: "input-mouse"),
        R("icon headset", BtKind.Headphones, icon: "audio-headset"),
        R("icon headphones", BtKind.Headphones, icon: "audio-headphones"),
        R("icon audio card", BtKind.Speaker, icon: "audio-card"),
        R("icon speaker", BtKind.Speaker, icon: "audio-speaker"),
        R("icon in capitals", BtKind.Controller, icon: "Input-Gaming"),
        R("unknown icon falls through", BtKind.Other, icon: "phone"),
        R("icon beats UUIDs", BtKind.Keyboard, icon: "input-keyboard", uuids: ["110b"]),
        // UUIDs
        R("A2DP sink, 16-bit", BtKind.Headphones, uuids: ["110b"]),
        R("A2DP sink, full UUID", BtKind.Headphones, uuids: [A2dpFull]),
        R("A2DP sink, upper case", BtKind.Headphones, uuids: ["0000110B-0000-1000-8000-00805F9B34FB"]),
        R("headset profile", BtKind.Headphones, uuids: ["1108"]),
        R("hands-free profile", BtKind.Headphones, uuids: ["111e"]),
        R("0x-prefixed UUID", BtKind.Headphones, uuids: ["0x110B"]),
        R("A2DP with a speaker name", BtKind.Speaker, uuids: ["110b"], name: "Living Room Speaker"),
        R("A2DP Echo Dot is a speaker", BtKind.Speaker, uuids: ["110b"], name: "Echo Dot"),
        R("A2DP Echo Buds are headphones", BtKind.Headphones, uuids: ["110b"], name: "Echo Buds"),
        R("A2DP soundbar", BtKind.Speaker, uuids: ["110b"], name: "Samsung Soundbar"),
        R("HID with no name is other", BtKind.Other, uuids: ["1124"]),
        R("HID full UUID with no name is other", BtKind.Other, uuids: [HidFull]),
        R("HOGP with an odd name is other", BtKind.Other, uuids: [HogpFull], name: "Logitech M720 Triathlon"),
        R("HID Pro Controller", BtKind.Controller, uuids: ["1124"], name: "Pro Controller"),
        R("HID Joy-Con", BtKind.Controller, uuids: ["1124"], name: "Joy-Con (L)"),
        R("HID Joycon spelled together", BtKind.Controller, uuids: ["1124"], name: "Joycon R"),
        R("HID DualShock", BtKind.Controller, uuids: ["1124"], name: "DUALSHOCK 4 Wireless Controller"),
        R("8BitDo Pro 2 in Switch mode", BtKind.Controller, uuids: ["1124"], name: "Pro Controller"),
        R("8BitDo Pro 2 in Xbox mode", BtKind.Controller, appearance: 0x03C4, uuids: ["1812"], name: "8BitDo Pro 2"),
        R("8BitDo Pro 2 in D-input mode", BtKind.Controller, uuids: ["1124"], name: "8BitDo Pro 2"),
        R("8BitDo Ultimate", BtKind.Controller, uuids: ["1812"], name: "8BitDo Ultimate 2C"),
        R("8BitDo keyboard is a keyboard", BtKind.Keyboard, uuids: ["1124"], name: "8BitDo Retro Keyboard"),
        R("Stadia controller", BtKind.Controller, uuids: ["1812"], name: "Stadia9D3F-hx8c"),
        R("Steam Controller", BtKind.Controller, uuids: ["1812"], name: "Steam Controller"),
        R("Gamepad name", BtKind.Controller, uuids: ["1124"], name: "Gamepad F310"),
        R("HID keyboard by name", BtKind.Keyboard, uuids: ["1812"], name: "MX Keys"),
        R("HID keyboard word", BtKind.Keyboard, uuids: ["1124"], name: "Logitech K380 Keyboard"),
        R("HID mouse word", BtKind.Mouse, uuids: ["1812"], name: "MX Master 3 Mouse"),
        R("HID trackpad", BtKind.Mouse, uuids: ["1124"], name: "Magic Trackpad"),
        R("Android TV remote with HOGP", BtKind.Remote, uuids: ["1812"], name: "Remote"),
        R("Voice remote", BtKind.Remote, uuids: ["1812"], name: "Voice Remote"),
        R("Mi RC", BtKind.Remote, uuids: ["1812"], name: "Mi RC"),
        R("RC name", BtKind.Remote, uuids: ["1124"], name: "RC-100"),
        R("Voice only", BtKind.Remote, uuids: ["1812"], name: "G20S Voice"),
        R("remote beats controller in a name", BtKind.Remote, uuids: ["1812"], name: "Media Remote Controller"),
        R("random BLE tracker", BtKind.Other, appearance: 0x0200, uuids: ["fd84"], name: "Tile"),
        R("unknown 128-bit UUID", BtKind.Other, uuids: ["6e400001-b5a3-f393-e0a9-e50e24dcca9e"], name: "Sensor"),
        // Names alone
        R("name: Xbox controller", BtKind.Controller, name: "Xbox Wireless Controller"),
        R("name: AirPods Pro", BtKind.Headphones, name: "AirPods Pro"),
        R("name: Galaxy Buds", BtKind.Headphones, name: "Galaxy Buds2 Pro"),
        R("name: WH-1000XM4", BtKind.Headphones, name: "WH-1000XM4"),
        R("name: Sonos", BtKind.Speaker, name: "Sonos Roam"),
        R("name: Google Home", BtKind.Speaker, name: "Google Home Mini"),
        R("name: fitness band", BtKind.Other, name: "Fitbit Charge 5"),
        R("name: phone", BtKind.Other, name: "iPhone"),
        R("empty name", BtKind.Other, name: ""),
        R("no data at all", BtKind.Other),
        R("address-only name", BtKind.Other, name: "aa:bb:cc:dd:ee:ff"),
        R("dashed address-only name", BtKind.Other, name: "AA-BB-CC-DD-EE-FF"),
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_device_gets_its_kind(string label, BtKind expected, uint? cod, ushort? appearance, string? icon, string[]? uuids, string? name)
    {
        Assert.True(expected == BtClassifier.Classify(cod, appearance, icon, uuids, name), label);
    }

    [Fact]
    public void There_are_more_than_sixty_cases()
    {
        Assert.True(Cases().Count() >= 60);
    }

    [Fact]
    public void A_whole_device_record_is_classified_from_its_parts()
    {
        var d = new BtDevice("x", "Xbox Wireless Controller", null, 0x03C4, null, ["1812"], false, false, false, null, null);
        Assert.Equal(BtKind.Controller, BtClassifier.Classify(d));
    }

    [Theory]
    [InlineData("110b", "110b")]
    [InlineData("110B", "110b")]
    [InlineData("0x1812", "1812")]
    [InlineData("0000110b", "110b")]
    [InlineData("0000110B-0000-1000-8000-00805F9B34FB", "110b")]
    [InlineData("6e400001-b5a3-f393-e0a9-e50e24dcca9e", "6e400001-b5a3-f393-e0a9-e50e24dcca9e")]
    [InlineData("  1124 ", "1124")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void UUIDs_are_normalised_to_their_short_form(string? raw, string expected)
    {
        Assert.Equal(expected, BtClassifier.Normalize(raw));
    }
}
