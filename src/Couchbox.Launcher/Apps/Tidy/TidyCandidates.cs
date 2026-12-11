using System.IO.Compression;
using SharpCompress.Archives.SevenZip;

namespace Couchbox.Launcher.Apps;

public enum CandidateKind
{
    /// <summary>One cartridge game (a plain file, or alone inside a zip or 7z).</summary>
    Cartridge,

    /// <summary>A readable zip of arcade chip dumps whose name is a known set. Never renamed, repacked or identified by content.</summary>
    Arcade,

    /// <summary>An arcade .7z: left exactly where it is.</summary>
    LeaveAlone,

    /// <summary>Not really a zip or 7z, empty, locked with a password, broken, or only web pages, readme or pictures.</summary>
    NotAGameFile,

    /// <summary>Two or more cartridge games inside.</summary>
    SeveralGames,

    /// <summary>A readable archive with no cartridge file whose name is not an arcade set Couchbox knows.</summary>
    NotPlayable,
}

/// <summary>How a folder inside Import names the system its files belong to.</summary>
public enum HintKind
{
    None,
    Nes,
    Snes,
    Arcade,

    /// <summary>A system Couchbox can't play yet: the folder is left where it is.</summary>
    Unsupported,
}

public enum IdentityKind
{
    /// <summary>Size and CRC32 of the game data match exactly one list entry (sure).</summary>
    Content,

    /// <summary>A person named it (identified.json). Always wins.</summary>
    User,

    /// <summary>The content doesn't match but the name matches exactly one game (likely).</summary>
    NameOnly,

    /// <summary>The name matches more than one game (not sure).</summary>
    Several,

    None,
}

/// <summary>Which game a file is. Size and Crc are of the game data itself (inside the archive when compressed).</summary>
public sealed record Identity(IdentityKind Kind, string? SystemId, string? Name, long Size, string? Crc)
{
    public bool Sure => Kind is IdentityKind.Content or IdentityKind.User;
}

/// <summary>One file tidy-up looked at. Paths stay in memory; nothing here is logged.</summary>
public sealed class Candidate
{
    public required TidyRoot Root { get; init; }

    public required string Full { get; init; }

    /// <summary>Relative to the root, '/' separators.</summary>
    public required string Rel { get; init; }

    public long Length { get; init; }

    public CandidateKind Kind { get; set; }

    public GameSystem? System { get; set; }

    public string? InnerName { get; set; }

    public long InnerSize { get; set; }

    public string? InnerCrc { get; set; }

    public ArcadeSet? Arcade { get; set; }

    public Identity? Identity { get; set; }

    public HintKind Hint { get; set; }

    public string Name => Path.GetFileName(Full);

    public string FileBase => Path.GetFileNameWithoutExtension(Full);

    public string Ext => Path.GetExtension(Full);

    public string Folder => Path.GetDirectoryName(Full) ?? "/";

    public bool IsArchive => GameArchives.IsArchive(Name);

    public bool IsSevenZip => Ext.Equals(".7z", StringComparison.OrdinalIgnoreCase);

    /// <summary>The inner file's name without folders and extension, when it differs from the archive's own name (art can be named by it).</summary>
    public string? InnerBase =>
        InnerName is null ? null : Path.GetFileNameWithoutExtension(InnerName.Replace('\\', '/').Split('/').Last());
}

/// <summary>Walks a folder the way the Games scanner does and sorts what it finds into candidates.</summary>
public static class TidyWalker
{
    public sealed record Found(string Full, string Rel, long Length);

    public sealed record WalkResult(List<Found> Files, bool Truncated, bool TimedOut);

    private static readonly HashSet<string> JunkExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".htm", ".html", ".txt", ".nfo", ".diz", ".url", ".pdf", ".jpg", ".png" };

    /// <summary>
    /// Every file under the folder that could be a game (a system extension, .zip or .7z), by the scanner's rules: to
    /// the same depth, no more than the same number of entries, no hidden names, no art folders, no links to folders.
    /// With <paramref name="skipTidyFolders"/> the top-level Needs attention and Import folders are left out.
    /// </summary>
    public static WalkResult Walk(string folder, string relStart, bool skipTidyFolders, IReadOnlyList<GameSystem> systems, ScanLimits limits, CancellationToken ct)
    {
        var files = new List<Found>();
        var seen = 0;
        var truncated = false;
        var timedOut = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var pending = new Stack<(string Dir, string Rel, int Depth)>();
        pending.Push((folder, relStart, 0));
        while (pending.Count > 0 && !truncated && !timedOut)
        {
            var (dir, rel, depth) = pending.Pop();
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
                    ct.ThrowIfCancellationRequested();
                    if (clock.Elapsed > limits.TimeLimit)
                    {
                        timedOut = true;
                        break;
                    }

                    if (++seen > limits.MaxEntries)
                    {
                        truncated = true;
                        break;
                    }

                    if (entry.Name.StartsWith('.'))
                    {
                        continue;
                    }

                    var childRel = TidyNames.Join(rel, entry.Name);
                    if (entry is DirectoryInfo)
                    {
                        if (GameScanner.ArtFolders.Contains(entry.Name) || (skipTidyFolders && depth == 0 && GameScanner.TidyFolders.Contains(entry.Name)))
                        {
                            continue;
                        }

                        if (depth < limits.MaxDepth && entry.LinkTarget is null)
                        {
                            pending.Push((entry.FullName, childRel, depth + 1));
                        }

                        continue;
                    }

                    if (GameArchives.IsArchive(entry.Name) || GameTitles.SystemFor(entry.Name, systems) is not null)
                    {
                        files.Add(new Found(entry.FullName, childRel, (entry as FileInfo)?.Length ?? 0));
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A folder that went away in the middle of a read: keep what was found.
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Rel, b.Rel));
        return new WalkResult(files, truncated, timedOut);
    }

    /// <summary>Looks inside one file (reading only an archive's table of contents) and says what kind of thing it is.</summary>
    public static Candidate Classify(TidyRoot root, Found file, IReadOnlyList<GameSystem> systems)
    {
        var c = new Candidate { Root = root, Full = file.Full, Rel = file.Rel, Length = file.Length };
        if (!c.IsArchive)
        {
            c.System = GameTitles.SystemFor(c.Name, systems);
            c.Kind = c.System is null ? CandidateKind.NotPlayable : CandidateKind.Cartridge;
            return c;
        }

        var klass = ClassifyToc(GameArchives.ReadToc(c.Full, systems), c.FileBase, c.IsSevenZip, systems);
        c.Kind = klass.Kind;
        c.System = klass.System;
        c.Arcade = klass.Set;
        if (klass.Game is { } item)
        {
            c.InnerName = item.Name;
            c.InnerSize = item.Size;
            c.InnerCrc = item.Crc;
        }

        return c;
    }

    /// <summary>What the inside of one archive says it is (see <see cref="ClassifyToc"/>).</summary>
    public sealed record ArchiveClass(CandidateKind Kind, GameSystem? System = null, GameArchives.Item? Game = null, ArcadeSet? Set = null);

    /// <summary>
    /// The one place that decides what a .zip or .7z is, from its table of contents (null: unreadable). Tidy-up files by it and
    /// the Games scanner shows arcade folders by it, so the two always agree. <paramref name="fileBase"/> is the archive's name
    /// without its extension (an arcade set's name).
    /// </summary>
    public static ArchiveClass ClassifyToc(List<GameArchives.Item>? toc, string fileBase, bool sevenZip, IReadOnlyList<GameSystem> systems)
    {
        // The archive has to be readable first: xmen.zip is a valid set name but, being a saved web page, it is no zip at all.
        if (toc is null || toc.Any(e => e.Locked))
        {
            return new ArchiveClass(CandidateKind.NotAGameFile);
        }

        var games = toc.Where(e => !e.IsDirectory).Select(e => (Item: e, System: GameTitles.SystemFor(e.Name, systems))).Where(g => g.System is not null).Take(2).ToList();
        if (games.Count > 1)
        {
            return new ArchiveClass(CandidateKind.SeveralGames);
        }

        if (games.Count == 1)
        {
            return new ArchiveClass(CandidateKind.Cartridge, games[0].System, games[0].Item);
        }

        var files = toc.Where(e => !e.IsDirectory).ToList();
        if (files.Count == 0 || files.All(e => JunkExtensions.Contains(System.IO.Path.GetExtension(e.Name))))
        {
            return new ArchiveClass(CandidateKind.NotAGameFile);
        }

        var set = GameLists.Arcade.Find(fileBase);
        if (set is null)
        {
            return new ArchiveClass(CandidateKind.NotPlayable);
        }

        return sevenZip ? new ArchiveClass(CandidateKind.LeaveAlone, Set: set) : new ArchiveClass(CandidateKind.Arcade, Set: set);
    }
}

/// <summary>CRC32 (the zip kind) of bytes in memory.</summary>
public static class Crc32Util
{
    private static readonly uint[] Table = Build();

    private static uint[] Build()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            t[n] = c;
        }

        return t;
    }

    public static uint Of(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return ~crc;
    }

    public static string Hex(uint crc) => crc.ToString("X8");
}

/// <summary>
/// Works out which game a cartridge file is (design section 4): a game a person named wins; else the content (size and
/// CRC32, also without a NES or SNES copier header, also streamed out of a zip or 7z when its table of contents
/// doesn't match); else the name. Nothing is written to disk and no more than <see cref="MaxBytes"/> is read per file.
/// </summary>
public sealed class TidyIdentifier(IdentifiedStore identified)
{
    /// <summary>The most one file is read into memory, to compute a CRC32 without a header.</summary>
    public const int MaxBytes = 32 * 1024 * 1024;

    public Identity Identify(Candidate c)
    {
        var system = c.System;
        var list = system is null ? null : GameLists.For(system.Id);
        if (system is null || list is null)
        {
            return new Identity(IdentityKind.None, null, null, 0, null);
        }

        byte[]? bytes = null;
        long size;
        string? crc;
        if (c.IsArchive)
        {
            size = c.InnerSize;
            crc = c.InnerCrc;
            if (crc is null)
            {
                bytes = ReadInner(c);
                crc = bytes is null ? null : Crc32Util.Hex(Crc32Util.Of(bytes));
            }
        }
        else
        {
            bytes = c.Length <= MaxBytes ? ReadFile(c.Full) : null;
            size = bytes?.Length ?? c.Length;
            crc = bytes is null ? null : Crc32Util.Hex(Crc32Util.Of(bytes));
        }

        if (crc is not null && identified.Find(size, crc) is { } named)
        {
            return new Identity(IdentityKind.User, named.System, named.Name, size, crc);
        }

        if (crc is not null)
        {
            var hit = Pick(list.FindContent(Convert.ToUInt32(crc, 16), size), c);
            if (hit is not null)
            {
                return new Identity(IdentityKind.Content, system.Id, hit, size, crc);
            }

            // The list may hold the game with or without its header: try the other form of the data.
            if (size <= MaxBytes && HeaderCouldDiffer(system.Id, size))
            {
                bytes ??= c.IsArchive ? ReadInner(c) : ReadFile(c.Full);
                if (bytes is not null && HeaderlessView(system.Id, bytes) is { } view)
                {
                    hit = Pick(list.FindContent(Crc32Util.Of(view.Span), view.Length), c);
                    if (hit is not null)
                    {
                        return new Identity(IdentityKind.Content, system.Id, hit, size, crc);
                    }
                }
            }
        }

        var byName = list.FindExactName(c.FileBase);
        if (byName is not null)
        {
            return new Identity(IdentityKind.NameOnly, system.Id, byName, size, crc);
        }

        var titled = list.FindTitle(c.FileBase);
        return titled.Count switch
        {
            1 => new Identity(IdentityKind.NameOnly, system.Id, titled[0], size, crc),
            > 1 => new Identity(IdentityKind.Several, system.Id, null, size, crc),
            _ => new Identity(IdentityKind.None, system.Id, null, size, crc),
        };
    }

    // Several names for one content is not expected; the one the file's own name says, else the first, keeps it steady.
    private static string? Pick(IReadOnlyList<string> names, Candidate c) =>
        names.Count == 0
            ? null
            : names.FirstOrDefault(n => string.Equals(n, c.FileBase, StringComparison.OrdinalIgnoreCase)) ?? names.OrderBy(n => n, StringComparer.Ordinal).First();

    private static bool HeaderCouldDiffer(string systemId, long size) =>
        systemId == "nes" || (systemId == "snes" && size % 1024 == 512);

    private static ReadOnlyMemory<byte>? HeaderlessView(string systemId, byte[] bytes)
    {
        if (systemId == "nes" && bytes.Length > 16 && bytes[0] == 'N' && bytes[1] == 'E' && bytes[2] == 'S' && bytes[3] == 0x1A)
        {
            return bytes.AsMemory(16);
        }

        return systemId == "snes" && bytes.Length > 512 && bytes.Length % 1024 == 512 ? bytes.AsMemory(512) : null;
    }

    private static byte[]? ReadFile(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The one game file inside an archive, streamed into memory (never to disk). Null if it is too big or can't be read.</summary>
    public static byte[]? ReadInner(Candidate c)
    {
        if (c.InnerName is null || c.InnerSize > MaxBytes)
        {
            return null;
        }

        try
        {
            using var file = new FileStream(c.Full, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var memory = new MemoryStream();
            if (c.IsSevenZip)
            {
                using var archive = SevenZipArchive.Open(file);
                var entry = archive.Entries.FirstOrDefault(e => !e.IsDirectory && (e.Key ?? "").Replace('\\', '/') == c.InnerName);
                if (entry is null)
                {
                    return null;
                }

                using var s = entry.OpenEntryStream();
                s.CopyTo(memory);
            }
            else
            {
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                var entry = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/') == c.InnerName);
                if (entry is null)
                {
                    return null;
                }

                using var s = entry.Open();
                s.CopyTo(memory);
            }

            return memory.Length > MaxBytes ? null : memory.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }
}
