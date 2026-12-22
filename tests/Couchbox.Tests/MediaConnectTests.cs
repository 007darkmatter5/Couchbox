using System.Net;
using System.Text;
using Couchbox.Apps.Media;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A pretend server whose answers each test writes: records "METHOD path" for every call and the Cookie header.</summary>
internal sealed class ScriptedHandler(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<string> Calls { get; } = [];

    public List<bool> HadCookie { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Calls.Add(request.Method.Method + " " + path + request.RequestUri.Query);
        HadCookie.Add(request.Headers.Contains("Cookie"));
        return Task.FromResult(answer(request, path));
    }

    public static HttpResponseMessage Reply(string body, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };
}

public class SeerrKeyCheckTests
{
    private static HttpResponseMessage Json(string body, HttpStatusCode code = HttpStatusCode.OK) => ScriptedHandler.Reply(body, code);

    private static (SeerrClient Client, ScriptedHandler Handler, MediaConnection Connection) Make(string baseUrl, string goodKey, bool authMe = false)
    {
        var handler = new ScriptedHandler((r, path) =>
        {
            var prefix = new Uri(baseUrl).AbsolutePath.TrimEnd('/');
            var p = path[prefix.Length..];
            if (p == "/api/v1/status")
            {
                return Json("{\"version\":\"2.5.2\"}");
            }

            var key = r.Headers.TryGetValues("X-Api-Key", out var v) ? v.FirstOrDefault() : null;
            return p switch
            {
                // The real Seerr wants a session cookie here; a key alone is turned away.
                "/api/v1/auth/me" => authMe ? Json("{\"id\":1}") : Json("{\"message\":\"Unauthorized\"}", HttpStatusCode.Unauthorized),
                "/api/v1/request" => key == goodKey ? Json("{\"results\":[]}") : Json("{\"message\":\"Unauthorized\"}", HttpStatusCode.Unauthorized),
                _ => Json("{}", HttpStatusCode.NotFound),
            };
        });
        var connection = new MediaConnection(MediaService.Seerr, baseUrl, goodKey);
        return (new SeerrClient(() => connection, handler), handler, connection);
    }

    [Theory]
    [InlineData("http://seerr.test:5055")]
    [InlineData("http://box.test/seerr")]
    [InlineData("http://box.test/apps/jelly/seerr")]
    public async Task A_good_key_passes_even_though_auth_me_says_401(string url)
    {
        var (client, handler, c) = Make(url, "GOODKEY");
        var result = await client.StatusAsync(default, c);
        Assert.Equal(ServiceHealth.Ok, result.Health);
        Assert.Equal("2.5.2", result.Version);
        Assert.Contains(handler.Calls, l => l.StartsWith("GET ") && l.EndsWith("/api/v1/request?take=1"));
        Assert.DoesNotContain(handler.Calls, l => l.Contains("/auth/me"));
    }

    [Theory]
    [InlineData("http://seerr.test:5055")]
    [InlineData("http://box.test/seerr")]
    public async Task A_bad_key_is_rejected_and_an_unreachable_server_is_not_called_a_bad_key(string url)
    {
        var (client, _, _) = Make(url, "GOODKEY");
        var bad = await client.StatusAsync(default, new MediaConnection(MediaService.Seerr, url, "WRONG"));
        Assert.Equal(ServiceHealth.KeyRejected, bad.Health);

        var down = new SeerrClient(() => null, new ScriptedHandler((_, _) => throw new HttpRequestException("down")));
        var gone = await down.StatusAsync(default, new MediaConnection(MediaService.Seerr, url, "GOODKEY"));
        Assert.Equal(ServiceHealth.CantReach, gone.Health);
    }

    [Fact]
    public async Task A_403_on_the_request_list_is_also_a_rejected_key()
    {
        var handler = new ScriptedHandler((_, path) => path.EndsWith("/status") ? Json("{\"version\":\"2.5.2\"}") : Json("{}", HttpStatusCode.Forbidden));
        var c = new MediaConnection(MediaService.Seerr, "http://seerr.test:5055", "K");
        Assert.Equal(ServiceHealth.KeyRejected, (await new SeerrClient(() => c, handler).StatusAsync(default)).Health);
    }

    private static bool Allows(SeerrClient client, HttpMethod method, string url)
    {
        var m = typeof(SeerrClient).GetMethod("AllowWrite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return (bool)m.Invoke(client, [new HttpRequestMessage(method, url)])!;
    }

    [Theory]
    [InlineData("http://seerr.test:5055", "http://seerr.test:5055/api/v1/request", true)]
    [InlineData("http://box.test/seerr", "http://box.test/seerr/api/v1/request", true)]
    [InlineData("http://box.test/seerr", "http://box.test/other/api/v1/request", false)]
    [InlineData("http://box.test/apps/jelly/seerr", "http://box.test/apps/jelly/seerr/api/v1/request", true)]
    [InlineData("http://box.test/seerr", "http://box.test/seerr/api/v1/request/12", false)]
    [InlineData("http://box.test/seerr", "http://box.test/seerr/xapi/v1/request", false)]
    [InlineData("http://box.test/seerr", "http://box.test/seerr/api/v1/settings/main", false)]
    [InlineData("http://box.test/seerr", "http://box.test/seerr/api/v1/auth/local", false)]
    [InlineData("http://box.test/seerr", "http://box.test/seerr/api/v1/request/12/approve", false)]
    public void Only_the_request_POST_at_the_saved_base_path_is_allowed_with_or_without_a_sub_path(string baseUrl, string url, bool allowed)
    {
        var (client, _, _) = Make(baseUrl, "K");
        Assert.Equal(allowed, Allows(client, HttpMethod.Post, url));
        Assert.False(Allows(client, HttpMethod.Put, url));
        Assert.False(Allows(client, HttpMethod.Delete, url));
    }
}

public class QbitConnectTests
{
    private const string Url = "http://qb.test:8081";

    private static HttpResponseMessage R(string body, HttpStatusCode code = HttpStatusCode.OK) => ScriptedHandler.Reply(body, code);

    /// <summary>mode: "login" (cookie needed), "bypass" (nothing needed; login says Ok. with no cookie), "closed" (login needed, and Ok. never comes).</summary>
    private static ScriptedHandler Server(string mode, string prefix = "")
    {
        return new ScriptedHandler((r, path) =>
        {
            if (!path.StartsWith(prefix, StringComparison.Ordinal))
            {
                return R("", HttpStatusCode.NotFound);
            }

            var p = path[prefix.Length..];
            if (p == "/api/v2/auth/login")
            {
                var form = System.Web.HttpUtility.ParseQueryString(r.Content!.ReadAsStringAsync().Result);
                if (mode == "bypass")
                {
                    return R("Ok.");
                }

                if (form["username"] != "me" || form["password"] != "pw")
                {
                    return R("Fails.");
                }

                var ok = R("Ok.");
                ok.Headers.Add("Set-Cookie", "SID=abc; HttpOnly; path=/");
                return ok;
            }

            var cookieOk = r.Headers.TryGetValues("Cookie", out var c) && c.First() == "SID=abc";
            if (mode != "bypass" && !cookieOk)
            {
                return R("Forbidden", HttpStatusCode.Forbidden);
            }

            return p switch { "/api/v2/app/version" => R("v4.6.7"), "/api/v2/transfer/info" => R("{\"dl_info_speed\":0}"), _ => R("[]") };
        });
    }

    private static QbitClient Client(ScriptedHandler h, MediaConnection? saved = null) => new(() => saved, h);

    [Fact]
    public async Task Normal_cookie_login_works_and_sends_the_cookie()
    {
        var h = Server("login");
        var result = await Client(h).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, Url, null, "me", "pw"));
        Assert.Equal(ServiceHealth.Ok, result.Health);
        Assert.Equal(["POST /api/v2/auth/login", "GET /api/v2/app/version"], h.Calls);
        Assert.Equal([false, true], h.HadCookie);
    }

    [Fact]
    public async Task Blank_login_with_local_network_bypass_skips_sign_in_and_works()
    {
        var h = Server("bypass");
        var result = await Client(h).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, Url, null, "", ""));
        Assert.Equal(ServiceHealth.Ok, result.Health);
        Assert.Equal(["GET /api/v2/app/version"], h.Calls);
        Assert.Equal([false], h.HadCookie);
    }

    [Fact]
    public async Task Blank_login_where_a_login_is_needed_is_rejected_in_plain_words()
    {
        var h = Server("login");
        var c = new MediaConnection(MediaService.Qbittorrent, Url, null, "", "");
        Assert.Equal(ServiceHealth.KeyRejected, (await Client(h).StatusAsync(default, c)).Health);
        Assert.DoesNotContain(h.Calls, l => l.Contains("auth/login"));
        using var site = new MockSite(configure: false);
        var (ok, message) = await site.Hub.TestAsync(new MediaConnection(MediaService.Qbittorrent, MockSite.Urls[MediaService.Qbittorrent], null, "", ""));
        Assert.False(ok);
        Assert.Contains("needs a login", message);
        Assert.Contains("user name and password", message);
    }

    [Fact]
    public async Task Ok_without_a_cookie_continues_with_no_cookie_and_checks_the_version()
    {
        var h = Server("bypass");
        var result = await Client(h).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, Url, null, "me", "pw"));
        Assert.Equal(ServiceHealth.Ok, result.Health);
        Assert.Equal(["POST /api/v2/auth/login", "GET /api/v2/app/version"], h.Calls);
        Assert.Equal([false, false], h.HadCookie);
    }

    [Fact]
    public async Task Ok_without_a_cookie_where_the_version_is_still_refused_is_rejected()
    {
        var h = new ScriptedHandler((_, path) => path.EndsWith("/login") ? R("Ok.") : R("Forbidden", HttpStatusCode.Forbidden));
        var result = await Client(h).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, Url, null, "me", "pw"));
        Assert.Equal(ServiceHealth.KeyRejected, result.Health);
    }

    [Fact]
    public async Task A_wrong_password_and_a_banned_address_are_rejected()
    {
        Assert.Equal(ServiceHealth.KeyRejected, (await Client(Server("login")).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, Url, null, "me", "nope"))).Health);
        var banned = new ScriptedHandler((_, _) => R("Your IP address has been banned", HttpStatusCode.Forbidden));
        Assert.Equal(ServiceHealth.KeyRejected, (await Client(banned).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, Url, null, "me", "pw"))).Health);
    }

    [Fact]
    public async Task An_unsaved_sub_path_address_can_be_tested_and_signs_in_under_the_path()
    {
        var h = Server("login", "/qbit");
        var client = Client(h); // nothing saved yet: the base path is unknown to the client
        var result = await client.StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, "http://box.test/qbit", null, "me", "pw"));
        Assert.Equal(ServiceHealth.Ok, result.Health);
        Assert.Equal(["POST /qbit/api/v2/auth/login", "GET /qbit/api/v2/app/version"], h.Calls);
    }

    [Fact]
    public async Task A_saved_blank_login_queue_call_goes_straight_to_the_data()
    {
        var h = Server("bypass");
        var client = Client(h, new MediaConnection(MediaService.Qbittorrent, Url, null, "", ""));
        Assert.Equal(ServiceHealth.Ok, (await client.QueueAsync(default)).Health);
        Assert.All(h.Calls, l => Assert.StartsWith("GET ", l));
        Assert.All(h.HadCookie, b => Assert.False(b));
    }

    private static bool Allows(QbitClient client, HttpMethod method, string url)
    {
        var m = typeof(QbitClient).GetMethod("AllowWrite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return (bool)m.Invoke(client, [new HttpRequestMessage(method, url)])!;
    }

    [Theory]
    [InlineData("http://qb.test:8081/api/v2/auth/login", true)]
    [InlineData("http://box.test/qbit/api/v2/auth/login", true)]
    [InlineData("http://box.test/qbit/xapi/v2/auth/login", false)]
    [InlineData("http://box.test/qbit/api/v2/torrents/delete", false)]
    [InlineData("http://box.test/qbit/api/v2/app/shutdown", false)]
    [InlineData("http://box.test/api/v2/auth/login/extra", false)]
    public void Only_the_sign_in_POST_is_allowed_at_any_path(string url, bool allowed)
    {
        var client = Client(Server("login"));
        Assert.Equal(allowed, Allows(client, HttpMethod.Post, url));
        Assert.False(Allows(client, HttpMethod.Put, url));
        Assert.False(Allows(client, HttpMethod.Delete, url));
    }

    [Fact]
    public void A_blank_login_connection_is_saved_and_loads_back()
    {
        using var site = new MockSite(configure: false);
        Assert.True(site.Host.Files.Save(new MediaConnection(MediaService.Qbittorrent, "http://box.test/qbit", null, "", "")));
        var back = site.Host.Files.Load(MediaService.Qbittorrent);
        Assert.NotNull(back);
        Assert.Equal("", back!.User ?? "");
        Assert.Equal("", back.Password ?? "");
        Assert.Equal("/qbit", back.BasePath);
        Assert.Contains(MediaService.Qbittorrent, site.Host.Files.Configured());
    }
}

public class MediaTestButtonTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-media-web-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    private static FormCollection Form(params (string, string)[] pairs) => new(pairs.ToDictionary(p => p.Item1, p => new StringValues(p.Item2)));

    private MediaWebPart Part(MockSite site)
    {
        var paths = new AppsPaths { AppsDir = _dir };
        Directory.CreateDirectory(_dir);
        InstalledStore.Write(paths, [new InstalledApp("media", "1.2", "piece", "", "", [], DateTimeOffset.UnixEpoch)]);
        return new MediaWebPart(site.Hub, paths);
    }

    /// <summary>Posts a form to Test (or Save) and returns the page body plus the flash the page frame would show at the top.</summary>
    private static async Task<(string Body, string? Flash, bool FlashError)> Post(MediaWebPart part, bool save, MediaService service, FormCollection form)
    {
        string? flash = null;
        var error = false;
        string? body = null;
        var host = new WebPartHost(_ => "<input type=\"hidden\" name=\"csrf\" value=\"t\">", (_, _, _, b, _, _) =>
        {
            body = b;
            return Task.CompletedTask;
        }, (_, text, e) =>
        {
            flash = text;
            error = e;
        });
        var ctx = new DefaultHttpContext();
        ctx.Request.ContentType = "application/x-www-form-urlencoded";
        ctx.Features.Set<Microsoft.AspNetCore.Http.Features.IFormFeature>(new Microsoft.AspNetCore.Http.Features.FormFeature(form));
        if (save)
        {
            await part.Save(ctx, host, service);
        }
        else
        {
            await part.Test(ctx, host, service);
        }

        return (body ?? "", flash, error);
    }

    [Fact]
    public async Task A_good_Test_shows_the_top_banner_and_the_card_result_and_keeps_what_was_typed()
    {
        using var site = new MockSite();
        var part = Part(site);
        var (body, flash, error) = await Post(part, false, MediaService.Seerr, Form(("url", "http://seerr.test:5055"), ("key", MockSite.KeyFor(MediaService.Seerr)), ("tvSeasons", "ask"), ("allowRequests", "on")));
        Assert.False(error);
        Assert.StartsWith("Seerr: Connected to Seerr 2.5.2", flash);
        Assert.Contains("<section id=\"seerr\"><h2>Seerr</h2><p class=\"note\" role=\"status\"><strong>Connected to Seerr 2.5.2.</strong></p>", body);
        Assert.Contains("formaction=\"/media/seerr/test#seerr\"", body);
        Assert.Contains("action=\"/media/seerr/save#seerr\"", body);
        Assert.Contains("value=\"http://seerr.test:5055\"", body);
        Assert.Contains("<option value=\"ask\" selected>", body);
        Assert.DoesNotContain(MockSite.KeyFor(MediaService.Seerr), body);
    }

    [Fact]
    public async Task A_failed_Test_is_a_bad_banner_and_a_bad_card_result_without_echoing_the_key()
    {
        using var site = new MockSite();
        var part = Part(site);
        var (body, flash, error) = await Post(part, false, MediaService.Seerr, Form(("url", "http://seerr.test:5055"), ("key", "TYPEDWRONGKEY")));
        Assert.True(error);
        Assert.Equal("Seerr: The API key was not accepted.", flash);
        Assert.Contains("<p class=\"note bad\" role=\"status\"><strong>The API key was not accepted.</strong></p>", body);
        Assert.DoesNotContain("TYPEDWRONGKEY", body);
    }

    [Fact]
    public async Task A_bad_address_on_Test_also_gets_the_banner_and_lands_on_the_card()
    {
        using var site = new MockSite();
        var (body, flash, error) = await Post(Part(site), false, MediaService.Radarr, Form(("url", "not an address"), ("key", "")));
        Assert.True(error);
        Assert.StartsWith("Radarr: Type the address", flash);
        Assert.Contains("formaction=\"/media/radarr/test#radarr\"", body);
        Assert.Contains("<section id=\"radarr\"><h2>Radarr</h2><p class=\"note bad\"", body);
        Assert.Contains("value=\"not an address\"", body);
    }

    [Fact]
    public async Task Test_does_not_check_every_other_service_again()
    {
        using var site = new MockSite();
        var part = Part(site);
        site.ClearLog();
        await Post(part, false, MediaService.Sabnzbd, Form(("url", MockSite.Urls[MediaService.Sabnzbd]), ("key", MockSite.KeyFor(MediaService.Sabnzbd))));
        Assert.NotEmpty(site.LogFor(MediaService.Sabnzbd));
        foreach (var other in MediaServices.All.Where(s => s != MediaService.Sabnzbd))
        {
            Assert.Empty(site.LogFor(other));
        }
    }

    [Fact]
    public async Task qBittorrent_Test_with_blank_login_passes_against_a_bypass_server_and_the_user_box_is_not_required()
    {
        using var site = new MockSite(configure: false);
        var handler = new ScriptedHandler((_, path) => path.EndsWith("/version") ? ScriptedHandler.Reply("v4.6.7") : ScriptedHandler.Reply("Ok."));
        var hub = new MediaHub(site.Host.Files, null, TimeProvider.System, s => s == MediaService.Qbittorrent ? handler : new ScriptedHandler((_, _) => ScriptedHandler.Reply("", HttpStatusCode.NotFound)));
        var part = new MediaWebPart(hub, new AppsPaths { AppsDir = _dir });
        Directory.CreateDirectory(_dir);
        InstalledStore.Write(new AppsPaths { AppsDir = _dir }, [new InstalledApp("media", "1.2", "piece", "", "", [], DateTimeOffset.UnixEpoch)]);
        var (body, flash, error) = await Post(part, false, MediaService.Qbittorrent, Form(("url", "http://box.test/qbit"), ("username", ""), ("password", "")));
        Assert.False(error);
        Assert.Contains("Connected to qBittorrent 4.6.7", flash);
        Assert.Contains("value=\"http://box.test/qbit\"", body);
        var card = body[body.IndexOf("<section id=\"qbittorrent\">", StringComparison.Ordinal)..];
        card = card[..card.IndexOf("</section>", StringComparison.Ordinal)];
        var userInput = card[card.IndexOf("name=\"username\"", StringComparison.Ordinal)..];
        userInput = userInput[..userInput.IndexOf('>')];
        Assert.DoesNotContain("required", userInput);
        Assert.Contains("formaction=\"/media/qbittorrent/test#qbittorrent\"", card);
        Assert.DoesNotContain("type=\"password\" name=\"password\" maxlength=\"256\" autocomplete=\"off\" spellcheck=\"false\" value", card);
    }

    [Fact]
    public async Task A_typed_qBittorrent_password_is_never_echoed()
    {
        using var site = new MockSite();
        var (body, flash, _) = await Post(Part(site), false, MediaService.Qbittorrent, Form(("url", MockSite.Urls[MediaService.Qbittorrent]), ("username", MockSite.QbUser), ("password", "TYPEDPASSWORDX")));
        Assert.DoesNotContain("TYPEDPASSWORDX", body);
        Assert.DoesNotContain("TYPEDPASSWORDX", flash ?? "");
        Assert.DoesNotContain(MockSite.QbPass, body);
    }

    [Fact]
    public void Typed_accepts_a_blank_login_for_qBittorrent_and_still_needs_a_user_with_a_typed_password()
    {
        using var site = new MockSite(configure: false);
        var part = Part(site);
        var (blank, problem, _) = part.Typed(MediaService.Qbittorrent, Form(("url", "http://q.test:8081"), ("username", ""), ("password", "")));
        Assert.Null(problem);
        Assert.Equal("", blank!.User);
        Assert.Equal("", blank.Password);
        var (none, p2, _) = part.Typed(MediaService.Qbittorrent, Form(("url", "http://q.test:8081"), ("username", ""), ("password", "x")));
        Assert.Null(none);
        Assert.Equal(MediaInput.UserMessage, p2);
    }
}
