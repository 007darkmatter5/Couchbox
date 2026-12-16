using System.Text.Json;

namespace Couchbox.Launcher.Apps;

/// <summary>One controller's saved maps: only the consoles where it is not at the standard layout.</summary>
public sealed record ControllerRecord(ControllerKey Key, IReadOnlyDictionary<string, ControllerMap> Maps);

/// <summary>
/// controller-map.json in the Games app's config folder (version 2):
/// {"version":2,"controllers":[{"vendor":"045e","product":"028e","name":"...","maps":{"snes":{"a":"bottom","b":"right", ...}}}]}.
/// One entry per kind of controller (ids and exact name) that has a map that is not the standard layout; at most
/// <see cref="MaxControllers"/>. Strict and never throws: a missing, big, odd or unreadable file means the standard layout; a
/// console, word or controller this version does not know (or whose name is not safe to write into a settings file) is ignored.
/// Written through a temp file and a rename, readable by the launcher user only.
/// The 0.6.31 file ({"maps":{"snes":{...}}}, one map per console, for player 1) is "legacy": it is kept as it is until a controller is
/// connected, then given to the first one (<see cref="AdoptLegacy"/>) and the file is rewritten without it.
/// </summary>
public sealed class ControllerMapStore(GamesPaths paths)
{
    public const int MaxBytes = 32 * 1024;
    public const int MaxControllers = 16;

    private static readonly object Gate = new();

    private sealed class State
    {
        public List<(ControllerKey Key, Dictionary<string, ControllerMap> Maps)> Controllers { get; } = [];

        public Dictionary<string, ControllerMap> Legacy { get; } = new();
    }

    private static Dictionary<string, ControllerMap> ReadMaps(JsonElement maps, ControllerKey? key = null)
    {
        var result = new Dictionary<string, ControllerMap>();
        if (maps.ValueKind != JsonValueKind.Object)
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

            var map = ControllerMap.FromWords(pad, words, key is null ? null : N64Layouts.LayoutFor(pad, key));
            if (!map.IsDefault)
            {
                result[pad.SystemId] = map;
            }
        }

        return result;
    }

    private State Read()
    {
        var state = new State();
        try
        {
            var info = new FileInfo(paths.ControllerMapFile);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return state;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(paths.ControllerMapFile));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return state;
            }

            if (root.TryGetProperty("maps", out var legacy))
            {
                foreach (var (id, map) in ReadMaps(legacy))
                {
                    state.Legacy[id] = map;
                }
            }

            if (root.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var v) && v == 2
                && root.TryGetProperty("controllers", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in list.EnumerateArray())
                {
                    if (state.Controllers.Count >= MaxControllers)
                    {
                        break;
                    }

                    if (item.ValueKind != JsonValueKind.Object
                        || !item.TryGetProperty("vendor", out var vendor) || vendor.ValueKind != JsonValueKind.String
                        || !item.TryGetProperty("product", out var product) || product.ValueKind != JsonValueKind.String
                        || !item.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                        || !item.TryGetProperty("maps", out var maps))
                    {
                        continue;
                    }

                    var key = new ControllerKey(vendor.GetString()!.ToLowerInvariant(), product.GetString()!.ToLowerInvariant(), name.GetString()!);
                    var read = ReadMaps(maps, key);
                    if (key.IsValid && read.Count > 0 && !state.Controllers.Any(c => c.Key == key))
                    {
                        state.Controllers.Add((key, read));
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return new State();
        }

        return state;
    }

    private bool Write(State state)
    {
        var temp = paths.ControllerMapFile + ".tmp";
        try
        {
            Directory.CreateDirectory(paths.ConfigDir);
            using (var stream = File.Create(temp))
            {
                using var json = new Utf8JsonWriter(stream);
                json.WriteStartObject();
                json.WriteNumber("version", 2);
                json.WriteStartArray("controllers");
                foreach (var (key, maps) in state.Controllers)
                {
                    json.WriteStartObject();
                    json.WriteString("vendor", key.Vendor);
                    json.WriteString("product", key.Product);
                    json.WriteString("name", key.Name);
                    json.WriteStartObject("maps");
                    WriteMaps(json, maps);
                    json.WriteEndObject();
                    json.WriteEndObject();
                }

                json.WriteEndArray();
                if (state.Legacy.Count > 0)
                {
                    // Waiting for a controller to be connected (see AdoptLegacy).
                    json.WriteStartObject("maps");
                    WriteMaps(json, state.Legacy);
                    json.WriteEndObject();
                }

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

    private static void WriteMaps(Utf8JsonWriter json, Dictionary<string, ControllerMap> maps)
    {
        foreach (var pad in ControllerPads.All.Where(p => maps.ContainsKey(p.SystemId)))
        {
            json.WriteStartObject(pad.SystemId);
            foreach (var b in pad.Buttons)
            {
                json.WriteString(b.Id, maps[pad.SystemId].PositionOf(b.Id));
            }

            json.WriteEndObject();
        }
    }

    /// <summary>Every controller with a saved map (copies; changing them saves nothing).</summary>
    public IReadOnlyList<ControllerRecord> LoadAll()
    {
        lock (Gate)
        {
            return Read().Controllers
                .Select(c => new ControllerRecord(c.Key, c.Maps.ToDictionary(p => p.Key, p => p.Value.Copy())))
                .ToList();
        }
    }

    /// <summary>The map of one console for one controller: the saved one, or the standard layout. Null for a console with no picture.</summary>
    public ControllerMap? Get(ControllerKey key, string? systemId)
    {
        if (ControllerPads.For(systemId) is not { } pad)
        {
            return null;
        }

        lock (Gate)
        {
            var found = Read().Controllers.FirstOrDefault(c => c.Key == key);
            return found.Maps is not null && found.Maps.TryGetValue(pad.SystemId, out var map) ? map : ControllerMap.StartFor(pad, key);
        }
    }

    /// <summary>Saves one console's map for one controller (the standard layout removes its entry). False when it could not be written.</summary>
    public bool Save(ControllerKey key, ControllerMap map)
    {
        if (!key.IsValid)
        {
            return false;
        }

        lock (Gate)
        {
            var state = Read();
            var index = state.Controllers.FindIndex(c => c.Key == key);
            if (index < 0)
            {
                if (map.IsDefault)
                {
                    return true;
                }

                if (state.Controllers.Count >= MaxControllers)
                {
                    return false;
                }

                state.Controllers.Add((key, new Dictionary<string, ControllerMap>()));
                index = state.Controllers.Count - 1;
            }

            var maps = state.Controllers[index].Maps;
            if (map.IsDefault)
            {
                maps.Remove(map.Pad.SystemId);
            }
            else
            {
                maps[map.Pad.SystemId] = map.Copy();
            }

            if (maps.Count == 0)
            {
                state.Controllers.RemoveAt(index);
            }

            return Write(state);
        }
    }

    /// <summary>
    /// The 0.6.31 maps (one per console, for player 1) go to the first connected controller (the one on the lowest event number:
    /// player 1's on a box with one pad), unless it has a map for that console already, and the file is rewritten without them.
    /// Nothing happens while no controller is connected. True when the file was rewritten.
    /// </summary>
    public bool AdoptLegacy(ControllerKey? first)
    {
        if (first is null || !first.IsValid)
        {
            return false;
        }

        lock (Gate)
        {
            var state = Read();
            if (state.Legacy.Count == 0)
            {
                return false;
            }

            var index = state.Controllers.FindIndex(c => c.Key == first);
            if (index < 0 && state.Controllers.Count >= MaxControllers)
            {
                return false;
            }

            if (index < 0)
            {
                state.Controllers.Add((first, new Dictionary<string, ControllerMap>()));
                index = state.Controllers.Count - 1;
            }

            foreach (var (id, map) in state.Legacy)
            {
                state.Controllers[index].Maps.TryAdd(id, map);
            }

            state.Legacy.Clear();
            return Write(state);
        }
    }

    /// <summary>True while 0.6.31 maps are waiting for a controller.</summary>
    public bool LegacyPending
    {
        get
        {
            lock (Gate)
            {
                return Read().Legacy.Count > 0;
            }
        }
    }
}
