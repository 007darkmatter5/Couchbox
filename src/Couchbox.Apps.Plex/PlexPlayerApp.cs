using Couchbox.Launcher.Apps.Host;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Launcher.Apps;

/// <summary>Plex Player, as a separate app piece (its screens). Couchbox keeps the code that starts Plex.</summary>
public sealed class PlexPlayerApp : ICouchboxApp
{
    public string Id => "plex";

    public void ConfigureServices(IServiceCollection services)
    {
    }
}
