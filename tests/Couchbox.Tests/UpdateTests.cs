using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

public class SemVerTests
{
    [Theory]
    [InlineData("0.2.0", "0.2.1", -1)]
    [InlineData("0.2.1", "0.2.0", 1)]
    [InlineData("0.2.0", "0.2.0", 0)]
    [InlineData("0.9.9", "0.10.0", -1)]
    [InlineData("1.0.0", "0.99.99", 1)]
    [InlineData("0.2.10", "0.2.9", 1)]
    public void Compares_numerically(string a, string b, int expected)
    {
        Assert.True(SemVer.TryParse(a, out var left));
        Assert.True(SemVer.TryParse(b, out var right));
        Assert.Equal(expected, Math.Sign(left.CompareTo(right)));
    }

    [Theory]
    [InlineData("v0.2.1", true)]
    [InlineData("v10.20.30", true)]
    [InlineData("0.2.1", false)]
    [InlineData("v0.2", false)]
    [InlineData("v0.2.1-rc1", false)]
    [InlineData("v0.2.1+build", false)]
    [InlineData("v01.2.3", false)]
    [InlineData("V0.2.1", false)]
    [InlineData("v", false)]
    [InlineData("nightly", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_plain_tags_are_versions(string? tag, bool expected)
    {
        Assert.Equal(expected, SemVer.TryParseTag(tag, out _));
    }
}

public class ReleaseFeedTests
{
    private static string Asset(string name) =>
        $$"""{ "name": "{{name}}", "browser_download_url": "https://example.test/dl/{{name}}" }""";

    private static string Release(string tag, bool draft = false, bool prerelease = true, string target = "pc",
        bool sums = true, bool payload = true)
    {
        var assets = new List<string>();
        var version = tag.TrimStart('v');
        if (payload)
        {
            assets.Add(Asset($"couchbox-{version}-{target}-update.ext4.xz"));
        }

        assets.Add(Asset($"couchbox-{version}-{target}.img.xz"));
        if (sums)
        {
            assets.Add(Asset("SHA256SUMS.txt"));
        }

        var isDraft = draft ? "true" : "false";
        var isPre = prerelease ? "true" : "false";
        var list = string.Join(",", assets);
        return $$"""{ "tag_name": "{{tag}}", "draft": {{isDraft}}, "prerelease": {{isPre}}, "assets": [{{list}}] }""";
    }

    private static string Feed(params string[] releases) => "[" + string.Join(",", releases) + "]";

    private static SemVer V(string text)
    {
        Assert.True(SemVer.TryParse(text, out var version));
        return version;
    }

    [Fact]
    public void Prereleases_are_accepted()
    {
        var offer = ReleaseFeed.Select(Feed(Release("v0.2.1", prerelease: true)), V("0.2.0"), "pc");

        Assert.NotNull(offer);
        Assert.Equal(V("0.2.1"), offer.Version);
        Assert.Equal("couchbox-0.2.1-pc-update.ext4.xz", offer.PayloadName);
        Assert.EndsWith("/couchbox-0.2.1-pc-update.ext4.xz", offer.PayloadUrl);
        Assert.EndsWith("/SHA256SUMS.txt", offer.SumsUrl);
    }

    [Fact]
    public void Drafts_are_skipped()
    {
        var offer = ReleaseFeed.Select(
            Feed(Release("v0.3.0", draft: true), Release("v0.2.1")), V("0.2.0"), "pc");

        Assert.Equal(V("0.2.1"), offer!.Version);
    }

    [Fact]
    public void Tags_that_are_not_plain_versions_are_ignored()
    {
        var feed = Feed(
            Release("v0.9.0-rc1"),
            Release("0.8.0"),
            Release("nightly"),
            Release("v0.7"),
            Release("v0.2.1"));

        Assert.Equal(V("0.2.1"), ReleaseFeed.Select(feed, V("0.2.0"), "pc")!.Version);
        Assert.Single(ReleaseFeed.Parse(feed));
    }

    [Fact]
    public void Only_strictly_newer_versions_count()
    {
        var feed = Feed(Release("v0.2.0"), Release("v0.1.9"));

        Assert.Null(ReleaseFeed.Select(feed, V("0.2.0"), "pc"));
        Assert.NotNull(ReleaseFeed.Select(feed, V("0.1.9"), "pc"));
    }

    [Fact]
    public void The_newest_wins_and_compares_numerically()
    {
        var feed = Feed(Release("v0.2.9"), Release("v0.10.0"), Release("v0.3.0"));

        Assert.Equal(V("0.10.0"), ReleaseFeed.Select(feed, V("0.2.0"), "pc")!.Version);
    }

    [Fact]
    public void Releases_without_this_targets_payload_or_the_checksums_are_passed_over()
    {
        var feed = Feed(
            Release("v0.4.0", sums: false),
            Release("v0.3.0", payload: false),
            Release("v0.2.5", target: "pi4"),
            Release("v0.2.1"));

        Assert.Equal(V("0.2.1"), ReleaseFeed.Select(feed, V("0.2.0"), "pc")!.Version);
        Assert.Equal(V("0.2.5"), ReleaseFeed.Select(feed, V("0.2.0"), "pi4")!.Version);
    }

    [Fact]
    public void Failed_versions_can_be_left_out()
    {
        var feed = Feed(Release("v0.3.0"), Release("v0.2.1"));
        var skip = new HashSet<SemVer> { V("0.3.0") };

        Assert.Equal(V("0.2.1"), ReleaseFeed.Select(feed, V("0.2.0"), "pc", skip)!.Version);
        Assert.Equal(V("0.3.0"), ReleaseFeed.Select(feed, V("0.2.0"), "pc")!.Version);
    }

    [Fact]
    public void Plain_http_downloads_need_the_override()
    {
        var http = Feed(Release("v0.2.1")).Replace("https://", "http://");

        Assert.Null(ReleaseFeed.Select(http, V("0.2.0"), "pc"));
        Assert.NotNull(ReleaseFeed.Select(http, V("0.2.0"), "pc", allowHttp: true));
    }

    [Fact]
    public void A_feed_that_is_not_a_list_is_an_error()
    {
        Assert.Throws<FormatException>(() => ReleaseFeed.Parse("""{ "message": "rate limited" }"""));
        Assert.ThrowsAny<JsonException>(() => ReleaseFeed.Parse("not json"));
    }

    [Fact]
    public void Odd_entries_do_not_break_the_list()
    {
        var feed = """[ 3, null, { "tag_name": 7 }, { "tag_name": "v0.2.1", "assets": "nope" } ]""";

        var releases = ReleaseFeed.Parse(feed);

        Assert.Single(releases);
        Assert.Empty(releases[0].Assets);
    }
}

public class Sha256SumsTests
{
    private const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string B = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    [Fact]
    public void Parses_sha256sum_lines()
    {
        var sums = Sha256Sums.Parse($"{A}  couchbox-0.2.1-pc.img.xz\n{B} *couchbox-0.2.1-pc-update.ext4.xz\n");

        Assert.Equal(2, sums.Count);
        Assert.Equal(A, sums["couchbox-0.2.1-pc.img.xz"]);
        Assert.Equal(new string('b', 64), sums["couchbox-0.2.1-pc-update.ext4.xz"]);
    }

    [Fact]
    public void Tolerates_crlf_blank_lines_and_junk()
    {
        var sums = Sha256Sums.Parse($"\r\n# comment\r\n{A}  file.xz\r\nnot a hash  other.xz\r\n{A[..63]}  short.xz\r\n");

        Assert.Single(sums);
        Assert.Equal(A, sums["file.xz"]);
    }

    [Fact]
    public void Names_with_directories_are_not_bare_file_names()
    {
        var sums = Sha256Sums.Parse($"{A}  images/file.xz\n{A}  ../file.xz\n");

        Assert.Empty(sums);
    }

    [Fact]
    public void Compares_hex_ignoring_case()
    {
        Assert.True(Sha256Sums.Matches(A, A.ToUpperInvariant()));
        Assert.False(Sha256Sums.Matches(A, new string('c', 64)));
    }
}

public class HashingCopyTests
{
    [Fact]
    public async Task Hashes_what_it_copies_without_keeping_it()
    {
        var data = new byte[1_000_003];
        new Random(7).NextBytes(data);
        using var source = new MemoryStream(data);
        using var sink = new MemoryStream();
        long last = 0;

        var hash = await HashingCopy.CopyAsync(source, sink, total => last = total);

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(data)), hash);
        Assert.Equal(data, sink.ToArray());
        Assert.Equal(data.Length, last);
    }

    [Fact]
    public async Task A_stalled_source_is_cancelled()
    {
        using var source = new StalledStream();
        using var sink = new MemoryStream();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => HashingCopy.CopyAsync(source, sink, stall: TimeSpan.FromMilliseconds(50)));
    }

    private sealed class StalledStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }
}

public class UpdateConfTests
{
    [Fact]
    public void Reads_both_keys()
    {
        var conf = UpdateConf.Parse("""
            # test hook
            FeedUrl=http://10.0.2.2:8000/releases.json
            HealthTimeoutSec = 45
            """);

        Assert.Equal("http://10.0.2.2:8000/releases.json", conf.FeedUrl);
        Assert.Equal(45, conf.HealthTimeoutSec);
    }

    [Fact]
    public void Quotes_comments_and_unknown_keys()
    {
        var conf = UpdateConf.Parse("FeedUrl=\"https://example.test/r.json\"\nOther=1\n; nope\n\n");

        Assert.Equal("https://example.test/r.json", conf.FeedUrl);
        Assert.Null(conf.HealthTimeoutSec);
    }

    [Theory]
    [InlineData("HealthTimeoutSec=0")]
    [InlineData("HealthTimeoutSec=-5")]
    [InlineData("HealthTimeoutSec=99999")]
    [InlineData("HealthTimeoutSec=soon")]
    [InlineData("FeedUrl=file:///etc/passwd")]
    [InlineData("FeedUrl=not a url")]
    [InlineData("")]
    public void Bad_values_are_ignored(string text)
    {
        var conf = UpdateConf.Parse(text);

        Assert.Null(conf.FeedUrl);
        Assert.Null(conf.HealthTimeoutSec);
    }

    [Fact]
    public void A_missing_file_is_empty()
    {
        Assert.Equal(UpdateConf.Empty, UpdateConf.Load("/nonexistent/couchbox/update.conf"));
    }
}

public class StatusTextTests
{
    [Theory]
    [InlineData(UpdateState.Idle, null, 0, "")]
    [InlineData(UpdateState.Checking, null, 0, "Checking…")]
    [InlineData(UpdateState.UpToDate, null, 0, "Up to date")]
    [InlineData(UpdateState.Available, "0.2.1", 0, "Version 0.2.1 is ready")]
    [InlineData(UpdateState.Downloading, "0.2.1", 42, "Downloading… 42%")]
    [InlineData(UpdateState.Downloading, "0.2.1", 250, "Downloading… 100%")]
    [InlineData(UpdateState.Downloading, "0.2.1", 100, "Downloading… 100%")]
    [InlineData(UpdateState.Installing, "0.2.1", 0, "Installing…")]
    [InlineData(UpdateState.Saving, "0.2.1", 40, "Saving the update… this can take several minutes. Please don't unplug.")]
    [InlineData(UpdateState.Saving, "0.2.1", -1, "Saving the update… this can take several minutes. Please don't unplug.")]
    [InlineData(UpdateState.Verifying, "0.2.1", 0, "Verifying…")]
    [InlineData(UpdateState.Finishing, "0.2.1", 0, "Finishing the install… please don't unplug.")]
    [InlineData(UpdateState.Restarting, "0.2.1", 0, "Restarting to finish")]
    [InlineData(UpdateState.CheckFailed, null, 0, "Couldn't check right now. Try again later.")]
    [InlineData(UpdateState.InstallFailed, "0.2.1", 0, "Couldn't update right now. Try again later.")]
    [InlineData(UpdateState.RolledBack, "0.2.0", 0, "The last update didn't work, so Couchbox went back to version 0.2.0.")]
    public void Messages_are_plain_words(UpdateState state, string? version, int percent, string expected)
    {
        Assert.Equal(expected, StatusText.Message(new UpdateStatus(state, version, percent)));
    }

    [Fact]
    public void No_message_shows_linux_or_error_text()
    {
        var all = Enum.GetValues<UpdateState>()
            .Select(s => StatusText.Message(new UpdateStatus(s, "0.2.1", 5)));

        foreach (var text in all)
        {
            Assert.DoesNotContain("/", text);
            Assert.DoesNotContain("exit", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("slot", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("systemd", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData(StatusFile.Checking, UpdateState.Checking)]
    [InlineData(StatusFile.Downloading, UpdateState.Downloading)]
    [InlineData(StatusFile.Installing, UpdateState.Installing)]
    [InlineData(StatusFile.Saving, UpdateState.Saving)]
    [InlineData(StatusFile.Verifying, UpdateState.Verifying)]
    [InlineData(StatusFile.Finishing, UpdateState.Finishing)]
    [InlineData(StatusFile.Restarting, UpdateState.Restarting)]
    [InlineData(StatusFile.UpToDate, UpdateState.UpToDate)]
    [InlineData(StatusFile.CheckFailed, UpdateState.CheckFailed)]
    [InlineData(StatusFile.Failed, UpdateState.InstallFailed)]
    [InlineData("something-new", UpdateState.Idle)]
    public void Root_status_maps_to_a_screen_state(string file, UpdateState expected)
    {
        Assert.Equal(expected, new StatusFile { State = file }.ToStatus().State);
    }

    [Fact]
    public void A_live_progress_status_wins_and_a_dead_one_does_not()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var local = new UpdateStatus(UpdateState.Available, "0.2.1");
        var live = new StatusFile { State = StatusFile.Downloading, Percent = 10, UpdatedAt = now.ToUnixTimeSeconds() - 5 };
        var dead = new StatusFile { State = StatusFile.Downloading, Percent = 10, UpdatedAt = now.ToUnixTimeSeconds() - 600 };

        Assert.Equal(UpdateState.Downloading, StatusFile.Resolve(local, now.AddMinutes(-1), live, now).State);
        Assert.Equal(UpdateState.Available, StatusFile.Resolve(local, now.AddMinutes(-1), dead, now).State);
    }

    [Fact]
    public void A_finished_status_only_wins_if_it_is_newer_than_what_this_screen_did()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var local = new UpdateStatus(UpdateState.Available, "0.2.1");
        var done = new StatusFile { State = StatusFile.UpToDate, UpdatedAt = now.ToUnixTimeSeconds() - 60 };

        Assert.Equal(UpdateState.UpToDate, StatusFile.Resolve(local, now.AddMinutes(-5), done, now).State);
        Assert.Equal(UpdateState.Available, StatusFile.Resolve(local, now, done, now).State);
    }
}

public class UpdateRecordTests
{
    private static SemVer V(string text)
    {
        Assert.True(SemVer.TryParse(text, out var version));
        return version;
    }

    [Fact]
    public void Booting_the_pending_slot_is_a_trial_boot()
    {
        var state = new UpdateRecord { Pending = new PendingUpdate { Slot = "b", Version = "0.2.1" } };

        Assert.True(state.Reconcile("b", V("0.2.1")));
        Assert.NotNull(state.Pending);
    }

    [Fact]
    public void Booting_the_other_slot_means_it_rolled_back_and_the_version_is_remembered()
    {
        var state = new UpdateRecord { Pending = new PendingUpdate { Slot = "b", Version = "0.2.1" } };

        Assert.False(state.Reconcile("a", V("0.2.0")));

        Assert.Null(state.Pending);
        Assert.Equal(LastResult.RolledBack, state.LastResult!.Kind);
        Assert.Equal("0.2.1", state.LastResult.Version);
        Assert.Equal("0.2.0", state.LastResult.BackTo);
        Assert.Contains(V("0.2.1"), state.FailedVersions());
    }

    [Fact]
    public void Nothing_pending_changes_nothing()
    {
        var state = new UpdateRecord();

        Assert.False(state.Reconcile("a", V("0.2.0")));
        Assert.Null(state.LastResult);
        Assert.Empty(state.Failed);
    }

    [Fact]
    public void A_stale_record_for_the_same_slot_is_dropped_quietly()
    {
        var state = new UpdateRecord { Pending = new PendingUpdate { Slot = "a", Version = "0.2.1" } };

        Assert.False(state.Reconcile("a", V("0.2.0")));

        Assert.Null(state.Pending);
        Assert.Null(state.LastResult);
        Assert.Empty(state.Failed);
    }

    [Fact]
    public void Success_clears_pending_and_forgets_an_earlier_failure_of_that_version()
    {
        var state = new UpdateRecord
        {
            Pending = new PendingUpdate { Slot = "b", Version = "0.2.1" },
            Failed = ["0.2.1"],
        };

        state.Succeeded();

        Assert.Null(state.Pending);
        Assert.Equal(LastResult.Ok, state.LastResult!.Kind);
        Assert.Empty(state.Failed);
    }

    [Fact]
    public void State_round_trips_through_the_file()
    {
        var dir = Directory.CreateTempSubdirectory("couchbox-state-");
        try
        {
            var path = Path.Combine(dir.FullName, "update", "state.json");
            var state = new UpdateRecord
            {
                Pending = new PendingUpdate { Slot = "b", Version = "0.2.1" },
                Failed = ["0.2.0"],
            };

            state.Save(path);
            var loaded = UpdateRecord.Load(path);

            Assert.Equal("b", loaded.Pending!.Slot);
            Assert.Equal(new List<string> { "0.2.0" }, loaded.Failed);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void A_damaged_file_reads_as_empty()
    {
        var dir = Directory.CreateTempSubdirectory("couchbox-state-");
        try
        {
            var path = Path.Combine(dir.FullName, "state.json");
            File.WriteAllText(path, "{ not json");

            Assert.Null(UpdateRecord.Load(path).Pending);
        }
        finally
        {
            dir.Delete(true);
        }
    }
}

public class VersionInfoTests
{
    [Fact]
    public void Reads_the_version_file_then_os_release_then_zero()
    {
        var dir = Directory.CreateTempSubdirectory("couchbox-version-");
        try
        {
            var paths = new UpdatePaths
            {
                VersionFile = Path.Combine(dir.FullName, "version"),
                OsRelease = Path.Combine(dir.FullName, "os-release"),
            };

            Assert.Equal("0.0.0", VersionInfo.Read(paths).ToString());

            File.WriteAllText(paths.OsRelease, "ID=couchbox\nIMAGE_VERSION=0.1.5\n");
            Assert.Equal("0.1.5", VersionInfo.Read(paths).ToString());

            File.WriteAllText(paths.VersionFile, "0.2.0\n");
            Assert.Equal("0.2.0", VersionInfo.Read(paths).ToString());

            File.WriteAllText(paths.VersionFile, "garbage");
            Assert.Equal("0.1.5", VersionInfo.Read(paths).ToString());
        }
        finally
        {
            dir.Delete(true);
        }
    }
}

public class WaitHealthyTests
{
    [Fact]
    public async Task Healthy_when_the_launcher_answers()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK));

        Assert.True(await UpdaterCli.WaitHealthyAsync("http://127.0.0.1:8080/health", TimeSpan.FromSeconds(5), handler));
    }

    [Fact]
    public async Task Not_healthy_when_it_never_answers_before_the_timeout()
    {
        var handler = new StubHandler(_ => throw new HttpRequestException("refused"));

        Assert.False(await UpdaterCli.WaitHealthyAsync("http://127.0.0.1:8080/health", TimeSpan.Zero, handler));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
