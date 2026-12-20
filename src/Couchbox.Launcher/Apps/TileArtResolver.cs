using System.Globalization;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// What a Home tile shows (0.6.41). <see cref="ImageUrl"/> is a bundled picture (the four built-in tiles); otherwise the tile is
/// drawn inline from <see cref="Accent"/> and <see cref="Icon"/> (an icon name from <see cref="TileArtResolver.IconNames"/>, or
/// <see cref="TileArtResolver.GenericIcon"/>). Pure data: nothing is fetched or drawn here.
/// </summary>
public sealed record TileArtSpec(string? ImageUrl, string Accent, string Icon);

/// <summary>
/// Picks the art of a tile id: the bundled /img/tiles/&lt;id&gt;.svg of a built-in tile, else the catalog app's "tile" hints, else a generic
/// tile whose colour comes from a hash of the id (so different apps differ and the same app always looks the same).
/// </summary>
public static class TileArtResolver
{
    public const string GenericIcon = "apps";

    /// <summary>The ids that ship a picture in wwwroot/img/tiles.</summary>
    public static readonly IReadOnlyList<string> BuiltInIds = ["store", "plex", "games", "settings"];

    /// <summary>The icons a catalog "tile" may name. Each one is drawn inline by TileArt.razor.</summary>
    public static readonly IReadOnlyList<string> IconNames =
        ["play", "film", "gamepad", "music", "photo", "home", "globe", "folder", "star", "bolt", "cloud"];

    private static readonly Regex AccentPattern = new("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant);

    // Calm blue and slate accents for the generic fallback.
    private static readonly string[] FallbackAccents = ["#3f6fb5", "#4a7f9c", "#5a6fa8", "#3d8591", "#667a9e", "#4b6a8f", "#6a73b0", "#3f7a7a"];

    public static bool IsAccent(string? value) => value is not null && AccentPattern.IsMatch(value);

    public static bool IsIcon(string? value) => value is not null && IconNames.Contains(value);

    /// <summary>Keeps the valid parts of a tile hint (accent lower-cased); null when nothing valid is left.</summary>
    public static CatalogTile? CleanTile(CatalogTile? tile)
    {
        if (tile is null)
        {
            return null;
        }

        var accent = IsAccent(tile.Accent) ? tile.Accent!.ToLowerInvariant() : null;
        var icon = IsIcon(tile.Icon) ? tile.Icon : null;
        return accent is null && icon is null ? null : new CatalogTile(accent, icon);
    }

    public static TileArtSpec Resolve(string id, CatalogApp? app = null)
    {
        if (BuiltInIds.Contains(id))
        {
            return new TileArtSpec($"/img/tiles/{id}.svg", string.Empty, string.Empty);
        }

        var tile = CleanTile(app?.Tile);
        var accent = tile?.Accent ?? FallbackAccents[(int)(Hash(id) % (uint)FallbackAccents.Length)];
        return new TileArtSpec(null, accent, tile?.Icon ?? GenericIcon);
    }

    /// <summary>FNV-1a over the id's UTF-8 bytes: stable across runs and machines (string.GetHashCode is not).</summary>
    public static uint Hash(string id)
    {
        var h = 2166136261u;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(id))
        {
            h = (h ^ b) * 16777619u;
        }

        return h;
    }

    /// <summary>Mixes a "#rrggbb" colour toward white (amount &gt; 0) or black (amount &lt; 0), 0..1.</summary>
    public static string Shade(string accent, double amount)
    {
        var rgb = new double[3];
        for (var i = 0; i < 3; i++)
        {
            rgb[i] = int.Parse(accent.AsSpan(1 + (i * 2), 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            rgb[i] = amount >= 0 ? rgb[i] + ((255 - rgb[i]) * amount) : rgb[i] * (1 + amount);
        }

        return string.Create(CultureInfo.InvariantCulture, $"#{(int)Math.Round(rgb[0]):x2}{(int)Math.Round(rgb[1]):x2}{(int)Math.Round(rgb[2]):x2}");
    }
}
