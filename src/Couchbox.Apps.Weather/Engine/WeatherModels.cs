namespace Couchbox.Apps.Weather;

/// <summary>One saved place. Id is stable (lat/lon rounded to 2 places) so the same town is never saved twice.</summary>
public sealed record SavedLocation(string Id, string Name, string Region, string CountryCode, double Lat, double Lon, string? PostCode = null)
{
    /// <summary>"Austin, TX" or "London, England": the name with its state or region when there is one.</summary>
    public string Label => string.IsNullOrWhiteSpace(Region) ? Name : $"{Name}, {Region}";

    public bool IsUs => string.Equals(CountryCode, "US", StringComparison.OrdinalIgnoreCase);

    public static string MakeId(double lat, double lon) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Math.Round(lat, 2):0.00},{Math.Round(lon, 2):0.00}");
}

/// <summary>A search hit before it is saved.</summary>
public sealed record GeoPlace(string Name, string Region, string CountryCode, double Lat, double Lon, string? PostCode = null)
{
    public string Label => string.IsNullOrWhiteSpace(Region) ? $"{Name} ({CountryCode})" : CountryCode == "US" ? $"{Name}, {Region}" : $"{Name}, {Region} ({CountryCode})";

    public SavedLocation ToSaved() => new(SavedLocation.MakeId(Lat, Lon), Name, Region, CountryCode, Lat, Lon, PostCode);
}

/// <summary>Why a lookup gave nothing, in words for the TV.</summary>
public enum WeatherProblem
{
    None,
    Offline,
    NotFound,
    BadInput,
}

public sealed record GeoResult(IReadOnlyList<GeoPlace> Places, WeatherProblem Problem, string? Message)
{
    public static GeoResult Ok(IReadOnlyList<GeoPlace> places) => new(places, WeatherProblem.None, null);

    public static GeoResult Fail(WeatherProblem problem, string message) => new([], problem, message);
}

public sealed record CurrentConditions(
    double TempC, double FeelsC, int Humidity, int Code, double WindKmh, double WindDir, double GustKmh,
    double PressureHpa, bool IsDay, double Uv, double VisibilityM, int RainPercent);

public sealed record HourlyPoint(DateTime Time, double TempC, int Code, int RainPercent, bool IsDay);

public sealed record DailyPoint(DateOnly Date, int Code, double HighC, double LowC, int RainPercent, DateTime? Sunrise, DateTime? Sunset, double UvMax, double WindMaxKmh);

public sealed record Forecast(
    string LocationId, DateTimeOffset FetchedAt, int UtcOffsetSeconds, DateTime LocalNow, string TimeZone,
    CurrentConditions Current, IReadOnlyList<HourlyPoint> Hourly, IReadOnlyList<DailyPoint> Daily)
{
    /// <summary>True when the forecast shown is the last good one because a fresh one could not be fetched.</summary>
    public bool Stale { get; init; }
}

public sealed record ForecastResult(Forecast? Forecast, WeatherProblem Problem, string? Message)
{
    public bool HasForecast => Forecast is not null;
}

public enum AlertLevel
{
    Warning = 0,
    Watch = 1,
    Advisory = 2,
    Other = 3,
}

public sealed record WeatherAlert(
    string Id, string Event, AlertLevel Level, string Severity, string Headline, string Description, string Instruction,
    string Area, DateTimeOffset? Effective, DateTimeOffset? Expires, string Sender);

public sealed record AlertsResult(IReadOnlyList<WeatherAlert> Alerts, bool Unavailable)
{
    public static AlertsResult None { get; } = new([], false);
}

public sealed record RadarFrame(DateTimeOffset Time, string Path, bool Nowcast);

public sealed record RadarFrames(string Host, IReadOnlyList<RadarFrame> Frames, DateTimeOffset Generated)
{
    public static RadarFrames Empty { get; } = new("", [], DateTimeOffset.MinValue);
}

public sealed record RadarResult(RadarFrames Radar, WeatherProblem Problem, string? Message);
