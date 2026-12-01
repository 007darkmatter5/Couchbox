namespace Couchbox.Launcher.Focus;

/// <summary>
/// One physical key can arrive from the page and from the keyboard reader.
/// Those two are the same press, whichever arrives second, with no time limit.
/// A pad press is its own press. A later press from the same place is kept.
/// </summary>
public sealed class NavDeduper
{
    private string? _action;
    private string? _origin;

    public bool Accept(string action, bool fromHost, long nowMs, string? source = null)
    {
        _ = nowMs;
        var origin = Origin(fromHost, source);
        if (origin == "pad")
        {
            return true;
        }

        if (_action == action && _origin is not null && _origin != origin)
        {
            _action = null;
            _origin = null;
            return false;
        }

        _action = action;
        _origin = origin;
        return true;
    }

    private static string Origin(bool fromHost, string? source)
    {
        if (string.Equals(source, "gamepad", StringComparison.Ordinal))
        {
            return "pad";
        }

        return fromHost ? "keyboard" : "page";
    }
}
