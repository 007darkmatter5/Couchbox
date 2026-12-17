using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Web;

namespace Couchbox.Launcher.Web;

/// <summary>
/// The computer's Retro Games page (/games) and the ROMs folder chooser (/games/roms): the same things as the TV's Retro Games >
/// Settings > ROMs folder. Part of the Retro Games app (0.6.48), shown only while Retro Games is installed.
/// f is checked against the online Games folders and p against the one path-safety helper on every request; the page never shows a mount path.
/// </summary>
public static class WebRomsFolder
{
    public static readonly string[] PostPaths = ["/games/roms/use", "/games/roms/create"];

    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    public static void Map(WebApplication app, WebShared shared, WebPartHost host)
    {
        async Task BadRoms(HttpContext ctx, string text)
        {
            await host.Show(ctx, "ROMs folder", "games", $"<p class=\"note bad\" role=\"status\">{Enc(text)}</p><p><a class=\"button plain\" href=\"/games\">Back to Retro Games</a></p>", StatusCodes.Status400BadRequest);
        }

        static string RomsLink(string folderId, string path) =>
            "/games/roms?f=" + Uri.EscapeDataString(folderId) + (path.Length > 0 ? "&p=" + Uri.EscapeDataString(path) : "");

        app.MapGet("/games", async ctx =>
        {
            if (shared.Roms is not { GamesInstalled: true } roms)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var current = await roms.CurrentAsync(ctx.RequestAborted);
            var body = new StringBuilder("<section><h2>ROMs folder</h2>")
                .Append("<p>Pick the folder inside your Games folder that holds your games.</p>")
                .Append("<p><strong>").Append(Enc(current ?? "Not chosen yet")).Append("</strong></p>")
                .Append("<p><a class=\"button\" href=\"/games/roms\">Choose ROMs folder</a></p></section>");
            await host.Show(ctx, "Retro Games", "games", body.ToString());
        });

        app.MapGet("/games/roms", async ctx =>
        {
            if (shared.Roms is not { GamesInstalled: true } roms)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var f = ctx.Request.Query["f"].ToString();
            var p = ctx.Request.Query["p"].ToString();
            var body = new StringBuilder("<section>");
            if (f.Length == 0)
            {
                var items = await roms.GamesFoldersAsync(ctx.RequestAborted);
                body.Append("<h2>Games folders</h2>");
                if (items.Count == 0)
                {
                    body.Append("<p>").Append(Enc(RomsFolderService.NoGamesFolderText)).Append("</p>");
                }

                body.Append("<ul>");
                foreach (var item in items)
                {
                    body.Append("<li><a href=\"").Append(Enc(RomsLink(item.Id, ""))).Append("\">").Append(Enc(item.Name)).Append("</a></li>");
                }

                body.Append("</ul></section>");
                await host.Show(ctx, "Choose ROMs folder", "games", body.ToString());
                return;
            }

            if (!RomsPath.IsSafeRelative(p, allowRoot: true) || await roms.FindAsync(f, ctx.RequestAborted) is not { } folder)
            {
                await BadRoms(ctx, "That folder can't be used.");
                return;
            }

            var listing = await roms.ListAsync(folder, p, ctx.RequestAborted);
            if (listing is null)
            {
                body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(RomsFolderService.CouldNotOpenText)).Append("</p></section>");
                await host.Show(ctx, "Choose ROMs folder", "games", body.ToString());
                return;
            }

            body.Append("<h2>").Append(Enc(p.Length == 0 ? folder.Name : folder.Name + " / " + p.Replace("/", " / "))).Append("</h2>");
            if (p.Length > 0)
            {
                body.Append("<form method=\"post\" action=\"/games/roms/use\">").Append(host.Csrf(ctx))
                    .Append("<input type=\"hidden\" name=\"f\" value=\"").Append(Enc(folder.Id)).Append("\">")
                    .Append("<input type=\"hidden\" name=\"p\" value=\"").Append(Enc(p)).Append("\">")
                    .Append("<button type=\"submit\">Use this folder</button></form>");
            }
            else if (!listing.HasRomsChild)
            {
                if (folder.Access == FolderAccess.ReadWrite)
                {
                    body.Append("<form method=\"post\" action=\"/games/roms/create\">").Append(host.Csrf(ctx))
                        .Append("<input type=\"hidden\" name=\"f\" value=\"").Append(Enc(folder.Id)).Append("\">")
                        .Append("<button type=\"submit\">Create ROMs folder</button></form>");
                }
                else
                {
                    body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(RomsFolderService.ReadOnlyText)).Append("</p>");
                }
            }

            body.Append("<ul>");
            foreach (var name in listing.Folders)
            {
                body.Append("<li><a href=\"").Append(Enc(RomsLink(folder.Id, RomsPath.Join(p, name)))).Append("\">").Append(Enc(name)).Append("</a></li>");
            }

            body.Append("</ul>");
            if (listing.Truncated)
            {
                body.Append("<p class=\"hint\">Showing the first 500.</p>");
            }

            var up = p.Contains('/') ? RomsLink(folder.Id, p[..p.LastIndexOf('/')]) : p.Length > 0 ? RomsLink(folder.Id, "") : "/games/roms";
            body.Append("<p><a class=\"button plain\" href=\"").Append(Enc(up)).Append("\">Back</a></p></section>");
            await host.Show(ctx, "Choose ROMs folder", "games", body.ToString());
        });

        app.MapPost("/games/roms/use", async ctx =>
        {
            if (shared.Roms is not { GamesInstalled: true } roms)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var form = await ctx.Request.ReadFormAsync();
            var p = form["p"].ToString();
            if (!RomsPath.IsSafeRelative(p) || !await roms.UseAsync(form["f"].ToString(), p, ctx.RequestAborted))
            {
                await BadRoms(ctx, "That folder can't be used.");
                return;
            }

            // Import and Needs attention are made now; if the share says no, the save still stands and the next start tries again.
            if (app.Services.GetService(typeof(StandardFolders)) is StandardFolders standard)
            {
                await standard.EnsureAsync(ctx.RequestAborted);
            }

            host.Flash(ctx, RomsFolderService.SavedText);
            WebPartHost.SeeOther(ctx, "/games");
        });

        app.MapPost("/games/roms/create", async ctx =>
        {
            if (shared.Roms is not { GamesInstalled: true } roms)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var f = (await ctx.Request.ReadFormAsync())["f"].ToString();
            switch (await roms.CreateAsync(f, ctx.RequestAborted))
            {
                case RomsOutcome.Ok:
                    WebPartHost.SeeOther(ctx, RomsLink(f, RomsFolderService.RomsName));
                    break;
                case RomsOutcome.ReadOnly:
                    host.Flash(ctx, RomsFolderService.ReadOnlyText, true);
                    WebPartHost.SeeOther(ctx, RomsLink(f, ""));
                    break;
                default:
                    await BadRoms(ctx, "That folder can't be used.");
                    break;
            }
        });
    }
}
