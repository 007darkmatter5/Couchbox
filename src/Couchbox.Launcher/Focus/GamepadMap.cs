using Couchbox.Launcher.Controls;

namespace Couchbox.Launcher.Focus;

/// <summary>
/// Gamepad buttons to navigation. The d-pad (buttons 12-15) and the left stick (axes 0 and 1) only move and
/// are never remappable. Every other button goes through PadTable (page index -> logical button, per
/// controller id) and the saved controller map; defaults: A Select, B Back, Start Settings, Guide Home.
/// input.js sends only A, B and the d-pad for pads that do not report the "standard" mapping.
/// </summary>
public static class GamepadMap
{
    public const double StickDeadzone = 0.5;

    private static readonly ControlsMap Defaults = new();

    /// <summary>Default maps, any standard pad.</summary>
    public static NavCommand? FromButton(int index) => FromButton(index, null, null);

    public static NavCommand? FromButton(int index, string? padId, ControlsMap? map)
    {
        var move = index switch
        {
            12 => NavCommand.Up,
            13 => NavCommand.Down,
            14 => NavCommand.Left,
            15 => NavCommand.Right,
            _ => (NavCommand?)null,
        };
        if (move is not null)
        {
            return move;
        }

        if (PadTable.Lookup(padId, index) is not { } button)
        {
            return null;
        }

        var action = (map ?? Defaults).Get(button);

        // LB and RB turn the Settings page only while nobody gave them a job: a saved action always wins.
        if (action == ControlAction.Nothing && button is PadButton.LB or PadButton.RB)
        {
            return button == PadButton.LB ? NavCommand.PagePrevious : NavCommand.PageNext;
        }

        return action.ToNav();
    }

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
