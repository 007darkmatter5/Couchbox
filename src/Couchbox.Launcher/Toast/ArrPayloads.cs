using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Toast;

public enum ArrOutcome
{
    /// <summary>Radarr, Sonarr or Lidarr pressed "Test": answer 200 and show "X can reach Couchbox".</summary>
    Test,

    /// <summary>Something to show (a new item or an upgrade). See <see cref="ArrParse.Request"/>.</summary>
    Item,

    /// <summary>A real event that is not news (health, rename, delete, a download starting ...): 200, nothing shown.</summary>
    Ignored,

    /// <summary>Not recognisable as one of the three apps at all.</summary>
    Unknown,
}

public sealed record ArrParse(ArrOutcome Outcome, ToastSource Source, ToastRequest? Request, string Reason);

/// <summary>
/// Reads the JSON that Radarr, Sonarr and Lidarr post from Connect, Webhook. The app is told by the fields (movie, series, artist),
/// not by the address or the User-Agent. Every field is optional and read leniently: a missing or odd field never throws, it only makes
/// the text shorter.
/// </summary>
public static class ArrPayloads
{
    public const int SeasonPackAtLeast = 8;

    public static string AppName(ToastSource source) => source switch
    {
        ToastSource.Radarr => "Radarr",
        ToastSource.Sonarr => "Sonarr",
        ToastSource.Lidarr => "Lidarr",
        _ => "An app",
    };

    /// <param name="hint">A source hinted by the address (/webhook/radarr); the fields decide when they say something.</param>
    public static ArrParse Parse(JsonElement root, ToastSource hint = ToastSource.Other)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return new ArrParse(ArrOutcome.Unknown, ToastSource.Other, null, "not-an-object");
        }

        var source = Detect(root, hint);
        var eventType = Text(root, "eventType") ?? "";
        var isTest = eventType.Equals("Test", StringComparison.OrdinalIgnoreCase);
        if (source == ToastSource.Other)
        {
            return isTest
                ? new ArrParse(ArrOutcome.Test, ToastSource.Other, Plain("Couchbox", "A server can reach Couchbox", ToastSource.Other, ToastKind.Test), "test")
                : eventType.Length > 0
                    // Health and other app-wide events carry no movie, series or artist: acknowledged, never shown.
                    ? new ArrParse(ArrOutcome.Ignored, ToastSource.Other, null, "ignored")
                    : new ArrParse(ArrOutcome.Unknown, ToastSource.Other, null, "unknown-app");
        }

        if (isTest)
        {
            return new ArrParse(ArrOutcome.Test, source, Plain(AppName(source), AppName(source) + " can reach Couchbox", source, ToastKind.Test), "test");
        }

        var upgrade = Bool(root, "isUpgrade");
        var wanted = eventType.ToLowerInvariant() switch
        {
            // "AlbumDownload" is the older Lidarr name. "ImportComplete" is Sonarr v4's season-pack event.
            "download" or "albumdownload" or "importcomplete" or "moviefileimported" or "episodefileimported" => true,
            _ => false,
        };
        if (!wanted)
        {
            return new ArrParse(ArrOutcome.Ignored, source, null, "ignored");
        }

        var built = source switch
        {
            ToastSource.Radarr => Movie(root, upgrade),
            ToastSource.Sonarr => Episodes(root, upgrade),
            _ => Albums(root, upgrade),
        };
        return built is null
            ? new ArrParse(ArrOutcome.Ignored, source, null, "nothing-to-say")
            : new ArrParse(ArrOutcome.Item, source, built, upgrade ? "upgrade" : "new");
    }

    public static ToastSource Detect(JsonElement root, ToastSource hint)
    {
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (Has(root, "movie") || Has(root, "remoteMovie"))
            {
                return ToastSource.Radarr;
            }

            if (Has(root, "series") || Has(root, "episodes"))
            {
                return ToastSource.Sonarr;
            }

            if (Has(root, "artist") || Has(root, "albums") || Has(root, "trackFiles"))
            {
                return ToastSource.Lidarr;
            }
        }

        return hint is ToastSource.Radarr or ToastSource.Sonarr or ToastSource.Lidarr ? hint : ToastSource.Other;
    }

    private static ToastRequest? Movie(JsonElement root, bool upgrade)
    {
        var movie = Obj(root, "movie") ?? Obj(root, "remoteMovie");
        var title = movie is { } m ? Text(m, "title") : null;
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var year = movie is { } y ? Number(y, "year") : null;
        var name = year is > 0 ? $"{title} ({year.Value.ToString(CultureInfo.InvariantCulture)})" : title;
        var quality = Quality(Obj(root, "movieFile"));
        var id = movie is { } mid ? Number(mid, "id") ?? Number(mid, "tmdbId") : null;
        return Item(ToastSource.Radarr, "movie", name, 1, upgrade, quality, "New Movie: " + name, id is { } i ? "radarr:" + i.ToString(CultureInfo.InvariantCulture) : "radarr:" + name);
    }

    private static ToastRequest? Episodes(JsonElement root, bool upgrade)
    {
        var show = Obj(root, "series") is { } s ? Text(s, "title") : null;
        if (string.IsNullOrWhiteSpace(show))
        {
            return null;
        }

        var eps = new List<(int Season, int Number, string? Title, long? Id)>();
        if (root.TryGetProperty("episodes", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in list.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.Object)
                {
                    eps.Add(((int)(Number(e, "seasonNumber") ?? 0), (int)(Number(e, "episodeNumber") ?? 0), Text(e, "title"), Number(e, "id")));
                }
            }
        }

        var quality = Quality(Obj(root, "episodeFile"));
        var ids = string.Join(",", eps.Select(e => e.Id?.ToString(CultureInfo.InvariantCulture) ?? $"{e.Season}x{e.Number}").OrderBy(x => x, StringComparer.Ordinal));
        var key = $"sonarr:{show}:{ids}";
        if (eps.Count == 0)
        {
            return Item(ToastSource.Sonarr, "episode", show, 1, upgrade, quality, "New Episode: " + show, key);
        }

        if (eps.Count == 1)
        {
            var e = eps[0];
            var code = Code(e.Season, e.Number);
            var name = string.IsNullOrWhiteSpace(e.Title) ? $"{show} {code}" : $"{show} {code} – {e.Title}";
            return Item(ToastSource.Sonarr, "episode", name, 1, upgrade, quality, "New Episode: " + name, key);
        }

        var seasons = eps.Select(e => e.Season).Distinct().ToList();
        string text;
        string nameMany;
        if (seasons.Count == 1)
        {
            var season = seasons[0];
            var ordered = eps.Select(e => e.Number).OrderBy(n => n).ToList();
            if (eps.Count >= SeasonPackAtLeast)
            {
                nameMany = $"{show} Season {season.ToString(CultureInfo.InvariantCulture)}";
                text = "New Season: " + nameMany;
            }
            else
            {
                var consecutive = ordered.Zip(ordered.Skip(1), (a, b) => b - a).All(d => d == 1);
                var span = consecutive
                    ? $"{Code(season, ordered[0])}-E{ordered[^1].ToString("00", CultureInfo.InvariantCulture)}"
                    : Code(season, ordered[0]) + string.Concat(ordered.Skip(1).Select(n => ", E" + n.ToString("00", CultureInfo.InvariantCulture)));
                nameMany = $"{show} {span}";
                text = "New Episodes: " + nameMany;
            }
        }
        else
        {
            nameMany = $"{show} ({eps.Count.ToString(CultureInfo.InvariantCulture)} episodes)";
            text = "New Episodes: " + nameMany;
        }

        return Item(ToastSource.Sonarr, "episode", nameMany, eps.Count, upgrade, quality, text, key);
    }

    private static ToastRequest? Albums(JsonElement root, bool upgrade)
    {
        var artistObj = Obj(root, "artist");
        var artist = artistObj is { } a ? Text(a, "artistName") ?? Text(a, "name") : null;
        var albums = new List<string>();
        if (root.TryGetProperty("albums", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            albums.AddRange(list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => Text(x, "title")).OfType<string>().Where(t => t.Length > 0));
        }

        if (string.IsNullOrWhiteSpace(artist) && albums.Count == 0)
        {
            return null;
        }

        string quality = "";
        if (root.TryGetProperty("trackFiles", out var tf) && tf.ValueKind == JsonValueKind.Array && tf.GetArrayLength() > 0 && tf[0].ValueKind == JsonValueKind.Object)
        {
            quality = Quality(tf[0]);
        }

        artist ??= "";
        var key = $"lidarr:{artist}:{string.Join(",", albums.OrderBy(x => x, StringComparer.Ordinal))}";
        if (albums.Count <= 1)
        {
            var name = albums.Count == 1 ? (artist.Length > 0 ? $"{artist} – {albums[0]}" : albums[0]) : artist;
            return Item(ToastSource.Lidarr, "album", name, 1, upgrade, quality, "New Album: " + name, key);
        }

        var many = $"{artist} ({albums.Count.ToString(CultureInfo.InvariantCulture)} albums)";
        return Item(ToastSource.Lidarr, "album", many, albums.Count, upgrade, quality, "New Albums: " + many, key);
    }

    private static ToastRequest Item(ToastSource source, string noun, string name, int count, bool upgrade, string quality, string newText, string key)
    {
        var message = upgrade
            ? "Upgraded: " + name + (quality.Length > 0 ? $" ({quality})" : "")
            : newText;
        return new ToastRequest(
            AppName(source),
            ToastText.Cap(message, ToastText.MaxMessage),
            source,
            Key: (upgrade ? "up:" : "new:") + key,
            Kind: upgrade ? ToastKind.Upgrade : ToastKind.NewItem,
            Noun: noun,
            Name: name,
            Count: Math.Max(1, count));
    }

    private static ToastRequest Plain(string title, string message, ToastSource source, ToastKind kind) =>
        new(title, message, source, Key: null, Kind: kind);

    private static string Code(int season, int episode) =>
        string.Create(CultureInfo.InvariantCulture, $"S{season:00}E{episode:00}");

    /// <summary>The quality name from a "movieFile" / "episodeFile" / track file, a plain string or an object with a name.</summary>
    private static string Quality(JsonElement? file)
    {
        if (file is not { } f || f.ValueKind != JsonValueKind.Object || !f.TryGetProperty("quality", out var q))
        {
            return "";
        }

        if (q.ValueKind == JsonValueKind.String)
        {
            return ToastText.Cap(q.GetString() ?? "", 30);
        }

        if (q.ValueKind == JsonValueKind.Object)
        {
            if (Text(q, "name") is { } n)
            {
                return ToastText.Cap(n, 30);
            }

            if (Obj(q, "quality") is { } inner && Text(inner, "name") is { } n2)
            {
                return ToastText.Cap(n2, 30);
            }
        }

        return "";
    }

    private static bool Has(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.Object or JsonValueKind.Array;

    private static JsonElement? Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

    private static string? Text(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            _ => null,
        };
    }

    private static long? Number(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v))
        {
            return null;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n))
        {
            return n;
        }

        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s) ? s : null;
    }

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
        && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out var b) && b));
}

/// <summary>Plain-text rules for everything that reaches the TV: no control characters, one line, a length cap.</summary>
public static class ToastText
{
    public const int MaxTitle = 60;
    public const int MaxMessage = 160;

    public static string Cap(string? text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var sb = new StringBuilder(Math.Min(text.Length, max + 1));
        var space = false;
        foreach (var c in text)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            sb.Append(c);
            if (sb.Length > max + 8)
            {
                break;
            }
        }

        var s = sb.ToString().Trim();
        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }
}

/// <summary>The simple JSON of POST /api/v1/toast.</summary>
public static class GenericPayload
{
    /// <summary>The request, or null (with a reason) when there is neither a title nor a message.</summary>
    public static ToastRequest? Parse(JsonElement root, out string reason)
    {
        reason = "";
        if (root.ValueKind != JsonValueKind.Object)
        {
            reason = "Send a JSON object.";
            return null;
        }

        var title = ToastText.Cap(Read(root, "title"), ToastText.MaxTitle);
        var message = ToastText.Cap(Read(root, "message"), ToastText.MaxMessage);
        if (title.Length == 0 && message.Length == 0)
        {
            reason = "Send at least a title or a message.";
            return null;
        }

        var (source, appId) = SourceOf(Read(root, "source"));
        int? duration = null;
        if (root.TryGetProperty("duration", out var d))
        {
            if (d.ValueKind == JsonValueKind.Number && d.TryGetDouble(out var seconds))
            {
                duration = (int)Math.Clamp(Math.Round(seconds), 3, 15);
            }
            else if (d.ValueKind == JsonValueKind.String && double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
            {
                duration = (int)Math.Clamp(Math.Round(s), 3, 15);
            }
        }

        var key = ToastText.Cap(Read(root, "key"), 80);
        return new ToastRequest(title, message, source, key.Length > 0 ? key : null, duration, appId);
    }

    public static (ToastSource Source, string? AppId) SourceOf(string? text)
    {
        var s = (text ?? "").Trim().ToLowerInvariant();
        if (s.StartsWith("app:", StringComparison.Ordinal))
        {
            return (ToastSource.App, ToastText.Cap(s[4..], 40));
        }

        return s switch
        {
            "homeassistant" or "home-assistant" or "home_assistant" or "ha" or "hass" => (ToastSource.HomeAssistant, null),
            "radarr" => (ToastSource.Radarr, null),
            "sonarr" => (ToastSource.Sonarr, null),
            "lidarr" => (ToastSource.Lidarr, null),
            _ => (ToastSource.Other, null),
        };
    }

    private static string? Read(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v))
        {
            return null;
        }

        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
            _ => null,
        };
    }
}
