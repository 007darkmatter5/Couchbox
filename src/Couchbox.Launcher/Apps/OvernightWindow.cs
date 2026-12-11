namespace Couchbox.Launcher.Apps;

/// <summary>
/// The nightly window in which routine automatic app updates run: it opens at 02:50 and closes at 03:50 local time in
/// America/Chicago, every night. That is 10 minutes before the OS timer's earliest 03:00 start, so pending apps go before the OS
/// update (the OS job may start up to 03:45). All times are worked out in the zone and converted, so a daylight saving change
/// never skips or doubles a night: a 02:50 that does not exist (spring forward) opens at the same moment 02:50 of the summer
/// time would, and a 02:50 that happens twice (a zone that falls back across it) opens at the first one.
/// </summary>
public static class OvernightWindow
{
    public const string ZoneId = "America/Chicago";

    /// <summary>Local time of day the window opens.</summary>
    public static readonly TimeSpan Start = new(2, 50, 0);

    /// <summary>How long the window stays open.</summary>
    public static readonly TimeSpan Length = TimeSpan.FromHours(1);

    /// <summary>America/Chicago, or the box's own zone when the zone database does not know it.</summary>
    public static TimeZoneInfo ResolveZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(ZoneId);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return TimeZoneInfo.Local;
        }
    }

    /// <summary>The open and close moments of the window on the local date (a date without a time of day).</summary>
    public static (DateTimeOffset Open, DateTimeOffset Close) On(DateTime localDate, TimeZoneInfo zone)
    {
        var wall = DateTime.SpecifyKind(localDate.Date + Start, DateTimeKind.Unspecified);
        TimeSpan offset;
        if (zone.IsInvalidTime(wall))
        {
            // Skipped by spring forward: the offset after the change puts it where summer 02:50 would be.
            offset = zone.GetUtcOffset(wall.AddHours(1));
        }
        else if (zone.IsAmbiguousTime(wall))
        {
            // Happens twice: the first one (the larger offset).
            offset = zone.GetAmbiguousTimeOffsets(wall).Max();
        }
        else
        {
            offset = zone.GetUtcOffset(wall);
        }

        var open = new DateTimeOffset(wall, offset).ToUniversalTime();
        return (open, open + Length);
    }

    /// <summary>
    /// The first window that has not closed by <paramref name="from"/>: the one that is open now, or the next one to open.
    /// Looks a few days either side of the local date, so no daylight saving change can leave it without an answer.
    /// </summary>
    public static (DateTimeOffset Open, DateTimeOffset Close) NextAfter(DateTimeOffset from, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(from, zone).Date;
        for (var day = -1; day <= 3; day++)
        {
            var window = On(local.AddDays(day), zone);
            if (window.Close > from)
            {
                return window;
            }
        }

        // Unreachable for any real zone; a day from now keeps the caller from ever spinning.
        return (from.AddDays(1), from.AddDays(1) + Length);
    }
}
