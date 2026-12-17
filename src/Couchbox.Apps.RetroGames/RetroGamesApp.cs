using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Retro Games, as a separate app piece: its TV screens, its computer web pages (the Games library, the ROMs folder, "Leave a game"),
/// game identify and tidy-up, and the systems tidy-up knows. the game runner (RetroArch), the library scan, box art, controller maps and the systems list (0.6.50). Couchbox keeps the shared session that starts a full-screen program and ends it.
/// </summary>
public sealed class RetroGamesApp : ICouchboxApp
{
    public string Id => "games";

    public void ConfigureServices(IServiceCollection services)
    {
        // The game runner, the library scan, box art, controller maps and the systems list (0.6.50, shared app API 3): the packs say which systems
        // this Retro Games plays and how, and everything below is built from them.
        var packs = GameSystemPacks.All;
        ControllerPads.Register(packs.SelectMany(p => p.Pads));
        services.AddSingleton(new RetroGamesSystems(packs));
        services.AddSingleton<ISystemNeedsSource>(sp => new RetroGamesNeeds(sp.GetRequiredService<RetroGamesSystems>()));
        services.AddSingleton(sp => new GamesViewStore(sp.GetRequiredService<GamesPaths>()));
        services.AddSingleton(sp => new ControllerMapStore(sp.GetRequiredService<GamesPaths>()));
        services.AddSingleton<IControllerSource>(sp => new ControllerSource(sp.GetRequiredService<GamesPaths>(), sp.GetRequiredService<AppsPaths>()));
        services.AddSingleton(sp => new N64PlanSource(
            sp.GetRequiredService<GamesPaths>(),
            sp.GetRequiredService<AppsPaths>(),
            sp.GetRequiredService<Couchbox.Launcher.Hardware.HardwareService>(),
            () => sp.GetRequiredService<Couchbox.Launcher.Hardware.SystemNeedsLoader>().Load(),
            () => sp.GetRequiredService<RetroGamesSystems>().Systems));
        // One engine per pack. The shared game session picks the first that plays a game's system.
        foreach (var pack in packs)
        {
            services.AddSingleton<IGameEngine>(sp => pack.CreateEngine(new PackContext(sp, sp.GetRequiredService<GamesPaths>(), sp.GetRequiredService<AppsPaths>(), sp.GetRequiredService<ControllerMapStore>())));
        }

        services.AddSingleton(sp =>
        {
            var systems = sp.GetRequiredService<RetroGamesSystems>();
            var engines = sp.GetServices<IGameEngine>().ToList();
            var apps = sp.GetRequiredService<AppsPaths>();
            return new GameLibrary(
                sp.GetRequiredService<IFolderClient>(),
                FolderPaths.Default,
                sp.GetRequiredService<GamesPaths>(),
                () => systems.Systems,
                arcade: () => systems.Arcade,
                apps: apps,
                runnable: system => engines.Any(e => e.IsInstalled(system)));
        });
        services.AddSingleton<IGameSystemSource>(sp => sp.GetRequiredService<GameLibrary>());
        services.AddSingleton(sp =>
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Couchbox/" + sp.GetRequiredService<Couchbox.Launcher.Updates.UpdateService>().CurrentVersion);
            return new GameArtResolver(sp.GetRequiredService<GamesPaths>(), sp.GetRequiredService<ScreenScraperLoginStore>(), http);
        });
        services.AddSingleton<IGameLoadingArt>(sp => sp.GetRequiredService<GameArtResolver>());
        services.AddSingleton<IAppEndpoints, GameArtEndpoints>();
        // Retro Games > Settings > Test game sound: the chime through the same sandbox and device as a game (the stderr is kept for its reason).
        services.AddSingleton(sp => new GameSoundTest(
            new FlatpakGameRunner(keepErrors: true),
            sp.GetRequiredService<GamesPaths>(),
            sp.GetRequiredService<AppsPaths>(),
            () => sp.GetRequiredService<GamePlayer>().IsPlaying,
            sp.GetRequiredService<Couchbox.Launcher.Diagnostics.SoundPaths>()));
        services.AddSingleton<ITidyRootSource>(sp => new NetworkTidyRoots(
            sp.GetRequiredService<IFolderClient>(), FolderPaths.Default, sp.GetRequiredService<RomsFolderStore>(), sp.GetRequiredService<GamesPaths>()));
        // Import and Needs attention are made inside the ROMs folder when it is saved and, for a setup from before, when Retro Games starts.
        services.AddSingleton(sp => new StandardFolders(sp.GetRequiredService<ITidyRootSource>()));
        services.AddSingleton<Microsoft.Extensions.Hosting.IHostedService>(sp => new StandardFoldersStartup(sp.GetRequiredService<StandardFolders>()));
        services.AddSingleton(sp =>
        {
            var tidy = new GameTidyService(
                sp.GetRequiredService<ITidyRootSource>(),
                sp.GetRequiredService<GamesPaths>(),
                sp.GetRequiredService<AppsPaths>(),
                // Tidy-up knows the systems that have a game list: NES, SNES, Nintendo 64 and GameCube (arcade is handled by its own set list).
                () => sp.GetRequiredService<RetroGamesSystems>().Systems.Where(s => GameLists.For(s.Id) is not null).ToList(),
                sp.GetRequiredService<TidyGate>(),
                () => sp.GetRequiredService<GamePlayer>().IsPlaying,
                sp.GetRequiredService<Couchbox.Launcher.Updates.UpdateService>().CurrentVersion.ToString(),
                arcade: () => sp.GetRequiredService<RetroGamesSystems>().Arcade);
            // The grid puts its highlight back on the last game played; when a tidy-up moves it, the highlight follows.
            tidy.PathsMoved += moves => sp.GetRequiredService<GamePlayer>().Remap(moves);
            return tidy;
        });
        services.AddSingleton(sp => new TidyJobs(sp.GetRequiredService<GameTidyService>()));
        services.AddSingleton<IWebPart>(sp => new RetroGamesWebPart(
            sp.GetRequiredService<RomsFolderService>(), () => sp.GetRequiredService<TidyJobs>(), sp.GetRequiredService<LeaveGameStore>()));
    }
}
