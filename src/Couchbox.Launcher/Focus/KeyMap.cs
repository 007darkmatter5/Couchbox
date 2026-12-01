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

        // BrowserBack is the remote Back key. Handling it here keeps the
        // browser from walking its own history into a second copy of a page.
        if (hardware is "BrowserBack" || value is "BrowserBack" or "GoBack")
        {
            return NavCommand.Back;
        }

        return value switch
        {
            "ArrowLeft" => NavCommand.Left,
            "ArrowRight" => NavCommand.Right,
            "ArrowUp" => NavCommand.Up,
            "ArrowDown" => NavCommand.Down,
            "Enter" or "NumpadEnter" => NavCommand.Select,
            "Escape" or "Backspace" => NavCommand.Back,
            "Favorite" => NavCommand.Favorite,
            _ => null,
        };
    }

    /// <summary>
    /// A held Enter repeats after the screen has already changed. That second
    /// press would activate whatever the new page focused.
    /// </summary>
    public static bool HeldSelect(bool repeat, string? key, string? code) =>
        repeat && From(key, code) == NavCommand.Select;
}
