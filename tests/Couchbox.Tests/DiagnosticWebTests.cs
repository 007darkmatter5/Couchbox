using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Diagnostic mode in web settings (0.6.12), over real HTTP like WebDoorTests.</summary>
[Collection("WebPort")]
public sealed class DiagnosticWebTests : IDisposable
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-diagweb-");
    private readonly PinStore _pin;
    private readonly RemotePaths _remotePaths;
    private readonly RemoteMode _remote;
    private readonly WebSettingsService _web;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port;
    private readonly HttpClient _http;
    private bool _tailnet;

    public DiagnosticWebTests()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        _port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        _pin = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        Assert.True(_pin.Create("1234"));
        _remotePaths = new RemotePaths { RunDir = Path.Combine(_dir.FullName, "run"), StatusDir = Path.Combine(_dir.FullName, "rstatus") };
        _remote = new RemoteMode(_remotePaths, () => Now);
        var updatePaths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir.FullName, "version"),
            OsRelease = Path.Combine(_dir.FullName, "os-release"),
            StateDir = Path.Combine(_dir.FullName, "state"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
            RunDir = Path.Combine(_dir.FullName, "urun"),
        };
        File.WriteAllText(updatePaths.VersionFile, "0.6.12\n");
        var door = new WebDoor(new WebShared(_pin, new MockFolderClient(), new UpdateService(updatePaths, new NoChecker()), new FolderChangeNotifier(), _remote, new Couchbox.Launcher.Look.LookStore(new Couchbox.Launcher.Look.LookPaths { Directory = Path.Combine(Path.GetTempPath(), "cbx-nolook") })));
        var webPaths = new WebSettingsPaths { Directory = Path.Combine(_dir.FullName, "web") };
        _web = new WebSettingsService(webPaths, _pin, door, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox"),
            accounts: new WebAccounts(webPaths, null, 100_000), tailnetWanted: () => _tailnet);
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_port}"),
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    public void Dispose()
    {
        _web.TurnOffAsync().GetAwaiter().GetResult();
        _tailnet = false;
        _web.RefreshTailnetAsync().GetAwaiter().GetResult();
        _http.Dispose();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _oldPort);
        _dir.Delete(true);
    }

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

    private static string CookieHeader(IEnumerable<string>? setCookies) => string.Join("; ", (setCookies ?? []).Select(c => c.Split(';')[0]));

    private static string Token(string html) =>
        WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);

    private async Task<string> SignIn()
    {
        if (_web.Accounts.State() == AccountsState.None)
        {
            Assert.True(_web.Accounts.Create("Owner", "correct horse battery").Ok);
        }

        var page = await Send(HttpMethod.Get, "/signin");
        var af = CookieHeader(page.SetCookies);
        var reply = await Send(HttpMethod.Post, "/signin", af, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(page.Body), ["username"] = "Owner", ["password"] = "correct horse battery",
        });
        Assert.Equal(HttpStatusCode.Redirect, reply.Status);
        return af + "; " + reply.SetCookies.Single(c => c.StartsWith("cbx-session=")).Split(';')[0];
    }

    private async Task<string> SetupSession()
    {
        var page = await Send(HttpMethod.Get, "/signin");
        var af = CookieHeader(page.SetCookies);
        var reply = await Send(HttpMethod.Post, "/signin", af, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(page.Body), ["pin"] = "1234", ["code"] = _web.Code.Current().Code,
        });
        Assert.Equal(HttpStatusCode.Redirect, reply.Status);
        return af + "; " + reply.SetCookies.Single(c => c.StartsWith("cbx-session=")).Split(';')[0];
    }

    private void WriteStatus(bool on, int secondsLeft)
    {
        Directory.CreateDirectory(_remotePaths.StatusDir);
        File.WriteAllText(_remotePaths.StatusFile, $"{{\"on\":{(on ? "true" : "false")},\"until\":{Now.ToUnixTimeSeconds() + secondsLeft},\"ip\":\"192.168.1.20\"}}");
    }

    private string? Request() => File.Exists(_remotePaths.RequestFile) ? File.ReadAllText(_remotePaths.RequestFile) : null;

    /// <summary>POSTs to /diagnostic/on or /off with a fresh token taken from the page.</summary>
    private async Task<Reply> Post(string cookie, string path, Dictionary<string, string>? fields = null)
    {
        var page = await Send(HttpMethod.Get, "/diagnostic", cookie);
        var form = new Dictionary<string, string>(fields ?? []) { ["__RequestVerificationToken"] = Token(page.Body) };
        return await Send(HttpMethod.Post, path, cookie, form);
    }

    private Task<Reply> TurnOn(string cookie, string hours, string pin) =>
        Post(cookie, "/diagnostic/on", new Dictionary<string, string> { ["hours"] = hours, ["pin"] = pin });

    // The off page has no token field to read, so a signed-in off POST takes the token from the on page first.
    private async Task<string> OnPageCookie()
    {
        await _web.TurnOnAsync();
        return await SignIn();
    }

    [Fact]
    public async Task Without_a_session_or_with_only_a_setup_session_the_page_and_its_posts_redirect_and_change_nothing()
    {
        await _web.TurnOnAsync();
        foreach (var path in new[] { "/diagnostic", "/diagnostic/on", "/diagnostic/off" })
        {
            var get = await Send(HttpMethod.Get, path);
            Assert.Equal(HttpStatusCode.Redirect, get.Status);
            Assert.Equal("/signin", get.Location);
        }

        var page = await Send(HttpMethod.Get, "/signin");
        var af = CookieHeader(page.SetCookies);
        foreach (var path in new[] { "/diagnostic/on", "/diagnostic/off" })
        {
            var post = await Send(HttpMethod.Post, path, af, new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Token(page.Body), ["hours"] = "12", ["pin"] = "1234",
            });
            Assert.Equal(HttpStatusCode.Redirect, post.Status);
            Assert.Equal("/signin", post.Location);
        }

        var setup = await SetupSession();
        foreach (var path in new[] { "/diagnostic", "/diagnostic/on", "/diagnostic/off" })
        {
            var get = await Send(HttpMethod.Get, path, setup);
            Assert.Equal(HttpStatusCode.Redirect, get.Status);
            Assert.Equal("/account/new", get.Location);
        }

        var setupPage = await Send(HttpMethod.Get, "/account/new", setup);
        foreach (var path in new[] { "/diagnostic/on", "/diagnostic/off" })
        {
            var post = await Send(HttpMethod.Post, path, setup, new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = Token(setupPage.Body), ["hours"] = "12", ["pin"] = "1234",
            });
            Assert.Equal(HttpStatusCode.Redirect, post.Status);
            Assert.Equal("/account/new", post.Location);
        }

        Assert.Null(Request());
        Assert.Equal(PinResult.Correct, _pin.Verify("1234"));
    }

    [Fact]
    public async Task The_page_shows_off_then_on_with_time_left_and_the_tv_page_says_the_same()
    {
        var cookie = await OnPageCookie();
        var off = await Send(HttpMethod.Get, "/diagnostic", cookie);
        Assert.Equal(HttpStatusCode.OK, off.Status);
        Assert.Contains("Diagnostic mode is off", off.Body);
        Assert.Contains(RemoteMode.Explanation, off.Body);
        Assert.Contains("action=\"/diagnostic/on\"", off.Body);
        Assert.DoesNotContain("/diagnostic/off", off.Body.Replace("href=\"/diagnostic\"", ""));
        Assert.Contains("<option value=\"12\" selected>12 hours</option>", off.Body);
        // 0.6.26: the header no longer lists pages; the page has a Back to Settings link to its tile.
        Assert.Contains("from=diagnostic#tile-diagnostic\">Back to Settings</a>", off.Body);

        WriteStatus(true, 11 * 3600 + 52 * 60 + 20);
        var on = await Send(HttpMethod.Get, "/diagnostic", cookie);
        Assert.Contains("Diagnostic mode is on", on.Body);
        Assert.Contains("Time left: 11 h 52 min", on.Body);
        Assert.Contains("action=\"/diagnostic/off\"", on.Body);
        Assert.DoesNotContain("name=\"pin\"", on.Body);

        var tv = new RemotePageModel(_remote);
        Assert.True(tv.IsOn);
        Assert.Equal("Time left: 11 h 52 min", tv.TimeLeftLine);

        // A status in the past is off on both.
        WriteStatus(true, -5);
        Assert.Contains("Diagnostic mode is off", (await Send(HttpMethod.Get, "/diagnostic", cookie)).Body);
        Assert.False(new RemotePageModel(_remote).IsOn);

        Assert.Contains("Diagnostic mode is off", (await Send(HttpMethod.Get, "/status", cookie)).Body);
        Assert.Contains("href=\"/diagnostic\"", (await Send(HttpMethod.Get, "/status", cookie)).Body);
    }

    [Theory]
    [InlineData("2", "on 2\n")]
    [InlineData("12", "on 12\n")]
    [InlineData("24", "on 24\n")]
    public async Task Turning_on_with_the_right_pin_writes_the_request_and_redirects_to_a_waiting_page(string hours, string expected)
    {
        var cookie = await OnPageCookie();
        var reply = await TurnOn(cookie, hours, "1234");
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/diagnostic?w=on", reply.Location);
        Assert.Equal(expected, Request());

        var waiting = await Send(HttpMethod.Get, reply.Location!, cookie);
        Assert.Contains("Turning on...", waiting.Body);
        Assert.Contains(">Check again</a>", waiting.Body);

        WriteStatus(true, 7200);
        var done = await Send(HttpMethod.Get, reply.Location!, cookie);
        Assert.DoesNotContain("Turning on...", done.Body);
        Assert.Contains("Diagnostic mode is on", done.Body);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("5")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("99999999999999999999")]
    [InlineData("012")]
    [InlineData("+12")]
    [InlineData(" 12")]
    [InlineData("12.0")]
    [InlineData("-2")]
    public async Task Hours_other_than_2_12_or_24_are_refused_without_a_request_or_a_pin_try(string hours)
    {
        var cookie = await OnPageCookie();
        var reply = await TurnOn(cookie, hours, "1234");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Contains("Choose 2, 12 or 24 hours.", reply.Body);
        Assert.Null(Request());
    }

    [Fact]
    public async Task Missing_hours_field_or_pin_field_is_refused()
    {
        var cookie = await OnPageCookie();
        Assert.Contains("Choose 2, 12 or 24 hours.", (await Post(cookie, "/diagnostic/on", new() { ["pin"] = "1234" })).Body);
        Assert.Contains("exactly 4 digits", (await Post(cookie, "/diagnostic/on", new() { ["hours"] = "12" })).Body);
        Assert.Contains("exactly 4 digits", (await TurnOn(cookie, "12", "12")).Body);
        Assert.Contains("exactly 4 digits", (await TurnOn(cookie, "12", "12345")).Body);
        Assert.Contains("exactly 4 digits", (await TurnOn(cookie, "12", "12a4")).Body);
        Assert.Null(Request());
    }

    [Fact]
    public async Task A_wrong_pin_is_refused_and_counts_toward_the_lockout_which_refuses_even_the_right_pin()
    {
        var cookie = await OnPageCookie();
        for (var i = 0; i < PinStore.MaxTries - 1; i++)
        {
            var wrong = await TurnOn(cookie, "12", "0000");
            Assert.Equal(HttpStatusCode.OK, wrong.Status);
            Assert.Contains("That PIN is not right.", wrong.Body);
            Assert.DoesNotContain("0000", wrong.Body);
        }

        Assert.Equal(PinState.Ready, _pin.Status().State);
        var last = await TurnOn(cookie, "12", "0000");
        Assert.Contains("Too many tries. Try again in", last.Body);
        Assert.Equal(PinState.Locked, _pin.Status().State);

        var correct = await TurnOn(cookie, "12", "1234");
        Assert.Contains("Too many tries. Try again in", correct.Body);
        Assert.Equal(HttpStatusCode.OK, correct.Status);
        Assert.Null(Request());
    }

    [Fact]
    public async Task A_correct_pin_resets_the_wrong_count()
    {
        var cookie = await OnPageCookie();
        for (var i = 0; i < PinStore.MaxTries - 1; i++)
        {
            await TurnOn(cookie, "12", "0000");
        }

        Assert.Equal(HttpStatusCode.SeeOther, (await TurnOn(cookie, "2", "1234")).Status);
        Assert.Equal("on 2\n", Request());
        File.Delete(_remotePaths.RequestFile);
        for (var i = 0; i < PinStore.MaxTries - 1; i++)
        {
            Assert.Contains("not right", (await TurnOn(cookie, "12", "0000")).Body);
        }

        Assert.Equal(PinState.Ready, _pin.Status().State);
        Assert.Equal(HttpStatusCode.SeeOther, (await TurnOn(cookie, "24", "1234")).Status);
        Assert.Equal("on 24\n", Request());
    }

    [Fact]
    public async Task Turning_on_while_it_is_already_on_sends_nothing_and_asks_for_no_pin()
    {
        var cookie = await OnPageCookie();
        var page = await Send(HttpMethod.Get, "/diagnostic", cookie);
        WriteStatus(true, 3600);
        var reply = await Send(HttpMethod.Post, "/diagnostic/on", cookie, new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = Token(page.Body), ["hours"] = "24", ["pin"] = "0000",
        });
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/diagnostic", reply.Location);
        Assert.Null(Request());
        Assert.Equal(PinState.Ready, _pin.Status().State);
        Assert.Contains("already on", (await Send(HttpMethod.Get, "/diagnostic", cookie)).Body);
    }

    [Fact]
    public async Task A_request_that_cannot_be_written_says_so_and_does_not_redirect()
    {
        var cookie = await OnPageCookie();
        // The run directory is a file, so the request cannot be written.
        File.WriteAllText(_remotePaths.RunDir, "x");
        var reply = await TurnOn(cookie, "12", "1234");
        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Contains("Could not send the request. Try again.", reply.Body);
    }

    [Fact]
    public async Task Turning_off_needs_no_pin_and_writes_off()
    {
        var cookie = await OnPageCookie();
        WriteStatus(true, 3600);
        var reply = await Post(cookie, "/diagnostic/off");
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/diagnostic?w=off", reply.Location);
        Assert.Equal("off\n", Request());
        Assert.Contains("Turning off...", (await Send(HttpMethod.Get, reply.Location!, cookie)).Body);
        WriteStatus(false, 0);
        Assert.DoesNotContain("Turning off...", (await Send(HttpMethod.Get, reply.Location!, cookie)).Body);
        Assert.Equal(PinState.Ready, _pin.Status().State);
    }

    [Fact]
    public async Task Turning_off_needs_the_antiforgery_token()
    {
        var cookie = await OnPageCookie();
        var none = await Send(HttpMethod.Post, "/diagnostic/off", cookie, new Dictionary<string, string>());
        Assert.Equal(HttpStatusCode.SeeOther, none.Status);
        Assert.Equal("/diagnostic?expired=1", none.Location);
        Assert.Null(Request());
    }

    [Fact]
    public async Task An_expired_form_lands_on_a_fresh_diagnostic_page_with_the_notice_and_sends_nothing()
    {
        var cookie = await OnPageCookie();
        foreach (var path in new[] { "/diagnostic/on", "/diagnostic/off" })
        {
            foreach (var c in new[] { cookie, null })
            {
                var bad = await Send(HttpMethod.Post, path, c, new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = "nonsense", ["hours"] = "12", ["pin"] = "1234",
                });
                Assert.Equal(HttpStatusCode.SeeOther, bad.Status);
                Assert.Equal("/diagnostic?expired=1", bad.Location);
                Assert.NotEqual("text/plain", bad.Raw.Content.Headers.ContentType?.MediaType);
                Assert.Empty(bad.Body);
            }
        }

        Assert.Null(Request());
        var fresh = await Send(HttpMethod.Get, "/diagnostic?expired=1", cookie);
        Assert.Equal(HttpStatusCode.OK, fresh.Status);
        Assert.StartsWith("text/html", fresh.Raw.Content.Headers.ContentType?.MediaType);
        Assert.Contains("That page had expired, so here is a fresh one. Please try again.", fresh.Body);
        Assert.Equal(PinState.Ready, _pin.Status().State);
    }

    [Fact]
    public async Task The_page_has_the_strict_headers_no_inline_script_or_style_and_a_proper_pin_field()
    {
        var cookie = await OnPageCookie();
        var page = await Send(HttpMethod.Get, "/diagnostic", cookie);
        var csp = page.Raw.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Equal("default-src 'none'; img-src 'self'; style-src 'self'; script-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'", csp);
        Assert.Contains("no-store", page.Raw.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", page.Raw.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", page.Raw.Headers.GetValues("X-Frame-Options").Single());
        Assert.DoesNotContain("<script", page.Body);
        Assert.DoesNotContain("<style", page.Body);
        Assert.DoesNotContain(" style=", page.Body);
        Assert.DoesNotMatch(@"\son[a-z]+=", page.Body);
        Assert.Contains("<input type=\"password\" name=\"pin\" inputmode=\"numeric\" maxlength=\"4\" autocomplete=\"off\" required>", page.Body);
    }

    [Fact]
    public async Task Query_input_is_never_reflected()
    {
        var cookie = await OnPageCookie();
        var page = await Send(HttpMethod.Get, "/diagnostic?w=%3Cscript%3Ealert(1)%3C/script%3E&expired=%3Cb%3E", cookie);
        Assert.DoesNotContain("<script>alert", page.Body);
        Assert.DoesNotContain("alert(1)", page.Body);
        Assert.DoesNotContain("<b>", page.Body);
        var other = await Send(HttpMethod.Get, "/diagnostic?w=off", cookie);
        Assert.DoesNotContain("Turning off...", other.Body);
    }

    [Fact]
    public async Task The_settings_grid_links_to_diagnostic_mode_and_every_page_leads_back_to_it()
    {
        var cookie = await OnPageCookie();
        var grid = (await Send(HttpMethod.Get, "/settings", cookie)).Body + (await Send(HttpMethod.Get, "/settings?page=2", cookie)).Body;
        Assert.Contains("id=\"tile-diagnostic\"", grid);
        Assert.Contains("href=\"/diagnostic\"", grid);
        foreach (var path in new[] { "/status", "/folders", "/updates", "/pin", "/diagnostic" })
        {
            Assert.Contains(">Back to Settings</a>", (await Send(HttpMethod.Get, path, cookie)).Body);
        }
    }

    [Fact]
    public async Task The_tailnet_door_serves_the_same_page_and_refuses_home_addresses_when_only_it_is_on()
    {
        // Home switch off, tailnet switch on: the port is open but only tailnet addresses are admitted.
        _tailnet = true;
        await _web.StartupAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, "/diagnostic")).Status);
        Assert.True(_web.Admits(IPAddress.Parse("100.64.0.9")));
        Assert.False(_web.Admits(IPAddress.Parse("192.168.1.9")));

        // The one host serves both doors, so with the home switch on the page works as on the LAN.
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        Assert.Contains("Diagnostic mode is off", (await Send(HttpMethod.Get, "/diagnostic", cookie)).Body);
    }
}
