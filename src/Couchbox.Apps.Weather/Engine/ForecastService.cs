using System.Globalization;
using System.Text.Json;

namespace Couchbox.Apps.Weather;

/// <summary>
/// The Open-Meteo forecast for a place (current, 24 hours, 7 days), kept 10 minutes per place. When a fresh copy cannot be fetched the last one is
/// shown, marked stale, with a plain line saying when it is from. Always metric inside; the unit setting only changes what is drawn.
/// </summary>
public sealed class ForecastService(IWeatherHttp http, TimeProvider? time = null)
{
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(10);

    public const string BaseUrl = "https://api.open-meteo.com/v1/forecast";
    public const string OfflineText = "Weather can't be loaded because Couchbox can't reach the internet right now.";

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, Forecast> _cache = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static string UrlFor(double lat, double lon) =>
        BaseUrl + "?latitude=" + lat.ToString("0.####", CultureInfo.InvariantCulture) + "&longitude=" + lon.ToString("0.####", CultureInfo.InvariantCulture)
        + "&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m,wind_direction_10m,wind_gusts_10m,pressure_msl,is_day"
        + "&hourly=temperature_2m,weather_code,precipitation_probability,uv_index,visibility,is_day"
        + "&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max,sunrise,sunset,uv_index_max,wind_speed_10m_max"
        + "&timezone=auto&forecast_days=7&wind_speed_unit=kmh&temperature_unit=celsius";

    /// <summary>The age of what is cached for a place, or null when nothing is.</summary>
    public TimeSpan? AgeOf(SavedLocation place) => _cache.TryGetValue(place.Id, out var f) ? _time.GetUtcNow() - f.FetchedAt : null;

    public async Task<ForecastResult> GetAsync(SavedLocation place, bool force = false, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = _time.GetUtcNow();
            if (!force && _cache.TryGetValue(place.Id, out var cached) && now - cached.FetchedAt < Fresh)
            {
                return new ForecastResult(cached with { Stale = false }, WeatherProblem.None, null);
            }

            try
            {
                var json = await http.GetStringAsync(UrlFor(place.Lat, place.Lon), ct);
                var fresh = Parse(json, place.Id, now) ?? throw new WeatherNetworkException("unreadable");
                _cache[place.Id] = fresh;
                return new ForecastResult(fresh, WeatherProblem.None, null);
            }
            catch (WeatherNetworkException) when (!ct.IsCancellationRequested)
            {
                if (_cache.TryGetValue(place.Id, out var old))
                {
                    var stale = old with { Stale = true };
                    return new ForecastResult(stale, WeatherProblem.Offline, StaleText(stale, now));
                }

                return new ForecastResult(null, WeatherProblem.Offline, OfflineText);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public static string StaleText(Forecast f, DateTimeOffset now)
    {
        var local = f.FetchedAt.ToOffset(TimeSpan.FromSeconds(f.UtcOffsetSeconds));
        return "Can't reach the internet. Showing the last update from " + local.ToString("h:mm tt", CultureInfo.InvariantCulture) + ".";
    }

    /// <summary>Reads an Open-Meteo answer. Null when it is not usable (no current block, no daily rows).</summary>
    public static Forecast? Parse(string json, string locationId, DateTimeOffset fetchedAt)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var offset = root.TryGetProperty("utc_offset_seconds", out var o) ? o.GetInt32() : 0;
            var cur = root.GetProperty("current");
            var localNow = ParseLocal(cur.GetProperty("time").GetString()!);

            // Hourly rows (local times), looked up by hour.
            var h = root.GetProperty("hourly");
            var hTimes = h.GetProperty("time").EnumerateArray().Select(t => ParseLocal(t.GetString()!)).ToList();
            double[] Series(string name) => h.TryGetProperty(name, out var arr) ? arr.EnumerateArray().Select(Num).ToArray() : new double[hTimes.Count];
            var hTemp = Series("temperature_2m");
            var hCode = Series("weather_code");
            var hRain = Series("precipitation_probability");
            var hUv = Series("uv_index");
            var hVis = Series("visibility");
            var hDay = Series("is_day");

            var hourStart = new DateTime(localNow.Year, localNow.Month, localNow.Day, localNow.Hour, 0, 0);
            var nowIndex = Math.Max(0, hTimes.FindIndex(t => t >= hourStart));
            var hourly = new List<HourlyPoint>();
            for (var i = nowIndex; i < hTimes.Count && hourly.Count < 24; i++)
            {
                hourly.Add(new HourlyPoint(hTimes[i], hTemp[i], (int)hCode[i], (int)Math.Round(hRain[i]), hDay[i] >= 0.5));
            }

            var d = root.GetProperty("daily");
            var dDates = d.GetProperty("time").EnumerateArray().Select(t => DateOnly.ParseExact(t.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
            double[] DSeries(string name) => d.TryGetProperty(name, out var arr) ? arr.EnumerateArray().Select(Num).ToArray() : new double[dDates.Count];
            DateTime?[] DTimes(string name) => d.TryGetProperty(name, out var arr) ? arr.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? (DateTime?)ParseLocal(x.GetString()!) : null).ToArray() : new DateTime?[dDates.Count];
            var dCode = DSeries("weather_code");
            var dHi = DSeries("temperature_2m_max");
            var dLo = DSeries("temperature_2m_min");
            var dRain = DSeries("precipitation_probability_max");
            var dUv = DSeries("uv_index_max");
            var dWind = DSeries("wind_speed_10m_max");
            var rise = DTimes("sunrise");
            var set = DTimes("sunset");
            var daily = dDates.Select((date, i) => new DailyPoint(date, (int)dCode[i], dHi[i], dLo[i], (int)Math.Round(dRain[i]), rise[i], set[i], dUv[i], dWind[i])).ToList();
            if (daily.Count == 0)
            {
                return null;
            }

            var hourNow = nowIndex < hTimes.Count ? nowIndex : 0;
            var rainNow = hRain.Length > hourNow ? (int)Math.Round(hRain[hourNow]) : daily[0].RainPercent;
            var current = new CurrentConditions(
                Num(cur.GetProperty("temperature_2m")),
                cur.TryGetProperty("apparent_temperature", out var ap) ? Num(ap) : Num(cur.GetProperty("temperature_2m")),
                cur.TryGetProperty("relative_humidity_2m", out var rh) ? (int)Math.Round(Num(rh)) : 0,
                (int)Num(cur.GetProperty("weather_code")),
                cur.TryGetProperty("wind_speed_10m", out var ws) ? Num(ws) : 0,
                cur.TryGetProperty("wind_direction_10m", out var wd) ? Num(wd) : 0,
                cur.TryGetProperty("wind_gusts_10m", out var wg) ? Num(wg) : 0,
                cur.TryGetProperty("pressure_msl", out var pr) ? Num(pr) : 0,
                !cur.TryGetProperty("is_day", out var isDay) || Num(isDay) >= 0.5,
                hUv.Length > hourNow ? hUv[hourNow] : 0,
                hVis.Length > hourNow ? hVis[hourNow] : 0,
                Math.Max(0, rainNow));
            var zone = root.TryGetProperty("timezone", out var tz) ? tz.GetString() ?? "" : "";
            return new Forecast(locationId, fetchedAt, offset, localNow, zone, current, hourly, daily);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static double Num(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetDouble() : 0;

    private static DateTime ParseLocal(string s) => DateTime.ParseExact(s, ["yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None);
}
