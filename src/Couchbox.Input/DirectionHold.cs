namespace Couchbox.Input;

/// <summary>
/// Repeats a held direction. The first press is emitted by the caller.
/// Further presses start after the initial delay and then at a steady rate.
/// </summary>
public sealed class DirectionHold
{
    public static readonly TimeSpan InitialDelay = TimeSpan.FromMilliseconds(350);
    public static readonly TimeSpan RepeatEvery = TimeSpan.FromMilliseconds(140);
    private NavAction? _held;
    private DateTimeOffset _next;

    public NavAction? Held => _held;

    public void Set(NavAction? direction, DateTimeOffset now)
    {
        if (direction == _held)
        {
            return;
        }

        _held = direction;
        _next = now + InitialDelay;
    }

    public NavAction? Poll(DateTimeOffset now)
    {
        if (_held is null || now < _next)
        {
            return null;
        }

        _next = now + RepeatEvery;
        return _held;
    }
}