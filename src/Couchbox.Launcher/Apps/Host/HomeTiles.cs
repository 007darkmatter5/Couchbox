using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps.Host;

/// <summary>
/// One Home tile an installed app supplies by itself (0.6.70; Steam's game tiles). The id is the app's own ("steam-game-620"); pressing the tile
/// opens the app's first screen (<see cref="AppId"/>) after <see cref="IHomeTileProvider.Opened"/> has told the app which tile it was.
/// </summary>
public sealed record AppHomeTile(string Id, string Name, string AppId, string? ArtUrl = null, bool Removable = false)
{
    private static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9-]{0,60}$", RegexOptions.CultureInvariant);

    public bool IsValid() => IdPattern.IsMatch(Id) && !string.IsNullOrWhiteSpace(Name) && !string.IsNullOrEmpty(AppId);
}

/// <summary>
/// A piece app registers one of these (<c>services.AddSingleton&lt;IHomeTileProvider&gt;</c>) to put tiles of its own on Home, at the end, where
/// they can be moved like any other tile. <see cref="Tiles"/> must be cheap (a cached list); the app refreshes it in the background and raises
/// <see cref="Changed"/>.
/// </summary>
public interface IHomeTileProvider
{
    IReadOnlyList<AppHomeTile> Tiles();

    event Action? Changed;

    /// <summary>The tile was pressed: called just before the app's screen opens.</summary>
    void Opened(string tileId);

    /// <summary>"Remove from Home" was chosen for a removable tile.</summary>
    void Remove(string tileId);
}
