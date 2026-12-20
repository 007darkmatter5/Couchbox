using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;

namespace Couchbox.Apps.Weather;

/// <summary>
/// Weather on the computer web page: one Settings tile and one page (/weather) for typing places on a phone or computer. The same settings as the app's own
/// Settings on the TV (saved places, units, radar zoom). Couchbox shows it only while Weather is installed, behind the same sign-in as every other page.
/// </summary>
public sealed class WeatherWebPart(WeatherServices weather, AppsPaths paths) : IWebPart
{
    public const string PagePath = "/weather";

    private static readonly string[] Posts = ["/weather/add", "/weather/remove", "/weather/default", "/weather/up", "/weather/down", "/weather/units", "/weather/zoom"];

    public string AppId => WeatherServices.AppId;

    public string Name => "Weather";

    public bool Available => InstalledStore.IsInstalled(paths, WeatherServices.AppId);

    public IReadOnlyList<string> Routes { get; } = [PagePath];

    public IReadOnlyList<WebTilePlace> Tiles { get; } =
    [
        new(new WebTile("weather", PagePath, "Weather", "Add places and choose °F or °C",
            "<circle cx=\"9\" cy=\"9\" r=\"3.2\"/><path d=\"M9 3v1.6M9 13.4V15M3 9h1.6M13.4 9H15M4.8 4.8l1.1 1.1M12.1 12.1l1.1 1.1M13.2 4.8l-1.1 1.1\"/><path d=\"M8 20a4 4 0 0 1 .3-8 5 5 0 0 1 9.6 1.2A3.4 3.4 0 0 1 17.5 20z\"/>"), "background"),
    ];

    public string? PageForPost(string path) => Array.IndexOf(Posts, path) >= 0 ? PagePath : null;

    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    public void Map(WebApplication app, WebShared shared, WebPartHost host)
    {
        app.MapGet(PagePath, async ctx =>
        {
            if (!Available)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await host.Show(ctx, "Weather", "weather", Render(host.Csrf(ctx)));
        });

        app.MapPost("/weather/add", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var query = form["query"].ToString();
            var pick = form["pick"].ToString();
            if (!Available)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var result = await weather.Geocoding.SearchAsync(query, ctx.RequestAborted);
            if (result.Places.Count == 0)
            {
                host.Flash(ctx, result.Message ?? GeocodingService.NotFoundText, true);
            }
            else if (result.Places.Count > 1 && !int.TryParse(pick, out _))
            {
                // Several towns: show the choices as buttons on the page.
                await host.Show(ctx, "Weather", "weather", RenderChoices(host.Csrf(ctx), query, result.Places));
                return;
            }
            else
            {
                var index = int.TryParse(pick, out var n) && n >= 0 && n < result.Places.Count ? n : 0;
                var (outcome, text) = weather.AddPlace(result.Places[index]);
                host.Flash(ctx, text, outcome is not (AddOutcome.Added or AddOutcome.AlreadySaved));
            }

            WebPartHost.SeeOther(ctx, PagePath);
        });

        MapSimple(app, host, "/weather/remove", form => weather.Config.Remove(form["id"].ToString()) ? "Removed." : "That place is not saved.");
        MapSimple(app, host, "/weather/default", form => weather.Config.SetDefault(form["id"].ToString()) ? "Home place changed." : "That place is not saved.");
        MapSimple(app, host, "/weather/up", form => weather.Config.Move(form["id"].ToString(), -1) ? "Moved up." : "It can't move any further.");
        MapSimple(app, host, "/weather/down", form => weather.Config.Move(form["id"].ToString(), 1) ? "Moved down." : "It can't move any further.");
        MapSimple(app, host, "/weather/units", form =>
            weather.Config.SetUnits(form["units"] == "metric" ? UnitSystem.Metric : UnitSystem.Imperial) ? "Units saved." : "Couldn't save that.");
        MapSimple(app, host, "/weather/zoom", form =>
            weather.Config.SetZoom(form["zoom"].ToString() switch { "local" => RadarZoom.Local, "regional" => RadarZoom.Regional, _ => RadarZoom.Metro }) ? "Radar zoom saved." : "Couldn't save that.");
    }

    private void MapSimple(WebApplication app, WebPartHost host, string path, Func<IFormCollection, string> change) =>
        app.MapPost(path, async ctx =>
        {
            if (!Available)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var text = change(await ctx.Request.ReadFormAsync());
            host.Flash(ctx, text, text.StartsWith("Couldn't", StringComparison.Ordinal) || text.StartsWith("That place", StringComparison.Ordinal));
            WebPartHost.SeeOther(ctx, PagePath);
        });

    private string Render(string csrf)
    {
        var cfg = weather.Config.Load();
        var body = new StringBuilder("<section><h2>Places</h2>");
        if (cfg.Locations.Count == 0)
        {
            body.Append("<p>No places yet. Add your ZIP code or town below.</p>");
        }
        else
        {
            body.Append("<ul>");
            foreach (var l in cfg.Locations)
            {
                var home = l.Id == cfg.Home?.Id;
                body.Append("<li><strong>").Append(Enc(l.Label)).Append("</strong>").Append(home ? " (Home)" : "").Append("<br>");
                foreach (var (path, label) in new[] { ("/weather/default", "Make Home"), ("/weather/up", "Move up"), ("/weather/down", "Move down"), ("/weather/remove", "Remove") })
                {
                    if (path == "/weather/default" && home)
                    {
                        continue;
                    }

                    body.Append("<form method=\"post\" action=\"").Append(path).Append("\">").Append(csrf)
                        .Append("<input type=\"hidden\" name=\"id\" value=\"").Append(Enc(l.Id)).Append("\"><button type=\"submit\" class=\"plain\">").Append(label).Append("</button></form> ");
                }

                body.Append("</li>");
            }

            body.Append("</ul>");
        }

        body.Append("<form method=\"post\" action=\"/weather/add\">").Append(csrf)
            .Append("<p><label>ZIP code or town (like Austin, TX) <input type=\"text\" name=\"query\" maxlength=\"40\" required></label></p>")
            .Append("<button type=\"submit\">Add place</button></form></section>");

        body.Append("<section><h2>Units</h2><form method=\"post\" action=\"/weather/units\">").Append(csrf)
            .Append("<p><label><input type=\"radio\" name=\"units\" value=\"imperial\"").Append(cfg.Units == UnitSystem.Imperial ? " checked" : "").Append("> °F, mph</label> ")
            .Append("<label><input type=\"radio\" name=\"units\" value=\"metric\"").Append(cfg.Units == UnitSystem.Metric ? " checked" : "").Append("> °C, km/h</label></p>")
            .Append("<button type=\"submit\">Save units</button></form></section>");

        body.Append("<section><h2>Radar zoom</h2><form method=\"post\" action=\"/weather/zoom\">").Append(csrf).Append("<p>");
        foreach (var (value, label) in new[] { ("local", "Local"), ("metro", "Metro"), ("regional", "Regional") })
        {
            body.Append("<label><input type=\"radio\" name=\"zoom\" value=\"").Append(value).Append('"').Append(cfg.Zoom.ToString().Equals(label, StringComparison.OrdinalIgnoreCase) ? " checked" : "").Append("> ").Append(label).Append("</label> ");
        }

        body.Append("</p><button type=\"submit\">Save radar zoom</button></form></section>");
        return body.ToString();
    }

    private static string RenderChoices(string csrf, string query, IReadOnlyList<GeoPlace> places)
    {
        var body = new StringBuilder("<section><h2>Which one?</h2><ul>");
        for (var i = 0; i < places.Count; i++)
        {
            body.Append("<li><form method=\"post\" action=\"/weather/add\">").Append(csrf)
                .Append("<input type=\"hidden\" name=\"query\" value=\"").Append(Enc(query)).Append("\"><input type=\"hidden\" name=\"pick\" value=\"").Append(i).Append("\">")
                .Append("<button type=\"submit\" class=\"plain\">").Append(Enc(places[i].Label)).Append("</button></form></li>");
        }

        return body.Append("</ul><p><a class=\"button plain\" href=\"/weather\">Back to Weather</a></p></section>").ToString();
    }
}
