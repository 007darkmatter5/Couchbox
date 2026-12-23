using System.Globalization;

namespace Couchbox.Launcher.Apps;

/// <summary>Room on the Steam library's disk and what Steam's games take of it.</summary>
public sealed record SteamStorageInfo(long FreeBytes, long TotalBytes, long UsedByLibraryBytes, bool Counted)
{
    public static readonly SteamStorageInfo Unknown = new(-1, -1, -1, false);
}

/// <summary>The lines of Steam's own settings page: free space, "Steam is using X GB", and the library folder.</summary>
public static class SteamStorage
{
    /// <summary>Walking a huge library must never hold the page: stop counting after this long (the number then says "at least").</summary>
    public static readonly TimeSpan CountLimit = TimeSpan.FromSeconds(20);

    public static string Gigabytes(long bytes)
    {
        var gb = bytes / 1_000_000_000d;
        return gb >= 100 ? gb.ToString("0", CultureInfo.InvariantCulture) + " GB" : gb.ToString("0.0", CultureInfo.InvariantCulture) + " GB";
    }

    /// <summary>"42.3 GB free of 58.0 GB", or "Not available" when the folder or its disk cannot be read.</summary>
    public static string FreeLine(SteamStorageInfo info) =>
        info.FreeBytes < 0 || info.TotalBytes <= 0 ? "Free space: not available" : $"Free space: {Gigabytes(info.FreeBytes)} of {Gigabytes(info.TotalBytes)}";

    /// <summary>"Steam is using 12.3 GB", "Steam is using 0 GB" for an empty library, "Checking…" while it counts.</summary>
    public static string UsingLine(SteamStorageInfo? info) =>
        info is null ? "Steam is using: checking…" : info.UsedByLibraryBytes < 0 ? "Steam is using: not available" : $"Steam is using {Gigabytes(info.UsedByLibraryBytes)}{(info.Counted ? string.Empty : " or more")}";

    public static string LibraryLine(string libraryDir) => "Games are kept in " + libraryDir;

    /// <summary>The disk's free space, fast (no walk). Never throws.</summary>
    public static (long Free, long Total) Disk(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return (-1, -1);
            }

            var drive = new DriveInfo(path);
            return (drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return (-1, -1);
        }
    }

    /// <summary>The sum of every file under the folder, links not followed, with a time limit. Counted is false when the limit ended it. Never throws.</summary>
    public static (long Bytes, bool Counted) Used(string path, TimeProvider? time = null, TimeSpan? limit = null, CancellationToken ct = default)
    {
        time ??= TimeProvider.System;
        var stop = time.GetUtcNow() + (limit ?? CountLimit);
        long total = 0;
        try
        {
            if (!Directory.Exists(path))
            {
                return (0, true);
            }

            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                if (time.GetUtcNow() > stop)
                {
                    return (total, false);
                }

                var dir = pending.Pop();
                try
                {
                    foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                    {
                        if (entry.LinkTarget is not null)
                        {
                            continue;
                        }

                        if (entry is DirectoryInfo sub)
                        {
                            pending.Push(sub.FullName);
                        }
                        else if (entry is FileInfo file)
                        {
                            total += file.Length;
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A folder that cannot be read is left out of the count.
                }
            }

            return (total, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (total, false);
        }
    }

    /// <summary>Everything the page shows, measured now.</summary>
    public static SteamStorageInfo Measure(string libraryDir, TimeProvider? time = null, TimeSpan? limit = null, CancellationToken ct = default)
    {
        var (free, total) = Disk(libraryDir);
        var (used, counted) = Used(libraryDir, time, limit, ct);
        return new SteamStorageInfo(free, total, used, counted);
    }
}
