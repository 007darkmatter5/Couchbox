namespace Couchbox.Input;

/// <summary>
/// Turns hat axes and the left stick into one direction at a time.
/// A new action is returned only when the direction changes.
/// </summary>
public sealed class AxisTracker
{
    public const int StickDeadzone = 16000;
    private readonly ushort _x = KeyCodes.Require("ABS_X");
    private readonly ushort _y = KeyCodes.Require("ABS_Y");
    private readonly ushort _hatX = KeyCodes.Require("ABS_HAT0X");
    private readonly ushort _hatY = KeyCodes.Require("ABS_HAT0Y");
    private NavAction? _hat;
    private NavAction? _stick;

    public NavAction? Apply(ushort code, int value) =>
        TryApply(code, value, out var action) ? action : null;

    /// <summary>
    /// True when the direction changed, including a release back to center
    /// (<paramref name="action"/> is then null).
    /// </summary>
    public bool TryApply(ushort code, int value, out NavAction? action)
    {
        action = null;
        if (code == _hatX || code == _hatY)
        {
            var next = Hat(code, value);
            if (next == _hat)
            {
                return false;
            }

            _hat = next;
            action = next;
            return true;
        }

        if (code == _x || code == _y)
        {
            var next = Stick(code, value);
            if (next == _stick)
            {
                return false;
            }

            _stick = next;
            action = next;
            return true;
        }

        return false;
    }

    private NavAction? Hat(ushort code, int value)
    {
        if (value == 0)
        {
            return null;
        }

        if (code == _hatX)
        {
            return value < 0 ? NavAction.Left : NavAction.Right;
        }

        return value < 0 ? NavAction.Up : NavAction.Down;
    }

    private NavAction? Stick(ushort code, int value)
    {
        if (Math.Abs(value) <= StickDeadzone)
        {
            return null;
        }

        if (code == _x)
        {
            return value < 0 ? NavAction.Left : NavAction.Right;
        }

        return value < 0 ? NavAction.Up : NavAction.Down;
    }
}
