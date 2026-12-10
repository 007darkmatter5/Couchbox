using System.Text;
using System.Text.Json;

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

    /// <summary>The RetroPad ids in the order RetroArch's remap file names them.</summary>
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

    /// <summary>Every console that has a picture. A system the Games app plays but is not here has no controller map.</summary>
    public static readonly IReadOnlyList<SystemPad> All = [Nes, Snes];

    public static SystemPad? For(string? systemId) => All.FirstOrDefault(p => p.SystemId == systemId);

    /// <summary>The RetroArch core's "library_name" (the folder and file name of its remap), by core file. Unknown core: no remap.</summary>
    public static string? LibraryName(string? coreFile) => coreFile switch
    {
        "fceumm_libretro.so" => "FCEUmm",
        "snes9x_libretro.so" => "Snes9x",
        _ => null,
    };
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

/// <summary>
/// controller-map.json in the Games app's config folder: {"maps":{"snes":{"a":"bottom","b":"right", ...}}}, one entry per console that
/// is not at its standard layout. Strict and never throws: a missing, big, odd or unreadable file means the standard layout; a console
/// or word this version does not know is ignored. Written through a temp file and a rename, readable by the launcher user only.
/// </summary>
public sealed class ControllerMapStore(GamesPaths paths)
{
    public const int MaxBytes = 16 * 1024;

    /// <summary>The saved (non-default) maps by console id.</summary>
    public IReadOnlyDictionary<string, ControllerMap> LoadAll()
    {
        var result = new Dictionary<string, ControllerMap>();
        try
        {
            var info = new FileInfo(paths.ControllerMapFile);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return result;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(paths.ControllerMapFile));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("maps", out var maps)
                || maps.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var system in maps.EnumerateObject())
            {
                if (ControllerPads.For(system.Name) is not { } pad || system.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var words = new Dictionary<string, string?>();
                foreach (var button in system.Value.EnumerateObject())
                {
                    words[button.Name] = button.Value.ValueKind == JsonValueKind.String ? button.Value.GetString() : null;
                }

                var map = ControllerMap.FromWords(pad, words);
                if (!map.IsDefault)
                {
                    result[pad.SystemId] = map;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            result.Clear();
        }

        return result;
    }

    /// <summary>The map of one console: the saved one, or the standard layout. Null for a console with no picture.</summary>
    public ControllerMap? Get(string? systemId)
    {
        if (ControllerPads.For(systemId) is not { } pad)
        {
            return null;
        }

        return LoadAll().TryGetValue(pad.SystemId, out var map) ? map : new ControllerMap(pad);
    }

    /// <summary>Saves one console's map (the standard layout removes its entry). False when it could not be written.</summary>
    public bool Save(ControllerMap map)
    {
        var all = LoadAll().ToDictionary(p => p.Key, p => p.Value);
        if (map.IsDefault)
        {
            all.Remove(map.Pad.SystemId);
        }
        else
        {
            all[map.Pad.SystemId] = map;
        }

        var temp = paths.ControllerMapFile + ".tmp";
        try
        {
            Directory.CreateDirectory(paths.ConfigDir);
            using (var stream = File.Create(temp))
            {
                using var json = new Utf8JsonWriter(stream);
                json.WriteStartObject();
                json.WriteStartObject("maps");
                foreach (var pad in ControllerPads.All.Where(p => all.ContainsKey(p.SystemId)))
                {
                    json.WriteStartObject(pad.SystemId);
                    foreach (var b in pad.Buttons)
                    {
                        json.WriteString(b.Id, all[pad.SystemId].PositionOf(b.Id));
                    }

                    json.WriteEndObject();
                }

                json.WriteEndObject();
                json.WriteEndObject();
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temp, paths.ControllerMapFile, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// RetroArch's core remap file for one console's map. In the file the KEY is the button RetroArch got from the pad (after its udev
/// autoconfig, so bottom is "b") and the VALUE is the RetroPad button the core is given; -1 is nothing. Only player 1 (RetroArch
/// remaps per port, so the keyboard or remote's player-1 keys move with it).
/// </summary>
public static class ControllerRemap
{
    public const string FolderName = "remaps";

    public static string Dir(GamesPaths games) => Path.Combine(games.RunDir, FolderName);

    /// <summary>The file's text for a map that is not the standard layout (the caller writes nothing for the standard one).</summary>
    public static string Text(ControllerMap map)
    {
        // Physical RetroPad id (what the pad gives) -> RetroPad id the core gets, for the places a button was given to.
        var fed = new Dictionary<int, int>();
        foreach (var b in map.Pad.Buttons)
        {
            if (ControllerPads.Position(map.PositionOf(b.Id)) is { } place)
            {
                fed[place.RetroId] = b.RetroId;
            }
        }

        var targets = fed.Values.ToHashSet();
        var value = new int[16];
        for (var id = 0; id < 16; id++)
        {
            value[id] = id;
        }

        foreach (var place in ControllerPads.Positions)
        {
            if (fed.TryGetValue(place.RetroId, out var target))
            {
                value[place.RetroId] = target;
            }
            else if (targets.Contains(place.RetroId))
            {
                // Its own job now belongs to another place: give nothing, so one press never does two things.
                value[place.RetroId] = -1;
            }
        }

        var text = new StringBuilder();
        text.Append("input_libretro_device_p1 = \"1\"\n");
        text.Append("input_remap_port_p1 = \"0\"\n");
        for (var id = 0; id < 16; id++)
        {
            text.Append("input_player1_btn_").Append(ControllerPads.RetroNames[id]).Append(" = \"")
                .Append(value[id].ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("\"\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// Clears every remap of an earlier game, then writes this game's if its console's map is not the standard layout and the core
    /// is known. Never throws: a game must start even if the folder can't be written (it then plays with the standard layout).
    /// </summary>
    public static void Apply(GamesPaths games, GameEntry? game, ControllerMapStore? store)
    {
        try
        {
            var dir = Dir(games);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }

            if (game is null || store?.Get(game.SystemId) is not { IsDefault: false } map || ControllerPads.LibraryName(game.Core) is not { } library)
            {
                return;
            }

            var folder = Path.Combine(dir, library);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, library + ".rmp"), Text(map));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
