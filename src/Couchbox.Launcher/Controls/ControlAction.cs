using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Controls;

/// <summary>What a mouse or controller button can be set to do.</summary>
public enum ControlAction
{
    Select,
    Back,
    Home,
    Settings,
    Nothing,
}

public enum MouseButton
{
    Left,
    Right,
    Middle,

    /// <summary>The side "back" button (DOM button 3).</summary>
    Back,

    /// <summary>The side "forward" button (DOM button 4).</summary>
    Forward,
}

/// <summary>Logical pad buttons. PadTable turns a Gamepad API index into one of these.</summary>
public enum PadButton
{
    A,
    B,
    X,
    Y,
    LB,
    RB,
    BackView,
    Start,
    Guide,
}

public static class ControlActions
{
    /// <summary>The navigation command for an action; Nothing has none.</summary>
    public static NavCommand? ToNav(this ControlAction action) => action switch
    {
        ControlAction.Select => NavCommand.Select,
        ControlAction.Back => NavCommand.Back,
        ControlAction.Home => NavCommand.Home,
        ControlAction.Settings => NavCommand.OpenSettings,
        _ => null,
    };

    /// <summary>
    /// The page sends "back", "home" or "settings" for a mouse button set to that action. Select is done in
    /// the page itself (it clicks the button under the pointer) and anything else is ignored.
    /// </summary>
    public static NavCommand? FromMouseWord(string? word) => word switch
    {
        "back" => NavCommand.Back,
        "home" => NavCommand.Home,
        "settings" => NavCommand.OpenSettings,
        _ => null,
    };
}
