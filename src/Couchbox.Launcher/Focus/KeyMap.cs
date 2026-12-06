namespace Couchbox.Launcher.Focus;

/// <summary>
/// Keyboard mapping for the launcher. Arrows move, Enter selects, Esc goes back.
/// </summary>
public static class KeyMap
{
    public static NavCommand? FromKey(string? key) => key switch
    {
        "ArrowLeft" => NavCommand.Left,
        "ArrowRight" => NavCommand.Right,
        "ArrowUp" => NavCommand.Up,
        "ArrowDown" => NavCommand.Down,
        "Enter" or "NumpadEnter" => NavCommand.Select,
        "Escape" => NavCommand.Back,
        _ => null,
    };
}
