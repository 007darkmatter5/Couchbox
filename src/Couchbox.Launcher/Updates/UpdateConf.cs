namespace Couchbox.Launcher.Updates;

/// <summary>
/// The optional root-owned override /var/lib/couchbox/update/update.conf.
/// KEY=VALUE lines. Unknown keys and bad values are ignored.
///   FeedUrl=...          a URL returning the same JSON as the GitHub releases API (alone, it also turns the update list off)
///   ListUrl=...          an update list (couchbox-updates/1), http or https; may repeat (tried in order); replaces the built-in ones
///   HealthTimeoutSec=... how long the new version gets to answer /health
/// </summary>
public sealed record UpdateConf(string? FeedUrl, int? HealthTimeoutSec, IReadOnlyList<string>? ListUrls = null)
{
    public static UpdateConf Empty { get; } = new(null, null);

    public static UpdateConf Parse(string text)
    {
        string? feed = null;
        int? health = null;
        var lists = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && value[0] == value[^1] && value[0] is '"' or '\'')
            {
                value = value[1..^1];
            }

            switch (key)
            {
                case "FeedUrl":
                    if (Uri.TryCreate(value, UriKind.Absolute, out var uri)
                        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        feed = value;
                    }

                    break;
                case "ListUrl":
                    if (Uri.TryCreate(value, UriKind.Absolute, out var listUri)
                        && (listUri.Scheme == Uri.UriSchemeHttp || listUri.Scheme == Uri.UriSchemeHttps))
                    {
                        lists.Add(value);
                    }

                    break;
                case "HealthTimeoutSec":
                    if (int.TryParse(value, System.Globalization.NumberStyles.None,
                            System.Globalization.CultureInfo.InvariantCulture, out var seconds)
                        && seconds is >= 1 and <= 3600)
                    {
                        health = seconds;
                    }

                    break;
            }
        }

        return new UpdateConf(feed, health, lists);
    }

    public static UpdateConf Load(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty;
        }
        catch (IOException)
        {
            return Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return Empty;
        }
    }
}
