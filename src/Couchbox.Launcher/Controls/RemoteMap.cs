using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Controls;

/// <summary>What a TV remote button can be set to. Mouse and controller buttons keep their own five (<see cref="ControlAction"/>).</summary>
public enum RemoteAction
{
    Select,
    Back,
    Home,
    Settings,
    NextPage,
    PreviousPage,
    Nothing,
}

public static class RemoteActions
{
    /// <summary>The choices, in the order the TV steps through them.</summary>
    public static IReadOnlyList<RemoteAction> All { get; } =
        [RemoteAction.Select, RemoteAction.Back, RemoteAction.Home, RemoteAction.Settings, RemoteAction.NextPage, RemoteAction.PreviousPage, RemoteAction.Nothing];

    public static NavCommand? ToNav(this RemoteAction action) => action switch
    {
        RemoteAction.Select => NavCommand.Select,
        RemoteAction.Back => NavCommand.Back,
        RemoteAction.Home => NavCommand.Home,
        RemoteAction.Settings => NavCommand.OpenSettings,
        RemoteAction.NextPage => NavCommand.PageNext,
        RemoteAction.PreviousPage => NavCommand.PagePrevious,
        _ => null,
    };

    /// <summary>The words shown on the page and in the file.</summary>
    public static string Name(this RemoteAction action) => action switch
    {
        RemoteAction.NextPage => "Next page",
        RemoteAction.PreviousPage => "Previous page",
        _ => action.ToString(),
    };

    public static string Description(this RemoteAction action) => action switch
    {
        RemoteAction.Select => "Opens or presses whatever is highlighted.",
        RemoteAction.Back => "Goes back one screen.",
        RemoteAction.Home => "Goes straight to the Home screen.",
        RemoteAction.Settings => "Opens Settings.",
        RemoteAction.NextPage => "Turns to the next page of Settings.",
        RemoteAction.PreviousPage => "Turns to the previous page of Settings.",
        _ => "The button does nothing.",
    };

    /// <summary>The file word for an action ("nextpage"); also accepts the shown words.</summary>
    public static string FileWord(this RemoteAction action) => action.ToString().ToLowerInvariant();

    public static RemoteAction? Parse(string? word)
    {
        if (word is null)
        {
            return null;
        }

        foreach (var action in All)
        {
            if (string.Equals(action.ToString(), word, StringComparison.OrdinalIgnoreCase)
                || string.Equals(action.Name(), word, StringComparison.OrdinalIgnoreCase))
            {
                return action;
            }
        }

        return null;
    }
}

/// <summary>One line on the Remote buttons page: a name people know and the key names (DOM "key") the remote may send for it.</summary>
public sealed record RemoteButton(string Label, string[] Keys);

/// <summary>
/// The shared remote map (HDMI-CEC TV remote, Bluetooth remotes such as the Shield remote): key name -> action. The
/// defaults are exactly what KeyMap always did. The arrows and OK (Enter) are fixed and never in the map, so nobody can
/// lock themselves out. A map must keep a way out: at least one key on Back or Home.
/// </summary>
public static class RemoteKeys
{
    /// <summary>At most this many learned buttons are kept (stops a stuck button filling the file).</summary>
    public const int MaxLearned = 24;

    public const string Unsupported = "Unidentified";

    /// <summary>The default buttons and the keys each one covers. Same keys as the old KeyMap.</summary>
    public static IReadOnlyList<RemoteButton> Known { get; } =
    [
        new("Back", ["Escape", "BrowserBack", "GoBack"]),
        new("Home", ["BrowserHome", "GoHome"]),
        new("Menu", ["ContextMenu"]),
        new("Channel up", ["ChannelUp", "PageUp"]),
        new("Channel down", ["ChannelDown", "PageDown"]),
    ];

    public static Dictionary<string, RemoteAction> Defaults() => new()
    {
        ["Escape"] = RemoteAction.Back,
        ["BrowserBack"] = RemoteAction.Back,
        ["GoBack"] = RemoteAction.Back,
        ["BrowserHome"] = RemoteAction.Home,
        ["GoHome"] = RemoteAction.Home,
        ["ContextMenu"] = RemoteAction.Settings,
        ["PageUp"] = RemoteAction.PreviousPage,
        ["ChannelUp"] = RemoteAction.PreviousPage,
        ["PageDown"] = RemoteAction.NextPage,
        ["ChannelDown"] = RemoteAction.NextPage,
    };

    /// <summary>Arrows and OK always work as they do and are not in the map.</summary>
    public static bool IsFixed(string? key) => key is "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown" or "Enter" or "NumpadEnter";

    /// <summary>True for a key id the map may hold: a named key (or a code:/keycode: id), not fixed, not a typed character.</summary>
    public static bool IsLearnable(string? key) =>
        !string.IsNullOrEmpty(key) && key.Length <= 48 && key != Unsupported && !IsFixed(key)
        && key.Length > 1 && !key.Any(char.IsControl)
        && key is not ("Shift" or "Control" or "Alt" or "Meta" or "AltGraph" or "CapsLock" or "NumLock" or "ScrollLock" or "Fn" or "FnLock" or "OS" or "Hyper" or "Super"
            or "Dead" or "Process");

    public static bool HasWayOut(IReadOnlyDictionary<string, RemoteAction> map) =>
        map.Values.Any(a => a is RemoteAction.Back or RemoteAction.Home);

    /// <summary>A name people know for a key id: "Channel up", "Play/Pause", "Button 178" ...</summary>
    public static string Label(string key)
    {
        foreach (var known in Known)
        {
            if (known.Keys.Contains(key))
            {
                return known.Label;
            }
        }

        if (key.StartsWith("keycode:", StringComparison.Ordinal))
        {
            return "Button " + key["keycode:".Length..];
        }

        if (key.StartsWith("code:", StringComparison.Ordinal))
        {
            return "Button " + key["code:".Length..];
        }

        return key switch
        {
            "MediaPlayPause" => "Play/Pause",
            "MediaPlay" => "Play",
            "MediaPause" => "Pause",
            "MediaStop" => "Stop",
            "MediaTrackNext" => "Next track",
            "MediaTrackPrevious" => "Previous track",
            "MediaFastForward" => "Fast forward",
            "MediaRewind" => "Rewind",
            "AudioVolumeUp" => "Volume up",
            "AudioVolumeDown" => "Volume down",
            "AudioVolumeMute" => "Mute",
            "ColorF0Red" => "Red",
            "ColorF1Green" => "Green",
            "ColorF2Yellow" => "Yellow",
            "ColorF3Blue" => "Blue",
            "BrowserSearch" => "Search",
            "BrowserForward" => "Forward",
            "BrowserRefresh" => "Refresh",
            "BrowserStop" => "Stop loading",
            "BrowserFavorites" => "Favorites",
            "GoForward" => "Forward",
            "Info" => "Info",
            "Guide" => "Guide",
            "Settings" => "Settings button",
            _ => Spaced(key),
        };
    }

    private static string Spaced(string key)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < key.Length; i++)
        {
            if (i > 0 && char.IsUpper(key[i]) && !char.IsUpper(key[i - 1]))
            {
                sb.Append(' ');
            }

            sb.Append(i > 0 && sb.Length > 0 && sb[^1] == ' ' ? char.ToLowerInvariant(key[i]) : key[i]);
        }

        return sb.ToString();
    }
}
