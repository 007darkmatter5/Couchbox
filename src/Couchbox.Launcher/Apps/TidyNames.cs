using System.Text;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>Where a game goes and what it is called under each style (design section 5).</summary>
public static class TidyNames
{
    public const string NeedsAttentionFolder = "Needs attention";
    public const string ImportFolder = "Import";
    public const string LogFolder = ".couchbox-tidy";

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> Regions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Argentina", "Asia", "Australia", "Austria", "Belgium", "Brazil", "Canada", "China", "Croatia", "Czech", "Denmark",
        "Europe", "Finland", "France", "Germany", "Greece", "Hong Kong", "Hungary", "India", "Ireland", "Israel", "Italy",
        "Japan", "Korea", "Mexico", "Netherlands", "New Zealand", "Norway", "Poland", "Portugal", "Russia", "Scandinavia",
        "Singapore", "South Africa", "Spain", "Sweden", "Switzerland", "Taiwan", "Turkey", "UK", "Ukraine", "United Arab Emirates",
        "USA", "World", "Unknown",
    };

    /// <summary>The folder a system's games go in: NES, SNES, Nintendo 64, GameCube (Couchbox style, plain names) or nes, snes, n64, gc (ES-DE style).</summary>
    public static string SystemFolder(TidyStyle style, string systemId, string fallbackName)
    {
        var friendly = systemId.ToLowerInvariant() switch
        {
            "nes" => "NES",
            "snes" => "SNES",
            "n64" => "Nintendo 64",
            "gc" => "GameCube",
            _ => fallbackName,
        };
        return style == TidyStyle.EsDe ? systemId.ToLowerInvariant() : friendly;
    }

    /// <summary>Arcade sets go in Arcade (Couchbox style, plain names) or mame (ES-DE style), never renamed.</summary>
    public static string ArcadeFolder(TidyStyle style) => style == TidyStyle.EsDe ? "mame" : "Arcade";

    /// <summary>The file name (no extension) a game gets: the No-Intro name, or without its region under plain names.</summary>
    public static string FileBase(TidyStyle style, string canonical, bool keepRegion = false)
    {
        var name = style == TidyStyle.Plain && !keepRegion ? WithoutRegion(canonical) : canonical;
        return WindowsSafe(name);
    }

    /// <summary>"Chase (World) (v1.2) (Aftermarket) (Unl)" becomes "Chase (v1.2) (Aftermarket) (Unl)". Other tags stay.</summary>
    public static string WithoutRegion(string name)
    {
        foreach (Match m in Regex.Matches(name, @"\(([^)]*)\)", RegexOptions.CultureInvariant))
        {
            var parts = m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0 && parts.All(Regions.Contains))
            {
                var without = Spaces.Replace(name.Remove(m.Index, m.Length), " ").Trim();
                return without.Length > 0 ? without : name;
            }
        }

        return name;
    }

    /// <summary>Names a Windows PC can also open: ":" becomes " -", the other forbidden characters "_", no trailing dot or space.</summary>
    public static string WindowsSafe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (c == ':')
            {
                sb.Append(" -");
            }
            else if (c is '<' or '>' or '"' or '/' or '\\' or '|' or '?' or '*' || char.IsControl(c))
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(c);
            }
        }

        var safe = Spaces.Replace(sb.ToString(), " ").TrimEnd('.', ' ').TrimStart(' ');
        return safe.Length > 0 ? safe : "_";
    }

    public static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

    public static string Parent(string rel)
    {
        var i = rel.LastIndexOf('/');
        return i < 0 ? "" : rel[..i];
    }

    public static string LeafName(string rel)
    {
        var i = rel.LastIndexOf('/');
        return i < 0 ? rel : rel[(i + 1)..];
    }

    public static string ToFull(string rootPath, string rel) =>
        rel.Length == 0 ? rootPath : Path.Combine(rootPath, rel.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>The path relative to the root with '/' separators; null if it is not inside the root.</summary>
    public static string? ToRel(string rootPath, string full)
    {
        var root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var f = Path.GetFullPath(full);
        return f.StartsWith(root, StringComparison.Ordinal) ? f[root.Length..].Replace(Path.DirectorySeparatorChar, '/') : null;
    }
}
