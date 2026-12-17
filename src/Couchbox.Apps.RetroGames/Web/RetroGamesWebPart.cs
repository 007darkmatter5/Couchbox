using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;

namespace Couchbox.Launcher.Web;

/// <summary>
/// Retro Games on the computer web page (0.6.48): its two Settings tiles (Retro Games, Games library), the ROMs folder pages, the Games
/// library (tidy-up) pages and the "Leave a game" choice on the Controllers page. It travels with the Retro Games app piece, so a
/// Retro Games update can change these pages without a Couchbox update. Couchbox shows it only while Retro Games is installed.
/// </summary>
public sealed class RetroGamesWebPart(RomsFolderService roms, Func<TidyJobs> tidy, LeaveGameStore leave, Func<StandardFolders>? folders = null) : IWebPart
{
    public string AppId => "games";

    public string Name => "Retro Games";

    public bool Available => roms.GamesInstalled;

    public IReadOnlyList<string> Routes { get; } = ["/games", "/games-library"];

    public IReadOnlyList<WebTilePlace> Tiles { get; } =
    [
        new(new WebTile("games", "/games", "Retro Games", "Choose where your game files are kept",
            "<rect x=\"3\" y=\"4.5\" width=\"18\" height=\"12\" rx=\"2\"/><path d=\"M10 8.5v4l3.5-2zM8 20h8M12 16.5V20\"/>"), "updates"),
        new(new WebTile("games-library", "/games-library", "Games library", "Tidy up your game files, with undo",
            "<path d=\"M3 5.5h6.5l2 2.5H21V19H3z\"/><path d=\"M7.5 15l2.5-3 2 2 2-2.5 2.5 3.5\"/>"), "background"),
    ];

    public string? PageForPost(string path) =>
        Array.IndexOf(WebRomsFolder.PostPaths, path) >= 0 ? "/games"
        : Array.IndexOf(WebGamesLibrary.PostPaths, path) >= 0 ? WebGamesLibrary.Path
        : path == LeavePath ? "/controllers"
        : null;

    public void Map(WebApplication app, WebShared shared, WebPartHost host)
    {
        WebGamesLibrary.Map(app, shared, tidy, host.Csrf, (ctx, title, active, body, status, head) => host.Show(ctx, title, active, body, status, head),
            (ctx, text, error) => host.Flash(ctx, text, error));
        WebRomsFolder.Map(app, shared, host, folders);

        app.MapPost(LeavePath, async ctx =>
        {
            if (shared.Controls is null)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            // Without Retro Games the form is refused even if someone posts it.
            var problem = Available ? WebLeaveGame.Save(leave, await ctx.Request.ReadFormAsync()) : WebControllersPage.UnknownText;
            host.Flash(ctx, problem ?? WebControllersPage.SavedText, problem is not null);
            WebPartHost.SeeOther(ctx, "/controllers");
        });
    }

    public const string LeavePath = "/controllers/leave";

    public string? ControllersSection(string csrf) => WebLeaveGame.Render(leave, csrf);
}
