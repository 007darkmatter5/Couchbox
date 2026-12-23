using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Share;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Makes throwaway keys and signed envelopes.</summary>
public static class FeedKit
{
    public static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public static string IdOf(ECDsa key) => TrustedKeys.KeyId(key.ExportSubjectPublicKeyInfo());

    public static string Trust(string keysDir, ECDsa key, string? nameAs = null)
    {
        Directory.CreateDirectory(keysDir);
        var id = nameAs ?? IdOf(key);
        File.WriteAllText(Path.Combine(keysDir, id + ".pub.pem"), key.ExportSubjectPublicKeyInfoPem());
        return id;
    }

    public static string WithSerial(string json, int serial) => json.Replace("\"version\": 1,", $"\"version\": 1, \"serial\": {serial},");

    public static byte[] Sign(byte[] catalog, ECDsa key, string? keyId = null, bool domain = true, string format = FeedEnvelope.Format)
    {
        var message = domain ? FeedEnvelope.SignedMessage(catalog) : catalog;
        var signature = key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            format,
            keyId = keyId ?? IdOf(key),
            catalog = Convert.ToBase64String(catalog),
            signature = Convert.ToBase64String(signature),
        });
    }

    public static byte[] Envelope(string catalogJson, ECDsa key, int serial) =>
        Sign(Encoding.UTF8.GetBytes(WithSerial(catalogJson, serial)), key);
}

/// <summary>A tiny system app: a tar.gz in memory and the catalog that pins it.</summary>
public static class SystemKit
{
    public static readonly string[] DefaultArgs = ["--state={state}/thing.state", "--socket={run}/thing.sock"];

    public static Dictionary<string, byte[]> DefaultFiles() => new()
    {
        ["bin/thing"] = Encoding.UTF8.GetBytes("#!/bin/sh\nexit 0\n"),
        ["share/readme.txt"] = Encoding.UTF8.GetBytes("hello"),
    };

    public static byte[] Tgz(Dictionary<string, byte[]> files, string prefix, Action<TarWriter>? extra = null)
    {
        using var raw = new MemoryStream();
        using (var gz = new GZipStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        using (var tar = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, bytes) in files)
            {
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, prefix + name) { DataStream = new MemoryStream(bytes) });
            }

            extra?.Invoke(tar);
        }

        return raw.ToArray();
    }

    public static (byte[] Tgz, string Json) Build(
        string id = "tailnet",
        string version = "1.2.3",
        Dictionary<string, byte[]>? files = null,
        string prefix = "thing-1.2.3/",
        string[]? args = null,
        Action<TarWriter>? extra = null,
        string arch = "x86_64",
        int serial = 2)
    {
        files ??= DefaultFiles();
        var tgz = Tgz(files, prefix, extra);
        var node = new JsonObject
        {
            ["version"] = 1,
            ["serial"] = serial,
            ["apps"] = new JsonArray(new JsonObject
            {
                ["id"] = id,
                ["name"] = "Tail Thing",
                ["short"] = "A background thing",
                ["kind"] = "system",
                ["architectures"] = new JsonArray(arch),
                ["size"] = "50 MB",
                ["download"] = "20 MB",
                ["needBytes"] = 50_000_000,
                ["note"] = "Runs in the background.",
                ["system"] = new JsonObject
                {
                    ["version"] = version,
                    ["payloads"] = new JsonArray(new JsonObject
                    {
                        ["arch"] = arch,
                        ["url"] = "https://example.invalid/thing-" + version + ".tar.gz",
                        ["size"] = tgz.Length,
                        ["sha256"] = TestCatalog.Sha(tgz),
                        ["prefix"] = prefix,
                        ["files"] = new JsonArray(files.Select(f => (JsonNode)new JsonObject
                        {
                            ["name"] = f.Key,
                            ["sha256"] = TestCatalog.Sha(f.Value),
                            ["executable"] = f.Key == "bin/thing",
                        }).ToArray()),
                    }),
                    ["service"] = new JsonObject
                    {
                        ["exec"] = "bin/thing",
                        ["args"] = new JsonArray((args ?? DefaultArgs).Select(a => (JsonNode)a).ToArray()),
                    },
                },
            }),
        };
        return (tgz, node.ToJsonString());
    }

    public static Catalog Mutate(Action<JsonObject> change)
    {
        var node = JsonNode.Parse(Build().Json)!.AsObject();
        change(node["apps"]![0]!.AsObject());
        return Catalog.Parse(node.ToJsonString());
    }
}

public sealed class FakeFeedHttp : IStoreFeedHttp
{
    public Dictionary<int, FeedHttpResult> Replies { get; } = [];

    public Exception? Throw { get; set; }

    public List<Uri> Calls { get; } = [];

    public Task<FeedHttpResult> GetAsync(Uri url, bool allowHttp, CancellationToken ct)
    {
        Calls.Add(url);
        if (Throw is not null)
        {
            throw Throw;
        }

        var n = int.Parse(System.Text.RegularExpressions.Regex.Match(url.AbsolutePath, @"store-feed-(\d+)/").Groups[1].Value);
        return Task.FromResult(Replies.TryGetValue(n, out var reply) ? reply : new FeedHttpResult(404, []));
    }
}

public sealed class TickTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

public abstract class FeedTestBase : AppsTestBase
{
    protected readonly ECDsa Key = FeedKit.NewKey();

    protected FeedTestBase() => FeedKit.Trust(Paths.KeysDir, Key);

    protected TrustedKeys Keys => TrustedKeys.Load(Paths.KeysDir);

    protected byte[] Env(int serial, string? json = null) => FeedKit.Envelope(json ?? TestCatalog.Json(), Key, serial);

    protected void PutBuiltin(int serial, string? json = null) =>
        File.WriteAllText(Paths.BuiltinCatalogFile, FeedKit.WithSerial(json ?? TestCatalog.Json(), serial));

    protected void PutLastGood(byte[] bytes)
    {
        Directory.CreateDirectory(Paths.FeedDir);
        File.WriteAllBytes(Paths.LastGoodFile, bytes);
    }

    protected StoreFeedRefresher Refresher(FakeFeedHttp http, TimeProvider? time = null) =>
        new(Paths, http, time, line => { lock (Log) { Log.Add(line); } });

    public new void Dispose()
    {
        Key.Dispose();
        base.Dispose();
    }
}

public class FeedEnvelopeTests : FeedTestBase
{
    private FeedCheck Verify(byte[] envelope) => FeedEnvelope.Verify(envelope, Keys);

    [Fact]
    public void A_good_envelope_is_accepted_and_its_catalog_read()
    {
        var check = Verify(Env(3));
        Assert.True(check.Ok);
        Assert.Equal(3, check.Serial);
        Assert.Equal("games", Assert.Single(check.Catalog!.Apps).Id);
    }

    [Fact]
    public void One_changed_byte_of_the_catalog_is_refused()
    {
        var catalog = Encoding.UTF8.GetBytes(FeedKit.WithSerial(TestCatalog.Json(), 3));
        var good = FeedKit.Sign(catalog, Key);
        var doc = JsonNode.Parse(good)!.AsObject();
        catalog[catalog.Length / 2] ^= 1;
        doc["catalog"] = Convert.ToBase64String(catalog);
        Assert.Equal("bad signature", Verify(Encoding.UTF8.GetBytes(doc.ToJsonString())).Reason);
    }

    [Fact]
    public void A_changed_signature_is_refused()
    {
        var doc = JsonNode.Parse(Env(3))!.AsObject();
        var sig = Convert.FromBase64String(doc["signature"]!.GetValue<string>());
        sig[^1] ^= 1;
        doc["signature"] = Convert.ToBase64String(sig);
        Assert.False(Verify(Encoding.UTF8.GetBytes(doc.ToJsonString())).Ok);
    }

    [Fact]
    public void A_key_that_is_not_trusted_is_refused()
    {
        using var other = FeedKit.NewKey();
        var check = Verify(FeedKit.Envelope(TestCatalog.Json(), other, 3));
        Assert.Equal("unknown key", check.Reason);
    }

    [Fact]
    public void A_key_file_whose_name_is_not_its_id_is_not_trusted()
    {
        using var other = FeedKit.NewKey();
        FeedKit.Trust(Paths.KeysDir, other, nameAs: "0123456789abcdef");
        var keys = Keys;
        Assert.False(keys.TryGet("0123456789abcdef", out _));
        Assert.False(FeedEnvelope.Verify(FeedKit.Sign(Encoding.UTF8.GetBytes(FeedKit.WithSerial(TestCatalog.Json(), 3)), other, keyId: "0123456789abcdef"), keys).Ok);
    }

    [Fact]
    public void The_domain_prefix_is_required()
    {
        var bytes = Encoding.UTF8.GetBytes(FeedKit.WithSerial(TestCatalog.Json(), 3));
        Assert.Equal("bad signature", Verify(FeedKit.Sign(bytes, Key, domain: false)).Reason);
    }

    [Fact]
    public void A_wrong_format_string_bad_base64_bad_json_and_a_big_file_are_refused()
    {
        var bytes = Encoding.UTF8.GetBytes(FeedKit.WithSerial(TestCatalog.Json(), 3));
        Assert.Equal("wrong format", Verify(FeedKit.Sign(bytes, Key, format: "couchbox-store-feed/2")).Reason);
        var doc = JsonNode.Parse(Env(3))!.AsObject();
        doc["catalog"] = "***not base64***";
        Assert.Equal("bad base64", Verify(Encoding.UTF8.GetBytes(doc.ToJsonString())).Reason);
        Assert.Equal("bad json", Verify(Encoding.UTF8.GetBytes("{nope")).Reason);
        Assert.Equal("wrong size", Verify(new byte[FeedEnvelope.MaxBytes + 1]).Reason);
        Assert.False(Verify([]).Ok);
    }

    [Theory]
    [InlineData("{\"version\": 1, \"apps\": []}")]
    [InlineData("{\"version\": 1, \"serial\": 0, \"apps\": []}")]
    [InlineData("{\"version\": 1, \"serial\": \"3\", \"apps\": []}")]
    [InlineData("{\"version\": 1, \"serial\": 1.5, \"apps\": []}")]
    [InlineData("{\"version\": 2, \"serial\": 3, \"apps\": []}")]
    [InlineData("{\"version\": 1, \"serial\": 3, \"apps\": 7}")]
    [InlineData("not json")]
    public void A_signed_catalog_that_is_not_usable_is_refused(string catalog)
    {
        Assert.False(Verify(FeedKit.Sign(Encoding.UTF8.GetBytes(catalog), Key)).Ok);
    }
}

public class FeedRefreshTests : FeedTestBase
{
    private readonly FakeFeedHttp _http = new();

    private static FeedHttpResult Ok(byte[] body) => new(200, body);

    [Fact]
    public async Task A_404_means_up_to_date_and_is_recorded()
    {
        PutBuiltin(1);
        Assert.Equal("uptodate", await Refresher(_http).RefreshAsync());
        Assert.EndsWith("/store-feed-2/couchbox-store-feed.json", _http.Calls.Single().AbsolutePath);
        Assert.StartsWith("https://github.com/007darkmatter5/Couchbox/releases/download/", _http.Calls[0].ToString());
        var state = FeedState.Read(Paths)!;
        Assert.Equal(("uptodate", 1), (state.LastResult, state.ServedSerial));
    }

    [Fact]
    public async Task A_newer_signed_feed_is_kept_byte_for_byte_and_becomes_the_list()
    {
        PutBuiltin(1);
        var env = Env(2, TestCatalog.Json().Replace("Play your NES", "Play all your NES"));
        _http.Replies[2] = Ok(env);
        Assert.Equal("ok", await Refresher(_http).RefreshAsync());
        Assert.Equal(env, File.ReadAllBytes(Paths.LastGoodFile));
        var effective = StoreFeed.Load(Paths);
        Assert.Equal((2, "feed"), (effective.Serial, effective.Source));
        Assert.Contains("Play all your", effective.Catalog.Find("games")!.Short);
    }

    [Fact]
    public async Task Several_newer_feeds_are_taken_one_after_another_and_a_404_ends_it()
    {
        PutBuiltin(1);
        for (var n = 2; n <= 4; n++)
        {
            _http.Replies[n] = Ok(Env(n));
        }

        Assert.Equal("ok", await Refresher(_http).RefreshAsync());
        Assert.Equal(4, StoreFeed.Load(Paths).Serial);
        Assert.Equal(3, _http.Calls.Count - 1);
    }

    [Fact]
    public async Task One_refresh_takes_at_most_ten_steps()
    {
        PutBuiltin(1);
        for (var n = 2; n <= 30; n++)
        {
            _http.Replies[n] = Ok(Env(n));
        }

        await Refresher(_http).RefreshAsync();
        Assert.Equal(11, StoreFeed.Load(Paths).Serial);
        Assert.Equal(10, _http.Calls.Count);
    }

    [Fact]
    public async Task A_network_error_a_timeout_and_a_server_error_keep_the_list_and_say_offline()
    {
        PutBuiltin(1);
        _http.Throw = new HttpRequestException("down");
        Assert.Equal("offline", await Refresher(_http).RefreshAsync());
        _http.Throw = new TaskCanceledException();
        Assert.Equal("offline", await Refresher(_http).RefreshAsync());
        _http.Throw = null;
        _http.Replies[2] = new FeedHttpResult(503, []);
        Assert.Equal("offline", await Refresher(_http).RefreshAsync());
        Assert.Equal("offline", FeedState.Read(Paths)!.LastResult);
        Assert.Equal(1, StoreFeed.Load(Paths).Serial);
        Assert.False(File.Exists(Paths.LastGoodFile));
    }

    [Fact]
    public async Task A_bad_signature_a_wrong_serial_and_an_old_one_are_not_taken()
    {
        PutBuiltin(1);
        using var other = FeedKit.NewKey();
        _http.Replies[2] = Ok(FeedKit.Envelope(TestCatalog.Json(), other, 2));
        Assert.Equal("invalid", await Refresher(_http).RefreshAsync());
        _http.Replies[2] = Ok(Env(5));
        Assert.Equal("invalid", await Refresher(_http).RefreshAsync());
        _http.Replies[2] = Ok(Env(1));
        Assert.Equal("older", await Refresher(_http).RefreshAsync());
        _http.Replies[2] = new FeedHttpResult(200, [], TooLarge: true);
        Assert.Equal("invalid", await Refresher(_http).RefreshAsync());
        Assert.False(File.Exists(Paths.LastGoodFile));
        Assert.Equal(1, StoreFeed.Load(Paths).Serial);
    }

    [Fact]
    public async Task A_good_step_is_kept_even_if_the_next_one_is_bad()
    {
        PutBuiltin(1);
        _http.Replies[2] = Ok(Env(2));
        _http.Replies[3] = Ok(Env(9));
        Assert.Equal("invalid", await Refresher(_http).RefreshAsync());
        Assert.Equal(2, StoreFeed.Load(Paths).Serial);
        Assert.Equal(2, FeedState.Read(Paths)!.ServedSerial);
    }

    [Fact]
    public async Task The_log_never_holds_a_url_or_the_catalog()
    {
        PutBuiltin(1);
        _http.Replies[2] = Ok(Env(2));
        await Refresher(_http).RefreshAsync();
        var log = string.Join('\n', Log);
        Assert.DoesNotContain("http", log);
        Assert.DoesNotContain("Games", log);
    }

    [Fact]
    public async Task A_refresh_that_holds_the_lock_makes_a_second_one_stand_aside()
    {
        PutBuiltin(1);
        Directory.CreateDirectory(Paths.RunDir);
        using (new FileStream(Paths.FeedLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("busy", await Refresher(_http).RefreshAsync());
        }

        Assert.Empty(_http.Calls);
        Assert.Null(FeedState.Read(Paths));
        Assert.Equal("uptodate", await Refresher(_http).RefreshAsync());
    }

    [Fact]
    public async Task The_service_refreshes_at_most_once_a_minute()
    {
        PutBuiltin(1);
        var time = new TickTime();
        var service = new StoreFeedService(Paths, _http, time, _ => { });
        service.Request();
        await service.Work;
        Assert.Single(_http.Calls);
        time.Now += TimeSpan.FromSeconds(30);
        service.Request();
        await service.Work;
        Assert.Single(_http.Calls);
        time.Now += TimeSpan.FromSeconds(31);
        var info = service.Request();
        await service.Work;
        Assert.Equal(2, _http.Calls.Count);
        Assert.Equal(("builtin", 1), (info.Source, info.Serial));
    }

    [Fact]
    public async Task The_helper_answers_refresh_and_catalog()
    {
        PutBuiltin(1);
        var service = new StoreFeedService(Paths, _http, null, _ => { });
        var dispatcher = new AppsDispatcher(NewCore(), _ => { }, service);
        var refresh = JsonSerializer.Deserialize<AppsResult>(await dispatcher.HandleAsync("{\"op\":\"refresh\"}", default), AppsJson.Options)!;
        Assert.True(refresh.Ok);
        Assert.Equal("builtin", refresh.Feed!.Source);
        await service.Work;
        var catalog = JsonSerializer.Deserialize<AppsResult>(await dispatcher.HandleAsync("{\"op\":\"catalog\"}", default), AppsJson.Options)!;
        Assert.Equal(("builtin", 1, "uptodate"), (catalog.Feed!.Source, catalog.Feed.Serial, catalog.Feed.LastResult));
    }

    [Fact]
    public void Plain_http_is_only_followed_from_a_test_base_and_redirects_stay_on_https()
    {
        Assert.True(RealStoreFeedHttp.RedirectAllowed(new Uri("https://github.com/x"), new Uri("https://objects.githubusercontent.com/y"), false));
        Assert.False(RealStoreFeedHttp.RedirectAllowed(new Uri("https://github.com/x"), new Uri("http://evil.test/y"), false));
        Assert.False(RealStoreFeedHttp.RedirectAllowed(new Uri("https://github.com/x"), new Uri("http://evil.test/y"), true));
        Assert.True(RealStoreFeedHttp.RedirectAllowed(new Uri("http://127.0.0.1/x"), new Uri("http://127.0.0.1/y"), true));
        Assert.False(RealStoreFeedHttp.RedirectAllowed(new Uri("http://127.0.0.1/x"), new Uri("http://127.0.0.1/y"), false));
    }

    [Fact]
    public void The_feed_base_override_is_read_from_store_conf()
    {
        Directory.CreateDirectory(Paths.StoreDir);
        File.WriteAllText(Paths.StoreConfFile, "# test\nFeedBase=http://127.0.0.1:9/feeds/\n");
        var conf = StoreConf.Load(Paths.StoreConfFile);
        Assert.True(conf.AllowHttp);
        Assert.Equal("http://127.0.0.1:9/feeds/store-feed-4/couchbox-store-feed.json", conf.UrlFor(4));
        File.WriteAllText(Paths.StoreConfFile, "FeedBase=ftp://x/\n");
        Assert.Null(StoreConf.Load(Paths.StoreConfFile).FeedBase);
    }
}

public class EffectiveCatalogTests : FeedTestBase
{
    [Fact]
    public void The_last_good_file_is_checked_every_time_and_ignored_when_it_no_longer_verifies()
    {
        PutBuiltin(1);
        var good = Env(2, TestCatalog.Json().Replace("Play your NES", "Newer text for"));
        PutLastGood(good);
        Assert.Equal("feed", StoreFeed.Load(Paths).Source);
        var tampered = (byte[])good.Clone();
        var text = Encoding.UTF8.GetString(tampered).Replace("\"signature\":\"", "\"signature\":\"AAAA");
        PutLastGood(Encoding.UTF8.GetBytes(text));
        var effective = StoreFeed.Load(Paths);
        Assert.Equal(("builtin", 1), (effective.Source, effective.Serial));
        Assert.Contains("Play your NES", effective.Catalog.Find("games")!.Short);
    }

    [Fact]
    public void The_image_list_wins_a_tie_and_wins_when_it_is_higher_after_an_os_update()
    {
        PutBuiltin(5);
        PutLastGood(Env(5, TestCatalog.Json().Replace("Play your NES", "Feed text for")));
        Assert.Equal("builtin", StoreFeed.Load(Paths).Source);
        PutBuiltin(7);
        var effective = StoreFeed.Load(Paths);
        Assert.Equal(("builtin", 7), (effective.Source, effective.Serial));
        PutBuiltin(4);
        Assert.Equal("feed", StoreFeed.Load(Paths).Source);
    }

    [Fact]
    public void The_image_list_is_a_plain_catalog_and_needs_no_signature()
    {
        Directory.Delete(Paths.KeysDir, true);
        PutBuiltin(1);
        var effective = StoreFeed.Load(Paths);
        Assert.Equal(("builtin", 1), (effective.Source, effective.Serial));
        Assert.Single(effective.Catalog.Apps);
    }

    [Fact]
    public void An_old_signed_envelope_in_the_image_slot_is_not_a_catalog()
    {
        File.WriteAllBytes(Paths.BuiltinCatalogFile, Env(1));
        Assert.Empty(StoreFeed.Load(Paths, _ => { }).Catalog.Apps);
    }

    [Fact]
    public void No_files_at_all_is_an_empty_list()
    {
        Assert.Empty(StoreFeed.Load(Paths).Catalog.Apps);
    }

    [Fact]
    public void An_entry_of_an_unknown_kind_is_hidden_and_the_rest_stays()
    {
        var json = TestCatalog.Json().Replace("\"apps\": [", "\"apps\": [ { \"id\": \"future\", \"name\": \"F\", \"short\": \"s\", \"kind\": \"appimage\", \"architectures\": [\"x86_64\"] },");
        PutBuiltin(1, json);
        Assert.Equal("games", Assert.Single(StoreFeed.Load(Paths).Catalog.Apps).Id);
    }

    [Fact]
    public void The_provider_verifies_for_itself_and_follows_changes_to_the_files()
    {
        PutBuiltin(1);
        var provider = new CatalogProvider(Paths);
        Assert.Contains("Play your NES", provider.Catalog.Find("games")!.Short);
        var path = Paths.LastGoodFile;
        PutLastGood(Env(2, TestCatalog.Json().Replace("Play your NES", "Fresh text for")));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        Assert.Contains("Fresh text", provider.Catalog.Find("games")!.Short);
        // Replaced by something that does not verify: back to the image's list.
        File.WriteAllText(path, "{}");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(2));
        Assert.Contains("Play your NES", provider.Catalog.Find("games")!.Short);
    }

    [Fact]
    public void The_provider_reports_the_last_result_from_state_json()
    {
        var provider = new CatalogProvider(Paths);
        Assert.Null(provider.LastRefreshResult);
        new FeedState(DateTimeOffset.UtcNow, "invalid", 1).Write(Paths);
        Assert.Equal("invalid", provider.LastRefreshResult);
    }

    [Theory]
    [InlineData("offline", true)]
    [InlineData("invalid", true)]
    [InlineData("older", true)]
    [InlineData("ok", false)]
    [InlineData("uptodate", false)]
    [InlineData(null, false)]
    public async Task The_store_page_has_its_one_line_only_for_a_problem(string? result, bool line)
    {
        var vm = new StoreViewModel(new FixedCatalogSource(TestCatalog.Build(), result), new MockAppsClient(), Paths, "x86_64");
        await vm.RefreshAsync();
        Assert.Equal(line ? "Couldn't refresh the Store list. Showing the last good one." : null, vm.FeedLine);
    }

    [Fact]
    public async Task Opening_the_store_asks_for_a_refresh_without_waiting()
    {
        var client = new MockAppsClient();
        var vm = new StoreViewModel(new FixedCatalogSource(TestCatalog.Build()), client, Paths, "x86_64");
        vm.AskForFreshList();
        await Task.Delay(100);
        Assert.Equal(1, client.Refreshes);
    }

    [Fact]
    public void The_store_page_route_by_id_works_in_the_navigation()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/store/tailnet");
        Assert.Equal((LauncherScreen.StoreApp, "/store/tailnet"), (nav.Screen, nav.Path));
        nav.SyncFromPath("/store/games");
        Assert.Equal("/store/games", nav.Path);
        nav.SyncFromPath("/store/Bad_Id");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Release_tags_for_store_feeds_are_ignored_by_the_os_updater()
    {
        var json = """
        [ { "tag_name": "store-feed-7", "draft": false, "prerelease": true,
            "assets": [ { "name": "couchbox-store-feed.json", "browser_download_url": "https://example.invalid/a" },
                        { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.invalid/b" } ] } ]
        """;
        Assert.Empty(ReleaseFeed.Parse(json));
        Assert.Null(ReleaseFeed.Select(json, SemVer.Zero, "pc"));
    }
}

public class UpdaterStoreHookTests
{
    [Fact]
    public async Task The_hook_swallows_every_error_and_the_exit_code_passes_through()
    {
        Assert.Equal(1, await UpdaterCli.WithStoreRefreshAsync(1, _ => throw new InvalidOperationException("boom")));
        Assert.Equal(0, await UpdaterCli.WithStoreRefreshAsync(0, _ => Task.FromException(new HttpRequestException())));
        Assert.Equal(1, await UpdaterCli.WithStoreRefreshAsync(1, null));
        var ran = false;
        Assert.Equal(0, await UpdaterCli.WithStoreRefreshAsync(0, _ => { ran = true; return Task.CompletedTask; }));
        Assert.True(ran);
    }

    [Fact]
    public async Task The_hook_is_capped_even_if_it_ignores_its_token()
    {
        // A hook that never finishes and never looks at its token: only the cap can end the wait. No wall-clock
        // bound here (it flakes under load); the call returning at all, with the hook still pending, is the proof.
        var never = new TaskCompletionSource();
        var task = UpdaterCli.WithStoreRefreshAsync(0, _ => never.Task);
        Assert.Equal(0, await task.WaitAsync(TimeSpan.FromMinutes(5)));
        Assert.False(never.Task.IsCompleted);
    }

    [Fact]
    public async Task An_unknown_updater_mode_never_runs_the_hook()
    {
        var ran = false;
        var paths = new UpdatePaths { StateDir = Path.GetTempPath(), StatusDir = Path.GetTempPath() };
        var code = await UpdaterCli.RunAsync(["nonsense"], paths, new ShareContext { Update = paths }, _ => { ran = true; return Task.CompletedTask; });
        Assert.Equal(2, code);
        Assert.False(ran);
    }
}

public class SystemEntryTests
{
    [Fact]
    public void A_good_entry_is_shown_for_its_architecture_only()
    {
        var app = SystemKit.Mutate(_ => { }).Find("tailnet")!;
        Assert.True(app.SupportsArch("x86_64"));
        Assert.False(app.SupportsArch("aarch64"));
    }

    private static readonly Action<JsonObject>[] Edits =
    [
        a => a["id"] = "Bad Id",
        a => a["name"] = "",
        a => a["short"] = null,
        a => a["size"] = "",
        a => a["download"] = null,
        a => a["architectures"] = new JsonArray(),
        a => a["system"] = null,
        a => a["system"]!["version"] = "v 1",
        a => a["system"]!["version"] = null,
        a => a["system"]!["payloads"] = new JsonArray(),
        a => a["system"]!["service"] = null,
        a => a["system"]!["payloads"]![0]!["arch"] = "riscv",
        a => a["system"]!["payloads"]![0]!["url"] = "http://example.invalid/t.tar.gz",
        a => a["system"]!["payloads"]![0]!["url"] = "https://example.invalid/t.zip",
        a => a["system"]!["payloads"]![0]!["size"] = 0,
        a => a["system"]!["payloads"]![0]!["sha256"] = "zz",
        a => a["system"]!["payloads"]![0]!["prefix"] = "../x/",
        a => a["system"]!["payloads"]![0]!["prefix"] = "/abs/",
        a => a["system"]!["payloads"]![0]!["prefix"] = "no-slash",
        a => a["system"]!["payloads"]![0]!["files"] = new JsonArray(),
        a => a["system"]!["payloads"]![0]!["files"]![1]!["name"] = "../evil",
        a => a["system"]!["payloads"]![0]!["files"]![1]!["name"] = "/etc/passwd",
        a => a["system"]!["payloads"]![0]!["files"]![1]!["name"] = "a//b",
        a => a["system"]!["payloads"]![0]!["files"]![1]!["name"] = "sp ace",
        a => a["system"]!["payloads"]![0]!["files"]![1]!["name"] = "bin/thing",
        a => a["system"]!["payloads"]![0]!["files"]![1]!["sha256"] = "abc",
        a => a["system"]!["payloads"]![0]!["files"]![0]!["executable"] = false,
        a => a["system"]!["service"]!["exec"] = "bin/other",
        a => a["system"]!["service"]!["exec"] = "share/readme.txt",
        a => a["system"]!["service"]!["args"] = new JsonArray(Enumerable.Range(0, 17).Select(i => (JsonNode)("a" + i)).ToArray()),
        a => a["system"]!["service"]!["args"] = new JsonArray((JsonNode)new string('a', 201)),
        a => a["system"]!["service"]!["args"] = new JsonArray((JsonNode)"--x={other}"),
        a => a["system"]!["service"]!["args"] = new JsonArray((JsonNode)"--x=$(id)"),
        a => a["system"]!["service"]!["args"] = new JsonArray((JsonNode)"has space"),
        a => a["system"]!["service"]!["args"] = new JsonArray((JsonNode)"{state"),
        a => a["system"]!["service"]!["args"] = new JsonArray((JsonNode)""),
        a => a["system"]!["payloads"] = new JsonArray(a["system"]!["payloads"]![0]!.DeepClone(), a["system"]!["payloads"]![0]!.DeepClone()),
    ];

    public static IEnumerable<object[]> BadEdits() => Edits.Select(e => new object[] { e });

    [Theory]
    [MemberData(nameof(BadEdits))]
    public void Anything_wrong_hides_the_entry(Action<JsonObject> edit)
    {
        Assert.Empty(SystemKit.Mutate(edit).Apps);
    }

    [Fact]
    public void Http_payloads_are_allowed_only_for_an_http_test_feed()
    {
        var json = SystemKit.Build().Json.Replace("https://example.invalid", "http://example.invalid");
        Assert.Empty(Catalog.Parse(json).Apps);
        Assert.Single(Catalog.Parse(json, allowHttp: true).Apps);
    }

    [Fact]
    public void Placeholders_are_the_only_braces_allowed()
    {
        Assert.True(Catalog.ValidArg("--a={state}/x:{run}@{app},y+z=1"));
        Assert.False(Catalog.ValidArg("{State}"));
        Assert.False(Catalog.ValidArg("}"));
    }

    [Fact]
    public void An_id_that_is_not_in_the_list_is_refused()
    {
        // Resolve is private: seen through the helper's answers. Any flatpak of the list is accepted now (Plex); an id that is not in it is not.
        var json = TestCatalog.Json().Replace("\"id\": \"games\"", "\"id\": \"other\"");
        var tmp = Directory.CreateTempSubdirectory("couchbox-resolve-");
        try
        {
            var core = new AppsCore(new FakeAppsSystem(), new AppsPaths { AppsDir = tmp.FullName, DataDir = tmp.FullName, RunDir = tmp.FullName }, Catalog.Parse(json), null, _ => { });
            Assert.Equal(AppsCodes.Invalid, core.StartInstallAsync("games").Result.Code);
            Assert.Equal(AppsCodes.Invalid, core.StartRemove("nope").Code);
            Assert.Equal(AppsCodes.Invalid, core.StartRemove("../games").Code);
        }
        finally
        {
            tmp.Delete(true);
        }
    }
}

public class SystemArchiveTests
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-tar-");

    private string Write(byte[] tgz)
    {
        var path = Path.Combine(_tmp.FullName, "a.tgz");
        File.WriteAllBytes(path, tgz);
        return path;
    }

    private static SystemFile[] Listed => [new("bin/thing", "", true), new("share/readme.txt", "", false)];

    [Fact]
    public void Only_the_listed_files_are_unpacked_and_extras_are_ignored()
    {
        var files = SystemKit.DefaultFiles();
        files["extra/other"] = [1, 2, 3];
        var dest = Path.Combine(_tmp.FullName, "out");
        SystemArchive.Extract(Write(SystemKit.Tgz(files, "p/")), "p/", Listed, dest, 1 << 20);
        Assert.Equal(["bin/thing", "share/readme.txt"], Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dest, f)).Order().ToArray());
    }

    [Fact]
    public void A_listed_file_that_is_a_symlink_is_refused_and_nothing_escapes()
    {
        var files = new Dictionary<string, byte[]> { ["share/readme.txt"] = [1] };
        var tgz = SystemKit.Tgz(files, "p/", t => t.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "p/bin/thing") { LinkName = "/etc/passwd" }));
        var dest = Path.Combine(_tmp.FullName, "out");
        Assert.Throws<InvalidDataException>(() => SystemArchive.Extract(Write(tgz), "p/", Listed, dest, 1 << 20));
        Assert.False(File.Exists("/etc/passwd.x"));
    }

    [Fact]
    public void Traversal_names_in_the_archive_never_land_anywhere()
    {
        var files = SystemKit.DefaultFiles();
        var tgz = SystemKit.Tgz(files, "p/", t => t.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "p/../../evil") { DataStream = new MemoryStream([9]) }));
        var dest = Path.Combine(_tmp.FullName, "out");
        SystemArchive.Extract(Write(tgz), "p/", Listed, dest, 1 << 20);
        Assert.False(File.Exists(Path.Combine(_tmp.FullName, "evil")));
        Assert.False(File.Exists(Path.Combine(dest, "..", "evil")));
    }

    [Fact]
    public void A_missing_listed_file_a_duplicate_and_an_oversize_unpack_are_refused()
    {
        var dest = Path.Combine(_tmp.FullName, "out");
        var missing = new Dictionary<string, byte[]> { ["bin/thing"] = [1] };
        Assert.Throws<InvalidDataException>(() => SystemArchive.Extract(Write(SystemKit.Tgz(missing, "p/")), "p/", Listed, dest, 1 << 20));
        var dup = SystemKit.Tgz(SystemKit.DefaultFiles(), "p/", t => t.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "p/bin/thing") { DataStream = new MemoryStream([1]) }));
        Assert.Throws<InvalidDataException>(() => SystemArchive.Extract(Write(dup), "p/", Listed, Path.Combine(_tmp.FullName, "o2"), 1 << 20));
        Assert.Throws<InvalidDataException>(() => SystemArchive.Extract(Write(SystemKit.Tgz(SystemKit.DefaultFiles(), "p/")), "p/", Listed, Path.Combine(_tmp.FullName, "o3"), 5));
    }
}

public class SystemInstallTests : AppsTestBase
{
    private const string Id = "tailnet";

    private string AppDir => Path.Combine(Paths.AppsDir, "system", Id, "app");

    private string StateDir => Path.Combine(Paths.AppsDir, "system", Id, "state");

    private string UnitFile => Path.Combine(Paths.UnitDir, "couchbox-app-tailnet.service");

    private (AppsCore Core, byte[] Tgz) Setup(string version = "1.2.3", Dictionary<string, byte[]>? files = null)
    {
        var (tgz, json) = SystemKit.Build(version: version, files: files);
        System.DownloadFor = _ => tgz;
        System.Download = tgz;
        return (NewCore(Catalog.Parse(json)), tgz);
    }

    private async Task<AppsJobStatus> RunInstall(AppsCore core)
    {
        var started = await core.StartInstallAsync(Id);
        Assert.True(started.Ok, started.Message);
        await core.Work;
        return core.Status;
    }

    [Fact]
    public async Task The_online_check_for_a_system_app_uses_the_payload_own_port()
    {
        var (tgz, json) = SystemKit.Build();
        json = json.Replace("https://example.invalid/", "http://192.168.1.44:8099/payload/");
        System.DownloadFor = _ => tgz;
        System.Download = tgz;
        var core = NewCore(Catalog.Parse(json, allowHttp: true));
        Assert.True((await core.StartInstallAsync(Id)).Ok);
        await core.Work;
        Assert.Equal([("192.168.1.44", 8099)], Assert.Single(System.OnlineChecks));
    }

    [Fact]
    public async Task The_online_check_for_an_https_system_app_uses_443()
    {
        var (core, _) = Setup();
        await RunInstall(core);
        Assert.Equal([("example.invalid", 443)], Assert.Single(System.OnlineChecks));
    }

    [Fact]
    public async Task An_install_puts_the_files_in_place_writes_the_exact_unit_and_records_it()
    {
        var (core, _) = Setup();
        var status = await RunInstall(core);
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Equal("hello", File.ReadAllText(Path.Combine(AppDir, "share/readme.txt")));
        Assert.True(File.GetUnixFileMode(Path.Combine(AppDir, "bin/thing")).HasFlag(UnixFileMode.UserExecute));
        Assert.False(File.GetUnixFileMode(Path.Combine(AppDir, "share/readme.txt")).HasFlag(UnixFileMode.UserExecute));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(StateDir));
        var expected = string.Join('\n',
            "[Unit]",
            "Description=Couchbox app Tail Thing",
            "After=network.target var-lib-couchbox.mount",
            "RequiresMountsFor=/var/lib/couchbox",
            "",
            "[Service]",
            "Type=simple",
            $"ExecStart={AppDir}/bin/thing \"--state={StateDir}/thing.state\" \"--socket=/run/couchbox-app-tailnet/thing.sock\"",
            "Restart=on-failure",
            "RestartSec=5",
            "RuntimeDirectory=couchbox-app-tailnet",
            "User=root",
            "");
        Assert.Equal(expected, File.ReadAllText(UnitFile));
        Assert.DoesNotContain("network-online", expected);
        var entry = Assert.Single(InstalledStore.Read(Paths));
        Assert.Equal(("tailnet", "1.2.3", "system", "x86_64", "bin/thing"), (entry.Id, entry.Version, entry.Kind, entry.Arch, entry.Exec));
        Assert.Equal(2, entry.Files!.Count);
        Assert.Contains(System.SystemctlCalls, c => c == "daemon-reload");
        Assert.Contains(System.SystemctlCalls, c => c == "restart couchbox-app-tailnet.service");
        Assert.False(Directory.Exists(Paths.StagingDir));
    }

    [Theory]
    [InlineData("download")]
    [InlineData("hash")]
    [InlineData("filehash")]
    [InlineData("start")]
    [InlineData("daemon")]
    public async Task A_failed_fresh_install_leaves_the_box_as_it_was(string how)
    {
        var (core, _) = Setup();
        switch (how)
        {
            case "download": System.DownloadFails = true; break;
            case "hash": System.DownloadFor = _ => [1, 2, 3]; break;
            case "filehash":
                var (tgz, json) = SystemKit.Build(files: new() { ["bin/thing"] = [1], ["share/readme.txt"] = [2] });
                var tampered = json.Replace(TestCatalog.Sha([1]), TestCatalog.Sha([7]));
                System.DownloadFor = _ => tgz;
                core = NewCore(Catalog.Parse(tampered));
                break;
            case "start": System.UnitActive = false; break;
            case "daemon": System.SystemctlFails.Add("daemon-reload"); break;
        }

        var status = await RunInstall(core);
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal("Couldn't finish installing Tail Thing. Nothing on your box changed. Try again.", status.Message);
        Assert.False(File.Exists(UnitFile));
        Assert.False(Directory.Exists(Path.Combine(Paths.AppsDir, "system", Id)));
        Assert.False(File.Exists(Paths.InstalledFile));
        Assert.False(Directory.Exists(Paths.StagingDir));
    }

    [Fact]
    public async Task A_failed_update_keeps_the_previous_version_and_its_state()
    {
        var (core, _) = Setup("1.0.0");
        await RunInstall(core);
        File.WriteAllText(Path.Combine(StateDir, "thing.state"), "keep me");
        var before = File.ReadAllText(UnitFile);
        var oldHash = TestCatalog.Sha(File.ReadAllBytes(Path.Combine(AppDir, "bin/thing")));

        var (newTgz, newJson) = SystemKit.Build(version: "2.0.0", files: new() { ["bin/thing"] = Encoding.UTF8.GetBytes("v2"), ["share/readme.txt"] = [1] });
        System.DownloadFor = _ => newTgz;
        System.UnitActive = false;
        var failing = NewCore(Catalog.Parse(newJson));
        var status = await RunInstall(failing);

        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal(oldHash, TestCatalog.Sha(File.ReadAllBytes(Path.Combine(AppDir, "bin/thing"))));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(StateDir, "thing.state")));
        Assert.Equal("1.0.0", Assert.Single(InstalledStore.Read(Paths)).Version);
        Assert.Equal(before, File.ReadAllText(UnitFile));
    }

    [Fact]
    public async Task A_download_failure_during_an_update_does_not_touch_the_running_version()
    {
        var (core, _) = Setup("1.0.0");
        await RunInstall(core);
        var calls = System.SystemctlCalls.Count;
        System.DownloadFails = true;
        var status = await RunInstall(core);
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal(calls, System.SystemctlCalls.Count);
        Assert.Equal("1.0.0", Assert.Single(InstalledStore.Read(Paths)).Version);
    }

    [Fact]
    public async Task A_good_update_replaces_the_files_and_keeps_the_state()
    {
        var (core, _) = Setup("1.0.0");
        await RunInstall(core);
        File.WriteAllText(Path.Combine(StateDir, "thing.state"), "keep me");
        var (tgz2, json2) = SystemKit.Build(version: "2.0.0", files: new() { ["bin/thing"] = Encoding.UTF8.GetBytes("v2"), ["share/readme.txt"] = [1] });
        System.DownloadFor = _ => tgz2;
        await RunInstall(NewCore(Catalog.Parse(json2)));
        Assert.Equal("v2", File.ReadAllText(Path.Combine(AppDir, "bin/thing")));
        Assert.Equal("keep me", File.ReadAllText(Path.Combine(StateDir, "thing.state")));
        Assert.Equal("2.0.0", Assert.Single(InstalledStore.Read(Paths)).Version);
    }

    [Fact]
    public async Task Remove_stops_and_removes_the_unit_the_files_and_the_state_and_can_be_repeated()
    {
        var (core, _) = Setup();
        await RunInstall(core);
        File.WriteAllText(Path.Combine(StateDir, "thing.state"), "x");
        var removed = core.StartRemove(Id);
        Assert.True(removed.Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.False(File.Exists(UnitFile));
        Assert.False(Directory.Exists(Path.Combine(Paths.AppsDir, "system", Id)));
        Assert.Empty(InstalledStore.Read(Paths));
        Assert.Contains(System.SystemctlCalls, c => c == "stop couchbox-app-tailnet.service");
        // Again, with nothing left: still fine.
        Assert.True(core.StartRemove(Id).Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
    }

    [Fact]
    public async Task A_remove_that_fails_keeps_the_entry_so_it_can_be_tried_again()
    {
        var (core, _) = Setup();
        await RunInstall(core);
        System.SystemctlFails.Add("daemon-reload");
        core.StartRemove(Id);
        await core.Work;
        Assert.Equal(AppsJobStates.Failed, core.Status.State);
        Assert.Equal("Couldn't finish removing Tail Thing. Try again.", core.Status.Message);
        Assert.Single(InstalledStore.Read(Paths));
        System.SystemctlFails.Clear();
        core.StartRemove(Id);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Empty(InstalledStore.Read(Paths));
    }

    [Fact]
    public async Task An_app_for_another_cpu_and_too_little_room_are_refused_with_plain_words()
    {
        var (core, _) = Setup();
        System.Arch = "aarch64";
        var arch = await core.StartInstallAsync(Id);
        Assert.Equal((AppsCodes.Arch, "Tail Thing isn't available for this box."), (arch.Code, arch.Message));
        System.Arch = "x86_64";
        System.Free = 1024;
        var space = await core.StartInstallAsync(Id);
        Assert.Equal((AppsCodes.Space, "Not enough room. Tail Thing needs about 50 MB free."), (space.Code, space.Message));
    }

    [Fact]
    public async Task One_job_at_a_time_still_holds_for_system_apps()
    {
        var (core, _) = Setup();
        var gate = new ManualResetEventSlim();
        System.OnRun = _ => gate.Wait(2000);
        var first = await core.StartInstallAsync(Id);
        Assert.True(first.Ok);
        var second = await core.StartInstallAsync(Id);
        Assert.Equal(AppsCodes.Busy, second.Code);
        gate.Set();
        await core.Work;
    }

    [Fact]
    public async Task Boot_writes_the_units_again_and_starts_them()
    {
        var (core, _) = Setup();
        await RunInstall(core);
        File.Delete(UnitFile);
        System.Calls.ToString();
        var fresh = NewCore(null);
        await fresh.BootSystemAppsAsync();
        Assert.True(File.Exists(UnitFile));
        Assert.Contains(System.SystemctlCalls, c => c == "start --no-block couchbox-app-tailnet.service");
    }

    [Fact]
    public async Task Boot_does_not_start_an_app_whose_files_changed_and_logs_one_line()
    {
        var (core, _) = Setup();
        await RunInstall(core);
        File.Delete(UnitFile);
        File.WriteAllText(Path.Combine(AppDir, "bin/thing"), "tampered");
        var fresh = NewCore(null);
        await fresh.BootSystemAppsAsync();
        Assert.False(File.Exists(UnitFile));
        Assert.DoesNotContain(System.SystemctlCalls, c => c.StartsWith("start", StringComparison.Ordinal));
        Assert.Single(Log, l => l.Contains("not started"));
    }

    [Fact]
    public async Task Boot_leaves_games_and_old_entries_alone()
    {
        InstalledStore.Write(Paths, [new InstalledApp("games", "1", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);
        await NewCore(null).BootSystemAppsAsync();
        Assert.Empty(System.SystemctlCalls);
    }

    [Fact]
    public void An_old_installed_json_still_reads_and_a_games_entry_is_written_as_before()
    {
        File.WriteAllText(Paths.InstalledFile, """{"version":1,"apps":[{"id":"games","version":"1.22.2","kind":"flatpak","ref":"r","commit":"c","cores":[{"file":"a","sha256":"b"}],"installedAt":"2026-01-01T00:00:00+00:00"}]}""");
        var app = Assert.Single(InstalledStore.Read(Paths));
        Assert.Null(app.Files);
        InstalledStore.Write(Paths, [app]);
        var text = File.ReadAllText(Paths.InstalledFile);
        Assert.DoesNotContain("arch", text);
        Assert.DoesNotContain("files", text);
        Assert.DoesNotContain("exec", text);
    }

    [Fact]
    public void The_unit_quotes_its_words_for_systemd()
    {
        Assert.Equal("\"a\\\"b$$c%%d\\\\\"", SystemUnit.Quote("a\"b$c%d\\"));
    }
}

public class BuiltinFeedTests
{
    private static string Repo(string p) => System.IO.Path.Combine(CollectorHarness.RepoRoot(), p);

    [Fact]
    public void The_image_ships_a_plain_catalog_with_a_serial_not_above_the_feed_source()
    {
        var builtin = Catalog.TryParse(File.ReadAllText(Repo("image/mkosi.extra/usr/lib/couchbox/store/catalog.json")), false, out var b) ? b : null;
        Assert.NotNull(builtin);
        var source = Catalog.Parse(File.ReadAllText(Repo("store/catalog.json")));
        Assert.Equal(12, builtin!.Serial);
        Assert.True(builtin.Serial <= source.Serial);
        Assert.Equal(["games", "plex", "steam", "recomps", "tailscale", "weather", "home", "media"], builtin.Apps.Select(a => a.Id).ToArray());
        Assert.False(File.Exists(Repo("image/mkosi.extra/usr/lib/couchbox/store/builtin-feed.json")));
    }

    [Fact]
    public void The_shipped_public_keys_are_the_two_production_keys_named_by_their_computed_id()
    {
        var dir = Repo("image/mkosi.extra/usr/lib/couchbox/store/keys");
        var keys = TrustedKeys.Load(dir);
        Assert.Equal(["c821ec6f9b9031bb", "f1b627a48c114313"], keys.Ids.OrderBy(i => i, StringComparer.Ordinal).ToArray());
        foreach (var id in keys.Ids)
        {
            Assert.True(keys.TryGet(id, out var spki));
            Assert.Equal(id, TrustedKeys.KeyId(spki));
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(File.ReadAllText(System.IO.Path.Combine(dir, id + ".pub.pem")));
            Assert.Equal(id, TrustedKeys.KeyId(ecdsa.ExportSubjectPublicKeyInfo()));
        }
    }

    [Fact]
    public void The_source_catalog_is_valid()
    {
        var catalog = Catalog.Parse(File.ReadAllText(Repo("store/catalog.json")));
        Assert.True(catalog.Serial >= 1);
        Assert.Equal(["games", "plex", "steam", "recomps", "tailscale", "weather", "home", "media"], catalog.Apps.Select(a => a.Id).ToArray());
    }

    [Fact]
    public void The_image_files_for_the_feed_and_system_apps_are_in_place()
    {
        string Read(string p) => File.ReadAllText(System.IO.Path.Combine(CollectorHarness.RepoRoot(), p));
        var unit = Read("image/mkosi.extra/etc/systemd/system/couchbox-system-apps.service");
        Assert.Contains("Type=oneshot", unit);
        Assert.Contains("ExecStart=/usr/lib/couchbox/launcher/Couchbox.Launcher --appsd boot", unit);
        Assert.Contains("After=var-lib-couchbox.mount couchbox-appsd.socket", unit);
        Assert.Contains("WantedBy=multi-user.target", unit);
        Assert.DoesNotContain("Wants=network-online", unit);
        Assert.Contains("enable couchbox-system-apps.service", Read("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset"));
        var post = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl enable couchbox-system-apps.service", post);
        Assert.Contains("/usr/lib/couchbox/store/catalog.json", post);
        Assert.DoesNotContain("builtin-feed", post);
        Assert.Contains("[0-9a-f]{16}", post);
        var tmp = Read("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        Assert.Contains("d /var/lib/couchbox/store/feed 0755 root root -", tmp);
        Assert.Contains("d /var/lib/couchbox/apps/system 0755 root root -", tmp);
    }
}

public class TestOnlyKeysTests : FeedTestBase
{
    private readonly string _extra;
    private readonly ECDsa _testKey = FeedKit.NewKey();

    public TestOnlyKeysTests()
    {
        _extra = Path.Combine(Tmp.FullName, "extra-keys");
        StoreFeed.ResetTestKeysNoticeForTests();
        FeedKit.Trust(_extra, _testKey);
        Directory.CreateDirectory(Paths.StoreDir);
    }

    private AppsPaths With(Func<string, bool> ok) => Paths with { IsRootOwnedAndTight = ok };

    private void Conf(string text) => File.WriteAllText(Paths.StoreConfFile, text);

    private byte[] TestEnvelope(int serial) => FeedKit.Envelope(TestCatalog.Json(), _testKey, serial);

    [Fact]
    public void The_extra_dir_is_honoured_together_with_a_feed_base_by_load_and_refresh()
    {
        Conf($"FeedBase=http://127.0.0.1:9/f\nTestKeysDir={_extra}\n");
        var paths = With(_ => true);
        var lines = new List<string>();
        var keys = StoreFeed.KeysFor(paths, StoreConf.Load(paths.StoreConfFile), lines.Add);
        Assert.True(keys.TryGet(FeedKit.IdOf(_testKey), out _));
        Assert.True(keys.TryGet(FeedKit.IdOf(Key), out _));
        Assert.Single(lines);
        StoreFeed.KeysFor(paths, StoreConf.Load(paths.StoreConfFile), lines.Add);
        StoreFeed.Load(paths, lines.Add);
        Assert.Single(lines);
        PutLastGood(TestEnvelope(2));
        Assert.Equal(("feed", 2), (StoreFeed.Load(paths).Source, StoreFeed.Load(paths).Serial));
    }

    [Fact]
    public async Task The_refresher_accepts_a_feed_signed_by_an_extra_key()
    {
        Conf($"FeedBase=http://127.0.0.1:9/f\nTestKeysDir={_extra}\n");
        var http = new FakeFeedHttp();
        http.Replies[1] = new FeedHttpResult(200, TestEnvelope(1));
        var refresher = new StoreFeedRefresher(With(_ => true), http, null, _ => { });
        Assert.Equal("ok", await refresher.RefreshAsync());
    }

    [Fact]
    public void The_extra_dir_is_ignored_without_a_feed_base()
    {
        Conf($"TestKeysDir={_extra}\n");
        var paths = With(_ => true);
        var keys = StoreFeed.KeysFor(paths, StoreConf.Load(paths.StoreConfFile));
        Assert.False(keys.TryGet(FeedKit.IdOf(_testKey), out _));
        PutLastGood(TestEnvelope(2));
        Assert.Equal(0, StoreFeed.Load(paths).Serial);
    }

    [Fact]
    public void The_extra_dir_is_ignored_when_the_dir_or_a_key_file_fails_the_ownership_check()
    {
        Conf($"FeedBase=http://127.0.0.1:9/f\nTestKeysDir={_extra}\n");
        var lines = new List<string>();
        var dirBad = With(p => p != _extra);
        Assert.False(StoreFeed.KeysFor(dirBad, StoreConf.Load(Paths.StoreConfFile), lines.Add).TryGet(FeedKit.IdOf(_testKey), out _));
        Assert.Single(lines);
        var fileBad = With(p => !p.EndsWith(".pub.pem", StringComparison.Ordinal));
        Assert.False(StoreFeed.KeysFor(fileBad, StoreConf.Load(Paths.StoreConfFile), _ => { }).TryGet(FeedKit.IdOf(_testKey), out _));
    }

    [Fact]
    public void The_real_check_refuses_a_dir_writable_by_others_and_one_not_owned_by_root()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var dir = Path.Combine(Tmp.FullName, "real");
        Directory.CreateDirectory(dir);
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherWrite);
        Assert.False(TestKeys.RootOwnedAndTight(dir));
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var root = Environment.UserName == "root";
        Assert.Equal(root, TestKeys.RootOwnedAndTight(dir));
    }

    [Fact]
    public void The_conf_reads_an_absolute_test_keys_dir_only()
    {
        Conf("FeedBase=http://127.0.0.1:9/f\nTestKeysDir=relative/dir\n");
        Assert.Null(StoreConf.Load(Paths.StoreConfFile).TestKeysDir);
        Conf("FeedBase=http://127.0.0.1:9/f\nTestKeysDir=/abs/dir\n");
        Assert.Equal("/abs/dir", StoreConf.Load(Paths.StoreConfFile).TestKeysDir);
    }
}
