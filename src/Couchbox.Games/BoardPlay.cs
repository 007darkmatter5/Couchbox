namespace Couchbox.Games;

/// <summary>
/// Per-board list of systems that stay visible but cannot be played.
/// The file is config/games/boards/&lt;board&gt;.toml, shipped at
/// /usr/share/couchbox/boards/&lt;board&gt;.toml.
/// </summary>
public static class BoardPlay
{
    public const string NotPlayable = "Not playable on this platform";

    public static string Directory { get; set; } = "/usr/share/couchbox/boards";

    public static bool IsBlocked(string? board, string systemId)
    {
        if (string.IsNullOrWhiteSpace(board) || board is "x86_64" or "x86-64")
        {
            return false;
        }

        var path = Path.Combine(Directory, board + ".toml");
        if (!File.Exists(path))
        {
            return false;
        }

        return ParseBlocked(File.ReadAllText(path)).Contains(systemId);
    }

    public static IReadOnlySet<string> ParseBlocked(string text)
    {
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inSection = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                inSection = line.Equals("[blocked]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inSection)
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            blocked.Add(line[..eq].Trim());
        }

        return blocked;
    }
}
