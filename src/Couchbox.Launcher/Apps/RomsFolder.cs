using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Apps;

/// <summary>The ROMs folder pick: which Games network folder, and the folder inside it ('/'-separated, no leading slash).</summary>
public sealed record RomsPick(
    [property: JsonPropertyName("folderId")] string FolderId,
    [property: JsonPropertyName("path")] string Path);

/// <summary>
/// The ROMs folder pick, saved in the Games app's own config (roms.json). It goes away when Games is removed.
/// A missing or damaged file just means "not chosen yet".
/// </summary>
public sealed class RomsFolderStore(GamesPaths paths)
{
    public RomsPick? Load()
    {
        try
        {
            var pick = JsonSerializer.Deserialize<RomsPick>(File.ReadAllText(paths.RomsFile));
            return pick is { FolderId.Length: > 0, Path: not null } && RomsPath.IsSafeRelative(pick.Path) ? pick : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Saves through a temp file and a rename, so a half-written file is never read. False when it could not be saved.</summary>
    public bool Save(RomsPick pick)
    {
        if (pick.FolderId.Length == 0 || !RomsPath.IsSafeRelative(pick.Path))
        {
            return false;
        }

        var temp = paths.RomsFile + ".tmp";
        try
        {
            Directory.CreateDirectory(paths.ConfigDir);
            File.WriteAllText(temp, JsonSerializer.Serialize(pick));
            File.Move(temp, paths.RomsFile, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing more to do.
            }

            return false;
        }
    }
}

/// <summary>
/// The one place that decides whether a folder path inside a network folder is allowed. The scan, the TV picker and
/// the web page all use it, so a path can never leave the mount.
/// </summary>
public static class RomsPath
{
    /// <summary>
    /// True for a plain relative path: segments joined by '/', none empty, none hidden (a leading dot, so no "..").
    /// No backslash, no leading slash, no control characters. The empty path (the root) is allowed only when asked.
    /// </summary>
    public static bool IsSafeRelative(string? path, bool allowRoot = false)
    {
        if (path is null)
        {
            return false;
        }

        if (path.Length == 0)
        {
            return allowRoot;
        }

        if (path.Length > 1024)
        {
            return false;
        }

        foreach (var c in path)
        {
            if (c == '\\' || char.IsControl(c))
            {
                return false;
            }
        }

        return path.Split('/').All(s => s.Length > 0 && !s.StartsWith('.'));
    }

    /// <summary>The path joined to a name.</summary>
    public static string Join(string path, string name) => path.Length == 0 ? name : path + "/" + name;

    /// <summary>
    /// The full path under the mount point, or null when the relative path is not allowed, ends outside the mount, or
    /// goes through a link. It looks at the share, so call it on a pool thread with a time limit. The folder may not
    /// exist yet: only the parts that do are checked for links.
    /// </summary>
    public static string? Resolve(string mountPoint, string relative, bool allowRoot = false)
    {
        if (!IsSafeRelative(relative, allowRoot))
        {
            return null;
        }

        var root = Path.GetFullPath(mountPoint).TrimEnd(Path.DirectorySeparatorChar);
        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (full != root && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            return null;
        }

        var current = root;
        foreach (var segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            var info = new DirectoryInfo(current);
            if (info.Exists && info.LinkTarget is not null)
            {
                return null;
            }
        }

        return full;
    }

    /// <summary>Runs a look at a share on a pool thread. Done is false when it took longer than the limit (the thread is left behind).</summary>
    public static async Task<(bool Done, T? Value)> LookAsync<T>(Func<T> work, TimeSpan timeout, CancellationToken ct = default)
    {
        var task = Task.Run(() =>
        {
            try
            {
                return work();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return default;
            }
        });
        var done = await Task.WhenAny(task, Task.Delay(timeout, ct));
        return done == task ? (true, await task) : (false, default);
    }

    /// <summary>The names of the folders directly inside a folder: no hidden ones, no links. Sorted A to Z, ignoring case.</summary>
    public static List<string> SubfolderNames(string path)
    {
        var names = new List<string>();
        foreach (var info in new DirectoryInfo(path).EnumerateDirectories())
        {
            if (!info.Name.StartsWith('.') && info.LinkTarget is null)
            {
                names.Add(info.Name);
            }
        }

        names.Sort(StringComparer.OrdinalIgnoreCase);
        return names;
    }
}
