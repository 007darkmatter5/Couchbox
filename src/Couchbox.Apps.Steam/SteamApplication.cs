using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Apps.Steam;

/// <summary>
/// Steam, a PC-only Store app: the Steam tile, the first-time sign-in tip and Steam's own settings behind the PIN. Couchbox itself keeps the code
/// that starts, hides and stops Steam (<c>SteamPlayer</c>) and the PC image keeps the sound, controller and library mount Steam needs.
/// </summary>
public sealed class SteamApplication : ICouchboxApp
{
    public string Id => "steam";

    public void ConfigureServices(IServiceCollection services)
    {
        // Steam 1.1 (needs Couchbox 0.6.70): a Home tile for every installed game, Steam's own cover picture for it, and "Show on Home" in Steam's settings.
        services.AddSingleton(sp => new SteamGameTiles(
            sp.GetRequiredService<AppsPaths>(), sp.GetRequiredService<SteamPrefs>(), sp.GetRequiredService<SteamPlayer>(), every: SteamGameTiles.DefaultEvery));
        services.AddSingleton<IHomeTileProvider>(sp => sp.GetRequiredService<SteamGameTiles>());
        services.AddSingleton<IAppEndpoints>(sp => new SteamArtEndpoint(sp.GetRequiredService<AppsPaths>()));
    }
}
