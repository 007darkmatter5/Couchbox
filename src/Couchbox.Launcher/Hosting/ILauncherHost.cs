using Couchbox.Launcher.Games;
using Couchbox.Launcher.Settings;

namespace Couchbox.Launcher.Hosting;

public interface ILauncherHost
{
    Task<string> VersionAsync();

    Task<string> LauncherModeAsync();

    Task SetLauncherModeAsync(string mode);

    Task<string> ThemeAsync();

    Task SetThemeAsync(string id);

    Task<string> TimeZoneAsync();

    Task SetTimeZoneAsync(string iana);

    Task<string> OpenPlexAsync();

    Task<string> OpenPlexWebAsync();

    Task InstallPlexAsync();

    Task<(string State, string Message)> PlexInstallStatusAsync();

    Task<string> DiagnosticsAsync(bool refresh);

    Task<UpdateBody?> UpdateStatusAsync();

    Task<(string? Available, string Message)> CheckUpdateAsync();

    Task StartUpdateAsync();

    Task RebootAsync();

    Task HomeAsync();

    /// <summary>True once after RetroArch was closed, so the grid can show a new save.</summary>
    Task<bool> TakePlayReturnAsync();

    /// <summary>
    /// Actions from the input host. Null means this host does not supply them.
    /// </summary>
    Task<IReadOnlyList<string>?> DrainActionsAsync();

    Task<GamesPage> GamesAsync();

    Task<IReadOnlyList<DiscoveredServer>> DiscoverServersAsync();

    Task<ShareListing> ListSharesAsync(DiscoveredServer server, string? user, string? password, bool guest);

    Task<FolderListing> ListFoldersAsync(DiscoveredServer server, string share, string? relative, string? user, string? password, bool guest);

    Task<LibraryInfo> LibraryAsync();

    Task<string> SaveLibraryAsync(string unc, string? username, string? password, bool guest);

    Task<string> RescanAsync();

    Task<bool> ScreenScraperSavedAsync();

    /// <summary>Empty when the credentials were saved or cleared. Otherwise the sentence to show.</summary>
    Task<string> SaveScreenScraperAsync(string devId, string devPassword, string user, string userPassword, bool clear);

    Task<bool> HasPinAsync();

    /// <summary>Empty when the PIN is right or was just chosen. Otherwise the sentence to show.</summary>
    Task<string> UnlockPinAsync(string pin);

    Task SetFavoriteAsync(string id, bool favorite);

    /// <summary>Empty when RetroArch started. Otherwise the sentence to show.</summary>
    Task<string> PlayAsync(string id, bool resume);

    /// <summary>Empty on the PC image. rpi4 on the Pi 4 image.</summary>
    Task<string> BoardAsync();

    /// <summary>The USB disk to install onto, or null when this boot should show the tiles.</summary>
    Task<string?> UsbInstallOfferAsync();

    /// <summary>Empty when the copy was started. Otherwise the sentence to show.</summary>
    Task<string> InstallUsbAsync();
}
