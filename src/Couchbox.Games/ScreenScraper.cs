using System.Text.Json;

namespace Couchbox.Games;

/// <summary>
/// ScreenScraper for one household. The developer id is whatever they typed.
/// Nothing in here is an application id.
/// </summary>
public static class ScreenScraper
{
    public const string OptionalSentence = "Optional. Art comes from libretro-thumbnails.";

    private static readonly Dictionary<string, int> Systems = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nes"] = 3,
        ["snes"] = 4,
        ["gb"] = 9,
        ["gbc"] = 10,
        ["gba"] = 12,
        ["n64"] = 14,
        ["nds"] = 15,
        ["gc"] = 13,
        ["wii"] = 16,
        ["mastersystem"] = 2,
        ["gamegear"] = 21,
        ["genesis"] = 1,
        ["segacd"] = 20,
        ["sega32x"] = 19,
        ["saturn"] = 22,
        ["dreamcast"] = 23,
        ["psx"] = 57,
        ["ps2"] = 58,
        ["psp"] = 61,
        ["pce"] = 31,
        ["pcecd"] = 114,
        ["neogeo"] = 142,
        ["arcade"] = 75,
        ["mame"] = 75,
        ["atari2600"] = 26,
        ["dos"] = 135,
        ["fds"] = 106,
        ["virtualboy"] = 11,
        ["wonderswan"] = 45,
        ["ngp"] = 25,
        ["atari7800"] = 27,
        ["lynx"] = 28,
        ["coleco"] = 48,
    };

    public static string? InfoUrl(ScrapeRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.DevId) || string.IsNullOrWhiteSpace(request.DevPassword))
        {
            return null;
        }

        var query = new List<string>
        {
            "devid=" + Uri.EscapeDataString(request.DevId.Trim()),
            "devpassword=" + Uri.EscapeDataString(request.DevPassword),
            "softname=Couchbox",
            "output=json",
            "romnom=" + Uri.EscapeDataString(request.RomName),
        };
        if (!string.IsNullOrWhiteSpace(request.User))
        {
            query.Add("ssid=" + Uri.EscapeDataString(request.User.Trim()));
            query.Add("sspassword=" + Uri.EscapeDataString(request.UserPassword ?? ""));
        }

        if (request.Crc32 is long crc)
        {
            query.Add("crc=" + (crc & 0xffffffffL).ToString("x8"));
        }

        if (request.Size is long size && size > 0)
        {
            query.Add("romtaille=" + size);
        }

        if (Systems.TryGetValue(request.SystemId, out var system))
        {
            query.Add("systemeid=" + system);
        }

        return "https://api.screenscraper.fr/api2/jeuInfos.php?" + string.Join('&', query);
    }

    public static ScrapeResult? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("response", out var response)
                || !response.TryGetProperty("jeu", out var game)
                || game.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? box = null;
            string? snap = null;
            if (game.TryGetProperty("medias", out var medias) && medias.ValueKind == JsonValueKind.Array)
            {
                foreach (var media in medias.EnumerateArray())
                {
                    var type = TextOf(media, "type");
                    var url = TextOf(media, "url");
                    if (url.Length == 0 || !url.StartsWith("https://", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (type is "box-2D" or "box-2D-us")
                    {
                        box ??= url;
                    }
                    else if (type == "ss")
                    {
                        snap ??= url;
                    }
                }
            }

            return new ScrapeResult(Year(game), Players(game), Genre(game), Rating(game), box, snap);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? Year(JsonElement game)
    {
        if (!game.TryGetProperty("dates", out var dates) || dates.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? fallback = null;
        foreach (var date in dates.EnumerateArray())
        {
            var text = TextOf(date, "text");
            if (text.Length < 4)
            {
                continue;
            }

            var region = TextOf(date, "region");
            if (region is "us" or "wor" or "ss")
            {
                return Digits(text);
            }

            fallback ??= text;
        }

        return fallback is null ? null : Digits(fallback);
    }

    private static int? Players(JsonElement game)
    {
        if (!game.TryGetProperty("joueurs", out var players))
        {
            return null;
        }

        var text = players.ValueKind == JsonValueKind.Object ? TextOf(players, "text") : players.ToString();
        return Digits(text);
    }

    private static string? Genre(JsonElement game)
    {
        if (!game.TryGetProperty("genres", out var genres) || genres.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var genre in genres.EnumerateArray())
        {
            if (!genre.TryGetProperty("noms", out var names) || names.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            string? any = null;
            foreach (var name in names.EnumerateArray())
            {
                var text = TextOf(name, "text");
                if (text.Length == 0)
                {
                    continue;
                }

                if (TextOf(name, "langue") == "en")
                {
                    return text;
                }

                any ??= text;
            }

            if (any is not null)
            {
                return any;
            }
        }

        return null;
    }

    private static string? Rating(JsonElement game)
    {
        if (!game.TryGetProperty("classifications", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string? any = null;
        foreach (var row in rows.EnumerateArray())
        {
            var text = TextOf(row, "text");
            if (text.Length == 0)
            {
                continue;
            }

            if (TextOf(row, "type").Equals("ESRB", StringComparison.OrdinalIgnoreCase))
            {
                return text;
            }

            any ??= text;
        }

        return any;
    }

    private static int? Digits(string text)
    {
        var number = "";
        foreach (var ch in text)
        {
            if (char.IsDigit(ch))
            {
                number += ch;
                if (number.Length == 4)
                {
                    break;
                }
            }
            else if (number.Length > 0)
            {
                break;
            }
        }

        return int.TryParse(number, out var value) ? value : null;
    }

    private static string TextOf(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return "";
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    }
}

public sealed record ScrapeRequest(
    string DevId,
    string DevPassword,
    string? User,
    string? UserPassword,
    string SystemId,
    string RomName,
    long? Crc32,
    long? Size,
    Action<ScrapeResult>? OnText);

public sealed record ScrapeResult(int? Year, int? Players, string? Genre, string? Rating, string? BoxUrl, string? SnapUrl);

/// <summary>The household's ScreenScraper login. The password stays in the file.</summary>
public static class ScreenScraperStore
{
    public static bool IsSaved(string path)
    {
        var secrets = Read(path);
        return secrets is not null && secrets.DevId.Length > 0 && secrets.DevPassword.Length > 0;
    }

    public static ScrapeRequest? Read(string path, string systemId, string romName, long? crc, long? size, Action<ScrapeResult>? onText)
    {
        var secrets = Read(path);
        if (secrets is null || secrets.DevId.Length == 0 || secrets.DevPassword.Length == 0)
        {
            return null;
        }

        return new ScrapeRequest(secrets.DevId, secrets.DevPassword, secrets.User, secrets.UserPassword, systemId, romName, crc, size, onText);
    }

    public static void Write(string path, string devId, string devPassword, string? user, string? userPassword)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var body = "devid=" + devId.Trim() + "\ndevpassword=" + devPassword + "\nuser=" + (user ?? "").Trim() + "\nuserpassword=" + (userPassword ?? "") + "\n";
        File.WriteAllText(path, body);
        if (OperatingSystem.IsLinux())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static Secrets? Read(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path))
        {
            var cut = line.IndexOf('=');
            if (cut <= 0)
            {
                continue;
            }

            map[line[..cut].Trim()] = line[(cut + 1)..];
        }

        map.TryGetValue("devid", out var dev);
        map.TryGetValue("devpassword", out var devPassword);
        map.TryGetValue("user", out var user);
        map.TryGetValue("userpassword", out var userPassword);
        return new Secrets(dev ?? "", devPassword ?? "", user ?? "", userPassword ?? "");
    }

    private sealed record Secrets(string DevId, string DevPassword, string User, string UserPassword);
}
