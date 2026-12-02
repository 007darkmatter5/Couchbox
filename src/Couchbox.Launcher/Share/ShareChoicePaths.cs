namespace Couchbox.Launcher.Share;

/// <summary>Where the "Help improve Couchbox" choice lives. On the data partition, so it survives A/B updates.</summary>
public sealed class ShareChoicePaths
{
    public string Directory { get; init; } = "/var/lib/couchbox/share";

    public string ChoiceFile => Path.Combine(Directory, "choice.json");

    public static ShareChoicePaths Default => new();
}
