using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Web;
using Microsoft.Extensions.DependencyInjection;

namespace Couchbox.Apps.Media;

/// <summary>
/// Media, a Store app piece: what is coming, downloading, newly added and missing in Radarr, Sonarr, Lidarr, SABnzbd and qBittorrent (read only), and Seerr to find and request movies and shows.
/// It never appears anywhere until it is installed. Addresses and keys are typed on the computer web page and saved in APPS/media/keep; the launcher makes every call and the TV page never sees a key.
/// </summary>
public sealed class MediaApp : ICouchboxApp
{
    public string Id => MediaHost.AppId;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var paths = sp.GetRequiredService<AppsPaths>();
            return new MediaHost(paths.AppsDir, () => InstalledStore.IsInstalled(paths, MediaHost.AppId));
        });
        services.AddSingleton(sp => sp.GetRequiredService<MediaHost>().Hub);
        services.AddSingleton<IAppEndpoints, MediaEndpoints>();
        services.AddSingleton<IPieceRemoveChoice>(sp => sp.GetRequiredService<MediaHost>().RemoveChoice);
        services.AddSingleton<IWebPart>(sp => new MediaWebPart(sp.GetRequiredService<MediaHost>().Hub, sp.GetRequiredService<AppsPaths>()));
    }
}

/// <summary>Everything Media's pages and web page share: the saved files, the clients and the poster cache.</summary>
public sealed class MediaHost
{
    public const string AppId = "media";

    public MediaHost(string appsDir, Func<bool>? installed = null, TimeProvider? time = null, Func<MediaService, HttpMessageHandler?>? handlers = null)
    {
        Dir = Path.Combine(appsDir, AppId);
        Files = new MediaFiles(Dir);
        Hub = new MediaHub(Files, installed, time, handlers, Path.Combine(Dir, "cache", "posters"));
        RemoveChoice = new MediaRemoveChoice(this);
    }

    public string Dir { get; }

    public MediaFiles Files { get; }

    public MediaHub Hub { get; }

    public MediaRemoveChoice RemoveChoice { get; }
}

/// <summary>The question the Store asks on Remove: keep the saved connections for a reinstall, or forget them. The removal itself deletes the app; the connections live in APPS/media/keep, which it leaves alone.</summary>
public sealed class MediaRemoveChoice(MediaHost media) : IPieceRemoveChoice
{
    public string AppId => MediaHost.AppId;

    public string Question => "Media can keep the addresses, keys and logins you saved, so adding it again connects right away. Forget them too?";

    public string KeepLabel => "Remove, keep connections";

    public string ForgetLabel => "Remove and forget connections";

    public void Forget() => media.Files.ForgetAll();
}

/// <summary>The launcher's own addresses for posters (loopback only; the TV browser is the only client). Only posters of items Media listed are served.</summary>
public sealed class MediaEndpoints(MediaHost media) : IAppEndpoints
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/media-data/poster/{id}", async (HttpContext ctx, string id) =>
        {
            var poster = await media.Hub.Posters.GetAsync(id, ctx.RequestAborted);
            if (poster is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            ctx.Response.ContentType = poster.Value.Type;
            ctx.Response.Headers.CacheControl = "private, max-age=3600";
            await ctx.Response.Body.WriteAsync(poster.Value.Bytes, ctx.RequestAborted);
        });
    }
}
