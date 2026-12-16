namespace Couchbox.Launcher.Apps;

/// <summary>The kinds of controller Couchbox gives a Nintendo 64 layout of its own, told apart by the ids and name the kernel gives (<see cref="ControllerKey"/>).</summary>
public enum N64PadKind
{
    /// <summary>Anything else: laid out like an Xbox pad.</summary>
    Generic,

    Xbox,

    /// <summary>DualShock 3 and 4, DualSense.</summary>
    PlayStation,

    /// <summary>8BitDo pads (Pro 2, Ultimate, SN30 ...) that are not N64 shaped.</summary>
    EightBitDo,

    /// <summary>The 8BitDo 64 pad (N64 shaped). Its RetroArch profile already puts every button where the console has it.</summary>
    EightBitDoN64,

    /// <summary>A Switch Pro-style pad (Nintendo's A on the right, B at the bottom). 8BitDo and other pads in Switch mode also look like this.</summary>
    SwitchPro,

    /// <summary>A real N64 controller on a USB adapter (Mayflash, raphnet ...), or the Switch Online N64 pad. RetroArch's profile for it is 1:1.</summary>
    N64Adapter,
}

/// <summary>
/// The starting Nintendo 64 layout for each kind of controller. A layout is the places the ten buttons start at (the Controller map's N64 page
/// shows and changes them; Reset goes back to them).
/// <list type="bullet">
/// <item><description>Xbox, PlayStation, 8BitDo, generic (the standard layout, Mark's Xbox pad): A on the bottom button, B on the left one, C buttons on the right
/// stick, Z on the left trigger, L and R on the bumpers, Start on Start. PlayStation: Cross, Square, L2, L1, R1, Options.</description></item>
/// <item><description>Switch Pro: the same, but with Nintendo's own positions for A and B (A is the right button, B the bottom one).</description></item>
/// <item><description>The 8BitDo 64 and N64 adapters: the standard layout too. Their RetroArch profiles already give each N64 button its own place (A on RetroPad B, B on Y,
/// Z on L2, the C buttons on the right stick or as four buttons), so with the standard layout every button is 1:1 with the console.</description></item>
/// </list>
/// </summary>
public static class N64Layouts
{
    public const string Nintendo = "nintendo";

    private static readonly IReadOnlyDictionary<string, string> NintendoPlaces = new Dictionary<string, string>
    {
        ["a"] = "right",
        ["b"] = "bottom",
    };

    /// <summary>What a kind of controller is, by name and ids. Never throws.</summary>
    public static N64PadKind KindOf(ControllerKey key)
    {
        var name = key.Name.ToLowerInvariant();
        bool Has(string text) => name.Contains(text, StringComparison.Ordinal);
        bool Pair(string v, string p) => key.Vendor == v && key.Product == p;

        // N64 pads first: "Nintendo Switch - N64 Controller" is a Nintendo pad, but the console's own shape.
        if (Has("8bitdo") && (Has(" 64") || Has("n64")) || Pair("2dc8", "3019"))
        {
            return N64PadKind.EightBitDoN64;
        }

        if (Has("n64") || Has("nintendo 64") || Has("raphnet") || Pair("0e8f", "3013") || Pair("2f24", "00f5"))
        {
            return N64PadKind.N64Adapter;
        }

        if (key.Vendor == "057e" || Has("pro controller") || Has("switch pro") || Has("for nintendo switch") || Has("nintendo switch"))
        {
            return N64PadKind.SwitchPro;
        }

        if (key.Vendor == "2dc8" || Has("8bitdo"))
        {
            return N64PadKind.EightBitDo;
        }

        if (key.Vendor == "054c" || Has("dualshock") || Has("dualsense") || Has("playstation") || Has("ps4 ") || Has("ps5 "))
        {
            return N64PadKind.PlayStation;
        }

        if (key.Vendor == "045e" || Has("x-box") || Has("xbox") || Has("xinput"))
        {
            return N64PadKind.Xbox;
        }

        return N64PadKind.Generic;
    }

    /// <summary>The layout name of a kind: "nintendo" for a Switch Pro-style pad, null (standard) for every other.</summary>
    public static string? LayoutOfKind(N64PadKind kind) => kind == N64PadKind.SwitchPro ? Nintendo : null;

    /// <summary>The layout a controller starts with on a console's page; null for a console without layouts (NES, SNES, Arcade) and for the standard layout.</summary>
    public static string? LayoutFor(SystemPad pad, ControllerKey key) => pad.Layouts is null ? null : LayoutOfKind(KindOf(key));

    /// <summary>The starting places a layout changes (button id to place); null for the standard layout. This is what <see cref="SystemPad.Layouts"/> calls.</summary>
    public static IReadOnlyDictionary<string, string>? For(string? layout) => layout == Nintendo ? NintendoPlaces : null;
}
