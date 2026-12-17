using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Apps;

/// <summary>Which network folders are Games folders and which answer. Shared: the ROMs folder service and the pictures folder use it too.</summary>
public static class GamesFolders
{
    /// <summary>
    /// The Games shortcut in Network folders stores "ROMs" as what the folder is used for; "games" is
    /// accepted too, so a folder marked either way is found.
    /// </summary>
    public static bool IsGamesFolder(FolderItem item) =>
        string.Equals(item.UsedFor?.Trim(), "games", StringComparison.OrdinalIgnoreCase)
        || string.Equals(item.UsedFor?.Trim(), "roms", StringComparison.OrdinalIgnoreCase);

    public static bool Reachable(FolderItem item) =>
        item.State is not (FolderState.Offline or FolderState.WrongPassword or FolderState.AccessDenied);
}
