using Couchbox.Launcher.Apps;
using Xunit;

namespace Couchbox.Tests;

public class PlexVaapiTests : PlexTestBase
{
    private readonly string _bundle;
    private readonly List<(string File, string[] Args)> _probes = [];
    private readonly List<string> _vaLog = [];

    public PlexVaapiTests()
    {
        _bundle = Path.Combine(Tmp.FullName, "bundle");
        Directory.CreateDirectory(Path.Combine(_bundle, "dri"));
        File.WriteAllText(Path.Combine(_bundle, "dri", "iHD_drv_video.so"), "driver");
        File.WriteAllText(Path.Combine(_bundle, "dri", "libigdgmm.so.12"), "gmm");
        File.WriteAllText(Path.Combine(_bundle, "vaprobe"), "probe");
        File.WriteAllText(Path.Combine(_bundle, "MANIFEST"), "manifest one\n");
    }

    private static readonly IReadOnlyDictionary<string, string> Env = new Dictionary<string, string> { ["HOME"] = "/h" };

    private PlexVaapi New(Func<bool, VaapiProbeResult> probe, string? vendor = "0x8086", string? bundle = null) => new(
        Apps,
        (file, args, _, _, _) =>
        {
            _probes.Add((file, args.ToArray()));
            return Task.FromResult(probe(args.Any(a => a.StartsWith("--env=LIBVA_DRIVERS_PATH=", StringComparison.Ordinal))));
        },
        bundle ?? _bundle,
        () => vendor,
        line => _vaLog.Add(line));

    private static VaapiProbeResult Good(string v = "ok vendor=\"x\" va=1.19 decode=h264,hevc") => new(0, v + "\n", false);

    private static VaapiProbeResult Bad(string v = "fail: vaInitialize: unknown libva error") => new(3, v + "\n", false);

    [Fact]
    public async Task A_stock_driver_that_works_changes_nothing_and_the_bundle_is_not_tried()
    {
        var va = New(bundled => bundled ? Good() : Good("ok stock"));
        Assert.False(await va.ChooseAsync(Env, true, default));
        var probe = Assert.Single(_probes);
        Assert.DoesNotContain(probe.Args, a => a.Contains("LIBVA", StringComparison.Ordinal));
        Assert.Contains("nothing changed", Assert.Single(_vaLog), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failing_stock_driver_and_a_working_bundled_one_selects_the_bundle()
    {
        var va = New(bundled => bundled ? Good() : Bad());
        Assert.True(await va.ChooseAsync(Env, true, default));
        Assert.Equal(2, _probes.Count);
        Assert.Contains($"--env=LIBVA_DRIVER_NAME=iHD", _probes[1].Args);
        Assert.Contains("--env=LIBVA_DRIVERS_PATH=" + PlexVaapi.DriversDir(Apps), _probes[1].Args);
        Assert.Contains("using the bundled Intel driver", Assert.Single(_vaLog), StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_both_fail_it_stays_as_before()
    {
        var va = New(_ => Bad());
        Assert.False(await va.ChooseAsync(Env, true, default));
        Assert.Equal(2, _probes.Count);
        Assert.Contains("software decoding", Assert.Single(_vaLog), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_probe_that_times_out_counts_as_failed()
    {
        var va = New(bundled => bundled ? new VaapiProbeResult(-1, "", true) : Bad());
        Assert.False(await va.ChooseAsync(Env, true, default));
        Assert.Contains("timed out", Assert.Single(_vaLog), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0x1002")] // AMD
    [InlineData("0x10de")] // NVIDIA
    [InlineData("0x1af4")] // virtual GPU
    [InlineData(null)] // no render node
    public async Task Anything_but_an_intel_render_node_is_never_probed_or_touched(string? vendor)
    {
        var va = New(_ => Good(), vendor);
        Assert.False(await va.ChooseAsync(Env, true, default));
        Assert.Empty(_probes);
        Assert.False(Directory.Exists(Path.Combine(PlexVaapi.TargetDir(Apps), "dri")));
    }

    [Fact]
    public async Task A_missing_or_incomplete_bundle_the_pi_images_case_is_never_probed()
    {
        Assert.False(await New(_ => Good(), bundle: Path.Combine(Tmp.FullName, "none")).ChooseAsync(Env, true, default));
        File.Delete(Path.Combine(_bundle, "vaprobe"));
        Assert.False(await New(_ => Good()).ChooseAsync(Env, true, default));
        Assert.Empty(_probes);
        Assert.False(Directory.Exists(PlexVaapi.TargetDir(Apps)));
    }

    [Fact]
    public async Task A_runner_that_throws_leaves_plex_as_before()
    {
        var va = new PlexVaapi(Apps, (_, _, _, _, _) => throw new InvalidOperationException("boom"), _bundle, () => "0x8086", line => _vaLog.Add(line));
        Assert.False(await va.ChooseAsync(Env, true, default));
        Assert.Contains("could not run", Assert.Single(_vaLog), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_bundle_is_copied_into_plex_data_and_refreshed_when_the_manifest_changes()
    {
        var va = New(_ => Bad());
        await va.ChooseAsync(Env, true, default);
        var target = PlexVaapi.TargetDir(Apps);
        Assert.Equal("driver", File.ReadAllText(Path.Combine(target, "dri", "iHD_drv_video.so")));
        Assert.Equal("gmm", File.ReadAllText(Path.Combine(target, "dri", "libigdgmm.so.12")));
        Assert.Equal("manifest one\n", File.ReadAllText(Path.Combine(target, "MANIFEST")));
        if (!OperatingSystem.IsWindows())
        {
            Assert.True(File.GetUnixFileMode(Path.Combine(target, "vaprobe")).HasFlag(UnixFileMode.UserExecute));
            Assert.True(File.GetUnixFileMode(Path.Combine(target, "dri", "iHD_drv_video.so")).HasFlag(UnixFileMode.UserExecute));
        }

        File.WriteAllText(Path.Combine(_bundle, "dri", "iHD_drv_video.so"), "driver two");
        File.WriteAllText(Path.Combine(_bundle, "MANIFEST"), "manifest two\n");
        await va.ChooseAsync(Env, true, default);
        Assert.Equal("driver two", File.ReadAllText(Path.Combine(target, "dri", "iHD_drv_video.so")));
        Assert.Equal("manifest two\n", File.ReadAllText(Path.Combine(target, "MANIFEST")));
        Assert.Empty(Directory.GetFiles(target, "*.new", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task The_verdict_is_written_next_to_the_copy_for_support()
    {
        await New(bundled => bundled ? Good() : Bad()).ChooseAsync(Env, true, default);
        var status = File.ReadAllText(Path.Combine(PlexVaapi.TargetDir(Apps), "status.txt"));
        Assert.Contains("using the bundled Intel driver", status, StringComparison.Ordinal);
    }

    [Fact]
    public void The_probe_runs_in_plexs_own_sandbox_with_the_same_installation_and_library_path()
    {
        var plain = PlexVaapi.ProbeArgs(Apps, false);
        Assert.Equal("run", plain[0]);
        Assert.Contains("--installation=couchbox", plain);
        Assert.Contains("--command=" + PlexVaapi.TargetDir(Apps) + "/vaprobe", plain);
        Assert.Contains("--env=LD_LIBRARY_PATH=/app/lib/:/app", plain);
        Assert.Equal(["tv.plex.PlexHTPC", "/dev/dri/renderD128"], plain[^2..]);
        Assert.DoesNotContain(plain, a => a.Contains("LIBVA", StringComparison.Ordinal));
        Assert.Contains(PlexVaapi.EnvArgs(Apps)[0], PlexVaapi.ProbeArgs(Apps, true));
    }

    [Fact]
    public void Only_the_two_driver_variables_are_added_to_plexs_own_start_and_only_when_asked()
    {
        var off = PlexApp.FlatpakArgs(false, Apps);
        var on = PlexApp.FlatpakArgs(false, Apps, bundledVaapi: true);
        Assert.Equal(off.Length + 2, on.Length);
        Assert.Equal(PlexVaapi.EnvArgs(Apps), on.Except(off).ToArray());
        Assert.Equal("tv.plex.PlexHTPC", on[^1]);
        Assert.Equal("--env=LIBVA_DRIVER_NAME=iHD", PlexVaapi.EnvArgs(Apps)[0]);
        Assert.StartsWith("--env=LIBVA_DRIVERS_PATH=" + Apps.PlexHomeDir + "/.var/app/tv.plex.PlexHTPC/vaapi/dri", PlexVaapi.EnvArgs(Apps)[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_plex_start_uses_the_bundled_driver_only_when_the_check_says_so()
    {
        var yes = new PlexPlayer(Runner, Input, Injector, Games, Apps, new RunGate(), Time, _ => { }, TimeSpan.FromHours(1), fileExists: _ => true,
            sound: Sound, x11Sockets: () => [], vaapi: New(bundled => bundled ? Good() : Bad()));
        Assert.Equal(PlexOutcome.Started, await yes.LaunchAsync());
        Assert.Equal([.. PlexVaapi.EnvArgs(Apps)], Runner.Started[0].Args.Where(a => a.StartsWith("--env=LIBVA", StringComparison.Ordinal)));
        yes.Dispose();

        var no = new PlexPlayer(Runner, Input, Injector, Games, Apps, new RunGate(), Time, _ => { }, TimeSpan.FromHours(1), fileExists: _ => true,
            sound: Sound, x11Sockets: () => [], vaapi: New(_ => Bad()));
        Assert.Equal(PlexOutcome.Started, await no.LaunchAsync());
        Assert.Equal(["--ambient-caps=-all", "--inh-caps=-all", "/usr/bin/flatpak", .. PlexApp.FlatpakArgs(false, Apps)], Runner.Started[1].Args);
        no.Dispose();
    }
}
