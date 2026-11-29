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

    public readonly record struct Zone(string Key, string Label, string Iana);
}
