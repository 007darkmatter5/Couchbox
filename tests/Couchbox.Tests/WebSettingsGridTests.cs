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

/// <summary>0.6.26: the computer's Settings home is a paged tile grid; every page leads back to its tile. Over real HTTP.</summary>
[Collection("WebPort")]
public sealed class WebSettingsGridTests : IDisposable
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-websettingsgrid-");
    private readonly WebSettingsService _web;
    private readonly AppsPaths _apps;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port = FreePort();
    private readonly HttpClient _http;

    public WebSettingsGridTests()
    {
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(pin.Create("1234"));
        var updatePaths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir.FullName, "version"),
            OsRelease = Path.Combine(_dir.FullName, "os-release"),
            StateDir = Path.Combine(_dir.FullName, "state"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
            RunDir = Path.Combine(_dir.FullName, "run"),
        };
        File.WriteAllText(updatePaths.VersionFile, "0.6.26\n");
        _apps = new AppsPaths { AppsDir = Path.Combine(_dir.FullName, "apps") };
        var games = new GamesPaths { ConfigDir = Path.Combine(_dir.FullName, "config") };
        Directory.CreateDirectory(_apps.AppsDir);
        var controls = new ControlsStore(new ControlsPaths { Directory = Path.Combine(_dir.FullName, "controls") });
        var client = new MockFolderClient(new FolderItem("games", "games", FolderTypes.Smb, FolderAccess.ReadWrite, "ROMs", FolderState.Online, null, true));
        var roms = new RomsFolderService(client, new FolderPaths { SharesDir = Path.Combine(_dir.FullName, "shares") }, new RomsFolderStore(games), _apps);
        var look = new LookStore(new LookPaths { Directory = Path.Combine(_dir.FullName, "look") });
        var door = new WebDoor(new WebShared(pin, client, new UpdateService(updatePaths, new NoChecker()),
            new FolderChangeNotifier(), new RemoteMode(new RemotePaths()), look, roms, controls, null, WebKit.Parts(roms, games)));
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

    private async Task<Reply> Get(string path, string? cookie = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (cookie is { Length: > 0 })
        {
            request.Headers.Add("Cookie", cookie);
        }

        var response = await _http.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    private async Task<string> SignIn(bool expectSettings = false)
    {
        Assert.True(_web.Accounts.Create("Owner", "correct horse battery").Ok);
        var page = await Get("/signin");
        var af = CookieHeader(page.SetCookies);
        var request = new HttpRequestMessage(HttpMethod.Post, "/signin")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Token(page.Body),
                ["username"] = "Owner",
                ["password"] = "correct horse battery",
            }),
        };
        request.Headers.Add("Cookie", af);
        var response = await _http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        if (expectSettings)
        {
            Assert.Equal("/settings", response.Headers.Location?.OriginalString);
        }

        var set = response.Headers.TryGetValues("Set-Cookie", out var v) ? v : [];
        return af + "; " + set.Single(c => c.StartsWith("cbx-session=")).Split(';')[0];
    }

    private static string[] TileIds(string html) =>
        Regex.Matches(html, "<a id=\"tile-([a-z-]+)\"").Select(m => m.Groups[1].Value).ToArray();

    [Fact]
    public async Task Sign_in_and_the_front_door_land_on_settings_and_it_needs_a_sign_in()
    {
        await _web.TurnOnAsync();
        Assert.Equal("/signin", (await Get("/settings")).Location);
        var cookie = await SignIn(expectSettings: true);
        Assert.Equal("/settings", (await Get("/", cookie)).Location);
        var page = await Get("/settings", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("<h1>Settings</h1>", page.Body);
        // Status is still a normal page, now the first tile.
        Assert.Equal(HttpStatusCode.OK, (await Get("/status", cookie)).Status);
        Assert.Equal("status", TileIds(page.Body)[0]);
    }

    [Fact]
    public async Task Tiles_follow_the_old_nav_order_and_conditions_and_games_makes_a_second_page_of_two()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();

        // Controllers is always there here; Retro Games only once installed: 8 tiles = 6 + 2.
        var one = await Get("/settings", cookie);
        Assert.Equal(["status", "folders", "updates", "background", "controllers", "pin"], TileIds(one.Body));
        Assert.Equal(["diagnostic", "notifications", "restart"], TileIds((await Get("/settings?page=2", cookie)).Body));

        InstallGames();
        var first = await Get("/settings", cookie);
        Assert.Equal(["status", "folders", "updates", "games", "background", "games-library"], TileIds(first.Body));
        Assert.Equal(["controllers", "pin", "diagnostic", "notifications", "restart"], TileIds((await Get("/settings?page=2", cookie)).Body));
        Assert.Contains("Check for and install a new version", first.Body);
        Assert.Contains("Retro Games", first.Body);
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("?page=1", 1)]
    [InlineData("?page=2", 2)]
    [InlineData("?page=0", 1)]
    [InlineData("?page=99", 2)]
    [InlineData("?page=abc", 1)]
    [InlineData("?page=-1", 1)]
    [InlineData("?page=%2B2", 1)]
    [InlineData("?page=1.5", 1)]
    [InlineData("?page=", 1)]
    [InlineData("?page=99999999999999999999", 1)]
    public async Task The_page_number_is_read_strictly_and_clamped(string query, int expected)
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        InstallGames();
        var body = (await Get("/settings" + query, cookie)).Body;
        Assert.Contains($"Page {expected} of 2", body);
        Assert.Equal(expected == 1 ? "status" : "controllers", TileIds(body)[0]);
    }

    [Fact]
    public async Task The_pager_shows_text_not_links_at_the_ends()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        InstallGames();

        var one = (await Get("/settings", cookie)).Body;
        Assert.Contains("<span class=\"button off\" aria-disabled=\"true\">Previous</span>", one);
        Assert.Contains("<a class=\"button plain\" href=\"/settings?page=2\">Next</a>", one);
        Assert.Contains("aria-live=\"polite\">Page 1 of 2</span>", one);

        var two = (await Get("/settings?page=2", cookie)).Body;
        Assert.Contains("<a class=\"button plain\" href=\"/settings?page=1\">Previous</a>", two);
        Assert.Contains("<span class=\"button off\" aria-disabled=\"true\">Next</span>", two);
        Assert.Contains("Page 2 of 2", two);
    }

    [Fact]
    public async Task Every_sub_page_has_a_back_link_to_the_page_of_its_tile()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        InstallGames();

        // 9 tiles: status, folders, updates, games, background, games-library | controllers, pin, diagnostic, restart.
        foreach (var (path, id, page) in new[]
        {
            ("/status", "status", 1), ("/folders", "folders", 1), ("/folders/add", "folders", 1), ("/updates", "updates", 1),
            ("/updates/update", "updates", 1), ("/games", "games", 1), ("/background", "background", 1), ("/controllers", "controllers", 2),
            ("/pin", "pin", 2), ("/diagnostic", "diagnostic", 2), ("/restart", "restart", 2),
        })
        {
            var body = (await Get(path, cookie)).Body;
            Assert.Contains($"<p class=\"back\"><a href=\"/settings?page={page}&from={id}#tile-{id}\">Back to Settings</a></p>", body);
        }

        // The settings page itself has no back link.
        Assert.DoesNotContain("Back to Settings", (await Get("/settings", cookie)).Body);
    }

    [Fact]
    public async Task Back_lands_on_the_right_page_and_marks_the_tile_it_came_from()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        InstallGames();

        // No page given: the page of the tile we came from.
        var back = (await Get("/settings?from=diagnostic", cookie)).Body;
        Assert.Contains("Page 2 of 2", back);
        Assert.Contains("<a id=\"tile-diagnostic\" class=\"tile last\" autofocus href=\"/diagnostic\">", back);
        Assert.Contains("<a id=\"tile-pin\" class=\"tile\" href=\"/pin\">", back);
        Assert.Single(Regex.Matches(back, "autofocus"));

        // The tile is on another page than the one shown: nothing is marked.
        var other = (await Get("/settings?page=1&from=diagnostic", cookie)).Body;
        Assert.DoesNotContain("autofocus", other);
        Assert.DoesNotContain("tile last", other);

        // A made-up or hostile value marks nothing and is never written back.
        foreach (var from in new[] { "nope", "%22%3E%3Cb%3E", "status%0d%0a", "" })
        {
            var junk = (await Get("/settings?from=" + from, cookie)).Body;
            Assert.DoesNotContain("autofocus", junk);
            Assert.DoesNotContain("<b>", junk);
        }
    }

    [Fact]
    public async Task The_grid_page_has_no_inline_style_or_script_and_the_header_lists_no_pages()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        InstallGames();
        foreach (var path in new[] { "/settings", "/settings?page=2", "/settings?page=2&from=pin" })
        {
            var reply = await Get(path, cookie);
            Assert.DoesNotContain("style=", reply.Body);
            Assert.DoesNotMatch("<script(?![^>]*\\bsrc=)", reply.Body);
            Assert.Contains("style-src 'self'", string.Join(";", reply.Raw.Headers.GetValues("Content-Security-Policy")));
            var header = reply.Body[reply.Body.IndexOf("<header>", StringComparison.Ordinal)..reply.Body.IndexOf("</header>", StringComparison.Ordinal)];
            Assert.Contains("<a class=\"brand\" href=\"/settings\">Couchbox</a>", header);
            Assert.Contains("<a href=\"/settings\" class=\"here\">Settings</a>", header);
            Assert.Contains("Signed in as Owner", header);
            Assert.Contains("href=\"/signout\"", header);
            foreach (var gone in new[] { "/status", "/folders", "/updates", "/games", "/background", "/controllers", "/pin", "/diagnostic" })
            {
                Assert.DoesNotContain($"href=\"{gone}\"", header);
            }
        }

        // The tile pictures are inline SVG, drawn by the style sheet.
        var grid = (await Get("/settings", cookie)).Body;
        Assert.Contains("<svg class=\"tile-icon\"", grid);
        // Presentation attributes keep the icon small and outlined even if the style sheet is missing or stale.
        Assert.Matches("<svg class=\"tile-icon\" width=\"40\" height=\"40\" fill=\"none\" stroke=\"currentColor\"", grid);
        // The style sheet link carries the running version, so an update never reuses a cached old sheet.
        Assert.Matches("<link rel=\"stylesheet\" href=\"/couchbox\\.css\\?v=[^\"&<>]+\">", grid);
        var versioned = await Get("/couchbox.css?v=x");
        Assert.Equal(200, (int)versioned.Raw.StatusCode);
        Assert.Contains(".tiles {", versioned.Body);
        var css = (await Get("/couchbox.css")).Body;
        Assert.Contains(".tiles {", css);
        Assert.Contains("@media (max-width: 640px)", css);
    }

    [Fact]
    public async Task Sign_in_and_setup_headers_are_unchanged_and_have_no_settings_link()
    {
        await _web.TurnOnAsync();
        var signin = (await Get("/signin")).Body;
        Assert.DoesNotContain("Back to Settings", signin);
        Assert.DoesNotContain(">Settings</a>", signin);
        Assert.Contains("<span class=\"brand\">Couchbox</span>", signin);
    }

    [Theory]
    [InlineData("abc", 2, 1)]
    [InlineData("2", 2, 2)]
    [InlineData("5", 2, 2)]
    [InlineData("0", 3, 1)]
    [InlineData(null, 3, 1)]
    [InlineData("+1", 3, 1)]
    public void ParsePage_is_strict_and_clamped(string? text, int pages, int expected) =>
        Assert.Equal(expected, WebSettingsGrid.ParsePage(text, pages));
}
