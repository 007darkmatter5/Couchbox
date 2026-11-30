using System.Text;

namespace Couchbox.Games;

/// <summary>Display names, region preference, and disc numbers from a file name.</summary>
static class Names
{
    private static readonly string[] Regions = ["USA", "World", "Europe", "Japan"];

    public static int RegionRank(string? region) => region switch
    {
        "USA" => 0,
        "World" => 1,
        "Europe" => 2,
        "Japan" => 3,
        null or "" => 5,
        _ => 4,
    };

    public static (string Title, string SortTitle, string? Region, int? Disc) FromFileName(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName.Replace('\\', '/'));
        return Clean(stem);
    }

    public static (string Title, string SortTitle, string? Region, int? Disc) FromCanonical(string name)
    {
        var (title, sort, region, disc) = Clean(name);
        return (name.Trim(), sort.Length == 0 ? title : sort, region, disc);
    }

    private static (string Title, string SortTitle, string? Region, int? Disc) Clean(string raw)
    {
        var text = raw.Replace('_', ' ');
        string? region = null;
        int? disc = null;
        var kept = new StringBuilder();
        for (var i = 0; i < text.Length;)
        {
            if (text[i] is '(' or '[')
            {
                var close = text[i] == '(' ? ')' : ']';
                var end = text.IndexOf(close, i + 1);
                if (end < 0)
                {
                    kept.Append(text[i]);
                    i++;
                    continue;
                }

                var tag = text[(i + 1)..end].Trim();
                if (region is null)
                {
                    region = MatchRegion(tag);
                }

                disc ??= MatchDisc(tag);
                i = end + 1;
                continue;
            }

            kept.Append(text[i]);
            i++;
        }

        var title = Collapse(kept.ToString());
        if (title.Length == 0)
        {
            title = Collapse(raw);
        }

        return (title, title.ToLowerInvariant(), region, disc);
    }

    private static string? MatchRegion(string tag)
    {
        foreach (var region in Regions)
        {
            if (tag.Equals(region, StringComparison.OrdinalIgnoreCase))
            {
                return region;
            }
        }

        return null;
    }

    private static int? MatchDisc(string tag)
    {
        var words = tag.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length != 2)
        {
            return null;
        }

        if (!words[0].Equals("Disc", StringComparison.OrdinalIgnoreCase)
            && !words[0].Equals("Disk", StringComparison.OrdinalIgnoreCase)
            && !words[0].Equals("CD", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return int.TryParse(words[1], out var number) ? number : null;
    }

    private static string Collapse(string text)
    {
        var buffer = new char[text.Length];
        var length = 0;
        var space = false;
        foreach (var ch in text.Trim())
        {
            if (ch is ' ' or '\t')
            {
                if (length > 0 && !space)
                {
                    buffer[length++] = ' ';
                    space = true;
                }

                continue;
            }

            buffer[length++] = ch;
            space = false;
        }

        if (length > 0 && buffer[length - 1] == ' ')
        {
            length--;
        }

        return new string(buffer, 0, length);
    }
}
