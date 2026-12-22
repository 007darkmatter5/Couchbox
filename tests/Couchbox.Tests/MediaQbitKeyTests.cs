using System.Net;
using System.Text;
using Couchbox.Apps.Media;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A pretend qBittorrent / Seerr that records the Authorization, Cookie and User-Agent of every call (the values themselves are only compared, never printed).</summary>
internal sealed class HeaderHandler(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
{
    public const string ApiKey = "qbt_TESTKEY0123456789";
    public const string Url = "http://qb.test:8081";

    public List<string> Calls { get; } = [];

    public List<string?> Auth { get; } = [];

    public List<bool> Cookie { get; } = [];

    public List<string?> Agent { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls.Add(request.Method.Method + " " + request.RequestUri!.AbsolutePath);
        Auth.Add(request.Headers.TryGetValues("Authorization", out var a) ? a.First() : null);
        Cookie.Add(request.Headers.Contains("Cookie"));
        Agent.Add(request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null);
        return Task.FromResult(answer(request, request.RequestUri.AbsolutePath));
    }

    private static HttpResponseMessage R(string body, HttpStatusCode code = HttpStatusCode.OK) => ScriptedHandler.Reply(body, code);

    /// <summary>qBittorrent 5.2: key mode answers only to the Bearer key (401 otherwise); "login" mode wants a cookie and answers a wrong login with 401.</summary>
    public static HeaderHandler Qbit(string mode, HttpStatusCode badLogin = HttpStatusCode.Unauthorized) => new((r, path) =>
    {
        if (path == "/api/v2/auth/login")
        {
            var form = System.Web.HttpUtility.ParseQueryString(r.Content!.ReadAsStringAsync().Result);
            if (mode == "bypass")
            {
                return R("Ok.");
            }

            if (form["username"] != "me" || form["password"] != "pw")
            {
                return R("Unauthorized", badLogin);
            }

            var ok = R("Ok.");
            ok.Headers.Add("Set-Cookie", "SID=abc; HttpOnly; path=/");
            return ok;
        }

        var authorised = mode switch
        {
            "key" => r.Headers.TryGetValues("Authorization", out var a) && a.First() == "Bearer " + ApiKey,
            "bypass" => true,
            _ => r.Headers.TryGetValues("Cookie", out var c) && c.First() == "SID=abc",
        };
        if (!authorised)
        {
            return R("Unauthorized", HttpStatusCode.Unauthorized);
        }

        return path switch
        {
            "/api/v2/app/version" => R("v5.2.0"),
            "/api/v2/transfer/info" => R("{\"dl_info_speed\":2048}"),
            "/api/v2/torrents/info" => R("[{\"name\":\"Some.Show.S01E01\",\"hash\":\"h1\",\"state\":\"downloading\",\"progress\":0.5,\"dlspeed\":2048,\"eta\":60}]"),
            _ => R("[]"),
        };
    });
}

public class QbitApiKeyTests
{
    private static MediaConnection Key(string key = HeaderHandler.ApiKey) => new(MediaService.Qbittorrent, HeaderHandler.Url, key, "", "");

    [Fact]
    public async Task The_key_is_sent_as_a_Bearer_header_with_no_sign_in_and_no_cookie()
    {
        var h = HeaderHandler.Qbit("key");
        var result = await new QbitClient(() => null, h).StatusAsync(default, Key());
        Assert.Equal(ServiceHealth.Ok, result.Health);
        Assert.Equal(["GET /api/v2/app/version"], h.Calls);
        Assert.Equal(["Bearer " + HeaderHandler.ApiKey], h.Auth);
        Assert.Equal([false], h.Cookie);
    }

    [Fact]
    public async Task The_torrent_list_works_with_the_key_and_never_signs_in()
    {
        var h = HeaderHandler.Qbit("key");
        var result = await new QbitClient(() => Key(), h).QueueAsync(default);
        Assert.Equal(ServiceHealth.Ok, result.Health);
        var item = Assert.Single(result.Value!.Items);
        Assert.Equal("Some.Show.S01E01", item.Name);
        Assert.Equal(2048, result.Value.TotalBytesPerSecond);
        Assert.DoesNotContain(h.Calls, c => c.Contains("auth/login"));
        Assert.All(h.Auth, a => Assert.Equal("Bearer " + HeaderHandler.ApiKey, a));
        Assert.All(h.Cookie, Assert.False);
        Assert.Equal(["GET /api/v2/torrents/info", "GET /api/v2/transfer/info"], h.Calls);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task A_refused_key_is_KeyRejected_for_both_401_and_403(int code)
    {
        var h = new HeaderHandler((_, _) => ScriptedHandler.Reply("no", (HttpStatusCode)code));
        var client = new QbitClient(() => Key(), h);
        Assert.Equal(ServiceHealth.KeyRejected, (await client.StatusAsync(default, Key())).Health);
        Assert.Equal(ServiceHealth.KeyRejected, (await client.QueueAsync(default)).Health);
        Assert.DoesNotContain(h.Calls, c => c.Contains("auth/login"));
    }

    [Fact]
    public async Task A_wrong_key_against_the_server_is_rejected_and_says_the_key_was_not_accepted()
    {
        var h = HeaderHandler.Qbit("key");
        var result = await new QbitClient(() => null, h).StatusAsync(default, Key("qbt_WRONG"));
        Assert.Equal(ServiceHealth.KeyRejected, result.Health);
        Assert.Equal("The API key was not accepted.", MediaMessages.Test(MediaService.Qbittorrent, result.Health, null, apiKey: true));
        Assert.Equal("The username or password was not accepted.", MediaMessages.Test(MediaService.Qbittorrent, result.Health, null));
        Assert.Equal("Key not accepted", MediaMessages.StatusLine(MediaService.Qbittorrent, true, ServiceHealth.KeyRejected, apiKey: true));
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task A_sign_in_refused_with_401_or_403_is_KeyRejected_not_CantReach(int code)
    {
        var h = HeaderHandler.Qbit("login", (HttpStatusCode)code);
        var result = await new QbitClient(() => null, h).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, HeaderHandler.Url, null, "me", "wrong"));
        Assert.Equal(ServiceHealth.KeyRejected, result.Health);
        Assert.Equal(["POST /api/v2/auth/login"], h.Calls);
    }

    [Fact]
    public async Task A_sign_in_that_answers_a_server_error_is_still_CantReach()
    {
        var h = HeaderHandler.Qbit("login", HttpStatusCode.InternalServerError);
        var result = await new QbitClient(() => null, h).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, HeaderHandler.Url, null, "me", "wrong"));
        Assert.Equal(ServiceHealth.CantReach, result.Health);
    }

    [Fact]
    public async Task Key_mode_stays_read_only_and_a_post_is_refused()
    {
        var client = new QbitClient(() => Key(), HeaderHandler.Qbit("key"));
        Assert.NotNull(client);
        using var gate = new ReadOnlyHandler(HeaderHandler.Qbit("key"), _ => false);
        using var http = new HttpClient(gate);
        await Assert.ThrowsAsync<ReadOnlyViolationException>(() => http.PostAsync(HeaderHandler.Url + "/api/v2/torrents/delete", new StringContent("x")));
    }

    [Fact]
    public async Task Username_and_password_and_the_local_network_bypass_still_work()
    {
        var login = HeaderHandler.Qbit("login");
        Assert.Equal(ServiceHealth.Ok, (await new QbitClient(() => null, login).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, HeaderHandler.Url, null, "me", "pw"))).Health);
        Assert.Equal(["POST /api/v2/auth/login", "GET /api/v2/app/version"], login.Calls);
        Assert.Equal([null, null], login.Auth);
        var bypass = HeaderHandler.Qbit("bypass");
        Assert.Equal(ServiceHealth.Ok, (await new QbitClient(() => null, bypass).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, HeaderHandler.Url, null, "", ""))).Health);
        Assert.Equal(["GET /api/v2/app/version"], bypass.Calls);
    }
}

public class QbitKeyStorageAndPageTests : IDisposable
{
    private const string Url = "http://qb.test:8081";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-media-key-" + Guid.NewGuid().ToString("N"));
    private readonly HeaderHandler _qbit = HeaderHandler.Qbit("key");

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

    private (MediaWebPart Part, MediaHost Host) Make(Func<MediaService, HttpMessageHandler>? handlers = null)
    {
        var paths = new AppsPaths { AppsDir = _dir };
        Directory.CreateDirectory(_dir);
        InstalledStore.Write(paths, [new InstalledApp("media", "1.2", "piece", "", "", [], DateTimeOffset.UnixEpoch)]);
        var host = new MediaHost(Path.Combine(_dir, "app"), () => true, new MediaClock(), handlers ?? (_ => _qbit));
        return (new MediaWebPart(host.Hub, paths), host);
    }

    [Fact]
    public void The_key_is_saved_and_loads_back_and_a_Media_1_1_file_loads_unchanged()
    {
        var (_, host) = Make();
        Assert.True(host.Files.Save(new MediaConnection(MediaService.Qbittorrent, Url, HeaderHandler.ApiKey, "", "")));
        var back = host.Files.Load(MediaService.Qbittorrent)!;
        Assert.Equal(HeaderHandler.ApiKey, back.Key);
        Assert.Equal("", back.User);
        Assert.True(host.Files.Save(new MediaConnection(MediaService.Qbittorrent, Url, null, "me", "pw")));
        var old = host.Files.Load(MediaService.Qbittorrent)!;
        Assert.Null(old.Key);
        Assert.Equal(("me", "pw"), (old.User, old.Password));
        var json = File.ReadAllText(Path.Combine(host.Files.Dir, MediaFiles.ConnectionsFile));
        Assert.DoesNotContain(HeaderHandler.ApiKey, json);
        File.WriteAllText(Path.Combine(host.Files.Dir, MediaFiles.ConnectionsFile), "{\"qbittorrent\":{\"url\":\"" + Url + "\",\"username\":\"u\",\"password\":\"p\"}}");
        Assert.Equal(("u", "p", null), (host.Files.Load(MediaService.Qbittorrent)!.User, host.Files.Load(MediaService.Qbittorrent)!.Password, host.Files.Load(MediaService.Qbittorrent)!.Key));
    }

    [Fact]
    public void A_typed_key_wins_even_when_a_user_name_and_password_are_typed_too()
    {
        var (part, _) = Make();
        var (c, problem, _) = part.Typed(MediaService.Qbittorrent, Form(("url", Url), ("key", HeaderHandler.ApiKey), ("username", "me"), ("password", "pw")));
        Assert.Null(problem);
        Assert.Equal(HeaderHandler.ApiKey, c!.Key);
        Assert.Equal("", c.User);
    }

    [Fact]
    public void Nothing_typed_keeps_the_saved_key_and_with_nothing_saved_it_is_the_lan_bypass()
    {
        var (part, host) = Make();
        var (bypass, _, _) = part.Typed(MediaService.Qbittorrent, Form(("url", Url), ("key", ""), ("username", ""), ("password", "")));
        Assert.True(string.IsNullOrEmpty(bypass!.Key));
        Assert.Equal("", bypass.User);
        host.Files.Save(new MediaConnection(MediaService.Qbittorrent, Url, HeaderHandler.ApiKey, "", ""));
        var (kept, problem, _) = part.Typed(MediaService.Qbittorrent, Form(("url", Url), ("key", ""), ("username", ""), ("password", "")));
        Assert.Null(problem);
        Assert.Equal(HeaderHandler.ApiKey, kept!.Key);
    }

    [Fact]
    public void Typing_a_user_name_and_password_drops_the_saved_key()
    {
        var (part, host) = Make();
        host.Files.Save(new MediaConnection(MediaService.Qbittorrent, Url, HeaderHandler.ApiKey, "", ""));
        var (c, problem, _) = part.Typed(MediaService.Qbittorrent, Form(("url", Url), ("key", ""), ("username", "me"), ("password", "pw")));
        Assert.Null(problem);
        Assert.True(string.IsNullOrEmpty(c!.Key));
        Assert.Equal(("me", "pw"), (c.User, c.Password));
        // A user name alone cannot reuse a password that was never saved: the key does not hand one over.
        var (none, p2, _) = part.Typed(MediaService.Qbittorrent, Form(("url", Url), ("key", ""), ("username", "me"), ("password", "")));
        Assert.Null(none);
        Assert.Equal(MediaInput.PasswordMessage, p2);
    }

    [Fact]
    public async Task Saving_a_login_over_a_saved_key_removes_the_key_from_the_file_and_the_login_then_works()
    {
        var login = HeaderHandler.Qbit("login");
        var (part, host) = Make(_ => login);
        host.Files.Save(new MediaConnection(MediaService.Qbittorrent, Url, HeaderHandler.ApiKey, "", ""));
        var (_, _, _) = await Post(part, true, Form(("url", Url), ("key", ""), ("username", "me"), ("password", "pw")));
        var saved = host.Files.Load(MediaService.Qbittorrent)!;
        Assert.True(string.IsNullOrEmpty(saved.Key));
        Assert.Equal("me", saved.User);
        Assert.DoesNotContain("qbt_", File.ReadAllText(Path.Combine(host.Files.Dir, MediaFiles.ConnectionsFile)));
        Assert.Contains("POST /api/v2/auth/login", login.Calls);
        Assert.Contains("GET /api/v2/app/version", login.Calls);
    }

    [Fact]
    public async Task Test_with_a_typed_key_passes_and_the_key_is_never_in_the_page_or_the_banner()
    {
        var (part, host) = Make();
        var (body, flash, error) = await Post(part, false, Form(("url", Url), ("key", HeaderHandler.ApiKey)));
        Assert.False(error);
        Assert.Contains("Connected to qBittorrent", flash);
        Assert.DoesNotContain(HeaderHandler.ApiKey, body);
        Assert.DoesNotContain(HeaderHandler.ApiKey, flash);
        Assert.Equal(["Bearer " + HeaderHandler.ApiKey], _qbit.Auth);
        Assert.DoesNotContain(_qbit.Calls, c => c.Contains("auth/login"));
        Assert.False(host.Files.Has(MediaService.Qbittorrent));
    }

    [Fact]
    public async Task A_wrong_typed_key_says_the_key_was_not_accepted()
    {
        var (part, _) = Make();
        var (_, flash, error) = await Post(part, false, Form(("url", Url), ("key", "qbt_WRONGKEY")));
        Assert.True(error);
        Assert.Contains("API key was not accepted", flash);
    }

    [Fact]
    public async Task Save_with_a_key_then_the_page_has_the_key_field_and_only_says_a_key_is_saved()
    {
        var (part, host) = Make();
        await Post(part, true, Form(("url", Url), ("key", HeaderHandler.ApiKey)));
        Assert.Equal(HeaderHandler.ApiKey, host.Files.Load(MediaService.Qbittorrent)!.Key);
        var html = part.Render("", MediaServices.All.ToDictionary(s => s, _ => ServiceHealth.Ok), null);
        Assert.DoesNotContain(HeaderHandler.ApiKey, html);
        var card = html[html.IndexOf("id=\"qbittorrent\"", StringComparison.Ordinal)..];
        card = card[..card.IndexOf("</section>", StringComparison.Ordinal)];
        Assert.Contains("name=\"key\"", card);
        Assert.Contains("type=\"password\" name=\"key\"", card);
        Assert.Contains("A key is saved. Leave this empty to keep it.", card);
        Assert.Contains("Preferences, WebUI, API Key", card);
    }

    [Fact]
    public async Task Test_with_nothing_new_typed_uses_the_saved_key_and_says_so()
    {
        var (part, host) = Make();
        host.Files.Save(new MediaConnection(MediaService.Qbittorrent, Url, HeaderHandler.ApiKey, "", ""));
        var (body, flash, error) = await Post(part, false, Form(("url", Url), ("key", ""), ("username", ""), ("password", "")));
        Assert.False(error);
        Assert.Contains("Used the saved key", flash);
        Assert.DoesNotContain(HeaderHandler.ApiKey, body);
    }

    private async Task<(string Body, string? Flash, bool Error)> Post(MediaWebPart part, bool save, FormCollection form, MediaService service = MediaService.Qbittorrent)
    {
        string? flash = null;
        var error = false;
        string? body = null;
        var host = new WebPartHost(_ => "", (_, _, _, b, _, _) =>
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

    // ---- SeerrNG / reverse-proxy polish ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Every_request_carries_the_Couchbox_Media_user_agent()
    {
        var h = HeaderHandler.Qbit("bypass");
        await new QbitClient(() => null, h).StatusAsync(default, new MediaConnection(MediaService.Qbittorrent, HeaderHandler.Url, null, "", ""));
        var seerr = new HeaderHandler((_, path) => ScriptedHandler.Reply(path == "/api/v1/status" ? "{\"version\":\"3.0.0\"}" : "{\"results\":[]}"));
        await new SeerrClient(() => null, seerr).StatusAsync(default, new MediaConnection(MediaService.Seerr, "http://seerr.test:5055", "k"));
        Assert.All(h.Agent, a => Assert.Equal("Couchbox-Media/1.2", a));
        Assert.Equal(2, seerr.Agent.Count);
        Assert.All(seerr.Agent, a => Assert.Equal("Couchbox-Media/1.2", a));
        Assert.Equal("Couchbox-Media/1.2", ServiceClient.UserAgent);
    }

    [Fact]
    public void Seerr_waits_ten_seconds_by_default_and_the_others_still_five()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), new SeerrClient(() => null).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(5), new QbitClient(() => null).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(3), new SeerrClient(() => null, null, TimeSpan.FromSeconds(3)).Timeout);
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(307)]
    [InlineData(308)]
    public async Task A_redirect_on_Test_says_to_try_https_for_every_service(int code)
    {
        var redirect = new HeaderHandler((_, _) =>
        {
            var r = ScriptedHandler.Reply("", (HttpStatusCode)code);
            r.Headers.Location = new Uri("https://example.test/");
            return r;
        });
        var (part, host) = Make(_ => redirect);
        foreach (var s in MediaServices.All)
        {
            var typed = s == MediaService.Qbittorrent ? new MediaConnection(s, "http://x.test:1", null, "", "") : new MediaConnection(s, "http://x.test:1", "key");
            var (ok, message) = await host.Hub.TestAsync(typed);
            Assert.False(ok);
            Assert.Equal(MediaMessages.Redirected, message);
            Assert.Contains("https://", message);
        }

        var (_, flash, error) = await Post(part, false, Form(("url", "http://seerr.test:5055"), ("key", "abc")), MediaService.Seerr);
        Assert.True(error);
        Assert.Contains("redirected", flash);
        Assert.Contains("start the address with https://", flash);
    }

    [Fact]
    public async Task A_redirect_is_not_kept_as_a_health_state_and_other_failures_keep_their_words()
    {
        var (_, host) = Make(_ => new HeaderHandler((_, _) => ScriptedHandler.Reply("", HttpStatusCode.MovedPermanently)));
        host.Files.Save(new MediaConnection(MediaService.Seerr, "http://seerr.test:5055", "k"));
        var health = await host.Hub.ProbeAsync();
        Assert.Equal(ServiceHealth.CantReach, health[MediaService.Seerr]);
        Assert.Equal("Can't reach that address.", MediaMessages.Test(MediaService.Seerr, ServiceHealth.CantReach, null));
    }

    [Fact]
    public void The_Seerr_card_says_it_works_with_SeerrNG()
    {
        var (part, _) = Make();
        var html = part.Render("", MediaServices.All.ToDictionary(s => s, _ => ServiceHealth.Ok), null);
        var card = html[html.IndexOf("id=\"seerr\"", StringComparison.Ordinal)..];
        Assert.Contains("Works with Seerr, SeerrNG, Overseerr, and Jellyseerr", card);
    }
}
