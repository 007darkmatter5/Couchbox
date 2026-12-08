namespace Couchbox.Launcher.Controls;

/// <summary>Where the mouse and controller button maps live. On the data partition, so they survive A/B updates.</summary>
public sealed class ControlsPaths
{
    public string Directory { get; init; } = "/var/lib/couchbox/controls";

    public string File => Path.Combine(Directory, "controls.json");

    public static ControlsPaths Default => new();
}
