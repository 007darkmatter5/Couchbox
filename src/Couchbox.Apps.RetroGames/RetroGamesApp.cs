using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Retro Games, as a separate app piece: its TV screens, its computer web pages (the Games library, the ROMs folder, "Leave a game"),
/// game identify and tidy-up, and the systems tidy-up knows. Couchbox keeps the game runner and the library files.
/// </summary>
public sealed class RetroGamesApp : ICouchboxApp
{
    public string Id => "games";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ITidyRootSource>(sp => new NetworkTidyRoots(
            sp.GetRequiredService<IFolderClient>(), FolderPaths.Default, sp.GetRequiredService<RomsFolderStore>(), sp.GetRequiredService<GamesPaths>()));
        services.AddSingleton(sp =>
        {
            var tidy = new GameTidyService(
                sp.GetRequiredService<ITidyRootSource>(),
                sp.GetRequiredService<GamesPaths>(),
                sp.GetRequiredService<AppsPaths>(),
                // Tidy-up knows NES, SNES and arcade by content; a Nintendo 64 game is left exactly where it is.
                () => (sp.GetRequiredService<ICatalogSource>().Catalog.Find(AppsCore.GamesId)?.GameSystems ?? []).Where(s => GameLists.For(s.Id) is not null).ToList(),
                sp.GetRequiredService<TidyGate>(),
                () => sp.GetRequiredService<GamePlayer>().IsPlaying,
                sp.GetRequiredService<Couchbox.Launcher.Updates.UpdateService>().CurrentVersion.ToString(),
                arcade: () => sp.GetRequiredService<ICatalogSource>().Catalog.Find(AppsCore.GamesId)?.ArcadeSystem);
            // The grid puts its highlight back on the last game played; when a tidy-up moves it, the highlight follows.
            tidy.PathsMoved += moves => sp.GetRequiredService<GamePlayer>().Remap(moves);
            return tidy;
        });
        services.AddSingleton(sp => new TidyJobs(sp.GetRequiredService<GameTidyService>()));
        services.AddSingleton<IWebPart>(sp => new RetroGamesWebPart(
            sp.GetRequiredService<RomsFolderService>(), () => sp.GetRequiredService<TidyJobs>(), sp.GetRequiredService<LeaveGameStore>()));
    }
}
