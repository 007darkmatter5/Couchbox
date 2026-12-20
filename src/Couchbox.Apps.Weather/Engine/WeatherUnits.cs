using System.Globalization;

namespace Couchbox.Apps.Weather;

public enum UnitSystem
{
    /// <summary>Fahrenheit, mph, inches of mercury, miles. The default.</summary>
    Imperial,

    /// <summary>Celsius, km/h, hectopascals, kilometres.</summary>
    Metric,
}

/// <summary>Conversions and text for the numbers on screen. The forecast is always kept in metric; the unit setting only changes what is shown.</summary>
public static class WeatherUnits
{
    public static double ToFahrenheit(double c) => (c * 9 / 5) + 32;

    public static double ToMph(double kmh) => kmh * 0.621371192;

    public static double ToInHg(double hpa) => hpa * 0.0295299830714;

    public static double ToMiles(double meters) => meters / 1609.344;

    public static double ToKm(double meters) => meters / 1000;

    public static string Temp(double c, UnitSystem u) =>
        Math.Round(u == UnitSystem.Imperial ? ToFahrenheit(c) : c, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "°";

    public static string TempUnit(UnitSystem u) => u == UnitSystem.Imperial ? "°F" : "°C";

    public static string Wind(double kmh, UnitSystem u) => u == UnitSystem.Imperial
        ? Math.Round(ToMph(kmh), MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + " mph"
        : Math.Round(kmh, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + " km/h";

    public static string Pressure(double hpa, UnitSystem u) => u == UnitSystem.Imperial
        ? ToInHg(hpa).ToString("0.00", CultureInfo.InvariantCulture) + " inHg"
        : Math.Round(hpa, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + " hPa";

    public static string Visibility(double meters, UnitSystem u)
    {
        var v = u == UnitSystem.Imperial ? ToMiles(meters) : ToKm(meters);
        var unit = u == UnitSystem.Imperial ? "mi" : "km";
        return (v >= 10 ? Math.Round(v).ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.#", CultureInfo.InvariantCulture)) + " " + unit;
    }

    private static readonly string[] Points = ["N", "NNE", "NE", "ENE", "E", "ESE", "SE", "SSE", "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW"];

    public static string Compass(double degrees)
    {
        var d = ((degrees % 360) + 360) % 360;
        return Points[(int)Math.Round(d / 22.5) % 16];
    }

    /// <summary>A plain word for the UV number.</summary>
    public static string UvWord(double uv) => uv switch
    {
        < 3 => "Low",
        < 6 => "Moderate",
        < 8 => "High",
        < 11 => "Very high",
        _ => "Extreme",
    };

    /// <summary>The plain-English label of a WMO weather code (what Open-Meteo sends).</summary>
    public static string Condition(int code) => code switch
    {
        0 => "Clear",
        1 => "Mostly clear",
        2 => "Partly cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 => "Light drizzle",
        53 => "Drizzle",
        55 => "Heavy drizzle",
        56 or 57 => "Freezing drizzle",
        61 => "Light rain",
        63 => "Rain",
        65 => "Heavy rain",
        66 or 67 => "Freezing rain",
        71 => "Light snow",
        73 => "Snow",
        75 => "Heavy snow",
        77 => "Snow grains",
        80 => "Light showers",
        81 => "Showers",
        82 => "Heavy showers",
        85 or 86 => "Snow showers",
        95 => "Thunderstorm",
        96 or 99 => "Thunderstorm with hail",
        _ => "Unknown",
    };
}
