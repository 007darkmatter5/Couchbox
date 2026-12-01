using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Games;

/// <summary>
/// Walks a ROM folder and writes the library database. An unknown folder
/// becomes Unsorted. A bad file is stored by its cleaned name. The scan
/// does not throw for either.
/// </summary>
public sealed class LibraryScanner
{
    private readonly SystemCatalog _systems;
    private readonly RdbCatalog _rdb;

    public LibraryScanner(SystemCatalog systems, RdbCatalog rdb)
    {
        _systems = systems;
        _rdb = rdb;
    }

    public IReadOnlyList<LibraryGame> Scan(string libraryRoot, string databasePath, string playlistDirectory)
    {
        var root = Path.GetFullPath(libraryRoot);
        Directory.CreateDirectory(playlistDirectory);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Relative(root, path))
            .Where(path => !Ignored(path))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            foreach (var part in PartsOf(root, path))
            {
                referenced.Add(part);
            }
        }

        var found = new List<Found>();
        foreach (var path in files)
        {
            if (referenced.Contains(path))
            {
                continue;
            }

            try
            {
                found.AddRange(Classify(root, path));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                found.Add(ByName(root, path, FolderSystem(path)?.Id));
            }
        }

        var games = Group(root, found, playlistDirectory);
        var bios = BiosState(root);
        using var db = new LibraryDatabase(databasePath);
        db.Replace(_systems.Systems, bios, games);
        var rootFile = Path.Combine(Path.GetDirectoryName(databasePath) ?? ".", "library-root");
        DurableFile.Write(rootFile, root + "\n");
        return db.ReadGames();
    }

    private IEnumerable<Found> Classify(string root, string relative)
    {
        var ext = Extension(relative);
        if (ext == "zip")
        {
            return ClassifyZip(root, relative);
        }

        var system = FolderSystem(relative);
        if (system is not null && !system.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            return [];
        }

        var full = Full(root, relative);
        var chd = ext == "chd" ? ChdHeader.Read(full) : null;
        var hit = chd is null ? null : _rdb.BySha1(chd.Sha1) ?? _rdb.BySha1(chd.RawSha1);
        if (system is null && hit is not null)
        {
            system = _systems.ById(hit.SystemId);
        }

        var named = Names.FromFileName(relative);
        var title = hit?.Name ?? named.Title;
        var sort = hit is null ? named.SortTitle : Names.FromCanonical(hit.Name).SortTitle;
        var info = new FileInfo(full);
        return
        [
            new Found(
                relative,
                system?.Id ?? "unsorted",
                title,
                sort.Length == 0 ? named.SortTitle : sort,
                hit?.Region ?? named.Region,
                named.Disc,
                hit is null ? "filename" : "rdb",
                null,
                chd?.Sha1,
                hit?.Serial ?? chd?.Serial,
                info.Length,
                chd?.Sha1 ?? Stamp(full),
                PartsOf(root, relative).ToList(),
                hit?.Year,
                hit?.Players,
                hit?.Genre),
        ];
    }

    private IEnumerable<Found> ClassifyZip(string root, string relative)
    {
        var full = Full(root, relative);
        var entries = new List<ZipItem>();
        try
        {
            using var zip = ZipFile.OpenRead(full);
            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0 || entry.FullName.EndsWith('/'))
                {
                    continue;
                }

                entries.Add(new ZipItem(
                    entry.Name,
                    entry.FullName,
                    entry.Length,
                    unchecked((uint)entry.Crc32)));
            }
        }
        catch (InvalidDataException)
        {
            return [ByName(root, relative, FolderSystem(relative)?.Id)];
        }

        if (entries.Count == 0)
        {
            return [ByName(root, relative, FolderSystem(relative)?.Id)];
        }

        var folder = FolderSystem(relative);
        var found = new List<Found>();
        foreach (var entry in entries)
        {
            var ext = Extension(entry.Name);
            var system = folder;
            if (system is not null && !system.Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase) && entries.Count > 1)
            {
                continue;
            }

            var crc = entry.Crc;
            var hit = _rdb.ByCrc(crc);
            if (system is null && hit is not null)
            {
                system = _systems.ById(hit.SystemId);
            }

            var named = Names.FromFileName(entries.Count == 1 ? relative : entry.Name);
            var title = hit?.Name ?? named.Title;
            var sort = hit is null ? named.SortTitle : Names.FromCanonical(hit.Name).SortTitle;
            var path = entries.Count == 1 ? relative : relative + "#" + entry.FullName.Replace('\\', '/');
            found.Add(new Found(
                path,
                system?.Id ?? "unsorted",
                title,
                sort.Length == 0 ? named.SortTitle : sort,
                hit?.Region ?? named.Region,
                named.Disc,
                hit is null ? "filename" : "rdb",
                (long)crc,
                null,
                hit?.Serial,
                entry.Length,
                crc.ToString("x8"),
                [],
                hit?.Year,
                hit?.Players,
                hit?.Genre));
        }

        return found.Count == 0 ? [ByName(root, relative, folder?.Id)] : found;
    }

    private Found ByName(string root, string relative, string? systemId)
    {
        var named = Names.FromFileName(relative);
        var full = Full(root, relative);
        var info = new FileInfo(full);
        return new Found(
            relative,
            systemId ?? "unsorted",
            named.Title,
            named.SortTitle,
            named.Region,
            named.Disc,
            "filename",
            null,
            null,
            null,
            info.Exists ? info.Length : 0,
            info.Exists ? Stamp(full) : "",
            [],
            null,
            null,
            null);
    }

    private List<LibraryGame> Group(string root, List<Found> found, string playlistDirectory)
    {
        var games = new List<LibraryGame>();
        foreach (var group in found.GroupBy(item => item.SystemId + "\n" + item.SortTitle))
        {
            var discs = group.Where(item => item.Disc is not null).Select(item => item.Disc!.Value).Distinct().Order().ToList();
            var chosen = new List<Found>();
            var alternates = new List<Found>();
            if (discs.Count >= 2)
            {
                foreach (var disc in discs)
                {
                    var options = group.Where(item => item.Disc == disc).OrderBy(item => Names.RegionRank(item.Region)).ThenBy(item => item.RelativePath, StringComparer.Ordinal).ToList();
                    chosen.Add(options[0]);
                    alternates.AddRange(options.Skip(1));
                }
            }
            else
            {
                var options = group.OrderBy(item => Names.RegionRank(item.Region)).ThenBy(item => item.RelativePath, StringComparer.Ordinal).ToList();
                chosen.Add(options[0]);
                alternates.AddRange(options.Skip(1));
            }

            var face = chosen.OrderBy(item => Names.RegionRank(item.Region)).First();
            var roms = new List<LibraryRom>();
            foreach (var item in chosen)
            {
                roms.Add(Rom(item, discs.Count >= 2 ? "disc" : "primary"));
                foreach (var part in item.Parts)
                {
                    var full = Full(root, part);
                    var info = new FileInfo(full);
                    roms.Add(new LibraryRom(part, "part", info.Exists ? info.Length : 0, info.Exists ? Stamp(full) : "", null, null, null));
                }
            }

            foreach (var item in alternates)
            {
                roms.Add(Rom(item, "alternate"));
            }

            if (discs.Count >= 2)
            {
                var slug = face.SystemId + "-" + Slug(face.SortTitle);
                var lines = chosen.Select(item => Full(root, item.RelativePath.Split('#')[0]));
                File.WriteAllLines(Path.Combine(playlistDirectory, slug + ".m3u"), lines);
            }

            var system = _systems.ById(face.SystemId);
            var biosNeeded = system?.BiosRequired == true && !BiosPresent(root, system);
            games.Add(new LibraryGame(
                IdOf(face.SystemId + "\n" + face.SortTitle),
                face.SystemId,
                face.Title,
                face.SortTitle,
                face.Region,
                face.Year,
                face.Players,
                face.Genre,
                face.IdentifiedBy,
                biosNeeded,
                roms));
        }

        return games;
    }

    private static LibraryRom Rom(Found item, string role) =>
        new(item.RelativePath, role, item.Size, item.Stamp, item.Crc32, item.Sha1, item.Serial);

    private GameSystem? FolderSystem(string relative)
    {
        var directory = Path.GetDirectoryName(relative)?.Replace('\\', '/');
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        var parts = directory.Split('/');
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            var match = _systems.MatchFolder(parts[i]);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private Dictionary<string, string> BiosState(string root)
    {
        var present = BiosFiles(root);
        var state = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var system in _systems.Systems)
        {
            if (!system.BiosRequired)
            {
                state[system.Id] = system.BiosFiles.Count == 0 ? "none" : BiosPresent(present, system) ? "ok" : "none";
                continue;
            }

            state[system.Id] = BiosPresent(present, system) ? "ok" : "missing";
        }

        state["unsorted"] = "none";
        return state;
    }

    private static bool BiosPresent(string root, GameSystem system) =>
        BiosPresent(BiosFiles(root), system);

    private static bool BiosPresent(HashSet<string> present, GameSystem system) =>
        system.BiosFiles.Any(file => present.Contains(file));

    private static HashSet<string> BiosFiles(string root)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root))
        {
            return names;
        }

        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            if (!Path.GetFileName(directory).Equals("bios", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(directory))
            {
                names.Add(Path.GetFileName(file));
            }
        }

        return names;
    }

    private static IEnumerable<string> PartsOf(string root, string relative)
    {
        var ext = Extension(relative);
        if (ext is not ("cue" or "m3u" or "gdi"))
        {
            yield break;
        }

        var directory = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
        foreach (var line in File.ReadLines(Full(root, relative)))
        {
            var name = ListedFile(line, ext);
            if (name is null)
            {
                continue;
            }

            var combined = directory.Length == 0 ? name : directory + "/" + name.Replace('\\', '/');
            yield return combined.Replace('\\', '/');
        }
    }

    private static string? ListedFile(string line, string ext)
    {
        var trimmed = line.Trim();
        if (ext == "cue")
        {
            if (!trimmed.StartsWith("FILE", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var quote = trimmed.IndexOf('"');
            if (quote >= 0)
            {
                var end = trimmed.IndexOf('"', quote + 1);
                return end > quote ? trimmed[(quote + 1)..end] : null;
            }

            var bits = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return bits.Length >= 2 ? bits[1] : null;
        }

        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
        {
            return null;
        }

        return trimmed.Trim('"');
    }

    private static bool Ignored(string relative)
    {
        var name = Path.GetFileName(relative);
        if (name.StartsWith('.'))
        {
            return true;
        }

        foreach (var part in relative.Split('/'))
        {
            if (part.Equals("bios", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string Stamp(string path)
    {
        var buffer = new byte[65536];
        using var stream = File.OpenRead(path);
        var read = stream.Read(buffer);
        return Convert.ToHexString(SHA1.HashData(buffer.AsSpan(0, read))).ToLowerInvariant();
    }

    private static string Slug(string text)
    {
        var buffer = new char[text.Length];
        var length = 0;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                buffer[length++] = char.ToLowerInvariant(ch);
            }
            else if (length > 0 && buffer[length - 1] != '-')
            {
                buffer[length++] = '-';
            }
        }

        if (length > 0 && buffer[length - 1] == '-')
        {
            length--;
        }

        return new string(buffer, 0, length);
    }

    private static string IdOf(string text) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string Relative(string root, string path) =>
        Path.GetRelativePath(root, path).Replace('\\', '/');

    private static string Full(string root, string relative) =>
        Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private readonly record struct ZipItem(string Name, string FullName, long Length, uint Crc);

    private static string Extension(string path)
    {
        var name = path.Split('#')[0];
        return Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
    }

    private sealed record Found(
        string RelativePath,
        string SystemId,
        string Title,
        string SortTitle,
        string? Region,
        int? Disc,
        string IdentifiedBy,
        long? Crc32,
        string? Sha1,
        string? Serial,
        long Size,
        string Stamp,
        List<string> Parts,
        int? Year,
        int? Players,
        string? Genre);
}
