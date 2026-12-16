using Couchbox.Launcher.Apps.Host;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Launcher.Apps;

/// <summary>Retro Games, as a separate app piece (its screens and what only they use). Couchbox keeps the game runner and the library files.</summary>
public sealed class RetroGamesApp : ICouchboxApp
{
    public string Id => "games";

    public void ConfigureServices(IServiceCollection services)
    {
    }
}
