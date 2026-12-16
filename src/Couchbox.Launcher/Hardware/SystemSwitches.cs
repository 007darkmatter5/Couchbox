using System.Text.Json;
using Couchbox.Launcher.Apps;

namespace Couchbox.Launcher.Hardware;

/// <summary>
/// systems.json in the Retro Games config folder: {"switches":{"snes":true,"nes":false}}. Only systems the person switched by hand
/// are in it. Strict and never throws; written through a temp file and a rename, readable by the launcher user only.
/// </summary>
public sealed class SystemSwitchStore(GamesPaths paths)
{
    public const int MaxBytes = 4096;

    public IReadOnlyDictionary<string, bool> Load()
    {
        var result = new Dictionary<string, bool>(StringComparer.Ordinal);
        try
        {
            var info = new FileInfo(paths.SystemsFile);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return result;
            }

            using var doc = JsonDocument.Parse(File.ReadAllBytes(paths.SystemsFile));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("switches", out var sw)
                && sw.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in sw.EnumerateObject())
                {
                    if (p.Value.ValueKind is JsonValueKind.True or JsonValueKind.False && ValidId(p.Name) && result.Count < 64)
                    {
                        result[p.Name] = p.Value.GetBoolean();
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            result.Clear();
        }

        return result;
    }

    public static bool ValidId(string id) => id.Length is > 0 and <= 32 && id.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');

    /// <summary>False when it could not be saved.</summary>
    public bool Save(IReadOnlyDictionary<string, bool> switches)
    {
        var temp = paths.SystemsFile + ".tmp";
        try
        {
            Directory.CreateDirectory(paths.ConfigDir);
            var body = JsonSerializer.Serialize(new { switches = switches.Where(p => ValidId(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal).ToDictionary(p => p.Key, p => p.Value) });
            File.WriteAllText(temp, body + "\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temp, paths.SystemsFile, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>One line of the Systems page.</summary>
/// <param name="Manual">True when the person switched this system by hand (a refresh never changes it).</param>
public sealed record SystemRow(string Id, string Name, SystemRating Rating, bool On, bool Manual)
{
    public SystemTag Tag => Rating.Tag;
}

/// <summary>
/// Which Retro Games systems are on. A system the person switched by hand keeps that switch for good; every other system follows the
/// default for its tag (Works on, Cautioned and Won't work off, "Checking" on). Visibility is a filter: nothing is rescanned.
/// </summary>
public sealed class SystemSwitches
{
    private readonly Func<IReadOnlyList<GameSystem>> _systems;
    private readonly HardwareService _hardware;
    private readonly Func<SystemNeeds?> _needs;
    private readonly SystemSwitchStore _store;
    private readonly Lock _lock = new();
    private Dictionary<string, bool>? _manual;

    public SystemSwitches(Func<IReadOnlyList<GameSystem>> systems, HardwareService hardware, Func<SystemNeeds?> needs, SystemSwitchStore store)
    {
        _systems = systems;
        _hardware = hardware;
        _needs = needs;
        _store = store;
        _hardware.Changed += () => Changed?.Invoke();
    }

    /// <summary>A switch or the tags changed: pages redraw and the grid filters again (no rescan).</summary>
    public event Action? Changed;

    private Dictionary<string, bool> Manual()
    {
        lock (_lock)
        {
            return _manual ??= new Dictionary<string, bool>(_store.Load());
        }
    }

    /// <summary>The detection (for the page's status and the Check this box again button).</summary>
    public HardwareService Hardware => _hardware;

    public IReadOnlyList<SystemRow> Rows()
    {
        var needs = _needs();
        var hardware = _hardware.Current;
        var manual = Manual();
        var rows = new List<SystemRow>();
        foreach (var s in _systems())
        {
            var rating = needs is null
                ? new SystemRating(hardware is null ? SystemTag.Checking : SystemTag.NotRated, hardware is null ? "Checking this box…" : "Couchbox hasn't rated this system for this kind of box yet.", null)
                : needs.Rate(s.Id, s.Name, hardware);
            bool isManual;
            bool on;
            lock (_lock)
            {
                isManual = manual.TryGetValue(s.Id, out on);
            }

            rows.Add(new SystemRow(s.Id, s.Name, rating, isManual ? on : rating.Tag.DefaultOn(), isManual));
        }

        return rows;
    }

    /// <summary>Is this system on? A system this class does not know (Retro Games added one later) is on.</summary>
    public bool IsOn(string systemId) => Rows().FirstOrDefault(r => r.Id == systemId)?.On ?? true;

    /// <summary>The ids of the systems that are switched off (everything else, including a system this list does not know, is on).</summary>
    public HashSet<string> OffIds() => Rows().Where(r => !r.On).Select(r => r.Id).ToHashSet();

    /// <summary>
    /// The systems of this list that are on (the Controller map shows only these). Never empty for a non-empty list: with every system
    /// off the whole list comes back, so a page that needs one never gets nothing.
    /// </summary>
    public IReadOnlyList<GameSystem> Visible(IReadOnlyList<GameSystem> systems)
    {
        var off = OffIds();
        var on = systems.Where(s => !off.Contains(s.Id)).ToList();
        return on.Count > 0 ? on : systems;
    }

    private bool _switchedSinceLook;

    /// <summary>True once after a person switched a system by hand: the Games page then shows the scan it already has, without looking again.</summary>
    public bool TakeSwitchedSinceLook()
    {
        lock (_lock)
        {
            var was = _switchedSinceLook;
            _switchedSinceLook = false;
            return was;
        }
    }

    /// <summary>Switches a system by hand. False when it could not be saved (the switch is then not changed).</summary>
    public bool Set(string systemId, bool on)
    {
        lock (_lock)
        {
            var copy = new Dictionary<string, bool>(Manual()) { [systemId] = on };
            if (!_store.Save(copy))
            {
                return false;
            }

            _manual = copy;
            _switchedSinceLook = true;
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>"2 of 3 on" for the Retro Games settings row.</summary>
    public string Summary()
    {
        var rows = Rows();
        return $"{rows.Count(r => r.On)} of {rows.Count} on";
    }
}
