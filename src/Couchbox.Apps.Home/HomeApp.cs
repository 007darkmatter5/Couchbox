using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Couchbox.Apps.Home;

/// <summary>
/// Home, a Store app piece: a TV dashboard for Home Assistant (lights, climate, cameras, scenes, locks and alarm) and a doorbell pop-up. It never appears anywhere until it is installed.
/// The address and token are typed on the computer web page and saved in APPS/home/keep; the launcher keeps one connection and the TV page never sees the token.
/// </summary>
public sealed class HomeApp : ICouchboxApp
{
    public string Id => HomeServices.AppId;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var paths = sp.GetRequiredService<AppsPaths>();
            return new HomeServices(paths.AppsDir, new WebSocketTransportFactory(), sp.GetRequiredService<PieceNotifications>(), () => InstalledStore.IsInstalled(paths, HomeServices.AppId));
        });
        services.AddSingleton(sp => sp.GetRequiredService<HomeServices>().Cameras);
        services.AddSingleton<IAppEndpoints, HomeEndpoints>();
        services.AddSingleton<IPieceRemoveChoice>(sp => sp.GetRequiredService<HomeServices>().RemoveChoice);
        services.AddSingleton<IWebPart>(sp => new HomeWebPart(sp.GetRequiredService<HomeServices>(), sp.GetRequiredService<AppsPaths>()));
        services.AddHostedService<HomeConnectionService>();
    }
}

/// <summary>Starts the one connection to Home Assistant when the launcher starts, and closes it when it stops.</summary>
public sealed class HomeConnectionService(HomeServices home) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        home.Client.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        home.Dispose();
        return Task.CompletedTask;
    }
}
