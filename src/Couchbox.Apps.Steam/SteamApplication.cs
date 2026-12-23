using Couchbox.Launcher.Apps.Host;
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
    }
}
