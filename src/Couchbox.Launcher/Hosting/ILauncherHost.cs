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

    /// <summary>
    /// Actions from the input host. Null means this host does not supply them.
    /// </summary>
    Task<IReadOnlyList<string>?> DrainActionsAsync();

    Task<IReadOnlyList<GameTile>> GamesAsync();

    Task SetFavoriteAsync(string id, bool favorite);

    /// <summary>Empty when RetroArch started. Otherwise the sentence to show.</summary>
    Task<string> PlayAsync(string id, bool resume);
}
