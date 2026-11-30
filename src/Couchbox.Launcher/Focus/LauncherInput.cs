using Microsoft.AspNetCore.Components.Web;

namespace Couchbox.Launcher.Focus;

/// <summary>
/// Names the input host posts, turned into the same keys the shell already handles.
/// </summary>
public static class LauncherInput
{
    public static KeyboardEventArgs? KeyFor(string? action) => action switch
    {
        "Left" => new() { Key = "ArrowLeft" },
        "Right" => new() { Key = "ArrowRight" },
        "Up" => new() { Key = "ArrowUp" },
        "Down" => new() { Key = "ArrowDown" },
        "Select" => new() { Key = "Enter" },
        "Back" => new() { Key = "Escape" },
        "Home" => new() { Key = "F12" },
        "Favorite" => new() { Key = "Favorite" },
        _ => null,
    };
}
