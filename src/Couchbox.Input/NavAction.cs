namespace Couchbox.Input;

/// <summary>
/// The navigation vocabulary every input source speaks. CEC, IR, and RF
/// sources added later emit the same actions.
/// </summary>
public enum NavAction
{
    Up,
    Down,
    Left,
    Right,
    Select,
    Back,
    Home,
    Favorite,
    Menu,
    PlayPause,
    Stop,
    Next,
    Prev,
}

public readonly record struct SourceInfo(string SourceId, string? DeviceName, string? DevicePath);

public readonly record struct InputDeviceInfo(string Path, string Name, string Kind, bool Connected);
