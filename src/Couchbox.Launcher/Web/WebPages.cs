using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Updates;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http.Features;

namespace Couchbox.Launcher.Web;

/// <summary>
/// The computer pages: plain server-rendered HTML with plain forms, no scripts. Every request must come from a
/// private address; every page but sign-in needs a session; every POST needs an antiforgery token.
/// </summary>
public static class WebPages
{
    public const string AntiforgeryField = "__RequestVerificationToken";
    public const string SessionCookie = "cbx-session";
    private const string TokenItem = "cbx.token";
    private const string SessionItem = "cbx.session";
    private const string ExpiredFlag = "expired=1";
    private const string ExpiredNotice = "That page had expired, so here is a fresh one. Please try again.";

    private static bool IsExpired(HttpContext ctx) => ctx.Request.Query["expired"].ToString() == "1";

    /// <summary>Adds the fixed expired flag to a local redirect target when this request carries it.</summary>
    private static string Carry(HttpContext ctx, string target) =>
        IsExpired(ctx) ? target + (target.Contains('?') ? "&" : "?") + ExpiredFlag : target;

    private static string? KnownPage(string path) => path switch
    {
        "/signin" => "/signin",
        "/account/new" => "/account/new",
        "/folders/add" => "/folders/add",
        "/folders/find/start" or "/folders/find/server" or "/folders/find/shares" or "/folders/browse/signin" => "/folders/find",
        "/folders/remove" or "/folders/access" => "/folders",
        "/updates/check" or "/updates/update" => "/updates",
        "/background/upload" or "/background/reset" or "/background/rotation" or "/background/folders" or "/background/folder/use"
            or "/background/key" or "/background/key/remove" => "/background",
        "/games/roms/use" or "/games/roms/create" => "/games",
        _ when Array.IndexOf(WebGamesLibrary.PostPaths, path) >= 0 => WebGamesLibrary.Path,
        "/controllers/leave" or "/controllers/controller" or "/controllers/mouse" => "/controllers",
        "/pin" => "/pin",
        "/diagnostic/on" or "/diagnostic/off" => "/diagnostic",
        _ => null,
    };

    /// <summary>The door's body limit for everything else; only the picture upload gets more (see <see cref="UploadBodyLimit"/>).</summary>
    public const long DefaultBodyLimit = 64 * 1024;

    /// <summary>12 MB picture plus the multipart envelope and a little slack.</summary>
    public const long UploadBodyLimit = 13L * 1024 * 1024;

    private const int UploadFileSlack = 64 * 1024;

    public static void Map(WebApplication app, WebSettingsService web, WebShared shared)
    {
        var antiforgery = app.Services.GetRequiredService<IAntiforgery>();

        // 0. The very first thing: only a signed-in POST to the picture upload may be bigger than 64 KB. It has to be
        //    set before anything reads the body (the antiforgery step below reads the form). A body that is too big
        //    gets a plain refusal, never a crash.
        app.Use(async (ctx, next) =>
        {
            if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Path.Value == "/background/upload"
                && web.IsOpen && web.Sessions.Get(ctx.Request.Cookies[SessionCookie]) is { Setup: false }
                && ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            {
                limit.MaxRequestBodySize = UploadBodyLimit;
            }

            try
            {
                await next();
            }
            catch (BadHttpRequestException e) when (!ctx.Response.HasStarted)
            {
                ctx.Response.StatusCode = e.StatusCode;
                ctx.Response.ContentType = "text/plain; charset=utf-8";
                await ctx.Response.WriteAsync(e.StatusCode == StatusCodes.Status413PayloadTooLarge
                    ? "That is too big. Pictures can be up to 12 MB."
                    : "That request could not be read.");
            }
        });
        // Sign-ins typed to look inside a server's folders; gone when the door closes (a new Map) or after 15 quiet minutes.
        var browseLogins = new WebBrowseSignIns();

        // 1. Defense in depth: nothing but a home address (home switch on) or a tailnet address (Tailscale web switch on) gets any answer at all.
        app.Use(async (ctx, next) =>
        {
            if (!web.Admits(ctx.Connection.RemoteIpAddress))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var h = ctx.Response.Headers;
            h.CacheControl = "no-store";
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Content-Security-Policy"] = "default-src 'none'; img-src 'self'; style-src 'self'; script-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
            await next();
        });

        string ExpiredTarget(HttpContext ctx)
        {
            if (KnownPage(ctx.Request.Path.Value ?? "") is { } page)
            {
                return page;
            }

            var info = web.IsOpen ? web.Sessions.Get(ctx.Request.Cookies[SessionCookie]) : null;
            return info is { Setup: false } ? "/settings" : "/signin";
        }

        // 2. Every POST needs a valid antiforgery token, signed in or not.
        app.Use(async (ctx, next) =>
        {
            if (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method))
            {
                try
                {
                    await antiforgery.ValidateRequestAsync(ctx);
                }
                catch (AntiforgeryValidationException)
                {
                    // A page from before a restart (the keys are ephemeral) or a stale tab: the POST does nothing and
                    // the browser is sent to a fresh page. The target comes only from the POST's own path.
                    ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
                    ctx.Response.Headers.Location = ExpiredTarget(ctx) + "?" + ExpiredFlag;
                    return;
                }
            }

            await next();
        });

        // 3. A session for everything except the sign-in page and its style sheet. A first-visit setup session
        //    may only create the first account; every other page sends it to /account/new.
        app.Use(async (ctx, next) =>
        {
            var path = ctx.Request.Path.Value ?? "/";
            if (path is "/signin" or "/couchbox.css" or "/couchbox.js")
            {
                await next();
                return;
            }

            var token = ctx.Request.Cookies[SessionCookie];
            var info = web.IsOpen ? web.Sessions.Get(token) : null;
            if (info is null)
            {
                ctx.Response.Redirect(Carry(ctx, "/signin"));
                return;
            }

            if (info.Setup)
            {
                if (web.Accounts.State() != AccountsState.None)
                {
                    // An account appeared meanwhile (made on the TV): the setup sign-in is over.
                    web.Sessions.End(token);
                    ctx.Response.Cookies.Delete(SessionCookie, new CookieOptions { Path = "/" });
                    ctx.Response.Redirect(Carry(ctx, "/signin?m=account"));
                    return;
                }

                if (path is not ("/account/new" or "/signout"))
                {
                    ctx.Response.Redirect(Carry(ctx, "/account/new"));
                    return;
                }
            }
            else if (path == "/account/new")
            {
                ctx.Response.Redirect(Carry(ctx, "/settings"));
                return;
            }

            ctx.Items[TokenItem] = token;
            ctx.Items[SessionItem] = info;
            await next();
        });

        string Csrf(HttpContext ctx) =>
            $"<input type=\"hidden\" name=\"{AntiforgeryField}\" value=\"{Enc(antiforgery.GetAndStoreTokens(ctx).RequestToken)}\">";

        // Cache-buster so a browser holding the previous version's stylesheet/script refetches after an update.
        string AssetV() => "?v=" + Uri.EscapeDataString(shared.Updates.CurrentVersion.ToString());

        string? Token(HttpContext ctx) => ctx.Items[TokenItem] as string;

        void Flash(HttpContext ctx, string text, bool error = false) => web.Sessions.SetFlash(Token(ctx), text, error);

        async Task Show(HttpContext ctx, string title, string active, string body, int status = 200, string? extraHead = null)
        {
            var flash = web.Sessions.TakeFlash(Token(ctx));
            var page = new StringBuilder();
            page.Append("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">")
                .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
                .Append("<title>").Append(Enc(title)).Append(" - Couchbox</title>")
                .Append("<link rel=\"stylesheet\" href=\"/couchbox.css").Append(AssetV()).Append("\">").Append(extraHead).Append("</head><body>")
                .Append("<header>");
            var tiles = WebSettingsGrid.Tiles(shared.Roms is { GamesInstalled: true }, shared.Controls is not null);
            // Signed in (not first-visit setup): the brand goes to the Settings grid, which lists every page.
            var home = active is not ("signin" or "setup");
            page.Append(home ? "<a class=\"brand\" href=\"/settings\">Couchbox</a>" : "<span class=\"brand\">Couchbox</span>");
            if (active != "signin")
            {
                page.Append("<nav>");
                if (home)
                {
                    page.Append("<a href=\"/settings\"").Append(active == "settings" ? " class=\"here\"" : "").Append(">Settings</a>");
                }

                if ((ctx.Items[SessionItem] as WebSessionInfo)?.Username is { } who)
                {
                    page.Append("<span class=\"who\">Signed in as ").Append(Enc(who)).Append("</span>");
                }

                page.Append("<a class=\"out\" href=\"/signout\">Sign out</a></nav>");
            }

            page.Append("</header><main><h1>").Append(Enc(title)).Append("</h1>");
            if (home && active != "settings")
            {
                // Every page that has a tile leads back to that tile's page, with the tile marked.
                page.Append("<p class=\"back\"><a href=\"").Append(WebSettingsGrid.BackHref(tiles, active)).Append("\">Back to Settings</a></p>");
            }

            if (IsExpired(ctx))
            {
                page.Append("<p class=\"note\" role=\"status\">").Append(ExpiredNotice).Append("</p>");
            }

            if (flash is { } f)
            {
                page.Append("<p class=\"note").Append(f.IsError ? " bad" : "").Append("\" role=\"status\">").Append(Enc(f.Text)).Append("</p>");
            }

            page.Append(body).Append("</main></body></html>");
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(page.ToString());
        }

        app.MapGet("/couchbox.css", async ctx =>
        {
            ctx.Response.ContentType = "text/css; charset=utf-8";
            ctx.Response.Headers.CacheControl = "public, max-age=600";
            await ctx.Response.WriteAsync(WebStyle.Css);
        });

        app.MapGet("/couchbox.js", async ctx =>
        {
            ctx.Response.ContentType = "application/javascript; charset=utf-8";
            ctx.Response.Headers.CacheControl = "public, max-age=600";
            await ctx.Response.WriteAsync(WebScript.Js);
        });

        app.MapGet("/", ctx =>
        {
            ctx.Response.Redirect("/settings");
            return Task.CompletedTask;
        });

        // ---- sign in ---------------------------------------------------------------------------

        async Task SignInPage(HttpContext ctx, string? message = null, bool bad = false, string? username = null)
        {
            var accounts = web.Accounts.State();
            var notice = message ?? ctx.Request.Query["m"].ToString() switch
            {
                "pin" => "Your PIN was changed. Sign in again.",
                "account" => "An account was just made. Sign in with its username and password.",
                _ => null,
            };
            var body = new StringBuilder();
            if (accounts == AccountsState.None)
            {
                body.Append("<p>Type your parental PIN and the code shown on the TV (Settings, Web settings).</p>");
            }
            else if (accounts == AccountsState.Unreadable)
            {
                body.Append("<p>The web accounts can't be read. On the TV, open Settings, Web settings, Accounts.</p>");
            }
            else
            {
                body.Append("<p>Sign in with your username and password.</p>");
            }

            if (notice is not null)
            {
                body.Append("<p class=\"note").Append(bad ? " bad" : "").Append("\" role=\"status\">").Append(Enc(notice)).Append("</p>");
            }

            if (accounts == AccountsState.None)
            {
                body.Append("<form method=\"post\" action=\"/signin\" autocomplete=\"off\">").Append(Csrf(ctx))
                    .Append("<label>Parental PIN<input type=\"password\" name=\"pin\" inputmode=\"numeric\" maxlength=\"4\" autocomplete=\"off\" required autofocus></label>")
                    .Append("<label>Code from the TV<input type=\"text\" name=\"code\" inputmode=\"numeric\" maxlength=\"6\" autocomplete=\"off\" required></label>")
                    .Append("<button type=\"submit\">Sign in</button></form>");
            }
            else
            {
                body.Append("<form method=\"post\" action=\"/signin\">").Append(Csrf(ctx))
                    .Append("<label>Username<input type=\"text\" name=\"username\" maxlength=\"").Append(WebAccounts.MaxUsername).Append("\" autocomplete=\"username\" autocapitalize=\"none\" spellcheck=\"false\" value=\"").Append(Enc(username ?? "")).Append("\" required autofocus></label>")
                    .Append("<label>Password<input type=\"password\" name=\"password\" maxlength=\"").Append(WebAccounts.MaxPassword).Append("\" autocomplete=\"current-password\" required></label>")
                    .Append("<button type=\"submit\">Sign in</button></form>");
            }

            await Show(ctx, "Sign in", "signin", body.ToString());
        }

        void StartSession(HttpContext ctx, string token) =>
            ctx.Response.Cookies.Append(SessionCookie, token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Secure = false, // plain HTTP on the home network
                Path = "/",
                IsEssential = true,
            });

        app.MapGet("/signin", async ctx =>
        {
            if (web.IsOpen && web.Sessions.Get(ctx.Request.Cookies[SessionCookie]) is { } existing)
            {
                ctx.Response.Redirect(Carry(ctx, existing.Setup ? "/account/new" : "/settings"));
                return;
            }

            await SignInPage(ctx);
        });

        app.MapPost("/signin", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            if (form.ContainsKey("username"))
            {
                var typed = form["username"].ToString();
                var signed = web.SignInAccount(typed, form["password"].ToString());
                switch (signed.Outcome)
                {
                    case SignInOutcome.Ok:
                        StartSession(ctx, signed.Token!);
                        ctx.Response.Redirect("/settings");
                        return;
                    case SignInOutcome.AccountLocked:
                        await SignInPage(ctx, $"Too many tries. Try again in {PinFlowModel.Countdown(signed.Wait)}.", true, typed);
                        return;
                    case SignInOutcome.Off:
                        await SignInPage(ctx, "Web settings are turned off on the TV.", true);
                        return;
                    default:
                        await SignInPage(ctx, WebAccounts.WrongMessage, true, typed);
                        return;
                }
            }

            var result = web.SignIn(form["pin"].ToString(), form["code"].ToString());
            switch (result.Outcome)
            {
                case SignInOutcome.Ok:
                    // The first sign-in on a box with no accounts can only make the first account.
                    StartSession(ctx, result.Token!);
                    ctx.Response.Redirect("/account/new");
                    return;
                case SignInOutcome.UseAccount:
                    await SignInPage(ctx, "Sign in with your username and password.", true);
                    return;
                case SignInOutcome.PinLocked:
                    await SignInPage(ctx, $"Too many tries. Try again in {PinFlowModel.Countdown(result.Wait)}.", true);
                    return;
                case SignInOutcome.Throttled:
                    await SignInPage(ctx, $"Too many wrong codes. Wait {WaitText(result.Wait)} before you try again.", true);
                    return;
                case SignInOutcome.PinNotSet:
                    await SignInPage(ctx, "No PIN is set yet. Set the parental PIN on the TV first (Settings, Parental PIN).", true);
                    return;
                case SignInOutcome.PinUnreadable:
                    await SignInPage(ctx, "The PIN can't be checked right now.", true);
                    return;
                case SignInOutcome.Off:
                    await SignInPage(ctx, "Web settings are turned off on the TV.", true);
                    return;
                default:
                    await SignInPage(ctx, "That PIN or code didn't work. The code on the TV changes after it is used.", true);
                    return;
            }
        });

        // ---- the first account ------------------------------------------------------------------

        async Task NewAccountPage(HttpContext ctx, string? problem = null, string? username = null)
        {
            var body = new StringBuilder();
            body.Append("<p>Make the first web account. You will use this username and password to sign in from now on, instead of the PIN and the TV code.</p>");
            if (problem is not null)
            {
                body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(problem)).Append("</p>");
            }

            body.Append("<form method=\"post\" action=\"/account/new\">").Append(Csrf(ctx))
                .Append("<label>Username<input type=\"text\" name=\"username\" maxlength=\"").Append(WebAccounts.MaxUsername).Append("\" autocomplete=\"username\" autocapitalize=\"none\" spellcheck=\"false\" value=\"").Append(Enc(username ?? "")).Append("\" required autofocus></label>")
                .Append("<label>Password<input type=\"password\" name=\"password\" maxlength=\"").Append(WebAccounts.MaxPassword).Append("\" autocomplete=\"new-password\" required></label>")
                .Append("<label>Confirm password<input type=\"password\" name=\"confirm\" maxlength=\"").Append(WebAccounts.MaxPassword).Append("\" autocomplete=\"new-password\" required></label>")
                .Append("<p class=\"hint\">Letters, numbers, dots, dashes and underscores in the username (up to ").Append(WebAccounts.MaxUsername)
                .Append("). The password needs at least ").Append(WebAccounts.MinPassword).Append(" characters.</p>")
                .Append("<button type=\"submit\">Create account</button></form>");
            await Show(ctx, "Create your account", "setup", body.ToString());
        }

        app.MapGet("/account/new", ctx => NewAccountPage(ctx));

        app.MapPost("/account/new", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var username = form["username"].ToString();
            var password = form["password"].ToString();
            if (WebAccounts.CheckUsername(username) is { } badName)
            {
                await NewAccountPage(ctx, badName, username);
                return;
            }

            if (WebAccounts.CheckPassword(password) is { } badPassword)
            {
                await NewAccountPage(ctx, badPassword, username);
                return;
            }

            if (!string.Equals(password, form["confirm"].ToString(), StringComparison.Ordinal))
            {
                await NewAccountPage(ctx, "The two passwords don't match.", username);
                return;
            }

            var made = web.CreateFirstAccount(Token(ctx), username, password);
            switch (made.Outcome)
            {
                case FirstAccountOutcome.Ok:
                    StartSession(ctx, made.Token!);
                    web.Sessions.SetFlash(made.Token, "Your account is ready.", false);
                    ctx.Response.Redirect("/settings");
                    return;
                case FirstAccountOutcome.Invalid:
                    await NewAccountPage(ctx, made.Message, username);
                    return;
                case FirstAccountOutcome.AccountsExist:
                    ctx.Response.Cookies.Delete(SessionCookie, new CookieOptions { Path = "/" });
                    ctx.Response.Redirect(Carry(ctx, "/signin?m=account"));
                    return;
                case FirstAccountOutcome.Failed:
                    await NewAccountPage(ctx, made.Message ?? "The account could not be saved.", username);
                    return;
                default:
                    ctx.Response.Redirect("/signin");
                    return;
            }
        });

        app.MapGet("/signout", ctx =>
        {
            web.Sessions.End(ctx.Request.Cookies[SessionCookie]);
            ctx.Response.Cookies.Delete(SessionCookie, new CookieOptions { Path = "/" });
            ctx.Response.Redirect("/signin");
            return Task.CompletedTask;
        });

        // ---- settings home: the paged tile grid ------------------------------------------------

        app.MapGet("/settings", async ctx =>
        {
            var tiles = WebSettingsGrid.Tiles(shared.Roms is { GamesInstalled: true }, shared.Controls is not null);
            var q = ctx.Request.Query;
            var from = tiles.FirstOrDefault(t => t.Id == q["from"].ToString())?.Id;
            var pages = Couchbox.Launcher.Focus.SettingsGrid.WebPageCount(tiles.Count);
            // No page given: open on the page of the tile we came back from. A page that is given is read strictly.
            var page = !q.ContainsKey("page") && from is not null
                ? WebSettingsGrid.PageOf(tiles, from)
                : WebSettingsGrid.ParsePage(q["page"].ToString(), pages);
            await Show(ctx, "Settings", "settings", WebSettingsGrid.Render(tiles, page, from));
        });

        // ---- status ----------------------------------------------------------------------------

        app.MapGet("/status", async ctx =>
        {
            var ip = web.Address();
            var body = new StringBuilder();
            body.Append("<section><h2>This box</h2><dl><dt>Couchbox version</dt><dd>").Append(Enc(shared.Updates.CurrentVersion.ToString())).Append("</dd>")
                .Append("<dt>Address</dt><dd>").Append(Enc(web.NameAddress()));
            if (ip is not null)
            {
                body.Append("<br>http://").Append(Enc(ip));
            }

            body.Append("</dd></dl></section><section><h2>Network folders</h2>");
            var folders = await shared.Folders.ListAsync(ctx.RequestAborted);
            if (folders is null)
            {
                body.Append("<p>Network folders aren't available right now.</p>");
            }
            else if (folders.Length == 0)
            {
                body.Append("<p>No network folders have been added yet.</p>");
            }
            else
            {
                body.Append("<table><thead><tr><th>Folder</th><th>Status</th></tr></thead><tbody>");
                foreach (var f in folders)
                {
                    body.Append("<tr><td>").Append(Enc(f.Name)).Append("</td><td>").Append(StateText(f.State)).Append("</td></tr>");
                }

                body.Append("</tbody></table>");
            }

            body.Append("</section><section><h2>Diagnostic mode</h2><p>")
                .Append(shared.Remote.ReadStatus().IsActive(shared.Remote.Now) ? "Diagnostic mode is on." : "Diagnostic mode is off.")
                .Append(" <a href=\"/diagnostic\">Open</a></p></section>");
            await Show(ctx, "Status", "status", body.ToString());
        });

        // ---- network folders -------------------------------------------------------------------

        app.MapGet("/folders", async ctx =>
        {
            var folders = await shared.Folders.ListAsync(ctx.RequestAborted);
            var body = new StringBuilder();
            if (folders is null)
            {
                body.Append("<p>Network folders aren't available right now.</p>");
            }
            else if (folders.Length == 0)
            {
                body.Append("<p>You haven't added a network folder yet.</p>");
            }
            else
            {
                body.Append("<table><thead><tr><th>Name</th><th>Type</th><th>Access</th><th>Used for</th><th>Status</th><th>Sign-in</th><th></th></tr></thead><tbody>");
                var csrf = Csrf(ctx);
                foreach (var f in folders)
                {
                    var access = f.Access == FolderAccess.ReadWrite
                        ? $"<form method=\"post\" action=\"/folders/access\" class=\"inline\">{csrf}<input type=\"hidden\" name=\"id\" value=\"{Enc(f.Id)}\"><input type=\"hidden\" name=\"access\" value=\"{FolderAccess.ReadOnly}\"><button type=\"submit\" class=\"plain\">Change to Read only</button></form> "
                        : $"<a href=\"/folders/access?id={Uri.EscapeDataString(f.Id)}\">Change to Can change files</a> ";
                    body.Append("<tr><td>").Append(Enc(f.Name)).Append("</td><td>").Append(f.Type == FolderTypes.Nfs ? "NFS" : "Windows (SMB)")
                        .Append("</td><td>").Append(f.Access == FolderAccess.ReadWrite ? "Can change files" : "Read only")
                        .Append("</td><td>").Append(Enc(f.UsedFor ?? "")).Append("</td><td>").Append(StateText(f.State))
                        .Append("</td><td>").Append(f.HasSignIn ? "A password is saved" : "None")
                        .Append("</td><td>").Append(access).Append("<a href=\"/folders/remove?id=").Append(Uri.EscapeDataString(f.Id)).Append("\">Remove</a></td></tr>");
                }

                body.Append("</tbody></table>");
            }

            body.Append("<p><a class=\"button\" href=\"/folders/add\">Add a network folder</a></p>");
            await Show(ctx, "Network folders", "folders", body.ToString());
        });

        app.MapGet("/folders/remove", async ctx =>
        {
            var id = ctx.Request.Query["id"].ToString();
            var folders = await shared.Folders.ListAsync(ctx.RequestAborted);
            var folder = FolderValidator.ValidId(id) ? folders?.FirstOrDefault(f => f.Id == id) : null;
            if (folder is null)
            {
                Flash(ctx, "That folder isn't in the list any more.", true);
                ctx.Response.Redirect("/folders");
                return;
            }

            var body = $"<p>Remove <strong>{Enc(folder.Name)}</strong>? It disappears from the TV too. Nothing on the server is deleted.</p>"
                + $"<form method=\"post\" action=\"/folders/remove\">{Csrf(ctx)}<input type=\"hidden\" name=\"id\" value=\"{Enc(folder.Id)}\">"
                + "<button type=\"submit\" class=\"danger\">Remove</button> <a class=\"button plain\" href=\"/folders\">Cancel</a></form>";
            await Show(ctx, "Remove a folder", "folders", body);
        });

        app.MapPost("/folders/remove", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var id = form["id"].ToString();
            if (!FolderValidator.ValidId(id))
            {
                Flash(ctx, "Couldn't remove that folder.", true);
            }
            else
            {
                var name = (await shared.Folders.ListAsync(ctx.RequestAborted))?.FirstOrDefault(f => f.Id == id)?.Name ?? "The folder";
                var result = await shared.Folders.RemoveAsync(id, ctx.RequestAborted);
                if (result.Ok)
                {
                    shared.Changes.Notify();
                }

                Flash(ctx, result.Ok ? $"Removed {name}." : result.Message ?? "Couldn't remove that folder.", !result.Ok);
            }

            ctx.Response.Redirect("/folders");
        });

        app.MapGet("/folders/add", async ctx =>
        {
            var q = ctx.Request.Query;
            var draft = new FolderDraft
            {
                Type = q["type"] == FolderTypes.Nfs ? FolderTypes.Nfs : FolderTypes.Smb,
                Server = Clip(q["server"], FolderValidator.MaxServer),
                Folder = Clip(q["folder"], FolderValidator.MaxFolder),
                User = Clip(q["user"], FolderValidator.MaxUser),
            };
            // "Use this folder for Games": what it is used for, and so what apps may do there, start filled in.
            draft.UsedFor = UsedForValue(q["usedfor"].ToString());
            draft.Access = DefaultAccess(draft.UsedFor);
            var template = draft.UsedFor is null ? null : draft.UsedFor == FolderTemplate.Games.UsedFor ? FolderTemplate.Games : FolderTemplate.Media;
            draft.Name = template?.Name ?? LastSegment(draft.Folder);
            var hint = draft.Type == FolderTypes.Smb && draft.User.Length > 0 && draft.User != "guest"
                ? "Type the password for this user again to save the folder."
                : null;
            await Show(ctx, "Add a network folder", "folders", AddForm(Csrf(ctx), AssetV(), draft, NoErrors, null, hint));
        });

        app.MapPost("/folders/add", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var draft = new FolderDraft
            {
                Type = form["type"].ToString(),
                Name = form["name"].ToString(),
                Server = form["server"].ToString(),
                Folder = form["folder"].ToString(),
                User = form["user"].ToString(),
                Password = form["password"].ToString(),
                Access = form["access"].ToString(),
                UsedFor = UsedForValue(form["usedfor"].ToString()),
                Version = null,
            };
            var version = form["version"].ToString();
            if (version.Length > 0 && FolderValidator.ValidVersion(draft.Type, version))
            {
                draft.Version = version;
            }

            var testing = form["action"] == "test";
            var errors = testing ? FolderValidator.CheckForTest(draft.ToRequest("test")) : FolderValidator.CheckAll(draft.ToRequest("add"));
            if (errors.Count > 0)
            {
                await Show(ctx, "Add a network folder", "folders", AddForm(Csrf(ctx), AssetV(), draft, errors, null, null));
                return;
            }

            if (testing)
            {
                var result = await shared.Folders.TestAsync(draft, ctx.RequestAborted);
                if (result.Ok && result.Version is not null)
                {
                    draft.Version = result.Version;
                }

                var note = result.Ok
                    ? (result.Message ?? "Connected.") + (draft.Type == FolderTypes.Smb && draft.User != "guest" ? " Type the password again to save the folder." : "")
                    : result.Message ?? FolderSentences.NotFound;
                await Show(ctx, "Add a network folder", "folders", AddForm(Csrf(ctx), AssetV(), draft, NoErrors, (note, !result.Ok), null));
                return;
            }

            var added = await shared.Folders.AddAsync(draft, ctx.RequestAborted);
            if (added.Ok)
            {
                shared.Changes.Notify();
                Flash(ctx, $"Added {draft.Name.Trim()}.");
                ctx.Response.Redirect("/folders");
                return;
            }

            var problems = added.Errors ?? [];
            await Show(ctx, "Add a network folder", "folders",
                AddForm(Csrf(ctx), AssetV(), draft, problems, (added.Message ?? "Couldn't save that folder.", true), null), 200);
        });

        // Find on my network.
        app.MapPost("/folders/find/start", async ctx =>
        {
            var result = await shared.Folders.DiscoverAsync(ctx.RequestAborted);
            if (!result.Ok)
            {
                Flash(ctx, result.Message ?? "Couldn't look for servers right now.", true);
                ctx.Response.Redirect("/folders/add");
                return;
            }

            ctx.Response.Redirect("/folders/find");
        });

        app.MapGet("/folders/find", async ctx =>
        {
            var result = await shared.Folders.DiscoverResultAsync(ctx.RequestAborted);
            var body = new StringBuilder();
            string? head = null;
            if (!result.Ok)
            {
                body.Append("<p class=\"note bad\">").Append(Enc(result.Message ?? "Couldn't look for servers right now.")).Append("</p>");
            }
            else
            {
                var servers = result.Servers ?? [];
                var done = result.Done == true;
                if (!done)
                {
                    head = "<meta http-equiv=\"refresh\" content=\"2\">";
                    body.Append("<p>Looking for file servers on your network...</p>");
                }

                foreach (var s in servers)
                {
                    body.Append("<form method=\"post\" action=\"/folders/find/server\" class=\"row\">").Append(Csrf(ctx))
                        .Append("<input type=\"hidden\" name=\"server\" value=\"").Append(Enc(s.Address)).Append("\">")
                        .Append("<button type=\"submit\">").Append(Enc(s.Name)).Append(" (").Append(Enc(s.Address)).Append(")</button></form>");
                }

                if (done && servers.Length == 0)
                {
                    body.Append("<p>").Append(Enc(FolderSentences.NothingFound)).Append("</p>");
                }

                if (done)
                {
                    body.Append("<form method=\"post\" action=\"/folders/find/start\">").Append(Csrf(ctx))
                        .Append("<button type=\"submit\" class=\"plain\">Search again</button></form>");
                }
            }

            body.Append("<p><a href=\"/folders/add\">Type an address instead</a></p>");
            await Show(ctx, "Find on my network", "folders", body.ToString(), extraHead: head);
        });

        async Task Shares(HttpContext ctx, string server, string? user, string? password, bool askedSignIn)
        {
            if (FolderValidator.CheckServer(server) is not null)
            {
                Flash(ctx, "That doesn't look like a server name or address.", true);
                ctx.Response.Redirect("/folders/find");
                return;
            }

            var result = await shared.Folders.SharesAsync(server, user, password, ctx.RequestAborted);
            if (result.Ok && result.Shares is { Length: > 0 } names)
            {
                // A typed sign-in is kept in memory for the next clicks; the links carry a ticket, never the password.
                var ticket = string.IsNullOrEmpty(user) ? null : browseLogins.Add(Token(ctx), server, user, password ?? string.Empty);
                var body = new StringBuilder("<p>Choose the folder to open.</p><ul class=\"shares\">");
                foreach (var name in names)
                {
                    body.Append("<li><a href=\"").Append(Enc(BrowseUrl(server, name, string.Empty, ticket))).Append("\">").Append(Enc(name)).Append("</a></li>");
                }

                body.Append("</ul><p><a href=\"/folders/find\">Back to the servers</a></p>");
                await Show(ctx, "Folders on " + server, "folders", body.ToString());
                return;
            }

            if (result.Code == FolderCodes.WrongPassword)
            {
                var note = askedSignIn ? result.Message ?? FolderSentences.SignInFailed : null;
                var body = new StringBuilder();
                body.Append("<p>This server wants a user name and password.</p>");
                if (note is not null)
                {
                    body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(note)).Append("</p>");
                }

                body.Append("<form method=\"post\" action=\"/folders/find/shares\" autocomplete=\"off\">").Append(Csrf(ctx))
                    .Append("<input type=\"hidden\" name=\"server\" value=\"").Append(Enc(server)).Append("\">")
                    .Append("<label>User name<input type=\"text\" name=\"user\" maxlength=\"").Append(FolderValidator.MaxUser).Append("\" value=\"").Append(Enc(user ?? "")).Append("\" required></label>")
                    .Append("<label>Password<input type=\"password\" name=\"password\" maxlength=\"").Append(FolderValidator.MaxPassword).Append("\" autocomplete=\"off\" required></label>")
                    .Append("<button type=\"submit\">Look at the folders</button></form>")
                    .Append("<p><a href=\"/folders/find\">Back to the servers</a></p>");
                await Show(ctx, "Sign in to " + server, "folders", body.ToString());
                return;
            }

            Flash(ctx, result.Message ?? FolderSentences.NoShares, true);
            ctx.Response.Redirect("/folders/find");
        }

        app.MapPost("/folders/find/server", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            await Shares(ctx, form["server"].ToString(), null, null, askedSignIn: false);
        });

        app.MapPost("/folders/find/shares", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var user = form["user"].ToString();
            var password = form["password"].ToString();
            if (FolderValidator.CheckUser(user) is not null || FolderValidator.CheckPassword(password) is not null)
            {
                Flash(ctx, "Type the user name and password.", true);
                ctx.Response.Redirect("/folders/find");
                return;
            }

            await Shares(ctx, form["server"].ToString(), user, password, askedSignIn: true);
        });

        // Inside a share: one level at a time, down to any folder, and "Use this folder" at every level.
        async Task BrowsePage(HttpContext ctx, string server, string share, string path, string? ticket, string? signInNote)
        {
            if (FolderValidator.CheckServer(server) is not null || !SmbBrowse.TryParse(share, path, out var parts))
            {
                Flash(ctx, SmbBrowse.BadPathText, true);
                ctx.Response.Redirect("/folders/find");
                return;
            }

            var signedIn = browseLogins.TryGet(ticket, Token(ctx), server, out var user, out var password);
            if (!signedIn)
            {
                ticket = null;
                user = "guest";
                password = string.Empty;
            }

            var result = await shared.Folders.BrowseAsync(server, share, path, user, password, ctx.RequestAborted);
            var title = SmbBrowse.Title(share, parts);
            var body = new StringBuilder();
            if (!result.Ok && result.Code == FolderCodes.WrongPassword)
            {
                // The share list was open to guests, this folder is not (or the sign-in was refused): ask who is looking.
                var note = signInNote ?? (signedIn ? "That user name or password didn't work, or it isn't allowed to open this folder." : null);
                body.Append("<p>This folder wants a user name and password.</p>");
                if (note is not null)
                {
                    body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(note)).Append("</p>");
                }

                body.Append("<form method=\"post\" action=\"/folders/browse/signin\" autocomplete=\"off\">").Append(Csrf(ctx))
                    .Append("<input type=\"hidden\" name=\"server\" value=\"").Append(Enc(server)).Append("\">")
                    .Append("<input type=\"hidden\" name=\"share\" value=\"").Append(Enc(share)).Append("\">")
                    .Append("<input type=\"hidden\" name=\"path\" value=\"").Append(Enc(path)).Append("\">")
                    .Append("<label>User name<input type=\"text\" name=\"user\" maxlength=\"").Append(FolderValidator.MaxUser).Append("\" value=\"").Append(Enc(signedIn ? user : "")).Append("\" required></label>")
                    .Append("<label>Password<input type=\"password\" name=\"password\" maxlength=\"").Append(FolderValidator.MaxPassword).Append("\" autocomplete=\"off\" required></label>")
                    .Append("<button type=\"submit\">Open the folder</button></form>")
                    .Append("<p><a href=\"/folders/find\">Back to the servers</a></p>");
                await Show(ctx, "Sign in to " + server, "folders", body.ToString());
                return;
            }

            // Breadcrumb: the share, then each folder below it; every part but the last is a link.
            body.Append("<p class=\"crumbs\"><a href=\"/folders/find\">Servers</a>");
            for (var i = 0; i <= parts.Length; i++)
            {
                var label = i == 0 ? share : parts[i - 1];
                body.Append(" &gt; ");
                if (i == parts.Length)
                {
                    body.Append("<strong>").Append(Enc(label)).Append("</strong>");
                }
                else
                {
                    body.Append("<a href=\"").Append(Enc(BrowseUrl(server, share, string.Join('/', parts.Take(i)), ticket))).Append("\">").Append(Enc(label)).Append("</a>");
                }
            }

            body.Append("</p>");
            if (!result.Ok)
            {
                body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(result.Message ?? SmbBrowse.FailedText)).Append("</p>");
                var up = parts.Length == 0 ? "/folders/find" : BrowseUrl(server, share, string.Join('/', parts.Take(parts.Length - 1)), ticket);
                body.Append("<p><a href=\"").Append(Enc(up)).Append("\">Go back</a></p>");
                await Show(ctx, title, "folders", body.ToString());
                return;
            }

            var folder = SmbBrowse.FolderPath(share, parts);
            var addBase = "/folders/add?type=smb&server=" + Uri.EscapeDataString(server) + "&folder=" + Uri.EscapeDataString(folder)
                + "&user=" + Uri.EscapeDataString(user);
            body.Append("<section><h2>Use this folder</h2><p>")
                .Append("<a class=\"button\" href=\"").Append(Enc(addBase)).Append("\">Use this folder</a> ")
                .Append("<a class=\"button plain\" href=\"").Append(Enc(addBase + "&usedfor=games")).Append("\">for Games</a> ")
                .Append("<a class=\"button plain\" href=\"").Append(Enc(addBase + "&usedfor=media")).Append("\">for movies, shows and music</a></p></section>");
            var dirs = result.Dirs ?? [];
            if (dirs.Length == 0)
            {
                body.Append("<p>").Append(Enc(result.Message ?? SmbBrowse.EmptyText)).Append("</p>");
            }
            else
            {
                body.Append("<p>Open a folder inside it:</p><ul class=\"shares\">");
                foreach (var name in dirs)
                {
                    body.Append("<li><a href=\"").Append(Enc(BrowseUrl(server, share, string.Join('/', parts.Append(name)), ticket))).Append("\">").Append(Enc(name)).Append("</a></li>");
                }

                body.Append("</ul>");
                if (result.More == true)
                {
                    body.Append("<p class=\"note\">Only the first ").Append(SmbBrowse.MaxListed).Append(" folders are shown.</p>");
                }
            }

            var back = parts.Length == 0 ? "/folders/find" : BrowseUrl(server, share, string.Join('/', parts.Take(parts.Length - 1)), ticket);
            body.Append("<p><a href=\"").Append(Enc(back)).Append("\">").Append(parts.Length == 0 ? "Back to the servers" : "Up one level").Append("</a></p>");
            await Show(ctx, title, "folders", body.ToString());
        }

        app.MapGet("/folders/browse", async ctx =>
        {
            var q = ctx.Request.Query;
            await BrowsePage(ctx, Clip(q["server"], FolderValidator.MaxServer), Clip(q["share"], FolderValidator.MaxFolder),
                Clip(q["path"], FolderValidator.MaxFolder), Clip(q["t"], 64), null);
        });

        app.MapPost("/folders/browse/signin", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var server = form["server"].ToString();
            var user = form["user"].ToString();
            var password = form["password"].ToString();
            if (FolderValidator.CheckServer(server) is not null)
            {
                Flash(ctx, "That doesn't look like a server name or address.", true);
                ctx.Response.Redirect("/folders/find");
                return;
            }

            if (FolderValidator.CheckUser(user) is not null || FolderValidator.CheckPassword(password) is not null)
            {
                await BrowsePage(ctx, server, form["share"].ToString(), form["path"].ToString(), null, "Type the user name and password.");
                return;
            }

            var ticket = browseLogins.Add(Token(ctx), server, user, password);
            ctx.Response.Redirect(BrowseUrl(server, form["share"].ToString(), form["path"].ToString(), ticket));
        });

        // ---- change access ---------------------------------------------------------------------

        app.MapGet("/folders/access", async ctx =>
        {
            var id = ctx.Request.Query["id"].ToString();
            var folders = await shared.Folders.ListAsync(ctx.RequestAborted);
            var folder = FolderValidator.ValidId(id) ? folders?.FirstOrDefault(f => f.Id == id) : null;
            if (folder is null)
            {
                Flash(ctx, "That folder isn't in the list any more.", true);
                ctx.Response.Redirect("/folders");
                return;
            }

            var body = $"<p>Let apps change files in <strong>{Enc(folder.Name)}</strong>? Apps could change or delete files in this folder. Read only is safer.</p>"
                + $"<form method=\"post\" action=\"/folders/access\">{Csrf(ctx)}<input type=\"hidden\" name=\"id\" value=\"{Enc(folder.Id)}\">"
                + $"<input type=\"hidden\" name=\"access\" value=\"{FolderAccess.ReadWrite}\">"
                + "<button type=\"submit\" class=\"danger\">Yes, let apps change files</button> <a class=\"button plain\" href=\"/folders\">No, keep it read only</a></form>";
            await Show(ctx, "Change access", "folders", body);
        });

        app.MapPost("/folders/access", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var id = form["id"].ToString();
            var access = form["access"].ToString();
            if (!FolderValidator.ValidId(id) || !FolderAccess.Valid(access))
            {
                Flash(ctx, "Couldn't change that folder.", true);
            }
            else
            {
                var name = (await shared.Folders.ListAsync(ctx.RequestAborted))?.FirstOrDefault(f => f.Id == id)?.Name ?? "The folder";
                var result = await shared.Folders.SetAccessAsync(id, access, ctx.RequestAborted);
                if (result.Ok)
                {
                    shared.Changes.Notify();
                }

                Flash(
                    ctx,
                    result.Ok
                        ? access == FolderAccess.ReadWrite ? $"{name} can now change files." : $"{name} is now read only."
                        : result.Message ?? "Couldn't change that folder.",
                    !result.Ok);
            }

            ctx.Response.Redirect("/folders");
        });

        // ---- background picture ------------------------------------------------------------------

        async Task BackgroundPage(HttpContext ctx)
        {
            // The preview shows what Home shows now (a rotated picture, or the single one); Reset is about the single one.
            var shown = shared.Look.Current is not null;
            var has = shared.Look.Single is not null;
            var body = new StringBuilder("<section>");
            body.Append(shown
                ? "<p><img class=\"preview\" src=\"/background/current\" alt=\"The current background picture\"></p>"
                : "<p>No picture is set. Couchbox uses its plain background.</p>");
            body.Append("<form method=\"post\" action=\"/background/upload\" enctype=\"multipart/form-data\">").Append(Csrf(ctx))
                .Append("<label>Choose a picture<input type=\"file\" name=\"picture\" accept=\"image/png,image/jpeg\" required></label>")
                .Append("<button type=\"submit\">Use this picture</button></form>")
                .Append("<p class=\"hint\">PNG or JPG, up to 12 MB. Big pictures are made smaller to fit the TV.</p>");
            if (has)
            {
                body.Append("<form method=\"post\" action=\"/background/reset\">").Append(Csrf(ctx))
                    .Append("<button type=\"submit\" class=\"plain\">Reset to default</button></form>");
            }

            body.Append("</section>");
            if (shared.Rotation is { } rotation)
            {
                var settings = rotation.Settings;
                body.Append(WebRotationHtml.Settings(settings, rotation.Keys, rotation.StatusLine, Csrf(ctx)));
                var names = settings.HasFolder ? await rotation.Folders.ThemeFoldersAsync(ctx.RequestAborted) : null;
                body.Append(WebRotationHtml.Folders(settings, names, Csrf(ctx)));
                body.Append(WebRotationHtml.KeyBox(RotationKeyKind.Unsplash, rotation.Keys, Csrf(ctx)));
                body.Append(WebRotationHtml.KeyBox(RotationKeyKind.Pexels, rotation.Keys, Csrf(ctx)));
            }

            await Show(ctx, "Background", "background", body.ToString());
        }

        app.MapGet("/background", ctx => BackgroundPage(ctx));

        app.MapGet("/background/current", ctx =>
        {
            // Behind the session, so never kept by a shared cache; the TV's own endpoint says no-cache instead.
            ctx.Response.OnStarting(() =>
            {
                ctx.Response.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return LookEndpoint.ServeAsync(ctx, shared.Look);
        });

        app.MapPost("/background/upload", async ctx =>
        {
            try
            {
                var form = await ctx.Request.ReadFormAsync();
                var file = form.Files.GetFile("picture");
                if (file is null || file.Length == 0)
                {
                    Flash(ctx, "Please choose a picture first.", true);
                }
                else if (file.Length > BackgroundImage.MaxFileBytes + UploadFileSlack)
                {
                    Flash(ctx, LookText.For(LookFailure.TooBigFile), true);
                }
                else
                {
                    var bytes = new byte[file.Length];
                    await using (var input = file.OpenReadStream())
                    {
                        await input.ReadExactlyAsync(bytes);
                    }

                    var failure = await shared.Look.SaveAsync(bytes);
                    if (failure == LookFailure.None)
                    {
                        Flash(ctx, "Background changed. The TV shows it on Home.");
                    }
                    else
                    {
                        Flash(ctx, LookText.For(failure), true);
                    }
                }
            }
            catch (InvalidDataException)
            {
                // A multipart body that is cut short or has a part over the limit.
                Flash(ctx, LookText.For(LookFailure.TooBigFile), true);
            }

            SeeOther(ctx, "/background");
        });

        app.MapPost("/background/reset", async ctx =>
        {
            await shared.Look.ResetAsync();
            Flash(ctx, "Background reset to the default.");
            SeeOther(ctx, "/background");
        });

        // ---- rotating backgrounds ------------------------------------------------------------------
        // Every change goes through RotationControl, the same rules as the TV. A key is never echoed back.

        app.MapPost("/background/rotation", async ctx =>
        {
            if (shared.Rotation is not { } rotation)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var form = await ctx.Request.ReadFormAsync();
            var frequency = Enum.TryParse<RotationFrequency>(form["freq"].ToString(), out var f) && Enum.IsDefined(f) ? f : rotation.Settings.Frequency;
            var sources = form["src"].Select(v => Enum.TryParse<RotationSourceKind>(v, out var k) && Enum.IsDefined(k) ? (RotationSourceKind?)k : null).OfType<RotationSourceKind>();
            var error = rotation.Apply(form["enabled"].ToString() == "1", frequency, sources, form["theme"].Select(v => v ?? ""), form["word"].ToString());
            if (error is null)
            {
                Flash(ctx, "Rotating backgrounds saved.");
            }
            else
            {
                Flash(ctx, error, true);
            }

            SeeOther(ctx, "/background");
        });

        app.MapPost("/background/folders", async ctx =>
        {
            if (shared.Rotation is not { } rotation)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var form = await ctx.Request.ReadFormAsync();
            // Only names that really are folders inside the pictures folder are kept.
            var names = await rotation.Folders.ThemeFoldersAsync(ctx.RequestAborted);
            if (names is null)
            {
                Flash(ctx, PicturesFolderService.CouldNotOpenText, true);
            }
            else
            {
                rotation.SetFolderThemes(form["fold"].Select(v => v ?? "").Where(names.Contains));
                Flash(ctx, "Theme folders saved.");
            }

            SeeOther(ctx, "/background");
        });

        async Task BadPicturesFolder(HttpContext ctx, string text) =>
            await Show(ctx, "Choose the pictures folder", "background", $"<p class=\"note bad\" role=\"status\">{Enc(text)}</p><p><a class=\"button plain\" href=\"/background\">Back to Background</a></p>", StatusCodes.Status400BadRequest);

        app.MapGet("/background/folder", async ctx =>
        {
            if (shared.Rotation is not { } rotation)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var f = ctx.Request.Query["f"].ToString();
            var p = ctx.Request.Query["p"].ToString();
            var body = new StringBuilder("<section>");
            if (f.Length == 0)
            {
                body.Append("<h2>Network folders</h2>");
                var items = await rotation.Folders.OnlineFoldersAsync(ctx.RequestAborted);
                if (items.Count == 0)
                {
                    body.Append("<p>").Append(Enc(BackgroundViewModel.NoFoldersText)).Append("</p>");
                }

                body.Append("<ul>");
                foreach (var item in items)
                {
                    body.Append("<li><a href=\"").Append(Enc(WebRotationHtml.FolderLink(item.Id, ""))).Append("\">").Append(Enc(item.Name)).Append("</a></li>");
                }

                body.Append("</ul><p><a class=\"button plain\" href=\"/background\">Back</a></p></section>");
                await Show(ctx, "Choose the pictures folder", "background", body.ToString());
                return;
            }

            if (!RomsPath.IsSafeRelative(p, allowRoot: true) || await rotation.Folders.FindAsync(f, ctx.RequestAborted) is not { } folder)
            {
                await BadPicturesFolder(ctx, "That folder can't be used.");
                return;
            }

            var listing = await rotation.Folders.ListAsync(folder, p, ctx.RequestAborted);
            if (listing is not { } found)
            {
                body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(PicturesFolderService.CouldNotOpenText)).Append("</p></section>");
                await Show(ctx, "Choose the pictures folder", "background", body.ToString());
                return;
            }

            body.Append("<h2>").Append(Enc(p.Length == 0 ? folder.Name : folder.Name + " / " + p.Replace("/", " / "))).Append("</h2>")
                .Append("<form method=\"post\" action=\"/background/folder/use\">").Append(Csrf(ctx))
                .Append("<input type=\"hidden\" name=\"f\" value=\"").Append(Enc(folder.Id)).Append("\">")
                .Append("<input type=\"hidden\" name=\"p\" value=\"").Append(Enc(p)).Append("\">")
                .Append("<button type=\"submit\">Use this folder</button></form><ul>");
            foreach (var name in found.Names)
            {
                body.Append("<li><a href=\"").Append(Enc(WebRotationHtml.FolderLink(folder.Id, RomsPath.Join(p, name)))).Append("\">").Append(Enc(name)).Append("</a></li>");
            }

            body.Append("</ul>");
            if (found.Truncated)
            {
                body.Append("<p class=\"hint\">Showing the first 500.</p>");
            }

            var up = p.Contains('/') ? WebRotationHtml.FolderLink(folder.Id, p[..p.LastIndexOf('/')]) : p.Length > 0 ? WebRotationHtml.FolderLink(folder.Id, "") : "/background/folder";
            body.Append("<p><a class=\"button plain\" href=\"").Append(Enc(up)).Append("\">Back</a></p></section>");
            await Show(ctx, "Choose the pictures folder", "background", body.ToString());
        });

        app.MapPost("/background/folder/use", async ctx =>
        {
            if (shared.Rotation is not { } rotation)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var form = await ctx.Request.ReadFormAsync();
            var p = form["p"].ToString();
            if (!RomsPath.IsSafeRelative(p, allowRoot: true) || !await rotation.Folders.UseAsync(form["f"].ToString(), p, ctx.RequestAborted))
            {
                Flash(ctx, "That folder can't be used.", true);
            }
            else
            {
                Flash(ctx, PicturesFolderService.SavedText);
            }

            SeeOther(ctx, "/background");
        });

        app.MapPost("/background/key", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            if (shared.Rotation is not { } rotation || WebRotationHtml.KindFrom(form["kind"].ToString()) is not { } kind)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var result = await rotation.SaveKeyAsync(kind, form["key"].ToString(), ctx.RequestAborted);
            Flash(ctx, result.Message, !result.Saved);
            SeeOther(ctx, "/background");
        });

        app.MapPost("/background/key/remove", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            if (shared.Rotation is not { } rotation || WebRotationHtml.KindFrom(form["kind"].ToString()) is not { } kind)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            rotation.RemoveKey(kind);
            Flash(ctx, kind + " key removed.");
            SeeOther(ctx, "/background");
        });

        // ---- games: the ROMs folder ----------------------------------------------------------------
        // Only while the Games app is installed. f is checked against the online Games folders and p against the one
        // path-safety helper on every request; the page never shows a mount path.

        async Task BadRoms(HttpContext ctx, string text)
        {
            await Show(ctx, "ROMs folder", "games", $"<p class=\"note bad\" role=\"status\">{Enc(text)}</p><p><a class=\"button plain\" href=\"/games\">Back to Retro Games</a></p>", StatusCodes.Status400BadRequest);
        }

        static string RomsLink(string folderId, string path) =>
            "/games/roms?f=" + Uri.EscapeDataString(folderId) + (path.Length > 0 ? "&p=" + Uri.EscapeDataString(path) : "");

        WebGamesLibrary.Map(app, shared, Csrf, Show, (ctx, text, error) => Flash(ctx, text, error));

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
            await Show(ctx, "Retro Games", "games", body.ToString());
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
                await Show(ctx, "Choose ROMs folder", "games", body.ToString());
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
                await Show(ctx, "Choose ROMs folder", "games", body.ToString());
                return;
            }

            body.Append("<h2>").Append(Enc(p.Length == 0 ? folder.Name : folder.Name + " / " + p.Replace("/", " / "))).Append("</h2>");
            if (p.Length > 0)
            {
                body.Append("<form method=\"post\" action=\"/games/roms/use\">").Append(Csrf(ctx))
                    .Append("<input type=\"hidden\" name=\"f\" value=\"").Append(Enc(folder.Id)).Append("\">")
                    .Append("<input type=\"hidden\" name=\"p\" value=\"").Append(Enc(p)).Append("\">")
                    .Append("<button type=\"submit\">Use this folder</button></form>");
            }
            else if (!listing.HasRomsChild)
            {
                if (folder.Access == FolderAccess.ReadWrite)
                {
                    body.Append("<form method=\"post\" action=\"/games/roms/create\">").Append(Csrf(ctx))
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
            await Show(ctx, "Choose ROMs folder", "games", body.ToString());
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

            Flash(ctx, RomsFolderService.SavedText);
            SeeOther(ctx, "/games");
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
                    SeeOther(ctx, RomsLink(f, RomsFolderService.RomsName));
                    break;
                case RomsOutcome.ReadOnly:
                    Flash(ctx, RomsFolderService.ReadOnlyText, true);
                    SeeOther(ctx, RomsLink(f, ""));
                    break;
                default:
                    await BadRoms(ctx, "That folder can't be used.");
                    break;
            }
        });

        // ---- updates ---------------------------------------------------------------------------

        app.MapGet("/updates", async ctx =>
        {
            var updates = shared.Updates;
            updates.Refresh();
            var body = new StringBuilder();
            body.Append("<p>Version ").Append(Enc(updates.CurrentVersion.ToString())).Append("</p>");
            if (updates.Status.HasPercent)
            {
                // The status bar is the progress bar: the message sits on a fill that grows (see WebStyle.Fills).
                body.Append("<p class=\"note progress fill-").Append(updates.Status.ClampedPercent).Append("\" role=\"status\">")
                    .Append("<span role=\"progressbar\" aria-label=\"Update progress\" aria-valuemin=\"0\" aria-valuemax=\"100\" aria-valuenow=\"")
                    .Append(updates.Status.ClampedPercent).Append("\">").Append(Enc(updates.Message)).Append("</span></p>");
            }
            else
            {
                body.Append("<p class=\"note\" role=\"status\">").Append(Enc(updates.Message)).Append("</p>");
            }

            if (updates.AppLines is { Count: > 0 } appLines)
            {
                body.Append("<ul class=\"app-updates\" aria-label=\"App updates\">");
                foreach (var line in appLines)
                {
                    body.Append("<li>").Append(Enc(line)).Append("</li>");
                }

                body.Append("</ul>");
            }

            if (updates.Status is { State: UpdateState.Available, Notes: { Count: > 0 } notes })
            {
                body.Append("<section class=\"whatsnew\">");
                if (notes.Count == 1)
                {
                    body.Append("<h2>What's new in ").Append(Enc(notes[0].Version)).Append("</h2>");
                }
                else
                {
                    body.Append("<h2>What's new</h2>");
                }

                foreach (var version in notes)
                {
                    if (notes.Count > 1)
                    {
                        body.Append("<h3>Version ").Append(Enc(version.Version)).Append("</h3>");
                    }

                    body.Append("<ul>");
                    foreach (var item in version.Items)
                    {
                        body.Append("<li>").Append(Enc(item)).Append("</li>");
                    }

                    body.Append("</ul>");
                }

                body.Append("</section>");
            }

            body.Append("<form method=\"post\" action=\"/updates/check\" class=\"inline\">").Append(Csrf(ctx))
                .Append("<button type=\"submit\">Check for updates</button></form> ")
                .Append("<a class=\"button\" href=\"/updates/update\">Update now</a>");
            await Show(ctx, "Updates", "updates", body.ToString(), extraHead: updates.Busy ? "<meta http-equiv=\"refresh\" content=\"2\">" : null);
        });

        app.MapPost("/updates/check", ctx =>
        {
            // Same in-process check the TV runs; it takes a while, so the page watches it.
            _ = shared.Updates.CheckAsync();
            ctx.Response.Redirect("/updates");
            return Task.CompletedTask;
        });

        app.MapGet("/updates/update", async ctx =>
        {
            var apps = shared.Updates.Apps.Pending;
            var appsOnly = apps.Count > 0 && shared.Updates.Status.State == UpdateState.UpToDate;
            var list = apps.Count == 0 ? string.Empty
                : "<p>Apps to update first:</p><ul class=\"app-updates\">" + string.Concat(apps.Select(a => "<li>" + Enc(a.Line) + "</li>")) + "</ul>";
            var body = list + (appsOnly
                    ? "<p>The box does not restart.</p>"
                    : "<p><strong>This restarts the box.</strong> Whatever is playing on the TV stops.</p>")
                + $"<form method=\"post\" action=\"/updates/update\">{Csrf(ctx)}<button type=\"submit\" class=\"danger\">Update now</button> "
                + "<a class=\"button plain\" href=\"/updates\">Cancel</a></form>";
            await Show(ctx, "Update now", "updates", body);
        });

        app.MapPost("/updates/update", async ctx =>
        {
            await shared.Updates.UpdateNowAsync();
            ctx.Response.Redirect("/updates");
        });

        // ---- controllers: what each button choice does, and the same settings the TV has -------------

        app.MapGet("/controllers", async ctx =>
        {
            if (shared.Controls is not { } controls)
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await Show(ctx, "Controllers", "controllers", WebControllersPage.Render(controls, shared.Leave, shared.Roms is { GamesInstalled: true }, Csrf(ctx)));
        });

        // Each form changes one thing in the store the TV uses; a refused form changes nothing and says why.
        void MapControllersPost(string path, Func<WebShared, IFormCollection, string?> save) =>
            app.MapPost(path, async ctx =>
            {
                if (shared.Controls is null)
                {
                    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                var problem = save(shared, await ctx.Request.ReadFormAsync());
                Flash(ctx, problem ?? WebControllersPage.SavedText, problem is not null);
                SeeOther(ctx, "/controllers");
            });

        MapControllersPost(WebControllersPage.LeavePath, (s, form) =>
            s.Roms is { GamesInstalled: true } && s.Leave is { } leave ? WebControllersPage.SaveLeave(leave, form) : WebControllersPage.UnknownText);
        MapControllersPost(WebControllersPage.PadPath, (s, form) => WebControllersPage.SaveButtons(s.Controls!, pad: true, form));
        MapControllersPost(WebControllersPage.MousePath, (s, form) => WebControllersPage.SaveButtons(s.Controls!, pad: false, form));

        // ---- parental PIN ----------------------------------------------------------------------

        async Task PinPage(HttpContext ctx, string? message = null)
        {
            var body = new StringBuilder();
            if (message is not null)
            {
                body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(message)).Append("</p>");
            }

            body.Append("<p>Change the parental PIN. You will sign in again afterwards.</p>")
                .Append("<form method=\"post\" action=\"/pin\" autocomplete=\"off\">").Append(Csrf(ctx))
                .Append("<label>Current PIN<input type=\"password\" name=\"current\" inputmode=\"numeric\" maxlength=\"4\" autocomplete=\"off\" required></label>")
                .Append("<label>New PIN (4 digits)<input type=\"password\" name=\"next\" inputmode=\"numeric\" maxlength=\"4\" autocomplete=\"off\" required></label>")
                .Append("<label>New PIN again<input type=\"password\" name=\"again\" inputmode=\"numeric\" maxlength=\"4\" autocomplete=\"off\" required></label>")
                .Append("<button type=\"submit\">Change PIN</button></form>");
            await Show(ctx, "Parental PIN", "pin", body.ToString());
        }

        app.MapGet("/pin", ctx => PinPage(ctx));

        app.MapPost("/pin", async ctx =>
        {
            var form = await ctx.Request.ReadFormAsync();
            string current = form["current"].ToString(), next = form["next"].ToString(), again = form["again"].ToString();
            if (!PinStore.IsValidPin(current) || !PinStore.IsValidPin(next))
            {
                await PinPage(ctx, "A PIN is exactly 4 digits.");
                return;
            }

            if (next != again)
            {
                await PinPage(ctx, "The two new PINs are not the same.");
                return;
            }

            switch (shared.Pin.Change(current, next))
            {
                case PinResult.Correct:
                    // PinStore.PinChanged has already ended every sign-in, this one too.
                    web.Sessions.EndAll();
                    ctx.Response.Cookies.Delete(SessionCookie, new CookieOptions { Path = "/" });
                    ctx.Response.Redirect("/signin?m=pin");
                    return;
                case PinResult.Wrong:
                    await PinPage(ctx, "The current PIN is not right.");
                    return;
                case PinResult.Locked:
                    await PinPage(ctx, $"Too many tries. Try again in {PinFlowModel.Countdown(shared.Pin.Status().Remaining)}.");
                    return;
                default:
                    await PinPage(ctx, "The PIN can't be changed right now.");
                    return;
            }
        });

        // ---- Diagnostic mode -------------------------------------------------------------------

        // The same RemoteMode the TV page uses, so both always agree. Turning on needs the parental PIN again
        // (same PinStore check and lockout as the PIN page); turning off needs only the sign-in.
        static void SeeOther(HttpContext ctx, string target)
        {
            ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
            ctx.Response.Headers.Location = target;
        }

        async Task DiagnosticPage(HttpContext ctx, string? message = null)
        {
            var remote = shared.Remote;
            var status = remote.ReadStatus();
            var on = status.IsActive(remote.Now);
            var body = new StringBuilder();
            if (message is not null)
            {
                body.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(message)).Append("</p>");
            }

            // ?w=on / ?w=off only means "a request was just sent"; it is shown only while the helper has not yet caught up.
            var waiting = ctx.Request.Query["w"].ToString();
            if ((waiting == "on" && !on) || (waiting == "off" && on))
            {
                body.Append("<p class=\"note\" role=\"status\">").Append(waiting == "on" ? "Turning on..." : "Turning off...")
                    .Append("</p><p><a class=\"button plain\" href=\"/diagnostic?w=").Append(waiting).Append("\">Check again</a></p>");
            }

            body.Append("<section><h2>").Append(on ? "Diagnostic mode is on" : "Diagnostic mode is off").Append("</h2>");
            if (on)
            {
                body.Append("<p>Time left: ").Append(Enc(RemoteMode.FormatLeft(status.TimeLeft(remote.Now)))).Append("</p>");
            }

            body.Append("<p>").Append(Enc(RemoteMode.Explanation)).Append("</p>");
            if (on)
            {
                body.Append("<form method=\"post\" action=\"/diagnostic/off\">").Append(Csrf(ctx))
                    .Append("<button type=\"submit\" class=\"danger\">Turn off now</button></form>");
            }
            else
            {
                body.Append("<form method=\"post\" action=\"/diagnostic/on\" autocomplete=\"off\">").Append(Csrf(ctx))
                    .Append("<label>How long<select name=\"hours\">");
                foreach (var h in RemoteMode.Hours)
                {
                    body.Append(Option(h.ToString(), $"{h} hours", h == 12));
                }

                body.Append("</select></label>")
                    .Append("<label>Parental PIN<input type=\"password\" name=\"pin\" inputmode=\"numeric\" maxlength=\"4\" autocomplete=\"off\" required></label>")
                    .Append("<button type=\"submit\">Turn on</button></form>");
            }

            body.Append("</section>");
            await Show(ctx, "Diagnostic mode", "diagnostic", body.ToString());
        }

        app.MapGet("/diagnostic", ctx => DiagnosticPage(ctx));

        app.MapPost("/diagnostic/on", async ctx =>
        {
            var remote = shared.Remote;
            // Already on: nothing is sent, so it can never shorten or extend the time that is running.
            if (remote.ReadStatus().IsActive(remote.Now))
            {
                Flash(ctx, "Diagnostic mode is already on.");
                SeeOther(ctx, "/diagnostic");
                return;
            }

            var form = await ctx.Request.ReadFormAsync();
            var typed = form["hours"].ToString();
            if (typed.Length is 0 or > 2 || !typed.All(char.IsAsciiDigit) || !int.TryParse(typed, out var hours) || !RemoteMode.Hours.Contains(hours))
            {
                await DiagnosticPage(ctx, "Choose 2, 12 or 24 hours.");
                return;
            }

            var pin = form["pin"].ToString();
            if (!PinStore.IsValidPin(pin))
            {
                await DiagnosticPage(ctx, "A PIN is exactly 4 digits.");
                return;
            }

            switch (shared.Pin.Verify(pin))
            {
                case PinResult.Correct:
                    if (!remote.Request(hours))
                    {
                        await DiagnosticPage(ctx, "Could not send the request. Try again.");
                        return;
                    }

                    SeeOther(ctx, "/diagnostic?w=on");
                    return;
                case PinResult.Wrong:
                    await DiagnosticPage(ctx, "That PIN is not right.");
                    return;
                case PinResult.Locked:
                    await DiagnosticPage(ctx, $"Too many tries. Try again in {PinFlowModel.Countdown(shared.Pin.Status().Remaining)}.");
                    return;
                default:
                    await DiagnosticPage(ctx, "The PIN can't be checked right now.");
                    return;
            }
        });

        app.MapPost("/diagnostic/off", async ctx =>
        {
            if (!shared.Remote.Request(null))
            {
                await DiagnosticPage(ctx, "Could not send the request. Try again.");
                return;
            }

            SeeOther(ctx, "/diagnostic?w=off");
        });
    }

    private static readonly Dictionary<string, string> NoErrors = [];

    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    private static string Clip(string? text, int max) => text is null ? string.Empty : text.Length <= max ? text : text[..max];

    private static string StateText(FolderState state) => state switch
    {
        FolderState.Online => "Online",
        FolderState.Checking => "Checking",
        FolderState.WrongPassword => "Offline (wrong password)",
        FolderState.AccessDenied => "Offline (no permission)",
        _ => "Offline",
    };

    /// <summary>Games write next to their files (saves, settings); everything else is only looked at. The form still lets the person choose.</summary>
    internal static string DefaultAccess(string? usedFor) =>
        string.Equals(usedFor, FolderTemplate.Games.UsedFor, StringComparison.Ordinal) ? FolderAccess.ReadWrite : FolderAccess.ReadOnly;

    private static string LastSegment(string folder) =>
        folder.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() is { } last && last.Length <= FolderValidator.MaxName ? last : string.Empty;

    private static string WaitText(TimeSpan wait)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes));
        return minutes == 1 ? "1 minute" : $"{minutes} minutes";
    }

    private static string BrowseUrl(string server, string share, string path, string? ticket) =>
        "/folders/browse?server=" + Uri.EscapeDataString(server) + "&share=" + Uri.EscapeDataString(share)
        + (path.Length > 0 ? "&path=" + Uri.EscapeDataString(path) : string.Empty)
        + (string.IsNullOrEmpty(ticket) ? string.Empty : "&t=" + ticket);

    private static string? UsedForValue(string key) => key switch
    {
        "games" => FolderTemplate.Games.UsedFor,
        "media" => FolderTemplate.Media.UsedFor,
        _ => null,
    };

    private static string AddForm(string csrf, string assetV, FolderDraft d, IReadOnlyDictionary<string, string> errors, (string Text, bool Bad)? note, string? hint)
    {
        var b = new StringBuilder();
        if (note is { } n)
        {
            b.Append("<p class=\"note").Append(n.Bad ? " bad" : "").Append("\" role=\"status\">").Append(Enc(n.Text)).Append("</p>");
        }

        if (hint is not null)
        {
            b.Append("<p class=\"note\">").Append(Enc(hint)).Append("</p>");
        }

        b.Append("<section><h2>Find it for me</h2><form method=\"post\" action=\"/folders/find/start\">").Append(csrf)
            .Append("<button type=\"submit\">Find on my network</button></form></section>")
            .Append("<section><h2>Or type the address</h2><form method=\"post\" action=\"/folders/add\" autocomplete=\"off\">").Append(csrf);

        string Err(string key) => errors.TryGetValue(key, out var e) ? $"<span class=\"err\">{Enc(e)}</span>" : string.Empty;

        b.Append("<label>Type<select name=\"type\">")
            .Append(Option(FolderTypes.Smb, "Windows share (SMB)", d.Type != FolderTypes.Nfs))
            .Append(Option(FolderTypes.Nfs, "NFS", d.Type == FolderTypes.Nfs)).Append("</select>").Append(Err("type")).Append("</label>")
            .Append("<label>Name<input type=\"text\" name=\"name\" maxlength=\"").Append(FolderValidator.MaxName).Append("\" value=\"").Append(Enc(d.Name)).Append("\">").Append(Err(FolderValidator.NameKey)).Append("</label>")
            .Append("<label>Server name or address<input type=\"text\" name=\"server\" maxlength=\"").Append(FolderValidator.MaxServer).Append("\" value=\"").Append(Enc(d.Server)).Append("\">").Append(Err(FolderValidator.ServerKey)).Append("</label>")
            .Append("<label>Folder on the server<input type=\"text\" name=\"folder\" maxlength=\"").Append(FolderValidator.MaxFolder).Append("\" value=\"").Append(Enc(d.Folder)).Append("\">").Append(Err(FolderValidator.FolderKey)).Append("</label>")
            .Append("<label>User name (Windows shares)<input type=\"text\" name=\"user\" maxlength=\"").Append(FolderValidator.MaxUser).Append("\" value=\"").Append(Enc(d.User)).Append("\">").Append(Err(FolderValidator.UserKey)).Append("</label>")
            // The password is never put back into a page.
            .Append("<label>Password (Windows shares)<input type=\"password\" name=\"password\" maxlength=\"").Append(FolderValidator.MaxPassword).Append("\" autocomplete=\"off\" value=\"\">").Append(Err(FolderValidator.PasswordKey)).Append("</label>")
            .Append("<label>Access<select name=\"access\">")
            .Append(Option(FolderAccess.ReadOnly, "Read only", d.Access != FolderAccess.ReadWrite))
            .Append(Option(FolderAccess.ReadWrite, "Can change files", d.Access == FolderAccess.ReadWrite)).Append("</select>").Append(Err("access")).Append("</label>")
            .Append("<label>Used for<select name=\"usedfor\">")
            .Append(Option("", "Nothing in particular", d.UsedFor is null))
            .Append(Option("games", "Games (ROMs)", d.UsedFor == FolderTemplate.Games.UsedFor))
            .Append(Option("media", "Movies, shows and music", d.UsedFor == FolderTemplate.Media.UsedFor)).Append("</select>").Append(Err("usedFor")).Append("</label>");
        if (d.Version is not null)
        {
            b.Append("<input type=\"hidden\" name=\"version\" value=\"").Append(Enc(d.Version)).Append("\">");
        }

        b.Append(Err("version"))
            .Append("<button type=\"submit\" name=\"action\" value=\"test\" class=\"plain\">Test sign-in</button> ")
            .Append("<button type=\"submit\" name=\"action\" value=\"save\">Save</button></form></section>")
            .Append("<p><a href=\"/folders\">Back to the list</a></p>")
            .Append("<script src=\"/couchbox.js").Append(assetV).Append("\" defer></script>");
        return b.ToString();
    }

    private static string Option(string value, string label, bool selected) =>
        $"<option value=\"{Enc(value)}\"{(selected ? " selected" : "")}>{Enc(label)}</option>";
}

/// <summary>The one small script: choosing Games in the add form picks "Can change files", unless Access was set by hand.</summary>
public static class WebScript
{
    public const string Js = """
        (function () {
          var u = document.querySelector('select[name="usedfor"]');
          var a = document.querySelector('select[name="access"]');
          if (!u || !a) { return; }
          var touched = false;
          a.addEventListener('change', function () { touched = true; });
          u.addEventListener('change', function () {
            if (touched) { return; }
            a.value = (u.value === 'games') ? 'readwrite' : 'readonly';
          });
        })();
        """;
}

/// <summary>One small style sheet for the computer pages.</summary>
public static class WebStyle
{
    /// <summary>The whole style sheet: the fixed rules, then one width class per percent (the page's CSP forbids inline styles).</summary>
    public static readonly string Css = Base + Fills();

    /// <summary>
    /// .fill-0 to .fill-100: the darker blue part of a status bar, growing from the left. A hard-stop gradient needs no extra
    /// element, so the message text stays the bar's own text.
    /// </summary>
    private static string Fills()
    {
        var css = new StringBuilder();
        for (var p = 0; p <= 100; p++)
        {
            css.Append(".fill-").Append(p).Append(" { background-image: linear-gradient(90deg, #a9c9ff ").Append(p).Append("%, #e6f0ff ").Append(p).Append("%); }\n");
        }

        return css.ToString();
    }

    private const string Base = """
        body { margin: 0; font: 16px/1.5 system-ui, "Segoe UI", sans-serif; background: #f4f5f7; color: #1b1f24; }
        header { display: flex; align-items: center; gap: 24px; padding: 12px 24px; background: #1b2430; color: #fff; flex-wrap: wrap; }
        .brand { font-weight: 700; font-size: 20px; }
        nav { display: flex; gap: 16px; flex: 1; flex-wrap: wrap; }
        nav a { color: #cfd8e3; text-decoration: none; padding: 4px 2px; border-bottom: 2px solid transparent; }
        nav a.here { color: #fff; border-bottom-color: #5aa9ff; }
        nav a.out { margin-left: auto; }
        nav .who { margin-left: auto; color: #cfd8e3; }
        nav .who + a.out { margin-left: 0; }
        .hint { color: #4a5568; font-size: 14px; }
        main { max-width: 960px; margin: 24px auto; padding: 0 24px 48px; }
        h1 { font-size: 28px; margin: 0 0 16px; }
        h2 { font-size: 20px; margin: 0 0 8px; }
        section { background: #fff; border: 1px solid #dde1e6; border-radius: 8px; padding: 16px 20px; margin: 0 0 16px; }
        table { border-collapse: collapse; width: 100%; background: #fff; }
        th, td { text-align: left; padding: 8px 10px; border-bottom: 1px solid #e3e6ea; }
        dl { display: grid; grid-template-columns: max-content 1fr; gap: 4px 24px; margin: 0; }
        dt { color: #566; } dd { margin: 0; }
        form.inline { display: inline; }
        label { display: block; margin: 0 0 12px; font-weight: 600; }
        input[type=text], input[type=password], select { display: block; width: 100%; max-width: 420px; box-sizing: border-box; margin-top: 4px; padding: 8px 10px; font: inherit; border: 1px solid #9aa4b0; border-radius: 6px; background: #fff; }
        button, a.button { display: inline-block; font: inherit; font-weight: 600; padding: 8px 18px; border: 0; border-radius: 6px; background: #2563c9; color: #fff; text-decoration: none; cursor: pointer; }
        fieldset { border: 1px solid #dde1e6; border-radius: 6px; margin: 0 0 12px; padding: 8px 14px; }
        legend { font-weight: 700; padding: 0 6px; }
        label.check { font-weight: 400; margin: 0 0 6px; }
        ol { margin: 0 0 8px; padding-left: 22px; }
        .mask { font-family: monospace; }
        button.plain, a.button.plain { background: #e3e8ee; color: #1b1f24; }
        button.danger { background: #b3261e; }
        form.row { margin: 0 0 8px; }
        .note { padding: 8px 12px; border-radius: 6px; background: #e6f0ff; margin: 0 0 12px; }
        .note.bad { background: #fde8e6; }
        .note.progress { background-color: #e6f0ff; }
        .note.progress span { display: block; }
        .err { display: block; color: #b3261e; font-weight: 400; }
        ul.shares { padding-left: 20px; }
        .whatsnew h3 { font-size: 16px; margin: 12px 0 4px; color: #2563c9; }
        .whatsnew ul, .app-updates { margin: 0 0 8px; padding-left: 22px; }
        a.brand { color: #fff; text-decoration: none; }
        .back { margin: 0 0 12px; }
        .tiles { list-style: none; margin: 0 0 16px; padding: 0; display: grid; grid-template-columns: repeat(3, 1fr); gap: 16px; }
        .tile { display: flex; flex-direction: column; align-items: center; text-align: center; gap: 4px; box-sizing: border-box; height: 100%; padding: 16px 12px; background: #fff; border: 1px solid #dde1e6; border-radius: 8px; color: inherit; text-decoration: none; }
        .tile:hover { border-color: #5aa9ff; }
        .tile:focus-visible, .tile.last { outline: 3px solid #2563c9; outline-offset: 2px; }
        .tile-icon { width: 40px; height: 40px; fill: none; stroke: #2563c9; stroke-width: 1.6; stroke-linecap: round; stroke-linejoin: round; }
        .tile-name { font-weight: 700; }
        .tile-line { color: #4a5568; font-size: 14px; }
        .pager { display: flex; align-items: center; justify-content: center; gap: 16px; }
        .button.off { background: #e3e8ee; color: #8a94a0; cursor: default; }
        @media (max-width: 640px) { .tiles { grid-template-columns: repeat(2, 1fr); gap: 10px; } .tile { padding: 12px 8px; } }
        img.preview { max-width: 100%; max-height: 220px; border-radius: 8px; }
        """;
}
