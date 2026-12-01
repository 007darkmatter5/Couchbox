namespace Couchbox.Input;

/// <summary>
/// Repeats a held direction. The first press is emitted by the caller.
/// Further presses start after the initial delay and then at a steady rate.
/// </summary>
public sealed class DirectionHold
{
    public static readonly TimeSpan InitialDelay = TimeSpan.FromMilliseconds(350);
    public static readonly TimeSpan RepeatEvery = TimeSpan.FromMilliseconds(140);
    private readonly object _gate = new();
    private NavAction? _held;
    private DateTimeOffset _next;

    public NavAction? Held
    {
        get { lock (_gate) return _held; }
    }

    public void Set(NavAction? direction, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (direction == _held)
            {
                return;
            }

            _held = direction;
            _next = now + InitialDelay;
        }
    }

    public NavAction? Poll(DateTimeOffset now)
    {
        lock (_gate)
        {
            if (_held is null || now < _next)
            {
                return null;
            }

            var action = _held;
            _next = now + RepeatEvery;
            return action;
        }
    }
}