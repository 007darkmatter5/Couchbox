namespace Couchbox.Launcher.Settings;

public static class TimeZones
{
    public static readonly IReadOnlyList<Zone> Common =
    [
        new("utc", "UTC", "UTC"),
        new("eastern", "Eastern", "America/New_York"),
        new("central", "Central", "America/Chicago"),
        new("mountain", "Mountain", "America/Denver"),
        new("pacific", "Pacific", "America/Los_Angeles"),
    ];

    public static Zone? Find(string? id) =>
        Common.FirstOrDefault(zone => zone.Key == id || zone.Iana == id);

    /// <summary>
    /// The zone the Settings list should mark. An empty choice means the
    /// image clock, which is UTC until someone picks another zone.
    /// </summary>
    public static string CurrentId(string? stored, TimeZoneInfo? fallback = null)
    {
        var id = string.IsNullOrWhiteSpace(stored)
            ? (fallback ?? BoxClock.Resolve()).Id
            : stored.Trim();
        return id is "Etc/UTC" or "Etc/GMT" or "Etc/GMT0" or "GMT" ? "UTC" : id;
    }

    public static bool IsCurrent(string? stored, Zone zone, TimeZoneInfo? fallback = null)
    {
        var id = CurrentId(stored, fallback);
        return id == zone.Key || id == zone.Iana;
    }

    public readonly record struct Zone(string Key, string Label, string Iana);
}
