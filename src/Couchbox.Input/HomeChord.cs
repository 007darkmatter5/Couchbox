namespace Couchbox.Input;

/// <summary>
/// Guide is Home. Pads without a Guide button use Back+Start held for two seconds.
/// RetroArch opens the pad itself, so this process cannot stop Start from
/// reaching the game. Taking the pad exclusively would hide every other button too.
/// </summary>
public sealed class HomeChord
{
    public static readonly TimeSpan Hold = TimeSpan.FromSeconds(2);
    private readonly ushort _back;
    private readonly ushort _start;
    private bool _backDown;
    private bool _startDown;
    private DateTimeOffset? _since;
    private bool _sent;

    public HomeChord()
        : this(KeyCodes.Require("BTN_EAST"), KeyCodes.Require("BTN_START"))
    {
    }

    public HomeChord(ushort back, ushort start)
    {
        _back = back;
        _start = start;
    }

    /// <summary>
    /// Returns true once when the chord has been held long enough.
    /// </summary>
    public bool OnKey(ushort code, int value, DateTimeOffset now)
    {
        if (code == _back)
        {
            _backDown = value != 0;
        }
        else if (code == _start)
        {
            _startDown = value != 0;
        }
        else
        {
            return false;
        }

        if (_backDown && _startDown)
        {
            _since ??= now;
            return Poll(now);
        }

        _since = null;
        _sent = false;
        return false;
    }

    /// <summary>
    /// Call on a timer. Holding both buttons does not keep generating key events.
    /// </summary>
    public bool Poll(DateTimeOffset now)
    {
        if (!_backDown || !_startDown || _since is null || _sent)
        {
            return false;
        }

        if (now - _since.Value < Hold)
        {
            return false;
        }

        _sent = true;
        return true;
    }
}
