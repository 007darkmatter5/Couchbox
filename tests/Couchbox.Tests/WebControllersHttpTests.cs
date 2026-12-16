using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.25: the /controllers page and the folded updates status bar, over real HTTP like WebRomsFolderTests.</summary>
[Collection("WebPort")]
public sealed class WebControllersHttpTests : IDisposable
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-webctlhttp-");
    private readonly WebSettingsService _web;
    private readonly AppsPaths _apps;
    private readonly GamesPaths _games;
    private readonly UpdatePaths _updatePaths;
    private readonly ControlsStore _controls;
    private readonly LeaveGameStore _leave;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port = FreePort();
    private readonly HttpClient _http;

    public WebControllersHttpTests()
    {
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(pin.Create("1234"));
        _updatePaths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir.FullName, "version"),
            OsRelease = Path.Combine(_dir.FullName, "os-release"),
            StateDir = Path.Combine(_dir.FullName, "state"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
            RunDir = Path.Combine(_dir.FullName, "run"),
        };
        File.WriteAllText(_updatePaths.VersionFile, "0.6.25\n");
        _apps = new AppsPaths { AppsDir = Path.Combine(_dir.FullName, "apps") };
        _games = new GamesPaths { ConfigDir = Path.Combine(_dir.FullName, "config") };
        Directory.CreateDirectory(_apps.AppsDir);
        _controls = new ControlsStore(new ControlsPaths { Directory = Path.Combine(_dir.FullName, "controls") });
        _leave = new LeaveGameStore(_games);
        var client = new MockFolderClient(new FolderItem("games", "games", FolderTypes.Smb, FolderAccess.ReadWrite, "ROMs", FolderState.Online, null, true));
        var roms = new RomsFolderService(client, new FolderPaths { SharesDir = Path.Combine(_dir.FullName, "shares") }, new RomsFolderStore(_games), _apps);
        var look = new LookStore(new LookPaths { Directory = Path.Combine(_dir.FullName, "look") });
        var door = new WebDoor(new WebShared(pin, client, new UpdateService(_updatePaths, new NoChecker()),
            new FolderChangeNotifier(), new RemoteMode(new RemotePaths()), look, roms, _controls, null, WebKit.Parts(roms, _games)));
        var webPaths = new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") };
        _web = new WebSettingsService(
            webPaths, pin, door, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox8"),
            accounts: new WebAccounts(webPaths, null, 100_000));
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_port}"),
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    public void Dispose()
    {
        _web.TurnOffAsync().GetAwaiter().GetResult();
        _http.Dispose();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _oldPort);
        _dir.Delete(true);
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private void InstallGames() =>
        InstalledStore.Write(_apps, [new InstalledApp("games", "1.0", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);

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

    private async Task<Reply> Post(string path, string cookie, string token, params (string Key, string Value)[] fields)
    {
        var form = fields.ToDictionary(f => f.Key, f => f.Value);
        form["__RequestVerificationToken"] = token;
        return await Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) }, cookie);
    }

    private static (string, string)[] AllPad(params (string Key, string Value)[] changes)
    {
        var fields = ControlsMap.DefaultController().Select(p => ("pad-" + p.Key, p.Value.ToString())).ToList();
        foreach (var (key, value) in changes)
        {
            fields[fields.FindIndex(f => f.Item1 == key)] = (key, value);
        }

        return [.. fields];
    }

    private static string FlashOf(string html)
    {
        var m = Regex.Match(html, "<p class=\"note( bad)?\" role=\"status\">([^<]*)</p>");
        return WebUtility.HtmlDecode(m.Groups[2].Value);
    }

    [Fact]
    public async Task The_page_needs_a_sign_in_is_a_settings_tile_and_has_no_inline_styles_or_scripts()
    {
        await _web.TurnOnAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await Get("/controllers")).Status);
        var cookie = await SignIn();
        var page = await Get("/controllers", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        // 0.6.26: no header row of pages. The page leads back to its tile, and the grid has the tile.
        Assert.Contains("from=controllers#tile-controllers\">Back to Settings</a>", page.Body);
        var grid = (await Get("/settings", cookie)).Body + (await Get("/settings?page=2", cookie)).Body;
        Assert.Contains("<a id=\"tile-controllers\" class=\"tile\" href=\"/controllers\">", grid);
        Assert.Contains("What each choice does", page.Body);
        Assert.DoesNotContain("style=", page.Body);
        Assert.DoesNotContain("<script", page.Body);
        // Games is not installed: no Leave a game form, no Retro Games link.
        Assert.DoesNotContain("/controllers/leave", page.Body);
        Assert.DoesNotContain("Retro Games", page.Body);
    }

    [Fact]
    public async Task Saving_the_controller_buttons_flashes_saved_and_changes_the_store_the_tv_uses()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var token = Token((await Get("/controllers", cookie)).Body);
        var reply = await Post("/controllers/controller", cookie, token, AllPad(("pad-X", "Home")));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/controllers", reply.Location);
        Assert.Equal(ControlAction.Home, _controls.Current.Get(PadButton.X));

        var page = await Get("/controllers", cookie);
        Assert.Equal("Saved.", FlashOf(page.Body));
        Assert.Contains("<select name=\"pad-X\"><option value=\"Select\">Select</option><option value=\"Back\">Back</option><option value=\"Home\" selected>", page.Body);
    }

    [Fact]
    public async Task A_refused_form_changes_nothing_and_says_why()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var token = Token((await Get("/controllers", cookie)).Body);

        var none = AllPad(ControlsMap.DefaultController().Keys.Select(k => ("pad-" + k, "Nothing")).ToArray());
        var reply = await Post("/controllers/controller", cookie, token, none);
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal(ControlAction.Select, _controls.Current.Get(PadButton.A));
        Assert.Equal(ControlsPageModel.RefusedText, FlashOf((await Get("/controllers", cookie)).Body));

        var unknown = await Post("/controllers/mouse", cookie, token, ("mouse-Left", "Search"));
        Assert.Equal(HttpStatusCode.SeeOther, unknown.Status);
        Assert.Equal(WebControllersPage.UnknownText, FlashOf((await Get("/controllers", cookie)).Body));
        Assert.Equal(ControlAction.Select, _controls.Current.Get(MouseButton.Left));
    }

    [Fact]
    public async Task Leave_a_game_is_shown_and_saved_only_while_games_is_installed()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var token = Token((await Get("/controllers", cookie)).Body);

        // Not installed: the form is refused even if someone posts it.
        await Post("/controllers/leave", cookie, token, ("choice", "lb-rb"));
        Assert.Equal(LeaveChoice.StartSelect, _leave.Load().Choice);

        InstallGames();
        var page = await Get("/controllers", cookie);
        Assert.Contains("Leave a game", page.Body);
        Assert.Contains("href=\"/settings?page=1&from=controllers#tile-controllers\"", page.Body.Replace("page=2", "page=1"));
        Assert.Contains("id=\"tile-games\"", (await Get("/settings", cookie)).Body);
        Assert.Contains(WebUtility.HtmlEncode(WebLeaveGame.RecordHint), page.Body);
        var reply = await Post("/controllers/leave", cookie, Token(page.Body), ("choice", "lb-rb"));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal(LeaveChoice.LbRb, _leave.Load().Choice);

        // The TV's Settings > Retro Games page loads this file each time it opens (GameSettingsPageModel's constructor), so
        // the next visit shows the new choice.
        Assert.Equal("Hold LB + RB for 2 seconds", GameSettingsPageModel.Describe(_leave.Load()));
    }

    [Fact]
    public async Task An_expired_form_lands_back_on_the_controllers_page()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        foreach (var path in new[] { "/controllers/leave", "/controllers/controller", "/controllers/mouse" })
        {
            var reply = await Send(new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = "stale" }),
            }, cookie);
            Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
            Assert.Equal("/controllers?expired=1", reply.Location);
        }
    }

    [Fact]
    public async Task The_updates_status_bar_is_the_progress_bar_with_one_percent_and_no_progress_element()
    {
        Directory.CreateDirectory(_updatePaths.StatusDir);
        File.WriteAllText(_updatePaths.StatusFile,
            $$"""{"state":"downloading","version":"0.6.26","percent":51,"updatedAt":{{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}}""");
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var page = await Get("/updates", cookie);
        Assert.DoesNotContain("<progress", page.Body);
        Assert.Contains("class=\"note progress fill-51\" role=\"status\"", page.Body);
        Assert.Contains("role=\"progressbar\"", page.Body);
        Assert.Contains("aria-valuenow=\"51\"", page.Body);
        Assert.Single(Regex.Matches(page.Body, "51%"));
        Assert.Contains("Downloading… 51%", page.Body);

        // The width classes live in the style sheet, never inline.
        var css = await Get("/couchbox.css");
        Assert.Contains(".fill-0 {", css.Body);
        Assert.Contains(".fill-51 { background-image: linear-gradient(90deg, #a9c9ff 51%, #e6f0ff 51%); }", css.Body);
        Assert.Contains(".fill-100 {", css.Body);
        Assert.DoesNotContain(".fill-101", css.Body);
    }

    [Fact]
    public async Task Not_downloading_keeps_the_plain_note()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var page = await Get("/updates", cookie);
        Assert.DoesNotContain("progressbar", page.Body);
        Assert.DoesNotContain("<progress", page.Body);
        Assert.DoesNotContain(" fill-", page.Body);
    }
}
