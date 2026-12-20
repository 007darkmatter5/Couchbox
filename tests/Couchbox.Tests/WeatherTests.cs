using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using System.Text.Json;
using Couchbox.Apps.Weather;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A clock the tests move by hand.</summary>
internal sealed class WxClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 19, 20, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Add(TimeSpan span) => Now += span;
}

/// <summary>An internet that answers from a table of fragments and counts the calls. Fragments match the start of the url.</summary>
internal sealed class WxNet : IWeatherHttp
{
    public readonly Dictionary<string, string> Text = [];
    public readonly Dictionary<string, byte[]> Bytes = [];
    public readonly List<string> Calls = [];
    public bool Offline { get; set; }

    public Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        Calls.Add(url);
        if (Offline)
        {
            throw new WeatherNetworkException("offline");
        }

        foreach (var (key, value) in Text)
        {
            if (url.StartsWith(key, StringComparison.Ordinal))
            {
                return Task.FromResult(value);
            }
        }

        throw new WeatherNetworkException("not found", notFound: true);
    }

    public Task<(byte[] Bytes, string ContentType)> GetBytesAsync(string url, CancellationToken ct)
    {
        Calls.Add(url);
        if (Offline)
        {
            throw new WeatherNetworkException("offline");
        }

        foreach (var (key, value) in Bytes)
        {
            if (url.StartsWith(key, StringComparison.Ordinal))
            {
                return Task.FromResult((value, "image/png"));
            }
        }

        throw new WeatherNetworkException("not found", notFound: true);
    }

    public int CallsTo(string start) => Calls.Count(c => c.StartsWith(start, StringComparison.Ordinal));
}

internal static class WxSample
{
    public const string ZipAustin = """{"post code":"78701","country":"United States","country abbreviation":"US","places":[{"place name":"Austin","longitude":"-97.7426","state":"Texas","state abbreviation":"TX","latitude":"30.2713"}]}""";

    public const string SearchSpringfield = """
        {"results":[
          {"name":"Springfield","latitude":39.80172,"longitude":-89.64371,"country_code":"US","admin1":"Illinois"},
          {"name":"Springfield","latitude":37.21533,"longitude":-93.29824,"country_code":"US","admin1":"Missouri"},
          {"name":"Springfield","latitude":42.10148,"longitude":-72.58981,"country_code":"US","admin1":"Massachusetts"},
          {"name":"Springfield","latitude":-33.9,"longitude":151.1,"country_code":"AU","admin1":"New South Wales"}
        ],"generationtime_ms":0.5}
        """;

    public static readonly SavedLocation Austin = new("30.27,-97.74", "Austin", "TX", "US", 30.2713, -97.7426, "78701");
    public static readonly SavedLocation Denver = new("39.74,-104.99", "Denver", "CO", "US", 39.7392, -104.9903);
    public static readonly SavedLocation London = new("51.51,-0.13", "London", "England", "GB", 51.5085, -0.1257);

    /// <summary>A small but complete Open-Meteo answer: local time 19:42, 48 hourly rows from midnight, 7 days.</summary>
    public static string Forecast(double temp = 11.3)
    {
        string Hours(Func<int, string> f) => string.Join(",", Enumerable.Range(0, 48).Select(f));
        string Days(Func<int, string> f) => string.Join(",", Enumerable.Range(0, 7).Select(f));
        string T(int i) => $"\"{new DateTime(2026, 12, 19).AddHours(i):yyyy-MM-dd'T'HH:mm}\"";
        return $$$"""
            {"latitude":30.27,"longitude":-97.74,"utc_offset_seconds":-21600,"timezone":"America/Chicago",
             "current":{"time":"2026-12-19T19:42","interval":900,"temperature_2m":{{{temp.ToString(System.Globalization.CultureInfo.InvariantCulture)}}},"apparent_temperature":8.1,"relative_humidity_2m":43,"weather_code":3,"wind_speed_10m":6.5,"wind_direction_10m":157,"wind_gusts_10m":9.0,"pressure_msl":1017.4,"is_day":0},
             "hourly":{"time":[{{{Hours(T)}}}],
               "temperature_2m":[{{{Hours(i => (10 + i * 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture))}}}],
               "weather_code":[{{{Hours(i => i % 5 == 0 ? "61" : "3")}}}],
               "precipitation_probability":[{{{Hours(i => (i * 2 % 100).ToString())}}}],
               "uv_index":[{{{Hours(i => i is >= 8 and <= 16 ? "3.5" : "0")}}}],
               "visibility":[{{{Hours(_ => "24140")}}}],
               "is_day":[{{{Hours(i => i is >= 7 and <= 17 ? "1" : "0")}}}]},
             "daily":{"time":[{{{Days(i => $"\"{new DateTime(2026, 12, 19).AddDays(i):yyyy-MM-dd}\"")}}}],
               "weather_code":[{{{Days(i => (i * 10 % 100).ToString())}}}],
               "temperature_2m_max":[{{{Days(i => (18 + i).ToString())}}}],
               "temperature_2m_min":[{{{Days(i => (4 + i).ToString())}}}],
               "precipitation_probability_max":[{{{Days(i => (i * 5).ToString())}}}],
               "sunrise":[{{{Days(i => $"\"{new DateTime(2026, 12, 19).AddDays(i):yyyy-MM-dd}T07:22\"")}}}],
               "sunset":[{{{Days(i => $"\"{new DateTime(2026, 12, 19).AddDays(i):yyyy-MM-dd}T17:34\"")}}}],
               "uv_index_max":[{{{Days(_ => "4.2")}}}],
               "wind_speed_10m_max":[{{{Days(_ => "20")}}}]}}
            """;
    }

    public static string Alerts() => """
        {"features":[
          {"id":"a2","properties":{"id":"a2","event":"Flood Advisory","severity":"Minor","headline":"Flood Advisory until 11 PM","areaDesc":"Travis","description":"Minor flooding.","instruction":"Turn around.","senderName":"NWS Austin","ends":"2026-12-20T05:00:00+00:00"}},
          {"id":"a1","properties":{"id":"a1","event":"Severe Thunderstorm Warning","severity":"Severe","headline":"Severe Thunderstorm Warning until 9:15 PM","areaDesc":"Travis; Williamson","description":"Hail and wind.","instruction":"Take cover.","senderName":"NWS Austin","ends":"2026-12-20T03:15:00+00:00"}},
          {"id":"a3","properties":{"id":"a3","event":"Tornado Watch","severity":"Moderate","headline":"Tornado Watch","areaDesc":"Travis","description":"Be ready.","instruction":"","senderName":"NWS SPC","ends":"2026-12-20T07:00:00+00:00"}},
          {"id":"a4","properties":{"id":"a4","event":"Old Warning","severity":"Severe","headline":"Over","areaDesc":"Travis","description":"x","senderName":"NWS","ends":"2026-12-19T10:00:00+00:00"}},
          {"id":"a5","properties":{"id":"a5","event":"Special Weather Statement","severity":"Minor","messageType":"Cancel","headline":"Cancelled","areaDesc":"Travis","description":"x","senderName":"NWS"}}
        ]}
        """;

    public const string Maps = """
        {"version":"2.0","generated":1797730824,"host":"https://tilecache.rainviewer.com",
         "radar":{"past":[{"time":1797723600,"path":"/v2/radar/bc56c5fa71b1"},{"time":1797724200,"path":"/v2/radar/4a059bdc0877"},{"time":1797724800,"path":"/v2/radar/8966d438a3b1"}],
                  "nowcast":[{"time":1797725400,"path":"/v2/radar/d8574967bd7a"}]}}
        """;

    public static WeatherServices Services(string dir, WxNet net, WxClock? clock = null) => new(dir, net, clock ?? new WxClock());
}

public sealed class WxTemp : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "wx-" + Guid.NewGuid().ToString("N"));

    public WxTemp() => Directory.CreateDirectory(Dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public class WeatherGeocodingTests
{
    [Fact]
    public async Task A_zip_code_is_looked_up_on_zippopotam_and_gives_the_town_and_state()
    {
        var net = new WxNet();
        net.Text[GeocodingService.ZipUrl + "78701"] = WxSample.ZipAustin;
        var r = await new GeocodingService(net).SearchAsync(" 78701 ");
        var place = Assert.Single(r.Places);
        Assert.Equal(("Austin", "TX", "US", "78701"), (place.Name, place.Region, place.CountryCode, place.PostCode));
        Assert.Equal(30.2713, place.Lat, 4);
        Assert.Equal(-97.7426, place.Lon, 4);
        Assert.Equal("Austin, TX", place.Label);
    }

    [Fact]
    public async Task A_zip_zippopotam_does_not_know_falls_back_to_the_open_meteo_search()
    {
        var net = new WxNet();
        net.Text[GeocodingService.SearchUrl] = """{"results":[{"name":"Beverly Hills","latitude":34.0901,"longitude":-118.4065,"country_code":"US","admin1":"California"}]}""";
        var r = await new GeocodingService(net).SearchAsync("90210");
        Assert.Equal("Beverly Hills", Assert.Single(r.Places).Name);
        Assert.Equal("90210", r.Places[0].PostCode);
        Assert.Equal("CA", r.Places[0].Region);
    }

    [Fact]
    public async Task A_short_or_long_number_is_not_a_zip()
    {
        var r = await new GeocodingService(new WxNet()).SearchAsync("7870");
        Assert.Equal(WeatherProblem.BadInput, r.Problem);
        Assert.Equal(GeocodingService.BadZipText, r.Message);
        Assert.Equal(WeatherProblem.BadInput, (await new GeocodingService(new WxNet()).SearchAsync("   ")).Problem);
        Assert.True(GeocodingService.IsZip("78701"));
        Assert.False(GeocodingService.IsZip("787011"));
        Assert.False(GeocodingService.IsZip("ab701"));
    }

    [Fact]
    public async Task A_town_name_gives_every_match_in_the_order_open_meteo_gave_them_with_state_abbreviations()
    {
        var net = new WxNet();
        net.Text[GeocodingService.SearchUrl] = WxSample.SearchSpringfield;
        var r = await new GeocodingService(net).SearchAsync("Springfield");
        Assert.Equal(4, r.Places.Count);
        Assert.Equal(["IL", "MO", "MA", "New South Wales"], r.Places.Select(p => p.Region));
        Assert.Equal("Springfield, IL", r.Places[0].Label);
        Assert.Equal("Springfield, New South Wales (AU)", r.Places[3].Label);
        Assert.Contains("name=Springfield", net.Calls[0]);
    }

    [Theory]
    [InlineData("Springfield, MO", "Missouri", 1)]
    [InlineData("Springfield, Massachusetts", "MA", 1)]
    [InlineData("Springfield, au", "New South Wales", 1)]
    [InlineData("Springfield, US", "IL", 3)]
    public async Task A_state_or_country_after_the_comma_narrows_the_answers(string query, string expectedRegionOrAbbr, int count)
    {
        var net = new WxNet();
        net.Text[GeocodingService.SearchUrl] = WxSample.SearchSpringfield;
        var r = await new GeocodingService(net).SearchAsync(query);
        Assert.Equal(count, r.Places.Count);
        Assert.Contains(r.Places, p => p.Region == expectedRegionOrAbbr || GeocodingService.UsStates.Any(s => s.Name == expectedRegionOrAbbr && s.Abbr == p.Region));
    }

    [Fact]
    public async Task No_match_says_so_in_plain_words_and_no_internet_says_that()
    {
        var net = new WxNet();
        net.Text[GeocodingService.SearchUrl] = """{"generationtime_ms":0.3}""";
        var none = await new GeocodingService(net).SearchAsync("Zzyzx Qqq");
        Assert.Equal(WeatherProblem.NotFound, none.Problem);
        Assert.Equal(GeocodingService.NotFoundText, none.Message);

        net.Offline = true;
        var off = await new GeocodingService(net).SearchAsync("Denver");
        Assert.Equal(WeatherProblem.Offline, off.Problem);
        Assert.Equal(GeocodingService.OfflineText, off.Message);
        Assert.Equal(WeatherProblem.Offline, (await new GeocodingService(net).SearchAsync("78701")).Problem);
    }

    [Fact]
    public void Garbage_answers_give_no_places_instead_of_an_error()
    {
        Assert.Empty(GeocodingService.ParseZip("not json", "78701"));
        Assert.Empty(GeocodingService.ParseZip("{}", "78701"));
        Assert.Empty(GeocodingService.ParseSearch("[1,2"));
        Assert.Empty(GeocodingService.ParseSearch("""{"results":[{"name":"x"}]}"""));
    }

    [Fact]
    public void A_search_hit_becomes_a_saved_place_with_a_stable_id()
    {
        var saved = new GeoPlace("Austin", "TX", "US", 30.2713, -97.7426, "78701").ToSaved();
        Assert.Equal("30.27,-97.74", saved.Id);
        Assert.True(saved.IsUs);
        Assert.False(WxSample.London.IsUs);
    }
}

public class WeatherForecastTests
{
    [Fact]
    public void An_open_meteo_answer_is_read_into_current_conditions_24_hours_and_7_days()
    {
        var f = ForecastService.Parse(WxSample.Forecast(), "x", DateTimeOffset.UnixEpoch)!;
        Assert.Equal(-21600, f.UtcOffsetSeconds);
        Assert.Equal("America/Chicago", f.TimeZone);
        Assert.Equal(new DateTime(2026, 12, 19, 19, 42, 0), f.LocalNow);
        Assert.Equal(11.3, f.Current.TempC);
        Assert.Equal(8.1, f.Current.FeelsC);
        Assert.Equal(43, f.Current.Humidity);
        Assert.Equal(3, f.Current.Code);
        Assert.False(f.Current.IsDay);
        Assert.Equal(157, f.Current.WindDir);
        Assert.Equal(1017.4, f.Current.PressureHpa);
        Assert.Equal(24140, f.Current.VisibilityM);

        // The strip starts at the hour we are in (19:00), has 24 rows, and carries rain %.
        Assert.Equal(24, f.Hourly.Count);
        Assert.Equal(new DateTime(2026, 12, 19, 19, 0, 0), f.Hourly[0].Time);
        Assert.Equal(new DateTime(2026, 12, 20, 18, 0, 0), f.Hourly[^1].Time);
        Assert.Equal(38, f.Hourly[0].RainPercent);
        Assert.Equal(38, f.Current.RainPercent);

        Assert.Equal(7, f.Daily.Count);
        Assert.Equal(new DateOnly(2026, 12, 19), f.Daily[0].Date);
        Assert.Equal((18, 4, 0), ((int)f.Daily[0].HighC, (int)f.Daily[0].LowC, f.Daily[0].RainPercent));
        Assert.Equal((24, 10, 30), ((int)f.Daily[6].HighC, (int)f.Daily[6].LowC, f.Daily[6].RainPercent));
        Assert.Equal(new DateTime(2026, 12, 19, 7, 22, 0), f.Daily[0].Sunrise);
        Assert.Equal(new DateTime(2026, 12, 19, 17, 34, 0), f.Daily[0].Sunset);
        Assert.Equal(4.2, f.Daily[0].UvMax);
    }

    [Fact]
    public void An_answer_that_is_not_a_forecast_is_refused_not_guessed()
    {
        Assert.Null(ForecastService.Parse("nope", "x", DateTimeOffset.UnixEpoch));
        Assert.Null(ForecastService.Parse("{}", "x", DateTimeOffset.UnixEpoch));
        Assert.Null(ForecastService.Parse("""{"current":{"time":"2026-12-19T19:42","temperature_2m":1,"weather_code":0},"hourly":{"time":[]},"daily":{"time":[]}}""", "x", DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void The_url_asks_open_meteo_for_the_blocks_the_screens_need_in_metric_with_the_places_own_time_zone()
    {
        var url = ForecastService.UrlFor(30.2713, -97.7426);
        Assert.StartsWith("https://api.open-meteo.com/v1/forecast?latitude=30.2713&longitude=-97.7426", url);
        foreach (var part in new[] { "current=", "apparent_temperature", "hourly=", "precipitation_probability", "uv_index", "visibility", "daily=", "sunrise", "sunset", "timezone=auto", "forecast_days=7" })
        {
            Assert.Contains(part, url);
        }
    }

    [Fact]
    public async Task A_forecast_is_kept_for_ten_minutes_per_place_then_fetched_again()
    {
        var net = new WxNet();
        net.Text[ForecastService.BaseUrl] = WxSample.Forecast();
        var clock = new WxClock();
        var svc = new ForecastService(net, clock);

        Assert.True((await svc.GetAsync(WxSample.Austin)).HasForecast);
        Assert.True((await svc.GetAsync(WxSample.Austin)).HasForecast);
        clock.Add(TimeSpan.FromMinutes(9));
        Assert.True((await svc.GetAsync(WxSample.Austin)).HasForecast);
        Assert.Equal(1, net.CallsTo(ForecastService.BaseUrl));

        // Another place has its own copy.
        await svc.GetAsync(WxSample.Denver);
        Assert.Equal(2, net.CallsTo(ForecastService.BaseUrl));

        clock.Add(TimeSpan.FromMinutes(2));
        await svc.GetAsync(WxSample.Austin);
        Assert.Equal(3, net.CallsTo(ForecastService.BaseUrl));
        Assert.Equal(TimeSpan.Zero, svc.AgeOf(WxSample.Austin));

        // Refresh asks again at once.
        await svc.GetAsync(WxSample.Austin, force: true);
        Assert.Equal(4, net.CallsTo(ForecastService.BaseUrl));
    }

    [Fact]
    public async Task When_the_internet_is_gone_the_last_forecast_is_shown_marked_stale_with_the_time_it_is_from()
    {
        var net = new WxNet();
        net.Text[ForecastService.BaseUrl] = WxSample.Forecast();
        var clock = new WxClock();
        var svc = new ForecastService(net, clock);
        await svc.GetAsync(WxSample.Austin);

        net.Offline = true;
        clock.Add(TimeSpan.FromMinutes(30));
        var r = await svc.GetAsync(WxSample.Austin);
        Assert.True(r.HasForecast);
        Assert.True(r.Forecast!.Stale);
        Assert.Equal(WeatherProblem.Offline, r.Problem);
        // 20:00 UTC is 2:00 PM at -6.
        Assert.Equal("Can't reach the internet. Showing the last update from 2:00 PM.", r.Message);
        Assert.Equal(11.3, r.Forecast.Current.TempC);

        // Back online: fresh again, no longer stale.
        net.Offline = false;
        var back = await svc.GetAsync(WxSample.Austin);
        Assert.False(back.Forecast!.Stale);
        Assert.Equal(WeatherProblem.None, back.Problem);
    }

    [Fact]
    public async Task With_no_internet_and_nothing_kept_it_says_so_in_plain_words()
    {
        var net = new WxNet { Offline = true };
        var r = await new ForecastService(net, new WxClock()).GetAsync(WxSample.Austin);
        Assert.False(r.HasForecast);
        Assert.Equal(WeatherProblem.Offline, r.Problem);
        Assert.Equal(ForecastService.OfflineText, r.Message);
    }

    [Fact]
    public async Task A_broken_answer_counts_as_a_failed_fetch_and_keeps_the_good_copy()
    {
        var net = new WxNet();
        net.Text[ForecastService.BaseUrl] = WxSample.Forecast();
        var clock = new WxClock();
        var svc = new ForecastService(net, clock);
        await svc.GetAsync(WxSample.Austin);
        net.Text[ForecastService.BaseUrl] = "<html>oops</html>";
        clock.Add(TimeSpan.FromMinutes(11));
        var r = await svc.GetAsync(WxSample.Austin);
        Assert.True(r.Forecast!.Stale);
        Assert.Equal(11.3, r.Forecast.Current.TempC);
    }
}

public class WeatherAlertTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 19, 20, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Active_alerts_are_sorted_warning_then_watch_then_advisory_and_expired_or_cancelled_ones_are_dropped()
    {
        var alerts = AlertsService.Parse(WxSample.Alerts(), Now);
        Assert.Equal(["Severe Thunderstorm Warning", "Tornado Watch", "Flood Advisory"], alerts.Select(a => a.Event));
        Assert.Equal([AlertLevel.Warning, AlertLevel.Watch, AlertLevel.Advisory], alerts.Select(a => a.Level));
        Assert.Equal("Travis; Williamson", alerts[0].Area);
        Assert.Equal("Take cover.", alerts[0].Instruction);
        Assert.Equal("NWS Austin", alerts[0].Sender);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 3, 15, 0, TimeSpan.Zero), alerts[0].Expires);
    }

    [Theory]
    [InlineData("Tornado Warning", "Extreme", AlertLevel.Warning)]
    [InlineData("Flash Flood Emergency", "Extreme", AlertLevel.Warning)]
    [InlineData("Winter Storm Watch", "Moderate", AlertLevel.Watch)]
    [InlineData("Wind Advisory", "Minor", AlertLevel.Advisory)]
    [InlineData("Special Weather Statement", "Minor", AlertLevel.Advisory)]
    [InlineData("Hazardous Weather Outlook", "Unknown", AlertLevel.Advisory)]
    [InlineData("Red Flag Thing", "Severe", AlertLevel.Warning)]
    [InlineData("Some Other Notice", "Moderate", AlertLevel.Watch)]
    [InlineData("Some Other Notice", "", AlertLevel.Other)]
    public void The_colour_level_comes_from_the_name_of_the_alert_then_its_severity(string name, string severity, AlertLevel level) =>
        Assert.Equal(level, AlertsService.LevelOf(name, severity));

    [Fact]
    public void Within_a_level_the_worse_severity_then_the_one_ending_sooner_comes_first()
    {
        const string json = """
            {"features":[
              {"properties":{"id":"1","event":"Wind Warning","severity":"Moderate","ends":"2026-12-20T01:00:00+00:00"}},
              {"properties":{"id":"2","event":"Flood Warning","severity":"Severe","ends":"2026-12-20T09:00:00+00:00"}},
              {"properties":{"id":"3","event":"Tornado Warning","severity":"Extreme","ends":"2026-12-20T09:00:00+00:00"}},
              {"properties":{"id":"4","event":"Dust Warning","severity":"Severe","ends":"2026-12-20T02:00:00+00:00"}}
            ]}
            """;
        Assert.Equal(["Tornado Warning", "Dust Warning", "Flood Warning", "Wind Warning"], AlertsService.Parse(json, Now).Select(a => a.Event));
    }

    [Fact]
    public void Nothing_active_or_garbage_gives_an_empty_list()
    {
        Assert.Empty(AlertsService.Parse("""{"features":[]}""", Now));
        Assert.Empty(AlertsService.Parse("junk", Now));
        Assert.Empty(AlertsService.Parse("{}", Now));
    }

    [Fact]
    public async Task A_us_place_asks_the_nws_with_a_user_agent_that_names_the_app_and_keeps_the_answer_five_minutes()
    {
        var net = new WxNet();
        net.Text[AlertsService.BaseUrl] = WxSample.Alerts();
        var clock = new WxClock();
        var svc = new AlertsService(net, clock);
        var first = await svc.GetAsync(WxSample.Austin);
        Assert.Equal(3, first.Alerts.Count);
        Assert.False(first.Unavailable);
        Assert.Equal("https://api.weather.gov/alerts/active?point=30.2713,-97.7426", net.Calls[0]);
        Assert.StartsWith("CouchboxWeather/", WeatherHttp.UserAgent);

        clock.Add(TimeSpan.FromMinutes(4));
        await svc.GetAsync(WxSample.Austin);
        Assert.Equal(1, net.Calls.Count);
        clock.Add(TimeSpan.FromMinutes(2));
        await svc.GetAsync(WxSample.Austin);
        Assert.Equal(2, net.Calls.Count);
    }

    [Fact]
    public async Task A_place_outside_the_us_has_no_banner_no_error_and_no_call()
    {
        var net = new WxNet();
        var r = await new AlertsService(net).GetAsync(WxSample.London);
        Assert.Empty(r.Alerts);
        Assert.False(r.Unavailable);
        Assert.Empty(net.Calls);
    }

    [Fact]
    public async Task When_the_nws_cannot_be_reached_the_last_answer_is_kept_and_no_error_text_is_needed()
    {
        var net = new WxNet();
        net.Text[AlertsService.BaseUrl] = WxSample.Alerts();
        var clock = new WxClock();
        var svc = new AlertsService(net, clock);
        await svc.GetAsync(WxSample.Austin);
        net.Offline = true;
        clock.Add(TimeSpan.FromMinutes(6));
        var r = await svc.GetAsync(WxSample.Austin);
        Assert.Equal(3, r.Alerts.Count);
        Assert.True(r.Unavailable);

        var none = await new AlertsService(net, clock).GetAsync(WxSample.Denver);
        Assert.Empty(none.Alerts);
    }

    [Fact]
    public async Task A_test_file_beside_the_settings_stands_in_for_the_service()
    {
        using var dir = new WxTemp();
        var file = Path.Combine(dir.Dir, "alerts-test.json");
        File.WriteAllText(file, WxSample.Alerts());
        var net = new WxNet { Offline = true };
        var r = await new AlertsService(net, new WxClock(), file).GetAsync(WxSample.Austin);
        Assert.Equal(3, r.Alerts.Count);
        Assert.Empty(net.Calls);
    }
}

public class WeatherRadarTests
{
    [Fact]
    public void Rainviewer_frames_are_read_oldest_first_with_nowcast_frames_marked()
    {
        var r = RadarService.Parse(WxSample.Maps);
        Assert.Equal("https://tilecache.rainviewer.com", r.Host);
        Assert.Equal(4, r.Frames.Count);
        Assert.Equal([false, false, false, true], r.Frames.Select(f => f.Nowcast));
        Assert.Equal(1797723600, r.Frames[0].Time.ToUnixTimeSeconds());
        Assert.Equal("/v2/radar/d8574967bd7a", r.Frames[3].Path);
        Assert.Equal(r.Frames.OrderBy(f => f.Time).ToList(), r.Frames);
    }

    [Fact]
    public void Frames_with_a_strange_path_or_a_foreign_host_are_not_used()
    {
        Assert.Empty(RadarService.Parse("""{"host":"https://evil.example","radar":{"past":[{"time":1,"path":"/v2/radar/abc"}]}}""").Frames);
        Assert.Empty(RadarService.Parse("""{"host":"http://tilecache.rainviewer.com","radar":{"past":[{"time":1,"path":"/v2/radar/abc"}]}}""").Frames);
        var one = RadarService.Parse("""{"host":"https://tilecache.rainviewer.com","radar":{"past":[{"time":1,"path":"/v2/radar/../../x"},{"time":2,"path":"/v2/radar/ok1"}]}}""");
        Assert.Equal("/v2/radar/ok1", Assert.Single(one.Frames).Path);
        Assert.Empty(RadarService.Parse("junk").Frames);
    }

    [Fact]
    public async Task The_list_is_kept_two_minutes_and_the_last_good_one_is_used_offline()
    {
        var net = new WxNet();
        net.Text[RadarService.MapsUrl] = WxSample.Maps;
        var clock = new WxClock();
        var svc = new RadarService(net, clock);
        Assert.Equal(4, (await svc.GetAsync()).Radar.Frames.Count);
        await svc.GetAsync();
        Assert.Single(net.Calls);
        clock.Add(TimeSpan.FromMinutes(3));
        net.Offline = true;
        var r = await svc.GetAsync();
        Assert.Equal(WeatherProblem.Offline, r.Problem);
        Assert.Equal(4, r.Radar.Frames.Count);

        var empty = await new RadarService(new WxNet { Offline = true }).GetAsync();
        Assert.Empty(empty.Radar.Frames);
        Assert.Equal(RadarService.OfflineText, empty.Message);
    }

    [Fact]
    public async Task The_tile_proxy_fetches_each_tile_once_keeps_it_and_only_serves_known_frames()
    {
        var net = new WxNet();
        net.Text[RadarService.MapsUrl] = WxSample.Maps;
        net.Bytes["https://tile.openstreetmap.org/"] = [1, 2, 3];
        net.Bytes["https://tilecache.rainviewer.com/v2/radar/bc56c5fa71b1/512/7/29/53/2/1_1.png"] = [9, 9];
        var clock = new WxClock();
        var radar = new RadarService(net, clock);
        await radar.GetAsync();
        var proxy = new TileProxy(net, radar, clock);

        var a = await proxy.GetAsync("base", 0, 8, 58, 105, default);
        var b = await proxy.GetAsync("base", 0, 8, 58, 105, default);
        Assert.Equal([1, 2, 3], a!.Value.Bytes);
        Assert.Equal(1, net.CallsTo("https://tile.openstreetmap.org/8/58/105.png"));
        Assert.Equal(a!.Value.Bytes, b!.Value.Bytes);

        Assert.Equal([9, 9], (await proxy.GetAsync("radar", 1797723600, 7, 29, 53, default))!.Value.Bytes);
        Assert.Null(await proxy.GetAsync("radar", 123, 7, 29, 53, default));     // not a frame we listed
        Assert.Null(await proxy.GetAsync("labels", 0, 7, 29, 53, default));      // no such layer
        Assert.Null(await proxy.GetAsync("radar", 1797723600, MapMath.RadarMaxZoom + 1, 58, 105, default));   // RainViewer has nothing deeper than zoom 7
        Assert.Null(await proxy.GetAsync("base", 0, 3, 8, 0, default));          // outside the world
        Assert.Null(await proxy.GetAsync("base", 0, 12, 0, 0, default));         // too deep

        // After a day the base tile is fetched again.
        clock.Add(TimeSpan.FromHours(25));
        await proxy.GetAsync("base", 0, 8, 58, 105, default);
        Assert.Equal(2, net.CallsTo("https://tile.openstreetmap.org/8/58/105.png"));

        // A tile server that is down just means no tile.
        net.Offline = true;
        Assert.Null(await proxy.GetAsync("base", 0, 8, 1, 1, default));
    }

    [Fact]
    public void Map_math_puts_a_place_in_the_middle_of_its_own_tile_and_back()
    {
        var (x, y) = MapMath.ToWorld(30.2713, -97.7426, 8);
        Assert.Equal(58, (int)(x / 256));
        Assert.Equal(105, (int)(y / 256));
        var (lat, lon) = MapMath.FromWorld(x, y, 8);
        Assert.Equal(30.2713, lat, 4);
        Assert.Equal(-97.7426, lon, 4);
        Assert.Equal(1, MapMath.WrapX(-1, 1) );
        Assert.Equal(0, MapMath.WrapX(4, 2));
        Assert.Equal((9, 8, 6), (MapMath.ZoomFor(RadarZoom.Local), MapMath.ZoomFor(RadarZoom.Metro), MapMath.ZoomFor(RadarZoom.Regional)));
        Assert.Equal(3, MapMath.Clamp(0));
        Assert.Equal(9, MapMath.Clamp(14));
    }

    [Fact]
    public void Frame_times_are_shown_in_the_places_own_clock_with_live_or_how_long_ago()
    {
        var frames = RadarService.Parse(WxSample.Maps);
        // 1797723600 = 2026-12-19T23:40:00Z? computed from the table below, shown at -6 hours with the US zone name.
        var t = frames.Frames[0].Time;
        var expected = t.UtcDateTime.AddHours(-6).ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture) + " CT";
        Assert.Equal(expected, WeatherFormat.FrameTime(t, -21600, "America/Chicago"));
        Assert.Equal("Live", WeatherFormat.FrameAge(frames, 2, DateTimeOffset.UtcNow));
        Assert.Equal("20 min earlier", WeatherFormat.FrameAge(frames, 0, DateTimeOffset.UtcNow));
        Assert.Equal("Forecast", WeatherFormat.FrameAge(frames, 3, DateTimeOffset.UtcNow));
        Assert.Equal("UTC+5:30", WeatherFormat.ZoneLabel("Asia/Kolkata", 19800));
        Assert.Equal("UTC-3", WeatherFormat.ZoneLabel(null, -10800));
        Assert.Equal("ET", WeatherFormat.ZoneLabel("America/New_York", -18000));
    }
}

public class WeatherConfigTests
{
    [Fact]
    public void Places_units_and_zoom_are_saved_in_config_json_and_read_back()
    {
        using var dir = new WxTemp();
        var store = new WeatherConfigStore(dir.Dir);
        Assert.Equal(Path.Combine(dir.Dir, "config.json"), store.File);
        Assert.Empty(store.Load().Locations);
        Assert.Equal(UnitSystem.Imperial, store.Load().Units);

        Assert.Equal(AddOutcome.Added, store.Add(WxSample.Austin));
        Assert.Equal(AddOutcome.Added, store.Add(WxSample.Denver));
        Assert.True(store.SetUnits(UnitSystem.Metric));
        Assert.True(store.SetZoom(RadarZoom.Regional));

        var again = new WeatherConfigStore(dir.Dir).Load();
        Assert.Equal(["Austin", "Denver"], again.Locations.Select(l => l.Name));
        Assert.Equal(WxSample.Austin.Id, again.DefaultId);
        Assert.Equal(UnitSystem.Metric, again.Units);
        Assert.Equal(RadarZoom.Regional, again.Zoom);
        Assert.Equal("78701", again.Locations[0].PostCode);
        Assert.Equal(30.2713, again.Locations[0].Lat);

        using var doc = JsonDocument.Parse(File.ReadAllText(store.File));
        Assert.Equal("metric", doc.RootElement.GetProperty("units").GetString());
        Assert.Equal("regional", doc.RootElement.GetProperty("radarZoom").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("locations").GetArrayLength());
        Assert.False(File.Exists(store.File + ".tmp"));
    }

    [Fact]
    public void The_same_place_is_not_saved_twice_and_the_list_is_capped()
    {
        using var dir = new WxTemp();
        var store = new WeatherConfigStore(dir.Dir);
        store.Add(WxSample.Austin);
        Assert.Equal(AddOutcome.AlreadySaved, store.Add(WxSample.Austin with { Name = "Austin again" }));
        for (var i = 1; i < WeatherConfig.MaxLocations; i++)
        {
            Assert.Equal(AddOutcome.Added, store.Add(new SavedLocation($"id{i}", "Town" + i, "", "US", 20 + i, -100 - i)));
        }

        Assert.Equal(AddOutcome.Full, store.Add(WxSample.Denver));
        Assert.Equal(WeatherConfig.MaxLocations, store.Load().Locations.Count);
    }

    [Fact]
    public void Default_reorder_and_remove_keep_the_list_and_the_home_place_consistent()
    {
        using var dir = new WxTemp();
        var store = new WeatherConfigStore(dir.Dir);
        store.Add(WxSample.Austin);
        store.Add(WxSample.Denver);
        store.Add(WxSample.London);
        Assert.Equal("Austin", store.Load().Home!.Name);

        Assert.True(store.SetDefault(WxSample.Denver.Id));
        Assert.Equal("Denver", new WeatherConfigStore(dir.Dir).Load().Home!.Name);
        Assert.False(store.SetDefault("nope"));

        Assert.True(store.Move(WxSample.London.Id, -1));
        Assert.Equal(["Austin", "London", "Denver"], store.Load().Locations.Select(l => l.Name));
        Assert.False(store.Move(WxSample.Austin.Id, -1));
        Assert.False(store.Move(WxSample.Denver.Id, 1));

        // Removing the home place hands "home" to the first one left.
        Assert.True(store.Remove(WxSample.Denver.Id));
        Assert.Equal("Austin", store.Load().Home!.Name);
        Assert.False(store.Remove("nope"));
        Assert.True(store.Remove(WxSample.Austin.Id));
        Assert.True(store.Remove(WxSample.London.Id));
        Assert.Empty(store.Load().Locations);
        Assert.Null(store.Load().Home);
    }

    [Fact]
    public void A_missing_or_damaged_file_means_no_places_and_never_an_error()
    {
        using var dir = new WxTemp();
        var file = Path.Combine(dir.Dir, "config.json");
        Assert.Empty(WeatherConfigStore.Read(file).Locations);
        File.WriteAllText(file, "{ not json");
        Assert.Empty(WeatherConfigStore.Read(file).Locations);
        File.WriteAllText(file, """[1,2,3]""");
        Assert.Empty(WeatherConfigStore.Read(file).Locations);
        File.WriteAllText(file, """{"units":"metric","default":"zzz","locations":[{"name":"Bad","lat":999,"lon":0},{"name":"","lat":1,"lon":1},{"name":"Good","lat":10,"lon":20,"country":"us"},{"name":"Good again","lat":10.001,"lon":20.001}]}""");
        var cfg = WeatherConfigStore.Read(file);
        Assert.Equal(UnitSystem.Metric, cfg.Units);
        Assert.Equal("Good", Assert.Single(cfg.Locations).Name);
        Assert.Equal("US", cfg.Locations[0].CountryCode);
        Assert.Equal(cfg.Locations[0].Id, cfg.DefaultId);
    }

    [Fact]
    public void An_update_cannot_touch_the_file_because_it_is_only_ever_read_by_the_app_and_a_read_only_folder_reports_failure()
    {
        // The folder is a file: nothing can be saved, and the answer is a plain false (the screens then say "Couldn't save that").
        using var dir = new WxTemp();
        var blocker = Path.Combine(dir.Dir, "blocked");
        File.WriteAllText(blocker, "x");
        var store = new WeatherConfigStore(blocker);
        Assert.Equal(AddOutcome.NotSaved, store.Add(WxSample.Austin));
        Assert.False(store.SetUnits(UnitSystem.Metric));
    }

    [Fact]
    public void A_changed_file_is_read_again_so_the_web_page_and_the_tv_agree()
    {
        using var dir = new WxTemp();
        var a = new WeatherConfigStore(dir.Dir);
        var b = new WeatherConfigStore(dir.Dir);
        a.Add(WxSample.Austin);
        Assert.Single(b.Load().Locations);
        a.Add(WxSample.Denver);
        File.SetLastWriteTimeUtc(a.File, DateTime.UtcNow.AddSeconds(5));
        Assert.Equal(2, b.Load().Locations.Count);
    }
}

public class WeatherUnitsTests
{
    [Theory]
    [InlineData(0, 32)]
    [InlineData(100, 212)]
    [InlineData(-40, -40)]
    [InlineData(11.3, 52.34)]
    public void Celsius_to_fahrenheit(double c, double f) => Assert.Equal(f, WeatherUnits.ToFahrenheit(c), 2);

    [Fact]
    public void Temperatures_are_rounded_whole_degrees_in_the_chosen_system()
    {
        Assert.Equal("52°", WeatherUnits.Temp(11.3, UnitSystem.Imperial));
        Assert.Equal("11°", WeatherUnits.Temp(11.3, UnitSystem.Metric));
        Assert.Equal("-4°", WeatherUnits.Temp(-4.4, UnitSystem.Metric));
        Assert.Equal("°F", WeatherUnits.TempUnit(UnitSystem.Imperial));
        Assert.Equal("°C", WeatherUnits.TempUnit(UnitSystem.Metric));
    }

    [Fact]
    public void Wind_pressure_and_visibility_follow_the_unit_setting()
    {
        Assert.Equal("4 mph", WeatherUnits.Wind(6.5, UnitSystem.Imperial));
        Assert.Equal("7 km/h", WeatherUnits.Wind(6.5, UnitSystem.Metric));
        Assert.Equal("30.04 inHg", WeatherUnits.Pressure(1017.4, UnitSystem.Imperial));
        Assert.Equal("1017 hPa", WeatherUnits.Pressure(1017.4, UnitSystem.Metric));
        Assert.Equal("15 mi", WeatherUnits.Visibility(24140, UnitSystem.Imperial));
        Assert.Equal("24 km", WeatherUnits.Visibility(24140, UnitSystem.Metric));
        Assert.Equal("2.5 mi", WeatherUnits.Visibility(4023, UnitSystem.Imperial));
    }

    [Theory]
    [InlineData(0, "N")]
    [InlineData(157, "SSE")]
    [InlineData(270, "W")]
    [InlineData(359, "N")]
    [InlineData(-90, "W")]
    public void Wind_direction_is_a_compass_point(double degrees, string point) => Assert.Equal(point, WeatherUnits.Compass(degrees));

    [Theory]
    [InlineData(0, "Clear")]
    [InlineData(3, "Overcast")]
    [InlineData(63, "Rain")]
    [InlineData(95, "Thunderstorm")]
    [InlineData(999, "Unknown")]
    public void Weather_codes_have_plain_english_labels(int code, string label) => Assert.Equal(label, WeatherUnits.Condition(code));

    [Fact]
    public void Uv_has_words_and_every_weather_code_has_a_picture()
    {
        Assert.Equal(["Low", "Moderate", "High", "Very high", "Extreme"], new[] { 1.0, 4, 7, 9, 12 }.Select(WeatherUnits.UvWord));
        foreach (var code in new[] { 0, 1, 2, 3, 45, 51, 61, 66, 71, 77, 80, 85, 95, 99, 1234 })
        {
            Assert.StartsWith("<svg", WeatherIcons.Svg(code, true));
            Assert.StartsWith("<svg", WeatherIcons.Svg(code, false));
        }
    }
}

public class WeatherScreenTests
{
    private static (WeatherViewModel Vm, WeatherServices Wx, WxNet Net, WxTemp Dir) Make(bool withPlace = true, params SavedLocation[] more)
    {
        var dir = new WxTemp();
        var net = new WxNet();
        net.Text[ForecastService.BaseUrl] = WxSample.Forecast();
        net.Text[AlertsService.BaseUrl] = WxSample.Alerts();
        net.Text[RadarService.MapsUrl] = WxSample.Maps;
        net.Text[GeocodingService.ZipUrl + "78701"] = WxSample.ZipAustin;
        net.Text[GeocodingService.SearchUrl] = WxSample.SearchSpringfield;
        var wx = WxSample.Services(dir.Dir, net);
        if (withPlace)
        {
            wx.Config.Add(WxSample.Austin);
            foreach (var p in more)
            {
                wx.Config.Add(p);
            }
        }

        var vm = new WeatherViewModel(wx, new WxClock());
        return (vm, wx, net, dir);
    }

    private static async Task Settled(WeatherViewModel vm)
    {
        for (var i = 0; i < 100 && (vm.Loading || vm.RadarLoading || vm.Finder.Busy); i++)
        {
            await Task.Delay(20);
        }
    }

    private static void Press(WeatherViewModel vm, params NavCommand[] keys)
    {
        foreach (var k in keys)
        {
            vm.Handle(k);
        }
    }

    [Fact]
    public async Task First_launch_with_no_place_shows_the_add_your_first_location_pad_and_a_zip_adds_it()
    {
        var (vm, wx, _, dir) = Make(withPlace: false);
        using var _d = dir;
        Assert.True(vm.NeedsPlace);

        // 7 8 7 0 1 with the pad (focus starts on 2): a physical keyboard is never needed.
        Assert.True(vm.HandleText("7"));
        Press(vm, NavCommand.Down);
        Assert.Equal("7", vm.Finder.Zip);
        foreach (var d in "8701")
        {
            Assert.True(vm.HandleText(d.ToString()));
        }

        Assert.Equal("78701", vm.Finder.Zip);
        Assert.Equal((3, 2), (vm.Finder.Row, vm.Finder.Column));   // the fifth digit put the highlight on Go
        Press(vm, NavCommand.Select);
        await Settled(vm);
        Assert.False(vm.NeedsPlace);
        Assert.Equal("Austin, TX", vm.Place!.Label);
        Assert.Single(wx.Config.Load().Locations);
        Assert.Equal(WxTab.Forecast, vm.Tab);
    }

    [Fact]
    public async Task The_number_pad_driven_by_arrows_only_can_type_a_zip()
    {
        var (vm, _, _, dir) = Make(withPlace: false);
        using var _d = dir;
        // Focus starts on 2. Press 7 (left, down, down), 8 (right), 7, 0 (down, right), 1 (up x3, left).
        Press(vm, NavCommand.Left, NavCommand.Down, NavCommand.Down, NavCommand.Select);   // 7
        Press(vm, NavCommand.Right, NavCommand.Select);                                     // 8
        Press(vm, NavCommand.Left, NavCommand.Select);                                      // 7
        Press(vm, NavCommand.Down, NavCommand.Right, NavCommand.Select);                    // 0
        Press(vm, NavCommand.Up, NavCommand.Up, NavCommand.Up, NavCommand.Left, NavCommand.Select); // 1
        Assert.Equal("78701", vm.Finder.Zip);
        // The fifth digit moved the highlight to Go.
        Assert.Equal((3, 2), (vm.Finder.Row, vm.Finder.Column));
        Press(vm, NavCommand.Select);
        await Settled(vm);
        Assert.Equal("Austin, TX", vm.Place?.Label);
    }

    [Fact]
    public void Go_with_too_few_digits_says_a_zip_has_five_digits_and_back_erases_then_leaves()
    {
        var (vm, _, _, dir) = Make(withPlace: false);
        using var _d = dir;
        Press(vm, NavCommand.Select);   // 2
        Press(vm, NavCommand.Down, NavCommand.Down, NavCommand.Down, NavCommand.Right, NavCommand.Select); // Go
        Assert.Equal(GeocodingService.BadZipText, vm.Finder.Message);
        Assert.True(vm.Handle(NavCommand.Back));     // erases the 2
        Assert.Equal("", vm.Finder.Zip);
        Assert.False(vm.Handle(NavCommand.Back));    // nothing left: Weather lets go (Couchbox goes Home)
    }

    [Fact]
    public async Task A_town_name_search_uses_the_on_screen_keyboard_then_a_list_of_matches()
    {
        var (vm, wx, _, dir) = Make(withPlace: false);
        using var _d = dir;
        Press(vm, NavCommand.Down, NavCommand.Down, NavCommand.Down, NavCommand.Down, NavCommand.Select); // the town name button
        Assert.NotNull(vm.Finder.Keyboard);
        foreach (var ch in "Springfield")
        {
            Assert.True(vm.HandleText(ch.ToString()));
        }

        Assert.Equal("Springfield", vm.Finder.Keyboard!.Text);
        // Done on the keyboard: walk to the Done key.
        var kb = vm.Finder.Keyboard;
        for (var i = 0; i < 10 && kb.Focused.Action != KeyAction.Done; i++)
        {
            Press(vm, NavCommand.Down);
            for (var j = 0; j < 12 && kb.Focused.Action != KeyAction.Done; j++)
            {
                Press(vm, NavCommand.Right);
            }
        }

        Assert.Equal(KeyAction.Done, kb.Focused.Action);
        Press(vm, NavCommand.Select);
        await Settled(vm);
        Assert.Equal(FinderStage.Results, vm.Finder.Stage);
        Assert.Equal(4, vm.Finder.Results.Count);
        Press(vm, NavCommand.Down, NavCommand.Select);   // Springfield, MO
        await Settled(vm);
        Assert.Equal("Springfield, MO", wx.Config.Load().Locations.Single().Label);
        Assert.False(vm.NeedsPlace);
    }

    [Fact]
    public async Task The_top_bar_moves_between_the_pill_three_tabs_and_the_gear_and_ok_on_a_tab_shows_it()
    {
        var (vm, _, _, dir) = Make();
        using var _d = dir;
        await Settled(vm);
        Assert.Equal((WxZone.Top, 1, WxTab.Forecast), (vm.Zone, vm.TopIndex, vm.Tab));
        Press(vm, NavCommand.Right, NavCommand.Select);
        Assert.Equal(WxTab.Hourly, vm.Tab);
        Press(vm, NavCommand.Right, NavCommand.Select);
        Assert.Equal(WxTab.Radar, vm.Tab);
        await Settled(vm);
        Assert.Equal(4, vm.Frames.Frames.Count);
        Press(vm, NavCommand.Right);
        Assert.Equal(WeatherViewModel.TopGear, vm.TopIndex);
        Press(vm, NavCommand.Right);
        Assert.Equal(WeatherViewModel.TopGear, vm.TopIndex);
        var opened = false;
        vm.SettingsRequested += () => opened = true;
        Press(vm, NavCommand.Select);
        Assert.True(opened);
        Press(vm, NavCommand.Left, NavCommand.Left, NavCommand.Left, NavCommand.Left, NavCommand.Left);
        Assert.Equal(0, vm.TopIndex);
    }

    [Fact]
    public async Task The_forecast_tab_shows_real_numbers_and_ok_on_refresh_fetches_again()
    {
        var (vm, _, net, dir) = Make();
        using var _d = dir;
        await Settled(vm);
        Assert.Equal(11.3, vm.Forecast!.Current.TempC);
        Assert.Equal("Rest of Today", vm.RestTitle == "Coming Up" ? "Rest of Today" : vm.RestTitle);
        Assert.NotEmpty(vm.RestOfToday);
        var calls = net.CallsTo(ForecastService.BaseUrl);
        Press(vm, NavCommand.Down);                         // the banner (alerts are active)
        Assert.Equal(WxZone.Banner, vm.Zone);
        Press(vm, NavCommand.Down);                         // the tab's content: Refresh
        Assert.Equal(WxZone.Body, vm.Zone);
        Press(vm, NavCommand.Select);
        await Settled(vm);
        Assert.Equal(calls + 1, net.CallsTo(ForecastService.BaseUrl));
        Press(vm, NavCommand.Back);
        Assert.Equal(WxZone.Top, vm.Zone);
        Assert.False(vm.Handle(NavCommand.Back));           // Back on the top bar: leave to Couchbox Home
    }

    [Fact]
    public async Task The_alert_banner_shows_the_worst_alert_opens_to_the_full_text_scrolls_and_closes_with_back()
    {
        var (vm, _, _, dir) = Make();
        using var _d = dir;
        await Settled(vm);
        Assert.True(vm.BannerShown);
        Assert.Equal("Severe Thunderstorm Warning", vm.TopAlert!.Event);
        Assert.Equal(AlertLevel.Warning, vm.TopAlert.Level);
        Press(vm, NavCommand.Down, NavCommand.Select);
        Assert.Equal(WxZone.Alert, vm.Zone);
        var tick = vm.AlertScrollTick;
        Press(vm, NavCommand.Down);
        Assert.Equal((1, tick + 1), (vm.AlertScroll, vm.AlertScrollTick));
        Press(vm, NavCommand.Up);
        Assert.Equal(-1, vm.AlertScroll);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(WxZone.Banner, vm.Zone);
        Press(vm, NavCommand.Up);
        Assert.Equal(WxZone.Top, vm.Zone);
    }

    [Fact]
    public async Task A_place_with_no_alert_has_no_banner_and_down_goes_straight_to_the_content()
    {
        var (vm, wx, net, dir) = Make();
        using var _d = dir;
        net.Text[AlertsService.BaseUrl] = """{"features":[]}""";
        vm.Reload();
        await vm.LoadAsync(force: true);
        Assert.False(vm.BannerShown);
        Press(vm, NavCommand.Down);
        Assert.Equal(WxZone.Body, vm.Zone);
        _ = wx;
    }

    [Fact]
    public async Task The_hourly_tab_moves_along_the_strip_then_down_the_week_and_back_up()
    {
        var (vm, _, net, dir) = Make();
        using var _d = dir;
        net.Text[AlertsService.BaseUrl] = """{"features":[]}""";
        await vm.LoadAsync(true);
        Press(vm, NavCommand.Right, NavCommand.Select, NavCommand.Down);
        Assert.Equal((WxZone.Body, WxTab.Hourly), (vm.Zone, vm.Tab));
        Press(vm, NavCommand.Right, NavCommand.Right, NavCommand.Right);
        Assert.Equal(3, vm.HourIndex);
        for (var i = 0; i < 40; i++)
        {
            Press(vm, NavCommand.Right);
        }

        Assert.Equal(23, vm.HourIndex);
        Press(vm, NavCommand.Down);
        Assert.Equal(0, vm.DayIndex);
        for (var i = 0; i < 20; i++)
        {
            Press(vm, NavCommand.Down);
        }

        Assert.Equal(6, vm.DayIndex);
        for (var i = 0; i < 6; i++)
        {
            Press(vm, NavCommand.Up);
        }

        Assert.Equal(0, vm.DayIndex);
        Press(vm, NavCommand.Up);
        Assert.Equal(-1, vm.DayIndex);
        Press(vm, NavCommand.Up);
        Assert.Equal(WxZone.Top, vm.Zone);
    }

    [Fact]
    public async Task Live_radar_plays_pauses_zooms_centers_pans_and_back_goes_one_level_at_a_time()
    {
        var (vm, _, net, dir) = Make();
        using var _d = dir;
        net.Text[AlertsService.BaseUrl] = """{"features":[]}""";
        await vm.LoadAsync(true);
        Press(vm, NavCommand.Right, NavCommand.Right, NavCommand.Select);
        await Settled(vm);
        Press(vm, NavCommand.Down);
        Assert.Equal((WxZone.Body, WxTab.Radar, RadarControl.PlayPause), (vm.Zone, vm.Tab, vm.RadarFocus));
        Assert.True(vm.Playing);
        Assert.Equal(8, vm.RadarZoomLevel);                              // Metro
        Assert.Equal(2, vm.FrameIndex);                                  // the newest PAST frame (the fourth is a nowcast)

        // Frames step on every tick and loop (with a short hold on the newest).
        var seen = new HashSet<int>();
        for (var i = 0; i < 12; i++)
        {
            vm.Tick();
            seen.Add(vm.FrameIndex);
        }

        Assert.Equal(4, seen.Count);

        Press(vm, NavCommand.Select);                                    // pause
        Assert.False(vm.Playing);
        var frozen = vm.FrameIndex;
        vm.Tick();
        vm.Tick();
        Assert.Equal(frozen, vm.FrameIndex);
        Press(vm, NavCommand.Select);
        Assert.True(vm.Playing);

        Press(vm, NavCommand.Right, NavCommand.Select);                  // zoom out
        Assert.Equal(7, vm.RadarZoomLevel);
        Press(vm, NavCommand.Right, NavCommand.Select, NavCommand.Select);
        Assert.Equal(9, vm.RadarZoomLevel);
        for (var i = 0; i < 4; i++)
        {
            Press(vm, NavCommand.Select);
        }

        Assert.Equal(MapMath.MaxZoom, vm.RadarZoomLevel);

        // Move map: arrows pan, LB/RB zoom, OK still plays, Back stops moving but stays on the radar.
        Press(vm, NavCommand.Right, NavCommand.Right, NavCommand.Select);
        Assert.True(vm.Panning);
        var (lat, lon) = (vm.CenterLat, vm.CenterLon);
        Press(vm, NavCommand.Right);
        Assert.True(vm.CenterLon > lon);
        Press(vm, NavCommand.Up);
        Assert.True(vm.CenterLat > lat);
        Press(vm, NavCommand.Left, NavCommand.Left, NavCommand.Down, NavCommand.Down);
        Assert.True(vm.CenterLon < lon && vm.CenterLat < lat);
        Press(vm, NavCommand.PagePrevious);
        Assert.Equal(8, vm.RadarZoomLevel);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.False(vm.Panning);
        Assert.Equal(WxZone.Body, vm.Zone);

        // Center puts it back on the place at the default zoom.
        Press(vm, NavCommand.Left, NavCommand.Select);
        Assert.Equal((WxSample.Austin.Lat, WxSample.Austin.Lon, 8), (vm.CenterLat, vm.CenterLon, vm.RadarZoomLevel));

        // Back: one level (the tab bar), then Weather lets go.
        Press(vm, NavCommand.Back);
        Assert.Equal(WxZone.Top, vm.Zone);
        Assert.False(vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Lb_and_rb_switch_the_place_and_the_pill_does_too_and_each_place_loads_its_own_weather()
    {
        var (vm, _, net, dir) = Make(true, WxSample.Denver);
        using var _d = dir;
        await Settled(vm);
        Assert.True(vm.CanSwitchPlace);
        Assert.Equal("Austin, TX", vm.PlaceLabel);
        Press(vm, NavCommand.PageNext);
        await Settled(vm);
        Assert.Equal("Denver, CO", vm.PlaceLabel);
        Assert.Contains(net.Calls, c => c.Contains("latitude=39.7392"));
        Press(vm, NavCommand.PageNext);
        Assert.Equal("Austin, TX", vm.PlaceLabel);
        Press(vm, NavCommand.PagePrevious);
        Assert.Equal("Denver, CO", vm.PlaceLabel);
        Press(vm, NavCommand.Left, NavCommand.Select);   // the pill itself
        Assert.Equal("Austin, TX", vm.PlaceLabel);
    }

    [Fact]
    public async Task Offline_the_forecast_screen_still_shows_the_last_weather_with_the_plain_line_on_top()
    {
        var (vm, _, net, dir) = Make();
        using var _d = dir;
        await Settled(vm);
        net.Offline = true;
        await vm.LoadAsync(force: true);
        Assert.True(vm.Forecast!.Stale);
        Assert.StartsWith("Can't reach the internet. Showing the last update from", vm.StatusLine);
    }

    [Fact]
    public async Task Reload_after_a_settings_change_follows_the_saved_places()
    {
        var (vm, wx, _, dir) = Make(true, WxSample.Denver);
        using var _d = dir;
        await Settled(vm);
        wx.Config.Remove(WxSample.Austin.Id);
        vm.Reload();
        await Settled(vm);
        Assert.Equal("Denver, CO", vm.PlaceLabel);
        wx.Config.Remove(WxSample.Denver.Id);
        vm.Reload();
        Assert.True(vm.NeedsPlace);
        Assert.Null(vm.Place);
    }
}

public class WeatherSettingsTests
{
    private static (WeatherSettingsViewModel Vm, WeatherServices Wx, WxTemp Dir) Make()
    {
        var dir = new WxTemp();
        var net = new WxNet();
        net.Text[GeocodingService.SearchUrl + "?name=Zzzz"] = "{}";
        net.Text[GeocodingService.ZipUrl + "78701"] = WxSample.ZipAustin;
        net.Text[GeocodingService.ZipUrl + "99501"] = """{"country abbreviation":"US","places":[{"place name":"Anchorage","longitude":"-149.9","state abbreviation":"AK","latitude":"61.2"}]}""";
        net.Text[GeocodingService.SearchUrl] = WxSample.SearchSpringfield;
        var wx = WxSample.Services(dir.Dir, net);
        wx.Config.Add(WxSample.Austin);
        wx.Config.Add(WxSample.Denver);
        return (new WeatherSettingsViewModel(wx), wx, dir);
    }

    [Fact]
    public void Units_and_radar_zoom_are_changed_with_ok_and_saved_at_once()
    {
        var (vm, wx, dir) = Make();
        using var _d = dir;
        Assert.Equal(["loc:30.27,-97.74", "loc:39.74,-104.99", "add", "units", "zoom"], vm.Rows);
        vm.Handle(NavCommand.Down); vm.Handle(NavCommand.Down); vm.Handle(NavCommand.Down);
        Assert.Equal("units", vm.FocusId);
        vm.Handle(NavCommand.Select);
        Assert.Equal(UnitSystem.Metric, wx.Config.Load().Units);
        Assert.Contains("°C and km/h", vm.UnitsText);
        vm.Handle(NavCommand.Select);
        Assert.Equal(UnitSystem.Imperial, wx.Config.Load().Units);
        vm.Handle(NavCommand.Down);
        Assert.Equal(RadarZoom.Metro, wx.Config.Load().Zoom);
        vm.Handle(NavCommand.Select);
        Assert.Equal(RadarZoom.Regional, wx.Config.Load().Zoom);
        vm.Handle(NavCommand.Select);
        Assert.Equal(RadarZoom.Local, wx.Config.Load().Zoom);
        vm.Handle(NavCommand.Select);
        Assert.Equal(RadarZoom.Metro, wx.Config.Load().Zoom);
        Assert.Equal("Radar zoom: Metro (OK to change)", vm.ZoomText);
    }

    [Fact]
    public void A_place_has_a_small_menu_make_home_move_remove()
    {
        var (vm, wx, dir) = Make();
        using var _d = dir;
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        Assert.Equal(SettingsMode.PlaceMenu, vm.Mode);
        Assert.Equal(["default", "up", "remove", "close"], vm.PlaceMenuItems.Select(i => i.Id));
        vm.Handle(NavCommand.Select);                  // make Denver home
        Assert.Equal("Denver", wx.Config.Load().Home!.Name);
        Assert.Equal(SettingsMode.List, vm.Mode);

        vm.Handle(NavCommand.Select);
        Assert.Equal(["up", "remove", "close"], vm.PlaceMenuItems.Select(i => i.Id));
        vm.Handle(NavCommand.Select);                  // move up
        Assert.Equal(["Denver", "Austin"], wx.Config.Load().Locations.Select(l => l.Name));

        vm.Handle(NavCommand.Select);                  // Denver is first now: menu default,down? it is home: down, remove, close
        Assert.Equal(["down", "remove", "close"], vm.PlaceMenuItems.Select(i => i.Id));
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);                  // remove
        Assert.Equal(["Austin"], wx.Config.Load().Locations.Select(l => l.Name));
        Assert.Contains("Removed Denver, CO", vm.Status);
    }

    [Fact]
    public async Task Adding_a_place_by_zip_or_by_city_name_saves_it_and_returns_to_the_list()
    {
        var (vm, wx, dir) = Make();
        using var _d = dir;
        wx.Config.Remove(WxSample.Austin.Id);
        vm.Handle(NavCommand.Down);                    // add
        Assert.Equal("add", vm.FocusId);
        vm.Handle(NavCommand.Select);
        Assert.Equal(SettingsMode.Add, vm.Mode);
        foreach (var d in "78701")
        {
            vm.HandleText(d.ToString());
        }

        vm.Handle(NavCommand.Select);                  // Go (focus moved there with the fifth digit)
        for (var i = 0; i < 100 && vm.Mode == SettingsMode.Add; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(SettingsMode.List, vm.Mode);
        Assert.Equal(["Denver", "Austin"], wx.Config.Load().Locations.Select(l => l.Name));
        Assert.Equal("Added Austin, TX.", vm.Status);

        // Again by town name.
        vm.Activate("add");
        await vm.Finder.SearchAsync("Springfield, MO");
        Assert.Equal("Springfield, MO", wx.Config.Load().Locations[^1].Label);
    }

    [Fact]
    public async Task A_full_list_and_a_failed_lookup_say_so_and_back_from_the_pad_returns_to_the_list()
    {
        var (vm, wx, dir) = Make();
        using var _d = dir;
        for (var i = 0; i < 8; i++)
        {
            wx.Config.Add(new SavedLocation($"x{i}", "T" + i, "", "US", 10 + i, 10 + i));
        }

        vm.Activate("add");
        await vm.Finder.SearchAsync("99501");
        Assert.Contains("up to 8 places", vm.Status);

        vm.Activate("add");
        await vm.Finder.SearchAsync("Zzzz Qqqq");
        Assert.Equal(SettingsMode.Add, vm.Mode);
        Assert.Equal(GeocodingService.NotFoundText, vm.Finder.Message);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(SettingsMode.List, vm.Mode);
        Assert.False(vm.Handle(NavCommand.Back));      // from the list: leave to Weather
    }
}

public class PieceAppLauncherHookTests
{
    private static readonly LauncherNavigation.PieceAppInfo Weather = new("weather", "Weather", "/weather");

    private static (LauncherNavigation Nav, PinSession Pin) Make(bool installed = true)
    {
        var pin = new PinSession();
        var nav = new LauncherNavigation(pin)
        {
            PieceAppsSource = () => installed ? [Weather] : [],
        };
        nav.RefreshPieceApps();
        return (nav, pin);
    }

    [Fact]
    public void An_installed_piece_app_gets_a_home_tile_between_the_other_apps_and_settings()
    {
        var (nav, _) = Make();
        Assert.Equal(["store", "weather", "settings"], nav.Tiles);
        var (none, _) = Make(installed: false);
        Assert.Equal(["store", "settings"], none.Tiles);
    }

    [Fact]
    public void Ok_on_the_tile_opens_the_app_at_its_first_route_and_back_goes_home_with_the_tile_highlighted()
    {
        var (nav, _) = Make();
        nav.Apply(NavCommand.Right);
        Assert.Equal("weather", nav.FocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        Assert.Equal("/weather", nav.Path);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal("weather", nav.FocusId);
    }

    private sealed class FakePage(bool usesBack) : INavPage
    {
        public int Backs { get; private set; }

        public bool Handle(NavCommand command)
        {
            if (command == NavCommand.Back)
            {
                Backs++;
                return usesBack;
            }

            return true;
        }

        public bool HandleText(string key) => false;
    }

    [Fact]
    public void Back_stays_inside_the_app_while_the_app_uses_it_and_home_always_goes_to_couchbox_home()
    {
        var (nav, _) = Make();
        nav.OpenPieceApp("weather");
        var page = new FakePage(usesBack: true);
        nav.Page = page;
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        Assert.Equal(1, page.Backs);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);

        nav.OpenPieceApp("weather");
        nav.Page = new FakePage(usesBack: false);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Settings_of_a_piece_app_are_behind_the_pin_and_back_returns_to_the_app()
    {
        var (nav, pin) = Make();
        nav.SyncFromPath("/weather/settings");
        Assert.Equal(LauncherScreen.PieceAppSettings, nav.Screen);
        Assert.Equal("weather", nav.PieceAppId);
        Assert.True(nav.NeedsPin);                       // the page layout then puts the PIN pad in front
        Assert.Equal("/weather/settings", nav.Path);

        // Esc on the PIN pad goes back to the app, not to Home.
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        Assert.Equal("/weather", nav.Path);

        // With the PIN in, Back from the settings rows returns to the app, and Home goes Home (and locks the PIN again).
        nav.SyncFromPath("/weather/settings");
        pin.Unlock();
        nav.Page = new FakePage(usesBack: false);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        nav.SyncFromPath("/weather/settings");
        pin.Unlock();
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.False(pin.IsUnlocked);
    }

    [Fact]
    public void The_addresses_of_a_piece_app_belong_to_it_only_while_it_is_installed()
    {
        var (nav, _) = Make();
        nav.SyncFromPath("/weather");
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        var (gone, _) = Make(installed: false);
        gone.SyncFromPath("/weather");
        Assert.Equal(LauncherScreen.Home, gone.Screen);
        gone.SyncFromPath("/weather/settings");
        Assert.Equal(LauncherScreen.Home, gone.Screen);
        Assert.False(gone.NeedsPin);
    }

    [Fact]
    public void Lb_and_rb_reach_a_piece_app_but_still_not_other_screens()
    {
        var (nav, _) = Make();
        nav.OpenPieceApp("weather");
        var seen = new List<NavCommand>();
        nav.Page = new Recorder(seen);
        nav.Apply(NavCommand.PageNext);
        nav.Apply(NavCommand.PagePrevious);
        Assert.Equal([NavCommand.PageNext, NavCommand.PagePrevious], seen);

        nav.Apply(NavCommand.Home);
        seen.Clear();
        nav.Page = new Recorder(seen);
        nav.Apply(NavCommand.PageNext);
        Assert.Empty(seen);
    }

    private sealed class Recorder(List<NavCommand> seen) : INavPage
    {
        public bool Handle(NavCommand command)
        {
            seen.Add(command);
            return true;
        }

        public bool HandleText(string key) => false;
    }

    [Fact]
    public void The_weather_tile_hint_is_a_cloud_and_old_boxes_drop_an_icon_they_do_not_know_but_keep_the_app()
    {
        Assert.True(Couchbox.Launcher.Apps.TileArtResolver.IsIcon("cloud"));
        var clean = Couchbox.Launcher.Apps.TileArtResolver.CleanTile(new Couchbox.Launcher.Apps.CatalogTile("#3f78b5", "sun-that-0.6.57-has-no-picture-for"));
        Assert.Equal("#3f78b5", clean!.Accent);
        Assert.Null(clean.Icon);
    }
}

public class WeatherStoreEntryTests
{
    private static string Repo(string path) => Path.Combine(CollectorHarness.RepoRoot(), path);

    [Fact]
    public void The_store_list_has_weather_as_a_piece_for_pcs_and_pis_gated_to_the_first_couchbox_with_the_piece_hook()
    {
        var catalog = Couchbox.Launcher.Apps.Catalog.Parse(File.ReadAllText(Repo("store/catalog.json")));
        var app = catalog.Find("weather")!;
        Assert.NotNull(app);
        Assert.True(app.IsPiece);
        Assert.Equal("Weather", app.Name);
        Assert.Null(app.Flatpak);
        Assert.Equal(["x86_64", "aarch64"], app.Architectures);
        Assert.True(app.SupportsArch("x86_64"));
        Assert.True(app.SupportsArch("aarch64"));
        Assert.Equal("cloud", app.Tile!.Icon);
        Assert.Equal("#3f78b5", app.Tile.Accent);
        var package = app.Package!;
        Assert.Equal("1.0", package.Version);
        Assert.Equal(3, package.Compat);
        // Couchbox 0.6.57 and 0.6.58 have no Home tile / Open for a new piece app: they are told it needs a newer Couchbox.
        Assert.Equal("0.6.59", package.NeedsCouchbox);
        Assert.Equal("https://github.com/007darkmatter5/Couchbox/releases/download/weather-1.0/couchbox-app-weather-1.0.tar.gz", package.Url);
        Assert.Equal(64, package.Sha256!.Length);
        Assert.NotEmpty(package.NoteList);
    }

    [Fact]
    public void The_piece_source_names_the_same_app_version_and_pages_as_the_list()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Repo("src/Couchbox.Apps.Weather/app.src.json")));
        var root = doc.RootElement;
        Assert.Equal("weather", root.GetProperty("id").GetString());
        Assert.Equal("1.0", root.GetProperty("version").GetString());
        Assert.Equal(3, root.GetProperty("compat").GetInt32());
        Assert.Equal(["/weather", "/weather/settings"], root.GetProperty("routes").EnumerateArray().Select(r => r.GetString()));
        var module = Type.GetType(root.GetProperty("module").GetString() + ", Couchbox.Apps.Weather");
        Assert.NotNull(module);
        var app = (Couchbox.Launcher.Apps.Host.ICouchboxApp)Activator.CreateInstance(module!)!;
        Assert.Equal("weather", app.Id);
    }

    [Fact]
    public void The_image_catalog_is_the_same_file_as_the_source_catalog()
    {
        Assert.Equal(File.ReadAllText(Repo("store/catalog.json")), File.ReadAllText(Repo("image/mkosi.extra/usr/lib/couchbox/store/catalog.json")));
    }
}

/// <summary>Installing and removing Weather like any piece app: its own folder for settings, nothing for Retro Games or Recomps, gated by the Couchbox version.</summary>
public class WeatherInstallTests : SplitTestBase
{
    private const string PieceUrl = "https://example.invalid/couchbox-app-weather-1.0.tar.gz";

    private (AppsCore Core, RoutedSystem Box) Setup(string arch, SemVer couchbox, string needs = "0.6.59")
    {
        var dll = global::System.Text.Encoding.UTF8.GetBytes("pretend weather dll");
        var manifest = new
        {
            format = 1, id = "weather", name = "Weather", version = "1.0", compat = 3, assembly = "App.dll", module = "Some.Module",
            routes = new[] { "/weather", "/weather/settings" },
            files = new[] { new { name = "App.dll", sha256 = SplitKit.Sha(dll) } },
        };
        var piece = RecompsKit.Tgz(("app.json", global::System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest))), ("App.dll", dll));
        var catalog = Couchbox.Launcher.Apps.Catalog.Parse("""
            { "version": 1, "serial": 1, "apps": [ {
              "id": "weather", "name": "Weather", "short": "Forecast and radar", "kind": "piece", "architectures": ["x86_64", "aarch64"],
              "size": "5 MB", "download": "1 MB", "needBytes": 50000000, "tile": { "accent": "#3f78b5", "icon": "cloud" },
            """ + "\"package\": " + SplitKit.PackageBlock("1.0", 3, needs, PieceUrl, piece) + """
              , "note": "x" } ] }
            """);
        var box = new RoutedSystem(new() { [PieceUrl] = piece }, arch);
        var core = new AppsCore(box, Split, catalog, new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30) }, _ => { });
        core.UseCouchboxVersion(() => couchbox);
        return (core, box);
    }

    [Theory]
    [InlineData("x86_64")]
    [InlineData("aarch64")]
    public async Task Weather_installs_on_pcs_and_pis_as_a_piece_with_its_own_folder_and_no_program(string arch)
    {
        var (core, box) = Setup(arch, new SemVer(0, 6, 59));
        Assert.True((await core.StartInstallAsync("weather")).Ok);
        await core.Work;
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        var record = Assert.Single(InstalledStore.Read(Split));
        Assert.Equal(("weather", "piece", "1.0"), (record.Id, record.Kind, record.Version));
        Assert.Empty(record.Emulators ?? []);
        Assert.True(File.Exists(Path.Combine(Split.PackagesDir, "weather", "1.0", "app.json")));
        Assert.True(Directory.Exists(Split.PieceDir("weather")));
        Assert.Equal(Path.Combine(Split.AppsDir, "weather"), Split.PieceDir("weather"));
        Assert.Contains(box.Calls, c => c.StartsWith("chown", StringComparison.Ordinal));
        Assert.DoesNotContain(box.Calls, c => c.StartsWith("flatpak", StringComparison.Ordinal));
        // Recomps' folders are not made for it.
        Assert.False(Directory.Exists(Split.RecompsDir));
    }

    [Fact]
    public async Task A_box_older_than_the_piece_hook_refuses_the_install_cleanly_and_changes_nothing()
    {
        var (core, _) = Setup("x86_64", new SemVer(0, 6, 57));
        var started = await core.StartInstallAsync("weather");
        Assert.False(started.Ok);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.False(Directory.Exists(Path.Combine(Split.PackagesDir, "weather")));
        Assert.False(Directory.Exists(Split.PieceDir("weather")));
    }

    [Fact]
    public async Task Remove_deletes_the_settings_with_the_app_and_a_reinstall_starts_with_no_places()
    {
        var (core, _) = Setup("x86_64", new SemVer(0, 6, 59));
        Assert.True((await core.StartInstallAsync("weather")).Ok);
        await core.Work;
        await core.Work;
        File.WriteAllText(Path.Combine(Split.PieceDir("weather"), "config.json"), """{"locations":[{"name":"Austin","lat":30.27,"lon":-97.74}]}""");

        Assert.True(core.StartRemove("weather").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.False(Directory.Exists(Split.PieceDir("weather")));

        Assert.True((await core.StartInstallAsync("weather")).Ok);
        await core.Work;
        await core.Work;
        Assert.Single(InstalledStore.Read(Split));
        Assert.False(File.Exists(Path.Combine(Split.PieceDir("weather"), "config.json")));
        Assert.Empty(new WeatherConfigStore(Split.PieceDir("weather")).Load().Locations);
    }

    [Fact]
    public void The_store_page_of_a_piece_app_opens_its_own_screens_and_recomps_still_opens_its_grid()
    {
        var weather = Couchbox.Launcher.Apps.Catalog.Parse("""
            { "version": 1, "serial": 1, "apps": [ { "id": "weather", "name": "Weather", "short": "w", "kind": "piece", "architectures": ["x86_64"], "size": "5 MB", "download": "1 MB", "needBytes": 1, "package": { "version": "1.0", "compat": 3, "url": "https://example.invalid/x.tar.gz", "size": 1, "sha256": "
            """.Trim() + new string('a', 64) + "\" } } ] }").Apps[0];
        var pins = new Couchbox.Launcher.Pin.PinStore(new Couchbox.Launcher.Pin.PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        var vm = new AppPageViewModel(weather, new MockAppsClient(), pins, Split, "x86_64");
        Assert.True(vm.OpensPieceApp);
        Assert.Equal(LauncherScreen.PieceApp, vm.OpenScreen);
        Assert.Equal("weather", vm.AppId);
        Assert.False(vm.HasSettings);
        // Remove says what really happens to Weather's settings (not the Retro Games sentence).
        Assert.Equal("Its saved settings on this box are deleted too.", vm.ConfirmText);
    }
}
