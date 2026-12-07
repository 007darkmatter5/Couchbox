using System.Net;
using System.Net.Http.Headers;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.5: the update check cannot hang, logs failures, caches the feed and says when GitHub is busy.</summary>
public sealed class UpdateCheckTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "couchbox-check-" + Guid.NewGuid().ToString("N"));
    private readonly UpdatePaths _paths;

    public UpdateCheckTests()
    {
        Directory.CreateDirectory(_dir);
        _paths = new UpdatePaths
        {
            VersionFile = Path.Combine(_dir, "version"),
            OsRelease = Path.Combine(_dir, "os-release"),
            StateDir = Path.Combine(_dir, "state"),
            StatusDir = Path.Combine(_dir, "status"),
            RunDir = Path.Combine(_dir, "run"),
        };
        File.WriteAllText(_paths.VersionFile, "0.2.0\n");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private const string Body = """
        [{ "tag_name": "v0.2.1", "draft": false, "prerelease": false, "assets": [
          { "name": "couchbox-0.2.1-pc-update.ext4.xz", "browser_download_url": "https://example.test/a" },
          { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.test/s" } ] }]
        """;

    private sealed class Stub(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class FuncChecker(Func<CancellationToken, Task<UpdateOffer?>> run) : IUpdateChecker
    {
        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellation) => run(cancellation);
    }

    private static HttpResponseMessage Ok(string etag = "\"abc\"")
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Body) };
        r.Headers.ETag = new EntityTagHeaderValue(etag);
        return r;
    }

    private string Cache => Path.Combine(_dir, "cache", "feed-cache.json");

    /// <summary>
    /// These tests are about the API-shaped feed and its ETag cache, so they say so: a FeedUrl in update.conf
    /// (here the real API address) turns the update list step off, exactly as before 0.6.13.
    /// The update list path has its own tests in UpdateListTests.
    /// </summary>
    private FeedClient Feed(Stub stub, List<string> log, TimeProvider? time = null, string? cache = "")
    {
        if (!File.Exists(_paths.ConfFile))
        {
            Directory.CreateDirectory(_paths.StateDir);
            File.WriteAllText(_paths.ConfFile, $"FeedUrl={FeedClient.DefaultFeed}\n");
        }

        return new(_paths, stub, cache == "" ? Cache : cache, time, log.Add);
    }

    // ---- 1. failures are logged ----

    [Fact]
    public async Task A_failed_check_logs_one_line_with_the_type_and_the_http_status()
    {
        var log = new List<string>();
        var service = new UpdateService(_paths,
            new FuncChecker(_ => throw new HttpRequestException("nope", null, HttpStatusCode.Forbidden)), log: log.Add);

        await service.CheckAsync();

        Assert.Equal(UpdateState.CheckFailed, service.Status.State);
        var line = Assert.Single(log);
        Assert.Equal("couchbox-update: check failed: HttpRequestException: HTTP 403: nope", line);
    }

    [Fact]
    public async Task A_failure_message_with_line_breaks_stays_one_line()
    {
        var log = new List<string>();
        var service = new UpdateService(_paths, new FuncChecker(_ => throw new InvalidOperationException("a\nb")), log: log.Add);

        await service.CheckAsync();

        Assert.Equal("couchbox-update: check failed: InvalidOperationException: a b", Assert.Single(log));
    }

    // ---- 2a. the watchdog ----

    [Fact]
    public async Task A_checker_that_ignores_its_token_ends_in_check_failed_and_is_not_busy()
    {
        var log = new List<string>();
        var never = new TaskCompletionSource<UpdateOffer?>();
        var service = new UpdateService(_paths, new FuncChecker(_ => never.Task),
            checkTimeout: TimeSpan.FromMilliseconds(100), log: log.Add);

        await service.CheckAsync();

        Assert.Equal(UpdateState.CheckFailed, service.Status.State);
        Assert.False(service.Busy);
        Assert.Contains("TimeoutException", Assert.Single(log));
    }

    [Fact]
    public async Task A_late_answer_from_an_abandoned_check_does_not_overwrite_a_newer_status()
    {
        var slow = new TaskCompletionSource<UpdateOffer?>();
        var calls = 0;
        var service = new UpdateService(_paths,
            new FuncChecker(_ => ++calls == 1 ? slow.Task : Task.FromResult<UpdateOffer?>(null)),
            checkTimeout: TimeSpan.FromMilliseconds(100), log: _ => { });

        await service.CheckAsync();
        Assert.Equal(UpdateState.CheckFailed, service.Status.State);
        await service.CheckAsync(); // pressed again straight away
        Assert.Equal(UpdateState.UpToDate, service.Status.State);

        slow.SetResult(null);
        await Task.Delay(50);
        Assert.Equal(UpdateState.UpToDate, service.Status.State);
    }

    // ---- 2b. "Checking" expires ----

    [Fact]
    public void A_local_checking_older_than_a_minute_ends_as_check_failed()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var local = new UpdateStatus(UpdateState.Checking);

        Assert.Equal(UpdateState.Checking, StatusFile.Resolve(local, now.AddSeconds(-59), null, now).State);
        var expired = StatusFile.Resolve(local, now.AddSeconds(-61), null, now);
        Assert.Equal(UpdateState.CheckFailed, expired.State);
        Assert.False(expired.Busy);
    }

    [Fact]
    public void A_dead_root_checking_after_update_now_ends_as_check_failed()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var local = new UpdateStatus(UpdateState.Checking);
        var root = new StatusFile { State = StatusFile.Checking, UpdatedAt = now.ToUnixTimeSeconds() - 100 };

        // Still live at 80 s; dead (older than StaleAfter) at 100 s and the local Checking is old too.
        root.UpdatedAt = now.ToUnixTimeSeconds() - 80;
        Assert.Equal(UpdateState.Checking, StatusFile.Resolve(local, now.AddSeconds(-95), root, now).State);
        root.UpdatedAt = now.ToUnixTimeSeconds() - 100;
        Assert.Equal(UpdateState.CheckFailed, StatusFile.Resolve(local, now.AddSeconds(-105), root, now).State);
    }

    [Fact]
    public void Refresh_repaints_when_checking_expires_with_the_clock()
    {
        var clock = new StepClock(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var service = new UpdateService(_paths, new FuncChecker(_ => Task.FromResult<UpdateOffer?>(null)), clock);
        var changes = 0;
        service.Changed += () => changes++;

        _ = service.UpdateNowAsync();
        Assert.Equal(UpdateState.Checking, service.Status.State);
        var before = changes;

        clock.Advance(TimeSpan.FromSeconds(61)); // beyond the request grace (30 s) and the 60 s expiry
        service.Refresh();

        Assert.True(service.Status.State is UpdateState.InstallFailed or UpdateState.CheckFailed);
        Assert.False(service.Busy);
        Assert.Equal(before + 1, changes);
        service.Refresh();
        Assert.Equal(before + 1, changes);
    }

    [Theory]
    [InlineData(StatusFile.UpToDate, UpdateState.UpToDate)]
    [InlineData(StatusFile.CheckFailed, UpdateState.CheckFailed)]
    [InlineData(StatusFile.RateLimited, UpdateState.RateLimited)]
    public void A_fast_finished_root_status_beats_a_local_checking_stamped_later_in_the_same_second(string rootState, UpdateState expected)
    {
        var second = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var root = new StatusFile { State = rootState, UpdatedAt = second.ToUnixTimeSeconds() };

        var shown = StatusFile.Resolve(new UpdateStatus(UpdateState.Checking), second.AddMilliseconds(700), root, second.AddSeconds(2));

        Assert.Equal(expected, shown.State);
    }

    [Fact]
    public void A_finished_root_status_older_than_the_local_checking_still_loses()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var root = new StatusFile { State = StatusFile.UpToDate, UpdatedAt = now.ToUnixTimeSeconds() - 5 };

        var shown = StatusFile.Resolve(new UpdateStatus(UpdateState.Checking), now, root, now.AddSeconds(1));

        Assert.Equal(UpdateState.Checking, shown.State);
    }

    [Fact]
    public async Task Update_now_then_a_fast_root_result_in_the_same_second_shows_up_to_date()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000).AddMilliseconds(700);
        var clock = new StepClock(start);
        var service = new UpdateService(_paths, new FuncChecker(_ => Task.FromResult<UpdateOffer?>(null)), clock);

        await service.UpdateNowAsync();
        Assert.Equal(UpdateState.Checking, service.Status.State);

        Directory.CreateDirectory(Path.GetDirectoryName(_paths.StatusFile)!);
        await File.WriteAllTextAsync(_paths.StatusFile, "{\"state\":\"up-to-date\",\"updatedAt\":1800000000}");
        clock.Advance(TimeSpan.FromMilliseconds(300));
        service.Refresh();

        Assert.Equal(UpdateState.UpToDate, service.Status.State);
    }

    // ---- 2c. timeouts ----

    [Fact]
    public async Task The_feed_client_has_a_timeout_and_the_installer_download_client_does_not()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), FeedClient.FeedTimeout);
        Assert.Equal(Timeout.InfiniteTimeSpan, FeedClient.CreateHttp().Timeout);
        Assert.Equal(TimeSpan.FromSeconds(30), FeedClient.CreateHttp(null, FeedClient.FeedTimeout).Timeout);
        var src = await File.ReadAllTextAsync(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Updates/Installer.cs"));
        Assert.Contains("FeedClient.CreateHttp(handler);", src);
    }

    // ---- 3a. ETag cache ----

    [Fact]
    public async Task A_200_is_cached_and_the_next_request_is_conditional_and_a_304_uses_the_cache()
    {
        var log = new List<string>();
        var calls = 0;
        var stub = new Stub(r =>
        {
            calls++;
            return calls == 1 ? Ok() : new HttpResponseMessage(HttpStatusCode.NotModified);
        });
        var feed = Feed(stub, log);

        var first = await feed.FindAsync(null, CancellationToken.None);
        var second = await feed.FindAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", first!.Version.ToString());
        Assert.Equal("0.2.1", second!.Version.ToString());
        Assert.False(stub.Requests[0].Headers.Contains("If-None-Match"));
        Assert.Equal("\"abc\"", stub.Requests[1].Headers.GetValues("If-None-Match").Single());
        Assert.Equal(["couchbox-update: feed 200", "couchbox-update: feed 304 (using cached feed)"], log);
        Assert.True(File.Exists(Cache));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(Cache)!, "*.tmp"));
    }

    [Fact]
    public async Task A_200_after_a_cache_logs_the_cached_etag_line()
    {
        var log = new List<string>();
        var feed = Feed(new Stub(_ => Ok("\"new\"")), log);
        await feed.FindAsync(null, CancellationToken.None);
        await feed.FindAsync(null, CancellationToken.None);

        Assert.Equal("couchbox-update: feed 200 (cached etag)", log[1]);
    }

    [Fact]
    public async Task A_cache_for_another_url_is_ignored()
    {
        var log = new List<string>();
        var stub = new Stub(_ => Ok());
        await Feed(stub, log).FindAsync(null, CancellationToken.None);
        Directory.CreateDirectory(_paths.StateDir);
        File.WriteAllText(_paths.ConfFile, "FeedUrl=https://other.test/feed\n");

        await Feed(stub, log).FindAsync(null, CancellationToken.None);

        Assert.False(stub.Requests[1].Headers.Contains("If-None-Match"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("{\"url\":null}")]
    public async Task A_corrupt_cache_behaves_as_no_cache(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Cache)!);
        File.WriteAllText(Cache, content);
        var stub = new Stub(_ => Ok());

        var offer = await Feed(stub, []).FindAsync(null, CancellationToken.None);

        Assert.NotNull(offer);
        Assert.False(stub.Requests[0].Headers.Contains("If-None-Match"));
    }

    [Fact]
    public async Task An_unwritable_cache_never_throws()
    {
        var blocker = Path.Combine(_dir, "file");
        File.WriteAllText(blocker, "x");

        var offer = await Feed(new Stub(_ => Ok()), [], cache: Path.Combine(blocker, "sub", "c.json"))
            .FindAsync(null, CancellationToken.None);

        Assert.NotNull(offer);
    }

    // ---- 3b. rate limit ----

    private static HttpResponseMessage Limited(HttpStatusCode code, Action<HttpResponseMessage> headers)
    {
        var r = new HttpResponseMessage(code) { Content = new StringContent("{}") };
        headers(r);
        return r;
    }

    [Theory]
    [InlineData(1, 1)]      // 1 s -> at least 1 minute
    [InlineData(60, 1)]
    [InlineData(61, 2)]     // ceiling
    [InlineData(420, 7)]
    [InlineData(99999, 60)] // capped
    public async Task A_403_with_no_requests_left_is_a_rate_limit_with_the_wait_rounded_up(int seconds, int minutes)
    {
        var clock = new StepClock(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        var reset = clock.GetUtcNow().ToUnixTimeSeconds() + seconds;
        var stub = new Stub(_ => Limited(HttpStatusCode.Forbidden, r =>
        {
            r.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0");
            r.Headers.TryAddWithoutValidation("X-RateLimit-Reset", reset.ToString());
        }));

        var e = await Assert.ThrowsAsync<FeedRateLimitedException>(() =>
            Feed(stub, [], clock).FindAsync(null, CancellationToken.None));

        Assert.Equal(minutes, e.RetryMinutes);
    }

    [Fact]
    public async Task A_429_with_retry_after_is_a_rate_limit()
    {
        var stub = new Stub(_ => Limited((HttpStatusCode)429, r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(130))));

        var e = await Assert.ThrowsAsync<FeedRateLimitedException>(() =>
            Feed(stub, []).FindAsync(null, CancellationToken.None));

        Assert.Equal(3, e.RetryMinutes);
    }

    [Fact]
    public async Task A_plain_403_stays_a_generic_http_error()
    {
        var stub = new Stub(_ => Limited(HttpStatusCode.Forbidden, r => r.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "12")));

        var e = await Assert.ThrowsAsync<HttpRequestException>(() => Feed(stub, []).FindAsync(null, CancellationToken.None));

        Assert.IsNotType<FeedRateLimitedException>(e);
        Assert.Equal(HttpStatusCode.Forbidden, e.StatusCode);
    }

    [Fact]
    public async Task Rate_limited_with_a_cache_uses_the_cached_feed_and_says_so()
    {
        var log = new List<string>();
        var calls = 0;
        var stub = new Stub(_ => ++calls == 1
            ? Ok()
            : Limited(HttpStatusCode.Forbidden, r => r.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "0")));
        var feed = Feed(stub, log);
        await feed.FindAsync(null, CancellationToken.None);

        var offer = await feed.FindAsync(null, CancellationToken.None);

        Assert.Equal("0.2.1", offer!.Version.ToString());
        Assert.Equal("couchbox-update: rate limited, retry in 60 min (using cached feed)", log[^1]);
    }

    // ---- 3c. friendly message ----

    [Fact]
    public async Task The_service_shows_rate_limited_as_not_busy_with_the_minutes_and_logs_it()
    {
        var log = new List<string>();
        var service = new UpdateService(_paths, new FuncChecker(_ => throw new FeedRateLimitedException(7)), log: log.Add);

        await service.CheckAsync();

        Assert.Equal(UpdateState.RateLimited, service.Status.State);
        Assert.False(service.Busy);
        Assert.Equal("GitHub is busy right now. Try again in 7 minutes.", service.Message);
        Assert.Equal("couchbox-update: rate limited, retry in 7 min", Assert.Single(log));
    }

    [Theory]
    [InlineData(1, "GitHub is busy right now. Try again in 1 minute.")]
    [InlineData(7, "GitHub is busy right now. Try again in 7 minutes.")]
    public void Status_text_for_rate_limited(int minutes, string expected) =>
        Assert.Equal(expected, StatusText.Message(new UpdateStatus(UpdateState.RateLimited, RetryMinutes: minutes)));

    [Fact]
    public void The_status_file_carries_the_minutes_and_old_files_still_read()
    {
        var file = System.Text.Json.JsonSerializer.Deserialize<StatusFile>(
            """{"state":"rate-limited","retryMinutes":12,"updatedAt":5}""")!;
        var status = file.ToStatus();
        Assert.Equal(UpdateState.RateLimited, status.State);
        Assert.Equal(12, status.RetryMinutes);
        Assert.False(file.IsActive);
        Assert.Contains("\"retryMinutes\":12", System.Text.Json.JsonSerializer.Serialize(file));

        var old = System.Text.Json.JsonSerializer.Deserialize<StatusFile>("""{"state":"check-failed","updatedAt":5}""")!;
        Assert.Equal(0, old.RetryMinutes);
        Assert.Equal(new UpdateStatus(UpdateState.Saving, "1", 2, 3, 4), new UpdateStatus(UpdateState.Saving, "1", 2, 3, 4, 0));
    }

    [Fact]
    public void A_finished_rate_limited_root_status_wins_when_newer_like_check_failed()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var local = new UpdateStatus(UpdateState.Checking);
        var root = new StatusFile { State = StatusFile.RateLimited, RetryMinutes = 4, UpdatedAt = now.ToUnixTimeSeconds() - 1 };

        var shown = StatusFile.Resolve(local, now.AddSeconds(-10), root, now);

        Assert.Equal(new UpdateStatus(UpdateState.RateLimited, RetryMinutes: 4), shown);
    }

    [Fact]
    public void The_status_writer_writes_the_minutes()
    {
        var path = Path.Combine(_dir, "status", "status.json");
        new StatusWriter(path).Set(StatusFile.RateLimited, retryMinutes: 9);

        var read = StatusFile.Read(path)!;
        Assert.Equal(StatusFile.RateLimited, read.State);
        Assert.Equal(9, read.RetryMinutes);
    }

    [Fact]
    public async Task The_updater_reports_a_rate_limit_as_a_status_and_not_a_crash()
    {
        var stub = new Stub(_ => Limited(HttpStatusCode.TooManyRequests, r => r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(5))));
        var src = await File.ReadAllTextAsync(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Updates/UpdaterCli.cs"));
        Assert.Contains("catch (FeedRateLimitedException e)", src);
        Assert.Contains("StatusFile.RateLimited, retryMinutes", src);
        Assert.NotEqual(UpdaterCli.UnhandledExit, 1);

        var feed = UpdaterCli.CreateFeed(_paths, stub);
        var e = await Assert.ThrowsAsync<FeedRateLimitedException>(() => feed.FindAsync(null, CancellationToken.None));
        Assert.Equal(5, e.RetryMinutes);
    }

    // ---- 3a. where the root updater's cache lives ----

    [Fact]
    public void The_root_updater_keeps_its_cache_in_the_status_dir_and_never_the_run_dir()
    {
        var feed = UpdaterCli.CreateFeed(_paths);

        Assert.Equal(Path.Combine(_paths.StatusDir, "feed-cache.json"), feed.CachePath);
        Assert.DoesNotContain(_paths.RunDir, feed.CachePath);
        Assert.Equal(Path.Combine(_paths.RunDir, "feed-cache.json"), _paths.LauncherFeedCacheFile);
        Assert.NotEqual(_paths.LauncherFeedCacheFile, _paths.RootFeedCacheFile);
        Assert.Equal("/run/couchbox-update/feed-cache.json", new UpdatePaths().RootFeedCacheFile);
        Assert.Equal("/run/couchbox/feed-cache.json", new UpdatePaths().LauncherFeedCacheFile);
    }

    [Fact]
    public void The_launcher_uses_the_run_dir_cache()
    {
        var program = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Program.cs"));
        Assert.Contains("cachePath: updatePaths.LauncherFeedCacheFile", program);
    }
}
