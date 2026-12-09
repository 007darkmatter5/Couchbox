using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Remote;
using Couchbox.Launcher.Updates;
using Couchbox.Launcher.Web;
using Couchbox.Tests.Look;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The web "Background" page (0.6.21), over real HTTP like WebDoorTests.</summary>
[Collection("WebPort")]
public sealed class WebBackgroundTests : IDisposable
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-bg-");
    private readonly LookStore _look;
    private readonly WebSettingsService _web;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port = FreePort();
    private readonly HttpClient _http;

    public WebBackgroundTests()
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
        File.WriteAllText(paths.VersionFile, "0.6.20\n");
        _look = new LookStore(new LookPaths { Directory = Path.Combine(_dir.FullName, "look") });
        var door = new WebDoor(new WebShared(pin, new MockFolderClient(), new UpdateService(paths, new NoChecker()),
            new FolderChangeNotifier(), new RemoteMode(new RemotePaths()), _look));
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

    private static string CookieHeader(IEnumerable<string>? setCookies) =>
        string.Join("; ", (setCookies ?? []).Select(c => c.Split(';')[0]));

    private static string Token(string html) =>
        WebUtility.HtmlDecode(Regex.Match(html, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);

    private sealed record Reply(HttpStatusCode Status, string Body, HttpResponseMessage Raw)
    {
        public string? Location => Raw.Headers.Location?.OriginalString;

        public IEnumerable<string> SetCookies => Raw.Headers.TryGetValues("Set-Cookie", out var v) ? v : [];

        public string Header(string name) => Raw.Headers.TryGetValues(name, out var v) ? string.Join(",", v) : "";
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

    /// <summary>A signed-in cookie plus a fresh antiforgery cookie and the token that goes with it, from the Background page.</summary>
    private async Task<(string Cookie, string Token)> Ready()
    {
        var cookie = await SignIn();
        var session = cookie.Split("; ").Last(c => c.StartsWith("cbx-session="));
        var page = await Get("/background", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        // The antiforgery cookie from sign-in stays valid unless the page sent a new one.
        var af = page.SetCookies.Any(c => c.StartsWith("cbx-af=")) ? CookieHeader(page.SetCookies) : cookie.Split("; ").First(c => c.StartsWith("cbx-af="));
        return (af + "; " + session, Token(page.Body));
    }

    private static MultipartFormDataContent Upload(string token, byte[]? file, string fileName = "p.png")
    {
        // The token first, as the page's own form does.
        var content = new MultipartFormDataContent { { new StringContent(token), "__RequestVerificationToken" } };
        if (file is not null)
        {
            var part = new ByteArrayContent(file);
            part.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(part, "picture", fileName);
        }

        return content;
    }

    private async Task<Reply> Post(string path, string cookie, HttpContent content) =>
        await Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = content }, cookie);

    private async Task<string> FlashText(string cookie)
    {
        var page = await Get("/background", cookie);
        var m = Regex.Match(page.Body, "<p class=\"note( bad)?\" role=\"status\">([^<]*)</p>");
        return (m.Groups[1].Success ? "BAD:" : "") + WebDoor(m.Groups[2].Value);
    }

    private static string WebDoor(string html) => WebUtility.HtmlDecode(html);

    private static byte[] SmallPng() => TestPictures.Png(8, 8, TestPictures.Solid(200, 0, 0));

    private static byte[] SmallJpeg() => TestPictures.Jpeg(16, 16, TestPictures.Solid(0, 120, 0));

    [Fact]
    public async Task Page_without_a_picture_says_so_and_has_the_upload_form_only()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var page = await Get("/background", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("<title>Background - Couchbox</title>", page.Body);
        Assert.Contains("No picture is set. Couchbox uses its plain background.", page.Body);
        Assert.DoesNotContain("<img", page.Body);
        Assert.DoesNotContain("/background/reset", page.Body);
        Assert.Contains("method=\"post\" action=\"/background/upload\" enctype=\"multipart/form-data\"", page.Body);
        Assert.Contains("<input type=\"file\" name=\"picture\" accept=\"image/png,image/jpeg\" required>", page.Body);
        Assert.Contains("Use this picture", page.Body);
        Assert.Contains("PNG or JPG, up to 12 MB. Big pictures are made smaller to fit the TV.", page.Body);
        // The token comes before the file input.
        Assert.True(page.Body.IndexOf("__RequestVerificationToken", StringComparison.Ordinal) < page.Body.IndexOf("type=\"file\"", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/background/current", cookie)).Status);
    }

    [Fact]
    public async Task Page_is_a_tile_after_Updates_and_leads_back_to_its_own_tile()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var page = await Get("/background", cookie);
        Assert.Contains("href=\"/settings?page=1&from=background#tile-background\">Back to Settings</a>", page.Body);

        var grid = (await Get("/settings", cookie)).Body;
        Assert.True(grid.IndexOf("id=\"tile-updates\"", StringComparison.Ordinal) < grid.IndexOf("id=\"tile-background\"", StringComparison.Ordinal));
        var back = (await Get("/settings?page=1&from=background", cookie)).Body;
        Assert.Contains("<a id=\"tile-background\" class=\"tile last\" autofocus href=\"/background\">", back);
    }

    // The account exists already; sign in again with it.
    private async Task<string> SignIn_Again(Reply _)
    {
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
        return af + "; " + reply.SetCookies.Single(c => c.StartsWith("cbx-session=")).Split(';')[0];
    }

    [Fact]
    public async Task Csp_allows_images_from_itself_and_nothing_else_new()
    {
        await _web.TurnOnAsync();
        var page = await Get("/background", await SignIn());
        var csp = page.Header("Content-Security-Policy");
        Assert.Contains("img-src 'self'", csp);
        Assert.Equal("default-src 'none'; img-src 'self'; style-src 'self'; script-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'", csp);
    }

    [Fact]
    public async Task Without_a_session_the_page_and_the_picture_go_to_sign_in()
    {
        await _web.TurnOnAsync();
        foreach (var path in new[] { "/background", "/background/current" })
        {
            var reply = await Get(path);
            Assert.Equal(HttpStatusCode.Redirect, reply.Status);
            Assert.Equal("/signin", reply.Location);
        }
    }

    [Fact]
    public async Task A_png_upload_is_stored_and_the_preview_is_served()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var png = SmallPng();
        var reply = await Post("/background/upload", cookie, Upload(token, png));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/background", reply.Location);
        Assert.Equal("image/png", _look.Current!.ContentType);

        var page = await Get("/background", cookie);
        Assert.Contains("<img class=\"preview\" src=\"/background/current\"", page.Body);
        Assert.Contains("action=\"/background/reset\"", page.Body);
        Assert.Contains("Reset to default", page.Body);

        var current = await Get("/background/current", cookie);
        Assert.Equal(HttpStatusCode.OK, current.Status);
        Assert.Equal("image/png", current.Raw.Content.Headers.ContentType!.MediaType);
        Assert.Equal("no-store", current.Header("Cache-Control"));
        Assert.Equal(png, await current.Raw.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task The_success_sentence_is_flashed_once()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        await Post("/background/upload", cookie, Upload(token, SmallPng()));
        Assert.Equal("Background changed. The TV shows it on Home.", await FlashText(cookie));
        Assert.DoesNotContain("Background changed", (await Get("/background", cookie)).Body);
    }

    [Fact]
    public async Task A_jpeg_upload_is_stored_and_served_as_jpeg()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var reply = await Post("/background/upload", cookie, Upload(token, SmallJpeg(), "p.jpg"));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("image/jpeg", _look.Current!.ContentType);
        var current = await Get("/background/current", cookie);
        Assert.Equal(HttpStatusCode.OK, current.Status);
        Assert.Equal("image/jpeg", current.Raw.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Junk_is_refused_with_a_plain_sentence_and_nothing_changes()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        await Post("/background/upload", cookie, Upload(token, SmallPng()));
        var before = File.ReadAllBytes(_look.Current!.Path);

        var junk = new byte[5000];
        new Random(7).NextBytes(junk);
        var reply = await Post("/background/upload", cookie, Upload(token, junk, "x.png"));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("BAD:" + LookText.For(LookFailure.NotAPicture), await FlashText(cookie));
        Assert.Equal(before, File.ReadAllBytes(_look.Current!.Path));
    }

    [Fact]
    public async Task A_thirteen_megabyte_file_is_refused_and_nothing_changes()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var big = new byte[13 * 1024 * 1024];
        // Over the body limit the door refuses at once: an error status, a redirect to a fresh page, or a closed connection; never a stored picture or a crash.
        Assert.True(await Refused(() => Post("/background/upload", cookie, Upload(token, big))));
        Assert.Null(_look.Current);

        // The door is still fine.
        Assert.Equal(HttpStatusCode.OK, (await Get("/background", cookie)).Status);
    }

    [Fact]
    public async Task A_file_a_little_over_twelve_megabytes_gets_the_too_big_sentence()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var big = new byte[12 * 1024 * 1024 + 200 * 1024];
        var reply = await Post("/background/upload", cookie, Upload(token, big));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("BAD:" + LookText.For(LookFailure.TooBigFile), await FlashText(cookie));
        Assert.Null(_look.Current);
    }

    [Fact]
    public async Task A_post_with_no_file_gets_a_plain_sentence()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var reply = await Post("/background/upload", cookie, Upload(token, null));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("BAD:Please choose a picture first.", await FlashText(cookie));
        Assert.Null(_look.Current);
    }

    [Fact]
    public async Task A_post_without_the_token_does_nothing()
    {
        await _web.TurnOnAsync();
        var (cookie, _) = await Ready();
        var reply = await Post("/background/upload", cookie, Upload("", SmallPng()));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/background?expired=1", reply.Location);
        Assert.Null(_look.Current);

        var reset = await Post("/background/reset", cookie, new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.SeeOther, reset.Status);
        Assert.Equal("/background?expired=1", reset.Location);
    }

    [Fact]
    public async Task An_upload_without_a_session_stores_nothing()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        var af = string.Join("; ", cookie.Split("; ").Where(c => !c.StartsWith("cbx-session=")));
        var reply = await Post("/background/upload", af, Upload(token, SmallPng()));
        Assert.Equal(HttpStatusCode.Redirect, reply.Status);
        Assert.Equal("/signin", reply.Location);
        Assert.Null(_look.Current);
    }

    [Fact]
    public async Task Reset_removes_the_picture()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        await Post("/background/upload", cookie, Upload(token, SmallPng()));
        Assert.NotNull(_look.Current);

        var reply = await Post("/background/reset", cookie, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
        }));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/background", reply.Location);
        Assert.Null(_look.Current);
        Assert.Equal("Background reset to the default.", await FlashText(cookie));
        Assert.Contains("No picture is set.", (await Get("/background", cookie)).Body);
    }

    private static async Task<bool> Refused(Func<Task<Reply>> send)
    {
        try
        {
            var reply = await send();
            return reply.Status == HttpStatusCode.RequestEntityTooLarge
                || (reply.Status == HttpStatusCode.SeeOther && reply.Location!.EndsWith("?expired=1", StringComparison.Ordinal));
        }
        catch (HttpRequestException)
        {
            return true;
        }
    }

    [Fact]
    public async Task Other_posts_over_64_KB_are_still_refused()
    {
        await _web.TurnOnAsync();
        var (cookie, token) = await Ready();
        await Post("/background/upload", cookie, Upload(token, SmallPng()));
        var before = _look.Current!.Version;

        FormUrlEncodedContent Big() => new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["pad"] = new string('a', 70 * 1024),
        });

        // The picture upload's bigger limit is for the upload only.
        Assert.True(await Refused(() => Post("/background/reset", cookie, Big())));
        Assert.Equal(before, _look.Current!.Version);
        Assert.True(await Refused(() => Post("/pin", cookie, Big())));

        // A big upload without a session is refused too, before anything is buffered.
        var af = string.Join("; ", cookie.Split("; ").Where(c => !c.StartsWith("cbx-session=")));
        Assert.True(await Refused(() => Post("/background/upload", af, Upload(token, new byte[200 * 1024]))));
        Assert.Equal(before, _look.Current!.Version);
    }
}
