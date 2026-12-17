using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// One cartridge system's shipped game list (see scripts/game-lists.py). It answers two questions: "which game has this
/// content" (size and CRC32, how a file is told for sure) and "which games have this name" (how a file is guessed at,
/// and how a person searches when they name a game themselves). Read once, on first use.
/// </summary>
public sealed class GameList
{
    private static readonly Regex Tags = new(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    private readonly Dictionary<ulong, List<string>> _byContent = [];
    private readonly Dictionary<string, List<string>> _byTitle = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _byFullName = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedSet<string> _names = new(StringComparer.Ordinal);

    private readonly bool _loose;

    /// <summary>Nintendo 64 and GameCube titles are matched loosely (see <see cref="LooseTitleKey"/>): their files are named in many ways.</summary>
    public static bool IsLoose(string systemId) => systemId is "n64" or "gc";

    public GameList(string systemId, IEnumerable<string> lines)
    {
        SystemId = systemId;
        _loose = IsLoose(systemId);
        foreach (var line in lines)
        {
            var parts = line.Split('\t', 4);
            if (parts.Length != 4 || !uint.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out var crc)
                || !long.TryParse(parts[1], out var size))
            {
                continue;
            }

            var name = parts[3];
            var key = Key(crc, size);
            if (!_byContent.TryGetValue(key, out var names))
            {
                _byContent[key] = names = [];
            }

            if (!names.Contains(name))
            {
                names.Add(name);
            }

            if (_names.Add(name))
            {
                _byFullName[name] = name;
                var title = _loose ? LooseTitleKey(name) : TitleKey(name);
                if (title.Length > 0)
                {
                    if (!_byTitle.TryGetValue(title, out var same))
                    {
                        _byTitle[title] = same = [];
                    }

                    same.Add(name);
                }
            }
        }
    }

    public string SystemId { get; }

    /// <summary>Every game name in the list, sorted. What a person searches when they name a game themselves.</summary>
    public IReadOnlyCollection<string> Names => _names;

    private static ulong Key(uint crc, long size) => ((ulong)crc << 32) | (uint)size;

    /// <summary>The names of the games with exactly this content (normally one). Empty when none.</summary>
    public IReadOnlyList<string> FindContent(uint crc, long size) =>
        _byContent.TryGetValue(Key(crc, size), out var names) ? names : [];

    /// <summary>The game's name as the list spells it, when this whole name (case ignored) is in the list; else null.</summary>
    public string? FindExactName(string baseName) => _byFullName.TryGetValue(baseName, out var name) ? name : null;

    /// <summary>The games whose name, without region and other tags and ignoring case, is this title.</summary>
    public IReadOnlyList<string> FindTitle(string baseName)
    {
        var key = _loose ? LooseTitleKey(baseName) : TitleKey(baseName);
        return key.Length > 0 && _byTitle.TryGetValue(key, out var names) ? names : [];
    }

    /// <summary>Game names that contain every word typed, case ignored, best (shortest) first. For the Identify search.</summary>
    public List<string> Search(string text, int max = 50)
    {
        var words = Spaces.Split(text.Trim().ToLowerInvariant()).Where(w => w.Length > 0).ToArray();
        var hits = _names.Where(n => words.All(w => n.Contains(w, StringComparison.OrdinalIgnoreCase)));
        return hits.OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).Take(max).ToList();
    }

    /// <summary>"Super Mario World (USA) (Rev 1)" and "super_mario_world.sfc"-like names meet at "super mario world".</summary>
    public static string TitleKey(string baseName)
    {
        var cleaned = Tags.Replace(baseName, " ").Replace('_', ' ').Replace('.', ' ');
        return Spaces.Replace(cleaned, " ").Trim().ToLowerInvariant();
    }

    /// <summary>
    /// For disc and big-cartridge names, which come as "Legend of Zelda, The - The Wind Waker (USA)", "Legend of Zelda, The_ The Wind Waker" or
    /// "The Legend of Zelda - The Wind Waker": tags dropped, every mark (colon, dash, comma, underscore) a space, the word "the" left out.
    /// All three meet at "legend of zelda wind waker".
    /// </summary>
    public static string LooseTitleKey(string baseName)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        foreach (var c in Tags.Replace(baseName, " ").ToLowerInvariant() + " ")
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (sb.Length > 0)
            {
                var word = sb.ToString();
                sb.Clear();
                if (word != "the")
                {
                    words.Add(word);
                }
            }
        }

        return string.Join(' ', words);
    }

    /// <summary>The first (...) group of a No-Intro name, which is its region: "Super Mario World (USA)" gives "USA".</summary>
    public static string? Region(string name)
    {
        var m = Regex.Match(name, @"\(([^)]*)\)", RegexOptions.CultureInvariant);
        return m.Success ? m.Groups[1].Value : null;
    }
}

/// <summary>The shipped game lists (NES, SNES, Nintendo 64, GameCube), each read from the Retro Games app's embedded resources once, when first asked for. The arcade list stays with Couchbox (<see cref="ArcadeLists"/>): the library scan needs it too.</summary>
public static class GameLists
{
    private static readonly Dictionary<string, Lazy<GameList?>> Lists = new[] { "nes", "snes", "n64", "gc" }
        .ToDictionary(id => id, id => new Lazy<GameList?>(() => LoadList(id), LazyThreadSafetyMode.ExecutionAndPublication));

    /// <summary>The list for a system id ("nes", "snes", "n64", "gc"); null for a system with no list.</summary>
    public static GameList? For(string systemId) =>
        Lists.TryGetValue(systemId.ToLowerInvariant(), out var list) ? list.Value : null;

    private static GameList? LoadList(string id) => ReadLines(id) is { } lines ? new GameList(id, lines) : null;

    private static List<string>? ReadLines(string name)
    {
        using var raw = typeof(GameLists).Assembly.GetManifestResourceStream($"GameLists.{name}.txt.gz");
        if (raw is null)
        {
            return null;
        }

        using var gz = new GZipStream(raw, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0)
            {
                lines.Add(line);
            }
        }

        return lines;
    }
}
