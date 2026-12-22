using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Toast;

/// <summary>Where the notification settings live: the data partition, so they survive updates and A/B rollbacks.</summary>
public sealed record ToastPaths
{
    public const int Port = 8765;

    public string Directory { get; init; } = "/var/lib/couchbox/toast";

    public string SettingsFile => Path.Combine(Directory, "settings.json");

    /// <summary>The access token (mode 0600). Never part of any report or upload.</summary>
    public string TokenFile => Path.Combine(Directory, "token");

    /// <summary>A private home folder for the chime player, holding the same sound setup Plex uses.</summary>
    public string ChimeHome => Path.Combine(Directory, "chime-home");

    public static ToastPaths Default { get; } = new();
}

/// <summary>
/// Everything about notifications that a person can change. A new box, a missing file and a broken file all mean the defaults, and the
/// default is OFF: nothing listens, nothing is drawn and no token exists until somebody turns it on.
/// </summary>
public sealed record ToastSettings
{
    public static readonly int[] Durations = [4, 6, 8, 10];

    public bool Enabled { get; init; }

    public ToastCorner Corner { get; init; } = ToastCorner.TopRight;

    public int DurationSeconds { get; init; } = 6;

    /// <summary>A soft sound with each toast. On by default (it only does anything once notifications are on).</summary>
    public bool Chime { get; init; } = true;

    public bool QuietHours { get; init; }

    /// <summary>Minutes after midnight, local time.</summary>
    public int QuietFromMinutes { get; init; } = 22 * 60;

    public int QuietToMinutes { get; init; } = 7 * 60;

    /// <summary>Hold toasts while Plex is playing a video (not while its menus are on).</summary>
    public bool HideWhilePlexPlaying { get; init; } = true;

    public bool HideWhileGame { get; init; } = true;

    public bool Radarr { get; init; } = true;

    public bool Sonarr { get; init; } = true;

    public bool Lidarr { get; init; } = true;

    public bool HomeAssistant { get; init; } = true;

    public bool Apps { get; init; } = true;

    /// <summary>Anything else that sends a generic toast.</summary>
    public bool Other { get; init; } = true;

    /// <summary>"Upgraded: ..." messages from Radarr, Sonarr and Lidarr.</summary>
    public bool Upgrades { get; init; } = true;

    public bool SourceOn(ToastSource source) => source switch
    {
        ToastSource.Radarr => Radarr,
        ToastSource.Sonarr => Sonarr,
        ToastSource.Lidarr => Lidarr,
        ToastSource.HomeAssistant => HomeAssistant,
        ToastSource.App => Apps,
        _ => Other,
    };

    /// <summary>The same settings with every value brought into its allowed range.</summary>
    public ToastSettings Clamped() => this with
    {
        Corner = Enum.IsDefined(Corner) ? Corner : ToastCorner.TopRight,
        DurationSeconds = Durations.Contains(DurationSeconds) ? DurationSeconds : Durations.OrderBy(d => Math.Abs(d - DurationSeconds)).First(),
        QuietFromMinutes = Math.Clamp(QuietFromMinutes, 0, 1439),
        QuietToMinutes = Math.Clamp(QuietToMinutes, 0, 1439),
    };

    /// <summary>Quiet hours cross midnight when the end is before the start. Equal start and end is "never".</summary>
    public bool InQuietHours(TimeSpan localTimeOfDay)
    {
        if (!QuietHours || QuietFromMinutes == QuietToMinutes)
        {
            return false;
        }

        var now = (int)localTimeOfDay.TotalMinutes;
        return QuietFromMinutes < QuietToMinutes
            ? now >= QuietFromMinutes && now < QuietToMinutes
            : now >= QuietFromMinutes || now < QuietToMinutes;
    }

    public static string Clock(int minutes) => string.Create(CultureInfo.InvariantCulture, $"{Math.Clamp(minutes, 0, 1439) / 60:00}:{Math.Clamp(minutes, 0, 1439) % 60:00}");
}

/// <summary>Reads and writes settings.json. Never throws on read: anything wrong is the default (off).</summary>
public sealed class ToastSettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly ToastPaths _paths;
    private readonly object _lock = new();

    public ToastSettingsStore(ToastPaths paths) => _paths = paths;

    public ToastSettings Load()
    {
        lock (_lock)
        {
            try
            {
                var info = new FileInfo(_paths.SettingsFile);
                if (!info.Exists || info.Length > 16 * 1024)
                {
                    return new ToastSettings();
                }

                return JsonSerializer.Deserialize<ToastSettings>(File.ReadAllText(_paths.SettingsFile), Options)?.Clamped() ?? new ToastSettings();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                return new ToastSettings();
            }
        }
    }

    /// <summary>Saves the settings; false when the disk refused (the caller keeps the old ones).</summary>
    public bool Save(ToastSettings settings)
    {
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(_paths.Directory);
                var temp = Path.Combine(_paths.Directory, $".settings.{Environment.ProcessId}.tmp");
                File.WriteAllText(temp, JsonSerializer.Serialize(settings.Clamped(), Options));
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(temp, _paths.SettingsFile, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
