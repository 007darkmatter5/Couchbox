using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Share;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

public sealed class ClockTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

public sealed class FakeIntake : HttpMessageHandler
{
    public List<(string Path, string Body)> Requests { get; } = [];

    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
        (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));

    public int Count(string path) => Requests.Count(r => r.Path == path);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Assert.Equal("application/json", request.Content!.Headers.ContentType!.MediaType);
        Requests.Add((request.RequestUri!.AbsolutePath, await request.Content!.ReadAsStringAsync(cancellationToken)));
        Assert.Equal("couchbox-intake.lv426.cloud", request.RequestUri!.Host);
        return await Respond(request, cancellationToken);
    }

    public static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Status(HttpStatusCode code, int? retryAfter = null) =>
        (_, _) =>
        {
            var r = new HttpResponseMessage(code);
            if (retryAfter is not null)
            {
                r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfter.Value));
            }

            return Task.FromResult(r);
        };
}

public class ShareSendTests : IDisposable
{
    // The server's own patterns (Validation.cs).
    private static readonly Regex VersionRx = new("^[0-9]{1,3}\\.[0-9]{1,3}\\.[0-9]{1,3}\\z");
    private static readonly Regex ProcessRx = new("^[A-Za-z0-9._-]{1,64}\\z");
    private static readonly Regex SignalRx = new("^[A-Za-z0-9_]{1,16}\\z");
    private static readonly Regex TimestampRx = new("^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z\\z");

    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-send-");
    private readonly ClockTime _clock = new();
    private readonly FakeIntake _http = new();
    private string? _target = "pc";

    public void Dispose() => _tmp.Delete(true);

    private string P(params string[] parts) => Path.Combine([_tmp.FullName, .. parts]);

    private ShareContext Ctx(TimeSpan? timeout = null)
    {
        File.WriteAllText(P("version"), "0.4.3\n");
        return new ShareContext
        {
            Share = new ShareChoicePaths { Directory = P("share") },
            Update = new UpdatePaths { VersionFile = P("version"), OsRelease = P("os-release") },
            Diagnostics = new Couchbox.Launcher.Diagnostics.DiagnosticsPaths { ReportDir = P("diag") },
            Time = _clock,
            Handler = _http,
            Timeout = timeout ?? TimeSpan.FromSeconds(10),
            Target = () => _target,
        };
    }

    private ShareChoiceService Choice(ShareContext c) => new(c.Share, _clock);

    private ShareContext On()
    {
        var c = Ctx();
        Directory.CreateDirectory(c.Share.Directory);
        Choice(c).Accept();
        return c;
    }

    private static string[] Queued(ShareContext c) =>
        Directory.Exists(c.Share.QueueDir) ? Directory.GetFiles(c.Share.QueueDir).Select(Path.GetFileName).Order().ToArray()! : [];

    private static JsonObject Body(string json) => JsonNode.Parse(json)!.AsObject();

    private void Crash(ShareContext c, string reason = "launcher_crash", string excerpt = "boom", int? exit = null, string? sig = null,
        string? from = null, string? to = null) =>
        CrashRecorder.Record(c, reason, "couchbox-launcher", excerpt, exit, sig, from, to);

    // ---- off / missing: nothing at all

    [Fact]
    public async Task Off_or_missing_choice_makes_no_request_and_queues_nothing()
    {
        var missing = Ctx();
        var off = Ctx();
        Directory.CreateDirectory(off.Share.Directory);
        Choice(off).Accept();
        Choice(off).Decline();
        File.Delete(P("share", "choice.json"));

        foreach (var c in new[] { missing, off })
        {
            Crash(c);
            var sender = new ShareSender(c);
            sender.QueueHeartbeatNow();
            await sender.RunOnceAsync();
        }

        Assert.Empty(_http.Requests);
        Assert.False(Directory.Exists(missing.Share.QueueDir));
        Assert.False(Directory.Exists(off.Share.QueueDir));

        Choice(off).Decline();
        Crash(off);
        await new ShareSender(off).RunOnceAsync();
        Assert.Empty(_http.Requests);
        Assert.Empty(Queued(off));
    }

    [Fact]
    public async Task Item_queued_while_on_is_not_sent_after_sharing_is_turned_off()
    {
        var c = On();
        Crash(c);
        Choice(c).Decline();
        await new ShareSender(c).RunOnceAsync();
        Assert.Empty(_http.Requests);
        Assert.Single(Queued(c));
    }

    [Fact]
    public async Task Turning_sharing_off_mid_run_stops_before_the_next_send()
    {
        var c = On();
        Crash(c);
        _http.Respond = (_, _) =>
        {
            Choice(c).Decline();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        };
        await new ShareSender(c).RunOnceAsync();
        Assert.Single(_http.Requests);
        Assert.Equal(1, _http.Count("/v1/heartbeat"));
        Assert.Single(Queued(c).Where(n => n.StartsWith("crash-")));
    }

    // ---- payloads

    [Fact]
    public async Task Heartbeat_has_exactly_the_five_keys_and_valid_values()
    {
        var c = On();
        var id = Choice(c).Read()!.InstallId!;
        await new ShareSender(c).RunOnceAsync();

        var (path, json) = Assert.Single(_http.Requests);
        Assert.Equal("/v1/heartbeat", path);
        var body = Body(json);
        Assert.Equal(["installId", "machine", "sentAt", "version", "video"], body.Select(p => p.Key).Order().ToArray());
        Assert.Equal(id, body["installId"]!.GetValue<string>());
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.Equal("0.4.3", body["version"]!.GetValue<string>());
        Assert.Matches(VersionRx, body["version"]!.GetValue<string>());
        Assert.Equal("pc", body["machine"]!.GetValue<string>());
        Assert.Equal("software", body["video"]!.GetValue<string>());
        Assert.Matches(TimestampRx, body["sentAt"]!.GetValue<string>());
        Assert.Equal("2026-12-02T12:00:00Z", body["sentAt"]!.GetValue<string>());
        Assert.Empty(Queued(c).Where(n => n == "heartbeat.json"));
    }

    [Theory]
    [InlineData("Video path: Intel Quick Sync (VA-API iHD)", "quick_sync")]
    [InlineData("Video path: Intel Quick Sync", "quick_sync")]
    [InlineData("Video path: software only (virtual machine)", "software")]
    [InlineData("Video path: VM virtual GPU", "software")]
    [InlineData("Machine: Intel Quick Sync", "software")]
    [InlineData(null, "software")]
    public void Video_mapping(string? line, string expected)
    {
        var c = Ctx();
        if (line is not null)
        {
            Directory.CreateDirectory(P("diag"));
            File.WriteAllText(P("diag", "latest.txt"), "Machine: x\n" + line + "\nOther: y\n");
        }

        Assert.Equal(expected, SharePayload.Video(c));
    }

    [Theory]
    [InlineData("pc", "pc")]
    [InlineData("pi4", "pi4")]
    [InlineData("pi5", "pi5")]
    [InlineData(null, "unknown")]
    [InlineData("pi3", "unknown")]
    public void Machine_mapping(string? target, string expected)
    {
        _target = target;
        Assert.Equal(expected, SharePayload.Machine(Ctx()));
    }

    [Theory]
    [InlineData("0.4.3\n", "0.4.3")]
    [InlineData("garbage", "0.0.0")]
    [InlineData("1234.1.1", "0.0.0")]
    [InlineData(null, "0.0.0")]
    public void Version_is_x_y_z_or_zero(string? file, string expected)
    {
        var c = Ctx();
        if (file is null)
        {
            File.Delete(P("version"));
        }
        else
        {
            File.WriteAllText(P("version"), file);
        }

        Assert.Equal(expected, SharePayload.Version(c));
        Assert.Matches(VersionRx, SharePayload.Version(c));
    }

    [Fact]
    public async Task Crash_has_required_keys_only_plus_known_optionals()
    {
        var c = On();
        // One second apart so the queue order is the order written.
        Crash(c, "launcher_crash", "line", exit: 134, sig: "ABRT", from: "0.4.2", to: "0.4.3");
        _clock.Advance(TimeSpan.FromSeconds(1));
        Crash(c, "launcher_crash", "");
        _clock.Advance(TimeSpan.FromSeconds(1));
        Crash(c, "update_failed", "bad hash", from: "0.4.2", to: "0.4.3");
        _clock.Advance(TimeSpan.FromSeconds(1));
        Crash(c, "rolled_back", "went back", to: "0.4.3");
        var sender = new ShareSender(c);
        await sender.RunOnceAsync();
        // Our own limit is 3 crash posts an hour, so the fourth waits.
        Assert.Equal(3, _http.Count("/v1/crash"));
        _clock.Advance(TimeSpan.FromMinutes(61));
        await sender.RunOnceAsync();

        var crashes = _http.Requests.Where(r => r.Path == "/v1/crash").Select(r => Body(r.Body)).ToArray();
        Assert.Equal(4, crashes.Length);
        string[] required = ["excerpt", "installId", "machine", "process", "reason", "sentAt", "version", "video"];
        required = required.Order().ToArray();
        foreach (var b in crashes)
        {
            Assert.Matches(ProcessRx, b["process"]!.GetValue<string>());
            Assert.Matches(TimestampRx, b["sentAt"]!.GetValue<string>());
            Assert.True(Encoding.UTF8.GetByteCount(b["excerpt"]!.GetValue<string>()) <= 8192);
        }

        var first = crashes[0];
        Assert.Equal(required.Concat(["exitCode", "signal"]).Order().ToArray(), first.Select(p => p.Key).Order().ToArray());
        Assert.Equal(134, first["exitCode"]!.GetValue<int>());
        Assert.Matches(SignalRx, first["signal"]!.GetValue<string>());
        Assert.Equal(required, crashes[1].Select(p => p.Key).Order().ToArray());
        Assert.Equal("", crashes[1]["excerpt"]!.GetValue<string>());
        Assert.Equal(required.Concat(["fromVersion", "toVersion"]).Order().ToArray(), crashes[2].Select(p => p.Key).Order().ToArray());
        Assert.Equal(required.Concat(["toVersion"]).Order().ToArray(), crashes[3].Select(p => p.Key).Order().ToArray());
        Assert.Matches(VersionRx, crashes[2]["fromVersion"]!.GetValue<string>());
    }

    [Fact]
    public void Bad_crash_input_is_refused_or_left_out()
    {
        var c = On();
        Assert.Null(SharePayload.CrashFields(c, "nope", "couchbox-launcher", "x"));
        Assert.Null(SharePayload.CrashFields(c, "launcher_crash", "bad name!", "x"));
        var f = SharePayload.CrashFields(c, "update_failed", "p", "x", signal: "not valid!", fromVersion: "1.2", toVersion: "1.2.3")!;
        Assert.False(f.ContainsKey("signal"));
        Assert.False(f.ContainsKey("fromVersion"));
        Assert.Equal("1.2.3", f["toVersion"]!.GetValue<string>());
    }

    // ---- failures never propagate

    [Fact]
    public async Task Throwing_handler_keeps_the_item_and_backs_off_without_throwing()
    {
        var c = On();
        Crash(c);
        _http.Respond = (_, _) => throw new HttpRequestException("down");
        await new ShareSender(c).RunOnceAsync();
        Assert.Single(_http.Requests);
        Assert.Equal(2, Queued(c).Count(n => n.EndsWith(".json") && !n.StartsWith("send-")));

        // Still inside the backoff: no new request.
        _clock.Advance(TimeSpan.FromMinutes(4));
        await new ShareSender(c).RunOnceAsync();
        Assert.Single(_http.Requests);

        // 5 minutes passed: tries again; the backoff doubles.
        _clock.Advance(TimeSpan.FromMinutes(1.1));
        await new ShareSender(c).RunOnceAsync();
        Assert.Equal(2, _http.Requests.Count);
        Assert.Equal(600, ShareSendState.Load(c.Share.StateFile).BackoffSeconds);
    }

    [Fact]
    public async Task Timeout_is_swallowed_and_item_kept()
    {
        var c = Ctx(TimeSpan.FromMilliseconds(100));
        Directory.CreateDirectory(c.Share.Directory);
        Choice(c).Accept();
        _http.Respond = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };
        await new ShareSender(c).RunOnceAsync();
        Assert.Single(_http.Requests);
        Assert.True(File.Exists(Path.Combine(c.Share.QueueDir, "heartbeat.json")));
        Assert.Equal(300, ShareSendState.Load(c.Share.StateFile).BackoffSeconds);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(429)]
    public async Task Server_trouble_keeps_the_item(int code)
    {
        var c = On();
        _http.Respond = FakeIntake.Status((HttpStatusCode)code);
        await new ShareSender(c).RunOnceAsync();
        Assert.True(File.Exists(Path.Combine(c.Share.QueueDir, "heartbeat.json")));
        Assert.NotNull(ShareSendState.Load(c.Share.StateFile).NotBefore);
    }

    [Fact]
    public async Task Retry_after_is_honoured_when_longer_than_the_backoff()
    {
        var c = On();
        _http.Respond = FakeIntake.Status(HttpStatusCode.TooManyRequests, retryAfter: 7200);
        await new ShareSender(c).RunOnceAsync();
        Assert.Equal(_clock.Now.AddSeconds(7200), ShareSendState.Load(c.Share.StateFile).NotBefore);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(413)]
    [InlineData(415)]
    public async Task Rejected_items_are_dropped(int code)
    {
        var c = On();
        Crash(c);
        _http.Respond = FakeIntake.Status((HttpStatusCode)code);
        await new ShareSender(c).RunOnceAsync();
        Assert.Equal(2, _http.Requests.Count); // heartbeat, then the crash: a drop is not a backoff
        Assert.Empty(Queued(c).Where(n => n.StartsWith("crash-") || n == "heartbeat.json"));
    }

    [Fact]
    public async Task Accepted_items_are_deleted_and_backoff_resets()
    {
        var c = On();
        Crash(c);
        await new ShareSender(c).RunOnceAsync();
        Assert.Equal(2, _http.Requests.Count);
        Assert.Empty(Queued(c).Where(n => n.StartsWith("crash-") || n == "heartbeat.json"));
        var state = ShareSendState.Load(c.Share.StateFile);
        Assert.Equal(0, state.BackoffSeconds);
        Assert.Equal(_clock.Now, state.LastHeartbeatOk);
    }

    [Fact]
    public void Missing_or_unwritable_queue_does_not_throw()
    {
        var c = On();
        File.WriteAllText(c.Share.QueueDir, "a file where the folder should be");
        Crash(c);
        new ShareSender(c).QueueHeartbeatNow();
        Assert.True(File.Exists(c.Share.QueueDir));

        var blocked = new ShareContext
        {
            Share = new ShareChoicePaths { Directory = P("choice-file", "share") },
            Time = _clock,
            Handler = _http,
        };
        File.WriteAllText(P("choice-file"), "x");
        Crash(blocked);
        Assert.Empty(_http.Requests);
    }

    [Fact]
    public async Task Unwritable_queue_does_not_stop_run_once()
    {
        var c = On();
        File.WriteAllText(c.Share.QueueDir, "x");
        await new ShareSender(c).RunOnceAsync();
        Assert.Empty(_http.Requests);
    }

    // ---- when it sends

    [Fact]
    public async Task Heartbeat_is_daily_and_not_before()
    {
        var c = On();
        var sender = new ShareSender(c);
        await sender.RunOnceAsync();
        await sender.RunOnceAsync();
        Assert.Equal(1, _http.Count("/v1/heartbeat"));
        _clock.Advance(TimeSpan.FromHours(23));
        await sender.RunOnceAsync();
        Assert.Equal(1, _http.Count("/v1/heartbeat"));
        _clock.Advance(TimeSpan.FromHours(1.1));
        await sender.RunOnceAsync();
        Assert.Equal(2, _http.Count("/v1/heartbeat"));
    }

    [Fact]
    public async Task A_box_already_opted_in_with_an_id_sends_without_a_new_question()
    {
        var c = Ctx();
        Directory.CreateDirectory(c.Share.Directory);
        File.WriteAllText(c.Share.ChoiceFile,
            """{"sharing":true,"installId":"0123456789abcdef0123456789abcdef","changedAt":"2026-01-01T00:00:00Z"}""");
        await new ShareSender(c).RunOnceAsync();
        Assert.Equal(1, _http.Count("/v1/heartbeat"));
    }

    [Fact]
    public void Pressing_share_raises_accepted_and_a_new_heartbeat_replaces_a_pending_one()
    {
        var c = Ctx();
        Directory.CreateDirectory(c.Share.Directory);
        var s = Choice(c);
        var raised = 0;
        s.Accepted += () => raised++;
        s.Accept();
        Assert.Equal(1, raised);
        var sender = new ShareSender(c);
        sender.QueueHeartbeatNow();
        sender.QueueHeartbeatNow();
        Assert.Single(Queued(c), "heartbeat.json");
    }

    // ---- queue bounds

    [Fact]
    public void Queue_keeps_at_most_20_crashes_dropping_the_oldest()
    {
        var c = On();
        for (var i = 0; i < 25; i++)
        {
            Crash(c, excerpt: $"crash number {i}");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        var files = new ShareQueue(c).Crashes();
        Assert.Equal(20, files.Count);
        var texts = files.Select(f => ShareQueue.Read(f)!["excerpt"]!.GetValue<string>()).ToArray();
        Assert.DoesNotContain("crash number 4", texts);
        Assert.Contains("crash number 5", texts);
        Assert.Contains("crash number 24", texts);
    }

    [Fact]
    public async Task Crashes_older_than_14_days_are_dropped_unsent()
    {
        var c = On();
        Crash(c);
        _clock.Advance(TimeSpan.FromDays(14).Add(TimeSpan.FromMinutes(1)));
        await new ShareSender(c).RunOnceAsync();
        Assert.Equal(0, _http.Count("/v1/crash"));
        Assert.Empty(Queued(c).Where(n => n.StartsWith("crash-")));
    }

    [Fact]
    public async Task At_most_3_crash_posts_per_hour()
    {
        var c = On();
        for (var i = 0; i < 5; i++)
        {
            Crash(c, excerpt: $"c{i}");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        var sender = new ShareSender(c);
        await sender.RunOnceAsync();
        Assert.Equal(3, _http.Count("/v1/crash"));
        await sender.RunOnceAsync();
        Assert.Equal(3, _http.Count("/v1/crash"));
        _clock.Advance(TimeSpan.FromMinutes(61));
        await sender.RunOnceAsync();
        Assert.Equal(5, _http.Count("/v1/crash"));
    }

    [Fact]
    public async Task At_most_4_heartbeats_in_24_hours()
    {
        var c = On();
        var now = _clock.Now;
        new ShareSendState { HeartbeatTries = [now.AddHours(-5), now.AddHours(-4), now.AddHours(-3), now.AddHours(-2)] }
            .Save(c.Share.StateFile);
        await new ShareSender(c).RunOnceAsync();
        Assert.Equal(0, _http.Count("/v1/heartbeat"));
        _clock.Advance(TimeSpan.FromHours(20));
        await new ShareSender(c).RunOnceAsync();
        Assert.Equal(1, _http.Count("/v1/heartbeat"));
    }

    [Fact]
    public void Queue_files_are_private_and_names_have_no_secrets()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var c = On();
        Crash(c);
        var file = Assert.Single(new ShareQueue(c).Crashes());
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(c.Share.QueueDir));
        Assert.DoesNotContain(Choice(c).Read()!.InstallId!, File.ReadAllText(file));
    }

    // ---- stripper

    [Fact]
    public void Stripper_hides_secrets_addresses_and_ssids()
    {
        var text = string.Join('\n',
            "starting up",
            "wpa_supplicant PSK is abc",
            "Password=hunter2",
            "root:x shadow entry",
            "connect ssid MyHomeWifi ok",
            "SSID: Guest",
            "from 192.168.1.42 port 80",
            "peer fe80::1ff:fe23:4567:890a and 2001:db8::1 and ::1",
            "full 2001:0db8:85a3:0000:0000:8a2e:0370:7334 end",
            "mac aa:bb:cc:dd:ee:ff and AA-BB-CC-DD-EE-FF",
            "Foo::Bar happened at 12:34:56 version 0.4.3");
        var s = ExcerptStripper.Strip(text);
        var lines = s.Split('\n');
        Assert.Equal("starting up", lines[0]);
        Assert.Equal(ExcerptStripper.Hidden, lines[1]);
        Assert.Equal(ExcerptStripper.Hidden, lines[2]);
        Assert.Equal(ExcerptStripper.Hidden, lines[3]);
        Assert.DoesNotContain("MyHomeWifi", s);
        Assert.DoesNotContain("Guest", s);
        Assert.Equal("from [address] port 80", lines[4]);
        Assert.Equal("peer [address] and [address] and [address]", lines[5]);
        Assert.Equal("full [address] end", lines[6]);
        Assert.Equal("mac [address] and [address]", lines[7]);
        Assert.Equal("Foo::Bar happened at 12:34:56 version 0.4.3", lines[8]);
        Assert.Equal(9, lines.Length);
        Assert.Equal(string.Empty, ExcerptStripper.Strip(null));
    }

    [Fact]
    public void Stripper_truncation_keeps_the_end_within_8192_bytes()
    {
        var text = string.Join('\n', Enumerable.Range(0, 3000).Select(i => $"line {i} ééé"));
        var s = ExcerptStripper.Strip(text);
        Assert.True(Encoding.UTF8.GetByteCount(s) <= 8192);
        Assert.True(Encoding.UTF8.GetByteCount(s) > 8000);
        Assert.EndsWith("line 2999 ééé", s);
        Assert.DoesNotContain("line 0 ", s);
        Assert.DoesNotContain('�', s);
        Assert.Equal("abc", ExcerptStripper.KeepEnd("abc", 8192));
    }

    // ---- exit hooks

    private static Func<string, string?> Env(params (string, string)[] pairs)
    {
        var d = pairs.ToDictionary(p => p.Item1, p => p.Item2);
        return k => d.GetValueOrDefault(k);
    }

    private static readonly string Inv = new('a', 32);

    [Fact]
    public async Task Report_exit_with_sharing_off_records_nothing_and_returns_0()
    {
        var c = Ctx();
        var rc = await ReportExitCli.RunAsync(["launcher"], c,
            Env(("SERVICE_RESULT", "signal"), ("EXIT_CODE", "killed"), ("EXIT_STATUS", "KILL"), ("INVOCATION_ID", Inv)),
            _ => throw new InvalidOperationException("journal must not even be read"));
        Assert.Equal(0, rc);
        Assert.False(Directory.Exists(c.Share.QueueDir));
    }

    [Fact]
    public async Task Report_exit_launcher_killed_records_launcher_crash_with_signal()
    {
        var c = On();
        var rc = await ReportExitCli.RunAsync(["launcher"], c,
            Env(("SERVICE_RESULT", "signal"), ("EXIT_CODE", "killed"), ("EXIT_STATUS", "SIGKILL"), ("INVOCATION_ID", Inv)),
            id => Task.FromResult("started\nwifi password=abc\nfrom 10.0.0.5"));
        Assert.Equal(0, rc);
        var item = ShareQueue.Read(Assert.Single(new ShareQueue(c).Crashes()))!;
        Assert.Equal("launcher_crash", item["reason"]!.GetValue<string>());
        Assert.Equal("couchbox-launcher", item["process"]!.GetValue<string>());
        Assert.Equal("KILL", item["signal"]!.GetValue<string>());
        Assert.False(item.ContainsKey("exitCode"));
        var excerpt = item["excerpt"]!.GetValue<string>();
        Assert.Contains("[address]", excerpt);
        Assert.DoesNotContain("abc", excerpt);
        Assert.DoesNotContain("10.0.0.5", excerpt);
        Assert.False(item.ContainsKey("installId"));
        Assert.False(item.ContainsKey("sentAt"));
    }

    [Fact]
    public async Task Report_exit_launcher_exit_code_and_journal_failure()
    {
        var c = On();
        await ReportExitCli.RunAsync(["launcher"], c,
            Env(("SERVICE_RESULT", "exit-code"), ("EXIT_CODE", "exited"), ("EXIT_STATUS", "134"), ("INVOCATION_ID", Inv)),
            _ => throw new IOException("no journal"));
        var item = ShareQueue.Read(Assert.Single(new ShareQueue(c).Crashes()))!;
        Assert.Equal(134, item["exitCode"]!.GetValue<int>());
        Assert.Equal("", item["excerpt"]!.GetValue<string>());
    }

    [Fact]
    public async Task Report_exit_success_records_nothing()
    {
        var c = On();
        var rc = await ReportExitCli.RunAsync(["launcher"], c,
            Env(("SERVICE_RESULT", "success"), ("EXIT_CODE", "exited"), ("EXIT_STATUS", "0"), ("INVOCATION_ID", Inv)),
            _ => Task.FromResult("x"));
        Assert.Equal(0, rc);
        Assert.Empty(new ShareQueue(c).Crashes());
    }

    [Theory]
    [InlineData("exit-code", "exited", "1", false)] // handled failure: check failed, no update
    [InlineData("exit-code", "exited", "2", false)]
    [InlineData("exit-code", "exited", "70", true)] // UpdaterCli.UnhandledExit
    [InlineData("signal", "killed", "SEGV", true)]
    [InlineData("core-dump", "dumped", "ABRT", true)]
    [InlineData("watchdog", "killed", "ABRT", true)]
    [InlineData("timeout", "killed", "TERM", true)]
    [InlineData("success", "exited", "0", false)]
    public async Task Report_exit_updater_only_records_abnormal_ends(string result, string kind, string status, bool recorded)
    {
        Assert.Equal(70, UpdaterCli.UnhandledExit);
        var c = On();
        var rc = await ReportExitCli.RunAsync(["updater"], c,
            Env(("SERVICE_RESULT", result), ("EXIT_CODE", kind), ("EXIT_STATUS", status), ("INVOCATION_ID", Inv)),
            _ => Task.FromResult("log"));
        Assert.Equal(0, rc);
        var crashes = new ShareQueue(c).Crashes();
        Assert.Equal(recorded ? 1 : 0, crashes.Count);
        if (recorded)
        {
            var item = ShareQueue.Read(crashes[0])!;
            Assert.Equal("updater_crash", item["reason"]!.GetValue<string>());
            Assert.Equal("couchbox-updater", item["process"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task Report_exit_bad_arguments_still_return_0()
    {
        Assert.Equal(0, await ReportExitCli.RunAsync([], On()));
        Assert.Equal(0, await ReportExitCli.RunAsync(["nonsense"], On()));
    }

    // ---- updater records

    [Fact]
    public void Rollback_is_marked_unreported_once_and_cleared_by_the_caller()
    {
        var state = new UpdateRecord { Pending = new PendingUpdate { Slot = "b", Version = "0.4.3" } };
        Assert.False(state.Reconcile("a", new SemVer(0, 4, 2)));
        Assert.True(state.RollbackUnreported);
        Assert.Equal(LastResult.RolledBack, state.LastResult!.Kind);
        Assert.Equal("0.4.3", state.LastResult.Version);

        var json = JsonSerializer.Serialize(state);
        var again = JsonSerializer.Deserialize<UpdateRecord>(json)!;
        Assert.True(again.RollbackUnreported);
        again.RollbackUnreported = false;
        Assert.False(again.Reconcile("a", new SemVer(0, 4, 2))); // a later boot with nothing pending
        Assert.False(again.RollbackUnreported);
    }

    [Fact]
    public void Recorded_rollback_and_failed_update_carry_versions()
    {
        var c = On();
        CrashRecorder.Record(c, "rolled_back", "couchbox-updater", "update 0.4.3 did not stick; running 0.4.2",
            fromVersion: "0.4.2", toVersion: "0.4.3");
        CrashRecorder.Record(c, "update_failed", "couchbox-updater", "the download did not match its checksum",
            fromVersion: "0.4.2", toVersion: "0.4.3");
        var items = new ShareQueue(c).Crashes().Select(f => ShareQueue.Read(f)!).ToArray();
        Assert.Equal(["rolled_back", "update_failed"], items.Select(i => i["reason"]!.GetValue<string>()).Order().ToArray());
        Assert.All(items, i => Assert.Equal("0.4.2", i["fromVersion"]!.GetValue<string>()));
    }

    // ---- consent

    [Fact]
    public void Consent_text_is_exact_and_ascii()
    {
        Assert.Equal(
            [
                "If you say yes, this box sends anonymous information to help make Couchbox better. Only the person who makes Couchbox can see it.",
                "It goes over the internet to couchbox-intake.lv426.cloud: a short check-in about once a day, and a report if Couchbox or its updater crashes, or an update fails or is undone.",
                "This is not tied to your name. A random ID is used instead. The kind of machine (for example an Intel PC or a Pi 5) can still identify a box.",
                "What is sent: the random ID; the Couchbox version; whether this is a PC or a Pi, and which model; whether video is Intel Quick Sync or software only; the time it was sent; and crash details, with secrets and addresses removed.",
                "Never sent: Wi-Fi names or passwords, IP addresses, Plex server names, ROM or game titles, or the full Status hardware report.",
                "Stop sharing stops sending right away. Crash reports are kept 90 days, and a box's check-ins until it has not been seen for 180 days.",
            ],
            ShareChoiceModel.Consent);
        Assert.All(ShareChoiceModel.Consent, p => Assert.All(p, ch => Assert.True(ch < 128)));
        Assert.DoesNotContain(ShareChoiceModel.Consent, p => p.Contains("Nothing is sent yet") || p.Contains("would later"));
    }
}
