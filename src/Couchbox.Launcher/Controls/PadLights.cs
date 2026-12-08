namespace Couchbox.Launcher.Controls;

/// <summary>
/// Which pad buttons are held down right now, by picture-part name ("a", "lb", "start", "dpad-up" ...), for the
/// controller picture on the Controller buttons page. One per browser connection.
/// </summary>
public sealed class PadLights
{
    private readonly HashSet<string> _down = [];

    public event Action? Changed;

    public bool IsDown(string name)
    {
        lock (_down)
        {
            return _down.Contains(name);
        }
    }

    /// <summary>The picture-part name for a Gamepad API button index on a pad, or null if the button has no part.</summary>
    public static string? NameFor(string? padId, int index) => index switch
    {
        12 => "dpad-up",
        13 => "dpad-down",
        14 => "dpad-left",
        15 => "dpad-right",
        _ => PadTable.Lookup(padId, index) switch
        {
            PadButton.A => "a",
            PadButton.B => "b",
            PadButton.X => "x",
            PadButton.Y => "y",
            PadButton.LB => "lb",
            PadButton.RB => "rb",
            PadButton.BackView => "back",
            PadButton.Start => "start",
            PadButton.Guide => "guide",
            _ => null,
        },
    };

    public void Set(string? padId, int index, bool down)
    {
        if (NameFor(padId, index) is not { } name)
        {
            return;
        }

        bool changed;
        lock (_down)
        {
            changed = down ? _down.Add(name) : _down.Remove(name);
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }
}
