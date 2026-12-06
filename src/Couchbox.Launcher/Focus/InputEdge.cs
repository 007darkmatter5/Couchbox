namespace Couchbox.Launcher.Focus;

/// <summary>
/// Rising-edge detector so a held button or stick does not repeat every frame.
/// </summary>
public sealed class InputEdge
{
    private readonly Dictionary<string, bool> _down = new();

    public bool Pressed(string id, bool down)
    {
        var was = _down.GetValueOrDefault(id);
        _down[id] = down;
        return down && !was;
    }
}
