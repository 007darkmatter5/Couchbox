namespace Couchbox.Launcher.Apps;

/// <summary>
/// One place on the player's controller, named by where it is (bottom, right ...) and not by what is printed on it.
/// <see cref="Index"/> is the Gamepad API "standard" button number the browser reports; <see cref="RetroId"/> is the
/// RetroPad id RetroArch's udev autoconfig gives that place on an Xbox-style pad (bottom is RetroPad B, right is A ...).
/// </summary>
public sealed record PadPosition(string Name, int Index, int RetroId, string Text);

/// <summary>
/// One button of a classic console pad. <see cref="RetroId"/> is the RetroPad id the core reads it as. <see cref="X"/> and <see cref="Y"/>
/// are its centre in the pad's view box (for arrow-key moves). <see cref="Art"/> is its drawing as it is normally, <see cref="FocusArt"/>
/// as it is when picked (or waiting); <see cref="Clip"/> is an optional clip-path value for the spot's group.
/// </summary>
public sealed record SystemButton(string Id, string Label, int RetroId, string DefaultPosition, double X, double Y, bool Wide, string Art, string FocusArt, string? Clip);

/// <summary>
/// A console's classic pad: its buttons (the mappable ones, with where they sit on the picture) and the picture's drawing: a static
/// SVG file made for Couchbox, no logos (<see cref="ArtUrl"/>, covering <see cref="ViewBox"/>), the inline <see cref="Defs"/> the buttons
/// use, and the buttons on top. <see cref="EntryId"/> is the spot the highlight enters first (null: the top-most). Adding a system
/// (Genesis ...) is adding one of these to <see cref="ControllerPads.All"/>.
/// </summary>
public sealed record SystemPad(string SystemId, string Name, string ViewBox, string ArtUrl, string Defs, IReadOnlyList<SystemButton> Buttons, string? EntryId = null)
{
    public SystemButton? Find(string id) => Buttons.FirstOrDefault(b => b.Id == id);
}

public static class ControllerPads
{
    public static readonly IReadOnlyList<PadPosition> Positions =
    [
        new("bottom", 0, 0, "bottom button (Xbox A)"),
        new("right", 1, 8, "right button (Xbox B)"),
        new("left", 2, 1, "left button (Xbox X)"),
        new("top", 3, 9, "top button (Xbox Y)"),
        new("lb", 4, 10, "left bumper (LB)"),
        new("rb", 5, 11, "right bumper (RB)"),
        new("lt", 6, 12, "left trigger (LT)"),
        new("rt", 7, 13, "right trigger (RT)"),
        new("back", 8, 2, "Back/View button"),
        new("start", 9, 3, "Start/Menu button"),
        new("l3", 10, 14, "left stick click"),
        new("r3", 11, 15, "right stick click"),
    ];

    /// <summary>The RetroPad ids in the order RetroArch's autoconfig files name them (input_NAME_btn, input_NAME_axis).</summary>
    public static readonly string[] RetroNames = ["b", "y", "select", "start", "up", "down", "left", "right", "a", "x", "l", "r", "l2", "r2", "l3", "r3"];

    public static PadPosition? Position(string? name) => Positions.FirstOrDefault(p => p.Name == name);

    /// <summary>The place a Gamepad API standard button number (0 to 11) is on the controller, or null (d-pad, Guide, anything else).</summary>
    public static PadPosition? PositionOfIndex(int index) => Positions.FirstOrDefault(p => p.Index == index);

    private static SystemButton Round(string id, string label, int retro, string position, double x, double y, string art, string focus, string? clip = null)
        => new(id, label, retro, position, x, y, false, art, focus, clip);

    private static SystemButton Wide(string id, string label, int retro, string position, double x, double y, string art, string focus, string? clip = null)
        => new(id, label, retro, position, x, y, true, art, focus, clip);

    public static readonly SystemPad Nes = new(
        "nes",
        "NES",
        ControllerPadArt.NesViewBox,
        "img/pads/nes.svg",
        ControllerPadArt.NesDefs,
        [
            Wide("select", "Select", 2, "back", 1052, 842.6, ControllerPadArt.NesSelect, ControllerPadArt.NesSelectFocus),
            Wide("start", "Start", 3, "start", 1352, 842.6, ControllerPadArt.NesStart, ControllerPadArt.NesStartFocus),
            Round("b", "B", 0, "bottom", 1822.5, 842.6, ControllerPadArt.NesB, ControllerPadArt.NesBFocus),
            Round("a", "A", 8, "right", 2158.5, 842.6, ControllerPadArt.NesA, ControllerPadArt.NesAFocus),
        ],
        EntryId: "b");

    public static readonly SystemPad Snes = new(
        "snes",
        "SNES",
        ControllerPadArt.SnesViewBox,
        "img/pads/snes.svg",
        ControllerPadArt.SnesDefs,
        [
            Wide("l", "L", 10, "lb", 647.5, 16.5, ControllerPadArt.SnesL, ControllerPadArt.SnesLFocus, ControllerPadArt.SnesLClip),
            Wide("r", "R", 11, "rb", 1690, 21.5, ControllerPadArt.SnesR, ControllerPadArt.SnesRFocus, ControllerPadArt.SnesRClip),
            Wide("select", "Select", 2, "back", 974, 590, ControllerPadArt.SnesSelect, ControllerPadArt.SnesSelectFocus),
            Wide("start", "Start", 3, "start", 1200, 589.5, ControllerPadArt.SnesStart, ControllerPadArt.SnesStartFocus),
            Round("y", "Y", 1, "left", 1610.6, 479.5, ControllerPadArt.SnesY, ControllerPadArt.SnesYFocus),
            Round("x", "X", 9, "top", 1801.5, 352.6, ControllerPadArt.SnesX, ControllerPadArt.SnesXFocus),
            Round("b", "B", 0, "bottom", 1808.3, 656.8, ControllerPadArt.SnesB, ControllerPadArt.SnesBFocus),
            Round("a", "A", 8, "right", 1999.2, 529.9, ControllerPadArt.SnesA, ControllerPadArt.SnesAFocus),
        ]);

    /// <summary>
    /// Arcade (MAME 2010): a control panel with a joystick (the d-pad / left stick, drawn, never set), six buttons in two rows and
    /// Coin and Start. RetroIds are what the controller's autoconfig profile gives each place BEFORE the fixed core remap of
    /// <see cref="ArcadeLaunch.ButtonTargets"/> turns them into the core's Button 1..6 / Coin / Start.
    /// </summary>
    public static readonly SystemPad Arcade = new(
        Catalog.ArcadeId,
        "Arcade",
        ControllerPadArt.ArcadeViewBox,
        "img/pads/arcade.svg",
        ControllerPadArt.ArcadeDefs,
        [
            Round("b1", "Button 1", 0, "bottom", 1150, 400, ControllerPadArt.ArcadeB1, ControllerPadArt.ArcadeB1Focus),
            Round("b2", "Button 2", 8, "right", 1440, 365, ControllerPadArt.ArcadeB2, ControllerPadArt.ArcadeB2Focus),
            Round("b3", "Button 3", 1, "left", 1730, 330, ControllerPadArt.ArcadeB3, ControllerPadArt.ArcadeB3Focus),
            Round("b4", "Button 4", 9, "top", 1110, 690, ControllerPadArt.ArcadeB4, ControllerPadArt.ArcadeB4Focus),
            Round("b5", "Button 5", 10, "lb", 1400, 655, ControllerPadArt.ArcadeB5, ControllerPadArt.ArcadeB5Focus),
            Round("b6", "Button 6", 11, "rb", 1690, 620, ControllerPadArt.ArcadeB6, ControllerPadArt.ArcadeB6Focus),
            Round("coin", "Coin", 2, "back", 330, 830, ControllerPadArt.ArcadeCoin, ControllerPadArt.ArcadeCoinFocus),
            Round("start", "Start", 3, "start", 640, 830, ControllerPadArt.ArcadeStart, ControllerPadArt.ArcadeStartFocus),
        ],
        EntryId: "b1");

    /// <summary>Every system that has a picture. A system the Games app plays but is not here has no controller map.</summary>
    public static readonly IReadOnlyList<SystemPad> All = [Nes, Snes, Arcade];

    public static SystemPad? For(string? systemId) => All.FirstOrDefault(p => p.SystemId == systemId);
}

/// <summary>
/// Which place on the player's controller each button of one console reads from. Always one place per button and one button
/// per place (nothing lost, nothing twice); a place that no button uses is simply free.
/// </summary>
public sealed class ControllerMap
{
    private readonly Dictionary<string, string> _at = new();

    public ControllerMap(SystemPad pad)
    {
        Pad = pad;
        Reset();
    }

    public SystemPad Pad { get; }

    /// <summary>The place of a button ("bottom" ...). Null for a button this console does not have.</summary>
    public string? PositionOf(string buttonId) => _at.GetValueOrDefault(buttonId);

    public bool IsDefault => Pad.Buttons.All(b => _at[b.Id] == b.DefaultPosition);

    public void Reset()
    {
        foreach (var b in Pad.Buttons)
        {
            _at[b.Id] = b.DefaultPosition;
        }
    }

    /// <summary>
    /// The button now reads from this place. If another button of this console had the place, it takes the one this button
    /// had (a swap). Returns that other button's id, or null. A button or place that does not exist changes nothing.
    /// </summary>
    public string? Set(string buttonId, string position)
    {
        if (!_at.TryGetValue(buttonId, out var old) || ControllerPads.Position(position) is null || old == position)
        {
            return null;
        }

        var other = Pad.Buttons.FirstOrDefault(b => b.Id != buttonId && _at[b.Id] == position)?.Id;
        _at[buttonId] = position;
        if (other is not null)
        {
            _at[other] = old;
        }

        return other;
    }

    /// <summary>A copy that can change without changing this one.</summary>
    public ControllerMap Copy()
    {
        var copy = new ControllerMap(Pad);
        foreach (var b in Pad.Buttons)
        {
            copy._at[b.Id] = _at[b.Id];
        }

        return copy;
    }

    /// <summary>
    /// Builds a map from saved words. A missing or unknown word keeps that button's default; if that (or the file) leaves two
    /// buttons on one place the whole map is the default.
    /// </summary>
    public static ControllerMap FromWords(SystemPad pad, IReadOnlyDictionary<string, string?> words)
    {
        var map = new ControllerMap(pad);
        foreach (var b in pad.Buttons)
        {
            if (words.TryGetValue(b.Id, out var word) && ControllerPads.Position(word) is not null)
            {
                map._at[b.Id] = word!;
            }
        }

        if (map._at.Values.Distinct().Count() != pad.Buttons.Count)
        {
            map.Reset();
        }

        return map;
    }
}
