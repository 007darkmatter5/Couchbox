using System.Globalization;
using System.Text;
using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Web;

/// <summary>One tile of the computer's Settings page: where it goes and what it is for, in one plain line.</summary>
public sealed record WebTile(string Id, string Href, string Label, string Line, string? IconPaths = null);

/// <summary>
/// The computer's Settings home: a paged grid of tiles, one per page that used to sit in the header row.
/// Plain server-rendered links (the page's CSP allows no inline style or script); the order and the
/// conditions are the old header's. Every sub-page links back to its tile's page, so the Back link is built here too.
/// </summary>
public static class WebSettingsGrid
{
    public const string Path = "/settings";

    /// <summary>
    /// The tiles now: the box's own, plus those of apps that are installed (Retro Games' two, from its web part), and Controllers only when the
    /// pad settings exist.
    /// </summary>
    public static IReadOnlyList<WebTile> Tiles(IEnumerable<IWebPart>? parts, bool controls)
    {
        var tiles = new List<WebTile>
        {
            new("status", "/status", "Status", "See this box's version, address and folders"),
            new("folders", "/folders", "Network folders", "Add or remove folders from your network"),
            new("updates", "/updates", "Updates", "Check for and install a new version"),
            new("background", "/background", "Background", "Pick the picture behind the home screen"),
        };
        if (controls)
        {
            tiles.Add(new("controllers", "/controllers", "Controllers", "Choose what each controller button does"));
        }

        tiles.Add(new("pin", "/pin", "Parental PIN", "Change the 4-digit PIN for Settings"));
        tiles.Add(new("diagnostic", "/diagnostic", "Diagnostic mode", "Let a helper look at this box for a while"));
        tiles.Add(new("notifications", "/notifications", "Notifications", "Show Radarr, Sonarr, Lidarr and Home Assistant news on the TV"));
        tiles.Add(new("restart", "/restart", "Restart Couchbox", "Restart this box"));
        return WebParts.WithPartTiles(tiles, parts);
    }

    /// <summary>The page number (from 1) for a "page" value: whole numbers only, clamped to the pages there are; anything else is page 1.</summary>
    public static int ParsePage(string? text, int pageCount) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, pageCount) : 1;

    /// <summary>The page (from 1) a tile is on, or 1 when it is not in the list.</summary>
    public static int PageOf(IReadOnlyList<WebTile> tiles, string id)
    {
        for (var i = 0; i < tiles.Count; i++)
        {
            if (tiles[i].Id == id)
            {
                return SettingsGrid.WebPageOf(i) + 1;
            }
        }

        return 1;
    }

    /// <summary>Where "Back to Settings" goes from a page: its tile's page, with the tile marked. Plain /settings when it has no tile.</summary>
    public static string BackHref(IReadOnlyList<WebTile> tiles, string id) =>
        tiles.Any(t => t.Id == id) ? $"{Path}?page={PageOf(tiles, id)}&from={id}#tile-{id}" : Path;

    /// <summary>The picture for a tile: a small inline SVG, coloured by the style sheet.</summary>
    public static string Icon(string id, string? iconPaths = null)
    {
        var paths = iconPaths ?? id switch
        {
            "status" => "<circle cx=\"12\" cy=\"12\" r=\"8.5\"/><path d=\"M12 11v6M12 7.5h.01\"/>",
            "folders" => "<path d=\"M3 6.5h6l2 2.5h10V19H3z\"/>",
            "updates" => "<path d=\"M20 12a8 8 0 1 1-2.5-5.8M20 4v4.5h-4.5\"/>",
            "background" => "<rect x=\"3.5\" y=\"4\" width=\"17\" height=\"16\" rx=\"2\"/><circle cx=\"9\" cy=\"9.5\" r=\"1.6\"/><path d=\"M4 17l5-4.5 3.5 3 3-2.5 4.5 4\"/>",
            "controllers" => "<path d=\"M6.5 8h11a4.5 4.5 0 0 1 4.4 5.4l-.7 3.2a2.4 2.4 0 0 1-4 1.2L15 16H9l-2.2 1.8a2.4 2.4 0 0 1-4-1.2l-.7-3.2A4.5 4.5 0 0 1 6.5 8zM8 10.5v3M6.5 12h3\"/>",
            "pin" => "<rect x=\"5.5\" y=\"11\" width=\"13\" height=\"9\" rx=\"1.8\"/><path d=\"M8.5 11V8a3.5 3.5 0 0 1 7 0v3\"/>",
            "diagnostic" => "<path d=\"M2.5 12h4l2.2-6 4.6 12 2.2-6h6\"/>",
            "notifications" => "<path d=\"M6 16.5V11a6 6 0 0 1 12 0v5.5l1.5 2h-15z\"/><path d=\"M10 20.5a2.2 2.2 0 0 0 4 0\"/>",
            "restart" => "<path d=\"M12 3.5v8\"/><path d=\"M7.2 6.6a7.5 7.5 0 1 0 9.6 0\"/>",
            _ => "<circle cx=\"12\" cy=\"12\" r=\"8\"/>",
        };
        return "<svg class=\"tile-icon\" width=\"40\" height=\"40\" fill=\"none\" stroke=\"currentColor\" viewBox=\"0 0 24 24\" aria-hidden=\"true\" focusable=\"false\">" + paths + "</svg>";
    }

    /// <summary>The grid for one page (from 1): tiles, then "Page 1 of 2" with Previous and Next (plain text at the ends).</summary>
    public static string Render(IReadOnlyList<WebTile> tiles, int page, string? from)
    {
        var pages = SettingsGrid.WebPageCount(tiles.Count);
        page = Math.Clamp(page, 1, pages);
        var html = new StringBuilder("<ul class=\"tiles\">");
        foreach (var tile in tiles.Skip((page - 1) * SettingsGrid.WebPageSize).Take(SettingsGrid.WebPageSize))
        {
            var last = tile.Id == from;
            html.Append("<li><a id=\"tile-").Append(tile.Id).Append("\" class=\"tile").Append(last ? " last" : "").Append('"')
                .Append(last ? " autofocus" : "").Append(" href=\"").Append(tile.Href).Append("\">")
                .Append(Icon(tile.Id, tile.IconPaths))
                .Append("<span class=\"tile-name\">").Append(System.Net.WebUtility.HtmlEncode(tile.Label)).Append("</span>")
                .Append("<span class=\"tile-line\">").Append(System.Net.WebUtility.HtmlEncode(tile.Line)).Append("</span></a></li>");
        }

        html.Append("</ul><div class=\"pager\">");
        html.Append(page > 1 ? $"<a class=\"button plain\" href=\"{Path}?page={page - 1}\">Previous</a>" : "<span class=\"button off\" aria-disabled=\"true\">Previous</span>");
        html.Append("<span class=\"page-of\" aria-live=\"polite\">Page ").Append(page).Append(" of ").Append(pages).Append("</span>");
        html.Append(page < pages ? $"<a class=\"button plain\" href=\"{Path}?page={page + 1}\">Next</a>" : "<span class=\"button off\" aria-disabled=\"true\">Next</span>");
        return html.Append("</div>").ToString();
    }
}
