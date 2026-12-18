using System.Net;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;

namespace Couchbox.Launcher.Web;

/// <summary>
/// The computer's Games library page (/games-library): the same things as the TV's Retro Games > Games library, on the same
/// <see cref="TidyJobs"/> and <see cref="GameTidyService"/>. Plain server-rendered forms (the page's CSP allows no inline
/// style or script). A tidy-up runs in the service on its own task: the POST starts it, the page shows its progress with a
/// meta refresh (like the Updates page) and shows what it ended with when it is done. Leaving the page never stops a run.
/// Nothing here logs a path or a game name.
/// </summary>
public static class WebGamesLibrary
{
    public const string Path = "/games-library";

    /// <summary>Every POST path of this page, so an expired form sends the browser back here.</summary>
    public static readonly string[] PostPaths =
    [
        "/games-library/settings", "/games-library/tidy", "/games-library/import", "/games-library/cancel", "/games-library/apply",
        "/games-library/empty", "/games-library/done", "/games-library/finish", "/games-library/undo/run", "/games-library/needs/act",
        "/games-library/identify/go",
    ];

    public const int MaxRows = 500;
    public const string RefreshHead = "<meta http-equiv=\"refresh\" content=\"2\">";

    private static string Enc(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    private static string Url(string text) => Uri.EscapeDataString(text);

    private static void SeeOther(HttpContext ctx, string target)
    {
        ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
        ctx.Response.Headers.Location = target;
    }

    public delegate Task ShowPage(HttpContext ctx, string title, string active, string body, int status = 200, string? extraHead = null);

    public static void Map(WebApplication app, WebShared shared, Func<TidyJobs> tidy, Func<HttpContext, string> csrf, ShowPage show, Action<HttpContext, string, bool> flash)
    {
        bool Available() => shared.Roms is { GamesInstalled: true };

        // One gate for every route: 404 unless Games is installed.
        void Get(string path, Func<HttpContext, TidyJobs, Task> handler) => app.MapGet(path, async ctx =>
        {
            if (!Available())
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await handler(ctx, tidy());
        });

        void Post(string path, Func<HttpContext, TidyJobs, Task<string>> handler) => app.MapPost(path, async ctx =>
        {
            if (!Available())
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            var target = await handler(ctx, tidy());
            SeeOther(ctx, target);
        });

        Get(Path, async (ctx, jobs) =>
        {
            var (body, head) = await MainPageAsync(ctx, jobs, csrf(ctx));
            await show(ctx, "Games library", "games-library", body, 200, head);
        });

        Post("/games-library/settings", async (ctx, jobs) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var current = jobs.Service.Settings;
            var style = form["style"].ToString() switch
            {
                "esde" => TidyStyle.EsDe,
                "plain" => TidyStyle.Plain,
                "couchbox" => TidyStyle.Couchbox,
                _ => current.Style,
            };
            var ok = jobs.Service.SaveSettings(new TidySettings(style, form["prefer"].ToString() == "on"));
            flash(ctx, ok ? "Saved." : "Couldn't save that setting.", !ok);
            return Path;
        });

        Post("/games-library/tidy", (ctx, jobs) => Task.FromResult(Start(ctx, jobs, TidyPreviewKind.Tidy, flash)));
        Post("/games-library/import", (ctx, jobs) => Task.FromResult(Start(ctx, jobs, TidyPreviewKind.Import, flash)));

        Post("/games-library/cancel", (ctx, jobs) =>
        {
            if (jobs.State == TidyJobState.Looking)
            {
                jobs.CancelLooking();
            }
            else
            {
                jobs.Clear();
            }

            return Task.FromResult(Path);
        });

        Post("/games-library/apply", async (ctx, jobs) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var id = form["preview"].ToString();
            if (jobs.Preview is not { } preview || preview.Id != id)
            {
                flash(ctx, "Please look at the list again first.", true);
                return Path;
            }

            if (!preview.CanApply || !jobs.StartApply(id))
            {
                flash(ctx, preview.Blocked ?? TidyGate.BusyText, true);
            }

            return Path;
        });

        Post("/games-library/empty", async (ctx, jobs) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            if (jobs.Result?.EmptyFolders is { } offer && offer.Id == form["offer"].ToString())
            {
                if (form["choice"].ToString() == "remove")
                {
                    var n = await jobs.Service.RemoveEmptyFoldersAsync(offer.Id);
                    flash(ctx, n > 0 ? $"Removed {n} empty {(n == 1 ? "folder" : "folders")}." : "No folders were removed.", n == 0);
                }
                else
                {
                    jobs.Service.KeepEmptyFolders(offer.Id);
                }

                jobs.Clear();
            }

            return Path;
        });

        Post("/games-library/done", (ctx, jobs) =>
        {
            if (jobs.Result?.EmptyFolders is { } offer)
            {
                jobs.Service.KeepEmptyFolders(offer.Id);
            }

            jobs.Clear();
            return Task.FromResult(Path);
        });

        Post("/games-library/finish", async (ctx, jobs) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            if (!jobs.StartFinish(form["run"].ToString()))
            {
                flash(ctx, TidyGate.BusyText, true);
            }

            return Path;
        });

        Get("/games-library/needs", async (ctx, jobs) =>
        {
            var items = await jobs.Service.GetNeedsAttentionAsync(ctx.RequestAborted);
            await show(ctx, "Needs attention", "games-library", NeedsHtml(items, csrf(ctx)));
        });

        Post("/games-library/needs/act", async (ctx, jobs) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var item = form["item"].ToString();
            var result = form["action"].ToString() switch
            {
                "confirm" => await jobs.Service.ConfirmAsync(item),
                "keep" => await jobs.Service.KeepThisCopyAsync(item),
                "putback" => await jobs.Service.PutBackAsync(item),
                _ => new AttentionResult(false, "That isn't something to do with this file."),
            };
            flash(ctx, result.Message, !result.Ok);
            return Path + "/needs";
        });

        Get("/games-library/identify", async (ctx, jobs) =>
        {
            var q = ctx.Request.Query;
            var item = q["item"].ToString();
            var system = q["system"].ToString();
            var text = q["q"].ToString();
            var game = q["game"].ToString();
            var found = (await jobs.Service.GetNeedsAttentionAsync(ctx.RequestAborted)).FirstOrDefault(i => i.Id == item);
            if (found is null)
            {
                flash(ctx, "That file isn't in Needs attention any more.", true);
                SeeOther(ctx, Path + "/needs");
                return;
            }

            var systemOk = GameTidyService.IdentifySystems.Any(s => s.Id == system);
            AttentionPreview? line = null;
            if (systemOk && game.Length > 0)
            {
                line = await jobs.Service.PreviewIdentifyAsync(item, system, game, ctx.RequestAborted);
            }

            IReadOnlyList<string> matches = systemOk && text.Trim().Length > 0 ? GameTidyService.SearchGames(system, text) : [];
            await show(ctx, "What is this?", "games-library", IdentifyHtml(found, system, text, game, matches, line, csrf(ctx)));
        });

        Post("/games-library/identify/go", async (ctx, jobs) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            var result = await jobs.Service.IdentifyAsync(form["item"].ToString(), form["system"].ToString(), form["game"].ToString());
            flash(ctx, result.Message, !result.Ok);
            return Path + "/needs";
        });

        Get("/games-library/undo", async (ctx, jobs) =>
        {
            var runs = jobs.Service.UndoList();
            var pick = ctx.Request.Query["run"].ToString();
            var run = runs.FirstOrDefault(r => r.Id == pick);
            await show(ctx, "Undo tidy-up", "games-library", run is { CanUndo: true } ? UndoConfirmHtml(run, csrf(ctx)) : UndoListHtml(runs));
        });

        Post("/games-library/undo/run", async (ctx, jobs) =>
        {
            var form = await ctx.Request.ReadFormAsync();
            if (!jobs.StartUndo(form["run"].ToString()))
            {
                flash(ctx, TidyGate.BusyText, true);
            }

            return Path;
        });
    }

    private static string Start(HttpContext ctx, TidyJobs jobs, TidyPreviewKind kind, Action<HttpContext, string, bool> flash)
    {
        if (!jobs.StartPreview(kind))
        {
            flash(ctx, TidyGate.BusyText, true);
        }

        return Path;
    }

    // ---- the main page and what it turns into while a job is going or has an answer ----

    private static async Task<(string Body, string? Head)> MainPageAsync(HttpContext ctx, TidyJobs jobs, string token)
    {
        var query = ctx.Request.Query;
        switch (jobs.State)
        {
            case TidyJobState.Looking:
                return (ProgressHtml(jobs, token, looking: true), RefreshHead);
            case TidyJobState.Working:
                return (ProgressHtml(jobs, token, looking: false), RefreshHead);
        }

        if (jobs.UndoOutcome is { } undo)
        {
            return (ResultHtml(undo.Message, null, null, token, canUndoRun: false), null);
        }

        if (jobs.Result is { } result)
        {
            return (ResultHtml(DoneText(result, jobs.Kind), result.EmptyFolders, result, token, canUndoRun: result.RunId is { } id && jobs.Service.UndoList().Any(r => r.Id == id && r.CanUndo)), null);
        }

        if (jobs.Preview is { } preview)
        {
            return (query["step"] == "confirm" && preview.CanApply
                ? ConfirmHtml(preview, token)
                : PreviewHtml(preview, query["q"].ToString(), query["group"].ToString(), token), null);
        }

        var status = await jobs.Service.GetStatusAsync(true, ctx.RequestAborted);
        return (MainHtml(status, jobs.Service.Settings, jobs.Error, token), null);
    }

    public static string DoneText(TidyResult result, TidyPreviewKind kind) =>
        kind == TidyPreviewKind.Import && result.Outcome == TidyOutcome.Done ? GamesLibraryText.ImportSentence(result) : result.Message;

    private static string StyleOption(string value, string label, bool selected) =>
        $"<option value=\"{value}\"{(selected ? " selected" : "")}>{Enc(label)}</option>";

    public static string MainHtml(TidyStatus status, TidySettings settings, string? error, string token)
    {
        var html = new StringBuilder();
        if (error is not null)
        {
            html.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(error)).Append("</p>");
        }

        if (status.Interrupted is { } cut)
        {
            html.Append("<section><h2>").Append(Enc(GamesLibraryText.InterruptedText)).Append("</h2><p>").Append(Enc(cut.Summary)).Append("</p>");
            if (cut.CanUndo)
            {
                html.Append("<a class=\"button plain\" href=\"/games-library/undo?run=").Append(Url(cut.Id)).Append("\">Undo this run</a> ");
            }

            html.Append("<form method=\"post\" action=\"/games-library/finish\" class=\"inline\">").Append(token)
                .Append("<input type=\"hidden\" name=\"run\" value=\"").Append(Enc(cut.Id)).Append("\"><button type=\"submit\">Finish it</button></form></section>");
        }

        foreach (var note in status.Notes)
        {
            html.Append("<p class=\"note\" role=\"status\">").Append(Enc(note)).Append("</p>");
        }

        html.Append("<section><h2>How to tidy</h2><form method=\"post\" action=\"/games-library/settings\">").Append(token)
            .Append("<label>Style<select name=\"style\">")
            .Append(StyleOption("couchbox", GamesLibraryText.StyleName(TidyStyle.Couchbox), settings.Style == TidyStyle.Couchbox))
            .Append(StyleOption("esde", GamesLibraryText.StyleName(TidyStyle.EsDe), settings.Style == TidyStyle.EsDe))
            .Append(StyleOption("plain", GamesLibraryText.StyleName(TidyStyle.Plain), settings.Style == TidyStyle.Plain))
            .Append("</select></label>")
            .Append("<label class=\"check\"><input type=\"checkbox\" name=\"prefer\" value=\"on\"").Append(settings.PreferCompressed ? " checked" : "").Append("> Prefer compressed copies</label>")
            .Append("<button type=\"submit\">Save</button></form></section>");

        html.Append("<section><h2>").Append(Enc(GamesLibraryText.TidyText)).Append("</h2>")
            .Append("<p>Looks at your games first and shows you what would change. Nothing is deleted, and you can undo it.</p>")
            .Append("<form method=\"post\" action=\"/games-library/tidy\" class=\"inline\">").Append(token)
            .Append("<button type=\"submit\">").Append(Enc(GamesLibraryText.TidyText)).Append("</button></form>");
        if (status.ImportCount > 0)
        {
            html.Append(" <form method=\"post\" action=\"/games-library/import\" class=\"inline\">").Append(token)
                .Append("<button type=\"submit\" class=\"plain\">Import (").Append(status.ImportCount).Append(" new)</button></form>");
        }

        html.Append("</section>");
        if (status.ImportUnsupported.Count > 0)
        {
            html.Append("<section><h2>Left in Import</h2><ul>");
            foreach (var u in status.ImportUnsupported)
            {
                html.Append("<li>").Append(Enc(u.Name)).Append(": ").Append(u.Files).Append(u.Files == 1 ? " file" : " files").Append(" — System not supported yet</li>");
            }

            html.Append("</ul></section>");
        }

        html.Append("<p>");
        if (status.NeedsAttentionCount > 0)
        {
            html.Append("<a class=\"button plain\" href=\"/games-library/needs\">Needs attention (").Append(status.NeedsAttentionCount).Append(")</a> ");
        }

        if (status.Runs.Count > 0)
        {
            html.Append("<a class=\"button plain\" href=\"/games-library/undo\">Undo tidy-up</a>");
        }

        return html.Append("</p>").ToString();
    }

    public static string ProgressHtml(TidyJobs jobs, string token, bool looking)
    {
        var progress = jobs.Progress;
        var phase = progress?.Phase ?? (looking ? GamesLibraryText.LookingText : "Working…");
        var text = progress is { Progress.Total: > 0 } p ? $"{phase} {p.Progress.Done} of {p.Progress.Total}" : phase;
        var percent = progress is { Progress.Total: > 0 } q ? Math.Clamp((int)Math.Round(100.0 * q.Progress.Done / q.Progress.Total), 0, 100) : 0;
        var html = new StringBuilder("<p class=\"note progress fill-").Append(percent).Append("\" role=\"status\" aria-live=\"polite\"><span>").Append(Enc(text)).Append("</span></p>");
        if (looking)
        {
            html.Append("<form method=\"post\" action=\"/games-library/cancel\">").Append(token).Append("<button type=\"submit\" class=\"plain\">Cancel</button></form>");
        }
        else
        {
            html.Append("<p>").Append(Enc(GamesLibraryText.PleaseWaitText)).Append("</p>")
                .Append("<p class=\"hint\">You can leave this page. It keeps going.</p>");
        }

        return html.ToString();
    }

    public static string ResultHtml(string message, EmptyFolderOffer? offer, TidyResult? result, string token, bool canUndoRun)
    {
        var html = new StringBuilder("<section><p role=\"status\">").Append(Enc(message)).Append("</p>");
        if (result is { Outcome: TidyOutcome.Stopped, RunId: { } stopped })
        {
            html.Append("<form method=\"post\" action=\"/games-library/finish\" class=\"inline\">").Append(token)
                .Append("<input type=\"hidden\" name=\"run\" value=\"").Append(Enc(stopped)).Append("\"><button type=\"submit\">Finish it</button></form> ");
        }

        if (result?.RunId is { } run && canUndoRun)
        {
            html.Append("<a class=\"button plain\" href=\"/games-library/undo?run=").Append(Url(run)).Append("\">Undo this run</a> ");
        }

        html.Append("</section>");
        if (offer is { Count: > 0 })
        {
            html.Append("<section><h2>Empty folders</h2><p>").Append(offer.Count).Append(offer.Count == 1 ? " folder is" : " folders are").Append(" empty now. Remove ")
                .Append(offer.Count == 1 ? "it" : "them").Append("?</p>");
            html.Append("<form method=\"post\" action=\"/games-library/empty\" class=\"inline\">").Append(token)
                .Append("<input type=\"hidden\" name=\"offer\" value=\"").Append(Enc(offer.Id)).Append("\"><input type=\"hidden\" name=\"choice\" value=\"remove\"><button type=\"submit\">Remove empty folders</button></form> ")
                .Append("<form method=\"post\" action=\"/games-library/empty\" class=\"inline\">").Append(token)
                .Append("<input type=\"hidden\" name=\"offer\" value=\"").Append(Enc(offer.Id)).Append("\"><input type=\"hidden\" name=\"choice\" value=\"keep\"><button type=\"submit\" class=\"plain\">Keep them</button></form></section>");
        }

        html.Append("<form method=\"post\" action=\"/games-library/done\">").Append(token).Append("<button type=\"submit\">Done</button></form>");
        return html.ToString();
    }

    public static string ConfirmHtml(TidyPreview preview, string token)
    {
        var yes = preview.Kind == TidyPreviewKind.Import ? "Yes, file them" : "Yes, tidy up";
        return "<section><p role=\"status\">" + Enc(GamesLibraryText.ConfirmSentence(preview)) + "</p>"
            + "<form method=\"post\" action=\"/games-library/apply\" class=\"inline\">" + token
            + "<input type=\"hidden\" name=\"preview\" value=\"" + Enc(preview.Id) + "\"><button type=\"submit\">" + Enc(yes) + "</button></form> "
            + "<a class=\"button plain\" href=\"/games-library\">Back to the list</a></section>";
    }

    /// <summary>The preview: the counts, then a table of rows that a plain GET form (?q= and ?group=) narrows, no script.</summary>
    public static string PreviewHtml(TidyPreview preview, string q, string group, string token)
    {
        var import = preview.Kind == TidyPreviewKind.Import;
        var html = new StringBuilder("<section><h2>").Append(import ? "Import" : GamesLibraryText.TidyText).Append(" — ").Append(Enc(GamesLibraryText.StyleName(preview.Style))).Append("</h2><ul>");
        if (import)
        {
            var n = preview.Moved + preview.Converted + preview.Stripped;
            html.Append("<li>").Append(n == 0 ? "No new games to file" : $"{n} new {(n == 1 ? "game" : "games")} ready to file").Append("</li>");
        }
        else
        {
            AddCount(html, preview.Moved, "game", "games", "will be moved or renamed");
            if (preview.Stripped > 0)
            {
                html.Append("<li>").Append(Enc(GamesLibraryText.StripPreviewLine(preview.Stripped))).Append("</li>");
            }

            if (preview.Converted > 0)
            {
                html.Append("<li>").Append(preview.Converted).Append(" .7z ").Append(preview.Converted == 1 ? "game" : "games").Append(" will be converted to .zip</li>");
            }

            if (preview.AlreadyTidy > 0)
            {
                html.Append("<li>").Append(preview.AlreadyTidy).Append(preview.AlreadyTidy == 1 ? " game is" : " games are").Append(" already tidy</li>");
            }
        }

        if (preview.NeedsAttention > 0)
        {
            html.Append("<li>").Append(preview.NeedsAttention).Append(preview.NeedsAttention == 1 ? " file" : " files").Append(" will go to Needs attention</li>");
        }

        foreach (var u in preview.Unsupported)
        {
            html.Append("<li>").Append(Enc(u.Name)).Append(": ").Append(u.Files).Append(u.Files == 1 ? " file" : " files").Append(" — System not supported yet</li>");
        }

        if (preview.NothingToDo)
        {
            html.Append("<li>").Append(import ? "Nothing to file." : GamesLibraryText.NothingToDoText).Append("</li>");
        }

        html.Append("</ul>");
        foreach (var note in preview.Notes)
        {
            html.Append("<p class=\"note\">").Append(Enc(note)).Append("</p>");
        }

        if (preview.Blocked is { } blocked)
        {
            html.Append("<p class=\"note bad\" role=\"status\">").Append(Enc(blocked)).Append("</p>");
        }

        html.Append("</section>");
        html.Append("<p>");
        html.Append(preview.CanApply
            ? "<a class=\"button\" href=\"/games-library?step=confirm\">" + (import ? "File them" : "Tidy up") + "</a> "
            : "<span class=\"button off\" aria-disabled=\"true\">" + (import ? "File them" : "Tidy up") + "</span> ");
        html.Append("<form method=\"post\" action=\"/games-library/cancel\" class=\"inline\">").Append(token).Append("<button type=\"submit\" class=\"plain\">Cancel</button></form></p>");
        return html.Append(RowsHtml(preview, q, group)).ToString();
    }

    private static void AddCount(StringBuilder html, int n, string one, string many, string tail)
    {
        if (n > 0)
        {
            html.Append("<li>").Append(n).Append(' ').Append(n == 1 ? one : many).Append(' ').Append(tail).Append("</li>");
        }
    }

    private static string RowsHtml(TidyPreview preview, string q, string group)
    {
        var html = new StringBuilder("<section><h2>The list</h2>");
        html.Append("<form method=\"get\" action=\"/games-library\" class=\"row\"><label>Search<input type=\"text\" name=\"q\" maxlength=\"60\" value=\"").Append(Enc(q)).Append("\"></label>")
            .Append("<label>Show<select name=\"group\"><option value=\"\">Everything</option>");
        foreach (var g in preview.Groups.Where(g => g.Count > 0))
        {
            html.Append("<option value=\"").Append(Enc(g.Id)).Append('"').Append(g.Id == group ? " selected" : "").Append('>').Append(Enc(g.Title)).Append(" (").Append(g.Count).Append(")</option>");
        }

        html.Append("</select></label><button type=\"submit\" class=\"plain\">Filter</button></form>");
        var needle = q.Trim();
        var shown = 0;
        var total = 0;
        var table = new StringBuilder("<table><thead><tr><th>Group</th><th>From</th><th>To / why</th><th>Also</th></tr></thead><tbody>");
        foreach (var g in preview.Groups.Where(g => g.Count > 0 && (group.Length == 0 || g.Id == group)))
        {
            foreach (var row in g.Rows)
            {
                var to = row.Reason ?? row.To;
                if (needle.Length > 0 && !(row.From.Contains(needle, StringComparison.OrdinalIgnoreCase) || to.Contains(needle, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                total++;
                if (shown >= MaxRows)
                {
                    continue;
                }

                shown++;
                table.Append("<tr><td>").Append(Enc(g.Title)).Append("</td><td>").Append(Enc(row.From)).Append("</td><td>").Append(Enc(to)).Append("</td><td>")
                    .Append(Enc(string.Join("; ", row.Notes ?? []))).Append("</td></tr>");
            }
        }

        table.Append("</tbody></table>");
        if (total == 0)
        {
            html.Append("<p>No games match.</p>");
        }
        else
        {
            if (total > shown)
            {
                html.Append("<p class=\"hint\">Showing the first ").Append(shown).Append(" of ").Append(total).Append(". Use the search to narrow it down.</p>");
            }

            html.Append(table);
        }

        return html.Append("</section>").ToString();
    }

    public static string NeedsHtml(IReadOnlyList<AttentionItem> items, string token)
    {
        if (items.Count == 0)
        {
            return "<section><p>" + GamesLibraryText.NothingNeedsText + "</p></section>";
        }

        var html = new StringBuilder("<table><thead><tr><th>File</th><th>Why</th><th>What to do</th></tr></thead><tbody>");
        foreach (var item in items)
        {
            html.Append("<tr><td>").Append(Enc(item.FileName)).Append("</td><td>").Append(Enc(item.Reason)).Append("</td><td>");
            if (item.Blocked is { } blocked)
            {
                html.Append(Enc(blocked));
            }

            foreach (var action in item.Actions)
            {
                if (action == AttentionAction.Identify)
                {
                    html.Append("<a class=\"button plain\" href=\"/games-library/identify?item=").Append(Url(item.Id)).Append("\">Identify</a> ");
                    continue;
                }

                var (value, label) = action switch
                {
                    AttentionAction.Confirm => ("confirm", item.SuggestedName is { } n ? "Confirm: " + n : "Confirm"),
                    AttentionAction.KeepThisCopy => ("keep", "Keep this copy instead"),
                    _ => ("putback", "Put back"),
                };
                html.Append("<form method=\"post\" action=\"/games-library/needs/act\" class=\"inline\">").Append(token)
                    .Append("<input type=\"hidden\" name=\"item\" value=\"").Append(Enc(item.Id)).Append("\"><input type=\"hidden\" name=\"action\" value=\"").Append(value)
                    .Append("\"><button type=\"submit\" class=\"plain\">").Append(Enc(label)).Append("</button></form> ");
            }

            html.Append("</td></tr>");
        }

        return html.Append("</tbody></table>").ToString();
    }

    public static string IdentifyHtml(AttentionItem item, string system, string q, string game, IReadOnlyList<string> matches, AttentionPreview? line, string token)
    {
        var html = new StringBuilder("<section><p>").Append(Enc(item.FileName)).Append(" — ").Append(Enc(item.Reason)).Append("</p>");
        html.Append("<form method=\"get\" action=\"/games-library/identify\"><input type=\"hidden\" name=\"item\" value=\"").Append(Enc(item.Id)).Append("\">")
            .Append("<label>System<select name=\"system\">");
        foreach (var (id, name) in GameTidyService.IdentifySystems)
        {
            html.Append("<option value=\"").Append(id).Append('"').Append(id == system ? " selected" : "").Append('>').Append(Enc(name)).Append("</option>");
        }

        html.Append("</select></label><label>Part of the game's name<input type=\"text\" name=\"q\" maxlength=\"40\" value=\"").Append(Enc(q)).Append("\"></label>")
            .Append("<button type=\"submit\">Search</button></form></section>");
        if (line is not null)
        {
            html.Append("<section><p role=\"status\">").Append(Enc(GamesLibraryText.IdentifyLineText(line))).Append("</p>");
            if (line.Note is { } note)
            {
                html.Append("<p class=\"hint\">").Append(Enc(note)).Append("</p>");
            }

            html.Append("<form method=\"post\" action=\"/games-library/identify/go\" class=\"inline\">").Append(token)
                .Append("<input type=\"hidden\" name=\"item\" value=\"").Append(Enc(item.Id)).Append("\"><input type=\"hidden\" name=\"system\" value=\"").Append(Enc(system))
                .Append("\"><input type=\"hidden\" name=\"game\" value=\"").Append(Enc(game)).Append("\"><button type=\"submit\">Move it</button></form> ")
                .Append("<a class=\"button plain\" href=\"/games-library/needs\">Cancel</a></section>");
        }
        else if (q.Trim().Length > 0)
        {
            if (matches.Count == 0)
            {
                html.Append("<p>").Append(GamesLibraryText.NoMatchText).Append("</p>");
            }
            else
            {
                html.Append("<ul>");
                foreach (var m in matches)
                {
                    html.Append("<li><a href=\"/games-library/identify?item=").Append(Url(item.Id)).Append("&amp;system=").Append(Url(system)).Append("&amp;q=").Append(Url(q))
                        .Append("&amp;game=").Append(Url(m)).Append("\">").Append(Enc(m)).Append("</a></li>");
                }

                html.Append("</ul>");
            }
        }

        return html.ToString();
    }

    public static string UndoListHtml(IReadOnlyList<TidyRunSummary> runs)
    {
        if (runs.Count == 0)
        {
            return "<section><p>Nothing to undo.</p></section>";
        }

        var html = new StringBuilder("<table><thead><tr><th>Tidy-up</th><th></th></tr></thead><tbody>");
        foreach (var run in runs)
        {
            html.Append("<tr><td>").Append(Enc(run.Summary)).Append("</td><td>");
            html.Append(run.CanUndo
                ? "<a class=\"button\" href=\"/games-library/undo?run=" + Url(run.Id) + "\">Undo</a>"
                : "<span class=\"hint\">" + Enc(run.CannotUndoWhy ?? GamesLibraryText.NewerFirstText) + "</span>");
            html.Append("</td></tr>");
        }

        return html.Append("</tbody></table>").ToString();
    }

    public static string UndoConfirmHtml(TidyRunSummary run, string token) =>
        "<section><p role=\"status\">" + Enc(GamesLibraryText.UndoSentence(run)) + "</p>"
        + "<form method=\"post\" action=\"/games-library/undo/run\" class=\"inline\">" + token
        + "<input type=\"hidden\" name=\"run\" value=\"" + Enc(run.Id) + "\"><button type=\"submit\">Yes, undo</button></form> "
        + "<a class=\"button plain\" href=\"/games-library/undo\">Cancel</a></section>";
}
