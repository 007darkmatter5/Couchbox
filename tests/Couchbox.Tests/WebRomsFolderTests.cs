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

/// <summary>The web "Games" page and its ROMs folder browser (0.6.22), over real HTTP like WebBackgroundTests.</summary>
[Collection("WebPort")]
public sealed class WebRomsFolderTests : IDisposable
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-webroms-");
    private readonly WebSettingsService _web;
    private readonly AppsPaths _apps;
    private readonly GamesPaths _games;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port = FreePort();
    private readonly HttpClient _http;
    private readonly FakeTidyRoots _roots = new();
    private readonly string _library;

    public WebRomsFolderTests()
    {
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(pin.Create("1234"));
        var paths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir.FullName, "version"),
            OsRelease = Path.Combine(_dir.FullName, "os-release"),
            StateDir = Path.Combine(_dir.FullName, "state"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
            RunDir = Path.Combine(_dir.FullName, "run"),
        };
        File.WriteAllText(paths.VersionFile, "0.6.22\n");
        _apps = new AppsPaths { AppsDir = Path.Combine(_dir.FullName, "apps") };
        _games = new GamesPaths { ConfigDir = Path.Combine(_dir.FullName, "config") };
        Directory.CreateDirectory(_apps.AppsDir);
        _library = Path.Combine(_dir.FullName, "library");
        Directory.CreateDirectory(_library);
        _roots.List.Add(new TidyRoot("games", "games", _library, true));
        var client = new MockFolderClient(
            Folder("games"),
            Folder("ro", access: FolderAccess.ReadOnly),
            Folder("media", "Movies, shows and music"));
        var roms = new RomsFolderService(client, new FolderPaths { SharesDir = Path.Combine(_dir.FullName, "shares") }, new RomsFolderStore(_games), _apps);
        var look = new LookStore(new LookPaths { Directory = Path.Combine(_dir.FullName, "look") });
        var door = new WebDoor(new WebShared(pin, client, new UpdateService(paths, new NoChecker()),
            new FolderChangeNotifier(), new RemoteMode(new RemotePaths()), look, roms, Parts: WebKit.Parts(roms, _games, folders: new StandardFolders(_roots))));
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

    private static FolderItem Folder(string id, string? usedFor = "ROMs", string access = FolderAccess.ReadWrite) =>
        new(id, id, FolderTypes.Smb, access, usedFor, FolderState.Online, null, true);

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private void Install() =>
        InstalledStore.Write(_apps, [new InstalledApp("games", "1.0", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);

    private string Share(string relative)
    {
        var path = Path.Combine(_dir.FullName, "shares", relative);
        Directory.CreateDirectory(path);
        return path;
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

    /// <summary>A signed-in cookie and a token that goes with it, taken from the Status page's forms-free token.</summary>
    private async Task<(string Cookie, string Token)> Ready()
    {
        Install();
        var cookie = await SignIn();
        var session = cookie.Split("; ").Last(c => c.StartsWith("cbx-session="));
        // Any page with a form gives a token: the "Use this folder" form of a folder inside a Games folder.
        Share("games/ROMs/nes");
        var page = await Get("/games/roms?f=games&p=ROMs", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        var af = page.SetCookies.Any(c => c.StartsWith("cbx-af=")) ? CookieHeader(page.SetCookies) : cookie.Split("; ").First(c => c.StartsWith("cbx-af="));
        return (af + "; " + session, Token(page.Body));
    }

    private Task<Reply> Post(string path, string cookie, string? token, params (string Key, string Value)[] fields)
    {
        var form = fields.ToDictionary(f => f.Key, f => f.Value);
        if (token is not null)
        {
            form["__RequestVerificationToken"] = token;
        }

        return Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) }, cookie);
    }

    private async Task<string> Flash(string cookie)
    {
        var page = await Get("/games", cookie);
        var m = Regex.Match(page.Body, "<p class=\"note( bad)?\" role=\"status\">([^<]*)</p>");
        return WebUtility.HtmlDecode(m.Groups[2].Value);
    }

    [Fact]
    public async Task The_Games_menu_item_and_page_exist_only_while_Games_is_installed()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        Assert.DoesNotContain("tile-games", (await Get("/settings", cookie)).Body);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/games", cookie)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/games/roms", cookie)).Status);

        Install();
        var page = await Get("/games", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("from=games#tile-games\">Back to Settings</a>", page.Body);
        Assert.Contains("<a id=\"tile-games\" class=\"tile\" href=\"/games\">", (await Get("/settings", cookie)).Body);
    }

    [Fact]
    public async Task Removing_Games_takes_its_tiles_and_pages_away_and_the_old_addresses_say_so_kindly_and_putting_it_back_brings_them_back()
    {
        await _web.TurnOnAsync();
        Install();
        var cookie = await SignIn();
        Assert.Contains("id=\"tile-games\"", (await Get("/settings", cookie)).Body);

        InstalledStore.Write(_apps, []);
        var settings = (await Get("/settings", cookie)).Body;
        Assert.DoesNotContain("tile-games", settings);
        Assert.DoesNotContain("Games library", settings);
        foreach (var path in new[] { "/games", "/games/roms", "/games/roms?f=games&p=ROMs", "/games-library", "/games-library/undo", "/games-library/identify" })
        {
            var gone = await Get(path, cookie);
            Assert.Equal(HttpStatusCode.NotFound, gone.Status);
            Assert.Contains("Retro Games isn&#39;t installed. You can add it from the Store on the TV.", gone.Body);
            Assert.Contains("href=\"/settings\">Back to Settings</a>", gone.Body);
        }

        // Without a session the same addresses still go to sign-in (the PIN and sign-in gates are the page frame's, not the app's).
        Assert.Equal("/signin", (await Get("/games-library")).Location);

        Install();
        Assert.Equal(HttpStatusCode.OK, (await Get("/games", cookie)).Status);
        Assert.Contains("id=\"tile-games-library\"", (await Get("/settings", cookie)).Body);
    }

    [Fact]
    public async Task Without_a_session_the_pages_go_to_sign_in()
    {
        await _web.TurnOnAsync();
        foreach (var path in new[] { "/games", "/games/roms?f=games" })
        {
            var reply = await Get(path);
            Assert.Equal(HttpStatusCode.Redirect, reply.Status);
            Assert.Equal("/signin", reply.Location);
        }
    }

    [Fact]
    public async Task The_page_shows_the_current_choice_and_a_button_to_the_browser()
    {
        await _web.TurnOnAsync();
        Install();
        var cookie = await SignIn();
        var page = await Get("/games", cookie);
        Assert.Contains("ROMs folder", page.Body);
        Assert.Contains("Not chosen yet", page.Body);
        Assert.Contains("href=\"/games/roms\"", page.Body);

        new RomsFolderStore(_games).Save(new RomsPick("games", "ROMs/nes"));
        Assert.Contains("games / ROMs / nes", (await Get("/games", cookie)).Body);
    }

    [Fact]
    public async Task The_browser_lists_only_online_Games_folders_then_only_subfolders_and_never_a_mount_path()
    {
        await _web.TurnOnAsync();
        Install();
        Share("games/ROMs/nes");
        Share("games/Other");
        Share("games/.hidden");
        File.WriteAllText(Path.Combine(_dir.FullName, "shares/games/readme.txt"), "x");
        Share("media/Pictures");
        var cookie = await SignIn();

        var first = await Get("/games/roms", cookie);
        Assert.Contains(">games</a>", first.Body);
        Assert.Contains(">ro</a>", first.Body);
        Assert.DoesNotContain(">media</a>", first.Body);

        var root = await Get("/games/roms?f=games", cookie);
        Assert.Contains("p=ROMs\">ROMs</a>", root.Body);
        Assert.Contains("p=Other\">Other</a>", root.Body);
        Assert.DoesNotContain("hidden", root.Body);
        Assert.DoesNotContain("readme", root.Body);
        Assert.DoesNotContain("Use this folder", root.Body);
        Assert.DoesNotContain("Create ROMs folder", root.Body);

        var nested = await Get("/games/roms?f=games&p=ROMs", cookie);
        Assert.Contains("p=ROMs%2Fnes\">nes</a>", nested.Body);
        Assert.Contains("Use this folder", nested.Body);
        Assert.Contains("action=\"/games/roms/use\"", nested.Body);
        foreach (var body in new[] { first.Body, root.Body, nested.Body })
        {
            Assert.DoesNotContain(_dir.FullName, body);
            Assert.DoesNotContain("/shares/", body);
        }
    }

    [Fact]
    public async Task Names_are_encoded_in_the_page()
    {
        await _web.TurnOnAsync();
        Install();
        Share("games/ROMs");
        Share("games/<b>x&y");
        var page = await Get("/games/roms?f=games", await SignIn());
        Assert.DoesNotContain("<b>x", page.Body);
        Assert.Contains("&lt;b&gt;x&amp;y", page.Body);
    }

    [Fact]
    public async Task Use_this_folder_saves_the_pick_and_says_so()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var reply = await Post("/games/roms/use", cookie, token, ("f", "games"), ("p", "ROMs/nes"));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/games", reply.Location);
        Assert.Equal(new RomsPick("games", "ROMs/nes"), new RomsFolderStore(_games).Load());
        Assert.Equal("ROMs folder saved.", await Flash(cookie));
    }

    [Fact]
    public async Task Create_ROMs_folder_makes_it_and_opens_it()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        Directory.Delete(Path.Combine(_dir.FullName, "shares/games/ROMs"), true);
        Share("games/Other");
        var root = await Get("/games/roms?f=games", cookie);
        Assert.Contains("action=\"/games/roms/create\"", root.Body);
        Assert.Contains("Create ROMs folder", root.Body);

        var reply = await Post("/games/roms/create", cookie, token, ("f", "games"));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/games/roms?f=games&p=ROMs", reply.Location);
        Assert.True(Directory.Exists(Path.Combine(_dir.FullName, "shares/games/ROMs")));
        Assert.Contains("Use this folder", (await Get(reply.Location!, cookie)).Body);
    }

    [Fact]
    public async Task A_read_only_folder_gets_the_sentence_and_no_Create_and_the_post_makes_nothing()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        Share("ro/Other");
        var root = await Get("/games/roms?f=ro", cookie);
        Assert.Contains(WebUtility.HtmlEncode(RomsFolderService.ReadOnlyText), root.Body);
        Assert.DoesNotContain("Create ROMs folder", root.Body);

        var reply = await Post("/games/roms/create", cookie, token, ("f", "ro"));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.False(Directory.Exists(Path.Combine(_dir.FullName, "shares/ro/ROMs")));
        Assert.Equal(RomsFolderService.ReadOnlyText, await Flash(cookie));
    }

    [Theory]
    [InlineData("games", "..")]
    [InlineData("games", "../outside")]
    [InlineData("games", "/etc")]
    [InlineData("games", "ROMs/../..")]
    [InlineData("games", "ROMs\\nes")]
    [InlineData("games", ".hidden")]
    [InlineData("games", "ROMs//nes")]
    [InlineData("media", "ROMs")]
    [InlineData("nope", "ROMs")]
    [InlineData("../games", "ROMs")]
    public async Task A_bad_folder_or_path_is_refused_on_the_page_and_on_save(string f, string p)
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        Share("media/ROMs");
        var page = await Get("/games/roms?f=" + Uri.EscapeDataString(f) + "&p=" + Uri.EscapeDataString(p), cookie);
        Assert.Equal(HttpStatusCode.BadRequest, page.Status);
        Assert.Contains("That folder can&#39;t be used.", page.Body.Replace("&#x27;", "&#39;"));

        var save = await Post("/games/roms/use", cookie, token, ("f", f), ("p", p));
        Assert.Equal(HttpStatusCode.BadRequest, save.Status);
        Assert.Null(new RomsFolderStore(_games).Load());
    }

    [Fact]
    public async Task A_link_out_of_the_share_is_never_followed()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var outside = Path.Combine(_dir.FullName, "outside");
        Directory.CreateDirectory(outside);
        Directory.CreateSymbolicLink(Path.Combine(_dir.FullName, "shares/games/Link"), outside);
        Assert.DoesNotContain(">Link</a>", (await Get("/games/roms?f=games", cookie)).Body);
        var linked = await Get("/games/roms?f=games&p=Link", cookie);
        Assert.Contains("Couldn&#39;t open that folder.", linked.Body.Replace("&#x27;", "&#39;"));
        Assert.DoesNotContain("Use this folder", linked.Body);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post("/games/roms/use", cookie, token, ("f", "games"), ("p", "Link"))).Status);
        Assert.Null(new RomsFolderStore(_games).Load());
    }

    // ---- Set up library folders: preview (a GET that makes nothing), then Proceed (a POST with the CSRF token) ----

    private string[] Library() => [.. Directory.GetDirectories(_library).Select(Path.GetFileName).Select(n => n!).OrderBy(n => n, StringComparer.Ordinal)];

    [Fact]
    public async Task The_page_has_the_Set_up_library_folders_button_and_saving_a_ROMs_folder_makes_no_library_folders()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var page = await Get("/games", cookie);
        Assert.Contains("Set up library folders", page.Body);
        Assert.Contains("href=\"/games/roms/folders\"", page.Body);
        var reply = await Post("/games/roms/use", cookie, token, ("f", "games"), ("p", "ROMs/nes"));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Empty(Library());
    }

    [Fact]
    public async Task The_preview_page_shows_each_folder_and_makes_nothing_until_Proceed()
    {
        await _web.TurnOnAsync();
        var (cookie, _) = await Ready();
        Directory.CreateDirectory(Path.Combine(_library, "import"));
        var page = await Get("/games/roms/folders", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Import \u2014 already exists", page.Body);
        Assert.Contains("Needs attention \u2014 missing, will create", page.Body);
        Assert.Contains("action=\"/games/roms/folders/proceed\"", page.Body);
        Assert.Contains("Proceed", page.Body);
        Assert.Contains("Cancel", page.Body);
        Assert.Equal(["import"], Library());
    }

    [Fact]
    public async Task Proceed_makes_the_missing_folders_needs_the_token_and_says_what_was_made()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var refused = await Post("/games/roms/folders/proceed", cookie, null);
        Assert.Equal(HttpStatusCode.SeeOther, refused.Status);
        Assert.Equal("/games?expired=1", refused.Location);
        var wrong = await Post("/games/roms/folders/proceed", cookie, "wrong");
        Assert.Equal("/games?expired=1", wrong.Location);
        Assert.Empty(Library());

        var reply = await Post("/games/roms/folders/proceed", cookie, token);
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("Created Import and Needs attention.", await Flash(cookie));
        Assert.Equal(["Import", "Needs attention"], Library());

        var again = await Get("/games/roms/folders", cookie);
        Assert.Contains(StandardFolders.AllExistText, again.Body);
        Assert.DoesNotContain("action=\"/games/roms/folders/proceed\"", again.Body);
        var second = await Post("/games/roms/folders/proceed", cookie, token);
        Assert.Equal(HttpStatusCode.SeeOther, second.Status);
        Assert.Equal(["Import", "Needs attention"], Library());
    }

    [Fact]
    public async Task The_preview_and_Proceed_say_when_there_is_no_ROMs_folder_or_it_is_read_only()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        _roots.List.Clear();
        Assert.Contains(StandardFolders.NoRomsText, (await Get("/games/roms/folders", cookie)).Body);
        await Post("/games/roms/folders/proceed", cookie, token);
        Assert.Equal(StandardFolders.NoRomsText, await Flash(cookie));
        _roots.List.Add(new TidyRoot("games", "games", _library, false));
        var page = await Get("/games/roms/folders", cookie);
        Assert.Contains(WebUtility.HtmlEncode(StandardFolders.ReadOnlyText), page.Body);
        Assert.DoesNotContain("action=\"/games/roms/folders/proceed\"", page.Body);
        await Post("/games/roms/folders/proceed", cookie, token);
        Assert.Equal(StandardFolders.ReadOnlyText, await Flash(cookie));
        Assert.Empty(Library());
    }

    [Fact]
    public async Task The_library_folder_pages_need_signing_in_and_Retro_Games_installed()
    {
        await _web.TurnOnAsync();
        var anon = await Get("/games/roms/folders");
        Assert.NotEqual(HttpStatusCode.OK, anon.Status);
        var cookie = await SignIn();
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/games/roms/folders", cookie)).Status);
    }

    [Fact]
    public async Task The_posts_need_the_antiforgery_token()
    {
        await _web.TurnOnAsync();
        var (cookie, _) = await Ready();
        var use = await Post("/games/roms/use", cookie, null, ("f", "games"), ("p", "ROMs/nes"));
        Assert.Equal(HttpStatusCode.SeeOther, use.Status);
        Assert.Equal("/games?expired=1", use.Location);
        Assert.Null(new RomsFolderStore(_games).Load());

        Directory.Delete(Path.Combine(_dir.FullName, "shares/games/ROMs"), true);
        var create = await Post("/games/roms/create", cookie, "wrong", ("f", "games"));
        Assert.Equal(HttpStatusCode.SeeOther, create.Status);
        Assert.Equal("/games?expired=1", create.Location);
        Assert.False(Directory.Exists(Path.Combine(_dir.FullName, "shares/games/ROMs")));
    }
}
