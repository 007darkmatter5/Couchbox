namespace Couchbox.Launcher.Share;

/// <summary>Where the "Help improve Couchbox" choice lives. On the data partition, so it survives A/B updates.</summary>
public sealed class ShareChoicePaths
{
    public string Directory { get; init; } = "/var/lib/couchbox/share";

    public string ChoiceFile => Path.Combine(Directory, "choice.json");

    /// <summary>Items waiting to be sent, one JSON file each.</summary>
    public string QueueDir => Path.Combine(Directory, "queue");

    /// <summary>Last heartbeat success, recent send times and the retry backoff.</summary>
    public string StateFile => Path.Combine(Directory, "send-state.json");

    public static ShareChoicePaths Default => new();
}
