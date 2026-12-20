using System.Globalization;

namespace Couchbox.Apps.Weather;

/// <summary>Text for times, in the place's own clock.</summary>
public static class WeatherFormat
{
    private static readonly Dictionary<string, string> UsZones = new(StringComparer.Ordinal)
    {
        ["America/New_York"] = "ET", ["America/Detroit"] = "ET", ["America/Kentucky/Louisville"] = "ET", ["America/Indiana/Indianapolis"] = "ET", ["America/Toronto"] = "ET",
        ["America/Chicago"] = "CT", ["America/Indiana/Knox"] = "CT", ["America/Menominee"] = "CT", ["America/Winnipeg"] = "CT",
        ["America/Denver"] = "MT", ["America/Boise"] = "MT", ["America/Phoenix"] = "MT", ["America/Edmonton"] = "MT",
        ["America/Los_Angeles"] = "PT", ["America/Vancouver"] = "PT",
        ["America/Anchorage"] = "AKT", ["America/Juneau"] = "AKT", ["Pacific/Honolulu"] = "HT",
    };

    /// <summary>"CT" for America/Chicago, else "UTC-6" from the offset.</summary>
    public static string ZoneLabel(string? zoneId, int utcOffsetSeconds)
    {
        if (zoneId is not null && UsZones.TryGetValue(zoneId, out var label))
        {
            return label;
        }

        var total = TimeSpan.FromSeconds(utcOffsetSeconds);
        var sign = total < TimeSpan.Zero ? "-" : "+";
        var abs = total.Duration();
        return "UTC" + sign + abs.Hours + (abs.Minutes > 0 ? ":" + abs.Minutes.ToString("00", CultureInfo.InvariantCulture) : "");
    }

    public static string Clock(DateTime t) => t.ToString("h:mm tt", CultureInfo.InvariantCulture);

    public static string Hour(DateTime t) => t.ToString("h tt", CultureInfo.InvariantCulture);

    public static string Day(DateOnly d, DateOnly today) =>
        d == today ? "Today" : d == today.AddDays(1) ? "Tomorrow" : d.ToString("dddd", CultureInfo.InvariantCulture);

    /// <summary>The time of a radar frame in the place's clock: "7:30 PM CT".</summary>
    public static string FrameTime(DateTimeOffset frame, int utcOffsetSeconds, string? zoneId)
    {
        var local = frame.UtcDateTime.AddSeconds(utcOffsetSeconds);
        return Clock(local) + " " + ZoneLabel(zoneId, utcOffsetSeconds);
    }

    /// <summary>"Live" for the newest past frame, "Forecast" for a nowcast frame, else "12 min ago" style words.</summary>
    public static string FrameAge(RadarFrames frames, int index, DateTimeOffset now)
    {
        var frame = frames.Frames[index];
        if (frame.Nowcast)
        {
            return "Forecast";
        }

        var newestPast = frames.Frames.Select((f, i) => (f, i)).Where(x => !x.f.Nowcast).Select(x => x.i).DefaultIfEmpty(-1).Max();
        if (index == newestPast)
        {
            return "Live";
        }

        var minutes = (int)Math.Round((frames.Frames[newestPast].Time - frame.Time).TotalMinutes);
        return minutes >= 60 ? $"{minutes / 60} h {minutes % 60:00} min earlier" : $"{minutes} min earlier";
    }
}
