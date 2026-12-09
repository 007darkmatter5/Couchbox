using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Archives.SevenZip;

namespace Couchbox.Launcher.Apps;

public enum ArchiveSkip
{
    /// <summary>A readable archive with no game of any system in it (arcade chip dumps, a saved web page).</summary>
    NoGame,

    /// <summary>Two or more games: which one to play is not ours to guess.</summary>
    SeveralGames,

    /// <summary>Empty, locked with a password, too big a table of contents, not really a zip or 7z, or broken.</summary>
    Unreadable,
}

/// <summary>
/// What a look at one archive found: either the one game inside it, or why the archive is not shown.
/// The inner name keeps any folder path inside the archive. Nothing here is ever logged.
/// </summary>
public sealed record ArchiveGame(GameSystem System, string InnerName, long InnerSize, string? InnerCrc);

public sealed record ArchiveLook(ArchiveGame? Game, ArchiveSkip? Skip)
{
    public static ArchiveLook Found(ArchiveGame game) => new(game, null);

    public static ArchiveLook Skipped(ArchiveSkip skip) => new(null, skip);
}

/// <summary>
/// Reads only the table of contents of a .zip or .7z (never unpacks), to see whether it holds exactly one game.
/// RetroArch is later given the archive itself. Runs on the scan's pool thread, so a share that stalls is
/// covered by the scan's time limit.
/// </summary>
public static class GameArchives
{
    /// <summary>A table of contents longer than this is not a game: skipped, to keep the scan cheap.</summary>
    public const int MaxEntries = 1000;

    public static bool IsArchive(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return ext.Equals(".zip", StringComparison.OrdinalIgnoreCase) || ext.Equals(".7z", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Never throws: any trouble reading the header is "Unreadable".</summary>
    public static ArchiveLook Look(string path, IReadOnlyList<GameSystem> systems)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Look(stream, path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase), systems);
        }
        catch (Exception)
        {
            return ArchiveLook.Skipped(ArchiveSkip.Unreadable);
        }
    }

    /// <summary>The same for a stream; the caller disposes it. <paramref name="sevenZip"/> picks the format.</summary>
    public static ArchiveLook Look(Stream stream, bool sevenZip, IReadOnlyList<GameSystem> systems)
    {
        try
        {
            var entries = sevenZip ? SevenZipEntries(stream) : ZipEntries(stream, systems);
            return entries is null ? ArchiveLook.Skipped(ArchiveSkip.Unreadable) : Decide(entries, systems);
        }
        catch (Exception)
        {
            return ArchiveLook.Skipped(ArchiveSkip.Unreadable);
        }
    }

    /// <summary>One entry of an archive's table of contents: the name with '/' separators, its size and CRC32 (8 upper-case hex).</summary>
    public sealed record Item(string Name, bool IsDirectory, long Size, string? Crc, bool Locked);

    /// <summary>
    /// The whole table of contents of a .zip or .7z, or null when it can't be read (not really an archive, empty,
    /// too many entries, broken). Tidy-up uses it to tell a cartridge game from arcade chip dumps and from junk.
    /// A password-protected game-looking entry is marked Locked. Never throws.
    /// </summary>
    public static List<Item>? ReadToc(string path, IReadOnlyList<GameSystem> systems)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var entries = path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) ? SevenZipEntries(stream) : ZipEntries(stream, systems);
            return entries is { Count: > 0 } ? entries : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static ArchiveLook Decide(List<Item> entries, IReadOnlyList<GameSystem> systems)
    {
        if (entries.Count == 0 || entries.Any(e => e.Locked))
        {
            return ArchiveLook.Skipped(ArchiveSkip.Unreadable);
        }

        var games = entries
            .Where(e => !e.IsDirectory)
            .Select(e => (Item: e, System: GameTitles.SystemFor(e.Name, systems)))
            .Where(g => g.System is not null)
            .Take(2)
            .ToList();
        if (games.Count == 0)
        {
            return ArchiveLook.Skipped(ArchiveSkip.NoGame);
        }

        if (games.Count > 1)
        {
            return ArchiveLook.Skipped(ArchiveSkip.SeveralGames);
        }

        var (item, system) = games[0];
        return ArchiveLook.Found(new ArchiveGame(system!, item.Name, item.Size, item.Crc));
    }

    private static string? Hex(long crc) => crc > 0 ? ((uint)crc).ToString("X8") : null;

    private static List<Item>? ZipEntries(Stream stream, IReadOnlyList<GameSystem> systems)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count > MaxEntries)
        {
            return null;
        }

        var items = new List<Item>();
        foreach (var e in zip.Entries)
        {
            var directory = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
            var name = e.FullName.Replace('\\', '/');
            // A password-protected entry cannot be read: AES is refused at once, the old kind gives garbage.
            // Opening it and reading one byte finds out. Only a game-looking entry is tried, so the rest stays untouched.
            var locked = !directory && e.Length > 0 && GameTitles.SystemFor(name, systems) is not null && !CanRead(e);
            items.Add(new Item(name, directory, e.Length, e.Crc32 == 0 && e.Length > 0 ? null : e.Crc32.ToString("X8"), locked));
        }

        return items;
    }

    private static bool CanRead(ZipArchiveEntry entry)
    {
        try
        {
            using var s = entry.Open();
            _ = s.ReadByte();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static List<Item>? SevenZipEntries(Stream stream)
    {
        using var archive = SevenZipArchive.Open(stream);
        var items = new List<Item>();
        foreach (var e in archive.Entries)
        {
            if (items.Count >= MaxEntries)
            {
                return null;
            }

            items.Add(new Item((e.Key ?? string.Empty).Replace('\\', '/'), e.IsDirectory, e.Size, e.Crc == 0 ? null : Hex(e.Crc), e.IsEncrypted));
        }

        return items;
    }
}
