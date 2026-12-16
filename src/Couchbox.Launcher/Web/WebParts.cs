using System.Net;
using System.Text;
using Couchbox.Launcher.Apps.Host;

namespace Couchbox.Launcher.Web;

/// <summary>Where a part's Settings tile goes: right after the tile with this id.</summary>
public sealed record WebTilePlace(WebTile Tile, string After);

/// <summary>The page frame (header, Back to Settings link, notes) every web page is shown in.</summary>
public delegate Task WebShow(HttpContext ctx, string title, string active, string body, int status = 200, string? extraHead = null);

/// <summary>What the web page gives an app's web part to work with: sign-in and the page frame stay with Couchbox (shared app API 2).</summary>
public sealed class WebPartHost(Func<HttpContext, string> csrf, WebShow show, Action<HttpContext, string, bool> flash)
{
    /// <summary>The hidden anti-forgery field every form needs.</summary>
    public string Csrf(HttpContext ctx) => csrf(ctx);

    public Task Show(HttpContext ctx, string title, string active, string body, int status = 200, string? extraHead = null) =>
        show(ctx, title, active, body, status, extraHead);

    /// <summary>A line to show once on this person's next page.</summary>
    public void Flash(HttpContext ctx, string text, bool error = false) => flash(ctx, text, error);

    public static void SeeOther(HttpContext ctx, string target)
    {
        ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
        ctx.Response.Headers.Location = target;
    }
}

/// <summary>
/// The part of the computer web page that belongs to one app (0.6.48): its Settings tiles, its pages and its forms. It comes from the app
/// piece in use (the newer of the built-in and the installed copy that fits this Couchbox), so a new app version can change those pages
/// without a Couchbox update. Couchbox shows it only while the app is installed; sign-in, the PIN gate and the page frame stay in Couchbox.
/// An app piece registers one of these in its services; a piece without one has no web pages.
/// </summary>
public interface IWebPart
{
    string AppId { get; }

    /// <summary>The app's name as shown to the family ("Retro Games").</summary>
    string Name { get; }

    /// <summary>True while the app is installed. When false its tiles are gone and its addresses show the "not installed" page.</summary>
    bool Available { get; }

    /// <summary>The address prefixes this part owns ("/games" covers "/games/roms").</summary>
    IReadOnlyList<string> Routes { get; }

    IReadOnlyList<WebTilePlace> Tiles { get; }

    /// <summary>The page to send a person back to when a form of this part has expired, or null when the path is not this part's.</summary>
    string? PageForPost(string path);

    /// <summary>Extra sections for the Controllers page (the app's own controller settings), or null.</summary>
    string? ControllersSection(string csrf) => null;

    /// <summary>Adds the part's pages and forms. Only reached when the person is signed in; every POST has already passed the anti-forgery check.</summary>
    void Map(WebApplication app, WebShared shared, WebPartHost host);
}

/// <summary>An app whose web pages are not there right now (its piece needs a Couchbox update, would not start, or has no web pages): its addresses say so.</summary>
public sealed record WebAbsent(string AppId, string Name, IReadOnlyList<string> Routes, string Why);

/// <summary>The one place that decides what the web page shows for apps.</summary>
public static class WebParts
{
    /// <summary>
    /// Addresses people may have saved from before an app's web pages came with the app (0.6.47 and earlier). They stay friendly
    /// when the app piece in use has no web part of its own.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> KnownRoutes = new Dictionary<string, string[]>
    {
        ["games"] = ["/games", "/games-library"],
    };

    public const string NotInstalledTitle = "Not installed";

    public static bool Covers(IReadOnlyList<string> routes, string path)
    {
        var clean = "/" + path.Split('?', '#')[0].Trim('/');
        return routes.Any(r => clean == r || clean.StartsWith(r + "/", StringComparison.Ordinal));
    }

    /// <summary>The tiles of every part that is installed, each after the tile it asks to follow (at the end when that tile is not there).</summary>
    public static IReadOnlyList<WebTile> WithPartTiles(IReadOnlyList<WebTile> baseTiles, IEnumerable<IWebPart>? parts)
    {
        var list = baseTiles.ToList();
        foreach (var part in parts ?? [])
        {
            if (!part.Available)
            {
                continue;
            }

            foreach (var place in part.Tiles)
            {
                var at = list.FindIndex(t => t.Id == place.After);
                list.Insert(at < 0 ? list.Count : at + 1, place.Tile);
            }
        }

        return list;
    }

    /// <summary>What to tell about apps whose web pages are missing: apps with no screens and apps whose piece in use has no web part.</summary>
    public static IReadOnlyList<WebAbsent> Absent(AppRegistry registry, IEnumerable<IWebPart> parts)
    {
        var have = parts.Select(p => p.AppId).ToHashSet(StringComparer.Ordinal);
        var list = new List<WebAbsent>();
        foreach (var selection in registry.Selections)
        {
            if (have.Contains(selection.Id))
            {
                continue;
            }

            var routes = (KnownRoutes.TryGetValue(selection.Id, out var known) ? known : [])
                .Concat(selection.WebRoutes).Distinct(StringComparer.Ordinal).ToList();
            if (routes.Count > 0)
            {
                list.Add(new WebAbsent(selection.Id, selection.Name, routes,
                    selection.Loaded ? $"{selection.Name} has no web pages in this version." : AppRegistry.Unavailable(selection)));
            }
        }

        return list;
    }

    /// <summary>The friendly page for an address of an app that is not installed (or not usable). Never an error page.</summary>
    public static string NotInstalledBody(string name, string? why = null)
    {
        var say = why ?? $"{name} isn't installed. You can add it from the Store on the TV.";
        return "<p class=\"note\" role=\"status\">" + WebUtility.HtmlEncode(say) + "</p><p><a class=\"button plain\" href=\"/settings\">Back to Settings</a></p>";
    }

    /// <summary>
    /// For every address of an app that is not installed or not usable: a friendly page for a page load, and back to that page for a form.
    /// Registered before the part's own pages, so those never see a request while the app is not installed.
    /// </summary>
    public static void MapFriendly(WebApplication app, IReadOnlyList<IWebPart> parts, IReadOnlyList<WebAbsent> absent, WebShow show)
    {
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "/";
            string? name = null;
            string? why = null;
            if (parts.FirstOrDefault(p => !p.Available && Covers(p.Routes, path)) is { } gone)
            {
                name = gone.Name;
            }
            else if (absent.FirstOrDefault(a => Covers(a.Routes, path)) is { } missing)
            {
                name = missing.Name;
                why = missing.Why;
            }

            if (name is null)
            {
                await next();
                return;
            }

            if (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method))
            {
                await show(ctx, name, "settings", NotInstalledBody(name, why), StatusCodes.Status404NotFound);
            }
            else
            {
                WebPartHost.SeeOther(ctx, "/settings");
            }
        });
    }
}
