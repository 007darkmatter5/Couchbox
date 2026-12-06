namespace Couchbox.Launcher.Pin;

/// <summary>
/// Remembers, in memory only, that the PIN was entered during this visit to Settings. It is cleared
/// when the person goes back to the Home screen, after 10 minutes with no input, and on every restart.
/// </summary>
public sealed class PinSession
{
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private bool _unlocked;
    private DateTimeOffset _lastInput;

    public PinSession(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    public bool IsUnlocked
    {
        get
        {
            lock (_lock)
            {
                ExpireIfIdle();
                return _unlocked;
            }
        }
    }

    public void Unlock()
    {
        lock (_lock)
        {
            _unlocked = true;
            _lastInput = _time.GetUtcNow();
        }
    }

    public void Lock()
    {
        lock (_lock)
        {
            _unlocked = false;
        }
    }

    /// <summary>Any key or button press. Checks the idle limit first, so a long gap locks before the press counts.</summary>
    public void Touch()
    {
        lock (_lock)
        {
            ExpireIfIdle();
            _lastInput = _time.GetUtcNow();
        }
    }

    private void ExpireIfIdle()
    {
        if (_unlocked && _time.GetUtcNow() - _lastInput >= IdleLimit)
        {
            _unlocked = false;
        }
    }
}
