using System.Text.Json;

namespace Couchbox.Launcher.Controls;

/// <summary>
/// Loads and saves the button maps (controls.json). Never throws to the UI: anything missing, unreadable
/// or unknown falls back to the defaults for that entry; a stored map without a way out falls back to the
/// defaults for that device.
/// </summary>
public sealed class ControlsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly string[] MouseKeys = ["left", "right", "middle", "back", "forward"];
    private static readonly string[] PadKeys = ["a", "b", "x", "y", "lb", "rb", "backView", "start", "guide"];

    private readonly ControlsPaths _paths;
    private readonly object _lock = new();
    private ControlsMap _current;

    public ControlsStore(ControlsPaths paths)
    {
        _paths = paths;
        _current = Load();
    }

    /// <summary>Raised after a save, so the page can push the new maps to JS.</summary>
    public event Action? Changed;

    /// <summary>The maps in use. Change them by editing a copy (Clone) and calling Save.</summary>
    public ControlsMap Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    /// <summary>Reads the file; always returns a valid map.</summary>
    public ControlsMap Load()
    {
        var map = new ControlsMap();
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(_paths.File));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return map;
            }

            var mouse = ControlsMap.DefaultMouse();
            if (Section(root, "mouse") is { } m)
            {
                foreach (var (key, button) in MouseKeys.Zip(Enum.GetValues<MouseButton>()))
                {
                    if (Word(m, key) is { } a)
                    {
                        mouse[button] = a;
                    }
                }
            }

            var pad = ControlsMap.DefaultController();
            if (Section(root, "controller") is { } c)
            {
                foreach (var (key, button) in PadKeys.Zip(Enum.GetValues<PadButton>()))
                {
                    if (Word(c, key) is { } a)
                    {
                        pad[button] = a;
                    }
                }
            }

            var remote = RemoteKeys.Defaults();
            var learned = new List<string>();
            if (Section(root, "remote") is { } r)
            {
                foreach (var property in r.EnumerateObject())
                {
                    var key = property.Name;
                    var action = property.Value.ValueKind == JsonValueKind.String ? RemoteActions.Parse(property.Value.GetString()) : null;
                    if (action is null || RemoteKeys.IsFixed(key) || (!remote.ContainsKey(key) && (!RemoteKeys.IsLearnable(key) || learned.Count >= RemoteKeys.MaxLearned)))
                    {
                        continue;
                    }

                    if (!remote.ContainsKey(key))
                    {
                        learned.Add(key);
                    }

                    remote[key] = action.Value;
                }
            }

            if (RemoteKeys.HasWayOut(remote))
            {
                map.ReplaceRemote(remote, learned);
            }

            if (ControlsMap.HasWayOut(mouse))
            {
                map.Replace(mouse);
            }

            if (ControlsMap.HasWayOut(pad))
            {
                map.Replace(pad);
            }
        }
        catch (Exception)
        {
            return new ControlsMap();
        }

        return map;
    }

    /// <summary>Makes this map current and writes it. A write failure keeps the map for this run.</summary>
    public void Save(ControlsMap map)
    {
        lock (_lock)
        {
            _current = map;
            try
            {
                Write(map);
            }
            catch (Exception)
            {
                Console.WriteLine("couchbox-launcher: could not save the button maps; keeping them until restart");
            }
        }

        Changed?.Invoke();
    }

    private static JsonElement? Section(JsonElement root, string name) =>
        root.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Object ? e : null;

    private static ControlAction? Word(JsonElement section, string key)
    {
        if (!section.TryGetProperty(key, out var e) || e.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = e.GetString();
        foreach (var action in Enum.GetValues<ControlAction>())
        {
            if (string.Equals(action.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                return action;
            }
        }

        return null;
    }

    private void Write(ControlsMap map)
    {
        if (!System.IO.Directory.Exists(_paths.Directory))
        {
            if (OperatingSystem.IsWindows())
            {
                System.IO.Directory.CreateDirectory(_paths.Directory);
            }
            else
            {
                System.IO.Directory.CreateDirectory(
                    _paths.Directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        var remote = new Dictionary<string, string>();
        foreach (var key in map.RemoteKeyList)
        {
            remote[key] = map.GetRemote(key).FileWord();
        }

        var data = new Dictionary<string, object>
        {
            ["version"] = 1,
            ["mouse"] = MouseKeys.Zip(Enum.GetValues<MouseButton>())
                .ToDictionary(p => p.First, p => Name(map.Get(p.Second))),
            ["controller"] = PadKeys.Zip(Enum.GetValues<PadButton>())
                .ToDictionary(p => p.First, p => Name(map.Get(p.Second))),
            ["remote"] = remote,
        };

        var temp = Path.Combine(_paths.Directory, "controls.json.tmp");
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temp, options))
        {
            JsonSerializer.Serialize(stream, data, Json);
        }

        System.IO.File.Move(temp, _paths.File, overwrite: true);
    }

    private static string Name(ControlAction a) => a.ToString().ToLowerInvariant();
}
