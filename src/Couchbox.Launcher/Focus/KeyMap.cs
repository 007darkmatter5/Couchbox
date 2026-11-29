namespace Couchbox.Launcher.Focus;

/// <summary>
/// Browser keys that match the launcher actions. KEY_HOMEPAGE arrives as
/// BrowserHome / GoHome. The keyboard Home key (KEY_HOME) is not Home.
/// </summary>
public static class KeyMap
{
    public static NavCommand? From(string? key, string? code)
    {
        var value = key ?? "";
        var hardware = code ?? "";
        if (hardware is "F12" or "BrowserHome" || value is "F12" or "GoHome" or "BrowserHome" or "HomePage")
        {
            return NavCommand.Home;
        }

        return value switch
        {
            "ArrowLeft" => NavCommand.Left,
            "ArrowRight" => NavCommand.Right,
            "ArrowUp" => NavCommand.Up,
            "ArrowDown" => NavCommand.Down,
            "Enter" or "NumpadEnter" => NavCommand.Select,
            "Escape" or "Backspace" => NavCommand.Back,
            _ => null,
        };
    }
}
