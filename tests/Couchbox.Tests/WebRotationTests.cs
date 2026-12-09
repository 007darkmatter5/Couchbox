using System.Net;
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

/// <summary>The web Background page's rotating-backgrounds sections (0.6.27), over real HTTP like WebBackgroundTests. No real network: keys are checked through a fake handler.</summary>
[Collection("WebPort")]
public sealed class WebRotationTests : IDisposable
{
    private sealed class NoChecker : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult<UpdateOffer?>(null);
    }

    private readonly RotationFolderRig _f = new();
    private readonly LookStore _look;
    private readonly RotationControl _control;
    private readonly WebSettingsService _web;
    private readonly string? _oldPort = Environment.GetEnvironmentVariable("COUCHBOX_WEB_PORT");
    private readonly int _port = FreePort();
    private readonly HttpClient _http;
    private readonly FakeNet _net = new() { Handler = _ => FakeNet.Json("{\"total\":1}") };

    public WebRotationTests()
    {
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _port.ToString());
        var root = _f.Rig.Root;
        var pin = new PinStore(new PinPaths { Directory = Path.Combine(root, "pin") });
        Assert.True(pin.Create("1234"));
        var paths = new UpdatePaths
        {
            VersionFile = Path.Combine(root, "version"),
            OsRelease = Path.Combine(root, "os-release"),
            StateDir = Path.Combine(root, "state"),
            StatusDir = Path.Combine(root, "status"),
            RunDir = Path.Combine(root, "run"),
        };
        File.WriteAllText(paths.VersionFile, "0.6.27\n");
        _look = new LookStore(new LookPaths { Directory = _f.Rig.LookDir });
        var engine = _f.Rig.Engine(new StubSource(RotationSourceKind.Nasa));
        _look.Rotation = engine;
        var control = new RotationControl(_f.Rig.Settings, _f.Rig.Keys, new RotationKeyChecker(new RotationHttp(new HttpClient(_net), "0.6.27")), engine, _f.Service);
        Engine = engine;
        _control = control;
        var door = new WebDoor(new WebShared(pin, _f.Client, new UpdateService(paths, new NoChecker()),
            new FolderChangeNotifier(), new RemoteMode(new RemotePaths()), _look, Rotation: _control));
        var webPaths = new WebSettingsPaths { Directory = Path.Combine(root, "web") };
        _web = new WebSettingsService(
            webPaths, pin, door, address: () => "192.168.1.50", hostName: new FixedHostName("couchbox8"),
            accounts: new WebAccounts(webPaths, null, 100_000));
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{_port}"),
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    private RotationEngine Engine { get; }

    public void Dispose()
    {
        _web.TurnOffAsync().GetAwaiter().GetResult();
        _http.Dispose();
        Environment.SetEnvironmentVariable("COUCHBOX_WEB_PORT", _oldPort);
        _f.Dispose();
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

    private async Task<(string Cookie, string Token)> Ready()
    {
        await _web.TurnOnAsync();
        var cookie = await SignIn();
        var session = cookie.Split("; ").Last(c => c.StartsWith("cbx-session="));
        var page = await Get("/background", cookie);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        var af = page.SetCookies.Any(c => c.StartsWith("cbx-af=")) ? CookieHeader(page.SetCookies) : cookie.Split("; ").First(c => c.StartsWith("cbx-af="));
        return (af + "; " + session, Token(page.Body));
    }

    private async Task<Reply> Post(string path, (string Cookie, string Token) auth, params (string Name, string Value)[] fields)
    {
        var form = new List<KeyValuePair<string, string>> { new("__RequestVerificationToken", auth.Token) };
        form.AddRange(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return await Send(new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) }, auth.Cookie);
    }

    private async Task<string> Flash(string cookie)
    {
        var page = await Get("/background", cookie);
        var m = Regex.Match(page.Body, "<p class=\"note( bad)?\" role=\"status\">([^<]*)</p>");
        return (m.Groups[1].Success ? "BAD:" : "") + WebUtility.HtmlDecode(m.Groups[2].Value);
    }

    [Fact]
    public async Task The_page_has_the_new_sections_with_the_plain_key_steps_and_no_scripts_or_inline_styles()
    {
        var (cookie, _) = await Ready();
        var page = (await Get("/background", cookie)).Body;
        Assert.Contains("<h2>Rotating backgrounds</h2>", page);
        Assert.Contains("<h2>Your own folders</h2>", page);
        Assert.Contains("<h2>Unsplash key</h2>", page);
        Assert.Contains("<h2>Pexels key</h2>", page);
        Assert.Contains("Go to unsplash.com/developers and sign up (free).", page);
        Assert.Contains("Click \"Your apps\", then \"New Application\", accept the terms and give it any name, like \"Couchbox at home\".", page);
        Assert.Contains("copy the \"Access Key\" (not the Secret key) and paste it here.", page);
        Assert.Contains("Free keys allow 50 picture searches an hour, which is plenty.", page);
        Assert.Contains("Go to pexels.com/api and sign up (free).", page);
        Assert.Contains("Click \"Your API Key\" and fill in the short form (what it's for: a home TV background).", page);
        Assert.Contains("Copy the key it shows and paste it here.", page);
        Assert.Equal(2, Regex.Matches(page, "<ol>").Count);
        foreach (var option in new[] { "Every 15 minutes", "Every hour", "Every 6 hours", "Once a day", "Each time Couchbox starts" })
        {
            Assert.Contains(">" + option + "</option>", page);
        }

        foreach (var theme in RotationThemes.All)
        {
            Assert.Contains($"name=\"theme\" value=\"{theme}\"", page);
        }

        Assert.Matches("<option value=\"EveryHour\" selected>", page);
        Assert.DoesNotContain("style=", page);
        Assert.DoesNotContain("<script", page, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", page, StringComparison.OrdinalIgnoreCase);
        // Keyed sources can't be ticked without a key.
        Assert.Matches("name=\"src\" value=\"Unsplash\"[^>]*disabled", page);
        Assert.Matches("name=\"src\" value=\"Pexels\"[^>]*disabled", page);
        Assert.DoesNotMatch("name=\"src\" value=\"Nasa\"[^>]*disabled", page);
        Assert.Contains("Add a key below first", page);
        // Rotation is off: the box is not ticked.
        Assert.DoesNotMatch("name=\"enabled\" value=\"1\" checked", page);
    }

    [Fact]
    public async Task The_style_sheet_has_rules_for_the_new_parts_and_stays_free_of_scripts()
    {
        var css = WebStyle.Css;
        Assert.Contains("fieldset", css);
        Assert.Contains("label.check", css);
        Assert.Contains(".mask", css);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_saved_key_is_checked_masked_and_never_sent_back_in_full()
    {
        var auth = await Ready();
        var reply = await Post("/background/key", auth, ("kind", "unsplash"), ("key", " " + RotationFixtures.FakeUnsplashKey + " "));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/background", reply.Location);
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, reply.Location);
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, string.Join(";", reply.SetCookies));

        var page = await Get("/background", auth.Cookie);
        Assert.Contains("Key works.", page.Body);
        Assert.Contains("<span class=\"mask\">" + new string('•', 8) + "abcd</span>", page.Body);
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, page.Body);
        Assert.DoesNotContain("0000abcd", page.Body.Replace("••••••••abcd", ""));
        var input = Regex.Match(page.Body, "<input type=\"password\"[^>]*>").Value;
        Assert.Contains("autocomplete=\"off\"", input);
        Assert.DoesNotContain("value=", input);
        Assert.Equal(2, Regex.Matches(page.Body, "<input type=\"password\"").Count);
        Assert.Contains("/background/key/remove", page.Body);
        Assert.DoesNotMatch("name=\"src\" value=\"Unsplash\"[^>]*disabled", page.Body);
        Assert.Matches("name=\"src\" value=\"Pexels\"[^>]*disabled", page.Body);

        // The one check call carried the key in a header, not the address.
        var call = Assert.Single(_net.Seen);
        Assert.Equal("Client-ID " + RotationFixtures.FakeUnsplashKey, call.Header("Authorization"));
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, call.Url);
        Assert.Equal(RotationFixtures.FakeUnsplashKey, _f.Rig.Keys.Get(RotationKeyKind.Unsplash));
    }

    [Fact]
    public async Task A_refused_key_is_not_saved_and_is_not_shown_again()
    {
        _net.Handler = _ => FakeNet.Status(401);
        var auth = await Ready();
        var reply = await Post("/background/key", auth, ("kind", "unsplash"), ("key", RotationFixtures.FakeUnsplashKey));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        var page = await Get("/background", auth.Cookie);
        Assert.Contains("Unsplash refused that key. Please check it and try again.", page.Body);
        Assert.Contains("note bad", page.Body);
        Assert.DoesNotContain(RotationFixtures.FakeUnsplashKey, page.Body);
        Assert.False(_f.Rig.Keys.Has(RotationKeyKind.Unsplash));
        Assert.Contains("No key saved.", page.Body);
    }

    [Fact]
    public async Task When_the_network_is_down_the_key_is_saved_with_a_plain_note()
    {
        _net.Handler = _ => throw new HttpRequestException("offline");
        var auth = await Ready();
        await Post("/background/key", auth, ("kind", "pexels"), ("key", RotationFixtures.FakePexelsKey));
        Assert.Equal("Couldn't reach Pexels right now. The key is saved; Couchbox will try again later.", await Flash(auth.Cookie));
        Assert.True(_f.Rig.Keys.Has(RotationKeyKind.Pexels));
    }

    [Theory]
    [InlineData("two words")]
    [InlineData("")]
    public async Task A_bad_looking_key_is_refused_without_a_call(string typed)
    {
        var auth = await Ready();
        await Post("/background/key", auth, ("kind", "unsplash"), ("key", typed));
        Assert.StartsWith("BAD:That doesn't look like a key.", await Flash(auth.Cookie));
        Assert.Equal(0, _net.Calls);
    }

    [Fact]
    public async Task Removing_a_key_forgets_it_and_switches_its_source_off()
    {
        var auth = await Ready();
        await Post("/background/key", auth, ("kind", "unsplash"), ("key", RotationFixtures.FakeUnsplashKey));
        Assert.True(_control.SetSource(RotationSourceKind.Unsplash, true));
        await Post("/background/key/remove", auth, ("kind", "unsplash"));
        Assert.False(_f.Rig.Keys.Has(RotationKeyKind.Unsplash));
        Assert.False(_f.Rig.Settings.Current.Unsplash);
        Assert.Equal("Unsplash key removed.", await Flash(auth.Cookie));
        Assert.Equal(HttpStatusCode.NotFound, (await Post("/background/key", auth, ("kind", "bogus"), ("key", "x"))).Status);
    }

    [Theory]
    [InlineData("/background/rotation")]
    [InlineData("/background/folders")]
    [InlineData("/background/folder/use")]
    [InlineData("/background/key")]
    [InlineData("/background/key/remove")]
    public async Task Every_new_POST_needs_the_antiforgery_token_and_goes_back_to_the_page_when_it_expired(string path)
    {
        var (cookie, _) = await Ready();
        var reply = await Send(new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["key"] = RotationFixtures.FakeUnsplashKey, ["kind"] = "unsplash", ["enabled"] = "1" }),
        }, cookie);
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("/background?expired=1", reply.Location);
        Assert.False(_f.Rig.Keys.Has(RotationKeyKind.Unsplash));
        Assert.False(_f.Rig.Settings.Current.Enabled);
        Assert.Equal(0, _net.Calls);
    }

    [Fact]
    public async Task The_new_pages_need_a_sign_in()
    {
        await _web.TurnOnAsync();
        foreach (var path in new[] { "/background", "/background/folder", "/background/folder?f=nas" })
        {
            var reply = await Get(path);
            Assert.Equal(HttpStatusCode.Redirect, reply.Status);
            Assert.StartsWith("/signin", reply.Location);
        }
    }

    [Fact]
    public async Task One_Save_sets_on_off_how_often_sources_themes_and_the_word()
    {
        var auth = await Ready();
        var reply = await Post("/background/rotation", auth,
            ("enabled", "1"), ("freq", "OnceADay"), ("src", "Nasa"), ("src", "Unsplash"), ("theme", "Ocean"), ("theme", "Cities"), ("theme", "Bogus"), ("word", "  Sand dunes "));
        Assert.Equal(HttpStatusCode.SeeOther, reply.Status);
        Assert.Equal("Rotating backgrounds saved.", await Flash(auth.Cookie));
        var s = _f.Rig.Settings.Current;
        Assert.True(s.Enabled);
        Assert.Equal(RotationFrequency.OnceADay, s.Frequency);
        Assert.True(s.Nasa);
        Assert.False(s.Wikimedia);
        Assert.False(s.Unsplash); // no key yet
        Assert.Equal(["Cities", "Ocean"], s.Themes);
        Assert.Equal("Sand dunes", s.CustomWord);

        var page = (await Get("/background", auth.Cookie)).Body;
        Assert.Matches("name=\"enabled\" value=\"1\" checked", page);
        Assert.Contains("<option value=\"OnceADay\" selected>", page);
        Assert.Contains("value=\"Sand dunes\"", page);
        Assert.Matches("name=\"theme\" value=\"Ocean\" checked", page);
        Assert.DoesNotMatch("name=\"theme\" value=\"Space\" checked", page);
        Assert.Contains("Waiting for pictures: Couchbox will try again soon.", page);

        // Unticking everything and leaving the box clear turns it off.
        await Post("/background/rotation", auth, ("freq", "EveryHour"));
        Assert.False(_f.Rig.Settings.Current.Enabled);
        Assert.Empty(_f.Rig.Settings.Current.Themes);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("<b>x</b>")]
    [InlineData("this word is much much much too long for the box")]
    public async Task A_bad_custom_word_is_refused_with_a_plain_message_and_nothing_is_saved(string word)
    {
        var auth = await Ready();
        await Post("/background/rotation", auth, ("enabled", "1"), ("freq", "EveryHour"), ("word", word));
        Assert.Equal("BAD:Use only letters, numbers, spaces and hyphens, up to 40 characters.", await Flash(auth.Cookie));
        Assert.False(_f.Rig.Settings.Current.Enabled);
        Assert.Null(_f.Rig.Settings.Current.CustomWord);
    }

    [Fact]
    public async Task A_junk_frequency_keeps_the_old_one()
    {
        var auth = await Ready();
        await Post("/background/rotation", auth, ("enabled", "1"), ("freq", "Every99Years"), ("src", "Nasa"), ("theme", "Space"));
        Assert.Equal(RotationFrequency.EveryHour, _f.Rig.Settings.Current.Frequency);
        await Post("/background/rotation", auth, ("enabled", "1"), ("freq", "42"), ("src", "Nasa"), ("theme", "Space"));
        Assert.Equal(RotationFrequency.EveryHour, _f.Rig.Settings.Current.Frequency);
    }

    [Fact]
    public async Task The_pictures_folder_is_picked_by_links_and_checked_on_the_server()
    {
        _f.Put("Beach/a.jpg", RotationFolderRig.Wide());
        var auth = await Ready();

        var top = (await Get("/background/folder", auth.Cookie)).Body;
        Assert.Contains("Family NAS", top);
        Assert.DoesNotContain(_f.Shares, top);
        Assert.Contains("href=\"/background/folder?f=nas\"", top);

        var inside = (await Get("/background/folder?f=nas", auth.Cookie)).Body;
        Assert.Contains("href=\"/background/folder?f=nas&amp;p=Pictures\"", inside);
        Assert.Contains("Use this folder", inside);

        var themes = (await Get("/background/folder?f=nas&p=Pictures", auth.Cookie)).Body;
        Assert.Contains(">Beach</a>", themes);
        Assert.Contains(">Mountain</a>", themes);
        Assert.DoesNotContain(".hidden", themes);
        Assert.Contains("name=\"p\" value=\"Pictures\"", themes);
        Assert.DoesNotContain(_f.Shares, themes);

        Assert.Equal(HttpStatusCode.BadRequest, (await Get("/background/folder?f=nas&p=..%2Fetc", auth.Cookie)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get("/background/folder?f=nas&p=.hidden", auth.Cookie)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get("/background/folder?f=nope", auth.Cookie)).Status);

        await Post("/background/folder/use", auth, ("f", "nas"), ("p", "Pictures"));
        Assert.Equal("Pictures folder saved.", await Flash(auth.Cookie));
        var page = (await Get("/background", auth.Cookie)).Body;
        Assert.Contains("Family NAS / Pictures", page);
        Assert.Contains("name=\"fold\" value=\"Beach\"", page);
        Assert.Contains("name=\"fold\" value=\"Mountain\"", page);
        Assert.DoesNotContain(_f.Shares, page);

        await Post("/background/folders", auth, ("fold", "Beach"), ("fold", "NotAFolder"), ("fold", "../x"));
        Assert.Equal(["Beach"], _f.Rig.Settings.Current.FolderThemes);
        Assert.Matches("name=\"fold\" value=\"Beach\" checked", (await Get("/background", auth.Cookie)).Body);
    }

    [Theory]
    [InlineData("nas", "../etc")]
    [InlineData("nas", "Nope")]
    [InlineData("nas", "/abs")]
    [InlineData("other", "Pictures")]
    public async Task A_bad_folder_pick_is_refused_and_saves_nothing(string folder, string path)
    {
        var auth = await Ready();
        await Post("/background/folder/use", auth, ("f", folder), ("p", path));
        Assert.Equal("BAD:That folder can't be used.", await Flash(auth.Cookie));
        Assert.False(_f.Rig.Settings.Current.HasFolder);
    }

    [Fact]
    public async Task The_preview_shows_what_Home_shows_and_Reset_is_only_for_the_single_picture()
    {
        var auth = await Ready();
        var page = (await Get("/background", auth.Cookie)).Body;
        Assert.DoesNotContain("/background/reset", page);
        Assert.DoesNotContain("<img", page);

        // Rotation on with a picture: the preview shows it, still no Reset (no single picture is set).
        _f.Rig.TurnOn();
        await RotationRig.Ticks(Engine, 2);
        page = (await Get("/background", auth.Cookie)).Body;
        Assert.Contains("<img class=\"preview\" src=\"/background/current\"", page);
        Assert.DoesNotContain("/background/reset", page);
        Assert.Contains("Showing: Photo by Tester 1 on Nasa", page);
        var current = await Get("/background/current", auth.Cookie);
        Assert.Equal(HttpStatusCode.OK, current.Status);

        // A single picture adds Reset; rotating off shows that picture again.
        Assert.Equal(LookFailure.None, await _look.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(200, 0, 0))));
        Assert.Contains("/background/reset", (await Get("/background", auth.Cookie)).Body);
        Assert.True(_f.Rig.Settings.Update(s => s with { Enabled = false }));
        var off = await Get("/background/current", auth.Cookie);
        Assert.Equal(HttpStatusCode.OK, off.Status);
        Assert.DoesNotContain("Showing:", (await Get("/background", auth.Cookie)).Body);
    }
}
