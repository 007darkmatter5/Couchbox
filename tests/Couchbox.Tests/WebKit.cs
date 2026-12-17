using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;

namespace Couchbox.Tests;

/// <summary>Builds the web parts a test door shows (the Retro Games one, from the Retro Games app piece).</summary>
public static class WebKit
{
    public static IReadOnlyList<IWebPart> Parts(RomsFolderService roms, GamesPaths games, TidyJobs? tidy = null, StandardFolders? folders = null) =>
        [new RetroGamesWebPart(roms, () => tidy ?? throw new InvalidOperationException("this test door has no tidy-up"), new LeaveGameStore(games), folders is null ? null : () => folders)];
}
