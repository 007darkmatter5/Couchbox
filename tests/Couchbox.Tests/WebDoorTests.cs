using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The real LAN listener, over real HTTP on a free port (COUCHBOX_WEB_PORT), with mock folder and update helpers.</summary>
[Collection("WebPort")]
public sealed class WebDoorTests : IDisposable
{
    private sealed class FakeChecker : IUpdateChecker
    {
        public int Calls;

        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult<UpdateOffer?>(null);
        }
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-door-");
    private readonly MockFolderClient _folders = new(
        new FolderItem("games", "Games", FolderTypes.Smb, FolderAccess.ReadOnly, "ROMs", FolderState.Online, null, true),
        new FolderItem("movies", "Movies", FolderTypes.Nfs, FolderAccess.ReadWrite, null, FolderState.Offline, null, false));
    private readonly FakeChecker _checker = new();
    private readonly FolderChangeNotifier _changes = new();
    private readonly PinStore _pin;
    private readonly UpdatePaths _paths;
    private readonly UpdateService _updates;
    private readonly WebSettingsService _web;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port = FreePort();
    private readonly HttpClient _http;

    public WebDoorTests()
    {
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        _pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(_pin.Create("1234"));
        _paths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir.FullName, "version"),
            OsRelease = Path.Combine(_dir.FullName, "os-release"),
            StateDir = Path.Combine(_dir.FullName, "state"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
            RunDir = Path.Combine(_dir.FullName, "run"),
        };
        File.WriteAllText(_paths.VersionFile, "0.6.8\n");
        _updates = new UpdateService(_paths, _checker);
        var door = new WebDoor(new WebShared(_pin, _folders, _updates, _changes));
        _web = new WebSettingsService(
            new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") }, _pin, door, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox8"));
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_port}"),
            Timeout = TimeSpan.FromSeconds(20),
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

    private static string CookieHeader(IEnumerable<string>? setCookies) =>
        string.Join("; ", (setCookies ?? []).Select(c => c.Split(';')[0]));

    private sealed record Reply(HttpStatusCode Status, string Body, HttpResponseMessage Raw)
    {
        public string? Location => Raw.Headers.Location?.OriginalString;

        public IEnumerable<string> SetCookies => Raw.Headers.TryGetValues("Set-Cookie", out var v) ? v : [];
    }

    private async Task<Reply> Send(HttpMethod method, string path, string? cookie = null, IEnumerable<KeyValuePair<string, string>>? form = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (cookie is { Length: > 0 })
        {
            request.Headers.Add("Cookie", cookie);
        }

        if (form is not null)
        {
            request.Content = new FormUrlEncodedContent(form);
        }

        var response = await _http.SendAsync(request);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(), response);
    }

    private static string Token(string html) =>
        WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);

    /// <summary>The sign-in page's antiforgery token and cookie, then a sign-in. Returns the session cookie.</summary>
    private async Task<string> SignIn(string pin = "1234", string? code = null)
    {
        var page = await Send(HttpMethod.Get, "/signin");
        var af = CookieHeader(page.SetCookies);
        var reply = await Send(HttpMethod.Post, "/signin", af, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(page.Body),
            ["pin"] = pin,
            ["code"] = code ?? _web.Code.Current().Code,
        });
        Assert.Equal(HttpStatusCode.Redirect, reply.Status);
        var session = reply.SetCookies.Single(c => c.StartsWith("cbx-session="));
        return af + "; " + session.Split(';')[0];
    }

    [Fact]
    public async Task The_whole_round_trip_turns_on_signs_in_loads_every_page_and_turns_off_with_the_port_closed()
    {
        // Nothing listens while it is off.
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.GetAsync("/signin"));

        await _web.TurnOnAsync();
        Assert.Equal(DoorState.Running, _web.Door);

        // The sign-in page is open to a visitor; everything else sends them there.
        var signin = await Send(HttpMethod.Get, "/signin");
        Assert.Equal(HttpStatusCode.OK, signin.Status);
        Assert.Contains("Code from the TV", signin.Body);
        foreach (var path in new[] { "/", "/status", "/folders", "/updates", "/pin", "/folders/add" })
        {
            var r = await Send(HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.Redirect, r.Status);
            Assert.Equal("/signin", r.Location);
        }

        var cookie = await SignIn();

        var status = await Send(HttpMethod.Get, "/status", cookie);
        Assert.Equal(HttpStatusCode.OK, status.Status);
        Assert.Contains("0.6.8", status.Body);
        Assert.Contains("http://couchbox8.local", status.Body);
        Assert.Contains("http://192.168.1.50", status.Body);
        Assert.Contains("Games", status.Body);
        Assert.Contains("Online", status.Body);
        Assert.Contains("Offline", status.Body);

        var folders = await Send(HttpMethod.Get, "/folders", cookie);
        Assert.Equal(HttpStatusCode.OK, folders.Status);
        Assert.Contains("Games", folders.Body);
        Assert.Contains("A password is saved", folders.Body);
        Assert.Contains("Can change files", folders.Body);

        var updates = await Send(HttpMethod.Get, "/updates", cookie);
        Assert.Equal(HttpStatusCode.OK, updates.Status);
        Assert.Contains("Check for updates", updates.Body);
        Assert.Contains("Update now", updates.Body);

        var pin = await Send(HttpMethod.Get, "/pin", cookie);
        Assert.Equal(HttpStatusCode.OK, pin.Status);
        Assert.Contains("Current PIN", pin.Body);
        Assert.Contains("New PIN again", pin.Body);

        // Turning it off closes the port and ends the sign-in.
        await _web.TurnOffAsync();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.GetAsync("/status"));
        using var probe = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => probe.ConnectAsync(IPAddress.Loopback, _port));
        Assert.Equal(0, _web.Sessions.Count);
        Assert.False(_web.IsOn);
    }

    [Fact]
    public async Task A_post_without_a_valid_antiforgery_token_is_refused_everywhere()
    {
        await _web.TurnOnAsync();
        var code = _web.Code.Current().Code;

        // No token at all.
        var none = await Send(HttpMethod.Post, "/signin", null, new Dictionary<string, string> { ["pin"] = "1234", ["code"] = code });
        Assert.Equal(HttpStatusCode.BadRequest, none.Status);

        // A real cookie but no field, and a field but the wrong cookie.
        var page = await Send(HttpMethod.Get, "/signin");
        var af = CookieHeader(page.SetCookies);
        var noField = await Send(HttpMethod.Post, "/signin", af, new Dictionary<string, string> { ["pin"] = "1234", ["code"] = code });
        Assert.Equal(HttpStatusCode.BadRequest, noField.Status);
        var other = await Send(HttpMethod.Get, "/signin");
        var wrongCookie = await Send(HttpMethod.Post, "/signin", CookieHeader(other.SetCookies), new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(page.Body), ["pin"] = "1234", ["code"] = code,
        });
        Assert.Equal(HttpStatusCode.BadRequest, wrongCookie.Status);
        Assert.Equal(0, _web.Sessions.Count);

        // Signed in, the other forms are the same.
        var cookie = await SignIn();
        foreach (var path in new[] { "/folders/add", "/folders/remove", "/updates/update", "/updates/check", "/pin", "/folders/find/start" })
        {
            var r = await Send(HttpMethod.Post, path, cookie, new Dictionary<string, string> { ["id"] = "games" });
            Assert.Equal(HttpStatusCode.BadRequest, r.Status);
        }

        Assert.Empty(_folders.Removed);
        Assert.False(File.Exists(_paths.RequestFile));
        Assert.Empty(_folders.Added);
    }

    [Fact]
    public async Task The_session_cookie_is_http_only_same_site_strict_and_not_secure()
    {
        await _web.TurnOnAsync();
        var page = await Send(HttpMethod.Get, "/signin");
        var af = CookieHeader(page.SetCookies);
        var reply = await Send(HttpMethod.Post, "/signin", af, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(page.Body), ["pin"] = "1234", ["code"] = _web.Code.Current().Code,
        });
        var cookie = reply.SetCookies.Single(c => c.StartsWith("cbx-session="));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Matches("^cbx-session=[0-9a-f]{64}", cookie);
    }

    [Fact]
    public async Task A_wrong_sign_in_says_so_and_the_pin_lockout_is_the_tvs()
    {
        await _web.TurnOnAsync();
        for (var i = 0; i < PinStore.MaxTries; i++)
        {
            var page = await Send(HttpMethod.Get, "/signin");
            var reply = await Send(HttpMethod.Post, "/signin", CookieHeader(page.SetCookies), new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Token(page.Body), ["pin"] = "0000", ["code"] = "000000",
            });
            Assert.Equal(HttpStatusCode.OK, reply.Status);
            Assert.DoesNotContain("cbx-session", string.Join(';', reply.SetCookies));
        }

        Assert.Equal(PinState.Locked, _pin.Status().State);
        var again = await Send(HttpMethod.Get, "/signin");
        var locked = await Send(HttpMethod.Post, "/signin", CookieHeader(again.SetCookies), new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(again.Body), ["pin"] = "1234", ["code"] = _web.Code.Current().Code,
        });
        Assert.Contains("Too many tries. Try again in", locked.Body);
    }

    [Fact]
    public async Task The_tvs_pin_flag_signs_nobody_in_and_a_web_sign_in_does_not_touch_it()
    {
        await _web.TurnOnAsync();
        var tv = new PinSession();
        tv.Unlock();
        var r = await Send(HttpMethod.Get, "/status");
        Assert.Equal(HttpStatusCode.Redirect, r.Status);

        var tv2 = new PinSession();
        await SignIn();
        Assert.False(tv2.IsUnlocked);
    }

    [Fact]
    public async Task Sign_out_and_a_second_use_of_the_same_code_end_up_signed_out()
    {
        await _web.TurnOnAsync();
        var code = _web.Code.Current().Code;
        var cookie = await SignIn(code: code);
        Assert.Equal(HttpStatusCode.Redirect, (await Send(HttpMethod.Get, "/signout", cookie)).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await Send(HttpMethod.Get, "/status", cookie)).Status);

        var page = await Send(HttpMethod.Get, "/signin");
        var reuse = await Send(HttpMethod.Post, "/signin", CookieHeader(page.SetCookies), new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(page.Body), ["pin"] = "1234", ["code"] = code,
        });
        Assert.Equal(HttpStatusCode.OK, reuse.Status);
    }

    [Fact]
    public async Task Adding_a_folder_tests_it_saves_it_and_never_echoes_the_password()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var changed = 0;
        _changes.Changed += () => changed++;
        var form = await Send(HttpMethod.Get, "/folders/add", cookie);
        Assert.Equal(HttpStatusCode.OK, form.Status);
        Assert.Contains("type=\"password\"", form.Body);
        Assert.Contains("Find on my network", form.Body);
        Assert.Contains("Can change files", form.Body);

        Dictionary<string, string> Fields(string action) => new()
        {
            ["__RequestVerificationToken"] = Token(form.Body),
            ["type"] = "smb", ["name"] = "Docs", ["server"] = "nas.local", ["folder"] = "docs",
            ["user"] = "mark", ["password"] = "hunter2-secret", ["access"] = "readwrite", ["usedfor"] = "", ["action"] = action,
        };

        var cookieAf = cookie;
        var tested = await Send(HttpMethod.Post, "/folders/add", cookieAf, Fields("test"));
        Assert.Equal(HttpStatusCode.OK, tested.Status);
        Assert.DoesNotContain("hunter2-secret", tested.Body);
        Assert.Contains("Connected", tested.Body);
        Assert.Equal("hunter2-secret", Assert.Single(_folders.Tested).Password);
        Assert.Equal("3.1.1", Regex.Match(tested.Body, "name=\"version\" value=\"([^\"]+)\"").Groups[1].Value);

        // A bad address is refused with the TV's own sentence and nothing is sent to the helper.
        var bad = Fields("save");
        bad["server"] = "not a server!";
        var refused = await Send(HttpMethod.Post, "/folders/add", cookieAf, bad);
        Assert.Contains(WebUtility.HtmlEncode("That doesn't look like a server name or address."), refused.Body);
        Assert.DoesNotContain("hunter2-secret", refused.Body);
        Assert.Empty(_folders.Added);

        var saved = await Send(HttpMethod.Post, "/folders/add", cookieAf, Fields("save"));
        Assert.Equal(HttpStatusCode.Redirect, saved.Status);
        Assert.DoesNotContain("hunter2-secret", saved.Body);
        var added = Assert.Single(_folders.Added);
        Assert.Equal(FolderAccess.ReadWrite, added.Access);
        Assert.Equal("Docs", added.Name);
        Assert.Equal(1, changed);

        var list = await Send(HttpMethod.Get, "/folders", cookie);
        Assert.Contains("Docs", list.Body);
        Assert.Contains("Added Docs.", list.Body);
        Assert.DoesNotContain("hunter2-secret", list.Body);
    }

    [Fact]
    public async Task Removing_a_folder_asks_first_then_removes_it_and_tells_the_tv()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var changed = 0;
        _changes.Changed += () => changed++;
        var confirm = await Send(HttpMethod.Get, "/folders/remove?id=movies", cookie);
        Assert.Contains("Remove <strong>Movies</strong>?", confirm.Body);
        Assert.Empty(_folders.Removed);

        var done = await Send(HttpMethod.Post, "/folders/remove", cookie, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(confirm.Body), ["id"] = "movies",
        });
        Assert.Equal(HttpStatusCode.Redirect, done.Status);
        Assert.Equal(["movies"], _folders.Removed);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Find_on_my_network_lists_servers_then_the_shares_and_asks_for_a_sign_in_when_needed()
    {
        _folders.Servers = [new DiscoveredServer("192.168.1.20", "UNAS"), new DiscoveredServer("192.168.1.30", "PC")];
        _folders.Shares["192.168.1.20"] = new MockFolderClient.MockShares(["Movies", "Games"], "mark", "secret");
        _folders.Shares["192.168.1.30"] = new MockFolderClient.MockShares(["Public"]);
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var add = await Send(HttpMethod.Get, "/folders/add", cookie);
        var token = Token(add.Body);
        Dictionary<string, string> F(params (string, string)[] more) =>
            new[] { ("__RequestVerificationToken", token) }.Concat(more).ToDictionary(x => x.Item1, x => x.Item2);

        var start = await Send(HttpMethod.Post, "/folders/find/start", cookie, F());
        Assert.Equal("/folders/find", start.Location);
        var list = await Send(HttpMethod.Get, "/folders/find", cookie);
        Assert.Contains("UNAS", list.Body);
        Assert.Contains("PC", list.Body);

        var guest = await Send(HttpMethod.Post, "/folders/find/server", cookie, F(("server", "192.168.1.30")));
        Assert.Contains("Public", guest.Body);
        Assert.Contains("/folders/browse?server=192.168.1.30&amp;share=Public", guest.Body);

        var needs = await Send(HttpMethod.Post, "/folders/find/server", cookie, F(("server", "192.168.1.20")));
        Assert.Contains("wants a user name and password", needs.Body);
        var wrong = await Send(HttpMethod.Post, "/folders/find/shares", cookie, F(("server", "192.168.1.20"), ("user", "mark"), ("password", "nope")));
        Assert.Contains(WebUtility.HtmlEncode(FolderSentences.SignInFailed), wrong.Body);
        Assert.DoesNotContain("nope", wrong.Body.Replace("nope-", ""));
        var right = await Send(HttpMethod.Post, "/folders/find/shares", cookie, F(("server", "192.168.1.20"), ("user", "mark"), ("password", "secret")));
        Assert.Contains("Movies", right.Body);
        Assert.DoesNotContain("secret", right.Body);

        var prefilled = await Send(HttpMethod.Get, "/folders/add?type=smb&server=192.168.1.20&folder=Movies&user=mark", cookie);
        Assert.Contains("value=\"192.168.1.20\"", prefilled.Body);
        Assert.Contains("value=\"Movies\"", prefilled.Body);
        Assert.Contains("again", prefilled.Body);
    }

    [Fact]
    public async Task Browsing_inside_a_share_goes_down_level_by_level_and_use_this_folder_fills_the_form()
    {
        _folders.Shares["192.168.1.30"] = new MockFolderClient.MockShares(["Media"]);
        _folders.Dirs["192.168.1.30/Media"] = ["Games", "Movies"];
        _folders.Dirs["192.168.1.30/Media/Games"] = ["SNES"];
        _folders.Dirs["192.168.1.30/Media/Movies"] = [];
        await _web.TurnOnAsync();
        var cookie = await SignIn();

        var top = await Send(HttpMethod.Get, "/folders/browse?server=192.168.1.30&share=Media", cookie);
        Assert.Equal(HttpStatusCode.OK, top.Status);
        Assert.Contains("Use this folder", top.Body);
        Assert.Contains("path=Games", top.Body);
        Assert.Contains("folder=Media&amp;user=guest", top.Body);

        var games = await Send(HttpMethod.Get, "/folders/browse?server=192.168.1.30&share=Media&path=Games", cookie);
        Assert.Contains("<strong>Games</strong>", games.Body);
        Assert.Contains("path=Games%2FSNES", games.Body);
        Assert.Contains("folder=Media%2FGames&amp;user=guest&amp;usedfor=games", games.Body);
        Assert.Contains("Up one level", games.Body);

        var empty = await Send(HttpMethod.Get, "/folders/browse?server=192.168.1.30&share=Media&path=Movies", cookie);
        Assert.Contains(SmbBrowse.EmptyText, empty.Body);
        Assert.Contains("Use this folder", empty.Body);

        var gone = await Send(HttpMethod.Get, "/folders/browse?server=192.168.1.30&share=Media&path=Nope", cookie);
        Assert.Contains(WebUtility.HtmlEncode(SmbBrowse.NotFoundText), gone.Body);

        var traversal = await Send(HttpMethod.Get, "/folders/browse?server=192.168.1.30&share=Media&path=..%2Fetc", cookie);
        Assert.Equal(HttpStatusCode.Redirect, traversal.Status);
        Assert.DoesNotContain(_folders.BrowseCalls, c => c.Path.Contains(".."));

        // Games start as "Can change files", media and plain stay "Read only"; the person can still change it.
        var gamesForm = await Send(HttpMethod.Get, "/folders/add?type=smb&server=192.168.1.30&folder=Media%2FGames&user=guest&usedfor=games", cookie);
        Assert.Contains("value=\"Media/Games\"", gamesForm.Body);
        Assert.Contains("value=\"Games\"", gamesForm.Body);
        Assert.Contains("<option value=\"readwrite\" selected>", gamesForm.Body);
        var mediaForm = await Send(HttpMethod.Get, "/folders/add?type=smb&server=192.168.1.30&folder=Media%2FMovies&user=guest&usedfor=media", cookie);
        Assert.Contains("<option value=\"readonly\" selected>", mediaForm.Body);
        var plain = await Send(HttpMethod.Get, "/folders/add?type=smb&server=192.168.1.30&folder=Media", cookie);
        Assert.Contains("<option value=\"readonly\" selected>", plain.Body);
    }

    [Fact]
    public async Task A_typed_sign_in_is_kept_behind_a_ticket_and_the_password_never_appears_in_a_page_or_link()
    {
        _folders.Shares["192.168.1.20"] = new MockFolderClient.MockShares(["Movies"], "mark", "secret");
        _folders.Dirs["192.168.1.20/Movies"] = ["Action"];
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var add = await Send(HttpMethod.Get, "/folders/add", cookie);
        var token = Token(add.Body);
        Dictionary<string, string> F(params (string, string)[] more) =>
            new[] { ("__RequestVerificationToken", token) }.Concat(more).ToDictionary(x => x.Item1, x => x.Item2);

        var shares = await Send(HttpMethod.Post, "/folders/find/shares", cookie, F(("server", "192.168.1.20"), ("user", "mark"), ("password", "secret")));
        Assert.DoesNotContain("secret", shares.Body);
        var link = Regex.Match(shares.Body, "href=\"(/folders/browse[^\"]+)\"").Groups[1].Value;
        Assert.Contains("&amp;t=", link);
        var browse = await Send(HttpMethod.Get, WebUtility.HtmlDecode(link), cookie);
        Assert.Contains("Action", browse.Body);
        Assert.DoesNotContain("secret", browse.Body);
        Assert.Contains(_folders.BrowseCalls, c => c is { User: "mark", Password: "secret" });

        // Without the ticket it is a guest, and a guest is turned away: the page asks for a sign-in.
        var bare = await Send(HttpMethod.Get, "/folders/browse?server=192.168.1.20&share=Movies", cookie);
        Assert.Contains("wants a user name and password", bare.Body);
        var wrong = await Send(HttpMethod.Post, "/folders/browse/signin", cookie, F(("server", "192.168.1.20"), ("share", "Movies"), ("path", ""), ("user", "mark"), ("password", "nope")));
        Assert.Equal(HttpStatusCode.Redirect, wrong.Status);
        var again = await Send(HttpMethod.Get, wrong.Location!, cookie);
        Assert.Contains(WebUtility.HtmlEncode("didn't work"), again.Body);
        Assert.DoesNotContain("nope", again.Body.Replace("nope-", ""));
        var right = await Send(HttpMethod.Post, "/folders/browse/signin", cookie, F(("server", "192.168.1.20"), ("share", "Movies"), ("path", ""), ("user", "mark"), ("password", "secret")));
        var ok = await Send(HttpMethod.Get, right.Location!, cookie);
        Assert.Contains("Action", ok.Body);
        Assert.DoesNotContain("secret", right.Location!);

        // A ticket belongs to the computer sign-in that typed it.
        var other = await SignIn(code: _web.Code.Current().Code);
        var stolen = await Send(HttpMethod.Get, right.Location!, other);
        Assert.Contains("wants a user name and password", stolen.Body);
    }

    [Fact]
    public async Task Changing_access_asks_first_for_can_change_files_and_goes_straight_to_read_only()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var list = await Send(HttpMethod.Get, "/folders", cookie);
        Assert.Contains("Change to Can change files", list.Body);
        Assert.Contains("Change to Read only", list.Body);

        var confirm = await Send(HttpMethod.Get, "/folders/access?id=games", cookie);
        Assert.Contains("Let apps change files in <strong>Games</strong>", confirm.Body);
        Assert.Empty(_folders.AccessChanges);
        var yes = await Send(HttpMethod.Post, "/folders/access", cookie, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(confirm.Body), ["id"] = "games", ["access"] = FolderAccess.ReadWrite,
        });
        Assert.Equal(HttpStatusCode.Redirect, yes.Status);
        Assert.Equal(("games", FolderAccess.ReadWrite), _folders.AccessChanges.Single());

        var back = await Send(HttpMethod.Post, "/folders/access", cookie, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(list.Body), ["id"] = "movies", ["access"] = FolderAccess.ReadOnly,
        });
        Assert.Equal(HttpStatusCode.Redirect, back.Status);
        Assert.Equal(2, _folders.AccessChanges.Count);

        var bad = await Send(HttpMethod.Post, "/folders/access", cookie, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(list.Body), ["id"] = "../x", ["access"] = "root",
        });
        Assert.Equal(HttpStatusCode.Redirect, bad.Status);
        Assert.Equal(2, _folders.AccessChanges.Count);
    }

    [Fact]
    public async Task Update_now_confirms_first_then_makes_the_same_request_the_tv_makes_and_shows_on_the_tv()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var tvSawIt = 0;
        _updates.Changed += () => tvSawIt++;

        var confirm = await Send(HttpMethod.Get, "/updates/update", cookie);
        Assert.Contains("This restarts the box", confirm.Body);
        Assert.False(File.Exists(_paths.RequestFile));

        var go = await Send(HttpMethod.Post, "/updates/update", cookie, new Dictionary<string, string> { ["__RequestVerificationToken"] = Token(confirm.Body) });
        Assert.Equal(HttpStatusCode.Redirect, go.Status);
        Assert.Equal("now\n", File.ReadAllText(_paths.RequestFile));
        Assert.True(tvSawIt > 0);
        Assert.True(_updates.Busy);

        var page = await Send(HttpMethod.Get, "/updates", cookie);
        Assert.Contains("Checking", page.Body);
    }

    [Fact]
    public async Task Check_for_updates_runs_the_same_in_process_checker()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var page = await Send(HttpMethod.Get, "/updates", cookie);
        var r = await Send(HttpMethod.Post, "/updates/check", cookie, new Dictionary<string, string> { ["__RequestVerificationToken"] = Token(page.Body) });
        Assert.Equal(HttpStatusCode.Redirect, r.Status);
        for (var i = 0; i < 100 && _checker.Calls == 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(1, _checker.Calls);
    }

    [Fact]
    public async Task Changing_the_pin_on_the_web_checks_the_old_one_ends_every_sign_in_and_needs_the_new_one()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var other = await SignIn(code: _web.Code.Current().Code);
        var page = await Send(HttpMethod.Get, "/pin", cookie);
        var token = Token(page.Body);
        Task<Reply> Change(string current, string next, string again) => Send(HttpMethod.Post, "/pin", cookie, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token, ["current"] = current, ["next"] = next, ["again"] = again,
        });

        Assert.Contains("not the same", (await Change("1234", "5555", "5556")).Body);
        Assert.Contains("exactly 4 digits", (await Change("1234", "55", "55")).Body);
        Assert.Contains("current PIN is not right", (await Change("0000", "5555", "5555")).Body);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/status", cookie)).Status);

        var done = await Change("1234", "5555", "5555");
        Assert.Equal(HttpStatusCode.Redirect, done.Status);
        Assert.Equal("/signin?m=pin", done.Location);
        Assert.Equal(PinResult.Correct, _pin.Verify("5555"));
        Assert.Equal(HttpStatusCode.Redirect, (await Send(HttpMethod.Get, "/status", cookie)).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await Send(HttpMethod.Get, "/status", other)).Status);

        var back = await Send(HttpMethod.Get, "/signin?m=pin");
        Assert.Contains("Your PIN was changed", back.Body);
    }

    [Fact]
    public async Task A_port_that_cannot_be_opened_is_an_error_on_the_tv_and_never_fatal()
    {
        using var squatter = new TcpListener(IPAddress.IPv6Any, _port);
        squatter.Server.DualMode = true;
        squatter.Start();
        await _web.TurnOnAsync();
        Assert.True(_web.IsOn);
        Assert.Equal(DoorState.Failed, _web.Door);
        var snap = _web.Snapshot();
        Assert.Null(snap.Code);
        Assert.Contains(_port.ToString(), snap.Error);
        await _web.TurnOffAsync();
        Assert.Equal(DoorState.Stopped, _web.Door);
    }

    [Fact]
    public async Task The_door_can_be_turned_on_and_off_again()
    {
        await _web.TurnOnAsync();
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/signin")).Status);
        await _web.TurnOffAsync();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => _http.GetAsync("/signin"));
        await _web.TurnOnAsync();
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, "/signin")).Status);
    }

    [Fact]
    public async Task The_script_is_served_and_only_self_scripts_are_allowed_in_the_add_form()
    {
        await _web.TurnOnAsync();
        var js = await Send(HttpMethod.Get, "/couchbox.js");
        Assert.Equal(HttpStatusCode.OK, js.Status);
        Assert.Equal("application/javascript", js.Raw.Content.Headers.ContentType?.MediaType);
        Assert.Contains("readwrite", js.Body);
        var csp = string.Join(";", js.Raw.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("script-src 'self'", csp);
        Assert.Contains("default-src 'none'", csp);

        var cookie = await SignIn();
        var form = await Send(HttpMethod.Get, "/folders/add?usedfor=games", cookie);
        Assert.Contains("<script src=\"/couchbox.js\"", form.Body);
        Assert.DoesNotContain("<script>", form.Body);
        Assert.Matches("(?s)<option value=\"readwrite\" selected>", form.Body);
    }

    [Fact]
    public async Task Pages_carry_the_safety_headers_and_no_scripts()
    {
        await _web.TurnOnAsync();
        var page = await Send(HttpMethod.Get, "/signin");
        Assert.Contains("no-store", page.Raw.Headers.CacheControl?.ToString());
        Assert.True(page.Raw.Headers.Contains("Content-Security-Policy"));
        Assert.DoesNotContain("<script", page.Body, StringComparison.OrdinalIgnoreCase);
        Assert.False(page.Raw.Headers.Contains("Server"));
    }
}

[CollectionDefinition("WebPort", DisableParallelization = true)]
public sealed class WebPortCollection;
