using System.Globalization;
using System.Text.Json;

namespace Couchbox.Apps.Weather;

/// <summary>
/// US National Weather Service alerts for a point (api.weather.gov, with a User-Agent that names this app). Kept 5 minutes per place.
/// A place outside the US has no alerts and no call is made. If the service cannot be reached the banner is simply not shown (the last answer is kept).
/// </summary>
public sealed class AlertsService(IWeatherHttp http, TimeProvider? time = null, string? overrideFile = null)
{
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(5);

    public const string BaseUrl = "https://api.weather.gov/alerts/active";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, (DateTimeOffset At, AlertsResult Result)> _cache = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static string UrlFor(double lat, double lon) =>
        BaseUrl + "?point=" + lat.ToString("0.####", CultureInfo.InvariantCulture) + "," + lon.ToString("0.####", CultureInfo.InvariantCulture);

    public async Task<AlertsResult> GetAsync(SavedLocation place, bool force = false, CancellationToken ct = default)
    {
        if (!place.IsUs)
        {
            return AlertsResult.None;
        }

        await _gate.WaitAsync(ct);
        try
        {
            var now = _time.GetUtcNow();
            // A file named alerts-test.json beside config.json stands in for the service (support and testing: it shows the banner without a real storm).
            if (overrideFile is not null && File.Exists(overrideFile))
            {
                return new AlertsResult(Parse(File.ReadAllText(overrideFile), now), false);
            }

            if (!force && _cache.TryGetValue(place.Id, out var hit) && now - hit.At < Fresh)
            {
                return hit.Result;
            }

            try
            {
                var alerts = Parse(await http.GetStringAsync(UrlFor(place.Lat, place.Lon), ct), now);
                var result = new AlertsResult(alerts, false);
                _cache[place.Id] = (now, result);
                return result;
            }
            catch (WeatherNetworkException) when (!ct.IsCancellationRequested)
            {
                return _cache.TryGetValue(place.Id, out var old) ? old.Result with { Unavailable = true } : new AlertsResult([], true);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The level a person sees: by the event's own name (every "... Warning" is red, "... Watch" amber, advisories and statements blue).</summary>
    public static AlertLevel LevelOf(string eventName, string severity)
    {
        var e = eventName.Trim();
        if (e.EndsWith("Warning", StringComparison.OrdinalIgnoreCase) || e.EndsWith("Emergency", StringComparison.OrdinalIgnoreCase))
        {
            return AlertLevel.Warning;
        }

        if (e.EndsWith("Watch", StringComparison.OrdinalIgnoreCase))
        {
            return AlertLevel.Watch;
        }

        if (e.EndsWith("Advisory", StringComparison.OrdinalIgnoreCase) || e.EndsWith("Statement", StringComparison.OrdinalIgnoreCase) || e.EndsWith("Outlook", StringComparison.OrdinalIgnoreCase))
        {
            return AlertLevel.Advisory;
        }

        return severity.ToLowerInvariant() switch
        {
            "extreme" or "severe" => AlertLevel.Warning,
            "moderate" => AlertLevel.Watch,
            "minor" => AlertLevel.Advisory,
            _ => AlertLevel.Other,
        };
    }

    private static int SeverityRank(string s) => s.ToLowerInvariant() switch
    {
        "extreme" => 0,
        "severe" => 1,
        "moderate" => 2,
        "minor" => 3,
        _ => 4,
    };

    /// <summary>The active alerts of an NWS answer, worst first (level, then severity, then the one that ends soonest). Expired and cancelled ones are dropped.</summary>
    public static IReadOnlyList<WeatherAlert> Parse(string json, DateTimeOffset now)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("features", out var features) || features.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<WeatherAlert>();
            foreach (var f in features.EnumerateArray())
            {
                if (!f.TryGetProperty("properties", out var p))
                {
                    continue;
                }

                string Text(string name) => p.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                DateTimeOffset? When(string name) => DateTimeOffset.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : null;
                var ev = Text("event");
                if (ev.Length == 0 || Text("messageType").Equals("Cancel", StringComparison.OrdinalIgnoreCase) || Text("status").Equals("Test", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var expires = When("ends") ?? When("expires");
                if (expires is { } end && end < now)
                {
                    continue;
                }

                var severity = Text("severity");
                var id = Text("id");
                if (id.Length == 0 && f.TryGetProperty("id", out var fid) && fid.ValueKind == JsonValueKind.String)
                {
                    id = fid.GetString() ?? "";
                }

                list.Add(new WeatherAlert(id.Length > 0 ? id : ev + list.Count, ev, LevelOf(ev, severity), severity, Text("headline"), Text("description"), Text("instruction"), Text("areaDesc"), When("effective"), expires, Text("senderName")));
            }

            return list
                .OrderBy(a => a.Level)
                .ThenBy(a => SeverityRank(a.Severity))
                .ThenBy(a => a.Expires ?? DateTimeOffset.MaxValue)
                .ThenBy(a => a.Event, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return [];
        }
    }
}
