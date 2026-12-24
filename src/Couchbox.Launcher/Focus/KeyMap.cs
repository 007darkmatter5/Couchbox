using Couchbox.Launcher.Controls;

namespace Couchbox.Launcher.Focus;

/// <summary>
/// Keyboard and remote mapping for the launcher. Arrows move and Enter selects, always. By default Esc and the remote's Back go back,
/// the remote's Home goes to the tiles, Menu (ContextMenu) opens Settings, and PageUp/PageDown
/// (the remote's ChannelUp/ChannelDown) turn the page of the Settings grid; every other screen ignores them.
/// Settings > Controls > Remote buttons can change those (see <see cref="RemoteKeys"/>).
/// </summary>
public static class KeyMap
{
    /// <summary>The arrows and OK, which no map changes.</summary>
    public static NavCommand? FromFixedKey(string? key) => key switch
    {
        "ArrowLeft" => NavCommand.Left,
        "ArrowRight" => NavCommand.Right,
        "ArrowUp" => NavCommand.Up,
        "ArrowDown" => NavCommand.Down,
        "Enter" or "NumpadEnter" or " " => NavCommand.Select, // Space only reaches here from Home (input.js)
        _ => null,
    };

    private static readonly ControlsMap Defaults = new();

    /// <summary>What a key does with the default remote map (the keys the launcher has always used).</summary>
    public static NavCommand? FromKey(string? key) => FromKey(key, null);

    /// <summary>
    /// What a key does. The arrows and OK are fixed; every other key follows the saved remote map (the defaults when
    /// there is none). A key the map does not know does nothing.
    /// </summary>
    public static NavCommand? FromKey(string? key, ControlsMap? map) =>
        FromFixedKey(key) ?? (key is null ? null : (map ?? Defaults).GetRemote(key).ToNav());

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
