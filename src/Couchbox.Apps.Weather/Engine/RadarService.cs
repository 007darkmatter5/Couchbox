using System.Text.Json;

namespace Couchbox.Apps.Weather;

/// <summary>RainViewer's list of radar frames (about two hours, plus nowcast frames when it has them). Kept 2 minutes; the last good list is used when it can't be fetched.</summary>
public sealed class RadarService(IWeatherHttp http, TimeProvider? time = null)
{
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);

    public const string MapsUrl = "https://api.rainviewer.com/public/weather-maps.json";
    public const string OfflineText = "The radar can't load because Couchbox can't reach the internet right now.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private RadarFrames _frames = RadarFrames.Empty;
    private DateTimeOffset _at = DateTimeOffset.MinValue;

    public RadarFrames Current => _frames;

    public async Task<RadarResult> GetAsync(bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = _time.GetUtcNow();
            if (!force && _frames.Frames.Count > 0 && now - _at < Fresh)
            {
                return new RadarResult(_frames, WeatherProblem.None, null);
            }

            try
            {
                var parsed = Parse(await http.GetStringAsync(MapsUrl, ct));
                if (parsed.Frames.Count == 0)
                {
                    throw new WeatherNetworkException("no frames");
                }

                _frames = parsed;
                _at = now;
                return new RadarResult(parsed, WeatherProblem.None, null);
            }
            catch (WeatherNetworkException) when (!ct.IsCancellationRequested)
            {
                return _frames.Frames.Count > 0
                    ? new RadarResult(_frames, WeatherProblem.Offline, "Can't reach the internet. Showing the last radar Couchbox loaded.")
                    : new RadarResult(RadarFrames.Empty, WeatherProblem.Offline, OfflineText);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Reads weather-maps.json: past frames then nowcast frames, oldest first. Frames with a path that is not a plain /v2/radar/NAME are dropped.</summary>
    public static RadarFrames Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var host = root.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "";
            if (!host.StartsWith("https://", StringComparison.Ordinal) || !Uri.TryCreate(host, UriKind.Absolute, out var uri) || !uri.Host.EndsWith("rainviewer.com", StringComparison.OrdinalIgnoreCase))
            {
                return RadarFrames.Empty;
            }

            var generated = root.TryGetProperty("generated", out var g) && g.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds(g.GetInt64()) : DateTimeOffset.UtcNow;
            var frames = new List<RadarFrame>();
            if (root.TryGetProperty("radar", out var radar))
            {
                foreach (var (key, nowcast) in new[] { ("past", false), ("nowcast", true) })
                {
                    if (!radar.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var f in arr.EnumerateArray())
                    {
                        if (f.TryGetProperty("time", out var t) && f.TryGetProperty("path", out var p) && p.GetString() is { } path && SafePath(path))
                        {
                            frames.Add(new RadarFrame(DateTimeOffset.FromUnixTimeSeconds(t.GetInt64()), path, nowcast));
                        }
                    }
                }
            }

            return new RadarFrames(host.TrimEnd('/'), frames.OrderBy(f => f.Time).ToList(), generated);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return RadarFrames.Empty;
        }
    }

    private static bool SafePath(string path) =>
        path.StartsWith("/v2/radar/", StringComparison.Ordinal) && path.Length < 60 && path[10..].All(c => char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-');
}

/// <summary>Web Mercator math for the radar map: where a place is on the map and which tiles cover the screen.</summary>
public static class MapMath
{
    public const int TileSize = 256;

    /// <summary>RainViewer serves radar tiles only up to zoom 7; the map can zoom further and the radar is then drawn bigger.</summary>
    public const int RadarMaxZoom = 7;

    public const int MinZoom = 3;
    public const int MaxZoom = 9;

    /// <summary>World pixel x/y at zoom z (a tile is 256 pixels).</summary>
    public static (double X, double Y) ToWorld(double lat, double lon, int z)
    {
        var scale = TileSize * Math.Pow(2, z);
        var x = (lon + 180) / 360 * scale;
        var sin = Math.Sin(Math.Clamp(lat, -85.0511, 85.0511) * Math.PI / 180);
        var y = (0.5 - (Math.Log((1 + sin) / (1 - sin)) / (4 * Math.PI))) * scale;
        return (x, y);
    }

    public static (double Lat, double Lon) FromWorld(double x, double y, int z)
    {
        var scale = TileSize * Math.Pow(2, z);
        var lon = (x / scale * 360) - 180;
        var n = Math.PI - (2 * Math.PI * y / scale);
        var lat = 180 / Math.PI * Math.Atan(Math.Sinh(n));
        return (lat, lon);
    }

    /// <summary>The zoom the Local / Metro / Regional setting opens on.</summary>
    public static int ZoomFor(RadarZoom zoom) => zoom switch
    {
        RadarZoom.Local => 9,
        RadarZoom.Regional => 6,
        _ => 8,
    };

    public static int Clamp(int z) => Math.Clamp(z, MinZoom, MaxZoom);

    /// <summary>Wraps a tile column around the world (tile x may be negative or past the edge when panning near the date line).</summary>
    public static int WrapX(int x, int z)
    {
        var n = 1 << z;
        return ((x % n) + n) % n;
    }
}
