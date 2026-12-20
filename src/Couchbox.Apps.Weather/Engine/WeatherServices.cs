using Couchbox.Launcher.Apps;

namespace Couchbox.Apps.Weather;

/// <summary>Everything Weather's pages and web page share: settings, lookups, caches.</summary>
public sealed class WeatherServices
{
    public const string AppId = "weather";

    public WeatherServices(string appsDir, IWeatherHttp http, TimeProvider? time = null)
    {
        // COUCHBOX_WEATHER_DIR is for development only (a folder the developer can write); on a box it is never set.
        Dir = Environment.GetEnvironmentVariable("COUCHBOX_WEATHER_DIR") is { Length: > 0 } dev ? dev : Path.Combine(appsDir, AppId);
        Http = http;
        Config = new WeatherConfigStore(Dir);
        Geocoding = new GeocodingService(http);
        Forecasts = new ForecastService(http, time);
        Alerts = new AlertsService(http, time, Path.Combine(Dir, "alerts-test.json"));
        Radar = new RadarService(http, time);
        Tiles = new TileProxy(http, Radar, time);
    }

    public string Dir { get; }

    public IWeatherHttp Http { get; }

    public WeatherConfigStore Config { get; }

    public GeocodingService Geocoding { get; }

    public ForecastService Forecasts { get; }

    public AlertsService Alerts { get; }

    public RadarService Radar { get; }

    public TileProxy Tiles { get; }

    /// <summary>Saves a search hit as a place. The text says what happened, in plain words.</summary>
    public (AddOutcome Outcome, string Text) AddPlace(GeoPlace place)
    {
        var saved = place.ToSaved();
        var outcome = Config.Add(saved);
        var text = outcome switch
        {
            AddOutcome.Added => $"Added {saved.Label}.",
            AddOutcome.AlreadySaved => $"{saved.Label} is already saved.",
            AddOutcome.Full => $"You can save up to {WeatherConfig.MaxLocations} places. Remove one first.",
            _ => "Couldn't save that. Try again.",
        };
        return (outcome, text);
    }
}
