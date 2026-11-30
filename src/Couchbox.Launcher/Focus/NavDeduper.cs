namespace Couchbox.Launcher.Focus;

/// <summary>
/// One physical press can arrive from the input host and from the page.
/// The second copy of that same press is dropped. A later repeat from the
/// same device is kept. On a slow VM the host copy can arrive more than a
/// second after the page saw the key, so the window is long enough for that.
/// </summary>
public sealed class NavDeduper
{
    public const int EchoWindowMs = 1500;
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
