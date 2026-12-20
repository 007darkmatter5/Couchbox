using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Weather;

public enum RadarZoom
{
    Local,
    Metro,
    Regional,
}

public sealed record WeatherConfig(UnitSystem Units, RadarZoom Zoom, string? DefaultId, IReadOnlyList<SavedLocation> Locations)
{
    public const int MaxLocations = 8;

    public static WeatherConfig Empty { get; } = new(UnitSystem.Imperial, RadarZoom.Metro, null, []);

    /// <summary>The place Weather opens on: the default one when it is still saved, else the first.</summary>
    public SavedLocation? Home => Locations.FirstOrDefault(l => l.Id == DefaultId) ?? Locations.FirstOrDefault();
}

/// <summary>What happened when a place was added.</summary>
public enum AddOutcome
{
    Added,
    AlreadySaved,
    Full,
    NotSaved,
}

/// <summary>
/// Weather's settings, saved as config.json in the app's own folder (APPS/weather). It is read and written through a temp file and a rename, so a power cut
/// never leaves half a file, and a missing or damaged file just means "no places yet". Only Weather's own pages change it (behind the PIN).
/// </summary>
public sealed class WeatherConfigStore
{
    public const string FileName = "config.json";

    private readonly object _gate = new();
    private readonly string _file;
    private WeatherConfig? _cached;
    private DateTime _cachedStamp;

    public WeatherConfigStore(string dir) => _file = Path.Combine(dir, FileName);

    public string File => _file;

    public event Action? Changed;

    public WeatherConfig Load()
    {
        lock (_gate)
        {
            var stamp = System.IO.File.Exists(_file) ? System.IO.File.GetLastWriteTimeUtc(_file) : DateTime.MinValue;
            if (_cached is not null && stamp == _cachedStamp)
            {
                return _cached;
            }

            _cached = Read(_file);
            _cachedStamp = stamp;
            return _cached;
        }
    }

    public static WeatherConfig Read(string file)
    {
        try
        {
            if (JsonNode.Parse(System.IO.File.ReadAllText(file)) is not JsonObject root)
            {
                return WeatherConfig.Empty;
            }

            var units = string.Equals(root["units"]?.GetValue<string>(), "metric", StringComparison.OrdinalIgnoreCase) ? UnitSystem.Metric : UnitSystem.Imperial;
            var zoom = (root["radarZoom"]?.GetValue<string>() ?? "metro").ToLowerInvariant() switch
            {
                "local" => RadarZoom.Local,
                "regional" => RadarZoom.Regional,
                _ => RadarZoom.Metro,
            };
            var places = new List<SavedLocation>();
            if (root["locations"] is JsonArray array)
            {
                foreach (var node in array.OfType<JsonObject>())
                {
                    var lat = node["lat"]?.GetValue<double>();
                    var lon = node["lon"]?.GetValue<double>();
                    var name = node["name"]?.GetValue<string>();
                    if (lat is null || lon is null || string.IsNullOrWhiteSpace(name) || lat is < -90 or > 90 || lon is < -180 or > 180)
                    {
                        continue;
                    }

                    var id = SavedLocation.MakeId(lat.Value, lon.Value);
                    if (places.Any(p => p.Id == id) || places.Count >= WeatherConfig.MaxLocations)
                    {
                        continue;
                    }

                    places.Add(new SavedLocation(id, Trim(name!, 60), Trim(node["region"]?.GetValue<string>() ?? "", 40), Trim(node["country"]?.GetValue<string>() ?? "", 3).ToUpperInvariant(), lat.Value, lon.Value, node["zip"]?.GetValue<string>()));
                }
            }

            var def = root["default"]?.GetValue<string>();
            return new WeatherConfig(units, zoom, places.Any(p => p.Id == def) ? def : places.FirstOrDefault()?.Id, places);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or NotSupportedException)
        {
            return WeatherConfig.Empty;
        }
    }

    private static string Trim(string s, int max) => s.Length <= max ? s.Trim() : s[..max].Trim();

    /// <summary>Saves through a temp file and a rename. False when it could not be saved.</summary>
    public bool Save(WeatherConfig config)
    {
        var temp = _file + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var root = new JsonObject
            {
                ["version"] = 1,
                ["units"] = config.Units == UnitSystem.Metric ? "metric" : "imperial",
                ["radarZoom"] = config.Zoom.ToString().ToLowerInvariant(),
                ["default"] = config.DefaultId,
                ["locations"] = new JsonArray(config.Locations.Select(l =>
                {
                    var place = new JsonObject
                    {
                        ["name"] = l.Name,
                        ["region"] = l.Region,
                        ["country"] = l.CountryCode,
                        ["lat"] = l.Lat,
                        ["lon"] = l.Lon,
                    };
                    if (l.PostCode is { Length: > 0 })
                    {
                        place["zip"] = l.PostCode;
                    }

                    return (JsonNode)place;
                }).ToArray()),
            };
            lock (_gate)
            {
                System.IO.File.WriteAllText(temp, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                System.IO.File.Move(temp, _file, overwrite: true);
                _cached = null;
            }

            Changed?.Invoke();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                System.IO.File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }
    }

    public AddOutcome Add(SavedLocation place, bool makeDefault = false)
    {
        var cfg = Load();
        if (cfg.Locations.Any(l => l.Id == place.Id))
        {
            return AddOutcome.AlreadySaved;
        }

        if (cfg.Locations.Count >= WeatherConfig.MaxLocations)
        {
            return AddOutcome.Full;
        }

        var list = cfg.Locations.Append(place).ToList();
        var def = makeDefault || cfg.DefaultId is null || cfg.Locations.Count == 0 ? place.Id : cfg.DefaultId;
        return Save(cfg with { Locations = list, DefaultId = def }) ? AddOutcome.Added : AddOutcome.NotSaved;
    }

    public bool Remove(string id)
    {
        var cfg = Load();
        var list = cfg.Locations.Where(l => l.Id != id).ToList();
        if (list.Count == cfg.Locations.Count)
        {
            return false;
        }

        var def = cfg.DefaultId == id ? list.FirstOrDefault()?.Id : cfg.DefaultId;
        return Save(cfg with { Locations = list, DefaultId = def });
    }

    public bool SetDefault(string id)
    {
        var cfg = Load();
        return cfg.Locations.Any(l => l.Id == id) && Save(cfg with { DefaultId = id });
    }

    /// <summary>Moves a place one step up (-1) or down (+1) in the list.</summary>
    public bool Move(string id, int step)
    {
        var cfg = Load();
        var list = cfg.Locations.ToList();
        var at = list.FindIndex(l => l.Id == id);
        var to = at + step;
        if (at < 0 || to < 0 || to >= list.Count)
        {
            return false;
        }

        (list[at], list[to]) = (list[to], list[at]);
        return Save(cfg with { Locations = list });
    }

    public bool SetUnits(UnitSystem units) => Save(Load() with { Units = units });

    public bool SetZoom(RadarZoom zoom) => Save(Load() with { Zoom = zoom });
}
