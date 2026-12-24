using System.Text.Json;

namespace Couchbox.Launcher.HomeTiles;

/// <summary>Where the saved Home tile order lives. On the data partition, so it survives reboots and A/B updates.</summary>
public sealed class HomeOrderPaths
{
    public string Directory { get; init; } = "/var/lib/couchbox/home";

    public string File => Path.Combine(Directory, "home-order.json");

    public static HomeOrderPaths Default => new();
}

/// <summary>Loads and saves the Home tile order (home-order.json). Never throws: a missing or unreadable file is "no saved order".</summary>
public sealed class HomeOrderStore(HomeOrderPaths paths)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public IReadOnlyList<string> Load()
    {
        try
        {
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(paths.File));
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("tiles", out var tiles)
                || tiles.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return tiles.EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(e.GetString()))
                .Select(e => e.GetString()!)
                .ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public void Save(IReadOnlyList<string> tiles)
    {
        try
        {
            System.IO.Directory.CreateDirectory(paths.Directory);
            var temp = paths.File + ".tmp";
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(new { tiles }, Json));
            System.IO.File.Move(temp, paths.File, overwrite: true);
        }
        catch (Exception)
        {
            Console.WriteLine("couchbox-launcher: could not save the Home tile order; keeping it until restart");
        }
    }
}
