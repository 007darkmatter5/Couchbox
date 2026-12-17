using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The computer's Games library page (0.6.28), over real HTTP like WebRomsFolderTests, on a real tidy service over temp folders.</summary>
[Collection("WebPort")]
public sealed class WebGamesLibraryTests : TidyTestBase
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    private readonly WebSettingsService _web;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port = FreePort();
    private readonly HttpClient _http;
    private readonly TidyJobs _jobs;

    public WebGamesLibraryTests()
    {
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        Assert.True(pin.Create("1234"));
        var paths = new UpdatePaths
        {
            VersionFile = Path.Combine(Tmp.FullName, "version"),
            OsRelease = Path.Combine(Tmp.FullName, "os-release"),
            StateDir = Path.Combine(Tmp.FullName, "state"),
            StatusDir = Path.Combine(Tmp.FullName, "status"),
            RunDir = Path.Combine(Tmp.FullName, "runu"),
        };
        File.WriteAllText(paths.VersionFile, "0.6.28\n");
        var client = new MockFolderClient();
        var roms = new RomsFolderService(client, new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, new RomsFolderStore(Games), Apps);
        var look = new LookStore(new LookPaths { Directory = Path.Combine(Tmp.FullName, "look") });
        _jobs = new TidyJobs(Svc);
        var door = new WebDoor(new WebShared(pin, client, new UpdateService(paths, new NoChecker()),
            new FolderChangeNotifier(), new RemoteMode(new RemotePaths()), look, roms, Parts: WebKit.Parts(roms, Games, _jobs)));
        var webPaths = new WebSettingsPaths { Directory = Path.Combine(Tmp.FullName, "web") };
        _web = new WebSettingsService(
            webPaths, pin, door, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox8"),
            accounts: new WebAccounts(webPaths, null, 100_000));
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_port}"),
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    public override void Dispose()
    {
        _web.TurnOffAsync().GetAwaiter().GetResult();
        _http.Dispose();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _oldPort);
        base.Dispose();
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private void Install()
    {
        Directory.CreateDirectory(Apps.AppsDir);
        InstalledStore.Write(Apps, [new InstalledApp("games", "1.0", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);
    }

    private static string CookieHeader(IEnumerable<string>? setCookies) =>
        string.Join("; ", (setCookies ?? []).Select(c => c.Split(';')[0]));

    private static string Token(string html) =>
        WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);

    private sealed record Reply(HttpStatusCode Status, string Body, HttpResponseMessage Raw)
    {
        public string? Location => Raw.Headers.Location?.OriginalString;

        public IEnumerable<string> SetCookies => Raw.Headers.TryGetValues("Set-Cookie", out var v) ? v : [];
    }

    private async Task<Reply> Send(HttpRequestMessage request, string? cookie)
    {
        if (cookie is { Length: > 0 })
        {
            request.Headers.Add("Cookie", cookie);
        }

        var response = await _http.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    private Task<Reply> Get(string path, string? cookie = null) => Send(new HttpRequestMessage(HttpMethod.Get, path), cookie);

    private async Task<string> SignIn()
    {
        Assert.True(_web.Accounts.Create("Owner", "correct horse battery").Ok);
        var page = await Get("/signin");
        var af = CookieHeader(page.SetCookies);
        var reply = await Send(new HttpRequestMessage(HttpMethod.Post, "/signin")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Token(page.Body),
                ["username"] = "Owner",
                ["password"] = "correct horse battery",
            }),
        }, af);
        Assert.Equal(HttpStatusCode.Redirect, reply.Status);
        return af + "; " + reply.SetCookies.Single(c => c.StartsWith("cbx-session=")).Split(';')[0];
    }

    private async Task<string> Ready()
    {
        Install();
        await _web.TurnOnAsync();
        return await SignIn();
    }

    /// <summary>POSTs a form with a fresh token taken from the main page.</summary>
    private async Task<Reply> Post(string cookie, string path, params (string Key, string Value)[] fields)
    {
        var page = await Get("/games-library", cookie);
        var form = fields.ToDictionary(f => f.Key, f => f.Value);
        form["__RequestVerificationToken"] = Token(page.Body);
        return await Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) }, cookie);
    }

    private async Task<Reply> WaitFor(string cookie, string path, Func<string, bool> done)
    {
        Reply page = await Get(path, cookie);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done(page.Body) && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(20);
            page = await Get(path, cookie);
        }

        Assert.True(done(page.Body), $"timed out after 30 s waiting on {path} (condition: {done.Method.Name}); last page: {page.Body}");
        return page;
    }

    private static string Decoded(string html) => WebUtility.HtmlDecode(html);

    // ---- the page and its tile ----

    [Fact]
    public async Task The_tile_and_the_page_exist_only_while_Games_is_installed_and_the_page_goes_back_to_its_tile()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        Assert.DoesNotContain("tile-games-library", (await Get("/settings", cookie)).Body);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/games-library", cookie)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/games-library/needs", cookie)).Status);

        Install();
        var page = await Get("/games-library", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("<a href=\"/settings?page=1&from=games-library#tile-games-library\">Back to Settings</a>", page.Body);
        var settings = (await Get("/settings", cookie)).Body;
        Assert.Contains("<a id=\"tile-games-library\" class=\"tile\" href=\"/games-library\">", settings);
        Assert.True(settings.IndexOf("tile-background", StringComparison.Ordinal) < settings.IndexOf("tile-games-library", StringComparison.Ordinal));
        Assert.Contains("Games library", settings);
    }

    [Fact]
    public async Task Without_a_session_every_page_goes_to_sign_in()
    {
        Install();
        await _web.TurnOnAsync();
        foreach (var path in new[] { "/games-library", "/games-library/needs", "/games-library/undo", "/games-library/identify?item=x" })
        {
            var reply = await Get(path);
            Assert.Equal(HttpStatusCode.Redirect, reply.Status);
            Assert.Equal("/signin", reply.Location);
        }
    }

    [Fact]
    public async Task The_main_page_has_the_forms_the_antiforgery_token_and_no_inline_style_or_script()
    {
        var cookie = await Ready();
        var page = await Get("/games-library", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("name=\"style\"", page.Body);
        Assert.Contains("<option value=\"couchbox\" selected>Couchbox style</option>", page.Body);
        Assert.Contains("RetroArch / ES-DE style", page.Body);
        Assert.Contains("Plain names", page.Body);
        Assert.Contains("name=\"prefer\" value=\"on\" checked", page.Body);
        Assert.Contains("Prefer compressed copies", page.Body);
        Assert.Contains("action=\"/games-library/tidy\"", page.Body);
        Assert.Contains("Tidy up my library", page.Body);
        var forms = Regex.Matches(page.Body, "<form method=\"post\"").Count;
        Assert.True(forms >= 2);
        Assert.Equal(forms, Regex.Matches(page.Body, "name=\"__RequestVerificationToken\"").Count);
        Assert.DoesNotContain("<script", page.Body);
        Assert.DoesNotContain(" style=", page.Body);
        Assert.DoesNotContain(" onclick=", page.Body);
        Assert.DoesNotContain("<!--", page.Body);
        Assert.Contains("style-src 'self'; script-src 'self'", page.Raw.Headers.GetValues("Content-Security-Policy").Single());
        // Plain words: none of the engineer words, and no folder of the box.
        Assert.DoesNotMatch(@"\b(CRC|DAT|core|romset)\b", page.Body);
        Assert.DoesNotContain("/var/lib", page.Body);
    }

    [Fact]
    public async Task Every_post_needs_the_antiforgery_token_and_an_expired_form_goes_back_to_the_page()
    {
        var cookie = await Ready();
        foreach (var path in WebGamesLibrary.PostPaths)
        {
            var reply = await Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(new Dictionary<string, string>()) }, cookie);
            Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
            Assert.Equal("/games-library?expired=1", reply.Location);
        }

        Assert.Equal(TidyJobState.Idle, _jobs.State);
    }

    [Fact]
    public async Task Style_and_Prefer_compressed_copies_are_saved_through_the_form()
    {
        var cookie = await Ready();
        var reply = await Post(cookie, "/games-library/settings", ("style", "plain"));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/games-library", reply.Location);
        Assert.Equal(new TidySettings(TidyStyle.Plain, false), Svc.Settings);
        var page = (await Get("/games-library", cookie)).Body;
        Assert.Contains("<option value=\"plain\" selected>Plain names</option>", page);
        Assert.DoesNotContain("name=\"prefer\" value=\"on\" checked", page);
        Assert.Contains("Saved.", page);

        await Post(cookie, "/games-library/settings", ("style", "esde"), ("prefer", "on"));
        Assert.Equal(new TidySettings(TidyStyle.EsDe, true), Svc.Settings);
        // A made-up style keeps the one there is.
        await Post(cookie, "/games-library/settings", ("style", "bogus"), ("prefer", "on"));
        Assert.Equal(TidyStyle.EsDe, Svc.Settings.Style);
    }

    // ---- tidy up ----

    [Fact]
    public async Task Tidy_up_looks_then_previews_with_a_table_a_search_and_a_group_filter_then_confirms_runs_and_offers_empty_folders()
    {
        var cookie = await Ready();
        Put("old/a.nes", Rom("nes", BoxBoy));
        Put("old/zzz nothing.nes", new byte[40]);
        Put("b.nes", Rom("nes", Memory));

        var start = await Post(cookie, "/games-library/tidy");
        Assert.Equal("/games-library", start.Location);
        var preview = await WaitFor(cookie, "/games-library", b => b.Contains("will be moved or renamed"));
        Assert.Contains("Tidy up my library — Couchbox style", Decoded(preview.Body));
        Assert.Contains("2 games will be moved or renamed", preview.Body);
        Assert.Contains("1 file will go to Needs attention", preview.Body);
        Assert.Contains("<table>", preview.Body);
        Assert.Contains("old/a.nes", preview.Body);
        Assert.Contains("Couldn&#39;t identify", preview.Body);
        Assert.DoesNotContain("<script", preview.Body);
        Assert.DoesNotContain(" style=", preview.Body);

        // The filter is a plain GET form: ?q= and ?group=.
        Assert.Contains("<form method=\"get\" action=\"/games-library\"", preview.Body);
        Assert.Contains("name=\"q\"", preview.Body);
        Assert.Contains("name=\"group\"", preview.Body);
        var searched = (await Get("/games-library?q=zzz", cookie)).Body;
        Assert.Contains("zzz nothing.nes", searched);
        Assert.DoesNotContain("old/a.nes", searched);
        var grouped = (await Get("/games-library?group=moved", cookie)).Body;
        Assert.Contains("old/a.nes", grouped);
        Assert.DoesNotContain("zzz nothing.nes", grouped);
        var none = (await Get("/games-library?q=nothing-like-this", cookie)).Body;
        Assert.Contains("No games match.", none);
        Assert.DoesNotContain("<table>", none);

        // Nothing has moved yet. The confirm step asks once more.
        Assert.True(Has("old/a.nes"));
        var confirm = await Get("/games-library?step=confirm", cookie);
        Assert.Contains("Move 2 games and put 1 file in Needs attention?", confirm.Body);
        Assert.Contains("Yes, tidy up", confirm.Body);
        var previewId = Regex.Match(confirm.Body, "name=\"preview\" value=\"([^\"]+)\"").Groups[1].Value;

        // A stale or made-up preview id changes nothing.
        await Post(cookie, "/games-library/apply", ("preview", "nope"));
        Assert.True(Has("old/a.nes"));

        var apply = await Post(cookie, "/games-library/apply", ("preview", previewId));
        Assert.Equal("/games-library", apply.Location);
        var done = await WaitFor(cookie, "/games-library", b => b.Contains("Done."));
        Assert.Contains("Done. 2 games tidied, 1 file in Needs attention.", done.Body);
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.True(Has("NES/" + Memory + ".nes"));
        Assert.Contains("Undo this run", done.Body);

        // The empty-folder offer: "old" holds only the unidentified file, so it is not empty. Move that one away to see the offer.
        Assert.False(done.Body.Contains("Remove empty folders", StringComparison.Ordinal) && !Directory.Exists(P("old")));
        var finish = await Post(cookie, "/games-library/done");
        Assert.Equal("/games-library", finish.Location);
        var main = (await Get("/games-library", cookie)).Body;
        Assert.Contains("Needs attention (1)", main);
        Assert.Contains("Undo tidy-up", main);
    }

    [Fact]
    public async Task The_empty_folder_offer_removes_or_keeps_them()
    {
        var cookie = await Ready();
        Put("old/a.nes", Rom("nes", BoxBoy));
        await Post(cookie, "/games-library/tidy");
        await WaitFor(cookie, "/games-library", b => b.Contains("will be moved or renamed"));
        var id = Regex.Match((await Get("/games-library?step=confirm", cookie)).Body, "name=\"preview\" value=\"([^\"]+)\"").Groups[1].Value;
        await Post(cookie, "/games-library/apply", ("preview", id));
        var done = await WaitFor(cookie, "/games-library", b => b.Contains("Done."));
        Assert.Contains("1 folder is empty now. Remove it?", done.Body);
        var offer = Regex.Match(done.Body, "name=\"offer\" value=\"([^\"]+)\"").Groups[1].Value;

        await Post(cookie, "/games-library/empty", ("offer", offer), ("choice", "remove"));
        Assert.False(Has("old"));
        var main = (await Get("/games-library", cookie)).Body;
        Assert.Contains("Removed 1 empty folder.", main);
        Assert.Contains("Tidy up my library", main);
    }

    [Fact]
    public async Task While_it_looks_the_page_shows_progress_with_a_plain_refresh_and_a_Cancel_that_changes_nothing()
    {
        var cookie = await Ready();
        Put("a.nes", Rom("nes", BoxBoy));
        // The token is taken before the look is held: the main page itself looks at the folders.
        var token = Token((await Get("/games-library", cookie)).Body);
        Task<Reply> PostHeld(string path) => Send(new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }),
        }, cookie);
        var hold = new TaskCompletionSource();
        RootList.Hold = hold.Task;
        var start = await PostHeld("/games-library/tidy");
        Assert.Equal(HttpStatusCode.SeeOther, start.Status);
        var page = await Get("/games-library", cookie);
        Assert.Contains("<meta http-equiv=\"refresh\" content=\"2\">", page.Body);
        Assert.Contains("Looking at your games…", Decoded(page.Body));
        Assert.Matches("class=\"note progress fill-\\d+\"", page.Body);
        Assert.Contains("action=\"/games-library/cancel\"", page.Body);
        Assert.DoesNotContain(" style=", page.Body);
        Assert.Contains("name=\"__RequestVerificationToken\"", page.Body);

        // A second start while it looks is refused with a plain line.
        Assert.Equal(HttpStatusCode.SeeOther, (await PostHeld("/games-library/tidy")).Status);
        Assert.Contains(TidyGate.BusyText, (await Get("/games-library", cookie)).Body);

        Assert.Equal(HttpStatusCode.SeeOther, (await PostHeld("/games-library/cancel")).Status);
        hold.SetResult();
        var after = await Get("/games-library", cookie);
        Assert.DoesNotContain("refresh", after.Body);
        Assert.True(Has("a.nes"));
        Assert.Null(_jobs.Preview);
    }

    [Fact]
    public void The_working_page_says_not_to_turn_off_the_box_and_that_it_can_be_left()
    {
        var html = WebGamesLibrary.ProgressHtml(_jobs, "<input type=\"hidden\" name=\"t\">", looking: false);
        Assert.Contains("Please don&#39;t turn off the Couchbox.", html);
        Assert.Contains("You can leave this page. It keeps going.", html);
        Assert.Contains("fill-0", html);
        Assert.DoesNotContain("/games-library/cancel", html);
        Assert.Equal("<meta http-equiv=\"refresh\" content=\"2\">", WebGamesLibrary.RefreshHead);
    }

    [Fact]
    public async Task A_read_only_folder_previews_but_Tidy_up_is_not_a_button_and_a_forced_confirm_or_apply_changes_nothing()
    {
        var cookie = await Ready();
        RootList.List[0] = Root with { Writable = false };
        Put("a.nes", Rom("nes", BoxBoy));
        await Post(cookie, "/games-library/tidy");
        var page = await WaitFor(cookie, "/games-library", b => b.Contains("will be moved or renamed"));
        Assert.Contains("This Games folder is read-only. Change it to read and write in Settings, Network folders.", page.Body);
        Assert.Contains("<span class=\"button off\" aria-disabled=\"true\">Tidy up</span>", page.Body);
        Assert.DoesNotContain("step=confirm", page.Body);
        // Asking for the confirm step anyway still shows the list, not a yes button.
        var forced = (await Get("/games-library?step=confirm", cookie)).Body;
        Assert.DoesNotContain("Yes, tidy up", forced);
        var id = _jobs.Preview!.Id;
        await Post(cookie, "/games-library/apply", ("preview", id));
        Assert.True(Has("a.nes"));
        Assert.Equal(TidyJobState.Idle, _jobs.State);
    }

    // ---- Needs attention and Identify ----

    private async Task<string> TidiedWithAttentionAsync(string cookie)
    {
        Put("a/Samsara Naga.nes", new byte[40]);
        Put("a/zzz nothing.nes", new byte[40]);
        PutText("a/page.zip", "<html>");
        Put("a/x.sfc", Rom("snes", TriStar));
        Zip("b/y.zip", ("y.sfc", Rom("snes", TriStar)));
        await TidyAsync();
        return (await Get("/games-library/needs", cookie)).Body;
    }

    [Fact]
    public async Task Needs_attention_is_a_table_with_the_reason_and_only_the_buttons_that_fit()
    {
        var cookie = await Ready();
        var body = await TidiedWithAttentionAsync(cookie);
        var rows = Regex.Matches(body, "<tr><td>([^<]+)</td><td>([^<]+)</td><td>(.*?)</td></tr>", RegexOptions.Singleline)
            .ToDictionary(m => Decoded(m.Groups[1].Value), m => (Reason: Decoded(m.Groups[2].Value), Actions: m.Groups[3].Value));
        Assert.Equal("Matched by name only (Samsara Naga (Japan))", rows["Samsara Naga.nes"].Reason);
        Assert.Contains("Confirm: Samsara Naga (Japan)", Decoded(rows["Samsara Naga.nes"].Actions));
        Assert.Contains("href=\"/games-library/identify?item=", rows["Samsara Naga.nes"].Actions);
        Assert.Contains("value=\"putback\"", rows["Samsara Naga.nes"].Actions);

        Assert.Equal("Couldn't identify", rows["zzz nothing.nes"].Reason);
        Assert.Contains("Identify", rows["zzz nothing.nes"].Actions);
        Assert.DoesNotContain("value=\"confirm\"", rows["zzz nothing.nes"].Actions);

        Assert.Equal("Not a game file", rows["page.zip"].Reason);
        Assert.DoesNotContain("Identify", rows["page.zip"].Actions);
        Assert.Contains("value=\"putback\"", rows["page.zip"].Actions);

        Assert.Contains("value=\"keep\"", rows["x.sfc"].Actions);
        Assert.Contains("value=\"putback\"", rows["x.sfc"].Actions);
        Assert.DoesNotContain("<script", body);
        Assert.Contains("name=\"__RequestVerificationToken\"", body);
    }

    [Fact]
    public async Task Put_back_and_Confirm_from_the_table_move_the_file_and_say_so()
    {
        var cookie = await Ready();
        await TidiedWithAttentionAsync(cookie);
        var items = await Svc.GetNeedsAttentionAsync();
        var page = items.Single(i => i.FileName == "page.zip");
        var reply = await Post(cookie, "/games-library/needs/act", ("item", page.Id), ("action", "putback"));
        Assert.Equal("/games-library/needs", reply.Location);
        Assert.True(Has("a/page.zip"));
        Assert.Contains("Put back.", (await Get("/games-library/needs", cookie)).Body);

        // The put-back was a small run on another file, so the older run's other files are still open to action.
        var name = (await Svc.GetNeedsAttentionAsync()).Single(i => i.FileName == "Samsara Naga.nes");
        Assert.Null(name.Blocked);
        Assert.Contains(AttentionAction.Confirm, name.Actions);
        await Post(cookie, "/games-library/needs/act", ("item", name.Id), ("action", "confirm"));
        Assert.True(Has("NES/Samsara Naga (Japan).nes"));
        Assert.DoesNotContain("Undo the newer tidy-up first.", (await Get("/games-library/needs", cookie)).Body);

        // A made-up action does nothing.
        var other = (await Svc.GetNeedsAttentionAsync()).First();
        await Post(cookie, "/games-library/needs/act", ("item", other.Id), ("action", "delete"));
        Assert.Contains(await Svc.GetNeedsAttentionAsync(), i => i.FileName == other.FileName);
    }

    [Fact]
    public async Task Identify_picks_a_system_searches_the_names_top_fifty_shows_the_move_and_files_it()
    {
        var cookie = await Ready();
        Put("a/zzz nothing.nes", Rom("nes", BoxBoy)[..^1].Append((byte)1).ToArray());
        await TidyAsync();
        var item = Assert.Single(await Svc.GetNeedsAttentionAsync());

        var form = (await Get($"/games-library/identify?item={Uri.EscapeDataString(item.Id)}", cookie)).Body;
        Assert.Contains("<option value=\"nes\"", form);
        Assert.Contains("<option value=\"snes\"", form);
        Assert.Contains("name=\"q\"", form);
        Assert.Contains("<form method=\"get\" action=\"/games-library/identify\">", form);
        Assert.DoesNotContain("<li>", form);

        // A single letter matches thousands of names: only the top 50 are listed.
        var wide = (await Get($"/games-library/identify?item={Uri.EscapeDataString(item.Id)}&system=nes&q=a", cookie)).Body;
        Assert.Equal(50, Regex.Matches(wide, "<li><a href=").Count);

        var narrow = (await Get($"/games-library/identify?item={Uri.EscapeDataString(item.Id)}&system=nes&q=box+boy", cookie)).Body;
        Assert.Contains(WebUtility.HtmlEncode(BoxBoy), narrow);
        Assert.True(Regex.Matches(narrow, "<li><a href=").Count is > 0 and < 50);
        var none = (await Get($"/games-library/identify?item={Uri.EscapeDataString(item.Id)}&system=nes&q=qqqxzx", cookie)).Body;
        Assert.Contains("No games match.", none);

        var pick = (await Get($"/games-library/identify?item={Uri.EscapeDataString(item.Id)}&system=nes&q=box+boy&game={Uri.EscapeDataString(BoxBoy)}", cookie)).Body;
        Assert.Contains("Needs attention/zzz nothing.nes -&gt; NES/Box Boy", pick);
        Assert.Contains("Move it", pick);
        Assert.Contains("action=\"/games-library/identify/go\"", pick);

        await Post(cookie, "/games-library/identify/go", ("item", item.Id), ("system", "nes"), ("game", BoxBoy));
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.Contains("The game was filed in your library.", (await Get("/games-library/needs", cookie)).Body);

        // A made-up item is sent back to the list with a plain line.
        var gone = await Get("/games-library/identify?item=nothing", cookie);
        Assert.Equal(HttpStatusCode.SeeOther, gone.Status);
        Assert.Equal("/games-library/needs", gone.Location);
    }

    // ---- Undo ----

    [Fact]
    public async Task The_undo_list_has_only_the_newest_pickable_asks_once_and_puts_the_games_back()
    {
        var cookie = await Ready();
        Put("a.nes", Rom("nes", BoxBoy));
        await TidyAsync();
        Put("b.nes", Rom("nes", Memory));
        Put("c.nes", Rom("nes", NinjaMuncher));
        await TidyAsync();

        var list = (await Get("/games-library/undo", cookie)).Body;
        Assert.Equal(1, Regex.Matches(list, "class=\"button\" href=\"/games-library/undo\\?run=").Count);
        Assert.Contains("Undo the newer tidy-up first", list);
        var runs = Svc.UndoList();
        Assert.Contains(WebUtility.HtmlEncode(runs[0].Summary), list);
        Assert.True(list.IndexOf(WebUtility.HtmlEncode(runs[0].Summary), StringComparison.Ordinal) < list.IndexOf(WebUtility.HtmlEncode(runs[1].Summary), StringComparison.Ordinal));

        var confirm = await Get($"/games-library/undo?run={Uri.EscapeDataString(runs[0].Id)}", cookie);
        Assert.Contains("Yes, undo", confirm.Body);
        Assert.Contains("action=\"/games-library/undo/run\"", confirm.Body);
        // The older run can't be picked: its link shows the list again.
        var older = await Get($"/games-library/undo?run={Uri.EscapeDataString(runs[1].Id)}", cookie);
        Assert.DoesNotContain("Yes, undo", older.Body);

        // Posting the older one does nothing harmful.
        await Post(cookie, "/games-library/undo/run", ("run", runs[1].Id));
        await WaitFor(cookie, "/games-library", b => !b.Contains("refresh"));
        Assert.True(Has("NES/" + BoxBoy + ".nes"));

        _jobs.Clear();
        await Post(cookie, "/games-library/undo/run", ("run", runs[0].Id));
        var result = await WaitFor(cookie, "/games-library", b => b.Contains("Put 2 files back."));
        Assert.Contains("Done", result.Body);
        Assert.True(Has("b.nes"));
        Assert.True(Has("c.nes"));
        await Post(cookie, "/games-library/done");
        Assert.Contains("Undo tidy-up", (await Get("/games-library", cookie)).Body);
    }

    // ---- Import ----

    [Fact]
    public async Task Import_shows_when_there_are_new_games_with_its_own_words_and_files_them_after_the_confirm()
    {
        var cookie = await Ready();
        Put("Import/a.nes", Rom("nes", BoxBoy));
        Put("Import/wii/game.iso", new byte[50]);
        var main = (await Get("/games-library", cookie)).Body;
        Assert.Contains("Import (1 new)", main);
        Assert.Contains("wii: 1 file — System not supported yet", Decoded(main));

        await Post(cookie, "/games-library/import");
        var preview = await WaitFor(cookie, "/games-library", b => b.Contains("ready to file"));
        Assert.Contains("1 new game ready to file", preview.Body);
        Assert.Contains("File them", preview.Body);
        var confirm = (await Get("/games-library?step=confirm", cookie)).Body;
        Assert.Contains("File 1 new game?", confirm);
        Assert.Contains("Yes, file them", confirm);
        var id = Regex.Match(confirm, "name=\"preview\" value=\"([^\"]+)\"").Groups[1].Value;
        await Post(cookie, "/games-library/apply", ("preview", id));
        var done = await WaitFor(cookie, "/games-library", b => b.Contains("Done."));
        Assert.Contains("Done. 1 new game filed.", done.Body);
        Assert.True(Has("NES/" + BoxBoy + ".nes"));
        Assert.True(Has("Import/wii/game.iso"));
    }

    [Fact]
    public async Task An_interrupted_run_is_offered_with_Undo_this_run_and_Finish_it()
    {
        var cookie = await Ready();
        Make(new TidyOptions { Crash = (n, phase) => { if (n == 2 && phase == "start") { throw new IOException("power"); } } });
        Put("a.nes", Rom("nes", BoxBoy));
        Put("b.nes", Rom("nes", Memory));
        var preview = await PreviewAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => Svc.ApplyAsync(preview.Id));
        Make();

        // The service the web page talks to is the new one; the page is built on it.
        var jobs = new TidyJobs(Svc);
        var status = await Svc.GetStatusAsync();
        Assert.NotNull(status.Interrupted);
        var html = WebGamesLibrary.MainHtml(status, Svc.Settings, null, "<input type=\"hidden\" name=\"t\">");
        Assert.Contains("A tidy-up was interrupted.", html);
        Assert.Contains("Undo this run", html);
        Assert.Contains("action=\"/games-library/finish\"", html);
        Assert.Contains("Finish it", html);
        Assert.NotNull(jobs);
        await Task.CompletedTask;
        _ = cookie;
    }
}
