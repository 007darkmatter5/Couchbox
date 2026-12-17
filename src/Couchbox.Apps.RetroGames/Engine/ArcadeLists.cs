using System.IO.Compression;
using System.Text;

namespace Couchbox.Launcher.Apps;

public sealed class ArcadeList
{
    private readonly Dictionary<string, ArcadeSet> _sets = new(StringComparer.OrdinalIgnoreCase);

    public ArcadeList(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var p = line.Split('\t', 4);
            if (p.Length == 4 && p[0].Length > 0)
            {
                _sets[p[0]] = new ArcadeSet(p[0], p[1] == "b", p[2].Length > 0 ? p[2] : null, p[3]);
            }
        }
    }

    public int Count => _sets.Count;

    /// <summary>The set with this name (a zip's name without ".zip"), case ignored; null when it is not one.</summary>
    public ArcadeSet? Find(string setName) => _sets.TryGetValue(setName, out var set) ? set : null;
}

/// <summary>The shipped arcade list (the MAME 2010 sets), read from the launcher's embedded resources once, when first asked for.</summary>
public static class ArcadeLists
{
    private static readonly Lazy<ArcadeList> ArcadeLazy = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    public static ArcadeList Arcade => ArcadeLazy.Value;

    private static ArcadeList Load()
    {
        using var raw = typeof(ArcadeLists).Assembly.GetManifestResourceStream("GameLists.arcade.txt.gz");
        if (raw is null)
        {
            return new ArcadeList([]);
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

        return new ArcadeList(lines);
    }
}
