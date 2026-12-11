using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>One game found in a Games folder. The path stays in memory: it is never logged or reported.</summary>
public sealed record GameEntry(string Title, string SystemId, string SystemName, string Core, string Path,
    string? InnerName = null, long? InnerSize = null, string? InnerCrc = null, string? ArtName = null)
{
    // ArtName: for an arcade game, the MAME description ("Altered Beast (set 8, 8751 317-0078)"), the name its libretro
    // box art is listed under. Null for every other game.

    /// <summary>
    /// For a game inside a .zip or .7z: the entry's name (folders inside the archive included), its size and its
    /// CRC32 (8 upper-case hex) as the archive's table of contents says. Null for a plain file. Path is the archive.
    /// </summary>
    public bool IsArchived => InnerName is not null;

    /// <summary>The inner file's name without folders: what an archived game's art is matched by when the archive name finds nothing.</summary>
    public string? InnerFileName => InnerName is null ? null : System.IO.Path.GetFileName(InnerName.Replace('\\', '/'));

    public string? InnerBase => InnerFileName is { Length: > 0 } n ? System.IO.Path.GetFileNameWithoutExtension(n) : null;

    /// <summary>The names art is looked up by, best first: the archive's own name, then the inner file's.</summary>
    public IReadOnlyList<string> ArtBases =>
        InnerBase is { Length: > 0 } inner && !string.Equals(inner, FileBase, StringComparison.Ordinal) ? [FileBase, inner] : [FileBase];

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
public sealed record ScanResult(List<GameEntry> Games, bool TimedOut, bool Truncated, int SkippedNoGame = 0, int SkippedSeveral = 0, int SkippedUnreadable = 0, IReadOnlyList<HiddenArcade>? HiddenArcade = null)
{
    public int Skipped => SkippedNoGame + SkippedSeveral + SkippedUnreadable;
}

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
    /// <remarks>
    /// With <paramref name="arcade"/>, .zip files in a folder named Arcade, mame, mame2010 (or inside one) are arcade games
    /// (see <see cref="ArcadeFolders"/>); the zips that can't be shown come back in <see cref="ScanResult.HiddenArcade"/>.
    /// Without it, every zip is looked at as it always was.
    /// </remarks>
    public static async Task<ScanResult> ScanAsync(string root, IReadOnlyList<GameSystem> systems, ScanLimits? limits = null, CancellationToken ct = default, ArcadeScan? arcade = null)
    {
        limits ??= new ScanLimits();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(limits.TimeLimit);
        var games = new List<GameEntry>();
        var state = new ScanState();
        var work = Task.Run(() => Walk(root, systems, limits, games, state, stop.Token, arcade));
        var done = await Task.WhenAny(work, Task.Delay(limits.TimeLimit, ct));
        if (done == work)
        {
            await work;
            lock (games)
            {
                return new ScanResult(games.ToList(), state.TimedOut, state.Truncated, state.NoGame, state.Several, state.Unreadable, state.Hidden.ToList());
            }
        }

        // The folder stopped answering in the middle of a read: give back what was found so far.
        await stop.CancelAsync();
        ct.ThrowIfCancellationRequested();
        lock (games)
        {
            return new ScanResult(games.ToList(), true, state.Truncated, state.NoGame, state.Several, state.Unreadable, state.Hidden.ToList());
        }
    }

    /// <summary>Folders people keep box art in; never searched for games.</summary>
    public static readonly HashSet<string> ArtFolders = new(["boxart", "images", "media", "covers", "downloaded_images"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Folders tidy-up keeps at the top of a ROMs folder: new games waiting to be filed, and files that need a decision.
    /// Their games are not tiles. (The log folder .couchbox-tidy is hidden, so it is skipped with the other dot names.)
    /// </summary>
    public static readonly HashSet<string> TidyFolders = new([TidyNames.NeedsAttentionFolder, TidyNames.ImportFolder], StringComparer.OrdinalIgnoreCase);

    private sealed class ScanState
    {
        public volatile bool TimedOut;
        public volatile bool Truncated;
        public int Seen;
        public int NoGame;
        public int Several;
        public int Unreadable;
        public readonly List<HiddenArcade> Hidden = [];
    }

    private static void Walk(string root, IReadOnlyList<GameSystem> systems, ScanLimits limits, List<GameEntry> games, ScanState state, CancellationToken stop, ArcadeScan? arcade)
    {
        var pending = new Stack<(string Path, int Depth, bool Arcade)>();
        pending.Push((root, 0, arcade is not null && ArcadeFolders.IsArcadeFolderName(System.IO.Path.GetFileName(root.TrimEnd('/', '\\')))));
        while (pending.Count > 0)
        {
            var (dir, depth, inArcade) = pending.Pop();
            var arcadeArchives = new List<string>();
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
                        if (ArtFolders.Contains(entry.Name) || (depth == 0 && TidyFolders.Contains(entry.Name)))
                        {
                            continue;
                        }

                        if (depth < limits.MaxDepth && entry.LinkTarget is null)
                        {
                            // Inside an arcade folder, every folder below it is arcade too (Arcade/Capcom/...).
                            pending.Push((entry.FullName, depth + 1, arcade is not null && (inArcade || ArcadeFolders.IsArcadeFolderName(entry.Name))));
                        }

                        continue;
                    }

                    if (arcade is { HiddenOnly: true } && !(inArcade && GameArchives.IsArchive(entry.Name)))
                    {
                        // Only the arcade folders' zips are of interest here.
                        continue;
                    }

                    if (inArcade && GameArchives.IsArchive(entry.Name))
                    {
                        // Decided together below: a clone needs its parent zip in this same folder.
                        arcadeArchives.Add(entry.FullName);
                        continue;
                    }

                    if (GameArchives.IsArchive(entry.Name))
                    {
                        var look = GameArchives.Look(entry.FullName, systems);
                        if (look.Game is { } inner)
                        {
                            // The archive's name wins; Clean falls back to the bare name, never to empty.
                            var title = GameTitles.Clean(entry.Name);
                            lock (games)
                            {
                                games.Add(new GameEntry(title, inner.System.Id, inner.System.Name, inner.System.Core, entry.FullName, inner.InnerName, inner.InnerSize, inner.InnerCrc));
                            }
                        }
                        else if (look.Skip == ArchiveSkip.NoGame)
                        {
                            state.NoGame++;
                        }
                        else if (look.Skip == ArchiveSkip.SeveralGames)
                        {
                            state.Several++;
                        }
                        else
                        {
                            state.Unreadable++;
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

            if (arcade is not null && arcadeArchives.Count > 0)
            {
                var found = ArcadeFolders.Resolve(arcadeArchives, systems, arcade.System);
                state.Several += found.Several;
                lock (games)
                {
                    state.Hidden.AddRange(found.Hidden);
                    if (!arcade.HiddenOnly)
                    {
                        games.AddRange(found.Games);
                    }
                }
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
