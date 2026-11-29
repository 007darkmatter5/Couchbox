namespace Couchbox.Launcher.Settings;

/// <summary>
/// The time shown on screen. A file on the data partition can name an IANA
/// zone later. Until then the box uses the system zone.
/// </summary>
public static class BoxClock
{
    public const string SettingPath = "/var/lib/couchbox/timezone";

    public static TimeZoneInfo Resolve(string? settingPath = null, TimeZoneInfo? system = null)
    {
        system ??= TimeZoneInfo.Local;
        var path = settingPath ?? SettingPath;
        try
        {
            if (!File.Exists(path))
            {
                return system;
            }

            var id = File.ReadAllText(path).Trim();
            if (id.Length == 0)
            {
                return system;
            }

            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (TimeZoneNotFoundException)
        {
            return system;
        }
        catch (InvalidTimeZoneException)
        {
            return system;
        }
        catch (IOException)
        {
            return system;
        }
        catch (UnauthorizedAccessException)
        {
            return system;
        }
    }

    public static string Format(DateTimeOffset instant, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(instant, zone);
        return local.ToString("HH:mm:ss") + " " + ZoneLabel(zone);
    }

    public static string ZoneLabel(TimeZoneInfo zone) =>
        zone.Id is "UTC" or "Etc/UTC" or "Etc/GMT" ? "UTC" : zone.Id;
}
