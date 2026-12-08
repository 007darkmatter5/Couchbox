namespace Couchbox.Launcher.Controls;

/// <summary>
/// The saved mouse and controller button maps. Each map must keep a way out: at least one button set to
/// Back or to Select, so nobody can lock themselves out with only a mouse or a pad.
/// </summary>
public sealed class ControlsMap
{
    private readonly Dictionary<MouseButton, ControlAction> _mouse = DefaultMouse();
    private readonly Dictionary<PadButton, ControlAction> _controller = DefaultController();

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

    public ControlsMap Clone()
    {
        var copy = new ControlsMap();
        copy.Replace(_mouse);
        copy.Replace(_controller);
        return copy;
    }
}
