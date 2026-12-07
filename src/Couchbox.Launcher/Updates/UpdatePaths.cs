using System.Runtime.InteropServices;

namespace Couchbox.Launcher.Updates;

/// <summary>Where the updater reads and writes. Tests point these at a temp directory.</summary>
public sealed record UpdatePaths
{
    public string VersionFile { get; init; } = "/usr/lib/couchbox/version";

    public string OsRelease { get; init; } = "/usr/lib/os-release";

    /// <summary>Root-owned, on the data partition. Holds state.json and the optional update.conf.</summary>
    public string StateDir { get; init; } = "/var/lib/couchbox/update";

    /// <summary>Root-owned, world-readable progress written by the root service.</summary>
    public string StatusDir { get; init; } = "/run/couchbox-update";

    /// <summary>Couch-writable. The launcher drops requests and the input stamp here.</summary>
    public string RunDir { get; init; } = "/run/couchbox";

    public string SlotHelper { get; init; } = "/usr/lib/couchbox/slot";

    public string BootFirmwareDir { get; init; } = "/boot/firmware";

    public string DeviceTreeCompatible { get; init; } = "/proc/device-tree/compatible";

    public string HealthUrl { get; init; } = "http://127.0.0.1:8080/health";

    public string StateFile => Path.Combine(StateDir, "state.json");

    public string ConfFile => Path.Combine(StateDir, "update.conf");

    public string StatusFile => Path.Combine(StatusDir, "status.json");

    public string LockFile => Path.Combine(StatusDir, "lock");

    public string RequestFile => Path.Combine(RunDir, "update-request");

    public string LastInputFile => Path.Combine(RunDir, "last-input");

    /// <summary>The launcher's feed cache. Couch-writable, so only the launcher's own check may read it.</summary>
    public string LauncherFeedCacheFile => Path.Combine(RunDir, "feed-cache.json");

    /// <summary>The root updater's feed cache. Root-owned; the root updater never reads the one in RunDir.</summary>
    public string RootFeedCacheFile => Path.Combine(StatusDir, "feed-cache.json");

    /// <summary>The launcher's own saved update list (lost at reboot). Couch-writable, so only the launcher's own check may read it.</summary>
    public string LauncherListCacheFile => Path.Combine(RunDir, "update-list-cache.json");

    /// <summary>
    /// The root updater's saved update list. In the persistent, root-owned state directory, so it survives a reboot
    /// (the box restarts after every update). Written by the root updater only (0644); the launcher may read it
    /// once it has checked that it is root-owned and tight. The root updater never reads the one in RunDir.
    /// </summary>
    public string RootListCacheFile => Path.Combine(StateDir, "update-list-cache.json");

    /// <summary>The shipped public keys (the Store's): an update list envelope is checked against these.</summary>
    public string KeysDir { get; init; } = "/usr/lib/couchbox/store/keys";

    public static UpdatePaths Default { get; } = new();

    /// <summary>pc, pi4 or pi5. Null when the machine cannot be told.</summary>
    public string? DetectTarget()
    {
        if (RuntimeInformation.OSArchitecture == Architecture.X64)
        {
            return "pc";
        }

        try
        {
            var marker = Path.Combine(BootFirmwareDir, "couchbox-target");
            if (File.Exists(marker))
            {
                var value = File.ReadAllText(marker).Trim();
                if (value is "pi4" or "pi5")
                {
                    return value;
                }
            }

            if (File.Exists(DeviceTreeCompatible))
            {
                var compatible = File.ReadAllText(DeviceTreeCompatible);
                if (compatible.Contains("bcm2712"))
                {
                    return "pi5";
                }

                if (compatible.Contains("bcm2711"))
                {
                    return "pi4";
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }
}

public static class VersionInfo
{
    /// <summary>/usr/lib/couchbox/version, then IMAGE_VERSION in os-release, then 0.0.0.</summary>
    public static SemVer Read(UpdatePaths paths)
    {
        try
        {
            if (File.Exists(paths.VersionFile)
                && SemVer.TryParse(File.ReadAllText(paths.VersionFile).Trim(), out var fromFile))
            {
                return fromFile;
            }
        }
        catch (IOException)
        {
        }

        try
        {
            if (File.Exists(paths.OsRelease))
            {
                foreach (var line in File.ReadAllLines(paths.OsRelease))
                {
                    if (line.StartsWith("IMAGE_VERSION=", StringComparison.Ordinal)
                        && SemVer.TryParse(line["IMAGE_VERSION=".Length..].Trim().Trim('"', '\''), out var fromOs))
                    {
                        return fromOs;
                    }
                }
            }
        }
        catch (IOException)
        {
        }

        return SemVer.Zero;
    }
}
