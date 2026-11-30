namespace Couchbox.Launcher.Focus;

/// <summary>
/// One physical press can arrive from the input host and from the page.
/// The second copy of that same press is dropped. A later repeat is kept.
/// </summary>
public sealed class NavDeduper
{
    public const int EchoWindowMs = 400;
    private string? _action;
    private bool _fromHost;
    private long _at;

    public bool Accept(string action, bool fromHost, long nowMs)
    {
        if (_action == action && _fromHost != fromHost && nowMs - _at >= 0 && nowMs - _at < EchoWindowMs)
        {
            return false;
        }

        _action = action;
        _fromHost = fromHost;
        _at = nowMs;
        return true;
    }
}
