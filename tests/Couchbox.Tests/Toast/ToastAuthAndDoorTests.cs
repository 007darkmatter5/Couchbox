using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Couchbox.Launcher.Toast;
using Couchbox.Launcher.Web;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Couchbox.Tests.Toast;

internal sealed class ToastDoorFixture : IDisposable
{
    public DirectoryInfo Tmp { get; } = Directory.CreateTempSubdirectory("couchbox-toast-");
    public FakePresenter Screen { get; } = new();
    public FakePause Pause { get; } = new();
    public ToastPaths Paths => new() { Directory = Path.Combine(Tmp.FullName, "toast") };
    public ToastTokenStore Tokens { get; }
    public ToastService Service { get; }
    public ToastController Controller { get; }
    public int Port { get; } = FreePort();
    public HttpClient Http { get; } = new();

    public ToastDoorFixture()
    {
        var paths = Paths;
        Tokens = new ToastTokenStore(paths);
        Service = new ToastService(Screen, new FakeChime(), Pause, TimeProvider.System, _ => TimeSpan.FromHours(12));
        var door = new ToastDoor(Service, Tokens);
        Controller = new ToastController(new ToastSettingsStore(paths), Tokens, Service, door, Port);
    }

    public string Url(string path) => $"http://127.0.0.1:{Port}{path}";

    public string Token => Tokens.Peek()!;

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public async Task<bool> CanConnectAsync()
    {
        try
        {
            using var c = new TcpClient();
            await c.ConnectAsync(IPAddress.Loopback, Port);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    public async Task<HttpResponseMessage> PostAsync(string path, string json, Action<HttpRequestMessage>? tweak = null, string type = "application/json")
    {
        var req = new HttpRequestMessage(HttpMethod.Post, Url(path)) { Content = new StringContent(json, Encoding.UTF8, type) };
        tweak?.Invoke(req);
        return await Http.SendAsync(req);
    }

    public void Dispose()
    {
        Controller.ShutdownAsync().GetAwaiter().GetResult();
        Http.Dispose();
        Tmp.Delete(true);
    }
}

public class ToastAuthTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-toast-auth-");

    public void Dispose() => _tmp.Delete(true);

    private ToastPaths Paths => new() { Directory = Path.Combine(_tmp.FullName, "toast") };

    [Fact]
    public void A_new_token_is_32_letters_and_digits_and_random()
    {
        var a = ToastTokenStore.New();
        Assert.Equal(32, a.Length);
        Assert.Matches("^[a-z2-7]{32}$", a);
        Assert.NotEqual(a, ToastTokenStore.New());
    }

    [Fact]
    public void The_token_file_is_private_and_regenerating_stops_the_old_token()
    {
        var store = new ToastTokenStore(Paths);
        Assert.False(store.Exists);
        Assert.Null(store.Peek());
        var first = store.GetOrCreate()!;
        Assert.Equal(first, store.GetOrCreate());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Paths.TokenFile));
        Assert.True(store.Matches(first));
        var second = store.Regenerate()!;
        Assert.NotEqual(first, second);
        Assert.False(store.Matches(first));
        Assert.True(store.Matches(second));
        Assert.Equal(second, new ToastTokenStore(Paths).Peek());
    }

    [Fact]
    public void Wrong_empty_and_huge_tokens_never_match()
    {
        var store = new ToastTokenStore(Paths);
        Assert.False(store.Matches("anything"));
        var t = store.GetOrCreate()!;
        Assert.False(store.Matches(null));
        Assert.False(store.Matches(""));
        Assert.False(store.Matches(t + "x"));
        Assert.False(store.Matches(t[..^1]));
        Assert.False(store.Matches(new string('a', 5000)));
    }

    [Fact]
    public void A_broken_token_file_is_no_token()
    {
        Directory.CreateDirectory(Paths.Directory);
        File.WriteAllText(Paths.TokenFile, "short");
        Assert.Null(new ToastTokenStore(Paths).Peek());
    }

    private static (IHeaderDictionary, IQueryCollection) Req(Action<IHeaderDictionary>? headers = null, string query = "")
    {
        var ctx = new DefaultHttpContext();
        headers?.Invoke(ctx.Request.Headers);
        ctx.Request.QueryString = new QueryString(query);
        return (ctx.Request.Headers, ctx.Request.Query);
    }

    [Fact]
    public void All_four_ways_of_sending_the_token_are_accepted()
    {
        var store = new ToastTokenStore(Paths);
        var t = store.GetOrCreate()!;
        var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes("radarr:" + t));
        foreach (var (h, q) in new[]
        {
            Req(h => h.Authorization = "Bearer " + t),
            Req(h => h.Authorization = "bearer " + t),
            Req(h => h["X-Couchbox-Token"] = t),
            Req(h => h.Authorization = "Basic " + basic),
            Req(null, "?token=" + t),
        })
        {
            Assert.True(ToastAuth.IsAuthorized(store, h, q));
        }
    }

    [Fact]
    public void Basic_works_with_any_username_or_none()
    {
        var store = new ToastTokenStore(Paths);
        var t = store.GetOrCreate()!;
        var (h, q) = Req(h => h.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + t)));
        Assert.True(ToastAuth.IsAuthorized(store, h, q));
        var (h2, q2) = Req(h => h.Authorization = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("someone:wrong")));
        Assert.False(ToastAuth.IsAuthorized(store, h2, q2));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Bearer ")]
    [InlineData("Bearer nope")]
    [InlineData("Basic !!!notbase64")]
    [InlineData("Digest abc")]
    public void Missing_or_wrong_credentials_are_refused(string authorization)
    {
        var store = new ToastTokenStore(Paths);
        store.GetOrCreate();
        var (h, q) = Req(h => h.Authorization = authorization, "?token=wrong");
        Assert.False(ToastAuth.IsAuthorized(store, h, q));
    }

    [Fact]
    public void The_rate_limiter_counts_per_address_over_a_sliding_window()
    {
        var clock = new PinClock(DateTimeOffset.UnixEpoch);
        var limiter = new ToastRateLimiter(3, TimeSpan.FromMinutes(1), clock);
        Assert.True(limiter.Allow("a"));
        Assert.True(limiter.Allow("a"));
        Assert.True(limiter.Allow("a"));
        Assert.False(limiter.Allow("a"));
        Assert.True(limiter.Allow("b"));
        clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True(limiter.Allow("a"));
        Assert.False(limiter.IsOver("a"));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.5.5", true)]
    [InlineData("192.168.1.26", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd12::1", true)]
    [InlineData("::ffff:192.168.1.5", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.64.1.1", false)]
    [InlineData("100.100.100.100", false)]
    [InlineData("fd7a:115c:a1e0::1", false)]
    [InlineData("2001:4860:4860::8888", false)]
    [InlineData("::ffff:8.8.8.8", false)]
    public void Only_home_network_addresses_pass_the_door_check(string address, bool home)
    {
        Assert.Equal(home, PrivateAddress.IsPrivate(IPAddress.Parse(address)));
    }

    [Fact]
    public void Nobody_is_not_home()
    {
        Assert.False(PrivateAddress.IsPrivate(null));
    }
}

public class ToastDoorTests
{
    private static async Task<ToastDoorFixture> OnAsync()
    {
        var f = new ToastDoorFixture();
        Assert.Null(await f.Controller.UpdateAsync(s => s with { Enabled = true }));
        return f;
    }

    [Fact]
    public async Task The_port_is_closed_until_notifications_are_turned_on_and_closes_again()
    {
        using var f = new ToastDoorFixture();
        Assert.False(await f.CanConnectAsync());
        Assert.False(File.Exists(f.Paths.TokenFile));
        Assert.False(File.Exists(f.Paths.SettingsFile));
        await f.Controller.UpdateAsync(s => s with { Enabled = true });
        Assert.True(await f.CanConnectAsync());
        Assert.True(File.Exists(f.Paths.TokenFile));
        await f.Controller.UpdateAsync(s => s with { Enabled = false });
        Assert.False(await f.CanConnectAsync());
        Assert.False(f.Controller.IsListening);
    }

    [Fact]
    public async Task A_box_that_was_left_on_opens_its_port_at_startup()
    {
        using var f = new ToastDoorFixture();
        await f.Controller.UpdateAsync(s => s with { Enabled = true, Corner = ToastCorner.BottomLeft });
        await f.Controller.ShutdownAsync();
        Assert.False(await f.CanConnectAsync());
        var again = new ToastController(new ToastSettingsStore(f.Paths), f.Tokens, f.Service, new ToastDoor(f.Service, f.Tokens), f.Port);
        await again.StartupAsync();
        Assert.True(await f.CanConnectAsync());
        Assert.Equal(ToastCorner.BottomLeft, again.Settings.Corner);
        await again.ShutdownAsync();
    }

    [Fact]
    public async Task No_token_wrong_token_and_every_good_way()
    {
        using var f = await OnAsync();
        var json = """{"title":"Hi","message":"There"}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.PostAsync("/api/v1/toast", json)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.PostAsync("/api/v1/toast", json, r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "wrong"))).StatusCode);
        var n = 0;
        Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/toast", json.Replace("Hi", "Hi" + n++), r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", f.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/toast", json.Replace("Hi", "Hi" + n++), r => r.Headers.Add("X-Couchbox-Token", f.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/toast", json.Replace("Hi", "Hi" + n++), r => r.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("any:" + f.Token))))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/toast?token=" + f.Token, json.Replace("Hi", "Hi" + n++))).StatusCode);
        Assert.True(f.Service.History.Count >= 4);
    }

    [Fact]
    public async Task Regenerating_the_token_cuts_off_the_old_one()
    {
        using var f = await OnAsync();
        var old = f.Token;
        f.Controller.Regenerate();
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.PostAsync("/api/v1/toast", """{"message":"x"}""", r => r.Headers.Add("X-Couchbox-Token", old))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/toast", """{"message":"x"}""", r => r.Headers.Add("X-Couchbox-Token", f.Token))).StatusCode);
    }

    [Fact]
    public async Task The_generic_route_answers_why_it_did_or_did_not_show()
    {
        using var f = await OnAsync();
        void Auth(HttpRequestMessage r) => r.Headers.Add("X-Couchbox-Token", f.Token);
        var ok = await f.PostAsync("/api/v1/toast", """{"title":"Front door","message":"Someone is at the door","source":"homeassistant","key":"d1"}""", Auth);
        var body = await ok.Content.ReadAsStringAsync();
        Assert.Contains("\"shown\":true", body);
        Assert.Contains("Someone is at the door", f.Screen.Last!.Message);
        var dup = await f.PostAsync("/api/v1/toast", """{"title":"Front door","message":"Someone is at the door","source":"homeassistant","key":"d1"}""", Auth);
        Assert.Contains("\"reason\":\"duplicate\"", await dup.Content.ReadAsStringAsync());
        f.Pause.Current = PauseKind.Plex;
        var held = await f.PostAsync("/api/v1/toast", """{"message":"later"}""", Auth);
        Assert.Contains("\"status\":\"held\"", await held.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Bad_input_gets_the_right_status()
    {
        using var f = await OnAsync();
        void Auth(HttpRequestMessage r) => r.Headers.Add("X-Couchbox-Token", f.Token);
        Assert.Equal(HttpStatusCode.BadRequest, (await f.PostAsync("/api/v1/toast", "{nope", Auth)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await f.PostAsync("/api/v1/toast", "{}", Auth)).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await f.PostAsync("/api/v1/toast", "<x/>", Auth, "application/xml")).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await f.PostAsync("/api/v1/toast", "{\"message\":\"" + new string('a', 70 * 1024) + "\"}", Auth)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Http.SendAsync(WithToken(f, HttpMethod.Get, "/nothing"))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await f.Http.SendAsync(WithToken(f, HttpMethod.Get, "/api/v1/toast"))).StatusCode);
    }

    private static HttpRequestMessage WithToken(ToastDoorFixture f, HttpMethod method, string path)
    {
        var r = new HttpRequestMessage(method, f.Url(path));
        r.Headers.Add("X-Couchbox-Token", f.Token);
        return r;
    }

    [Fact]
    public async Task Health_needs_the_token_too()
    {
        using var f = await OnAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.Http.GetAsync(f.Url("/api/v1/health"))).StatusCode);
        var r = await f.Http.SendAsync(WithToken(f, HttpMethod.Get, "/api/v1/health"));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("\"enabled\":true", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Arr_webhooks_are_detected_by_their_fields_on_every_address()
    {
        using var f = await OnAsync();
        void Auth(HttpRequestMessage r) => r.Headers.Add("X-Couchbox-Token", f.Token);
        // The Test button: 200 and "X can reach Couchbox".
        var test = await f.PostAsync("/api/v1/webhook/arr", """{"eventType":"Test","movie":{"title":"Test"}}""", Auth);
        Assert.Equal(HttpStatusCode.OK, test.StatusCode);
        Assert.Equal("Radarr can reach Couchbox", f.Screen.Last!.Message);
        // Real events are merged for a moment: look at the log.
        Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/webhook/radarr", ArrPayloadTests.RadarrImport, Auth)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/webhook/sonarr?x=1", ArrPayloadTests.SonarrOne, Auth)).StatusCode);
        Assert.Contains(f.Service.History, h => h.Message == "New Movie: Alien (1979)" && h.Status == ToastStatus.Shown);
        Assert.Contains(f.Service.History, h => h.Message.StartsWith("New Episode: Severance", StringComparison.Ordinal));
        // Noise: acknowledged, nothing logged.
        var before = f.Service.History.Count;
        var health = await f.PostAsync("/api/v1/webhook/arr", """{"eventType":"Health","level":"warning","message":"x"}""", Auth);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("ignored", await health.Content.ReadAsStringAsync());
        Assert.Equal(before, f.Service.History.Count);
        // Even a Test with nothing in it is acknowledged.
        Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/webhook/arr", """{"eventType":"Test"}""", Auth)).StatusCode);
    }

    [Fact]
    public async Task Wrong_tokens_lock_an_address_out_for_a_minute_and_requests_are_rate_limited()
    {
        using var f = await OnAsync();
        for (var i = 0; i < ToastDoor.WrongTokensPerMinute; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await f.PostAsync("/api/v1/toast", """{"message":"x"}""", r => r.Headers.Add("X-Couchbox-Token", "wrong" + i))).StatusCode);
        }

        var locked = await f.PostAsync("/api/v1/toast", """{"message":"x"}""", r => r.Headers.Add("X-Couchbox-Token", f.Token));
        Assert.Equal((HttpStatusCode)429, locked.StatusCode);
        Assert.True(locked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task More_than_sixty_requests_a_minute_get_429()
    {
        using var f = await OnAsync();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < ToastDoor.RequestsPerMinute + 5; i++)
        {
            codes.Add((await f.PostAsync("/api/v1/toast", "{\"message\":\"m" + i + "\"}", r => r.Headers.Add("X-Couchbox-Token", f.Token))).StatusCode);
        }

        Assert.Equal(ToastDoor.RequestsPerMinute, codes.Count(c => c == HttpStatusCode.OK));
        Assert.Equal(5, codes.Count(c => c == (HttpStatusCode)429));
        Assert.True(f.Service.Waiting <= ToastService.QueueMax);
    }

    [Fact]
    public async Task A_burst_of_50_webhooks_over_the_wire_is_one_summary_card()
    {
        using var f = await OnAsync();
        for (var i = 0; i < 50; i++)
        {
            var body = ArrPayloadTests.SonarrOne.Replace("\"id\":101", "\"id\":" + (500 + i)).Replace("\"episodeNumber\":5", "\"episodeNumber\":" + i);
            Assert.Equal(HttpStatusCode.OK, (await f.PostAsync("/api/v1/webhook/arr", body, r => r.Headers.Add("X-Couchbox-Token", f.Token))).StatusCode);
        }

        await Task.Delay(TimeSpan.FromSeconds(3.2));
        f.Service.Pump();
        var card = Assert.Single(f.Screen.Shown);
        Assert.Equal("50 new episodes added", card.Message);
    }

    [Fact]
    public async Task While_off_a_post_to_the_service_is_not_shown()
    {
        using var f = new ToastDoorFixture();
        Assert.Equal("off", f.Service.Post(new ToastRequest("a", "b")).Reason);
        Assert.Empty(f.Screen.Shown);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task An_in_process_app_posts_through_the_sink_and_follows_its_switch()
    {
        using var f = await OnAsync();
        IToastSink sink = f.Service;
        Assert.True(sink.Post(new ToastRequest("Weather", "Rain soon", ToastSource.App, AppId: "weather")).Shown);
        await f.Controller.UpdateAsync(s => s with { Apps = false });
        Assert.Equal("source-off", sink.Post(new ToastRequest("Weather", "Snow soon", ToastSource.App, AppId: "weather")).Reason);
    }
}
