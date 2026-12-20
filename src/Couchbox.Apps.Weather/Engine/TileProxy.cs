using Couchbox.Launcher.Apps;
using System.Collections.Concurrent;

namespace Couchbox.Apps.Weather;

/// <summary>
/// Serves map tiles to the TV's browser from Couchbox: OpenStreetMap basemap tiles (the screen draws them dark) and RainViewer radar tiles. The browser only ever talks to
/// Couchbox, so there are no cross-site problems, every tile is fetched once and kept in memory, and the services see one polite client with a proper User-Agent.
/// Attribution is drawn on the radar screen.
/// </summary>
public sealed class TileProxy(IWeatherHttp http, RadarService radar, TimeProvider? time = null)
{
    public const int MaxBytes = 48 * 1024 * 1024;
    public static readonly TimeSpan BaseKeep = TimeSpan.FromHours(24);
    public static readonly TimeSpan RadarKeep = TimeSpan.FromMinutes(75);

    public const string Attribution = "© OpenStreetMap contributors · Radar by RainViewer";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (byte[] Bytes, DateTimeOffset Until)> _cache = new();
    private readonly SemaphoreSlim _outgoing = new(10, 10);
    private long _bytes;

    /// <summary>The map under the radar: OpenStreetMap's standard tiles (the TV draws them dark; no account or key). Layer name "base".</summary>
    public static string? BaseUrl(string layer, int z, int x, int y) =>
        layer == "base" ? $"https://tile.openstreetmap.org/{z}/{x}/{y}.png" : null;

    public static string RadarUrl(RadarFrames frames, RadarFrame frame, int z, int x, int y) =>
        $"{frames.Host}{frame.Path}/512/{z}/{x}/{y}/2/1_1.png";

    public async Task<(byte[] Bytes, string Type)?> GetAsync(string layer, long frameTime, int z, int x, int y, CancellationToken ct)
    {
        if (z < 0 || z > 10)
        {
            return null;
        }

        if (layer == "radar" && z > MapMath.RadarMaxZoom)
        {
            return null;
        }

        var max = 1 << z;
        if (x < 0 || y < 0 || x >= max || y >= max)
        {
            return null;
        }

        string url;
        TimeSpan keep;
        if (layer == "radar")
        {
            var frames = radar.Current;
            var frame = frames.Frames.FirstOrDefault(f => f.Time.ToUnixTimeSeconds() == frameTime);
            if (frame is null)
            {
                return null;
            }

            url = RadarUrl(frames, frame, z, x, y);
            keep = RadarKeep;
        }
        else
        {
            url = BaseUrl(layer, z, x, y) ?? "";
            keep = BaseKeep;
            if (url.Length == 0)
            {
                return null;
            }
        }

        var now = _time.GetUtcNow();
        if (_cache.TryGetValue(url, out var hit) && hit.Until > now)
        {
            return (hit.Bytes, "image/png");
        }

        await _outgoing.WaitAsync(ct);
        try
        {
            var (bytes, type) = await http.GetBytesAsync(url, ct);
            if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || bytes.Length == 0)
            {
                return null;
            }

            Store(url, bytes, now + keep, now);
            return (bytes, type);
        }
        catch (WeatherNetworkException)
        {
            return null;
        }
        finally
        {
            _outgoing.Release();
        }
    }

    private void Store(string url, byte[] bytes, DateTimeOffset until, DateTimeOffset now)
    {
        if (Interlocked.Read(ref _bytes) + bytes.Length > MaxBytes)
        {
            foreach (var key in _cache.Where(p => p.Value.Until <= now).Select(p => p.Key).ToList())
            {
                if (_cache.TryRemove(key, out var gone))
                {
                    Interlocked.Add(ref _bytes, -gone.Bytes.Length);
                }
            }

            if (Interlocked.Read(ref _bytes) + bytes.Length > MaxBytes)
            {
                foreach (var key in _cache.OrderBy(p => p.Value.Until).Take(_cache.Count / 2).Select(p => p.Key).ToList())
                {
                    if (_cache.TryRemove(key, out var gone))
                    {
                        Interlocked.Add(ref _bytes, -gone.Bytes.Length);
                    }
                }
            }
        }

        if (_cache.TryRemove(url, out var replaced))
        {
            Interlocked.Add(ref _bytes, -replaced.Bytes.Length);
        }

        _cache[url] = (bytes, until);
        Interlocked.Add(ref _bytes, bytes.Length);
    }

    public int CachedCount => _cache.Count;
}

/// <summary>/weather-data/tile/LAYER/FRAME/Z/X/Y.png (FRAME is 0 for the basemap layers).</summary>
public sealed class WeatherEndpoints : IAppEndpoints
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/weather-data/tile/{layer}/{frame:long}/{z:int}/{x:int}/{y:int}.png", async (HttpContext ctx, TileProxy proxy, string layer, long frame, int z, int x, int y) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            (byte[] Bytes, string Type)? tile = null;
            try
            {
                tile = await proxy.GetAsync(layer, frame, z, x, y, timeout.Token);
            }
            catch (OperationCanceledException)
            {
            }

            if (tile is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            ctx.Response.ContentType = "image/png";
            ctx.Response.Headers.CacheControl = "private, max-age=600";
            await ctx.Response.Body.WriteAsync(tile.Value.Bytes, ctx.RequestAborted);
        });
}
