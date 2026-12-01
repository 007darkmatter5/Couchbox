using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Updates;

public enum UpdateState
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Installing,
    Restarting,
    CheckFailed,
    InstallFailed,
    RolledBack,
}

/// <summary>What the Settings screen shows. Percent is only meaningful while downloading.</summary>
public sealed record UpdateStatus(UpdateState State, string? Version = null, int Percent = 0)
{
    public static UpdateStatus Idle { get; } = new(UpdateState.Idle);

    public bool Busy => State is UpdateState.Checking or UpdateState.Downloading
        or UpdateState.Installing or UpdateState.Restarting;
}

/// <summary>The only place that turns a status into words a child can read.</summary>
public static class StatusText
{
    public static string Message(UpdateStatus status) => status.State switch
    {
        UpdateState.Idle => string.Empty,
        UpdateState.Checking => "Checking…",
        UpdateState.UpToDate => "Up to date",
        UpdateState.Available => $"Version {status.Version} is ready",
        UpdateState.Downloading => $"Downloading… {Math.Clamp(status.Percent, 0, 100)}%",
        UpdateState.Installing => "Installing…",
        UpdateState.Restarting => "Restarting to finish",
        UpdateState.CheckFailed => "Couldn't check right now. Try again later.",
        UpdateState.InstallFailed => "Couldn't update right now. Try again later.",
        UpdateState.RolledBack =>
            $"The last update didn't work, so Couchbox went back to version {status.Version}.",
        _ => string.Empty,
    };
}

/// <summary>status.json, written by the root updater and read by the launcher.</summary>
public sealed class StatusFile
{
    public const string Checking = "checking";
    public const string Downloading = "downloading";
    public const string Installing = "installing";
    public const string Restarting = "restarting";
    public const string UpToDate = "up-to-date";
    public const string CheckFailed = "check-failed";
    public const string Failed = "failed";

    /// <summary>Active states must be refreshed by the writer or they are treated as dead.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(90);

    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("percent")]
    public int Percent { get; set; }

    /// <summary>Unix seconds.</summary>
    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }

    public bool IsActive => State is Checking or Downloading or Installing or Restarting;

    public UpdateStatus ToStatus() => State switch
    {
        Checking => new UpdateStatus(UpdateState.Checking),
        Downloading => new UpdateStatus(UpdateState.Downloading, Version, Percent),
        Installing => new UpdateStatus(UpdateState.Installing, Version),
        Restarting => new UpdateStatus(UpdateState.Restarting, Version),
        UpToDate => new UpdateStatus(UpdateState.UpToDate),
        CheckFailed => new UpdateStatus(UpdateState.CheckFailed),
        Failed => new UpdateStatus(UpdateState.InstallFailed, Version),
        _ => UpdateStatus.Idle,
    };

    public static StatusFile? Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<StatusFile>(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Picks what to show. A live active status from the root service wins.
    /// A finished one wins if it is newer than the last thing this process did.
    /// Otherwise the launcher's own status stands.
    /// </summary>
    public static UpdateStatus Resolve(UpdateStatus local, DateTimeOffset localAt, StatusFile? root, DateTimeOffset now)
    {
        if (root is null || string.IsNullOrEmpty(root.State))
        {
            return local;
        }

        var rootAt = DateTimeOffset.FromUnixTimeSeconds(root.UpdatedAt);
        if (root.IsActive)
        {
            return now - rootAt <= StaleAfter ? root.ToStatus() : local;
        }

        return rootAt >= localAt ? root.ToStatus() : local;
    }
}
