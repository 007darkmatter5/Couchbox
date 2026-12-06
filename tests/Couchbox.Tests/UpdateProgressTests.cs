using System.Diagnostics;
using System.Text;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A clock the test moves by hand.</summary>
public sealed class StepClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>A clock and timers the test drives by hand: nothing fires until <see cref="Tick"/>.</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate) { return _now; }
    }

    public int TimerCount
    {
        get { lock (_gate) { return _timers.Count; } }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state, dueTime != Timeout.InfiniteTimeSpan);
        lock (_gate) { _timers.Add(timer); }
        return timer;
    }

    /// <summary>Moves the clock forward, then fires every running timer once.</summary>
    public void Tick(TimeSpan by)
    {
        ManualTimer[] due;
        lock (_gate)
        {
            _now += by;
            due = [.. _timers.Where(t => t.Running)];
        }

        foreach (var t in due)
        {
            t.Fire();
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state, bool running) : ITimer
    {
        public bool Running { get; private set; } = running;

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Running = dueTime != Timeout.InfiniteTimeSpan;
            return true;
        }

        public void Dispose() => Running = false;

        public ValueTask DisposeAsync()
        {
            Running = false;
            return ValueTask.CompletedTask;
        }
    }
}

public class UpdateProgressTextTests
{
    [Fact]
    public void Saving_text_is_exact_and_adds_minutes_only_after_the_first_minute()
    {
        const string text = "Saving the update… this can take several minutes. Please don't unplug.";
        Assert.Equal(text, StatusText.Message(new UpdateStatus(UpdateState.Saving, "1", 10, 59)));
        Assert.Equal(text + " (1 min)", StatusText.Message(new UpdateStatus(UpdateState.Saving, "1", 10, 60)));
        Assert.Equal(text + " (7 min)", StatusText.Message(new UpdateStatus(UpdateState.Saving, "1", -1, 7 * 60 + 5)));
    }

    [Fact]
    public void A_stalled_write_says_the_stick_is_slow()
    {
        const string text = "Still saving… the USB stick is slow. Please don't unplug.";
        Assert.Equal(text, StatusText.Message(new UpdateStatus(UpdateState.Saving, "1", 10, 30, 60)));
        Assert.Equal(text + " (7 min)", StatusText.Message(new UpdateStatus(UpdateState.Saving, "1", 10, 7 * 60, 75)));
        Assert.StartsWith("Saving the update", StatusText.Message(new UpdateStatus(UpdateState.Saving, "1", 10, 30, 59)));
    }

    [Fact]
    public void The_bar_shows_only_for_a_known_download_or_saving_percent()
    {
        Assert.True(new UpdateStatus(UpdateState.Downloading, "1", 0).HasPercent);
        Assert.True(new UpdateStatus(UpdateState.Saving, "1", 0).HasPercent);
        Assert.False(new UpdateStatus(UpdateState.Saving, "1", -1).HasPercent);
        Assert.False(new UpdateStatus(UpdateState.Verifying, "1", 50).HasPercent);
        Assert.False(new UpdateStatus(UpdateState.Finishing, "1", 50).HasPercent);
    }

    [Theory]
    [InlineData(UpdateState.Downloading)]
    [InlineData(UpdateState.Installing)]
    [InlineData(UpdateState.Saving)]
    [InlineData(UpdateState.Verifying)]
    [InlineData(UpdateState.Finishing)]
    [InlineData(UpdateState.Restarting)]
    public void Every_install_phase_is_busy(UpdateState state)
    {
        Assert.True(new UpdateStatus(state).Busy);
        Assert.True(new StatusFile { State = state.ToString().ToLowerInvariant() }.IsActive);
    }

    [Fact]
    public void Status_file_round_trips_the_new_fields_and_old_files_still_read()
    {
        var file = System.Text.Json.JsonSerializer.Deserialize<StatusFile>(
            """{"state":"saving","version":"0.4.7","percent":42,"elapsedSeconds":130,"stalledSeconds":61,"updatedAt":5}""")!;
        var status = file.ToStatus();
        Assert.Equal(new UpdateStatus(UpdateState.Saving, "0.4.7", 42, 130, 61), status);

        var old = System.Text.Json.JsonSerializer.Deserialize<StatusFile>(
            """{"state":"installing","version":"0.4.6","percent":100,"updatedAt":5}""")!;
        Assert.Equal(UpdateState.Installing, old.ToStatus().State);
        Assert.Equal(0, old.ToStatus().StalledSeconds);
    }

    [Fact]
    public void A_fresh_saving_status_keeps_the_root_status_and_a_stale_one_does_not()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var local = new UpdateStatus(UpdateState.Checking);
        var root = new StatusFile { State = StatusFile.Saving, Percent = 5, UpdatedAt = now.ToUnixTimeSeconds() - 80 };

        Assert.Equal(UpdateState.Saving, StatusFile.Resolve(local, now.AddMinutes(-9), root, now).State);
        root.UpdatedAt = now.ToUnixTimeSeconds() - 91;
        // A dead root status falls back to the launcher's own Checking, which is 9 minutes old: it expires.
        Assert.Equal(UpdateState.CheckFailed, StatusFile.Resolve(local, now.AddMinutes(-9), root, now).State);
        Assert.Equal(UpdateState.Checking, StatusFile.Resolve(local, now.AddSeconds(-30), root, now).State);
    }
}

public class UncompressedSizeTests
{
    private const string A = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string B = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";

    private static readonly string Sums =
        $"{A}  couchbox-0.4.7-pc.img.xz\n{B}  couchbox-0.4.7-pc-update.ext4.xz\n" +
        "# uncompressed-size couchbox-0.4.7-pc-update.ext4.xz 1234567890\n" +
        "# uncompressed-size couchbox-0.4.7-pi4-update.ext4.xz 987654321\n";

    [Fact]
    public void The_old_parser_still_reads_only_hash_lines()
    {
        var sums = Sha256Sums.Parse(Sums);

        Assert.Equal(2, sums.Count);
        Assert.Equal(B, sums["couchbox-0.4.7-pc-update.ext4.xz"]);
    }

    [Fact]
    public void Sizes_come_from_the_comment_lines()
    {
        var sizes = Sha256Sums.ParseUncompressedSizes(Sums);

        Assert.Equal(2, sizes.Count);
        Assert.Equal(1234567890L, sizes["couchbox-0.4.7-pc-update.ext4.xz"]);
        Assert.Equal(987654321L, sizes["couchbox-0.4.7-pi4-update.ext4.xz"]);
    }

    [Fact]
    public void Missing_or_bad_size_lines_mean_unknown()
    {
        Assert.Empty(Sha256Sums.ParseUncompressedSizes($"{A}  file.xz\n"));
        Assert.Empty(Sha256Sums.ParseUncompressedSizes("# uncompressed-size file.xz abc\n# uncompressed-size file.xz 0\n"));
        Assert.Equal(5L, Sha256Sums.ParseUncompressedSizes("# uncompressed-size f.xz 5\r\n")["f.xz"]);
    }

    [Fact]
    public void The_ci_checksums_step_counts_only_hash_lines_and_writes_the_sizes()
    {
        var yml = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), ".github/workflows/image.yml"));
        Assert.DoesNotContain("wc -l < SHA256SUMS.txt", yml);
        Assert.Contains("grep -cE '^[0-9a-f]{64}  ' SHA256SUMS.txt)\" -eq 6", yml);
        Assert.Contains("xz --robot --list", yml);
        Assert.Contains("# uncompressed-size $(basename", yml);
    }
}

public class WriteProgressTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-wp-" + Guid.NewGuid().ToString("N"));
    private readonly StepClock _clock = new(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

    public WriteProgressTests() => Directory.CreateDirectory(Path.Combine(_dir, "sys", "sdb3"));

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Sys => Path.Combine(_dir, "sys");

    private void Sectors(long written) =>
        File.WriteAllText(Path.Combine(Sys, "sdb3", "stat"), $"10 0 80 5 20 0 {written} 7 0 1 2 0 0 0 0\n");

    [Fact]
    public void Percent_is_the_bytes_written_since_the_baseline_over_the_uncompressed_size()
    {
        Sectors(1000);
        var progress = new WriteProgress("/dev/sdb3", Sys, 10 * 512 * 100, _clock);
        Assert.True(progress.HasPercent);
        Assert.Equal(0, progress.Sample().Percent);

        Sectors(1000 + 250); // 250 of 1000 sectors
        Assert.Equal(25, progress.Sample().Percent);
        Sectors(1000 + 999);
        Assert.Equal(99, progress.Sample().Percent);
    }

    [Fact]
    public void Percent_is_clamped_to_99_until_the_install_says_it_is_done()
    {
        Sectors(0);
        var progress = new WriteProgress("/dev/sdb3", Sys, 512 * 100, _clock);
        Sectors(5000);
        Assert.Equal(99, progress.Sample().Percent);
        Sectors(0); // a counter that went backwards never gives a negative percent
        Assert.Equal(0, progress.Sample().Percent);
    }

    [Fact]
    public void Unknown_size_or_unreadable_counter_gives_no_percent()
    {
        Sectors(0);
        var noSize = new WriteProgress("/dev/sdb3", Sys, 0, _clock);
        Assert.False(noSize.HasPercent);
        Sectors(100);
        Assert.Equal(-1, noSize.Sample().Percent);

        var noStat = new WriteProgress("/dev/sdz9", Sys, 1000, _clock);
        Assert.False(noStat.CanRead);
        _clock.Advance(TimeSpan.FromMinutes(5));
        var sample = noStat.Sample();
        Assert.Equal(-1, sample.Percent);
        Assert.Equal(0, sample.StalledSeconds);
        Assert.Equal(300, sample.ElapsedSeconds);
    }

    [Fact]
    public void The_device_name_is_the_resolved_partition_name()
    {
        var link = Path.Combine(_dir, "by-uuid-thing");
        File.CreateSymbolicLink(link, "/dev/nvme0n1p3");
        Assert.Equal("nvme0n1p3", WriteProgress.PartitionName(link));
        Assert.Equal("mmcblk0p2", WriteProgress.PartitionName("/dev/mmcblk0p2"));
        Assert.Equal("sdb3", WriteProgress.PartitionName("/dev/sdb3"));
    }

    [Fact]
    public void Stalled_after_60_seconds_without_a_write_and_cleared_by_the_next_one()
    {
        Sectors(0);
        var progress = new WriteProgress("/dev/sdb3", Sys, 512 * 1000, _clock);
        progress.BeginSaving();

        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(0, progress.Sample().StalledSeconds);
        _clock.Advance(TimeSpan.FromSeconds(1));
        var stalled = progress.Sample();
        Assert.Equal(60, stalled.StalledSeconds);
        Assert.Equal(60, stalled.ElapsedSeconds);

        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(90, progress.Sample().StalledSeconds);

        Sectors(10);
        Assert.Equal(0, progress.Sample().StalledSeconds);
        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(0, progress.Sample().StalledSeconds);
    }
}

public class StatusWriterHeartbeatTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-hb-" + Guid.NewGuid().ToString("N"));

    public StatusWriterHeartbeatTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task The_status_stays_fresh_for_a_long_saving_phase()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var clock = new ManualClock(start);
        var writes = new List<long>();
        var path = Path.Combine(_dir, "status.json");
        var writer = new StatusWriter(path, clock, f => { lock (writes) { writes.Add(f.UpdatedAt); } });

        int Count()
        {
            lock (writes) { return writes.Count; }
        }

        static void WaitFor(Func<bool> condition, string what)
        {
            Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(60)), what);
        }

        writer.Set(StatusFile.Saving, "0.4.7", 10, 5, 0);
        using (writer.Heartbeat(TimeSpan.FromMilliseconds(10)))
        {
            WaitFor(() => clock.TimerCount > 0, "the heartbeat never started its timer");

            // 150 ticks of 2 s = 5 minutes on the clock, each tick waits for its write.
            for (var i = 0; i < 150; i++)
            {
                var before = Count();
                clock.Tick(TimeSpan.FromSeconds(2));
                WaitFor(() => Count() > before, "the heartbeat did not write after a tick");
            }
        }

        long[] stamps;
        lock (writes)
        {
            stamps = [.. writes];
        }

        Assert.True(stamps.Last() - stamps.First() >= 120, "the fake saving phase did not run long enough");
        for (var i = 1; i < stamps.Length; i++)
        {
            Assert.True(stamps[i] - stamps[i - 1] < StatusFile.StaleAfter.TotalSeconds);
        }

        var root = StatusFile.Read(path)!;
        var inside = DateTimeOffset.FromUnixTimeSeconds(root.UpdatedAt).AddSeconds(StatusFile.StaleAfter.TotalSeconds - 1);
        var resolved = StatusFile.Resolve(new UpdateStatus(UpdateState.Checking), start, root, inside);
        Assert.Equal(UpdateState.Saving, resolved.State);
        Assert.Equal(10, resolved.Percent);
    }
}

public class InstallerPhaseTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-inst-" + Guid.NewGuid().ToString("N"));

    public InstallerPhaseTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "sys", "sdb3"));
        Directory.CreateDirectory(Path.Combine(_dir, "run"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Handler(byte[] payload, string sums) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)
                ? new ByteArrayContent(Encoding.UTF8.GetBytes(sums))
                : new ByteArrayContent(payload);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }

    private async Task<(List<StatusFile> Seen, string Device, byte[] Raw, string Slot)> RunAsync(bool withSize)
    {
        var raw = new byte[3 * 1024 * 1024];
        new Random(7).NextBytes(raw.AsSpan(0, raw.Length / 2));
        var xz = Path.Combine(_dir, "payload.xz");
        var rawFile = Path.Combine(_dir, "payload.raw");
        File.WriteAllBytes(rawFile, raw);
        using (var p = Process.Start("xz", ["-kf", "-0", rawFile])!)
        {
            await p.WaitForExitAsync();
        }

        var compressed = File.ReadAllBytes(rawFile + ".xz");
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(compressed));
        var device = Path.Combine(_dir, "sdb3");
        var slotScript = Path.Combine(_dir, "slot");
        File.WriteAllText(slotScript, $$"""
            case "$1" in
              inactive) echo b ;;
              device) echo {{device}} ;;
              *) ;;
            esac
            """);
        File.WriteAllText(Path.Combine(_dir, "sys", "sdb3", "stat"), "0 0 0 0 0 0 0 0 0 0 0 0 0 0 0\n");

        var name = "couchbox-0.4.7-pc-update.ext4.xz";
        var sums = $"{hash}  {name}\n" + (withSize ? $"# uncompressed-size {name} {raw.Length}\n" : string.Empty);
        var seen = new List<StatusFile>();
        var writer = new StatusWriter(
            Path.Combine(_dir, "run", "status.json"),
            onWrite: f => { lock (seen) { seen.Add(new StatusFile { State = f.State, Percent = f.Percent, ElapsedSeconds = f.ElapsedSeconds, StalledSeconds = f.StalledSeconds }); } });
        var paths = new UpdatePaths { SlotHelper = slotScript };
        var installer = new Installer(
            new SlotHelper(paths), writer, new Handler(compressed, sums),
            Path.Combine(_dir, "sys"), pollEvery: TimeSpan.FromMilliseconds(20));
        var offer = new UpdateOffer(
            V("0.4.7"), name, "https://example.invalid/" + name, "https://example.invalid/SHA256SUMS.txt");
        var slot = await installer.InstallAsync(offer, false, _ => { }, CancellationToken.None);
        lock (seen)
        {
            return ([.. seen], device, raw, slot);
        }
    }

    private static SemVer V(string text)
    {
        Assert.True(SemVer.TryParse(text, out var version));
        return version;
    }

    private static List<string> Phases(List<StatusFile> seen)
    {
        var order = new List<string>();
        foreach (var f in seen.Where(f => f.State != string.Empty))
        {
            if (order.Count == 0 || order[^1] != f.State)
            {
                order.Add(f.State);
            }
        }

        return order;
    }

    [Fact]
    public async Task Phases_come_in_order_and_the_write_really_happened()
    {
        var (seen, device, raw, slot) = await RunAsync(withSize: true);

        Assert.Equal("b", slot);
        Assert.Equal(["downloading", "saving", "verifying", "finishing"], Phases(seen));
        Assert.Equal(raw, File.ReadAllBytes(device));
    }

    [Fact]
    public async Task Download_reaches_100_at_the_last_byte_before_saving_starts()
    {
        var (seen, _, _, _) = await RunAsync(withSize: true);

        var firstSaving = seen.FindIndex(f => f.State == StatusFile.Saving);
        var downloads = seen.Take(firstSaving).Where(f => f.State == StatusFile.Downloading).Select(f => f.Percent).ToList();
        Assert.Equal(100, downloads.Last());
        Assert.Equal(downloads.Order(), downloads);
        // The old cap held the bar at 99 until the whole write was done: 100 now comes before saving.
        Assert.Equal(1, downloads.Count(p => p == 100));
    }

    [Fact]
    public async Task Saving_with_a_known_size_has_a_percent_and_ends_at_100()
    {
        var (seen, _, _, _) = await RunAsync(withSize: true);

        var saving = seen.Where(f => f.State == StatusFile.Saving).ToList();
        Assert.All(saving.SkipLast(1), f => Assert.InRange(f.Percent, 0, 99));
        Assert.Equal(100, saving.Last().Percent);
    }

    [Fact]
    public async Task Saving_without_a_size_has_no_percent_and_never_guesses()
    {
        var (seen, _, _, _) = await RunAsync(withSize: false);

        var saving = seen.Where(f => f.State == StatusFile.Saving).ToList();
        Assert.NotEmpty(saving);
        Assert.All(saving, f => Assert.Equal(-1, f.Percent));
    }
}
