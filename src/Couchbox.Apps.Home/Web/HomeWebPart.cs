using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;

namespace Couchbox.Apps.Home;

/// <summary>
/// Home Assistant on the computer web page: one Settings tile and one page (/home-assistant) for the address and the long-lived access token, a Test button that says in plain words
/// what it found (or which part failed), Save, and Forget. The token is typed here and never shown back; the page only says whether one is saved.
/// Couchbox shows it only while Home is installed, behind the same sign-in as every other page.
/// </summary>
public sealed class HomeWebPart(HomeServices home, AppsPaths paths) : IWebPart
{
    public const string PagePath = "/home-assistant";

    private static readonly string[] Posts = [PagePath + "/test", PagePath + "/save", PagePath + "/forget"];

    public string AppId => HomeServices.AppId;

    public string Name => "Home Assistant";

    public bool Available => InstalledStore.IsInstalled(paths, HomeServices.AppId);

    public IReadOnlyList<string> Routes { get; } = [PagePath];

    public IReadOnlyList<WebTilePlace> Tiles { get; } =
    [
        new(new WebTile("home-assistant", PagePath, "Home Assistant", "Connect lights, thermostat, cameras and scenes",
            "<path d=\"M3 11.5 12 4l9 7.5\"/><path d=\"M5.5 10v9.5h13V10\"/><path d=\"M10 19.5v-5h4v5\"/>"), "background"),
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

            await host.Show(ctx, "Home Assistant", "home-assistant", Render(host.Csrf(ctx), home.Files.LoadConnection()?.Url, null));
        });

        app.MapPost(PagePath + "/test", async ctx =>
        {
            if (!Available)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var form = await ctx.Request.ReadFormAsync();
            var (connection, problem) = Typed(form["url"].ToString(), form["token"].ToString());
            string? typedUrl = form["url"].ToString().Trim();
            if (connection is null)
            {
                await host.Show(ctx, "Home Assistant", "home-assistant", Render(host.Csrf(ctx), typedUrl, (false, problem!)));
                return;
            }

            var result = await HaProbe.TestAsync(connection, home.Transports, ct: ctx.RequestAborted);
            var text = result.Ok && form["token"].ToString().Trim().Length == 0 ? result.Message + " (Used the saved token.)" : result.Message;
            await host.Show(ctx, "Home Assistant", "home-assistant", Render(host.Csrf(ctx), connection.Url, (result.Ok, text)));
        });

        app.MapPost(PagePath + "/save", async ctx =>
        {
            if (!Available)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var form = await ctx.Request.ReadFormAsync();
            var (connection, problem) = Typed(form["url"].ToString(), form["token"].ToString());
            if (connection is null)
            {
                await host.Show(ctx, "Home Assistant", "home-assistant", Render(host.Csrf(ctx), form["url"].ToString().Trim(), (false, problem!)));
                return;
            }

            if (!home.Files.SaveConnection(connection))
            {
                host.Flash(ctx, "Couldn't save that. Try again.", true);
                WebPartHost.SeeOther(ctx, PagePath);
                return;
            }

            var result = await HaProbe.TestAsync(connection, home.Transports, ct: ctx.RequestAborted);
            host.Flash(ctx, result.Ok ? "Saved. " + result.Message : "Saved, but " + char.ToLowerInvariant(result.Message[0]) + result.Message[1..], !result.Ok);
            WebPartHost.SeeOther(ctx, PagePath);
        });

        app.MapPost(PagePath + "/forget", ctx =>
        {
            if (!Available)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }

            host.Flash(ctx, home.Files.ForgetConnection() ? "Forgot the Home Assistant connection." : "Couldn't do that. Try again.", false);
            WebPartHost.SeeOther(ctx, PagePath);
            return Task.CompletedTask;
        });
    }

    // What was typed: the address must pass, and the token must be typed (or already saved, which a blank box keeps).
    private (HaConnection? Connection, string? Problem) Typed(string url, string token)
    {
        if (!HaInput.TryUrl(url, out var cleanUrl, out var urlProblem))
        {
            return (null, urlProblem);
        }

        if (token.Trim().Length == 0)
        {
            return home.Files.LoadConnection() is { } saved ? (new HaConnection(cleanUrl, saved.Token), null) : (null, HaInput.TokenMessage);
        }

        return HaInput.TryToken(token, out var cleanToken, out var tokenProblem) ? (new HaConnection(cleanUrl, cleanToken), null) : (null, tokenProblem);
    }

    /// <summary>The page body. The token is never in it: only whether one is saved.</summary>
    public string Render(string csrf, string? url, (bool Ok, string Text)? result)
    {
        var saved = home.Files.HasConnection;
        var body = new StringBuilder("<section><h2>Home Assistant</h2>");
        if (result is { } r)
        {
            body.Append("<p class=\"").Append(r.Ok ? "ok" : "bad").Append("\" role=\"status\"><strong>").Append(Enc(r.Text)).Append("</strong></p>");
        }

        body.Append("<p>").Append(Enc(StatusLine())).Append("</p>");
        body.Append("<form method=\"post\" action=\"").Append(PagePath).Append("/save\">").Append(csrf)
            .Append("<p><label>Address of Home Assistant (like http://192.168.1.50:8123)<br><input type=\"text\" name=\"url\" maxlength=\"200\" inputmode=\"url\" autocomplete=\"off\" spellcheck=\"false\" value=\"").Append(Enc(url)).Append("\" required></label></p>")
            .Append("<p><label>Long-lived access token<br><input type=\"password\" name=\"token\" maxlength=\"4096\" autocomplete=\"off\" spellcheck=\"false\" placeholder=\"")
            .Append(saved ? "A token is saved. Leave this empty to keep it." : "Paste the token here").Append("\"></label></p>")
            .Append("<p>In Home Assistant: your profile, then Security, then Long-lived access tokens, then Create token. The token is stored on this box only and never shown again.</p>")
            .Append("<button type=\"submit\" formaction=\"").Append(PagePath).Append("/test\">Test</button> <button type=\"submit\">Save</button></form>");
        if (saved)
        {
            body.Append("<form method=\"post\" action=\"").Append(PagePath).Append("/forget\">").Append(csrf).Append("<button type=\"submit\" class=\"plain\">Forget this connection</button></form>");
        }

        return body.Append("</section>").ToString();
    }

    private string StatusLine() => !home.Files.HasConnection
        ? "Not set up yet. Enter the address and the token below, then press Test."
        : home.Client.Status switch
        {
            HaStatus.Connected => "Connected to Home Assistant at " + home.Client.Address + ".",
            HaStatus.TokenRejected => "Home Assistant didn't accept the saved token. Enter a new one below.",
            HaStatus.CantReach => "Can't reach Home Assistant right now. Trying again.",
            _ => "Connecting to Home Assistant…",
        };
}
