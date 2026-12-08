namespace Couchbox.Launcher.Focus;

/// <summary>
/// Xbox-style standard gamepad mapping. A is button 0, B is button 1,
/// the d-pad is buttons 12-15, Start (Menu, +) is button 9 and opens Settings,
/// Guide (Home, Xbox, PS) is button 16 and goes back to the tiles, and the
/// left stick is axes 0 and 1. input.js only sends 9 and 16 for pads that
/// report the standard mapping, and skips 9 for the 8BitDo Pro 2.
/// </summary>
public static class GamepadMap
{
    public const double StickDeadzone = 0.5;

    public static NavCommand? FromButton(int index) => index switch
    {
        0 => NavCommand.Select,
        1 => NavCommand.Back,
        9 => NavCommand.OpenSettings,
        12 => NavCommand.Up,
        13 => NavCommand.Down,
        14 => NavCommand.Left,
        15 => NavCommand.Right,
        16 => NavCommand.Home,
        _ => null,
    };

    public static NavCommand? FromStick(double x, double y)
    {
        if (x <= -StickDeadzone)
        {
            return NavCommand.Left;
        }

        if (x >= StickDeadzone)
        {
            return NavCommand.Right;
        }

        if (y <= -StickDeadzone)
        {
            return NavCommand.Up;
        }

        if (y >= StickDeadzone)
        {
            return NavCommand.Down;
        }

        return null;
    }
}
