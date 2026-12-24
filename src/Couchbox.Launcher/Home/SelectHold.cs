namespace Couchbox.Launcher.HomeTiles;

/// <summary>
/// Tells a tap of Select from a long press (0.6.68). A press starts a timer; if the button is let go first it was a tap, if the timer
/// fires first it was a hold (reorder mode) and the release that follows does nothing. Key repeat and a second source pressed while
/// one is held are ignored, so it works for a repeating keyboard/CEC key and a pad button that never repeats.
/// </summary>
public sealed class SelectHold : IDisposable
{
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(600);

    private readonly object _lock = new();
    private readonly Func<TimeSpan, Action, IDisposable> _schedule;
    private readonly TimeSpan _delay;
    private readonly Action _onHold;
    private string? _source;
    private bool _fired;
    private IDisposable? _timer;

    /// <param name="onHold">Called (on the timer's thread) when a press lasts as long as <paramref name="delay"/>.</param>
    /// <param name="schedule">Starts a one-shot timer; null uses a real one. Tests pass their own.</param>
    public SelectHold(Action onHold, TimeSpan? delay = null, Func<TimeSpan, Action, IDisposable>? schedule = null)
    {
        _onHold = onHold;
        _delay = delay ?? DefaultDelay;
        _schedule = schedule ?? ((span, action) => new Timer(_ => action(), null, span, Timeout.InfiniteTimeSpan));
    }

    /// <summary>True from the press until the release.</summary>
    public bool IsDown
    {
        get
        {
            lock (_lock)
            {
                return _source is not null;
            }
        }
    }

    /// <summary>A press of <paramref name="source"/> (e.g. "key:Enter", "pad:0"). Returns false when it is a repeat or another source is already down.</summary>
    public bool Press(string source)
    {
        lock (_lock)
        {
            if (_source is not null)
            {
                return false;
            }

            _source = source;
            _fired = false;
            _timer = _schedule(_delay, Fire);
            return true;
        }
    }

    /// <summary>The release of <paramref name="source"/>: Tap (let go early), Held (a hold already fired) or None (not the pressed source).</summary>
    public HoldResult Release(string source)
    {
        lock (_lock)
        {
            if (_source != source)
            {
                return HoldResult.None;
            }

            var held = _fired;
            Reset();
            return held ? HoldResult.Held : HoldResult.Tap;
        }
    }

    /// <summary>Forgets a press without a result (the page changed, the window lost focus).</summary>
    public void Cancel()
    {
        lock (_lock)
        {
            Reset();
        }
    }

    private void Fire()
    {
        lock (_lock)
        {
            if (_source is null || _fired)
            {
                return;
            }

            _fired = true;
        }

        _onHold();
    }

    private void Reset()
    {
        _timer?.Dispose();
        _timer = null;
        _source = null;
        _fired = false;
    }

    public void Dispose() => Cancel();
}

public enum HoldResult
{
    None,
    Tap,
    Held,
}
