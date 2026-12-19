namespace Couchbox.Launcher.Controls;

/// <summary>One thing a button can be set to (or the Leave a game combo): its name and one plain sentence.</summary>
public sealed record ControlCommand(string Name, string Description);

/// <summary>
/// The one list of commands people can give a button, so the TV pages and the computer page say the same thing.
/// It is built from the real <see cref="ControlAction"/> values (a new action without words here fails a test) plus the
/// Leave a game hold combo, which is not a <see cref="ControlAction"/>. Search and Filter are not here: they cannot be assigned.
/// </summary>
public static class ControlCommands
{
    public const string HeadingText = "What each choice does";

    /// <summary>The fixed things no setting changes; shown as a short note under the list.</summary>
    public const string FixedText = "The D-pad always moves the highlight. In a game, the Xbox/Guide button and Home also leave; Back and Esc stay inside the game. " + PagingText;

    /// <summary>A note line, not a choice: LB and RB fall back to paging Settings while set to Nothing (see GamepadMap).</summary>
    public const string PagingText = "LB and RB turn the page in Settings while they are set to Nothing.";

    public const string LeaveName = "Leave a game";

    public const string LeaveDescription =
        "Hold the two buttons together for 2 seconds to end the game and go back to Couchbox (Start + Select, LB + RB, or your own two buttons).";

    /// <summary>The choices a button can be set to, in the order the TV steps through them.</summary>
    public static IReadOnlyList<ControlAction> Actions { get; } =
        [ControlAction.Select, ControlAction.Back, ControlAction.Home, ControlAction.Settings, ControlAction.Nothing];

    public static ControlCommand Leave { get; } = new(LeaveName, LeaveDescription);

    public static string Description(ControlAction action) => action switch
    {
        ControlAction.Select => "Opens or presses whatever is highlighted.",
        ControlAction.Back => "Goes back one screen.",
        ControlAction.Home => "Goes straight to the Home screen.",
        ControlAction.Settings => "Opens Settings.",
        ControlAction.Nothing => "The button does nothing.",
        _ => string.Empty,
    };

    /// <summary>The button actions, then Leave a game when asked for.</summary>
    public static IReadOnlyList<ControlCommand> All(bool includeLeave = true)
    {
        var list = Actions.Select(a => new ControlCommand(a.ToString(), Description(a))).ToList();
        if (includeLeave)
        {
            list.Add(Leave);
        }

        return list;
    }

    /// <summary>The word the computer page posts for an action (and shows in its list). Null when it is not one of the five.</summary>
    public static ControlAction? Parse(string? word)
    {
        foreach (var action in Actions)
        {
            if (string.Equals(action.ToString(), word, StringComparison.Ordinal))
            {
                return action;
            }
        }

        return null;
    }
}
