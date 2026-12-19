using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Folders;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Recomps, as a Store app piece (0.6.55): the recomps folder, the library grid, and the engine that plays a recomp through RecompLauncher.
/// The program itself (RecompLauncher, an AppImage's files) is named in app.json "emulators" and installed by Couchbox's helper with this piece.
/// It never reads or changes the Retro Games ROMs folder.
/// </summary>
public sealed class RecompsApp : ICouchboxApp
{
    public string Id => "recomps";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(sp => new RecompsFolderStore(sp.GetRequiredService<AppsPaths>()));
        services.AddSingleton(sp => new RecompsFolderService(
            sp.GetRequiredService<IFolderClient>(), FolderPaths.Default, sp.GetRequiredService<RecompsFolderStore>(), sp.GetRequiredService<AppsPaths>()));
        services.AddSingleton(sp =>
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Couchbox/" + sp.GetRequiredService<Couchbox.Launcher.Updates.UpdateService>().CurrentVersion);
            return new RecompsCatalog(sp.GetRequiredService<AppsPaths>(), http);
        });
        services.AddSingleton(sp => new RecompsLibrary(sp.GetRequiredService<RecompsFolderService>(), sp.GetRequiredService<RecompsCatalog>()));
        services.AddSingleton(sp => new RecompsInterfaceStore(sp.GetRequiredService<AppsPaths>()));
        services.AddSingleton<IGameEngine>(sp => new RecompsEngine(sp.GetRequiredService<AppsPaths>()));
        services.AddSingleton<IGameEngine>(sp => new RecompsBigPictureEngine(sp.GetRequiredService<RecompsLibrary>()));
        services.AddSingleton<IAppEndpoints, RecompsArtEndpoints>();
    }
}
