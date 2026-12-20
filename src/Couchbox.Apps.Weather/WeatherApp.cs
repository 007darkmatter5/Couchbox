using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Apps.Weather;

/// <summary>
/// Weather, a Store app piece: forecast, hourly / 7-day, alerts and a live radar loop, with no account and no key. It never appears anywhere until it is installed.
/// Its settings are saved in APPS/weather/config.json and shown in the app itself (behind the PIN) and on the computer web page.
/// </summary>
public sealed class WeatherApp : ICouchboxApp
{
    public string Id => WeatherServices.AppId;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(sp => new WeatherServices(sp.GetRequiredService<AppsPaths>().AppsDir, new WeatherHttp()));
        services.AddSingleton(sp => sp.GetRequiredService<WeatherServices>().Tiles);
        services.AddSingleton<IAppEndpoints, WeatherEndpoints>();
        services.AddSingleton<IWebPart>(sp => new WeatherWebPart(sp.GetRequiredService<WeatherServices>(), sp.GetRequiredService<AppsPaths>()));
    }
}
