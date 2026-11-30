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
    bool CanResume = false)
{
    public bool Playable => Block is null;
}
