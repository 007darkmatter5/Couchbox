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
    /// <summary>Old name for the activate step (0.4.6 writers). New writers use Finishing.</summary>
    Installing,
    Saving,
    Verifying,
    Finishing,
    Restarting,
    CheckFailed,
    InstallFailed,
    RolledBack,
    /// <summary>GitHub's anonymous request limit was hit. Not busy: the person can try again.</summary>
    RateLimited,
    /// <summary>Update now is installing app updates (Retro Games) before it asks for the Couchbox update.</summary>
    UpdatingApps,
}

/// <summary>
/// What the Settings screen shows. Percent is only meaningful while downloading or saving;
/// a negative percent means "not known". ElapsedSeconds counts the saving step,
/// StalledSeconds is how long the stick has written nothing (0 = not stalled).
/// </summary>
public sealed record UpdateStatus(
    UpdateState State,
    string? Version = null,
    int Percent = 0,
    int ElapsedSeconds = 0,
    int StalledSeconds = 0,
    int RetryMinutes = 0,
    long SavedListAt = 0,
    IReadOnlyList<VersionNotes>? Notes = null,
    string? AppName = null)
{
    public static UpdateStatus Idle { get; } = new(UpdateState.Idle);

    public bool Busy => State is UpdateState.Checking or UpdateState.Downloading
        or UpdateState.Installing or UpdateState.Saving or UpdateState.Verifying
        or UpdateState.Finishing or UpdateState.Restarting or UpdateState.UpdatingApps;

    /// <summary>The Settings screen draws a bar only while this is true.</summary>
    public bool HasPercent => State is UpdateState.Downloading or UpdateState.Saving or UpdateState.UpdatingApps && Percent >= 0;

    public int ClampedPercent => Math.Clamp(Percent, 0, 100);
}

/// <summary>The only place that turns a status into words a child can read.</summary>
public static class StatusText
{
    public const string UpToDate = "Up to date";

    public static string Message(UpdateStatus status, TimeZoneInfo? zone = null) => status.State switch
    {
        UpdateState.Idle => string.Empty,
        UpdateState.Checking => "Checking…",
        UpdateState.UpToDate => UpToDate + SavedNote(status, zone),
        UpdateState.Available => $"Version {status.Version} is ready" + SavedNote(status, zone),
        UpdateState.Downloading => $"Downloading… {status.ClampedPercent}%",
        UpdateState.Installing => "Installing…",
        UpdateState.Saving => Saving(status),
        UpdateState.Verifying => "Verifying…",
        UpdateState.Finishing => "Finishing the install… please don't unplug.",
        UpdateState.Restarting => "Restarting to finish",
        UpdateState.CheckFailed => "Couldn't check right now. Try again later.",
        UpdateState.InstallFailed => "Couldn't update right now. Try again later.",
        UpdateState.RateLimited => RateLimited(status.RetryMinutes),
        UpdateState.UpdatingApps => $"Updating {status.AppName ?? "your apps"}… {status.ClampedPercent}%",
        UpdateState.RolledBack =>
            $"The last update didn't work, so Couchbox went back to version {status.Version}.",
        _ => string.Empty,
    };

    /// <summary>How long a write must make no progress before the text says the stick is slow.</summary>
    public static readonly TimeSpan StalledAfter = TimeSpan.FromSeconds(60);

    /// <summary>Said after "Up to date" or "Version X is ready" when no update list address answered and the saved list was used. The date is in the box's local time zone.</summary>
    private static string SavedNote(UpdateStatus status, TimeZoneInfo? zone) => status.SavedListAt > 0
        ? ". Couldn't reach the update list, so this uses the one saved on "
            + TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(status.SavedListAt), zone ?? TimeZoneInfo.Local).ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture)
            + "."
        : string.Empty;

    private static string RateLimited(int minutes)
    {
        var n = Math.Max(1, minutes);
        return $"GitHub is busy right now. Try again in {n} {(n == 1 ? "minute" : "minutes")}.";
    }

    private static string Saving(UpdateStatus status)
    {
        var text = status.StalledSeconds >= StalledAfter.TotalSeconds
            ? "Still saving… the USB stick is slow. Please don't unplug."
            : "Saving the update… this can take several minutes. Please don't unplug.";
        var minutes = status.ElapsedSeconds / 60;
        return minutes >= 1 ? $"{text} ({minutes} min)" : text;
    }
}

/// <summary>status.json, written by the root updater and read by the launcher.</summary>
public sealed class StatusFile
{
    public const string Checking = "checking";
    public const string Downloading = "downloading";
    /// <summary>Old name for the activate step; 0.4.7 writes "finishing".</summary>
    public const string Installing = "installing";
    public const string Saving = "saving";
    public const string Verifying = "verifying";
    public const string Finishing = "finishing";
    public const string Restarting = "restarting";
    public const string UpToDate = "up-to-date";
    public const string CheckFailed = "check-failed";
    public const string Failed = "failed";
    public const string RateLimited = "rate-limited";

    /// <summary>Active states must be refreshed by the writer or they are treated as dead.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(90);

    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("percent")]
    public int Percent { get; set; }

    /// <summary>Seconds since the saving step began. Absent (0) in older files.</summary>
    [JsonPropertyName("elapsedSeconds")]
    public int ElapsedSeconds { get; set; }

    /// <summary>Seconds the write counter has not moved, 0 unless the stick is stalling. Absent in older files.</summary>
    [JsonPropertyName("stalledSeconds")]
    public int StalledSeconds { get; set; }

    /// <summary>Minutes until GitHub's limit resets, for "rate-limited". Absent (0) otherwise and in older files.</summary>
    [JsonPropertyName("retryMinutes")]
    public int RetryMinutes { get; set; }

    /// <summary>Unix seconds the saved update list was saved, when no list address answered and it was used. Absent (0) otherwise and in older files.</summary>
    [JsonPropertyName("savedListAt")]
    public long SavedListAt { get; set; }

    /// <summary>A "Checking…" that nothing refreshes (no live root status behind it) expires after this.</summary>
    public static readonly TimeSpan LocalCheckingExpiresAfter = TimeSpan.FromSeconds(60);

    /// <summary>Unix seconds.</summary>
    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }

    public bool IsActive => State is Checking or Downloading or Installing or Saving or Verifying
        or Finishing or Restarting;

    public UpdateStatus ToStatus() => State switch
    {
        Checking => new UpdateStatus(UpdateState.Checking),
        Downloading => new UpdateStatus(UpdateState.Downloading, Version, Percent),
        Installing => new UpdateStatus(UpdateState.Installing, Version),
        Saving => new UpdateStatus(UpdateState.Saving, Version, Percent, ElapsedSeconds, StalledSeconds),
        Verifying => new UpdateStatus(UpdateState.Verifying, Version),
        Finishing => new UpdateStatus(UpdateState.Finishing, Version),
        Restarting => new UpdateStatus(UpdateState.Restarting, Version),
        UpToDate => new UpdateStatus(UpdateState.UpToDate, SavedListAt: SavedListAt),
        CheckFailed => new UpdateStatus(UpdateState.CheckFailed),
        Failed => new UpdateStatus(UpdateState.InstallFailed, Version),
        RateLimited => new UpdateStatus(UpdateState.RateLimited, RetryMinutes: RetryMinutes),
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
    /// A finished one wins if it is not older than the last thing this process did (compared to the
    /// second, as root timestamps are truncated to whole seconds).
    /// Otherwise the launcher's own status stands.
    /// </summary>
    public static UpdateStatus Resolve(UpdateStatus local, DateTimeOffset localAt, StatusFile? root, DateTimeOffset now)
    {
        var picked = Pick(local, localAt, root, now);

        // "Checking…" must never last long. If what we would show is this launcher's own Checking and
        // it is older than LocalCheckingExpiresAfter, nothing live is behind it: the check hung, or the
        // root updater (Update now) stamped "checking" and then died. That includes a root "checking"
        // older than StaleAfter, which falls back to the local Checking above. Update now starts with a
        // check, so it ends as CheckFailed (not InstallFailed): the request never got as far as an install.
        if (ReferenceEquals(picked, local) && local.State == UpdateState.Checking
            && now - localAt > LocalCheckingExpiresAfter)
        {
            return new UpdateStatus(UpdateState.CheckFailed);
        }

        return picked;
    }

    private static UpdateStatus Pick(UpdateStatus local, DateTimeOffset localAt, StatusFile? root, DateTimeOffset now)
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

        // root.UpdatedAt is whole unix seconds (truncated), localAt has sub-second precision. A root that
        // finished within the same second as the local status (a 304 or local feed answers in ~0.2 s)
        // would otherwise look older and lose to a stale "Checking". Compare at second granularity.
        return rootAt.AddSeconds(1) > localAt ? root.ToStatus() : local;
    }
}
