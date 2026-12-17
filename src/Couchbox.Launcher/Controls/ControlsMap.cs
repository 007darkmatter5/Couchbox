namespace Couchbox.Launcher.Controls;

/// <summary>
/// The saved mouse and controller button maps. Each map must keep a way out: at least one button set to
/// Back or to Select, so nobody can lock themselves out with only a mouse or a pad.
/// </summary>
public sealed class ControlsMap
{
    private readonly Dictionary<MouseButton, ControlAction> _mouse = DefaultMouse();
    private readonly Dictionary<PadButton, ControlAction> _controller = DefaultController();
    private readonly Dictionary<string, RemoteAction> _remote = RemoteKeys.Defaults();
    private readonly List<string> _learned = [];

    public static Dictionary<MouseButton, ControlAction> DefaultMouse() => new()
    {
        [MouseButton.Left] = ControlAction.Select,
        [MouseButton.Right] = ControlAction.Back,
        [MouseButton.Middle] = ControlAction.Home,
        [MouseButton.Back] = ControlAction.Back,
        [MouseButton.Forward] = ControlAction.Nothing,
    };

    public static Dictionary<PadButton, ControlAction> DefaultController() => new()
    {
        [PadButton.A] = ControlAction.Select,
        [PadButton.B] = ControlAction.Back,
        [PadButton.X] = ControlAction.Nothing,
        [PadButton.Y] = ControlAction.Nothing,
        [PadButton.LB] = ControlAction.Nothing,
        [PadButton.RB] = ControlAction.Nothing,
        [PadButton.BackView] = ControlAction.Nothing,
        [PadButton.Start] = ControlAction.Settings,
        [PadButton.Guide] = ControlAction.Home,
    };

    public ControlAction Get(MouseButton button) => _mouse[button];

    public ControlAction Get(PadButton button) => _controller[button];

    /// <summary>Sets one mouse button. Returns false, changing nothing, if no Back or Select would be left.</summary>
    public bool TrySet(MouseButton button, ControlAction action) => TrySet(_mouse, button, action);

    /// <summary>Sets one pad button. Returns false, changing nothing, if no Back or Select would be left.</summary>
    public bool TrySet(PadButton button, ControlAction action) => TrySet(_controller, button, action);

    public void ResetMouse()
    {
        foreach (var (button, action) in DefaultMouse())
        {
            _mouse[button] = action;
        }
    }

    public void ResetController()
    {
        foreach (var (button, action) in DefaultController())
        {
            _controller[button] = action;
        }
    }

    /// <summary>True if the map has at least one Back or Select.</summary>
    public static bool HasWayOut<T>(IReadOnlyDictionary<T, ControlAction> map) where T : notnull =>
        map.Values.Any(a => a is ControlAction.Back or ControlAction.Select);

    private static bool TrySet<T>(Dictionary<T, ControlAction> map, T button, ControlAction action) where T : notnull
    {
        var old = map[button];
        map[button] = action;
        if (HasWayOut(map))
        {
            return true;
        }

        map[button] = old;
        return false;
    }

    /// <summary>Replaces a whole device map (already checked by the caller with HasWayOut).</summary>
    internal void Replace(IReadOnlyDictionary<MouseButton, ControlAction> mouse)
    {
        foreach (var (b, a) in mouse)
        {
            _mouse[b] = a;
        }
    }

    internal void Replace(IReadOnlyDictionary<PadButton, ControlAction> pad)
    {
        foreach (var (b, a) in pad)
        {
            _controller[b] = a;
        }
    }

    // ---- The TV remote (HDMI-CEC and Bluetooth remotes share one map) ----

    /// <summary>The action for a remote key; Nothing for a key the map does not know.</summary>
    public RemoteAction GetRemote(string? key) => key is not null && _remote.TryGetValue(key, out var a) ? a : RemoteAction.Nothing;

    public bool HasRemoteKey(string? key) => key is not null && _remote.ContainsKey(key);

    /// <summary>Every key in the map: the defaults first, then the buttons that were learned, in the order they were learned.</summary>
    public IReadOnlyList<string> RemoteKeyList => [.. RemoteKeys.Known.SelectMany(b => b.Keys).Where(_remote.ContainsKey), .. _learned];

    /// <summary>The keys the remote map covers (what the page must hand to the launcher).</summary>
    public IReadOnlyCollection<string> RemoteKeySet => _remote.Keys;

    /// <summary>The learned buttons (not one of the default five).</summary>
    public IReadOnlyList<string> LearnedKeys => _learned;

    /// <summary>
    /// Adds a button the remote sent that the map does not know yet, set to Nothing. False (nothing added) when the key
    /// cannot be used or too many were learned already; true when it was added or was already there.
    /// </summary>
    public bool LearnRemote(string key)
    {
        if (_remote.ContainsKey(key))
        {
            return true;
        }

        if (!RemoteKeys.IsLearnable(key) || _learned.Count >= RemoteKeys.MaxLearned)
        {
            return false;
        }

        _remote[key] = RemoteAction.Nothing;
        _learned.Add(key);
        return true;
    }

    /// <summary>Sets every key of one button. Returns false, changing nothing, if no Back or Home would be left (or the map has none of the keys).</summary>
    public bool TrySetRemote(IEnumerable<string> keys, RemoteAction action)
    {
        var list = keys.Where(k => _remote.ContainsKey(k)).ToList();
        if (list.Count == 0)
        {
            return false;
        }

        var old = list.ToDictionary(k => k, k => _remote[k]);
        foreach (var k in list)
        {
            _remote[k] = action;
        }

        if (RemoteKeys.HasWayOut(_remote))
        {
            return true;
        }

        foreach (var (k, a) in old)
        {
            _remote[k] = a;
        }

        return false;
    }

    public void ResetRemote()
    {
        _remote.Clear();
        _learned.Clear();
        foreach (var (k, a) in RemoteKeys.Defaults())
        {
            _remote[k] = a;
        }
    }

    /// <summary>Replaces the remote map (already checked by the caller with HasWayOut).</summary>
    internal void ReplaceRemote(IReadOnlyDictionary<string, RemoteAction> remote, IEnumerable<string> learned)
    {
        _remote.Clear();
        _learned.Clear();
        foreach (var (k, a) in remote)
        {
            _remote[k] = a;
        }

        _learned.AddRange(learned.Where(_remote.ContainsKey));
    }

    public ControlsMap Clone()
    {
        var copy = new ControlsMap();
        copy.Replace(_mouse);
        copy.Replace(_controller);
        copy.ReplaceRemote(_remote, _learned);
        return copy;
    }
}
