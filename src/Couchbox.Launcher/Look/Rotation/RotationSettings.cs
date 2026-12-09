using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;

namespace Couchbox.Launcher.Look;

/// <summary>How often the Home picture changes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RotationFrequency
{
    Every15Minutes,
    EveryHour,
    Every6Hours,
    OnceADay,
    EachStart,
}

/// <summary>The places a picture can come from.</summary>
public enum RotationSourceKind
{
    Nasa,
    Wikimedia,
    Unsplash,
    Pexels,
    Folders,
}

/// <summary>
/// The rotating-backgrounds choices, kept in one small JSON file. Off by default. Nothing here is a key or a mount path:
/// the pictures folder is a network folder id and name plus a path inside it.
/// </summary>
public sealed record RotationSettings
{
    public bool Enabled { get; init; }

    public bool Nasa { get; init; } = true;

    public bool Wikimedia { get; init; } = true;

    public bool Unsplash { get; init; }

    public bool Pexels { get; init; }

    public bool Folders { get; init; }

    public IReadOnlyList<string> Themes { get; init; } = RotationThemes.Defaults;

    public string? CustomWord { get; init; }

    public RotationFrequency Frequency { get; init; } = RotationFrequency.EveryHour;

    public string? FolderId { get; init; }

    public string? FolderName { get; init; }

    public string? FolderPath { get; init; }

    public IReadOnlyList<string> FolderThemes { get; init; } = [];

    [JsonIgnore]
    public bool HasFolder => !string.IsNullOrEmpty(FolderId) && FolderPath is not null;

    public bool IsOn(RotationSourceKind kind) => kind switch
    {
        RotationSourceKind.Nasa => Nasa,
        RotationSourceKind.Wikimedia => Wikimedia,
        RotationSourceKind.Unsplash => Unsplash,
        RotationSourceKind.Pexels => Pexels,
        _ => Folders,
    };

    public RotationSettings With(RotationSourceKind kind, bool on) => kind switch
    {
        RotationSourceKind.Nasa => this with { Nasa = on },
        RotationSourceKind.Wikimedia => this with { Wikimedia = on },
        RotationSourceKind.Unsplash => this with { Unsplash = on },
        RotationSourceKind.Pexels => this with { Pexels = on },
        _ => this with { Folders = on },
    };

    /// <summary>The themes to search for: the ticked ones, then the custom word.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> SearchThemes =>
        [.. Themes, .. (string.IsNullOrEmpty(CustomWord) ? [] : new[] { CustomWord })];

    /// <summary>
    /// Cleans whatever was read or typed: unknown themes and folder names dropped, a bad word or path forgotten, a keyed
    /// source switched off when its key is missing. The result is always safe to use and to save.
    /// </summary>
    public RotationSettings Normalized(bool hasUnsplashKey, bool hasPexelsKey)
    {
        var themes = (Themes ?? []).Where(t => RotationThemes.All.Contains(t)).Distinct().ToList();
        var word = RotationThemes.CheckWord(CustomWord, out var cleaned) ? cleaned : null;
        var folderOk = !string.IsNullOrEmpty(FolderId) && FolderId.Length <= 100 && RomsPath.IsSafeRelative(FolderPath, allowRoot: true);
        return this with
        {
            Themes = themes,
            CustomWord = word,
            Frequency = Enum.IsDefined(Frequency) ? Frequency : RotationFrequency.EveryHour,
            Unsplash = Unsplash && hasUnsplashKey,
            Pexels = Pexels && hasPexelsKey,
            FolderId = folderOk ? FolderId : null,
            FolderName = folderOk ? RotationText.Plain(FolderName, 100) : null,
            FolderPath = folderOk ? FolderPath : null,
            FolderThemes = folderOk
                ? [.. (FolderThemes ?? []).Where(n => n.Length is > 0 and <= 255 && !n.StartsWith('.') && !n.Contains('/') && !n.Contains('\\') && !n.Any(char.IsControl)).Distinct().Take(200)]
                : [],
        };
    }
}

/// <summary>The fixed theme list and the rule for the one custom word.</summary>
public static class RotationThemes
{
    public const int MaxWord = 40;
    public const string BadWordText = "Use only letters, numbers, spaces and hyphens, up to 40 characters.";

    public static readonly IReadOnlyList<string> All = ["Space", "Nature", "Cities", "Mountains", "Ocean", "Animals", "Forests", "Deserts"];

    public static readonly IReadOnlyList<string> Defaults = ["Space", "Nature", "Mountains"];

    /// <summary>
    /// True for an empty word (cleaned to null) or a trimmed word of 1 to 40 letters, digits, spaces and hyphens. The word goes
    /// into a web address, so nothing else is let through.
    /// </summary>
    public static bool CheckWord(string? word, out string? cleaned)
    {
        cleaned = null;
        var trimmed = word?.Trim() ?? "";
        if (trimmed.Length == 0)
        {
            return true;
        }

        if (trimmed.Length > MaxWord || !trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-'))
        {
            return false;
        }

        cleaned = string.Join(' ', trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return true;
    }
}

/// <summary>Plain sentences for rotating backgrounds, in one place for the TV and the web page.</summary>
public static class RotationText
{
    public const string Waiting = "Waiting for pictures: Couchbox will try again soon.";
    public const string KeyHelp = "To use Unsplash or Pexels, add a free key on the Couchbox web page, Settings, Background.";
    public const string AddKeyFirst = "Add a key on the web page";
    public const string KeySaved = "Key saved";
    public const string KeyWorks = "Key works.";
    public const string NoFolder = "No pictures folder chosen yet.";

    public static string Every(RotationFrequency f) => f switch
    {
        RotationFrequency.Every15Minutes => "Every 15 minutes",
        RotationFrequency.EveryHour => "Every hour",
        RotationFrequency.Every6Hours => "Every 6 hours",
        RotationFrequency.OnceADay => "Once a day",
        _ => "Each time Couchbox starts",
    };

    public static TimeSpan? Interval(RotationFrequency f) => f switch
    {
        RotationFrequency.Every15Minutes => TimeSpan.FromMinutes(15),
        RotationFrequency.EveryHour => TimeSpan.FromHours(1),
        RotationFrequency.Every6Hours => TimeSpan.FromHours(6),
        RotationFrequency.OnceADay => TimeSpan.FromDays(1),
        _ => null,
    };

    public static string SourceName(RotationSourceKind k) => k switch
    {
        RotationSourceKind.Nasa => "NASA space pictures",
        RotationSourceKind.Wikimedia => "Wikimedia Commons",
        RotationSourceKind.Unsplash => "Unsplash",
        RotationSourceKind.Pexels => "Pexels",
        _ => "Your own folders",
    };

    /// <summary>Strips tags and entities, drops control characters, squeezes spaces and cuts to a length. Credits are text only.</summary>
    public static string Plain(string? text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var noTags = Regex.Replace(text, "<[^>]*>", " ", RegexOptions.None, TimeSpan.FromMilliseconds(200));
        var decoded = System.Net.WebUtility.HtmlDecode(noTags);
        var clean = new string([.. decoded.Select(c => char.IsControl(c) ? ' ' : c)]);
        clean = string.Join(' ', clean.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= max ? clean : clean[..(max - 1)].TrimEnd() + "…";
    }
}

/// <summary>
/// rotation.json in the look folder (file 0600): written whole to a temp file and renamed. A missing or damaged file
/// means rotation is off with the defaults. Changes are seen at once by the service through <see cref="Changed"/>.
/// </summary>
public sealed class RotationSettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _file;
    private readonly Func<RotationKeyKind, bool> _hasKey;
    private readonly object _lock = new();
    private RotationSettings? _cached;

    public RotationSettingsStore(string directory, Func<RotationKeyKind, bool> hasKey)
    {
        _file = Path.Combine(directory, "rotation.json");
        _hasKey = hasKey;
    }

    public event Action? Changed;

    /// <summary>The settings now: cleaned, and with a keyed source off while its key is missing.</summary>
    public RotationSettings Current
    {
        get
        {
            lock (_lock)
            {
                return (_cached ??= Read()).Normalized(_hasKey(RotationKeyKind.Unsplash), _hasKey(RotationKeyKind.Pexels));
            }
        }
    }

    /// <summary>Applies a change to the current settings and saves it. False when it could not be written.</summary>
    public bool Update(Func<RotationSettings, RotationSettings> change)
    {
        lock (_lock)
        {
            var next = change(Current).Normalized(_hasKey(RotationKeyKind.Unsplash), _hasKey(RotationKeyKind.Pexels));
            if (!SecretFile.Write(_file, JsonSerializer.SerializeToUtf8Bytes(next, Json)))
            {
                return false;
            }

            _cached = next;
        }

        Changed?.Invoke();
        return true;
    }

    private RotationSettings Read()
    {
        try
        {
            return JsonSerializer.Deserialize<RotationSettings>(File.ReadAllText(_file)) ?? new RotationSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new RotationSettings();
        }
    }
}

/// <summary>Writes a small file readable only by the launcher user (folder 0700, file 0600), through a temp file and a rename.</summary>
public static class SecretFile
{
    public static bool Write(string file, byte[] bytes)
    {
        var temp = "";
        try
        {
            var dir = Path.GetDirectoryName(file)!;
            if (!Directory.Exists(dir))
            {
                if (OperatingSystem.IsWindows())
                {
                    Directory.CreateDirectory(dir);
                }
                else
                {
                    Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            temp = Path.Combine(dir, "." + Guid.NewGuid().ToString("N") + ".tmp");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temp, options))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }

            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                if (temp.Length > 0)
                {
                    File.Delete(temp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing more to do.
            }

            return false;
        }
    }
}
