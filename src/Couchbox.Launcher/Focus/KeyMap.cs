namespace Couchbox.Launcher.Focus;

/// <summary>
/// Keyboard and remote mapping for the launcher. Arrows move, Enter selects, Esc and the remote's Back go back,
/// the remote's Home goes to the tiles, Menu (ContextMenu) opens Settings, and PageUp/PageDown
/// (the remote's ChannelUp/ChannelDown) turn the page of the Settings grid; every other screen ignores them.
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
        "Escape" or "BrowserBack" or "GoBack" => NavCommand.Back,
        "BrowserHome" or "GoHome" => NavCommand.Home,
        "ContextMenu" => NavCommand.OpenSettings,
        "PageUp" or "ChannelUp" => NavCommand.PagePrevious,
        "PageDown" or "ChannelDown" => NavCommand.PageNext,
        _ => null,
    };

    /// <summary>
    /// Keys the launcher neither acts on nor lets Chromium act on (Chromium would search, go forward or reload).
    /// Must match the swallow list in wwwroot/js/input.js.
    /// </summary>
    public static bool IsSwallowed(string? key) => key is "BrowserSearch" or "BrowserForward" or "BrowserRefresh"
        or "BrowserStop" or "BrowserFavorites" or "GoForward";

    /// <summary>A held key must not skip several levels; only the arrows repeat.</summary>
    public static bool IgnoreRepeat(NavCommand command) => command is NavCommand.Select or NavCommand.Back
        or NavCommand.Home or NavCommand.OpenSettings or NavCommand.PagePrevious or NavCommand.PageNext;
}
