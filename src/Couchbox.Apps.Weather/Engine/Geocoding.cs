using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Couchbox.Apps.Weather;

/// <summary>
/// Finds places: a US 5-digit ZIP (Zippopotam.us, then Open-Meteo's own postcode search as a fallback) or a town name (Open-Meteo geocoding).
/// "Austin, TX" works: what follows the comma narrows the answers to that state. No account, no key.
/// </summary>
public sealed class GeocodingService(IWeatherHttp http)
{
    public const string ZipUrl = "https://api.zippopotam.us/us/";
    public const string SearchUrl = "https://geocoding-api.open-meteo.com/v1/search";

    public const string OfflineText = "Couchbox can't reach the internet right now, so it can't look that up.";
    public const string NotFoundText = "No place found. Check the spelling or try the ZIP code.";
    public const string BadZipText = "A US ZIP code has 5 digits.";

    private static readonly Regex Zip = new(@"^\d{5}$", RegexOptions.CultureInvariant);

    public static bool IsZip(string? text) => text is not null && Zip.IsMatch(text.Trim());

    public async Task<GeoResult> SearchAsync(string? query, CancellationToken ct = default)
    {
        var text = (query ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return GeoResult.Fail(WeatherProblem.BadInput, "Type a ZIP code or a town name first.");
        }

        if (text.All(char.IsDigit))
        {
            return text.Length == 5 ? await ByZipAsync(text, ct) : GeoResult.Fail(WeatherProblem.BadInput, BadZipText);
        }

        return await ByNameAsync(text, ct);
    }

    public async Task<GeoResult> ByZipAsync(string zip, CancellationToken ct = default)
    {
        try
        {
            var places = ParseZip(await http.GetStringAsync(ZipUrl + zip, ct), zip);
            if (places.Count > 0)
            {
                return GeoResult.Ok(places);
            }
        }
        catch (WeatherNetworkException e) when (e.NotFound)
        {
            // Not a ZIP Zippopotam knows: Open-Meteo's own search may.
        }
        catch (WeatherNetworkException)
        {
            // The ZIP service is down: try Open-Meteo before saying the internet is out.
        }

        try
        {
            var url = $"{SearchUrl}?name={Uri.EscapeDataString(zip)}&count=10&language=en&format=json";
            var us = ParseSearch(await http.GetStringAsync(url, ct)).Where(p => p.CountryCode == "US").Take(1).Select(p => p with { PostCode = zip }).ToList();
            return us.Count > 0 ? GeoResult.Ok(us) : GeoResult.Fail(WeatherProblem.NotFound, "That ZIP code was not found.");
        }
        catch (WeatherNetworkException)
        {
            return GeoResult.Fail(WeatherProblem.Offline, OfflineText);
        }
    }

    public async Task<GeoResult> ByNameAsync(string text, CancellationToken ct = default)
    {
        var parts = text.Split(',', 2, StringSplitOptions.TrimEntries);
        var name = parts[0];
        var narrow = parts.Length > 1 ? parts[1] : null;
        if (name.Length < 2)
        {
            return GeoResult.Fail(WeatherProblem.BadInput, "Type at least two letters of the town name.");
        }

        try
        {
            var url = $"{SearchUrl}?name={Uri.EscapeDataString(name)}&count=10&language=en&format=json";
            var all = ParseSearch(await http.GetStringAsync(url, ct));
            var hits = narrow is { Length: > 0 } ? Narrow(all, narrow) : all;
            return hits.Count > 0 ? GeoResult.Ok(hits) : GeoResult.Fail(WeatherProblem.NotFound, NotFoundText);
        }
        catch (WeatherNetworkException)
        {
            return GeoResult.Fail(WeatherProblem.Offline, OfflineText);
        }
    }

    /// <summary>Keeps the hits whose state, region or country matches what followed the comma ("TX", "Texas", "US", "Canada").</summary>
    public static IReadOnlyList<GeoPlace> Narrow(IReadOnlyList<GeoPlace> places, string narrow)
    {
        var n = narrow.Trim();
        var byAbbr = UsStates.FirstOrDefault(s => string.Equals(s.Abbr, n, StringComparison.OrdinalIgnoreCase));
        var byName = UsStates.FirstOrDefault(s => string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase));
        var abbr = byAbbr.Abbr ?? byName.Abbr;
        var full = byAbbr.Name ?? byName.Name ?? n;
        return places.Where(p =>
            string.Equals(p.Region, abbr, StringComparison.OrdinalIgnoreCase)
            || p.Region.Contains(full, StringComparison.OrdinalIgnoreCase)
            || string.Equals(p.CountryCode, n, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static string? AbbrOf(string region) => UsStates.FirstOrDefault(s => string.Equals(s.Name, region, StringComparison.OrdinalIgnoreCase)).Abbr;

    /// <summary>The places of a Zippopotam.us answer. An empty list when it is not one.</summary>
    public static IReadOnlyList<GeoPlace> ParseZip(string json, string zip)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("places", out var places) || places.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var country = root.TryGetProperty("country abbreviation", out var c) ? c.GetString() ?? "US" : "US";
            var list = new List<GeoPlace>();
            foreach (var p in places.EnumerateArray())
            {
                if (!double.TryParse(p.GetProperty("latitude").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                    || !double.TryParse(p.GetProperty("longitude").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
                {
                    continue;
                }

                var state = p.TryGetProperty("state abbreviation", out var sa) ? sa.GetString() ?? "" : "";
                list.Add(new GeoPlace(p.GetProperty("place name").GetString() ?? zip, state, country, lat, lon, zip));
            }

            return list.Take(1).ToList();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>The places of an Open-Meteo geocoding answer, in the order it gave them.</summary>
    public static IReadOnlyList<GeoPlace> ParseSearch(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<GeoPlace>();
            foreach (var r in results.EnumerateArray())
            {
                if (!r.TryGetProperty("latitude", out var lat) || !r.TryGetProperty("longitude", out var lon) || !r.TryGetProperty("name", out var name))
                {
                    continue;
                }

                var region = r.TryGetProperty("admin1", out var a1) ? a1.GetString() ?? "" : "";
                var cc = r.TryGetProperty("country_code", out var ccElement) ? ccElement.GetString() ?? "" : "";
                var abbr = cc == "US" ? AbbrOf(region) : null;
                list.Add(new GeoPlace(name.GetString() ?? "", abbr ?? region, cc.ToUpperInvariant(), lat.GetDouble(), lon.GetDouble()));
            }

            return list;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    public static readonly IReadOnlyList<(string Abbr, string Name)> UsStates =
    [
        ("AL", "Alabama"), ("AK", "Alaska"), ("AZ", "Arizona"), ("AR", "Arkansas"), ("CA", "California"), ("CO", "Colorado"), ("CT", "Connecticut"),
        ("DE", "Delaware"), ("DC", "District of Columbia"), ("FL", "Florida"), ("GA", "Georgia"), ("HI", "Hawaii"), ("ID", "Idaho"), ("IL", "Illinois"),
        ("IN", "Indiana"), ("IA", "Iowa"), ("KS", "Kansas"), ("KY", "Kentucky"), ("LA", "Louisiana"), ("ME", "Maine"), ("MD", "Maryland"),
        ("MA", "Massachusetts"), ("MI", "Michigan"), ("MN", "Minnesota"), ("MS", "Mississippi"), ("MO", "Missouri"), ("MT", "Montana"),
        ("NE", "Nebraska"), ("NV", "Nevada"), ("NH", "New Hampshire"), ("NJ", "New Jersey"), ("NM", "New Mexico"), ("NY", "New York"),
        ("NC", "North Carolina"), ("ND", "North Dakota"), ("OH", "Ohio"), ("OK", "Oklahoma"), ("OR", "Oregon"), ("PA", "Pennsylvania"),
        ("RI", "Rhode Island"), ("SC", "South Carolina"), ("SD", "South Dakota"), ("TN", "Tennessee"), ("TX", "Texas"), ("UT", "Utah"),
        ("VT", "Vermont"), ("VA", "Virginia"), ("WA", "Washington"), ("WV", "West Virginia"), ("WI", "Wisconsin"), ("WY", "Wyoming"), ("PR", "Puerto Rico"),
    ];
}
