using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Apps;

/// <summary>Writes a small file through a temp file and a rename, so a half-written file is never read.</summary>
internal static class SmallFile
{
    public static bool Write(string path, string text, bool privateFile = false)
    {
        var temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, text);
            if (privateFile && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing more to do.
            }

            return false;
        }
    }
}

/// <summary>
/// The style and "Prefer compressed copies" in the Games app's config (tidy.json). It goes away when Games is removed.
/// A missing or damaged file means the defaults: Couchbox style, prefer compressed copies on.
/// </summary>
public sealed class TidySettingsStore(GamesPaths paths)
{
    private sealed record Raw(
        [property: JsonPropertyName("style")] string? Style,
        [property: JsonPropertyName("preferCompressed")] bool? PreferCompressed);

    public static string StyleId(TidyStyle style) => style switch
    {
        TidyStyle.EsDe => "esde",
        TidyStyle.Plain => "plain",
        _ => "couchbox",
    };

    public static TidyStyle? ParseStyle(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "couchbox" => TidyStyle.Couchbox,
        "esde" => TidyStyle.EsDe,
        "plain" => TidyStyle.Plain,
        _ => null,
    };

    public TidySettings Load()
    {
        try
        {
            var raw = JsonSerializer.Deserialize<Raw>(File.ReadAllText(paths.TidyFile));
            return new TidySettings(ParseStyle(raw?.Style) ?? TidyStyle.Couchbox, raw?.PreferCompressed ?? true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return TidySettings.Default;
        }
    }

    public bool Save(TidySettings settings) =>
        SmallFile.Write(paths.TidyFile, JsonSerializer.Serialize(new Raw(StyleId(settings.Style), settings.PreferCompressed)));
}

/// <summary>A game a person named: this content (size and CRC32) is this game of this system.</summary>
public sealed record IdentifiedGame(
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("crc")] string Crc,
    [property: JsonPropertyName("system")] string System,
    [property: JsonPropertyName("name")] string Name);

/// <summary>
/// The games a person named in Needs attention (identified.json, kept across updates, readable only by the launcher
/// user). It wins over every automatic check, and the same file is never asked about again, even after an undo.
/// </summary>
public sealed class IdentifiedStore(GamesPaths paths)
{
    private readonly object _gate = new();

    public List<IdentifiedGame> Load()
    {
        lock (_gate)
        {
            return ReadLocked();
        }
    }

    private List<IdentifiedGame> ReadLocked()
    {
        try
        {
            return JsonSerializer.Deserialize<List<IdentifiedGame>>(File.ReadAllText(paths.IdentifiedFile))?
                .Where(g => g is { Name.Length: > 0, System.Length: > 0, Crc.Length: 8 }).ToList() ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return [];
        }
    }

    public IdentifiedGame? Find(long size, string crc)
    {
        lock (_gate)
        {
            return ReadLocked().FirstOrDefault(g => g.Size == size && string.Equals(g.Crc, crc, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Remembers the answer, replacing an older one for the same content.</summary>
    public bool Add(IdentifiedGame game)
    {
        lock (_gate)
        {
            var all = ReadLocked();
            all.RemoveAll(g => g.Size == game.Size && string.Equals(g.Crc, game.Crc, StringComparison.OrdinalIgnoreCase));
            all.Add(game with { Crc = game.Crc.ToUpperInvariant() });
            return SmallFile.Write(paths.IdentifiedFile, JsonSerializer.Serialize(all), privateFile: true);
        }
    }
}
