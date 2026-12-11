using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Share;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A clock whose "now" the test sets (timestamps stay real).</summary>
public sealed class ListClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

    public override TimeZoneInfo LocalTimeZone => Zone;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>0.6.13: updates come from a small update list file, not GitHub's rate-limited API.</summary>
public sealed class UpdateListTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couchbox-list-" + Guid.NewGuid().ToString("N"));
    private readonly UpdatePaths _paths;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ListClock _clock = new(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));

    private const string Host = "https://dl.test";
    private static readonly string DefaultUrl = UpdateList.DefaultUrls[0];

    public UpdateListTests()
    {
        Directory.CreateDirectory(_dir);
        _paths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir, "version"),
            OsRelease = Path.Combine(_dir, "os-release"),
            StateDir = Path.Combine(_dir, "state"),
            StatusDir = Path.Combine(_dir, "status"),
            RunDir = Path.Combine(_dir, "run"),
            KeysDir = Path.Combine(_dir, "keys"),
        };
        File.WriteAllText(_paths.VersionFile, "0.2.0\n");
    }

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_dir, true);
    }

    // ---- builders ----

    private static string Hex(char c) => new(c, 64);

    private static string Entry(string version, bool prerelease = false, string? extra = null, string? sumsUrl = null) => $$$"""
        {"version":"{{{version}}}","tag":"v{{{version}}}","prerelease":{{{(prerelease ? "true" : "false")}}},"channel":"{{{(prerelease ? "prerelease" : "stable")}}}",
         "published":"2026-12-01T00:00:00Z",
         "sums":{"url":"{{{sumsUrl ?? $"{Host}/v{version}/SHA256SUMS.txt"}}}","sha256":"{{{Hex('a')}}}"},
         "targets":{
           "pc":{"name":"couchbox-{{{version}}}-pc-update.ext4.xz","url":"{{{Host}}}/v{{{version}}}/pc","size":1000,"sha256":"{{{Hex('b')}}}"},
           "pi4":{"name":"couchbox-{{{version}}}-pi4-update.ext4.xz","url":"{{{Host}}}/v{{{version}}}/pi4","size":1000,"sha256":"{{{Hex('c')}}}"},
           "pi5":{"name":"couchbox-{{{version}}}-pi5-update.ext4.xz","url":"{{{Host}}}/v{{{version}}}/pi5","size":1000,"sha256":"{{{Hex('d')}}}"}}
           {{{extra}}} }
        """;

    private static string ListJson(long serial, params string[] entries) =>
        $$"""{"format":"couchbox-updates/1","serial":{{serial}},"generated":"2026-12-06T00:00:00Z","releases":[{{string.Join(",", entries)}}]}""";

    private static byte[] B(string text) => Encoding.UTF8.GetBytes(text);

    private TrustedKeys InstallKey()
    {
        Directory.CreateDirectory(_paths.KeysDir);
        var spki = _key.ExportSubjectPublicKeyInfo();
        File.WriteAllText(Path.Combine(_paths.KeysDir, TrustedKeys.KeyId(spki) + ".pub.pem"), _key.ExportSubjectPublicKeyInfoPem());
        return TrustedKeys.Load(_paths.KeysDir);
    }

    private string Envelope(string list, string prefix = UpdateList.Format, string? keyId = null)
    {
        var bytes = B(list);
        var message = Encoding.ASCII.GetBytes(prefix + "\n").Concat(bytes).ToArray();
        var signature = _key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var id = keyId ?? TrustedKeys.KeyId(_key.ExportSubjectPublicKeyInfo());
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["format"] = UpdateList.SignedFormat,
            ["keyId"] = id,
            ["list"] = Convert.ToBase64String(bytes),
            ["signature"] = Convert.ToBase64String(signature),
        });
    }

    private sealed class Router(Func<Uri, HttpResponseMessage> route) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        public IEnumerable<Uri> Api => Requests.Where(u => u.Host == "api.github.com");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(route(request.RequestUri!));
        }
    }

    private static HttpResponseMessage Text(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body) };

    private const string ApiBody = """
        [{ "tag_name": "v0.2.1", "draft": false, "prerelease": false, "assets": [
          { "name": "couchbox-0.2.1-pc-update.ext4.xz", "browser_download_url": "https://example.test/a" },
          { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.test/s" } ] }]
        """;

    private static HttpResponseMessage ApiRateLimited() =>
        new(HttpStatusCode.Forbidden)
        {
            Headers = { { "X-RateLimit-Remaining", "0" } },
            Content = new StringContent("{}"),
        };

    private FeedClient Client(Router router, List<string> log, string? listCache = "", string? apiCache = null) =>
        new(_paths, router, apiCache, _clock, log.Add, listCache == "" ? Path.Combine(_dir, "list-cache.json") : listCache);

    private static Router ListHost(string body) =>
        new(u => u.Host == "api.github.com" ? Text(ApiBody) : Text(body));

    // ---- parse ----

    [Fact]
    public void A_valid_list_is_read_with_its_pins()
    {
        var check = UpdateList.Read(B(ListJson(1765000000, Entry("0.2.1"), Entry("0.2.2", prerelease: true))), TrustedKeys.None);

        Assert.True(check.Ok);
        var list = check.List!;
        Assert.Equal(1765000000, list.Serial);
        Assert.Equal(2, list.Releases.Count);
        Assert.False(list.Signed);
        var first = list.Releases[0];
        Assert.Equal("0.2.1", first.Version.ToString());
        Assert.Equal(Hex('a'), first.SumsSha256);
        Assert.Equal(3, first.Targets.Count);
        Assert.Equal(new ListTarget("couchbox-0.2.1-pi4-update.ext4.xz", $"{Host}/v0.2.1/pi4", 1000, Hex('c')), first.Targets["pi4"]);
        Assert.True(list.Releases[1].Prerelease);
    }

    [Fact]
    public void Bad_entries_are_dropped_and_the_rest_stands()
    {
        var bad = new[]
        {
            Entry("0.2.1").Replace("\"version\":\"0.2.1\"", "\"version\":\"0.2\""),
            Entry("0.2.3", sumsUrl: "http://dl.test/SHA256SUMS.txt"),
            Entry("0.2.4").Replace("\"sums\"", "\"nosums\""),
            Entry("0.2.5").Replace(Hex('a'), "xyz"),
            Entry("0.2.6").Replace("\"prerelease\":false", "\"prerelease\":\"no\""),
            Entry("0.2.7").Replace("\"tag\":\"v0.2.7\"", "\"tag\":\"v0.2.8\""),
            "\"just a string\"",
        };
        var check = UpdateList.Read(B(ListJson(5, [.. bad, Entry("0.3.0")])), TrustedKeys.None);

        Assert.True(check.Ok);
        Assert.Equal(["0.3.0"], check.List!.Releases.Select(r => r.Version.ToString()));
    }

    [Fact]
    public void A_bad_target_is_dropped_but_its_release_stays()
    {
        var entry = Entry("0.3.0").Replace(Hex('c'), "nothex").Replace("\"size\":1000,\"sha256\":\"" + Hex('d'), "\"size\":-4,\"sha256\":\"" + Hex('d'));
        var list = UpdateList.Read(B(ListJson(5, entry)), TrustedKeys.None).List!;

        Assert.Equal(["pc"], list.Releases.Single().Targets.Keys);
    }

    [Fact]
    public void Unknown_fields_are_ignored_and_wrong_types_for_known_ones_are_not()
    {
        var extra = ",\"future\":{\"x\":[1,2]}";
        var json = ListJson(9, Entry("0.2.1", extra: extra)).Replace("\"serial\"", "\"newthing\":true,\"serial\"");

        Assert.Single(UpdateList.Read(B(json), TrustedKeys.None).List!.Releases);
        Assert.False(UpdateList.Read(B(json.Replace("\"serial\":9", "\"serial\":\"9\"")), TrustedKeys.None).Ok);
        Assert.False(UpdateList.Read(B(json.Replace("\"releases\":[", "\"releases\":{\"a\":[")), TrustedKeys.None).Ok);
        Assert.False(UpdateList.Read(B(json.Replace("couchbox-updates/1", "couchbox-updates/2")), TrustedKeys.None).Ok);
    }

    [Fact]
    public void Http_is_rejected_unless_the_override_allows_it()
    {
        var entry = Entry("0.2.1").Replace("https://", "http://");

        Assert.Empty(UpdateList.Read(B(ListJson(1, entry)), TrustedKeys.None).List!.Releases);
        Assert.Single(UpdateList.Read(B(ListJson(1, entry)), TrustedKeys.None, allowHttp: true).List!.Releases);
    }

    [Fact]
    public void An_oversize_or_empty_list_is_rejected()
    {
        var big = ListJson(1) + new string(' ', UpdateList.MaxBytes);

        Assert.Equal("wrong size", UpdateList.Read(B(big), TrustedKeys.None).Reason);
        Assert.False(UpdateList.Read([], TrustedKeys.None).Ok);
        Assert.False(UpdateList.Read(B("not json"), TrustedKeys.None).Ok);
    }

    [Fact]
    public void Prereleases_stay_and_non_semver_versions_are_not_there()
    {
        var json = ListJson(1, Entry("0.2.1", prerelease: true), Entry("0.2.2").Replace("\"version\":\"0.2.2\"", "\"version\":\"0.2.2-rc1\"").Replace("\"tag\":\"v0.2.2\"", "\"tag\":\"v0.2.2-rc1\""));

        var releases = UpdateList.Read(B(json), TrustedKeys.None).List!.ToReleases();

        Assert.Equal(["0.2.1"], releases.Select(r => r.Version.ToString()));
        Assert.True(releases[0].Prerelease);
    }

    // ---- signed envelope ----

    [Fact]
    public void A_signed_envelope_with_a_trusted_key_is_accepted()
    {
        var keys = InstallKey();
        var check = UpdateList.Read(B(Envelope(ListJson(3, Entry("0.2.1")))), keys);

        Assert.True(check.Ok);
        Assert.True(check.List!.Signed);
        Assert.Equal(3, check.List.Serial);
    }

    [Fact]
    public void Tampered_list_bytes_are_rejected()
    {
        var keys = InstallKey();
        using var doc = JsonDocument.Parse(Envelope(ListJson(3, Entry("0.2.1"))));
        var changed = Convert.ToBase64String(B(ListJson(4, Entry("0.2.1"))));
        var json = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["format"] = UpdateList.SignedFormat,
            ["keyId"] = doc.RootElement.GetProperty("keyId").GetString()!,
            ["list"] = changed,
            ["signature"] = doc.RootElement.GetProperty("signature").GetString()!,
        });

        Assert.Equal("bad signature", UpdateList.Read(B(json), keys).Reason);
    }

    [Fact]
    public void An_unknown_key_is_rejected()
    {
        var keys = InstallKey();
        var check = UpdateList.Read(B(Envelope(ListJson(3, Entry("0.2.1")), keyId: "0123456789abcdef")), keys);

        Assert.Equal("unknown key", check.Reason);
        Assert.False(UpdateList.Read(B(Envelope(ListJson(3, Entry("0.2.1")))), TrustedKeys.None).Ok);
    }

    [Fact]
    public void A_store_feed_style_signature_is_rejected()
    {
        var keys = InstallKey();
        var check = UpdateList.Read(B(Envelope(ListJson(3, Entry("0.2.1")), prefix: FeedEnvelope.Format)), keys);

        Assert.Equal("bad signature", check.Reason);
    }

    [Fact]
    public void An_unsigned_list_is_accepted_while_signatures_are_not_required()
    {
        Assert.False(UpdateList.RequireSignature);
        Assert.True(UpdateList.Read(B(ListJson(1, Entry("0.2.1"))), TrustedKeys.None).Ok);
        Assert.Equal("not signed", UpdateList.Read(B(ListJson(1, Entry("0.2.1"))), TrustedKeys.None, requireSignature: true).Reason);
    }

    [Fact]
    public async Task A_badly_signed_fetch_is_rejected_and_the_saved_list_is_used()
    {
        InstallKey();
        var log = new List<string>();
        var good = Envelope(ListJson(10, Entry("0.2.1")));
        var serving = good;
        var router = new Router(_ => Text(serving));
        var client = Client(router, log);
        Assert.NotNull((await client.FindDetailedAsync(null, CancellationToken.None)).Offer);

        serving = good.Replace("\"signature\":\"", "\"signature\":\"AAAA");
        var result = await client.FindDetailedAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", result.Offer!.Version.ToString());
        Assert.NotNull(result.SavedListAt);
        Assert.Contains(log, l => l.StartsWith("couchbox-update: list rejected from "));
        Assert.Empty(router.Api);
    }

    // ---- box order ----

    [Fact]
    public async Task A_good_list_answers_and_the_api_is_never_asked()
    {
        var log = new List<string>();
        var router = ListHost(ListJson(100, Entry("0.2.1"), Entry("0.1.0")));
        var client = Client(router, log);

        var result = await client.FindDetailedAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", result.Offer!.Version.ToString());
        Assert.Null(result.SavedListAt);
        Assert.Equal($"{Host}/v0.2.1/pc", result.Offer.PayloadUrl);
        Assert.Equal(Hex('b'), result.Offer.PayloadSha256);
        Assert.Equal(1000, result.Offer.PayloadSize);
        Assert.Equal(Hex('a'), result.Offer.SumsSha256);
        Assert.Equal([new Uri(DefaultUrl)], router.Requests);
        Assert.Empty(router.Api);
        Assert.Equal($"couchbox-update: list 200 from {DefaultUrl} (serial 100, 2 releases)", log.Single());
        Assert.True(File.Exists(Path.Combine(_dir, "list-cache.json")));
    }

    [Fact]
    public async Task An_up_to_date_list_says_so_without_the_api()
    {
        var router = ListHost(ListJson(100, Entry("0.2.0")));
        var result = await Client(router, []).FindDetailedAsync(null, CancellationToken.None);

        Assert.Null(result.Offer);
        Assert.Null(result.SavedListAt);
        Assert.Empty(router.Api);
    }

    [Fact]
    public async Task The_skip_set_and_the_target_still_apply()
    {
        var router = ListHost(ListJson(100, Entry("0.2.2"), Entry("0.2.1")));
        var client = Client(router, []);
        SemVer.TryParse("0.2.2", out var skipped);

        var offer = await client.FindAsync(new HashSet<SemVer> { skipped }, CancellationToken.None);

        Assert.Equal("0.2.1", offer!.Version.ToString());
    }

    public static TheoryData<string> BadAnswers => new()
    {
        "404",
        "garbage",
        "timeout",
        "throw",
    };

    [Theory]
    [MemberData(nameof(BadAnswers))]
    public async Task When_every_list_url_fails_the_saved_list_is_used_and_flagged(string how)
    {
        var log = new List<string>();
        var mode = "ok";
        var router = new Router(u =>
        {
            if (u.Host == "api.github.com")
            {
                return ApiRateLimited();
            }

            return mode switch
            {
                "ok" => Text(ListJson(100, Entry("0.2.1"))),
                "404" => Text("nope", HttpStatusCode.NotFound),
                "garbage" => Text("<html>not json</html>"),
                "timeout" => throw new TaskCanceledException("slow"),
                _ => throw new HttpRequestException("no route"),
            };
        });
        var client = Client(router, log);
        _clock.Now = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        await client.FindDetailedAsync(null, CancellationToken.None);

        mode = how;
        _clock.Now = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
        var result = await client.FindDetailedAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", result.Offer!.Version.ToString());
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero), result.SavedListAt);
        Assert.Contains(log, l => l.StartsWith($"couchbox-update: list failed from {DefaultUrl}: ") || l.StartsWith($"couchbox-update: list rejected from {DefaultUrl}: "));
        Assert.Contains("couchbox-update: using saved list (serial 100, saved 2026-12-06T09:00:00Z)", log);
        Assert.Empty(router.Api);
    }

    [Fact]
    public async Task With_no_saved_list_the_api_is_the_last_resort_and_logs_it()
    {
        var log = new List<string>();
        var router = new Router(u => u.Host == "api.github.com" ? Text(ApiBody) : Text("nope", HttpStatusCode.NotFound));

        var result = await Client(router, log).FindDetailedAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", result.Offer!.Version.ToString());
        Assert.Null(result.SavedListAt);
        Assert.Single(router.Api);
        Assert.Null(result.Offer.PayloadSha256);
        Assert.Contains("couchbox-update: falling back to GitHub API", log);
    }

    [Fact]
    public async Task A_rate_limited_api_with_no_list_and_no_cache_is_still_the_rate_limit()
    {
        var router = new Router(u => u.Host == "api.github.com" ? ApiRateLimited() : Text("nope", HttpStatusCode.NotFound));

        var e = await Assert.ThrowsAsync<FeedRateLimitedException>(
            () => Client(router, []).FindAsync(null, CancellationToken.None));

        Assert.Equal(60, e.RetryMinutes);
    }

    [Fact]
    public async Task A_list_with_a_lower_serial_than_the_saved_one_loses_to_it()
    {
        var log = new List<string>();
        var serving = ListJson(200, Entry("0.2.1"));
        var client = Client(new Router(_ => Text(serving)), log);
        await client.FindDetailedAsync(null, CancellationToken.None);

        serving = ListJson(150, Entry("0.2.5"));
        var result = await client.FindDetailedAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", result.Offer!.Version.ToString());
        Assert.Null(result.SavedListAt); // the box did reach the list; nothing to apologise for
        Assert.Contains(log, l => l.Contains("older than the saved 200"));

        serving = ListJson(200, Entry("0.2.6")); // equal serial: the fetched one is current
        Assert.Equal("0.2.6", (await client.FindAsync(null, CancellationToken.None))!.Version.ToString());
    }

    [Fact]
    public async Task The_second_list_url_is_used_when_the_first_fails()
    {
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "ListUrl=http://one.test/u.json\nListUrl=http://two.test/u.json\n");
        var router = new Router(u => u.Host == "one.test" ? Text("x", HttpStatusCode.ServiceUnavailable) : Text(ListJson(7, Entry("0.2.1").Replace("https://", "http://"))));

        var offer = await Client(router, []).FindAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", offer!.Version.ToString());
        Assert.Equal(["one.test", "two.test"], router.Requests.Select(u => u.Host));
    }

    [Fact]
    public async Task A_feed_url_alone_skips_the_list_and_behaves_like_0_6_12()
    {
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "FeedUrl=http://feed.test/releases.json\n");
        var router = new Router(_ => Text(ApiBody.Replace("https://example.test", "http://example.test")));
        var client = Client(router, []);

        var offer = await client.FindAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", offer!.Version.ToString());
        Assert.Equal([new Uri("http://feed.test/releases.json")], router.Requests);
        Assert.True(client.AllowHttp);
        Assert.False(File.Exists(Path.Combine(_dir, "list-cache.json")));
    }

    [Fact]
    public async Task A_list_url_replaces_the_built_in_ones_and_allows_http()
    {
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "ListUrl=http://lists.test/updates.json\n");
        var router = new Router(u => u.Host == "lists.test" ? Text(ListJson(7, Entry("0.2.1").Replace("https://", "http://"))) : Text("no", HttpStatusCode.NotFound));
        var client = Client(router, []);

        var offer = await client.FindAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", offer!.Version.ToString());
        Assert.Equal([new Uri("http://lists.test/updates.json")], router.Requests);
        Assert.True(client.AllowHttp);
    }

    [Fact]
    public async Task A_list_url_and_a_feed_url_together_try_the_list_first_then_that_feed()
    {
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "ListUrl=http://lists.test/u.json\nFeedUrl=http://feed.test/r.json\n");
        var router = new Router(u => u.Host == "feed.test" ? Text(ApiBody.Replace("https://", "http://")) : Text("no", HttpStatusCode.NotFound));

        await Client(router, []).FindAsync(null, CancellationToken.None);

        Assert.Equal(["lists.test", "feed.test"], router.Requests.Select(u => u.Host));
    }

    [Fact]
    public void Update_conf_reads_list_urls_and_ignores_bad_ones()
    {
        var conf = UpdateConf.Parse("ListUrl=https://a.test/u.json\nListUrl=ftp://b.test/x\nListUrl=nonsense\nListUrl=http://c.test/u.json\nFeedUrl=https://f.test/\n");

        Assert.Equal(["https://a.test/u.json", "http://c.test/u.json"], conf.ListUrls);
        Assert.Equal("https://f.test/", conf.FeedUrl);
        Assert.Empty(UpdateConf.Parse("HealthTimeoutSec=5").ListUrls!);
    }

    [Fact]
    public async Task A_corrupt_saved_list_is_no_saved_list()
    {
        var cache = Path.Combine(_dir, "list-cache.json");
        File.WriteAllText(cache, "{ \"body\": \"!!!not base64\" }");
        var router = new Router(u => u.Host == "api.github.com" ? Text(ApiBody) : Text("nope", HttpStatusCode.NotFound));

        var result = await Client(router, [], cache).FindDetailedAsync(null, CancellationToken.None);

        Assert.Null(result.SavedListAt);
        Assert.Single(router.Api);
    }

    // ---- the root updater ----

    [Fact]
    public void The_root_and_the_launcher_keep_their_saved_lists_apart()
    {
        var root = UpdaterCli.CreateFeed(_paths);

        Assert.Equal(Path.Combine(_paths.StateDir, "update-list-cache.json"), root.ListCachePath);
        Assert.DoesNotContain(_paths.RunDir, root.ListCachePath);
        Assert.Equal("/var/lib/couchbox/update/update-list-cache.json", new UpdatePaths().RootListCacheFile);
        Assert.Null(root.RootListPath);
        Assert.Equal(Path.Combine(_paths.RunDir, "update-list-cache.json"), _paths.LauncherListCacheFile);
        var program = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Program.cs"));
        Assert.Contains("listCachePath: updatePaths.LauncherListCacheFile, rootListPath: updatePaths.RootListCacheFile", program);
    }

    [Fact]
    public async Task The_root_updater_never_reads_the_launchers_saved_list()
    {
        // The launcher (couch-writable run dir) saved a list offering 0.9.0; the root feed must not see it.
        var launcher = new FeedClient(_paths, ListHost(ListJson(500, Entry("0.9.0"))), null, _clock, _ => { }, _paths.LauncherListCacheFile);
        Assert.Equal("0.9.0", (await launcher.FindAsync(null, CancellationToken.None))!.Version.ToString());
        Assert.True(File.Exists(_paths.LauncherListCacheFile));

        var down = new Router(u => u.Host == "api.github.com" ? ApiRateLimited() : Text("no", HttpStatusCode.NotFound));
        var root = UpdaterCli.CreateFeed(_paths, down);

        await Assert.ThrowsAsync<FeedRateLimitedException>(() => root.FindAsync(null, CancellationToken.None));
    }

    [Fact]
    public async Task Update_now_proceeds_from_the_root_saved_list_while_the_list_host_is_down_and_the_api_is_rate_limited()
    {
        // An earlier root check saved the list.
        var earlier = UpdaterCli.CreateFeed(_paths, ListHost(ListJson(300, Entry("0.2.1"))));
        _clock.Now = new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero);
        await new FeedClient(_paths, ListHost(ListJson(300, Entry("0.2.1"))), null, _clock, _ => { }, _paths.RootListCacheFile)
            .FindAsync(null, CancellationToken.None);
        Assert.True(File.Exists(_paths.RootListCacheFile));
        _ = earlier;

        var down = new Router(u => u.Host == "api.github.com" ? ApiRateLimited() : throw new HttpRequestException("host down"));
        var installed = new List<UpdateOffer>();
        var rebooted = false;
        var seams = new UpdaterCli.UpdaterSeams
        {
            Feed = new FeedClient(_paths, down, _paths.RootFeedCacheFile, _clock, _ => { }, _paths.RootListCacheFile),
            Install = (offer, _, beforeActivate, _) =>
            {
                installed.Add(offer);
                beforeActivate("b");
                return Task.FromResult("b");
            },
            Reboot = () =>
            {
                rebooted = true;
                return Task.CompletedTask;
            },
        };

        var code = await UpdaterCli.RunAsync(["now"], _paths, new ShareContext { Update = _paths }, null, seams);

        Assert.Equal(0, code);
        Assert.Equal("0.2.1", installed.Single().Version.ToString());
        Assert.Equal(Hex('b'), installed.Single().PayloadSha256);
        Assert.True(rebooted);
        Assert.Empty(down.Api);
        Assert.Equal(StatusFile.Restarting, StatusFile.Read(_paths.StatusFile)!.State);
    }

    [Fact]
    public async Task Update_now_up_to_date_from_the_saved_list_writes_the_saved_date_to_status_json()
    {
        await new FeedClient(_paths, ListHost(ListJson(300, Entry("0.2.0"))), null, _clock, _ => { }, _paths.RootListCacheFile)
            .FindAsync(null, CancellationToken.None);
        var down = new Router(_ => throw new HttpRequestException("down"));
        var seams = new UpdaterCli.UpdaterSeams
        {
            Feed = new FeedClient(_paths, down, null, _clock, _ => { }, _paths.RootListCacheFile),
        };

        var code = await UpdaterCli.RunAsync(["now"], _paths, new ShareContext { Update = _paths }, null, seams);

        Assert.Equal(0, code);
        var status = StatusFile.Read(_paths.StatusFile)!;
        Assert.Equal(StatusFile.UpToDate, status.State);
        Assert.Equal(_clock.Now.ToUnixTimeSeconds(), status.SavedListAt);
        Assert.Equal("Up to date. Couldn't reach the update list, so this uses the one saved on Dec 6.", StatusText.Message(status.ToStatus(), TimeZoneInfo.Utc));
    }

    // ---- the saved list survives a reboot (0.6.13) ----

    private FeedClient Launcher(Router router, List<string> log, Func<string, bool>? trusted = null) =>
        new(_paths, router, null, _clock, log.Add, _paths.LauncherListCacheFile, _paths.RootListCacheFile, trusted ?? (_ => true));

    private async Task SaveRootListAsync(long serial, string version)
    {
        await new FeedClient(_paths, ListHost(ListJson(serial, Entry(version))), null, _clock, _ => { }, _paths.RootListCacheFile)
            .FindAsync(null, CancellationToken.None);
    }

    private Router Down() => new(u => u.Host == "api.github.com" ? ApiRateLimited() : throw new HttpRequestException("down"));

    [Fact]
    public async Task The_root_saved_list_lives_in_the_persistent_state_dir_and_is_world_readable_not_writable()
    {
        await SaveRootListAsync(300, "0.2.1");

        Assert.StartsWith(_paths.StateDir, _paths.RootListCacheFile);
        Assert.True(File.Exists(_paths.RootListCacheFile));
        Assert.False(File.Exists(Path.Combine(_paths.StatusDir, "update-list-cache.json")));
        var mode = File.GetUnixFileMode(_paths.RootListCacheFile);
        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead, mode);
    }

    [Fact]
    public async Task The_launcher_uses_the_root_saved_list_when_the_list_is_down_and_the_api_is_rate_limited()
    {
        await SaveRootListAsync(300, "0.2.1");
        var log = new List<string>();
        var router = Down();

        var result = await Launcher(router, log).FindDetailedAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", result.Offer!.Version.ToString());
        Assert.Equal(_clock.Now, result.SavedListAt);
        Assert.Empty(router.Api);
        Assert.Contains(log, l => l.StartsWith("couchbox-update: using saved list (serial 300"));
    }

    [Fact]
    public async Task The_launcher_ignores_a_root_saved_list_that_fails_the_owner_and_mode_check()
    {
        await SaveRootListAsync(300, "0.2.1");
        var checkedPaths = new List<string>();

        await Assert.ThrowsAsync<FeedRateLimitedException>(() => Launcher(Down(), [], p =>
        {
            checkedPaths.Add(p);
            return false;
        }).FindAsync(null, CancellationToken.None));

        Assert.Equal([_paths.RootListCacheFile], checkedPaths);
    }

    [Fact]
    public void The_real_trust_check_refuses_a_group_or_other_writable_file_and_a_missing_one()
    {
        Directory.CreateDirectory(_paths.StateDir);
        var file = _paths.RootListCacheFile;
        File.WriteAllText(file, "{}");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupWrite);
        Assert.False(UpdateList.RootFileTrusted(file));
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherWrite);
        Assert.False(UpdateList.RootFileTrusted(file));
        Assert.False(UpdateList.RootFileTrusted(Path.Combine(_dir, "nope.json")));

        // Owned by root and tight is the only way in; a temp file made by this test user (not root) is not.
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.Equal(Environment.UserName == "root", UpdateList.RootFileTrusted(file));

        // A link is never a trusted saved list, even to a trusted-looking file.
        var link = Path.Combine(_paths.StateDir, "link.json");
        File.CreateSymbolicLink(link, file);
        Assert.False(UpdateList.RootFileTrusted(link));
    }

    [Fact]
    public async Task The_launcher_takes_the_higher_serial_of_its_own_and_the_root_saved_list()
    {
        await SaveRootListAsync(300, "0.2.1");
        // its own copy is newer
        await new FeedClient(_paths, ListHost(ListJson(400, Entry("0.2.2"))), null, _clock, _ => { }, _paths.LauncherListCacheFile)
            .FindAsync(null, CancellationToken.None);
        var newer = await Launcher(Down(), []).FindDetailedAsync(null, CancellationToken.None);
        Assert.Equal("0.2.2", newer.Offer!.Version.ToString());

        // the root copy is newer
        await SaveRootListAsync(500, "0.2.3");
        var rootWins = await Launcher(Down(), []).FindDetailedAsync(null, CancellationToken.None);
        Assert.Equal("0.2.3", rootWins.Offer!.Version.ToString());
    }

    [Fact]
    public async Task The_launcher_never_writes_the_root_file()
    {
        await SaveRootListAsync(300, "0.2.1");
        var before = File.ReadAllBytes(_paths.RootListCacheFile);
        var stamp = File.GetLastWriteTimeUtc(_paths.RootListCacheFile);

        await Launcher(ListHost(ListJson(900, Entry("0.2.9"))), []).FindAsync(null, CancellationToken.None);

        Assert.Equal(before, File.ReadAllBytes(_paths.RootListCacheFile));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(_paths.RootListCacheFile));
        Assert.True(File.Exists(_paths.LauncherListCacheFile));
    }

    [Fact]
    public async Task A_fresh_list_with_a_lower_serial_than_the_root_copy_loses_to_it()
    {
        await SaveRootListAsync(500, "0.2.3");

        var result = await Launcher(ListHost(ListJson(100, Entry("0.2.1"))), []).FindDetailedAsync(null, CancellationToken.None);

        Assert.Equal("0.2.3", result.Offer!.Version.ToString());
        Assert.Null(result.SavedListAt);
    }

    [Fact]
    public async Task A_root_check_refreshes_the_root_saved_list_and_never_reads_the_run_dir()
    {
        await SaveRootListAsync(300, "0.2.1");
        _clock.Now = _clock.Now.AddDays(3);
        var root = UpdaterCli.CreateFeed(_paths, ListHost(ListJson(310, Entry("0.2.4"))));
        await root.FindAsync(null, CancellationToken.None);

        Assert.Equal("0.2.4", (await UpdaterCli.CreateFeed(_paths, Down()).FindAsync(null, CancellationToken.None))!.Version.ToString());
        Assert.False(File.Exists(_paths.LauncherListCacheFile));
    }

    [Fact]
    public void Status_text_shows_the_saved_date_in_local_time()
    {
        var saved = new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var status = new UpdateStatus(UpdateState.UpToDate, SavedListAt: saved);
        var ahead = TimeZoneInfo.CreateCustomTimeZone("ahead", TimeSpan.FromHours(14), "ahead", "ahead");
        var behind = TimeZoneInfo.CreateCustomTimeZone("behind", TimeSpan.FromHours(-8), "behind", "behind");

        Assert.EndsWith("saved on Dec 6.", StatusText.Message(status, TimeZoneInfo.Utc));
        Assert.EndsWith("saved on Dec 7.", StatusText.Message(status, ahead));
        Assert.EndsWith("saved on Dec 6.", StatusText.Message(status, behind));
    }

    [Fact]
    public async Task The_service_message_uses_the_clocks_local_zone()
    {
        _clock.Zone = TimeZoneInfo.CreateCustomTimeZone("ahead", TimeSpan.FromHours(14), "ahead", "ahead");
        var saved = new DateTimeOffset(2026, 12, 6, 20, 0, 0, TimeSpan.Zero);
        SemVer.TryParse("0.2.1", out var version);
        var offer = new UpdateOffer(version, "p", "https://x.test/p", "https://x.test/s");
        var service = new UpdateService(_paths, new SavedChecker(saved, offer), _clock, log: _ => { });

        await service.CheckAsync();

        Assert.EndsWith("saved on Dec 7.", service.Message);
    }

    // ---- the root saved list is kept current at boot and on skipped overnight runs ----

    private UpdaterCli.UpdaterSeams RootSeams(Router router, List<string>? reboots = null) => new()
    {
        Feed = UpdaterCli.CreateFeed(_paths, router),
        HealthHandler = new Router(_ => new HttpResponseMessage(HttpStatusCode.OK)),
        Reboot = () =>
        {
            reboots?.Add("reboot");
            return Task.CompletedTask;
        },
    };

    private UpdatePaths WithSlotScript(string body)
    {
        var script = Path.Combine(_dir, "slot");
        File.WriteAllText(script, body);
        return _paths with { SlotHelper = script };
    }

    private const string GoodSlot = "case \"$1\" in current) echo a ;; *) ;; esac\n";

    private string RootSavedBody() => File.ReadAllText(_paths.RootListCacheFile);

    [Fact]
    public async Task Boot_check_no_longer_fetches_anything_and_the_boot_decision_is_unchanged()
    {
        var paths = WithSlotScript(GoodSlot);
        var router = ListHost(ListJson(700, Entry("0.2.1")));
        var reboots = new List<string>();

        var code = await UpdaterCli.RunAsync(["boot-check"], paths, new ShareContext { Update = paths }, null, RootSeams(router, reboots));

        Assert.Equal(0, code);
        Assert.Empty(reboots);
        Assert.False(File.Exists(_paths.RootListCacheFile)); // the list refresh has its own unit now
        Assert.Empty(router.Requests);
        Assert.False(File.Exists(_paths.StatusFile)); // status.json is never touched
        Assert.False(File.Exists(_paths.LauncherListCacheFile));
    }

    [Fact]
    public async Task Boot_check_with_the_network_down_still_returns_0_and_asks_nobody()
    {
        var paths = WithSlotScript(GoodSlot);
        var router = new Router(_ => throw new HttpRequestException("down"));

        var code = await UpdaterCli.RunAsync(["boot-check"], paths, new ShareContext { Update = paths }, null, RootSeams(router));

        Assert.Equal(0, code);
        Assert.Empty(router.Requests);
        Assert.False(File.Exists(_paths.RootListCacheFile));
    }

    [Fact]
    public async Task Boot_check_that_cannot_commit_still_returns_1_and_one_that_is_unhealthy_reboots_without_fetching()
    {
        var failing = WithSlotScript("case \"$1\" in current) echo a ;; commit) exit 3 ;; esac\n");
        var router = ListHost(ListJson(700, Entry("0.2.1")));
        Assert.Equal(1, await UpdaterCli.RunAsync(["boot-check"], failing, new ShareContext { Update = failing }, null, RootSeams(router)));
        Assert.False(File.Exists(_paths.RootListCacheFile));

        var requestsBefore = router.Requests.Count;
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "HealthTimeoutSec=1\n");
        File.WriteAllText(_paths.StateFile, "{\"pending\":{\"slot\":\"a\",\"version\":\"0.2.0\"}}");
        var reboots = new List<string>();
        var seams = new UpdaterCli.UpdaterSeams
        {
            Feed = UpdaterCli.CreateFeed(_paths, router),
            HealthHandler = new Router(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
            Reboot = () =>
            {
                reboots.Add("reboot");
                return Task.CompletedTask;
            },
        };
        var code = await UpdaterCli.RunAsync(["boot-check"], failing, new ShareContext { Update = failing }, null, seams);

        Assert.Equal(1, code);
        Assert.Equal(["reboot"], reboots);
        Assert.Equal(requestsBefore, router.Requests.Count);
        Assert.False(File.Exists(_paths.RootListCacheFile));
    }

    [Fact]
    public async Task The_auto_run_that_skips_because_someone_is_watching_refreshes_the_list_only()
    {
        Directory.CreateDirectory(_paths.RunDir);
        File.WriteAllText(_paths.LastInputFile, "");
        File.SetLastWriteTimeUtc(_paths.LastInputFile, DateTime.UtcNow);
        var router = ListHost(ListJson(700, Entry("0.2.1")));
        var installed = false;
        var seams = new UpdaterCli.UpdaterSeams
        {
            Feed = UpdaterCli.CreateFeed(_paths, router),
            Install = (_, _, _, _) =>
            {
                installed = true;
                return Task.FromResult("b");
            },
        };

        var code = await UpdaterCli.RunAsync(["auto"], _paths, new ShareContext { Update = _paths }, null, seams);

        Assert.Equal(0, code);
        Assert.False(installed);
        Assert.True(File.Exists(_paths.RootListCacheFile));
        Assert.Empty(router.Api);
        Assert.False(File.Exists(_paths.StatusFile));
    }

    private async Task<(int Code, bool Installed)> AutoWith(string mode, IAppsClient? apps, TimeSpan? limit = null)
    {
        var router = ListHost(ListJson(700, Entry("0.2.1")));
        var installed = false;
        var seams = new UpdaterCli.UpdaterSeams
        {
            Feed = UpdaterCli.CreateFeed(_paths, router),
            Install = (_, _, _, _) =>
            {
                installed = true;
                return Task.FromResult("b");
            },
            Reboot = () => Task.CompletedTask,
            AppsHelper = apps,
            AppsPoll = TimeSpan.FromMilliseconds(1),
            AppsLimit = limit ?? TimeSpan.FromSeconds(10),
        };
        var code = await UpdaterCli.RunAsync([mode], _paths, new ShareContext { Update = _paths }, null, seams);
        return (code, installed);
    }

    [Fact]
    public async Task The_overnight_auto_run_waits_for_a_running_apps_job_before_it_installs()
    {
        var apps = new StatusScript(runningLooks: 4);
        var (code, installed) = await AutoWith("auto", apps);
        Assert.Equal(0, code);
        Assert.True(installed);
        // One look that found it running, three more while waiting, one that found it free, and so on: the install came after them.
        Assert.True(apps.Looks >= 5);
    }

    [Fact]
    public async Task The_overnight_auto_run_gives_up_for_the_night_when_the_app_job_never_ends()
    {
        var (code, installed) = await AutoWith("auto", new StatusScript(runningLooks: int.MaxValue), TimeSpan.FromMilliseconds(40));
        Assert.Equal(0, code);
        Assert.False(installed);
    }

    [Fact]
    public async Task An_unreachable_apps_helper_changes_nothing_and_an_idle_one_is_looked_at_once()
    {
        var unreachable = new StatusScript(0, unreachable: true);
        Assert.True((await AutoWith("auto", unreachable)).Installed);
        Assert.Equal(1, unreachable.Looks);

        var idle = new StatusScript(0);
        Assert.True((await AutoWith("auto", idle)).Installed);
        Assert.Equal(1, idle.Looks);
    }

    [Fact]
    public async Task Update_now_never_looks_at_the_apps_helper()
    {
        var apps = new StatusScript(runningLooks: int.MaxValue);
        var (_, installed) = await AutoWith("now", apps);
        Assert.True(installed);
        Assert.Equal(0, apps.Looks);
    }

    [Fact]
    public async Task A_feed_url_only_override_makes_the_refresh_do_nothing()
    {
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "FeedUrl=http://feed.test/releases.json\n");
        var router = ListHost(ListJson(700, Entry("0.2.1")));

        Assert.False(await UpdaterCli.CreateFeed(_paths, router).RefreshSavedListAsync());
        var paths = WithSlotScript(GoodSlot);
        Assert.Equal(0, await UpdaterCli.RunAsync(["boot-check"], paths, new ShareContext { Update = paths }, null, RootSeams(router)));

        Assert.Empty(router.Requests);
        Assert.False(File.Exists(_paths.RootListCacheFile));
    }

    [Fact]
    public async Task The_refresh_follows_a_list_url_override_and_never_uses_the_api_even_when_nothing_answers()
    {
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "ListUrl=http://lists.test/u.json\nFeedUrl=http://feed.test/r.json\n");
        var router = new Router(_ => throw new HttpRequestException("down"));
        var log = new List<string>();
        var feed = new FeedClient(_paths, router, null, _clock, log.Add, _paths.RootListCacheFile);

        Assert.False(await feed.RefreshSavedListAsync());

        Assert.Equal([new Uri("http://lists.test/u.json")], router.Requests);
        Assert.DoesNotContain(log, l => l.Contains("GitHub API"));
        Assert.Contains(log, l => l.StartsWith("couchbox-update: list failed from http://lists.test/u.json"));
    }

    [Fact]
    public async Task The_refresh_obeys_the_serial_rule_and_leaves_a_newer_saved_list_alone()
    {
        await SaveRootListAsync(900, "0.2.9");
        var before = RootSavedBody();

        await UpdaterCli.CreateFeed(_paths, ListHost(ListJson(100, Entry("0.2.1")))).RefreshSavedListAsync();

        Assert.Equal(before, RootSavedBody());
    }

    // ---- status wording ----

    [Fact]
    public void Status_text_says_when_the_saved_list_was_used()
    {
        var saved = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

        Assert.Equal("Up to date. Couldn't reach the update list, so this uses the one saved on Dec 6.",
            StatusText.Message(new UpdateStatus(UpdateState.UpToDate, SavedListAt: saved), TimeZoneInfo.Utc));
        Assert.Equal("Version 0.2.1 is ready. Couldn't reach the update list, so this uses the one saved on Dec 6.",
            StatusText.Message(new UpdateStatus(UpdateState.Available, "0.2.1", SavedListAt: saved), TimeZoneInfo.Utc));
        Assert.Equal("Up to date", StatusText.Message(new UpdateStatus(UpdateState.UpToDate)));
        Assert.Equal("Version 0.2.1 is ready", StatusText.Message(new UpdateStatus(UpdateState.Available, "0.2.1")));
    }

    [Fact]
    public void The_status_file_round_trips_the_saved_date_and_old_files_still_read()
    {
        var path = Path.Combine(_dir, "status.json");
        var writer = new StatusWriter(path, _clock);
        writer.Set(StatusFile.UpToDate, savedListAt: 1765000000);

        var read = StatusFile.Read(path)!;
        Assert.Equal(1765000000, read.SavedListAt);
        Assert.Equal(1765000000, read.ToStatus().SavedListAt);

        File.WriteAllText(path, """{"state":"up-to-date","percent":0,"updatedAt":1765000000}""");
        var old = StatusFile.Read(path)!;
        Assert.Equal(0, old.SavedListAt);
        Assert.Equal("Up to date", StatusText.Message(old.ToStatus()));

        writer.Set(StatusFile.UpToDate);
        Assert.Equal("Up to date", StatusText.Message(StatusFile.Read(path)!.ToStatus()));
    }

    private sealed class SavedChecker(DateTimeOffset? saved, UpdateOffer? offer) : IDetailedUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => Task.FromResult(offer);

        public Task<UpdateCheckResult> CheckDetailedAsync(CancellationToken cancellation) =>
            Task.FromResult(new UpdateCheckResult(offer, saved));
    }

    [Fact]
    public async Task The_service_shows_the_saved_list_note_for_a_check()
    {
        var saved = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        SemVer.TryParse("0.2.1", out var version);
        var offer = new UpdateOffer(version, "p", "https://x.test/p", "https://x.test/s");

        var service = new UpdateService(_paths, new SavedChecker(saved, offer), _clock, log: _ => { });
        await service.CheckAsync();
        Assert.Equal("Version 0.2.1 is ready. Couldn't reach the update list, so this uses the one saved on Dec 6.", service.Message);

        var fresh = new UpdateService(_paths, new SavedChecker(null, null), _clock, log: _ => { });
        await fresh.CheckAsync();
        Assert.Equal("Up to date", fresh.Message);
    }
}

/// <summary>0.6.13: the installer holds a release from the update list to the sha256 pins in it.</summary>
public sealed class UpdateListInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couchbox-pins-" + Guid.NewGuid().ToString("N"));
    private const string Name = "couchbox-0.4.7-pc-update.ext4.xz";

    public UpdateListInstallerTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sys", "sdb3"));
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private sealed class Handler(byte[] payload, byte[] sums) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal) ? sums : payload;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
        }
    }

    private static string Sha(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private async Task<byte[]> MakePayloadAsync()
    {
        var raw = Path.Combine(_dir, "payload.raw");
        File.WriteAllBytes(raw, new byte[64 * 1024]);
        using var p = Process.Start("xz", ["-kf", "-0", raw])!;
        await p.WaitForExitAsync();
        return File.ReadAllBytes(raw + ".xz");
    }

    /// <summary>Runs an install; returns the slot-helper calls that were made. Throws what the installer throws.</summary>
    private async Task<List<string>> InstallAsync(
        Func<byte[], string, (string Sums, string? SumsPin, string? PayloadPin, long Size)> arrange,
        byte[]? servedPayload = null)
    {
        var payload = await MakePayloadAsync();
        var (sums, sumsPin, payloadPin, size) = arrange(payload, Name);
        var calls = Path.Combine(_dir, "calls");
        var device = Path.Combine(_dir, "sdb3");
        var slot = Path.Combine(_dir, "slot");
        File.WriteAllText(slot, $$"""
            echo "$1" >> {{calls}}
            case "$1" in
              inactive) echo b ;;
              device) echo {{device}} ;;
              *) ;;
            esac
            """);
        File.WriteAllText(Path.Combine(_dir, "sys", "sdb3", "stat"), "0 0 0 0 0 0 0 0 0 0 0 0 0 0 0\n");
        var paths = new UpdatePaths { SlotHelper = slot };
        var installer = new Installer(
            new SlotHelper(paths),
            new StatusWriter(Path.Combine(_dir, "status.json")),
            new Handler(servedPayload ?? payload, Encoding.UTF8.GetBytes(sums)),
            Path.Combine(_dir, "sys"),
            pollEvery: TimeSpan.FromMilliseconds(20));
        SemVer.TryParse("0.4.7", out var version);
        var offer = new UpdateOffer(version, Name, "https://x.test/" + Name, "https://x.test/SHA256SUMS.txt", payloadPin, size, sumsPin);
        try
        {
            await installer.InstallAsync(offer, false, _ => { }, CancellationToken.None);
        }
        finally
        {
            LastCalls = File.Exists(calls) ? [.. File.ReadAllLines(calls)] : [];
        }

        return LastCalls;
    }

    private List<string> LastCalls { get; set; } = [];

    [Fact]
    public async Task When_the_sums_the_line_and_the_payload_all_agree_it_installs()
    {
        var calls = await InstallAsync((payload, name) =>
        {
            var sums = $"{Sha(payload)}  {name}\n";
            return (sums, Sha(Encoding.UTF8.GetBytes(sums)), Sha(payload), payload.Length);
        });

        Assert.Contains("activate", calls);
    }

    [Fact]
    public async Task An_offer_without_pins_installs_as_before()
    {
        var calls = await InstallAsync((payload, name) => ($"{Sha(payload)}  {name}\n", null, null, 0));

        Assert.Contains("activate", calls);
    }

    [Fact]
    public async Task A_sums_file_that_is_not_the_pinned_one_refuses_before_anything_changes()
    {
        var e = await Assert.ThrowsAsync<UpdateException>(() => InstallAsync((payload, name) =>
        {
            var sums = $"{Sha(payload)}  {name}\n";
            return (sums, new string('0', 64), Sha(payload), payload.Length);
        }));

        Assert.Contains("SHA256SUMS.txt", e.Message);
        Assert.Empty(LastCalls);
    }

    [Fact]
    public async Task A_sums_line_that_disagrees_with_the_payload_pin_refuses_before_anything_changes()
    {
        var e = await Assert.ThrowsAsync<UpdateException>(() => InstallAsync((payload, name) =>
        {
            var sums = $"{Sha(payload)}  {name}\n";
            return (sums, Sha(Encoding.UTF8.GetBytes(sums)), new string('1', 64), payload.Length);
        }));

        Assert.Contains("disagrees", e.Message);
        Assert.Empty(LastCalls);
    }

    [Fact]
    public async Task A_payload_that_does_not_hash_to_the_pin_is_never_activated()
    {
        var other = new byte[] { 1, 2, 3 };
        var e = await Assert.ThrowsAsync<UpdateException>(() => InstallAsync(
            (payload, name) =>
            {
                var sums = $"{Sha(payload)}  {name}\n";
                return (sums, Sha(Encoding.UTF8.GetBytes(sums)), Sha(payload), 1_000_000);
            },
            servedPayload: other));

        Assert.True(e.Message.Length > 0);
        Assert.DoesNotContain("activate", LastCalls);
    }

    [Fact]
    public async Task A_download_bigger_than_the_pinned_size_is_refused_and_never_activated()
    {
        var e = await Assert.ThrowsAsync<UpdateException>(() => InstallAsync((payload, name) =>
        {
            var sums = $"{Sha(payload)}  {name}\n";
            return (sums, Sha(Encoding.UTF8.GetBytes(sums)), Sha(payload), payload.Length - 1);
        }));

        Assert.Contains("bigger", e.Message);
        Assert.DoesNotContain("activate", LastCalls);
    }
}
