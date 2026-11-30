namespace Couchbox.Launcher.Games;

public sealed record GameTile(
    string Id,
    string SystemId,
    string SystemName,
    string Title,
    int? Year,
    int? Players,
    bool Favorite,
    bool BiosNeeded,
    bool Slow,
    bool OnBox,
    string? LastPlayed,
    string? Block = null,
    bool CanResume = false,
    string? ArtUrl = null,
    string? Genre = null,
    string? Rating = null)
{
    public bool Playable => Block is null;
}

public sealed record GamesPage(IReadOnlyList<GameTile> Games, string ShelfLine, bool NeedsSetup = false);

public sealed record LibraryInfo(string Path, bool CredentialsSaved, bool Guest = false);
