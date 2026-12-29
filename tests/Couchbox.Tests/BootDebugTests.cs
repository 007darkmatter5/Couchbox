using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// A scratch directory with a PATH that holds only the tools listed plus whatever fakes a test adds,
/// for running the image's shell scripts (kiosk, kiosk-session, couchbox-bootlog).
/// </summary>
public sealed class ScriptBox : IDisposable
{
    private static readonly string[] RealTools =
    [
        "bash", "cat", "head", "tail", "sed", "awk", "grep", "tr", "date", "mktemp", "cp", "mv", "rm",
        "ls", "chmod", "mkdir", "readlink", "basename", "dirname", "paste", "timeout", "uname",
        "id", "sleep", "cut", "sort", "wc", "mountpoint", "env", "touch", "seq", "iconv", "od",
        "kill", "curl", "sync", "stat", "printf", "true", "false", "sh",
    ];

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-bootdbg-");

    public ScriptBox()
    {
        Directory.CreateDirectory(Bin);
        foreach (var tool in RealTools)
        {
            var real = new[] { "/usr/bin", "/bin" }.Select(d => Path.Combine(d, tool)).FirstOrDefault(File.Exists);
            if (real is not null)
            {
                File.CreateSymbolicLink(Path.Combine(Bin, tool), real);
            }
        }
    }

    public static string Image(string relative) => Path.Combine(CollectorHarness.RepoRoot(), "image", relative);

    public static string Lib(string name) => Image("mkosi.extra/usr/lib/couchbox/" + name);

    public string Dir => _dir.FullName;

    public string Bin => Path.Combine(_dir.FullName, "bin");

    public string P(string relative) => Path.Combine(_dir.FullName, relative);

    public void Fake(string name, string body)
    {
        var path = Path.Combine(Bin, name);
        File.Delete(path);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public void Put(string relative, string content)
    {
        var path = P(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public (int Exit, string Out, string Err) Run(string script, Dictionary<string, string> env, int timeoutMs = 90_000, string? arg = null)
    {
        var info = new ProcessStartInfo("/bin/bash", arg is null ? [script] : [script, arg])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.Environment.Clear();
        info.Environment["PATH"] = Bin;
        info.Environment["TMPDIR"] = _dir.FullName;
        foreach (var (k, v) in env)
        {
            info.Environment[k] = v;
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutMs))
        {
            process.Kill(true);
            throw new TimeoutException(script + " did not finish");
        }

        process.WaitForExit();
        return (process.ExitCode, stdout.Result, stderr.Result);
    }

    public void Dispose()
    {
        try
        {
            _dir.Delete(true);
        }
        catch (IOException)
        {
        }
    }
}

public class KioskGraphicsTests : IDisposable
{
    private readonly ScriptBox _b = new();

    public KioskGraphicsTests()
    {
        // The fake cage records every start (and what the script decided) in the calls file, then behaves
        // like the cage-gpu body when it was started for the GPU. A software start just ends.
        _b.Fake("cage", "{ echo \"WLR=${WLR_RENDERER-unset} GL=${LIBGL_ALWAYS_SOFTWARE-unset} GPU=${COUCHBOX_GPU-unset}\"; } >> \"$TEST_OUT\"\n"
            + "if [ \"${COUCHBOX_GPU-}\" = 1 ]; then . \"$TEST_DIR/cage-gpu\"; fi");
        // By default a GPU cage shows its page at once and ends well.
        _b.Put("cage-gpu", ": > \"$COUCHBOX_PAGE_SHOWN\"\nexit 0\n");
        _b.Fake("systemd-detect-virt", "echo none; exit 1");
        _b.Put("cmdline", "BOOT_IMAGE=/vmlinuz root=/dev/sda2 quiet\n");
        _b.Put("os-release", "ID=couchbox\nIMAGE_VERSION=0.6.29\n");
    }

    public void Dispose() => _b.Dispose();

    private void Drm(params string[] drivers)
    {
        Directory.CreateDirectory(_b.P("drm"));
        for (var i = 0; i < drivers.Length; i++)
        {
            var dev = _b.P($"drm/card{i}/device");
            Directory.CreateDirectory(dev);
            Directory.CreateDirectory(_b.P($"sysdrv/{drivers[i]}"));
            File.CreateSymbolicLink(Path.Combine(dev, "driver"), _b.P($"sysdrv/{drivers[i]}"));
            // A connector entry next to the card must be ignored.
            Directory.CreateDirectory(_b.P($"drm/card{i}-HDMI-A-1/device"));
        }
    }

    private string GpuState => _b.P("data/graphics/gpu-failed");

    private Dictionary<string, string> Env() => new()
    {
        ["TEST_OUT"] = _b.P("decision"),
        ["TEST_DIR"] = _b.Dir,
        ["COUCHBOX_CAGE"] = _b.P("bin/cage"),
        ["COUCHBOX_CMDLINE_FILE"] = _b.P("cmdline"),
        ["COUCHBOX_GPU_FLAG"] = _b.P("gpu-on"),
        ["COUCHBOX_GPU_OFF_FLAG"] = _b.P("gpu-off"),
        ["COUCHBOX_RUN_DIR"] = _b.P("run/couchbox"),
        ["COUCHBOX_DRM_DIR"] = _b.P("drm"),
        ["COUCHBOX_GPU_STATE"] = GpuState,
        ["COUCHBOX_GFX_DETECT"] = _b.P("no-such-gfx-detect"),
        ["COUCHBOX_OS_RELEASE"] = _b.P("os-release"),
        ["COUCHBOX_PAGE_SHOWN"] = _b.P("run/couchbox/page-shown"),
        ["COUCHBOX_GPU_PAGE_TIMEOUT"] = "5",
        ["COUCHBOX_GPU_KILL_WAIT"] = "1",
    };

    private (string Calls, string Graphics, string Err) Kiosk(string? cmdline = null, bool flag = false, bool offFlag = false,
        Dictionary<string, string>? extra = null)
    {
        if (cmdline is not null)
        {
            _b.Put("cmdline", cmdline);
        }

        if (flag)
        {
            File.WriteAllText(_b.P("gpu-on"), "");
        }

        if (offFlag)
        {
            File.WriteAllText(_b.P("gpu-off"), "");
        }

        var env = Env();
        foreach (var (k, v) in extra ?? [])
        {
            env[k] = v;
        }

        var (exit, _, err) = _b.Run(ScriptBox.Lib("kiosk"), env);
        var decided = File.ReadAllText(_b.P("decision"));
        // A GPU cage that ends well after its page was shown makes the script exit non-zero on purpose.
        Assert.Equal(decided.TrimEnd().EndsWith("GPU=1") ? 1 : 0, exit);
        return (File.ReadAllText(_b.P("decision")), File.ReadAllLines(_b.P("run/couchbox/graphics"))[0], err);
    }

    private static int Starts(string calls) => calls.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;

    [Fact]
    public void Software_is_the_default_when_there_is_no_graphics_card_at_all()
    {
        var (decision, graphics, err) = Kiosk();
        Assert.Contains("WLR=pixman", decision);
        Assert.Contains("GL=1", decision);
        Assert.Contains("GPU=0", decision);
        Assert.Equal("renderer=software reason=auto driver=none virt=none", graphics);
        Assert.Contains("couchbox-kiosk: renderer=software reason=auto", err);
    }

    [Fact]
    public void Software_notes_the_virtualisation_that_was_detected()
    {
        _b.Fake("systemd-detect-virt", "echo kvm");
        Drm("virtio_gpu");
        Assert.Equal("renderer=software reason=auto driver=virtio_gpu virt=kvm", Kiosk().Graphics);
    }

    [Theory]
    [InlineData("i915")]
    [InlineData("xe")]
    public void Intel_graphics_pick_the_gpu_by_themselves(string driver)
    {
        Drm(driver);
        var (decision, graphics, err) = Kiosk();
        Assert.Contains("WLR=unset", decision);
        Assert.Contains("GL=unset", decision);
        Assert.Contains("GPU=1", decision);
        Assert.Equal($"renderer=gpu reason=auto driver={driver} virt=none", graphics);
        Assert.Contains($"couchbox-kiosk: renderer=gpu reason=auto driver={driver}", err);
    }

    [Theory]
    [InlineData("virtio_gpu")]
    [InlineData("bochs-drm")]
    [InlineData("amdgpu")]
    [InlineData("radeon")]
    [InlineData("nouveau")]
    [InlineData("simpledrm")]
    public void Every_other_driver_stays_on_software(string driver)
    {
        Drm(driver);
        var (decision, graphics, _) = Kiosk();
        Assert.Contains("GPU=0", decision);
        Assert.Equal($"renderer=software reason=auto driver={driver} virt=none", graphics);
    }

    [Fact]
    public void A_Raspberry_Pi_with_two_cards_stays_on_software_and_lists_both()
    {
        Drm("v3d", "vc4");
        Assert.Equal("renderer=software reason=auto driver=v3d,vc4 virt=none", Kiosk().Graphics);
    }

    [Fact]
    public void Intel_next_to_another_card_still_picks_the_gpu()
    {
        Drm("i915", "virtio_gpu");
        Assert.Equal("renderer=gpu reason=auto driver=i915,virtio_gpu virt=none", Kiosk().Graphics);
    }

    [Fact]
    public void The_kernel_command_line_word_turns_the_gpu_on()
    {
        var (decision, graphics, err) = Kiosk("root=/dev/sda2 couchbox.gpu=1 quiet\n");
        Assert.Contains("WLR=unset", decision);
        Assert.Contains("GL=unset", decision);
        Assert.Contains("GPU=1", decision);
        Assert.Equal("renderer=gpu reason=cmdline driver=none virt=none", graphics);
        Assert.Contains("couchbox-kiosk: renderer=gpu reason=cmdline", err);
    }

    [Theory]
    [InlineData("couchbox.gpu=10")]
    [InlineData("xcouchbox.gpu=1")]
    [InlineData("couchbox.gpu=01")]
    public void Only_the_exact_word_counts(string cmdline)
    {
        Assert.StartsWith("renderer=software reason=auto", Kiosk(cmdline + "\n").Graphics);
    }

    [Fact]
    public void The_flag_file_turns_the_gpu_on()
    {
        var (decision, graphics, _) = Kiosk(flag: true);
        Assert.Contains("GPU=1", decision);
        Assert.Contains("WLR=unset", decision);
        Assert.Equal("renderer=gpu reason=flagfile driver=none virt=none", graphics);
    }

    [Fact]
    public void The_command_line_off_word_beats_the_on_flag_and_Intel_graphics()
    {
        Drm("i915");
        var (decision, graphics, _) = Kiosk("quiet couchbox.gpu=0\n", flag: true);
        Assert.Contains("GPU=0", decision);
        Assert.Equal("renderer=software reason=cmdline-off driver=i915 virt=none", graphics);
    }

    [Fact]
    public void The_off_flag_file_beats_the_on_flag_the_command_line_and_Intel_graphics()
    {
        Drm("i915");
        var (decision, graphics, _) = Kiosk("quiet couchbox.gpu=1\n", flag: true, offFlag: true);
        Assert.Contains("GPU=0", decision);
        Assert.Equal("renderer=software reason=flagfile-off driver=i915 virt=none", graphics);
    }

    [Fact]
    public void The_command_line_off_word_beats_the_off_flag_file()
    {
        Assert.StartsWith("renderer=software reason=cmdline-off", Kiosk("couchbox.gpu=0\n", offFlag: true).Graphics);
    }

    [Fact]
    public void A_remembered_failure_for_this_version_keeps_the_gpu_off_even_with_the_on_flag()
    {
        Drm("i915");
        _b.Put("data/graphics/gpu-failed", "version=0.6.29\nfailed=page\ntime=2026-12-09T10:00:00Z\n");
        var (decision, graphics, err) = Kiosk("couchbox.gpu=1\n", flag: true);
        Assert.Contains("GPU=0", decision);
        Assert.Equal("renderer=software reason=fallback driver=i915 virt=none failed=page", graphics);
        Assert.Contains("failed=page", err);
        Assert.True(File.Exists(GpuState));
    }

    [Fact]
    public void A_failure_from_another_version_is_ignored_and_the_file_removed()
    {
        Drm("i915");
        _b.Put("data/graphics/gpu-failed", "version=0.6.28\nfailed=page\ntime=2026-12-09T10:00:00Z\n");
        var (decision, graphics, _) = Kiosk();
        Assert.Contains("GPU=1", decision);
        Assert.Equal("renderer=gpu reason=auto driver=i915 virt=none", graphics);
        Assert.False(File.Exists(GpuState));
    }

    [Fact]
    public void A_cage_that_ends_at_once_on_the_gpu_is_remembered_and_the_next_start_is_software()
    {
        Drm("i915");
        _b.Put("cage-gpu", "exit 3\n");
        var (decision, graphics, err) = Kiosk();
        var lines = decision.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Equal("WLR=unset GL=unset GPU=1", lines[0]);
        Assert.Equal("WLR=pixman GL=1 GPU=0", lines[1]);
        Assert.Equal("renderer=software reason=fallback driver=i915 virt=none failed=cage-exit", graphics);
        var state = File.ReadAllText(GpuState);
        Assert.Contains("version=0.6.29\n", state);
        Assert.Contains("failed=cage-exit\n", state);
        Assert.Contains("time=", state);
        Assert.Contains("couchbox-kiosk: gpu failed", err);
        Assert.Contains("switching to software", err);
    }

    [Fact]
    public void A_page_that_never_shows_kills_the_whole_cage_group_and_lands_on_software()
    {
        Drm("i915");
        // cage with a child that would live for a long time, like kiosk-session and Chromium.
        _b.Put("cage-gpu", "sleep 60 &\necho $! > \"$TEST_DIR/child.pid\"\nsleep 60\n");
        var (decision, graphics, err) = Kiosk(extra: new() { ["COUCHBOX_GPU_PAGE_TIMEOUT"] = "0.4" });
        Assert.Equal(2, Starts(decision));
        Assert.Equal("renderer=software reason=fallback driver=i915 virt=none failed=page", graphics);
        Assert.Contains("failed=page", File.ReadAllText(GpuState));
        Assert.Contains("page not shown in 0.4 s", err);
        var stat = $"/proc/{File.ReadAllText(_b.P("child.pid")).Trim()}/stat";
        Assert.True(!File.Exists(stat) || File.ReadAllText(stat).Split(')').Last().TrimStart().StartsWith('Z'), "the child of cage is still running");
    }

    [Fact]
    public void A_page_that_shows_keeps_the_gpu_and_writes_no_failure()
    {
        Drm("i915");
        _b.Put("cage-gpu", ": > \"$COUCHBOX_PAGE_SHOWN\"\nsleep 0.5\nexit 0\n");
        var (decision, graphics, _) = Kiosk(extra: new() { ["COUCHBOX_PAGE_SHOWN"] = _b.P("run/page-shown") });
        Assert.Equal(1, Starts(decision));
        Assert.Equal("renderer=gpu reason=auto driver=i915 virt=none", graphics);
        Assert.False(File.Exists(GpuState));
        Assert.False(File.Exists(_b.P("run/couchbox/gpu-failed")));
    }

    [Fact]
    public void The_second_cage_exit_after_the_page_was_shown_is_a_crash_loop()
    {
        Drm("i915");
        _b.Put("run/couchbox/gpu-exits", "x\n");
        _b.Put("run/couchbox/page-shown", "5\n");
        _b.Put("cage-gpu", "exit 1\n");
        var (decision, graphics, _) = Kiosk();
        Assert.Equal(2, Starts(decision));
        Assert.Equal("renderer=software reason=fallback driver=i915 virt=none failed=cage-crashloop", graphics);
        Assert.Contains("failed=cage-crashloop", File.ReadAllText(GpuState));
    }

    [Fact]
    public void A_virtio_card_reports_the_virtio_child_driver_and_stays_on_software()
    {
        var dev = _b.P("drm/card0/device");
        Directory.CreateDirectory(Path.Combine(dev, "virtio0"));
        Directory.CreateDirectory(_b.P("sysdrv/virtio-pci"));
        Directory.CreateDirectory(_b.P("sysdrv/virtio_gpu"));
        File.CreateSymbolicLink(Path.Combine(dev, "driver"), _b.P("sysdrv/virtio-pci"));
        File.CreateSymbolicLink(Path.Combine(dev, "virtio0", "driver"), _b.P("sysdrv/virtio_gpu"));
        var (decision, graphics, _) = Kiosk();
        Assert.Contains("GPU=0", decision);
        Assert.Equal("renderer=software reason=auto driver=virtio_gpu virt=none", graphics);
    }

    [Fact]
    public void A_first_cage_exit_with_status_zero_after_the_page_was_shown_still_exits_non_zero()
    {
        Drm("i915");
        _b.Put("run/couchbox/page-shown", "5\n");
        _b.Put("cage-gpu", "exit 0\n");
        var (exit, _, _) = _b.Run(ScriptBox.Lib("kiosk"), Env());
        Assert.NotEqual(0, exit);
        Assert.Single(File.ReadAllLines(_b.P("run/couchbox/gpu-exits")));
        Assert.False(File.Exists(GpuState));
    }

    [Fact]
    public void The_first_cage_exit_after_the_page_was_shown_is_only_counted()
    {
        Drm("i915");
        _b.Put("run/couchbox/page-shown", "5\n");
        _b.Put("cage-gpu", "exit 1\n");
        var (exit, _, _) = _b.Run(ScriptBox.Lib("kiosk"), Env());
        Assert.Equal(1, exit);
        Assert.Single(File.ReadAllLines(_b.P("run/couchbox/gpu-exits")));
        Assert.False(File.Exists(GpuState));
        Assert.Equal("renderer=gpu reason=auto driver=i915 virt=none", File.ReadAllText(_b.P("run/couchbox/graphics")).TrimEnd());
    }

    [Fact]
    public void An_unwritable_state_folder_never_stops_the_kiosk()
    {
        Drm("i915");
        _b.Put("cage-gpu", "exit 3\n");
        // The state path sits under a plain file, so it can't be created; the per-boot copy still sends us to software.
        _b.Put("blocker", "");
        var (decision, graphics, _) = Kiosk(extra: new() { ["COUCHBOX_GPU_STATE"] = _b.P("blocker/graphics/gpu-failed") });
        Assert.Equal(2, Starts(decision));
        Assert.Equal("renderer=software reason=fallback driver=i915 virt=none failed=cage-exit", graphics);
    }
}

public class KioskSessionTests : IDisposable
{
    private readonly ScriptBox _b = new();

    public KioskSessionTests()
    {
        // Since 0.4.6 the session must not wait for /health (the splash page does); any curl call is recorded.
        _b.Fake("curl", "echo called >> \"$TEST_DIR/curl-calls\"; exit 0");
        _b.Fake("sleep", "exit 0");
        // The fake foot records its arguments and when it was started.
        _b.Fake("foot", "printf '%s\\n' \"$@\" > \"$TEST_DIR/foot-args\"; echo \"$COUCHBOX_SPLASH_START\" > \"$TEST_DIR/foot-start\"");
        // Records its arguments per call; the third call stops the (otherwise endless) session.
        // It first waits a moment for the (background) foot to have started.
        _b.Fake("chromium", "for _i in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15 16 17 18 19 20; do [ -e \"$TEST_DIR/foot-args\" ] && break; /bin/sleep 0.1; done; [ -e \"$TEST_DIR/foot-args\" ] && echo yes >> \"$TEST_DIR/foot-first\"; n=$(ls \"$TEST_DIR\"/call-* 2>/dev/null | wc -l); n=$((n+1)); printf '%s\\n' \"$@\" > \"$TEST_DIR/call-$n\"; printf '%s\\n' \"$XDG_CONFIG_HOME\" \"$XDG_CACHE_HOME\" > \"$TEST_DIR/xenv-$n\"; if [ \"$n\" -ge \"${STOP_AT:-1}\" ]; then kill $PPID; fi");
        Directory.CreateDirectory(_b.P("calls"));
        Directory.CreateDirectory(_b.P("xdg"));
    }

    public void Dispose() => _b.Dispose();

    private (string[][] Calls, string Err) Session(string gpu, int stopAt, string? foot = null)
    {
        _b.Put("uptime", "100.25 400.00\n");
        var env = new Dictionary<string, string>
        {
            ["TEST_DIR"] = _b.P("calls"),
            ["STOP_AT"] = stopAt.ToString(),
            ["COUCHBOX_CHROMIUM"] = _b.P("bin/chromium"),
            ["COUCHBOX_CURL"] = _b.P("bin/curl"),
            ["COUCHBOX_FOOT"] = foot ?? _b.P("bin/foot"),
            ["COUCHBOX_SPLASH"] = ScriptBox.Lib("couchbox-splash"),
            ["COUCHBOX_UPTIME_FILE"] = _b.P("uptime"),
            ["COUCHBOX_DRM_DIR"] = _b.P("no-drm"),
            ["COUCHBOX_RUN_DIR"] = _b.P("run"),
            ["XDG_RUNTIME_DIR"] = _b.P("xdg"),
        };
        if (gpu.Length > 0)
        {
            env["COUCHBOX_GPU"] = gpu;
        }

        var (_, _, err) = _b.Run(ScriptBox.Lib("kiosk-session"), env);
        var calls = Directory.GetFiles(_b.P("calls"), "call-*").OrderBy(f => f)
            .Select(f => File.ReadAllLines(f)).ToArray();
        return (calls, err);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("")]
    public void Software_mode_disables_the_gpu_and_keeps_the_sandbox(string gpu)
    {
        var (calls, err) = Session(gpu, 1);
        Assert.Single(calls);
        Assert.Contains("--disable-gpu", calls[0]);
        Assert.Contains("--disable-gpu-compositing", calls[0]);
        Assert.DoesNotContain("--no-sandbox", calls[0]);
        Assert.Contains("couchbox-session: software rendering", err);
    }

    [Fact]
    public void Gpu_mode_passes_neither_flag()
    {
        var (calls, _) = Session("1", 1);
        Assert.DoesNotContain("--disable-gpu", calls[0]);
        Assert.DoesNotContain("--disable-gpu-compositing", calls[0]);
        Assert.DoesNotContain("--no-sandbox", calls[0]);
    }

    [Fact]
    public void Chromium_gets_the_quiet_flags_and_a_profile_in_ram()
    {
        var (calls, _) = Session("0", 1);
        foreach (var flag in new[]
        {
            "--disable-background-networking", "--disable-component-update", "--disable-sync", "--disable-breakpad",
            "--disable-domain-reliability", "--disable-client-side-phishing-detection", "--disable-default-apps", "--no-pings",
        })
        {
            Assert.Contains(flag, calls[0]);
        }

        Assert.Contains("--user-data-dir=" + _b.P("run/chromium-profile"), calls[0]);
        Assert.DoesNotContain(calls[0], a => a.Contains("/var/lib/couchbox/chromium"));
        var xenv = File.ReadAllLines(_b.P("calls/xenv-1"));
        Assert.Equal(_b.P("run/xdg-config"), xenv[0]);
        Assert.Equal(_b.P("run/xdg-cache"), xenv[1]);
        foreach (var d in new[] { "xdg-config", "xdg-cache", "chromium-profile" })
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_b.P("run/" + d)));
        }
    }

    private const string SplashPage = "file:///usr/lib/couchbox/splash/index.html";

    private static void AssertEpochUrl(string url)
    {
        Assert.StartsWith(SplashPage + "?s=", url, StringComparison.Ordinal);
        var epoch = long.Parse(url[(SplashPage.Length + 3)..]);
        Assert.InRange(epoch, DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 120, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 5);
    }

    [Fact]
    public void Foot_starts_before_chromium_and_chromium_gets_the_splash_page_last()
    {
        var (calls, err) = Session("0", 1);
        Assert.Equal("yes", File.ReadAllText(_b.P("calls/foot-first")).Trim());
        var foot = File.ReadAllLines(_b.P("calls/foot-args"));
        Assert.Contains("--fullscreen", foot);
        Assert.Contains("term=xterm-256color", foot);
        Assert.Contains("colors.background=07080c", foot);
        Assert.Contains("font=DejaVu Sans Mono:pixelsize=49", foot);
        Assert.EndsWith("couchbox-splash", foot[^1]);
        Assert.Equal("100", File.ReadAllText(_b.P("calls/foot-start")).Trim());
        AssertEpochUrl(calls[0][^1]);
        Assert.Contains("couchbox-session: starting the splash", err);
    }

    [Fact]
    public void The_session_does_not_wait_for_the_launcher()
    {
        Session("0", 1);
        Assert.False(File.Exists(_b.P("calls/curl-calls")));
        Assert.DoesNotContain("http://127.0.0.1:8080/", File.ReadAllText(_b.P("calls/call-1")));
        Assert.DoesNotContain("seq 1 120", File.ReadAllText(ScriptBox.Lib("kiosk-session")));
    }

    [Fact]
    public void Chromium_still_starts_when_foot_is_missing()
    {
        var (calls, err) = Session("0", 1, _b.P("bin/no-such-foot"));
        Assert.Single(calls);
        AssertEpochUrl(calls[0][^1]);
        Assert.Contains("no splash", err);
    }

    [Fact]
    public void Chromium_still_starts_when_foot_exits_at_once()
    {
        _b.Fake("foot", "exit 1");
        var (calls, _) = Session("0", 1);
        Assert.Single(calls);
        Assert.Contains("--disable-gpu", calls[0]);
    }

    [Fact]
    public void A_fast_exit_retries_once_without_the_sandbox_and_not_again()
    {
        var (calls, err) = Session("0", 3);
        Assert.Equal(3, calls.Length);
        Assert.DoesNotContain("--no-sandbox", calls[0]);
        Assert.Contains("--no-sandbox", calls[1]);
        Assert.Contains("--no-sandbox", calls[2]);
        Assert.Contains("--disable-gpu", calls[1]);
        Assert.Equal(1, Regex.Matches(err, "chromium exited fast, retrying without the sandbox").Count);
    }
}

public class BootlogTests : IDisposable
{
    private const string Journal =
        "[  20.1] cage[1]: started\n[  20.2] couchbox-session: starting chromium";

    private readonly ScriptBox _b = new();

    public BootlogTests()
    {
        _b.Put("root/usr/lib/couchbox/version", "0.4.5\n");
        _b.Put("root/proc/cmdline", "root=/dev/sda2 couchbox.gpu=0 quiet\n");
        _b.Put("root/sys/class/dmi/id/sys_vendor", "GEEKOM\n");
        _b.Put("root/sys/class/dmi/id/product_name", "IT15\n");
        _b.Put("root/sys/class/dmi/id/product_serial", "SERIAL-SECRET-123456\n");
        _b.Put("root/sys/class/dmi/id/product_uuid", "UUID-0000-1111-2222\n");
        _b.Put("root/sys/class/dmi/id/board_serial", "BOARDSERIAL999\n");
        _b.Put("up", "500.00 1.00\n");
        _b.Put("graphics", "renderer=software reason=default virt=none\n");
        Directory.CreateDirectory(_b.P("boot"));

        // A PCI display device with a driver, and a network card that is not a display.
        var pci = _b.P("root/sys/bus/pci/devices");
        Directory.CreateDirectory(pci + "/0000:00:02.0");
        File.WriteAllText(pci + "/0000:00:02.0/class", "0x030000\n");
        File.WriteAllText(pci + "/0000:00:02.0/vendor", "0x8086\n");
        File.WriteAllText(pci + "/0000:00:02.0/device", "0x7d51\n");
        Directory.CreateDirectory(_b.P("root/sys/bus/drivers/i915"));
        File.CreateSymbolicLink(pci + "/0000:00:02.0/driver", _b.P("root/sys/bus/drivers/i915"));
        Directory.CreateDirectory(pci + "/0000:01:00.0");
        File.WriteAllText(pci + "/0000:01:00.0/class", "0x020000\n");
        File.WriteAllText(pci + "/0000:01:00.0/vendor", "0x10ec\n");
        File.WriteAllText(pci + "/0000:01:00.0/device", "0x8168\n");
        _b.Put("root/sys/class/drm/card0-HDMI-A-1/status", "connected\n");
        _b.Put("root/sys/class/drm/card0-HDMI-A-1/enabled", "enabled\n");
        _b.Put("root/sys/class/drm/card0-HDMI-A-1/modes", "1920x1080\n1280x720\n");
        _b.Put("root/dev/dri/card0", "");

        _b.Fake("dmesg", "echo '[    1.000000] i915 0000:00:02.0: firmware failed'; echo '[    2.000000] usb 1-1: device descriptor read error'");
        // Like the real image: the unit match only has systemd's own lines; cage, the session and
        // Chromium are tagged kiosk (the unit's output stream) and sit in a user session scope.
        _b.Fake("journalctl", string.Join("\n",
            "case \"$*\" in",
            "  *-u\\ couchbox-kiosk*) echo '[  19.0] host systemd[1]: Started Couchbox cage kiosk.'; echo '[  19.0] host systemd[1]: Starting x';;",
            "  *-t\\ kiosk-session*) echo '[  20.2] host kiosk-session[7]: couchbox-session: starting chromium'; echo '[  19.5] host kiosk[6]: dup line';;",
            "  *-t\\ kiosk*) echo '[  19.5] host kiosk[6]: dup line'; echo '[  19.4] host kiosk[6]: couchbox-kiosk: renderer=software reason=default';;",
            "  *-t\\ cage*) echo '[  20.0] host cage[7]: [backend/drm] no GPU found';;",
            "  *-t\\ chromium*) echo '[  21.0] host chromium[9]: ERROR gpu process crashed';;",
            "  *-u\\ couchbox-launcher*) echo '[  30.0] launcher: ready'; echo 'info: Microsoft.AspNetCore.Hosting.Diagnostics[1] Request starting HTTP/1.1 GET'; echo 'Request finished in 3ms';;",
            "esac"));
        _b.Fake("systemctl", "case \"$1\" in\n  --failed) echo 'couchbox-health.service loaded failed failed Health';;\n  show) echo 'ActiveState=active'; echo 'ActiveEnterTimestampMonotonic=100000000'; echo 'SubState=running';;\nesac");
        _b.Fake("lsmod", "echo 'Module Size Used by'; echo 'i915 1000 3'; echo 'snd 10 1'; echo 'drm_kms_helper 5 1 i915'");
        _b.Fake("ps", "echo '  PID ELAPSED STAT %CPU COMMAND'; echo '  77 00:30 Ssl 1.0 /usr/bin/cage -- /usr/lib/couchbox/kiosk-session'; echo '  88 00:29 Sl 5.0 /usr/lib/chromium/chromium --type=gpu-process'; echo '  99 00:29 Sl 5.0 /usr/lib/chromium/chromium --kiosk http://127.0.0.1:8080/ --flag='$(head -c 300 /dev/zero | tr '\\0' x)");
        _b.Put("root/var/lib/couchbox/diagnostics/latest.txt", "Couchbox hardware readiness report\nGPU vendor: Intel\n");
    }

    public void Dispose() => _b.Dispose();

    private (int Exit, string Err) Run(Dictionary<string, string>? extra = null)
    {
        var env = new Dictionary<string, string>
        {
            ["COUCHBOX_BOOTLOG_PATH"] = _b.Bin,
            ["COUCHBOX_BOOTLOG_ROOT"] = _b.P("root"),
            ["COUCHBOX_BOOTLOG_BOOT_DIRS"] = _b.P("boot"),
            ["COUCHBOX_BOOTLOG_BOOT_CHECK"] = "0",
            ["COUCHBOX_BOOTLOG_OUT"] = _b.P("out"),
            ["COUCHBOX_BOOTLOG_GRAPHICS"] = _b.P("graphics"),
            ["COUCHBOX_BOOTLOG_UPTIME_FILE"] = _b.P("up"),
            ["COUCHBOX_BOOTLOG_SLEEP_SCALE"] = "0",
        };
        if (extra is not null)
        {
            foreach (var (k, v) in extra)
            {
                env[k] = v;
            }
        }

        var (exit, _, err) = _b.Run(ScriptBox.Lib("couchbox-bootlog"), env);
        return (exit, err);
    }

    private string Boot(string name) => File.ReadAllText(_b.P("boot/" + name));

    [Fact]
    public void A_snapshot_has_the_sections_in_priority_order()
    {
        Assert.Equal(0, Run().Exit);
        var text = File.ReadAllText(_b.P("out/bootlog-early.txt"));
        var headings = Regex.Matches(text, @"^== (.+?) \(up (\d+)s\) ==$", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToArray();
        Assert.Equal(
            ["header", "install log", "renderer chosen", "graphics hardware", "services", "kernel messages", "kiosk journal",
             "launcher journal", "processes", "storage", "latest hardware report"],
            headings);
        Assert.Contains("== header (up 500s) ==", text);
        Assert.Contains("stage: early", text);
        Assert.Contains("couchbox: 0.4.5", text);
        Assert.Contains("machine: GEEKOM IT15", text);
        Assert.Contains("cmdline: root=/dev/sda2 couchbox.gpu=0 quiet", text);
        Assert.Contains("renderer=software reason=default virt=none", text);
        Assert.Contains("0000:00:02.0 8086:7d51 class 0300 driver=i915", text);
        Assert.DoesNotContain("10ec:8168", text);
        Assert.Contains("card0-HDMI-A-1 status=connected enabled=enabled mode=1920x1080", text);
        Assert.Contains("drm_kms_helper", text);
        Assert.Contains("couchbox-health.service", text);
        Assert.Contains("ActiveState=active", text);
        Assert.Contains("i915 0000:00:02.0: firmware failed", text);
        Assert.Contains("couchbox-session: starting chromium", text);
        Assert.Contains("couchbox-kiosk: renderer=software", text);
        Assert.Contains("cage[7]: [backend/drm] no GPU found", text);
        Assert.Contains("chromium[9]: ERROR gpu process crashed", text);
        Assert.Contains("Started Couchbox cage kiosk.", text);
        Assert.Equal(1, Regex.Matches(text, "dup line").Count);
        var kj = text[text.IndexOf("== kiosk journal", StringComparison.Ordinal)..text.IndexOf("== launcher journal", StringComparison.Ordinal)];
        var stamps = Regex.Matches(kj, @"^\[\s*(\d+\.\d+)\]", RegexOptions.Multiline).Select(m => double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(stamps.OrderBy(x => x).ToArray(), stamps);
        Assert.Contains("launcher: ready", text);
        Assert.Contains("kiosk-session", text);
        Assert.Contains("--kiosk http", text);
        Assert.DoesNotContain("--type=gpu-process", text);
        var proc = text.Split('\n').Single(l => l.Contains("--kiosk http"));
        Assert.True(proc.Length <= 180, "process line is " + proc.Length);
        Assert.Contains("GPU vendor: Intel", text);
    }

    private string Section(string text, string name)
    {
        var start = text.IndexOf($"== {name} (", StringComparison.Ordinal);
        Assert.True(start >= 0, "no section " + name);
        var next = text.IndexOf("\n== ", start + 1, StringComparison.Ordinal);
        return next < 0 ? text[start..] : text[start..next];
    }

    [Fact]
    public void The_install_log_section_follows_the_header_and_says_none_when_there_is_no_log()
    {
        Run();
        var text = File.ReadAllText(_b.P("out/bootlog-early.txt"));
        Assert.True(text.IndexOf("== header", StringComparison.Ordinal) < text.IndexOf("== install log", StringComparison.Ordinal));
        Assert.True(text.IndexOf("== install log", StringComparison.Ordinal) < text.IndexOf("== renderer chosen", StringComparison.Ordinal));
        Assert.Contains("(none)", Section(text, "install log"));
    }

    [Fact]
    public void The_install_log_section_prefers_the_data_partition_copy_and_falls_back_to_the_root_copy()
    {
        _b.Put("root/var/log/couchbox-install.log", "step checks: ok\nfrom the root copy\n");
        Run();
        var text = File.ReadAllText(_b.P("out/bootlog-early.txt"));
        Assert.Contains("from the root copy", Section(text, "install log"));

        _b.Put("root/var/lib/couchbox/diagnostics/install.log", "step checks: ok\nfrom the data copy\n");
        Run();
        text = File.ReadAllText(_b.P("out/bootlog-early.txt"));
        Assert.Contains("from the data copy", Section(text, "install log"));
        Assert.DoesNotContain("from the root copy", text);
    }

    [Fact]
    public void The_install_log_section_keeps_the_tail_scrubs_addresses_and_stays_in_its_cap()
    {
        var lines = Enumerable.Range(1, 2000).Select(i => $"step number {i}: ok").ToList();
        lines.Add("efibootmgr saw 192.168.1.77 and aa:bb:cc:dd:ee:ff at the end");
        lines.Add("step finishing: ok");
        _b.Put("root/var/lib/couchbox/diagnostics/install.log", string.Join("\n", lines) + "\n");
        Run();
        foreach (var path in new[] { "boot/couchbox-bootlog.txt", "out/bootlog-early.txt" })
        {
            var text = File.ReadAllText(_b.P(path));
            var section = Section(text, "install log");
            Assert.True(Encoding.UTF8.GetByteCount(section) <= 3500 + 60, "install log section is " + section.Length);
            Assert.Contains("step finishing: ok", section);
            Assert.DoesNotContain("step number 1:", section);
            Assert.DoesNotContain("192.168.1.77", text);
            Assert.DoesNotContain("aa:bb:cc", text);
            Assert.Contains("efibootmgr saw [address] and [address] at the end", section);
            Assert.True(Encoding.UTF8.GetByteCount(text) <= 30000);
        }
    }

    [Fact]
    public void No_serial_numbers_or_uuid_and_no_asp_net_request_noise()
    {
        Run();
        var text = File.ReadAllText(_b.P("out/bootlog-early.txt"));
        Assert.DoesNotContain("SERIAL", text);
        Assert.DoesNotContain("UUID", text);
        Assert.DoesNotContain("Microsoft.AspNetCore", text);
        Assert.DoesNotContain("Request finished", text);
    }

    [Fact]
    public void Secrets_wifi_names_and_addresses_are_scrubbed_before_any_output()
    {
        _b.Fake("dmesg", string.Join("\n",
            "echo '[1.0] wlan0: SSID=HomeNetwork associated'",
            "echo '[2.0] key psk=abcdef1234 set'",
            "echo '[3.0] wpa handshake done'",
            "echo '[4.0] eth0 mac aa:bb:cc:dd:ee:ff up'",
            "echo '[5.0] eth0 got 192.168.1.77 gw 10.0.0.1'",
            "echo '[6.0] v6 fe80::1c2d:3eff:fe4f:5a6b and 2001:db8:0:0:0:0:0:1 here'",
            "echo '[7.0] drm: error for 0000:00:02.0 version 6.12.113'"));
        Run();
        foreach (var path in new[] { "boot/couchbox-bootlog.txt", "out/bootlog-early.txt" })
        {
            var text = File.ReadAllText(_b.P(path));
            Assert.DoesNotContain("HomeNetwork", text);
            Assert.DoesNotContain("abcdef1234", text);
            Assert.DoesNotContain("handshake", text);
            Assert.DoesNotContain("aa:bb:cc", text);
            Assert.DoesNotContain("192.168.1.77", text);
            Assert.DoesNotContain("10.0.0.1", text);
            Assert.DoesNotContain("fe80", text);
            Assert.DoesNotContain("2001:db8", text);
            Assert.Contains("(line hidden: it looked like a secret)", text);
            Assert.Contains("eth0 mac [address] up", text);
            Assert.Contains("got [address] gw [address]", text);
            Assert.Contains("v6 [address] and [address] here", text);
            // Not an address: a PCI slot and a kernel version stay readable.
            Assert.Contains("0000:00:02.0 version 6.12.113", text);
        }
    }

    [Fact]
    public void The_size_cap_keeps_the_top_and_marks_the_cut()
    {
        Run(new() { ["COUCHBOX_BOOTLOG_MAX"] = "1500" });
        var text = File.ReadAllText(_b.P("out/bootlog-early.txt"));
        Assert.True(Encoding.UTF8.GetByteCount(text) <= 1500, "snapshot is " + text.Length);
        Assert.StartsWith("== header", text);
        Assert.Contains("== renderer chosen", text);
        Assert.EndsWith("(truncated)\n", text);
        Assert.DoesNotContain("== latest hardware report", text);
    }

    [Fact]
    public void Huge_logs_never_push_a_snapshot_over_30000_bytes()
    {
        var big = "for i in $(seq 1 3000); do echo \"[$i.0] i915 drm firmware line number $i xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx é\"; done";
        _b.Fake("dmesg", big);
        _b.Fake("journalctl", big);
        _b.Fake("lsmod", "for i in $(seq 1 2000); do echo \"drm$i 1 1 xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\"; done");
        Run();
        foreach (var stage in new[] { "early", "kiosk", "late" })
        {
            var bytes = File.ReadAllBytes(_b.P($"out/bootlog-{stage}.txt"));
            Assert.True(bytes.Length <= 30000, $"{stage} is {bytes.Length} bytes");
            Assert.StartsWith("== header", Encoding.UTF8.GetString(bytes));
        }
    }

    [Fact]
    public void Three_stages_are_written_to_the_boot_partition_and_the_data_partition()
    {
        var (exit, err) = Run();
        Assert.Equal(0, exit);
        Assert.Contains("stage: late", Boot("couchbox-bootlog.txt"));
        Assert.Contains("stage: kiosk", Boot("couchbox-bootlog-prev.txt"));
        Assert.False(File.Exists(_b.P("boot/couchbox-bootlog.tmp")));
        Assert.False(File.Exists(_b.P("boot/couchbox-bootlog-prevboot.txt")));
        foreach (var stage in new[] { "early", "kiosk", "late" })
        {
            Assert.Contains("stage: " + stage, File.ReadAllText(_b.P($"out/bootlog-{stage}.txt")));
        }

        Assert.Equal(3, Directory.GetFiles(_b.P("out")).Length);
        Assert.Contains("couchbox-bootlog: wrote", err);
    }

    [Fact]
    public void The_last_snapshot_of_the_previous_boot_is_kept_and_the_old_prev_is_dropped()
    {
        File.WriteAllText(_b.P("boot/couchbox-bootlog.txt"), "LAST BOOT NEWEST\n");
        File.WriteAllText(_b.P("boot/couchbox-bootlog-prev.txt"), "LAST BOOT OLDER\n");
        File.WriteAllText(_b.P("boot/couchbox-bootlog.tmp"), "TORN\n");
        Run();
        Assert.Equal("LAST BOOT NEWEST\n", Boot("couchbox-bootlog-prevboot.txt"));
        Assert.DoesNotContain("OLDER", Boot("couchbox-bootlog-prev.txt"));
        Assert.Contains("stage: late", Boot("couchbox-bootlog.txt"));
        Assert.False(File.Exists(_b.P("boot/couchbox-bootlog.tmp")));
    }

    [Fact]
    public void If_only_prev_survived_a_power_cut_it_becomes_the_previous_boot_copy()
    {
        File.WriteAllText(_b.P("boot/couchbox-bootlog-prev.txt"), "ONLY GOOD COPY\n");
        Run();
        Assert.Equal("ONLY GOOD COPY\n", Boot("couchbox-bootlog-prevboot.txt"));
    }

    [Fact]
    public void Data_is_synced_before_the_rename_and_the_mount_afterwards()
    {
        // The fake sync lists the boot directory as it is at that moment.
        _b.Fake("sync", "echo \"$* | $(ls \"$BOOTDIR\" | paste -sd ,)\" >> \"$SYNCLOG\"");
        Run(new() { ["BOOTDIR"] = _b.P("boot"), ["SYNCLOG"] = _b.P("sync.log") });
        var lines = File.ReadAllLines(_b.P("sync.log"));
        var firstTmp = Array.FindIndex(lines, l => l.StartsWith("-f " + _b.P("boot/couchbox-bootlog.tmp"), StringComparison.Ordinal));
        Assert.True(firstTmp >= 0, "no sync -f of the tmp file");
        // While the tmp file is synced, the finished file does not exist yet (first write of the boot).
        Assert.Equal("couchbox-bootlog.tmp", lines[firstTmp].Split(" | ")[1]);
        var dirSync = Array.FindIndex(lines, firstTmp, l => l.StartsWith("-f " + _b.P("boot") + " |", StringComparison.Ordinal));
        Assert.True(dirSync > firstTmp, "no sync -f of the directory after the rename");
        Assert.Equal("couchbox-bootlog.txt", lines[dirSync].Split(" | ")[1]);
    }

    [Fact]
    public void A_torn_write_never_replaces_a_good_copy()
    {
        // The second write to the boot partition dies half-way through.
        _b.Fake("cp", "case \"$2\" in\n  *couchbox-bootlog.tmp)\n    n=$(cat \"$COUNT\" 2>/dev/null || echo 0); n=$((n+1)); echo $n > \"$COUNT\"\n    if [ $n -ge 2 ]; then echo PARTIAL > \"$2\"; exit 1; fi;;\nesac\nexec /usr/bin/cp \"$@\"");
        Run(new() { ["COUNT"] = _b.P("count") });
        var current = Boot("couchbox-bootlog.txt");
        Assert.Contains("stage: early", current);
        Assert.DoesNotContain("PARTIAL", current);
        Assert.False(File.Exists(_b.P("boot/couchbox-bootlog.tmp")));
        foreach (var f in Directory.GetFiles(_b.P("boot")))
        {
            Assert.DoesNotContain("PARTIAL", File.ReadAllText(f));
        }
    }

    [Fact]
    public void A_failing_sync_means_no_rename()
    {
        File.WriteAllText(_b.P("boot/couchbox-bootlog.txt"), "GOOD\n");
        _b.Fake("sync", "exit 1");
        var (exit, _) = Run();
        Assert.Equal(0, exit);
        // Rotated to prevboot at the first stage; nothing unsynced took the place of a good copy.
        Assert.Equal("GOOD\n", Boot("couchbox-bootlog-prevboot.txt"));
        Assert.False(File.Exists(_b.P("boot/couchbox-bootlog.txt")));
        Assert.False(File.Exists(_b.P("boot/couchbox-bootlog.tmp")));
    }

    [Fact]
    public void Without_a_mounted_boot_partition_it_skips_quietly_but_still_leaves_the_other_copies()
    {
        _b.Fake("mountpoint", "exit 1");
        var (exit, err) = Run(new() { ["COUCHBOX_BOOTLOG_BOOT_CHECK"] = "1" });
        Assert.Equal(0, exit);
        Assert.Empty(Directory.GetFiles(_b.P("boot")));
        Assert.Contains("boot partition not mounted", err);
        Assert.True(File.Exists(_b.P("out/bootlog-late.txt")));
        Assert.True(File.Exists(_b.P("out/bootlog-early.txt")));
    }

    [Fact]
    public void It_exits_zero_even_when_every_command_fails()
    {
        foreach (var tool in new[] { "dmesg", "journalctl", "systemctl", "lsmod", "ps" })
        {
            _b.Fake(tool, "exit 1");
        }

        var (exit, _) = Run();
        Assert.Equal(0, exit);
        Assert.True(File.Exists(_b.P("boot/couchbox-bootlog.txt")));
    }

    [Fact]
    public void The_kiosk_stage_still_runs_when_the_kiosk_never_becomes_active()
    {
        _b.Fake("systemctl", "echo ActiveState=inactive; echo ActiveEnterTimestampMonotonic=0");
        Assert.Equal(0, Run().Exit);
        Assert.True(File.Exists(_b.P("out/bootlog-kiosk.txt")));
        Assert.True(File.Exists(_b.P("out/bootlog-late.txt")));
    }

    // ---- 0.4.9: the storage section ----

    private void RootDisk(string disk, string part, string devicePath, bool usbSpeed)
    {
        var dev = _b.P($"root/sys/devices/{devicePath}");
        var d = $"{dev}/block/{disk}";
        Directory.CreateDirectory(d + "/queue");
        Directory.CreateDirectory($"{d}/{part}");
        File.WriteAllText($"{d}/{part}/partition", "3\n");
        File.WriteAllText(d + "/removable", "1\n");
        File.WriteAllText(d + "/queue/read_ahead_kb", "4096\n");
        File.WriteAllText(d + "/queue/scheduler", "none [mq-deadline] kyber\n");
        File.CreateSymbolicLink(d + "/device", dev);
        if (usbSpeed)
        {
            var usb = _b.P("root/sys/devices/" + devicePath[..devicePath.IndexOf("/2-1:", StringComparison.Ordinal)]);
            File.WriteAllText(usb + "/speed", "480\n");
            File.WriteAllText(usb + "/version", " 2.10\n");
        }

        Directory.CreateDirectory(_b.P("root/sys/block"));
        Directory.CreateDirectory(_b.P("root/sys/class/block"));
        File.CreateSymbolicLink(_b.P($"root/sys/block/{disk}"), d);
        File.CreateSymbolicLink(_b.P($"root/sys/class/block/{part}"), $"{d}/{part}");
        _b.Fake("findmnt", $"echo /dev/{part}");
        _b.Put("root/proc/pressure/io", "some avg10=12.50 avg60=3.00 avg300=1.00 total=123\nfull avg10=9.00 avg60=2.00 avg300=0.50 total=99\n");
        _b.Put("prefetch-status", "usb=1 removable=1 disk=sda read_ahead_kb=128->4096 started=12.3 done=41.0 bytes=500000000\n");
        _b.Put("page-shown", "37\n");
        _b.Fake("ps", "case \"$*\" in *wchan*) echo '  PID STAT WCHAN COMM'; echo '  101 D+ wait_on_page_bit chromium'; echo '  102 S ep_poll cage'; echo '  103 Ds jbd2_log_wait_commit kworker';; *) echo '  PID ELAPSED STAT %CPU COMMAND'; echo '  77 00:30 Ssl 1.0 /usr/bin/cage';; esac");
    }

    private string Storage()
    {
        var text = File.ReadAllText(_b.P("out/bootlog-early.txt"));
        var from = text.IndexOf("== storage", StringComparison.Ordinal);
        var to = text.IndexOf("== latest hardware report", StringComparison.Ordinal);
        Assert.True(from > 0 && to > from);
        return text[from..to];
    }

    [Fact]
    public void The_storage_section_describes_a_usb_root_disk()
    {
        RootDisk("sda", "sda3", "pci0000:00/0000:00:14.0/usb2/2-1/2-1:1.0/host0/target0:0:0/0:0:0:0", usbSpeed: true);
        Run(new()
        {
            ["COUCHBOX_BOOTLOG_PREFETCH_STATUS"] = _b.P("prefetch-status"),
            ["COUCHBOX_BOOTLOG_PAGE_SHOWN"] = _b.P("page-shown"),
        });
        var s = Storage();
        Assert.Contains("root: /dev/sda3 disk=sda transport=usb removable=1", s);
        Assert.Contains("usb device 2-1: speed=480Mb/s version=2.10", s);
        Assert.Contains("read_ahead_kb: 4096", s);
        Assert.Contains("scheduler: none [mq-deadline] kyber", s);
        Assert.Contains("some avg10=12.50", s);
        Assert.Contains("usb=1 removable=1 disk=sda read_ahead_kb=128->4096", s);
        Assert.Contains("at uptime 37s", s);
        Assert.Contains("101 D+ wait_on_page_bit chromium", s);
        Assert.Contains("103 Ds jbd2_log_wait_commit kworker", s);
        Assert.DoesNotContain("ep_poll", s);
        Assert.True(s.Length <= 1500 + 60);
    }

    [Fact]
    public void The_storage_section_names_an_nvme_disk_without_a_usb_line_and_copes_with_missing_files()
    {
        RootDisk("nvme0n1", "nvme0n1p3", "pci0000:00/0000:00:1d.0/0000:3d:00.0/nvme/nvme0", usbSpeed: false);
        File.Delete(_b.P("root/proc/pressure/io"));
        Run(new()
        {
            ["COUCHBOX_BOOTLOG_PREFETCH_STATUS"] = _b.P("no-such-status"),
            ["COUCHBOX_BOOTLOG_PAGE_SHOWN"] = _b.P("no-such-marker"),
        });
        var s = Storage();
        Assert.Contains("disk=nvme0n1 transport=nvme", s);
        Assert.DoesNotContain("usb device", s);
        Assert.Contains("missing", s);
        Assert.Contains("not yet", s);
    }

    // ---- 0.4.9: writes wait for the page (or the uptime cap) ----

    /// <summary>A fake sleep that counts its calls and runs an action on the third one.</summary>
    private void SleepThatActsOnCall3(string action) =>
        _b.Fake("sleep", "n=$(cat \"$SLEEPCOUNT\" 2>/dev/null || echo 0); n=$((n+1)); echo $n >\"$SLEEPCOUNT\"; if [ \"$n\" -eq 3 ]; then " + action + "; fi; exit 0");

    private Dictionary<string, string> Held() => new()
    {
        ["COUCHBOX_BOOTLOG_PAGE_SHOWN"] = _b.P("page-shown"),
        ["SLEEPCOUNT"] = _b.P("sleepcount"),
        ["MARKER"] = _b.P("page-shown"),
        ["UPFILE"] = _b.P("up"),
    };

    private static readonly string[] AllStages = ["early", "kiosk", "late"];

    [Fact]
    public void Without_the_marker_and_before_the_uptime_cap_nothing_is_written()
    {
        _b.Put("up", "130.00 1.00\n");
        _b.Fake("sleep", "exit 0");
        Assert.Equal(0, Run(Held()).Exit);
        Assert.Empty(Directory.GetFileSystemEntries(_b.P("boot")));
        Assert.False(Directory.Exists(_b.P("out")));
        Assert.False(Directory.Exists(_b.P("run")));
    }

    [Fact]
    public void When_the_marker_appears_the_held_stages_are_written_in_order()
    {
        _b.Put("up", "130.00 1.00\n");
        _b.Put("boot/couchbox-bootlog.txt", "OLDBOOT\n");
        SleepThatActsOnCall3("touch \"$MARKER\"");
        Assert.Equal(0, Run(Held()).Exit);
        foreach (var stage in AllStages)
        {
            Assert.True(File.Exists(_b.P($"out/bootlog-{stage}.txt")), stage);
        }

        // early rotated the old boot's file, then kiosk, then late replaced each other.
        Assert.Equal("OLDBOOT\n", Boot("couchbox-bootlog-prevboot.txt"));
        Assert.Contains("stage: kiosk", Boot("couchbox-bootlog-prev.txt"));
        Assert.Contains("stage: late", Boot("couchbox-bootlog.txt"));
    }

    [Fact]
    public void Without_a_marker_the_uptime_cap_releases_the_writes()
    {
        _b.Put("up", "130.00 1.00\n");
        SleepThatActsOnCall3("echo '240.50 1.00' >\"$UPFILE\"");
        Assert.Equal(0, Run(Held()).Exit);
        foreach (var stage in AllStages)
        {
            Assert.True(File.Exists(_b.P($"out/bootlog-{stage}.txt")), stage);
        }

        Assert.Contains("stage: late", Boot("couchbox-bootlog.txt"));
    }

    [Fact]
    public void The_early_snapshot_is_taken_on_time_but_written_only_later()
    {
        _b.Put("up", "130.00 1.00\n");
        SleepThatActsOnCall3("touch \"$MARKER\"");
        Run(Held());
        // Taken at uptime 130 (before the marker), written after it.
        Assert.Contains("== header (up 130s) ==", File.ReadAllText(_b.P("out/bootlog-early.txt")));
    }
}

public class WaitPageTests : IDisposable
{
    private readonly ScriptBox _b = new();

    public void Dispose() => _b.Dispose();

    private (int Exit, int Sleeps) Run(string uptime, bool marker, string? sleepBody = null, string? cap = null)
    {
        _b.Put("up", uptime);
        if (marker)
        {
            _b.Put("marker", "50\n");
        }

        _b.Fake("sleep", sleepBody ?? "echo x >>\"$SLEEPLOG\"; exit 0");
        var env = new Dictionary<string, string>
        {
            ["COUCHBOX_WAITPAGE_MARKER"] = _b.P("marker"),
            ["COUCHBOX_WAITPAGE_UPTIME_FILE"] = _b.P("up"),
            ["COUCHBOX_WAITPAGE_SLEEP_SCALE"] = "0",
            ["SLEEPLOG"] = _b.P("sleeps"),
            ["MARKER"] = _b.P("marker"),
        };
        if (cap is not null)
        {
            env["COUCHBOX_WAITPAGE_CAP"] = cap;
        }

        var (exit, _, _) = _b.Run(ScriptBox.Lib("couchbox-wait-page"), env);
        return (exit, File.Exists(_b.P("sleeps")) ? File.ReadAllLines(_b.P("sleeps")).Length : 0);
    }

    [Fact]
    public void Returns_at_once_when_the_marker_exists()
    {
        Assert.Equal((0, 0), Run("10.00 1.00\n", marker: true));
    }

    [Fact]
    public void Returns_at_once_when_the_uptime_is_at_the_cap()
    {
        Assert.Equal((0, 0), Run("240.00 1.00\n", marker: false));
    }

    [Fact]
    public void Waits_until_the_marker_appears()
    {
        var (exit, sleeps) = Run("10.00 1.00\n", marker: false,
            sleepBody: "echo x >>\"$SLEEPLOG\"; if [ \"$(wc -l <\"$SLEEPLOG\")\" -ge 3 ]; then touch \"$MARKER\"; fi; exit 0");
        Assert.Equal(0, exit);
        Assert.Equal(3, sleeps);
    }

    [Fact]
    public void The_cap_can_be_changed_and_garbage_uptime_does_not_break_it()
    {
        Assert.Equal((0, 0), Run("100.00 1.00\n", marker: false, cap: "100"));
        var (exit, sleeps) = Run("garbage\n", marker: false, cap: "5",
            sleepBody: "echo x >>\"$SLEEPLOG\"; if [ \"$(wc -l <\"$SLEEPLOG\")\" -ge 2 ]; then touch \"$MARKER\"; fi; exit 0");
        Assert.Equal(0, exit);
        Assert.Equal(2, sleeps);
    }
}

public class BootDebugStaticTests
{
    private static string Read(string relative) => File.ReadAllText(ScriptBox.Image(relative));

    private static readonly string[] Scripts =
    [
        "kiosk", "kiosk-session", "couchbox-bootlog", "couchbox-diag",
    ];

    [Theory]
    [InlineData("kiosk")]
    [InlineData("kiosk-session")]
    [InlineData("couchbox-bootlog")]
    [InlineData("couchbox-diag")]
    [InlineData("couchbox-prefetch")]
    [InlineData("couchbox-wait-page")]
    public void Scripts_are_clean_bash_and_executable(string name)
    {
        var path = ScriptBox.Lib(name);
        Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
        var info = new ProcessStartInfo("/bin/bash", ["-n", path]) { RedirectStandardError = true, UseShellExecute = false };
        using var p = Process.Start(info)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
    }

    [Fact]
    public void The_boot_report_waits_for_the_page_then_settles_and_has_room_for_both()
    {
        var unit = Read("mkosi.extra/etc/systemd/system/couchbox-diag-boot.service");
        Assert.DoesNotContain("sleep 8", unit);
        var wait = unit.IndexOf("ExecStartPre=/usr/lib/couchbox/couchbox-wait-page", StringComparison.Ordinal);
        var sleep = unit.IndexOf("ExecStartPre=/bin/sleep 5", StringComparison.Ordinal);
        Assert.True(wait > 0 && sleep > wait);
        Assert.Matches(@"(?m)^TimeoutStartSec=420\s*$", unit);
        var postinst = Read("mkosi.postinst.chroot");
        Assert.Matches(@"chmod 755[^#]*/usr/lib/couchbox/couchbox-wait-page", postinst.Replace("\\\n", " "));
        Assert.Contains("bash -n /usr/lib/couchbox/couchbox-wait-page", postinst);
        // The manual Refresh report stays immediate.
        Assert.DoesNotContain("wait-page", Read("mkosi.extra/etc/systemd/system/couchbox-diag.service"));
    }

    [Fact]
    public void The_prefetch_service_starts_after_the_kiosk_and_nothing_waits_for_it()
    {
        var preset = Read("mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        var postinst = Read("mkosi.postinst.chroot");
        Assert.Contains("enable couchbox-prefetch.service", preset);
        Assert.Matches(@"systemctl enable [^\n]*couchbox-prefetch\.service", postinst);
        Assert.Matches(@"chmod 755[^#]*/usr/lib/couchbox/couchbox-prefetch", postinst.Replace("\\\n", " "));
        Assert.Contains("bash -n /usr/lib/couchbox/couchbox-prefetch", postinst);
        Assert.True(File.GetUnixFileMode(ScriptBox.Lib("couchbox-prefetch")).HasFlag(UnixFileMode.UserExecute));

        var unit = Read("mkosi.extra/etc/systemd/system/couchbox-prefetch.service");
        Assert.DoesNotMatch(@"(?m)^DefaultDependencies=no", unit);
        Assert.Matches(@"(?m)^After=couchbox-kiosk\.service\s*$", unit);
        Assert.Matches(@"(?m)^WantedBy=multi-user\.target\s*$", unit);
        Assert.Matches(@"(?m)^Type=simple\s*$", unit);
        Assert.DoesNotMatch(@"(?m)^Before=", unit);
        Assert.Matches(@"(?m)^Nice=10\s*$", unit);
        Assert.Matches(@"(?m)^IOSchedulingClass=best-effort\s*$", unit);
        Assert.Matches(@"(?m)^IOSchedulingPriority=7\s*$", unit);
        Assert.Matches(@"(?m)^ConditionPathExists=/usr/lib/couchbox/couchbox-prefetch\s*$", unit);
        Assert.Matches(@"(?m)^TimeoutStopSec=5\s*$", unit);
        Assert.DoesNotMatch(@"(?m)^Before=.*(kiosk|launcher|multi-user)", unit);

        // Nothing is ordered after it.
        foreach (var file in Directory.GetFiles(ScriptBox.Image("mkosi.extra/etc/systemd/system"), "*.service"))
        {
            foreach (var line in File.ReadAllLines(file).Where(l => l.StartsWith("After=", StringComparison.Ordinal) || l.StartsWith("Requires=", StringComparison.Ordinal) || l.StartsWith("Wants=", StringComparison.Ordinal)))
            {
                Assert.DoesNotContain("couchbox-prefetch", line);
            }
        }
    }

    [Fact]
    public void The_bootlog_service_is_enabled_in_the_preset_and_the_postinst()
    {
        var preset = Read("mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        var postinst = Read("mkosi.postinst.chroot");
        foreach (var unit in new[] { "couchbox-bootlog.service" })
        {
            Assert.Contains("enable " + unit, preset);
            Assert.Matches($@"systemctl enable [^\n]*{Regex.Escape(unit)}", postinst);
        }

        foreach (var script in new[] { "couchbox-bootlog" })
        {
            Assert.Matches($@"chmod 755[^#]*/usr/lib/couchbox/{script}", postinst.Replace("\\\n", " "));
            Assert.Contains($"bash -n /usr/lib/couchbox/{script}", postinst);
        }
    }

    [Fact]
    public void The_bootlog_unit_can_never_delay_the_boot()
    {
        var unit = Read("mkosi.extra/etc/systemd/system/couchbox-bootlog.service");
        Assert.DoesNotContain("Requires=", unit);
        Assert.DoesNotContain("RequiresMountsFor", unit);
        Assert.Matches(@"(?m)^After=local-fs\.target systemd-udev-trigger\.service\s*$", unit);
        Assert.Contains("Type=simple", unit);
        Assert.Contains("WantedBy=multi-user.target", unit);
    }

    [Fact]
    public void Nothing_is_ordered_after_the_bootlog_unit()
    {
        foreach (var file in Directory.GetFiles(ScriptBox.Image("mkosi.extra/etc/systemd/system"), "*.service"))
        {
            if (Path.GetFileName(file) == "couchbox-bootlog.service")
            {
                continue;
            }

            foreach (var line in File.ReadAllLines(file).Where(l => l.StartsWith("After=", StringComparison.Ordinal) || l.StartsWith("Requires=", StringComparison.Ordinal) || l.StartsWith("Wants=", StringComparison.Ordinal)))
            {
                Assert.DoesNotContain("couchbox-bootlog", line);
            }
        }
    }

    [Fact]
    public void The_temporary_debug_upload_is_gone_and_the_boot_log_no_longer_stages_files_for_it()
    {
        foreach (var file in new[]
        {
            "mkosi.extra/usr/lib/couchbox/couchbox-debug-upload",
            "mkosi.extra/etc/systemd/system/couchbox-debug-upload.service",
            "mkosi.extra/usr/lib/couchbox/debug-upload-enabled",
        })
        {
            Assert.False(File.Exists(ScriptBox.Image(file)), file);
        }

        foreach (var file in new[]
        {
            "mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset",
            "mkosi.postinst.chroot",
            "mkosi.extra/usr/lib/couchbox/couchbox-bootlog",
            "mkosi.extra/etc/tmpfiles.d/couchbox.conf",
        })
        {
            var text = Read(file);
            Assert.DoesNotContain("debug-upload", text);
            Assert.DoesNotContain("stage-$stage", text);
        }
    }

    [Theory]
    [InlineData("kiosk")]
    [InlineData("kiosk-session")]
    public void The_kiosk_scripts_no_longer_say_software_is_forced(string name)
    {
        var text = File.ReadAllText(ScriptBox.Lib(name));
        Assert.DoesNotContain("TEMPORARY", text);
        Assert.Contains("COUCHBOX_GPU", text);
    }

    [Fact]
    public void The_kiosk_script_names_the_switches_and_the_graphics_folder_exists()
    {
        var text = File.ReadAllText(ScriptBox.Lib("kiosk"));
        Assert.Contains("couchbox.gpu=1", text);
        Assert.Contains("couchbox-gpu-off", text);
        Assert.Contains("/var/lib/couchbox/graphics/gpu-failed", text);
        Assert.Contains("d /var/lib/couchbox/graphics 0755 couch couch -", File.ReadAllText(ScriptBox.Image("mkosi.extra/etc/tmpfiles.d/couchbox.conf")));
    }

    [Fact]
    public void The_diag_boot_copy_is_synced_before_and_after_the_rename()
    {
        var script = File.ReadAllText(ScriptBox.Lib("couchbox-diag"));
        var tmp = script.IndexOf("sync -f \"$boot_target.tmp\"", StringComparison.Ordinal);
        var mv = script.IndexOf("mv -f \"$boot_target.tmp\"", StringComparison.Ordinal);
        var dir = script.IndexOf("sync -f \"$(dirname \"$boot_target\")\"", StringComparison.Ordinal);
        Assert.True(tmp > 0 && mv > tmp && dir > mv);
    }
}

public class DiagBootCopyDurabilityTests : IDisposable
{
    private readonly CollectorHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public void The_boot_partition_copy_is_synced_to_the_device_in_the_right_order()
    {
        var log = Path.Combine(_h.Path_, "sync.log");
        _h.Fake("sync", $"echo \"$* | $(ls '{_h.Boot}' | paste -sd ,)\" >> '{log}'");
        _h.Gpu("card0", "i915", "0x8086", render: true);
        var report = _h.Collect();
        Assert.Contains("Boot partition copy: " + Path.Combine(_h.Boot, "couchbox-diagnostics.txt"), report);
        var lines = File.ReadAllLines(log);
        Assert.Equal($"-f {Path.Combine(_h.Boot, "couchbox-diagnostics.txt.tmp")} | couchbox-diagnostics.txt.tmp", lines[0]);
        Assert.Equal($"-f {_h.Boot} | couchbox-diagnostics.txt", lines[1]);
    }
}

public class SplashScriptTests : IDisposable
{
    private readonly ScriptBox _b = new();

    public void Dispose() => _b.Dispose();

    private string Frame(int now, int cols = 70, int rows = 20)
    {
        var (exit, output, err) = _b.Run(ScriptBox.Lib("couchbox-splash"), new()
        {
            ["COUCHBOX_SPLASH_NOW"] = now.ToString(),
            ["COUCHBOX_SPLASH_ONCE"] = "1",
            ["COUCHBOX_SPLASH_COLS"] = cols.ToString(),
            ["COUCHBOX_SPLASH_ROWS"] = rows.ToString(),
        });
        Assert.True(exit == 0, err);
        return output;
    }

    private static int Percent(string frame)
    {
        var m = Regex.Match(frame, @"(\d+)%");
        Assert.True(m.Success);
        return int.Parse(m.Groups[1].Value);
    }

    private static string Plain(string frame) => Regex.Replace(frame, "\u001b\\[[0-9;?]*[A-Za-z]", "");

    [Fact]
    public void Early_frame_shows_the_starting_text()
    {
        var text = Plain(Frame(3));
        Assert.Contains("Starting up, this can take a couple of minutes", text);
        Assert.DoesNotContain("Still starting", text);
    }

    [Fact]
    public void Progress_only_goes_up_and_stays_under_100()
    {
        var last = -1;
        foreach (var t in new[] { 0, 1, 5, 30, 90, 180, 239, 240, 600, 3600, 100000 })
        {
            var p = Percent(Frame(t));
            Assert.InRange(p, 0, 99);
            Assert.True(p >= last, $"{p} after {last} at t={t}");
            last = p;
        }

        Assert.True(Percent(Frame(180)) > 70);
    }

    [Theory]
    [InlineData(239, false)]
    [InlineData(240, true)]
    [InlineData(900, true)]
    public void The_still_starting_text_comes_after_240_seconds(int t, bool slow)
    {
        var text = Plain(Frame(t));
        Assert.Equal(slow, text.Contains("Still starting. This is taking longer than usual. Please wait."));
        Assert.Equal(!slow, text.Contains("Starting up, this can take a couple of minutes"));
    }

    [Fact]
    public void A_narrow_screen_wraps_the_text_and_keeps_all_words()
    {
        var text = Plain(Frame(300, 40, 24));
        foreach (var word in "Still starting. This is taking longer than usual. Please wait.".Split(' '))
        {
            Assert.Contains(word, text);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(300)]
    public void Only_hide_clear_position_and_colour_sequences_are_used(int t)
    {
        var frame = Frame(t);
        var stripped = Regex.Replace(frame, "\u001b\\[(\\?25l|H|2J|\\d+;\\d+H|0m|38;2;\\d+;\\d+;\\d+m)", "");
        Assert.DoesNotContain('\u001b', stripped);
        Assert.StartsWith("\u001b[?25l", frame, StringComparison.Ordinal);
        Assert.DoesNotContain('\a', frame);
    }

    private void Output(string name, string status, string modes)
    {
        _b.Put($"drm/{name}/status", status + "\n");
        _b.Put($"drm/{name}/modes", modes);
    }

    [Fact]
    public void Font_size_follows_the_screen_height()
    {
        Output("card0-HDMI-A-1", "connected", "1920x1080\n1280x720\n");
        var hd = int.Parse(Run("--pixelsize", "drm"));
        Assert.InRange(hd, 35, 70);

        _b.Put("drm/card0-HDMI-A-1/modes", "3840x2160\n1920x1080\n");
        var uhd = int.Parse(Run("--pixelsize", "drm"));
        Assert.InRange(uhd, hd * 2 - 2, hd * 2 + 2);
    }

    [Fact]
    public void Font_size_defaults_to_1080_without_drm_information()
    {
        var def = Run("--pixelsize", "drm");
        Assert.Equal((1080 / 22).ToString(), def);
        Output("card0-DP-1", "disconnected", "3840x2160\n");
        Assert.Equal(def, Run("--pixelsize", "drm"));
        Assert.Equal(def, Run("--pixelsize", "no-such-dir"));
    }

    [Fact]
    public void A_connected_output_is_preferred_over_a_disconnected_one()
    {
        Output("card0-DP-1", "disconnected", "1280x720\n");
        Output("card0-HDMI-A-1", "connected", "3840x2160\n");
        Assert.Equal((2160 / 22).ToString(), Run("--pixelsize", "drm"));
    }

    private string Run(string arg, string dir)
    {
        // Always point at a scratch dir, never the real /sys.
        var env = new Dictionary<string, string> { ["COUCHBOX_DRM_DIR"] = _b.P(dir) };

        var info = _b.Run(ScriptBox.Lib("couchbox-splash"), env, arg: arg);
        return info.Out.Trim();
    }
}

public class SplashPageTests
{
    private static string Page => File.ReadAllText(ScriptBox.Image("mkosi.extra/usr/lib/couchbox/splash/index.html"));

    [Fact]
    public void Page_is_self_contained()
    {
        var page = Page;
        var urls = Regex.Matches(page, @"https?://[^\s""'<>)]*").Select(m => m.Value);
        Assert.All(urls, u => Assert.StartsWith("http://127.0.0.1:8080/", u));
        Assert.DoesNotContain("<link", page);
        Assert.DoesNotContain("src=", page);
        Assert.DoesNotContain("@import", page);
    }

    [Fact]
    public void Page_has_both_messages_and_the_timing()
    {
        var page = Page;
        Assert.Contains("Starting up, this can take a couple of minutes", page);
        Assert.Contains("Still starting. This is taking longer than usual. Please wait.", page);
        Assert.Contains("SLOW_AFTER_SECONDS = 240", page);
        Assert.Contains("#07080c", page);
    }

    [Fact]
    public void Page_polls_the_launcher_and_switches_over()
    {
        var page = Page;
        Assert.Contains("http://127.0.0.1:8080/health", page);
        Assert.Contains("mode: \"no-cors\"", page);
        Assert.Contains("cache: \"no-store\"", page);
        Assert.Contains("location.replace(LAUNCHER)", page);
        Assert.Contains("LAUNCHER = \"http://127.0.0.1:8080/\"", page);
        Assert.Contains(".catch(", page);
        Assert.Matches(@"\[\?&\]s=", page);
        Assert.DoesNotContain("[?&]t=", page);
        Assert.Contains("Date.now() / 1000 - splashEpoch", page);
        Assert.Contains("t > 3600", page);
        Assert.Contains("!isFinite(t)", page);
    }

    [Fact]
    public void Image_config_installs_foot_and_the_postinst_lists_the_splash()
    {
        var conf = File.ReadAllText(ScriptBox.Image("mkosi.conf"));
        Assert.Matches(@"(?m)^\s+foot$", conf);
        Assert.Contains("ImageVersion=0.6.70", conf);
        Assert.DoesNotContain("plymouth", conf);
        var postinst = File.ReadAllText(ScriptBox.Image("mkosi.postinst.chroot"));
        Assert.Matches(@"chmod 755[^#]*/usr/lib/couchbox/couchbox-splash", postinst.Replace("\\\n", " "));
        Assert.Contains("bash -n /usr/lib/couchbox/couchbox-splash", postinst);
    }

    [Fact]
    public void Splash_script_is_clean_bash_and_executable()
    {
        var path = ScriptBox.Lib("couchbox-splash");
        Assert.True(File.GetUnixFileMode(path).HasFlag(UnixFileMode.UserExecute));
        var info = new ProcessStartInfo("/bin/bash", ["-n", path]) { RedirectStandardError = true, UseShellExecute = false };
        using var p = Process.Start(info)!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, err);
    }
}
