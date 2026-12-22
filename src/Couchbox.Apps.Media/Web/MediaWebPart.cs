using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;

namespace Couchbox.Apps.Media;

/// <summary>
/// Media on the computer web page: one Settings tile and one page (/media) with a card for each of the six services: address, key or login, Test connection, Save and Forget.
/// Saved keys and passwords are typed here and never shown back; the page only says whether one is saved. Shown only while Media is installed, behind the web sign-in.
/// </summary>
public sealed class MediaWebPart(MediaHub hub, AppsPaths paths) : IWebPart
{
    public const string PagePath = "/media";

    public string AppId => MediaHost.AppId;

    public string Name => "Media";

    public bool Available => InstalledStore.IsInstalled(paths, MediaHost.AppId);

    public IReadOnlyList<string> Routes { get; } = [PagePath];

    public IReadOnlyList<WebTilePlace> Tiles { get; } =
    [
        new(new WebTile("media", PagePath, "Media", "Connect Radarr, Sonarr, Lidarr, downloads and Seerr",
            "<rect x=\"3.5\" y=\"4.5\" width=\"17\" height=\"15\" rx=\"2\"/><path d=\"M7.5 4.5v15M16.5 4.5v15M3.5 9h4M3.5 15h4M16.5 9h4M16.5 15h4\"/>"), "background"),
    ];

    public string? PageForPost(string path) => path.StartsWith(PagePath + "/", StringComparison.Ordinal) && Parse(path) is not null ? PagePath : null;

    private static (MediaService Service, string Action)? Parse(string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 3 && parts[0] == "media" && MediaServices.TryParse(parts[1], out var s) && parts[2] is "test" or "save" or "forget" ? (s, parts[2]) : null;
    }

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

            await host.Show(ctx, "Media", "media", Render(host.Csrf(ctx), await ProbeAsync(ctx.RequestAborted), null));
        });

        foreach (var service in MediaServices.All)
        {
            var id = MediaServices.Id(service);
            app.MapPost($"{PagePath}/{id}/test", ctx => Test(ctx, host, service));
            app.MapPost($"{PagePath}/{id}/save", ctx => Save(ctx, host, service));
            app.MapPost($"{PagePath}/{id}/forget", ctx => Forget(ctx, host, service));
        }
    }

    private async Task<IReadOnlyDictionary<MediaService, ServiceHealth>> ProbeAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            return await hub.ProbeAsync(cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new Dictionary<MediaService, ServiceHealth>();
        }
    }

    public async Task Test(HttpContext ctx, WebPartHost host, MediaService service)
    {
        if (!Available)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var form = await ctx.Request.ReadFormAsync();
        var (connection, problem, _) = Typed(service, form);
        if (connection is null)
        {
            await ShowResult(ctx, host, service, false, problem!, form);
            return;
        }

        var (ok, message) = await hub.TestAsync(connection, ctx.RequestAborted);
        var saved = hub.Files.Load(service);
        var usedSaved = ok && saved is not null && (service == MediaService.Qbittorrent ? UsedSavedSecret(connection, saved, form) : form["key"].ToString().Trim().Length == 0);
        var what = service == MediaService.Qbittorrent && string.IsNullOrEmpty(connection.Key) ? "password" : "key";
        await ShowResult(ctx, host, service, ok, usedSaved ? message + " (Used the saved " + what + ".)" : message, form);
    }

    /// <summary>
    /// Shows the page again with the answer where it can't be missed: a banner at the top (the same one Save uses), the same words at the top of that service's card,
    /// and the page lands on the card (the buttons post to ".../#id"). The other cards show what was last known; nothing is re-checked, so the answer comes back at once.
    /// </summary>
    private async Task ShowResult(HttpContext ctx, WebPartHost host, MediaService service, bool ok, string text, IFormCollection form)
    {
        host.Flash(ctx, MediaServices.Name(service) + ": " + text, !ok);
        await host.Show(ctx, "Media", "media", Render(host.Csrf(ctx), LastKnown(), (service, ok, text), form));
    }

    private IReadOnlyDictionary<MediaService, ServiceHealth> LastKnown() => MediaServices.All.ToDictionary(s => s, hub.HealthOf);

    public async Task Save(HttpContext ctx, WebPartHost host, MediaService service)
    {
        if (!Available)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var form = await ctx.Request.ReadFormAsync();
        var (connection, problem, options) = Typed(service, form);
        if (connection is null)
        {
            await ShowResult(ctx, host, service, false, problem!, form);
            return;
        }

        if (!hub.Files.Save(connection, options))
        {
            host.Flash(ctx, "Couldn't save that. Try again.", true);
            WebPartHost.SeeOther(ctx, PagePath + "#" + MediaServices.Id(service));
            return;
        }

        var (ok, message) = await hub.TestAsync(connection, ctx.RequestAborted);
        host.Flash(ctx, ok ? "Saved. " + message : "Saved, but " + char.ToLowerInvariant(message[0]) + message[1..], !ok);
        WebPartHost.SeeOther(ctx, PagePath + "#" + MediaServices.Id(service));
    }

    private Task Forget(HttpContext ctx, WebPartHost host, MediaService service)
    {
        if (!Available)
        {
            ctx.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }

        host.Flash(ctx, hub.Files.Forget(service) ? "Forgot the " + MediaServices.Name(service) + " connection." : "Couldn't do that. Try again.", false);
        WebPartHost.SeeOther(ctx, PagePath + "#" + MediaServices.Id(service));
        return Task.CompletedTask;
    }

    /// <summary>True when a qBittorrent test used the saved API key or the saved password because the box was left empty.</summary>
    private static bool UsedSavedSecret(MediaConnection tested, MediaConnection saved, IFormCollection form) =>
        !string.IsNullOrEmpty(tested.Key) ? form["key"].ToString().Trim().Length == 0 && tested.Key == saved.Key : form["password"].ToString().Length == 0 && !string.IsNullOrEmpty(tested.Password) && tested.Password == saved.Password;

    /// <summary>What was typed: the address must pass, and the key (or password) must be typed or already saved, which a blank box keeps.</summary>
    public (MediaConnection? Connection, string? Problem, SeerrOptions? Options) Typed(MediaService service, IFormCollection form)
    {
        if (!MediaInput.TryUrl(form["url"].ToString(), out var url, out var urlProblem))
        {
            return (null, urlProblem, null);
        }

        var saved = hub.Files.Load(service);
        SeerrOptions? options = null;
        if (service == MediaService.Seerr)
        {
            if (!MediaInput.TryImageBase(form["imageBase"].ToString(), out var imageBase, out var imageProblem))
            {
                return (null, imageProblem, null);
            }

            options = new SeerrOptions(form["tvSeasons"].ToString() == "ask", form["allowRequests"].ToString() == "on", imageBase);
        }

        if (service == MediaService.Qbittorrent)
        {
            if (!MediaInput.TryUser(form["username"].ToString(), out var user, out var userProblem))
            {
                return (null, userProblem, null);
            }

            // An API key (qBittorrent 5.2+) wins when typed. With the key box empty: a typed user name or password means the person is switching to a login (the saved key is dropped,
            // so a stale key can never block it); nothing typed at all keeps a saved key. Everything empty and nothing saved is the local-network bypass.
            var typedKey = form["key"].ToString();
            if (typedKey.Trim().Length > 0)
            {
                return MediaInput.TrySecret(typedKey, false, out var apiKey, out var keyProblem, MediaInput.KeyMessage) ? (new MediaConnection(service, url, apiKey, "", ""), null, null) : (null, keyProblem, null);
            }

            var typedPassword = form["password"].ToString();
            if (typedPassword.Length == 0)
            {
                if (user.Length == 0)
                {
                    return saved?.Key is { Length: > 0 } keepApiKey ? (new MediaConnection(service, url, keepApiKey, "", ""), null, null) : (new MediaConnection(service, url, null, "", ""), null, null);
                }

                return saved?.Key is null && saved?.Password is { Length: > 0 } keep ? (new MediaConnection(service, url, null, user, keep), null, null) : (null, MediaInput.PasswordMessage, null);
            }

            if (user.Length == 0)
            {
                return (null, MediaInput.UserMessage, null);
            }

            return MediaInput.TrySecret(typedPassword, true, out var pass, out var passProblem, MediaInput.PasswordMessage) ? (new MediaConnection(service, url, null, user, pass), null, null) : (null, passProblem, null);
        }

        var typed = form["key"].ToString();
        if (typed.Trim().Length == 0)
        {
            return saved?.Key is { } keepKey ? (new MediaConnection(service, url, keepKey), null, options) : (null, MediaInput.KeyMessage, null);
        }

        return MediaInput.TrySecret(typed, false, out var key, out var problem, MediaInput.KeyMessage) ? (new MediaConnection(service, url, key), null, options) : (null, problem, null);
    }

    public string Render(string csrf, IReadOnlyDictionary<MediaService, ServiceHealth> health, (MediaService Service, bool Ok, string Text)? result, IFormCollection? typed = null)
    {
        var body = new StringBuilder("<section><h2>Media</h2><p>Connect the apps you use. Every one is optional, and Media only reads from them (it never changes anything), except that Seerr can be asked for a movie or show. Keys and passwords are saved on this box and never shown again.</p></section>");
        foreach (var service in MediaServices.All)
        {
            body.Append(Card(csrf, service, health.GetValueOrDefault(service, ServiceHealth.Ok), result is { } r && r.Service == service ? (r.Ok, r.Text) : null, typed is not null && result is { } t && t.Service == service ? typed : null));
        }

        return body.ToString();
    }

    private string Card(string csrf, MediaService service, ServiceHealth health, (bool Ok, string Text)? result, IFormCollection? typed)
    {
        var id = MediaServices.Id(service);
        var name = MediaServices.Name(service);
        var saved = hub.Files.Load(service);
        var url = typed is not null ? typed["url"].ToString() : saved?.Url;
        var b = new StringBuilder("<section id=\"" + id + "\"><h2>" + name + "</h2>");
        if (result is { } r)
        {
            b.Append("<p class=\"note").Append(r.Ok ? "" : " bad").Append("\" role=\"status\"><strong>").Append(Enc(r.Text)).Append("</strong></p>");
        }

        b.Append("<p>Status: <strong>").Append(Enc(MediaMessages.StatusLine(service, saved is not null, saved is null ? ServiceHealth.NotSetUp : health, !string.IsNullOrEmpty(saved?.Key)))).Append("</strong></p>");
        b.Append("<form method=\"post\" action=\"").Append(PagePath).Append('/').Append(id).Append("/save#").Append(id).Append("\">").Append(csrf);
        b.Append("<p><label>Address of ").Append(name).Append(" (like ").Append(Example(service)).Append(")<br><input type=\"text\" name=\"url\" maxlength=\"200\" inputmode=\"url\" autocomplete=\"off\" spellcheck=\"false\" value=\"").Append(Enc(url)).Append("\" required></label></p>");
        if (service == MediaService.Qbittorrent)
        {
            var user = typed is not null ? typed["username"].ToString() : saved?.User;
            b.Append("<p><label>User name (leave empty if qBittorrent lets this network in without a login)<br><input type=\"text\" name=\"username\" maxlength=\"128\" autocomplete=\"off\" spellcheck=\"false\" value=\"").Append(Enc(user)).Append("\"></label></p>");
            b.Append("<p><label>Password<br><input type=\"password\" name=\"password\" maxlength=\"256\" autocomplete=\"off\" spellcheck=\"false\" placeholder=\"")
                .Append(saved?.Password is { Length: > 0 } ? "A password is saved. Leave this empty to keep it." : "Type the password").Append("\"></label></p>");
            b.Append("<p><label>API key (qBittorrent 5.2 or newer)<br><input type=\"password\" name=\"key\" maxlength=\"256\" autocomplete=\"off\" spellcheck=\"false\" placeholder=\"")
                .Append(saved?.Key is { Length: > 0 } ? "A key is saved. Leave this empty to keep it." : "Paste the API key").Append("\"></label></p>");
        }
        else
        {
            b.Append("<p><label>API key<br><input type=\"password\" name=\"key\" maxlength=\"256\" autocomplete=\"off\" spellcheck=\"false\" placeholder=\"")
                .Append(saved is not null ? "A key is saved. Leave this empty to keep it." : "Paste the key here").Append("\"></label></p>");
        }

        if (service == MediaService.Seerr)
        {
            var o = hub.Files.LoadSeerrOptions();
            var ask = typed is not null ? typed["tvSeasons"].ToString() == "ask" : o.AskWhichSeasons;
            var allow = typed is not null ? typed["allowRequests"].ToString() == "on" : o.AllowRequests;
            b.Append("<p><label>TV requests<br><select name=\"tvSeasons\"><option value=\"all\"").Append(ask ? "" : " selected").Append(">All seasons</option><option value=\"ask\"").Append(ask ? " selected" : "").Append(">Ask which seasons</option></select></label></p>");
            b.Append("<p><label><input type=\"checkbox\" name=\"allowRequests\"").Append(allow ? " checked" : "").Append("> Allow requests from the TV</label></p>");
            b.Append("<details><summary>Advanced</summary><p><label>Poster address (leave empty to use the standard one)<br><input type=\"text\" name=\"imageBase\" maxlength=\"200\" autocomplete=\"off\" spellcheck=\"false\" value=\"")
                .Append(Enc(typed is not null ? typed["imageBase"].ToString() : o.ImageBase)).Append("\"></label></p></details>");
        }

        b.Append("<p>").Append(Help(service)).Append("</p>");
        b.Append("<button type=\"submit\" formaction=\"").Append(PagePath).Append('/').Append(id).Append("/test#").Append(id).Append("\">Test connection</button> <button type=\"submit\">Save</button>");
        if (saved is not null)
        {
            b.Append(" <button type=\"submit\" class=\"plain\" formnovalidate formaction=\"").Append(PagePath).Append('/').Append(id).Append("/forget\">Forget</button>");
        }

        return b.Append("</form></section>").ToString();
    }

    private static string Example(MediaService s) => s switch
    {
        MediaService.Radarr => "http://192.168.1.50:7878",
        MediaService.Sonarr => "http://192.168.1.50:8989",
        MediaService.Lidarr => "http://192.168.1.50:8686",
        MediaService.Sabnzbd => "http://192.168.1.50:8080",
        MediaService.Qbittorrent => "http://192.168.1.50:8081",
        _ => "http://192.168.1.50:5055",
    };

    private static string Help(MediaService s) => s switch
    {
        MediaService.Radarr or MediaService.Sonarr or MediaService.Lidarr => "Find the key in " + MediaServices.Name(s) + ": Settings, General, API key. If it lives in a folder (like /" + MediaServices.Id(s) + "), add that to the address.",
        MediaService.Sabnzbd => "Find the key in SABnzbd: Config, General, API key.",
        MediaService.Qbittorrent => "qBittorrent 5.2 or newer can use an API key (Preferences, WebUI, API Key). Otherwise use the user name and password you use for the qBittorrent web page. If qBittorrent is set to let this network in without a login, leave everything empty. If it lives in a folder (like /qbit), add that to the address.",
        _ => "Works with Seerr, SeerrNG, Overseerr, and Jellyseerr. Find the key in Seerr: Settings, General, API key. Requests from the TV are made as the account that key belongs to.",
    };
}
