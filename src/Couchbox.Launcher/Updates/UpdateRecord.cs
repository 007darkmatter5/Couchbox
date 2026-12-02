using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Updates;

public sealed class PendingUpdate
{
    [JsonPropertyName("slot")]
    public string Slot { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;
}

public sealed class LastResult
{
    public const string Ok = "ok";
    public const string RolledBack = "rolled-back";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    /// <summary>The version that was tried.</summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    /// <summary>The version the box is running again after a rollback.</summary>
    [JsonPropertyName("backTo")]
    public string? BackTo { get; set; }
}

/// <summary>
/// state.json on the data partition, root-owned. It survives updates so the
/// box can tell, after a reboot, that an update it started did not stick.
/// </summary>
public sealed class UpdateRecord
{
    [JsonPropertyName("pending")]
    public PendingUpdate? Pending { get; set; }

    [JsonPropertyName("lastResult")]
    public LastResult? LastResult { get; set; }

    [JsonPropertyName("failed")]
    public List<string> Failed { get; set; } = [];

    /// <summary>Set when a rollback is first seen, cleared once it has been offered to Help improve Couchbox.</summary>
    [JsonPropertyName("rollbackUnreported")]
    public bool RollbackUnreported { get; set; }

    public IReadOnlySet<SemVer> FailedVersions()
    {
        var set = new HashSet<SemVer>();
        foreach (var text in Failed)
        {
            if (SemVer.TryParse(text, out var version))
            {
                set.Add(version);
            }
        }

        return set;
    }

    public static UpdateRecord Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<UpdateRecord>(File.ReadAllText(path)) ?? new UpdateRecord();
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return new UpdateRecord();
    }

    public void Save(string path) =>
        AtomicFile.Write(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>
    /// Called once per boot, before the health wait. If an update was pending
    /// for a slot other than the one that booted, the new version did not
    /// come up and the box went back by itself: remember that. Returns true
    /// when this boot is the trial boot of the pending update.
    /// </summary>
    public bool Reconcile(string bootedSlot, SemVer bootedVersion)
    {
        if (Pending is null)
        {
            return false;
        }

        if (Pending.Slot == bootedSlot && Pending.Version == bootedVersion.ToString())
        {
            return true;
        }

        if (Pending.Slot != bootedSlot)
        {
            LastResult = new LastResult
            {
                Kind = LastResult.RolledBack,
                Version = Pending.Version,
                BackTo = bootedVersion.ToString(),
            };
            RollbackUnreported = true;
            if (!Failed.Contains(Pending.Version))
            {
                Failed.Add(Pending.Version);
            }
        }

        // Same slot but another version means the record is stale. Drop it.
        Pending = null;
        return false;
    }

    public void Succeeded()
    {
        if (Pending is not null)
        {
            LastResult = new LastResult { Kind = LastResult.Ok, Version = Pending.Version };
            Failed.Remove(Pending.Version);
        }

        Pending = null;
    }
}

public static class AtomicFile
{
    /// <summary>Write a temp file, flush it to disk, rename over the target.</summary>
    public static void Write(string path, string text, UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        | UnixFileMode.GroupRead | UnixFileMode.OtherRead)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Environment.ProcessId}.tmp");
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using var writer = new StreamWriter(stream);
            writer.Write(text);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temp, mode);
        }

        File.Move(temp, path, overwrite: true);
    }
}
