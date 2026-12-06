using System.Text.Json;
using System.Text.Json.Serialization;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Install;

/// <summary>Where Install to this PC reads and writes. Tests point these at a temp directory.</summary>
public sealed record InstallPaths
{
    /// <summary>Couch-writable. The launcher drops the requests here.</summary>
    public string RunDir { get; init; } = "/run/couchbox";

    /// <summary>Root-owned, world-readable progress written by the root service.</summary>
    public string StatusDir { get; init; } = "/run/couchbox-install";

    /// <summary>The updater's lock. An install and an update must never run together.</summary>
    public string UpdateLockFile { get; init; } = UpdatePaths.Default.LockFile;

    public string ByIdDir { get; init; } = "/dev/disk/by-id";

    public string Helper { get; init; } = "/usr/lib/couchbox/install-disk";

    public string RequestFile => Path.Combine(RunDir, "install-request");

    public string RebootRequestFile => Path.Combine(RunDir, "install-reboot-request");

    public string StatusFile => Path.Combine(StatusDir, "status.json");

    public static InstallPaths Default { get; } = new();
}

/// <summary>
/// /run/couchbox/install-request: exactly two lines, <c>disk=&lt;by-id name&gt;</c> and <c>size=&lt;bytes&gt;</c>.
/// The file belongs to the launcher user, so the root side treats it only as a lookup key and re-checks everything.
/// </summary>
public sealed record InstallRequest(string DiskId, long Size)
{
    public string Text => $"disk={DiskId}\nsize={Size}\n";

    public static bool TryParse(string? text, out InstallRequest? request)
    {
        request = null;
        if (text is null || text.Length > 1024)
        {
            return false;
        }

        var lines = text.Split('\n');
        // One trailing newline is fine; anything else beyond two lines is not.
        if (lines.Length == 3 && lines[2].Length == 0)
        {
            lines = lines[..2];
        }

        if (lines.Length != 2 || !lines[0].StartsWith("disk=", StringComparison.Ordinal)
            || !lines[1].StartsWith("size=", StringComparison.Ordinal))
        {
            return false;
        }

        var id = lines[0]["disk=".Length..];
        var size = lines[1]["size=".Length..];
        if (!InstallDetector.ValidId(id) || size.Length is 0 or > 18 || !size.All(char.IsAsciiDigit))
        {
            return false;
        }

        var bytes = long.Parse(size);
        if (bytes <= 0)
        {
            return false;
        }

        request = new InstallRequest(id, bytes);
        return true;
    }
}

/// <summary>/run/couchbox-install/status.json, written by the root installer and polled by the page.</summary>
public sealed class InstallStatusFile
{
    public const string Preparing = "preparing";
    public const string Copying = "copying";
    public const string BootSetup = "bootsetup";
    public const string Finishing = "finishing";
    public const string Done = "done";
    public const string Failed = "failed";

    /// <summary>Set with state "failed" when another update or install holds the lock.</summary>
    public const string Busy = "busy";

    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    [JsonPropertyName("percent")]
    public int Percent { get; set; }

    /// <summary>True once the helper has started destroying the computer's disk.</summary>
    [JsonPropertyName("erased")]
    public bool Erased { get; set; }

    [JsonPropertyName("diskText")]
    public string? DiskText { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }

    /// <summary>"ok" or "failed" once the helper has reported the boot entry; absent in older files (unknown).</summary>
    [JsonPropertyName("bootEntry")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BootEntry { get; set; }

    /// <summary>True only when the helper said the boot entry could not be set. Unknown counts as fine.</summary>
    [JsonIgnore]
    public bool BootEntryFailed => BootEntry == "failed";

    /// <summary>Unix seconds.</summary>
    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }

    public bool IsActive => State is Preparing or Copying or BootSetup or Finishing;

    public static InstallStatusFile? Read(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<InstallStatusFile>(File.ReadAllText(path)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>The only place that turns an install status into words for the TV.</summary>
public static class InstallText
{
    public const string Heading = "Install to this PC";
    public const string PickerHeading = "Which disk should Couchbox use?";
    public const string ErasedEmpty = "Everything on this disk will be erased. This cannot be undone.";
    public const string WindowsWarning = "This disk already has Windows on it. Installing Couchbox will erase Windows and everything else on this disk.";
    public const string CouchboxWarning = "This disk already has Couchbox on it. Installing again will erase it, including any saved settings on that disk.";
    public const string FilesWarning = "This disk already has files on it. Installing Couchbox will erase everything on this disk.";
    public const string Blunt = "This cannot be undone.";
    public const string DoneTitle = "Couchbox is on this computer.";
    public const string DoneHint = "Remove the USB stick and press OK to restart.";
    public const string DoneTitleNoEntry = "Couchbox is on this computer, but it may not start by itself.";
    public const string DoneHintNoEntry = "Remove the USB stick and restart. If the old system starts, turn the computer off, turn it on again and press F7 (or F12, or Esc) as it starts, then choose the disk you picked for Couchbox.";
    public const string Restarting = "Restarting…";
    public const string FailedNotErased = "Couldn't install onto this disk. This USB stick still works, and you can try again.";
    public const string FailedErased = "The computer's disk was left unfinished. This USB stick still works, and you can try again.";
    public const string FailedBusy = "Couldn't install right now. Try again later.";

    public static string Contents(DiskContents contents) => contents switch
    {
        DiskContents.Windows => WindowsWarning,
        DiskContents.Couchbox => CouchboxWarning,
        DiskContents.OtherFiles => FilesWarning,
        _ => ErasedEmpty,
    };

    public static string Progress(InstallStatusFile? status) => status?.State switch
    {
        InstallStatusFile.Copying => $"Copying Couchbox… {Math.Clamp(status.Percent, 0, 100)}%",
        InstallStatusFile.BootSetup => "Setting it up to start from this computer…",
        InstallStatusFile.Finishing => "Almost done…",
        _ => "Preparing the disk…",
    };

    public static string Failure(InstallStatusFile? status) =>
        status?.Reason == InstallStatusFile.Busy ? FailedBusy
        : status?.Erased == true ? FailedErased
        : FailedNotErased;
}
