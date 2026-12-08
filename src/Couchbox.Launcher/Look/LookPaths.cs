namespace Couchbox.Launcher.Look;

/// <summary>Where the Home background picture lives: the data partition, so it survives updates and rollbacks.</summary>
public sealed class LookPaths
{
    public const string DefaultDirectory = "/var/lib/couchbox/look";

    // COUCHBOX_LOOK_DIR is for the dev VM and the tests; the image never sets it.
    public string Directory { get; init; } =
        Environment.GetEnvironmentVariable("COUCHBOX_LOOK_DIR") is { Length: > 0 } dir ? dir : DefaultDirectory;

    public string Jpg => Path.Combine(Directory, "background.jpg");

    public string Png => Path.Combine(Directory, "background.png");

    public static LookPaths Default => new();
}
