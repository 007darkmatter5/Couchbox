using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>One game found in a Games folder. The path stays in memory: it is never logged or reported.</summary>
public sealed record GameEntry(string Title, string SystemId, string SystemName, string Core, string Path)
{
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "/";

    /// <summary>The whole file name without the extension, tags included: what art is matched by.</summary>
    public string FileBase => System.IO.Path.GetFileNameWithoutExtension(Path);

    public string FileName => System.IO.Path.GetFileName(Path);
}

public static class GameTitles
{
    private static readonly Regex Tags = new(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    /// <summary>"Super Mario World (USA).sfc" becomes "Super Mario World". Falls back to the file name.</summary>
    public static string Clean(string fileName)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(fileName);
        var cleaned = Spaces.Replace(Tags.Replace(name, " ").Replace('_', ' ').Replace('.', ' '), " ").Trim();
        if (cleaned.Length > 0)
        {
            return cleaned;
        }

        return name.Length > 0 ? name : fileName;
    }

    /// <summary>The system whose extension list has this file's extension, ignoring case. Null for anything else.</summary>
    public static GameSystem? SystemFor(string fileName, IReadOnlyList<GameSystem> systems)
    {
        var ext = System.IO.Path.GetExtension(fileName);
        return ext.Length == 0
            ? null
            : systems.FirstOrDefault(s => s.Extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)));
    }
}

/// <summary>What one folder scan found.</summary>
public sealed record ScanResult(List<GameEntry> Games, bool TimedOut, bool Truncated);

public sealed record ScanLimits
{
    public int MaxDepth { get; init; } = 4;

    public int MaxEntries { get; init; } = 10_000;

    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(20);
}

public static class GameScanner
{
    /// <summary>
    /// Looks through a folder for games, to <see cref="ScanLimits.MaxDepth"/> levels down, looking at no more than
    /// <see cref="ScanLimits.MaxEntries"/> entries and for no longer than the time limit. Hidden files and folders
    /// (names starting with a dot) are skipped, and so are links to folders. It runs on a pool thread, so a folder
    /// that never answers cannot hold up the caller.
    /// </summary>
    public static async Task<ScanResult> ScanAsync(string root, IReadOnlyList<GameSystem> systems, ScanLimits? limits = null, CancellationToken ct = default)
    {
        limits ??= new ScanLimits();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(limits.TimeLimit);
        var games = new List<GameEntry>();
        var state = new ScanState();
        var work = Task.Run(() => Walk(root, systems, limits, games, state, stop.Token));
        var done = await Task.WhenAny(work, Task.Delay(limits.TimeLimit, ct));
        if (done == work)
        {
            await work;
            lock (games)
            {
                return new ScanResult(games.ToList(), state.TimedOut, state.Truncated);
            }
        }

        // The folder stopped answering in the middle of a read: give back what was found so far.
        await stop.CancelAsync();
        ct.ThrowIfCancellationRequested();
        lock (games)
        {
            return new ScanResult(games.ToList(), true, state.Truncated);
        }
    }

    /// <summary>Folders people keep box art in; never searched for games.</summary>
    public static readonly HashSet<string> ArtFolders = new(["boxart", "images", "media", "covers", "downloaded_images"], StringComparer.OrdinalIgnoreCase);

    private sealed class ScanState
    {
        public volatile bool TimedOut;
        public volatile bool Truncated;
        public int Seen;
    }

    private static void Walk(string root, IReadOnlyList<GameSystem> systems, ScanLimits limits, List<GameEntry> games, ScanState state, CancellationToken stop)
    {
        var pending = new Stack<(string Path, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            var (dir, depth) = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try
            {
                entries = new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            try
            {
                foreach (var entry in entries)
                {
                    if (stop.IsCancellationRequested)
                    {
                        state.TimedOut = true;
                        return;
                    }

                    if (++state.Seen > limits.MaxEntries)
                    {
                        state.Truncated = true;
                        return;
                    }

                    if (entry.Name.StartsWith('.'))
                    {
                        continue;
                    }

                    if (entry is DirectoryInfo)
                    {
                        // Picture folders hold art, not games.
                        if (ArtFolders.Contains(entry.Name))
                        {
                            continue;
                        }

                        if (depth < limits.MaxDepth && entry.LinkTarget is null)
                        {
                            pending.Push((entry.FullName, depth + 1));
                        }

                        continue;
                    }

                    var system = GameTitles.SystemFor(entry.Name, systems);
                    if (system is not null)
                    {
                        lock (games)
                        {
                            games.Add(new GameEntry(GameTitles.Clean(entry.Name), system.Id, system.Name, system.Core, entry.FullName));
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A folder that went away in the middle of a read: keep what was found.
            }
        }
    }

    /// <summary>Sorted by title, then system, then path, so the grid is steady between scans.</summary>
    public static List<GameEntry> Sort(IEnumerable<GameEntry> games) =>
        games.OrderBy(g => g.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Title, StringComparer.Ordinal)
            .ThenBy(g => g.SystemName, StringComparer.Ordinal)
            .ThenBy(g => g.Path, StringComparer.Ordinal)
            .ToList();
}

/// <summary>A cheap look at a folder that cannot hang the caller, even on a NAS that has gone away.</summary>
public static class FolderProbe
{
    public static async Task<bool> AnswersAsync(string path, TimeSpan timeout, CancellationToken ct = default)
    {
        var probe = Task.Run(() =>
        {
            try
            {
                return Directory.Exists(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        });
        var done = await Task.WhenAny(probe, Task.Delay(timeout, ct));
        return done == probe && await probe;
    }
}
