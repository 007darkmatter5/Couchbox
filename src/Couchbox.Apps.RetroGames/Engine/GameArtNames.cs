using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>Where one system's box art comes from. Kept in code, not in the catalog.</summary>
public sealed record ArtSystem(string Id, string Repo, int ScreenScraperId);

public static class ArtSystems
{
    public static readonly IReadOnlyList<ArtSystem> All =
    [
        new("nes", "Nintendo_-_Nintendo_Entertainment_System", 3),
        new("snes", "Nintendo_-_Super_Nintendo_Entertainment_System", 4),
        new("n64", "Nintendo_-_Nintendo_64", 14),
        new("gc", "Nintendo_-_GameCube", 13),
        // Arcade (MAME): libretro lists its pictures by the MAME description; ScreenScraper's system 75 is MAME.
        new("arcade", "MAME", 75),
    ];

    /// <summary>Null for a system with no art list: it gets a title card and no downloads.</summary>
    public static ArtSystem? Find(string systemId) =>
        All.FirstOrDefault(s => string.Equals(s.Id, systemId, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The shipped libretro-thumbnails name lists, read once per system on first use.</summary>
public static class ArtNameLists
{
    private static readonly Dictionary<string, Lazy<ArtNameIndex?>> Lists = ArtSystems.All
        .ToDictionary(s => s.Id, s => new Lazy<ArtNameIndex?>(() => Load(s.Id), LazyThreadSafetyMode.ExecutionAndPublication));

    public static ArtNameIndex? For(string systemId) =>
        Lists.TryGetValue(systemId.ToLowerInvariant(), out var list) ? list.Value : null;

    private static ArtNameIndex? Load(string systemId)
    {
        using var raw = typeof(ArtNameLists).Assembly.GetManifestResourceStream($"ArtNames.{systemId}.txt.gz");
        if (raw is null)
        {
            return null;
        }

        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        var names = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                names.Add(line);
            }
        }

        return new ArtNameIndex(names);
    }
}

/// <summary>One system's art names, and the rules for picking the one that belongs to a game file.</summary>
public sealed class ArtNameIndex
{
    private static readonly Regex Tags = new(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant);
    private static readonly Regex Parens = new(@"\(([^)]*)\)", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);
    private static readonly char[] Replaced = ['&', '*', '/', ':', '`', '<', '>', '?', '\\', '|', '"'];

    /// <summary>Region order when the game file does not say (or its region has no art).</summary>
    private static readonly string[] RegionOrder = ["USA", "USA, Europe", "World", "Europe", "Japan"];

    private sealed record Candidate(string Name, bool HasBracket, string? Region, int Parens);

    private readonly Dictionary<string, string> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Candidate>> _byTitle = new(StringComparer.Ordinal);

    public ArtNameIndex(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            _exact.TryAdd(name, name);
            var title = Normalize(Tags.Replace(name, " "));
            if (title.Length == 0)
            {
                continue;
            }

            var parens = Parens.Matches(name);
            var candidate = new Candidate(name, name.Contains('['), parens.Count > 0 ? parens[0].Groups[1].Value.Trim() : null, parens.Count);
            if (!_byTitle.TryGetValue(title, out var list))
            {
                _byTitle[title] = list = [];
            }

            list.Add(candidate);
        }

        Count = _exact.Count;
    }

    public int Count { get; }

    /// <summary>libretro writes these characters as "_" in picture names.</summary>
    public static string Sanitize(string name) => string.Join('_', name.Split(Replaced));

    /// <summary>The art name for a game file name (no extension, tags kept), or null when nothing fits.</summary>
    public string? Match(string romBase)
    {
        if (string.IsNullOrWhiteSpace(romBase))
        {
            return null;
        }

        if (_exact.TryGetValue(Sanitize(romBase), out var exact))
        {
            return exact;
        }

        var title = Tags.Replace(romBase, " ");
        var found = new List<Candidate>();
        foreach (var key in TitleKeys(title))
        {
            if (_byTitle.TryGetValue(key, out var list))
            {
                found.AddRange(list);
            }
        }

        if (found.Count == 0)
        {
            return null;
        }

        var romRegion = RomRegion(romBase);
        return found.Distinct()
            .OrderBy(c => c.HasBracket ? 1 : 0)
            .ThenBy(c => RegionRank(c.Region, romRegion))
            .ThenBy(c => c.Parens)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .First().Name;
    }

    private static int RegionRank(string? region, string? romRegion)
    {
        if (romRegion is not null && string.Equals(region, romRegion, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var at = region is null ? -1 : Array.FindIndex(RegionOrder, r => string.Equals(r, region, StringComparison.OrdinalIgnoreCase));
        return at < 0 ? RegionOrder.Length + 1 : at + 1;
    }

    private static string? RomRegion(string romBase)
    {
        var first = Parens.Match(romBase);
        if (!first.Success)
        {
            return null;
        }

        var tag = first.Groups[1].Value.Trim();
        return tag switch
        {
            "U" => "USA",
            "E" => "Europe",
            "J" => "Japan",
            "W" => "World",
            "UE" => "USA, Europe",
            _ => tag.Length == 0 ? null : tag,
        };
    }

    /// <summary>The title as written, and with its leading article moved to the end or back ("The X" and "X, The").</summary>
    private static IEnumerable<string> TitleKeys(string title)
    {
        var t = Spaces.Replace(title.Trim(), " ");
        if (t.Length == 0)
        {
            yield break;
        }

        yield return Normalize(t);
        foreach (var article in new[] { "The", "An", "A" })
        {
            if (t.StartsWith(article + " ", StringComparison.OrdinalIgnoreCase) && t.Length > article.Length + 1)
            {
                yield return Normalize(t[(article.Length + 1)..] + ", " + t[..article.Length]);
            }

            if (t.EndsWith(", " + article, StringComparison.OrdinalIgnoreCase) && t.Length > article.Length + 2)
            {
                yield return Normalize(t[^article.Length..] + " " + t[..^(article.Length + 2)]);
            }
        }
    }

    /// <summary>Same characters libretro replaces, dots and underscores as spaces, one space, lower case.</summary>
    private static string Normalize(string s) =>
        Spaces.Replace(Sanitize(s).Replace('_', ' ').Replace('.', ' '), " ").Trim().ToLowerInvariant();
}
