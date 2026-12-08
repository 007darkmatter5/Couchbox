using System.Diagnostics;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// Runs the real collector script (image/mkosi.extra/usr/lib/couchbox/couchbox-diag) against a fixture
/// tree: fake /sys, /proc and /dev files, and fake commands on a PATH that holds nothing else, so the
/// result does not depend on the machine running the tests.
/// </summary>
public sealed class CollectorHarness : IDisposable
{
    private static readonly string[] RealTools =
    [
        "bash", "cat", "head", "tail", "sed", "awk", "grep", "tr", "date", "mktemp", "cp", "mv", "rm",
        "ls", "chmod", "mkdir", "readlink", "basename", "dirname", "paste", "timeout", "uname",
        "hostname", "flock", "id", "sleep", "cut", "sort", "wc", "mountpoint", "findmnt", "env", "touch", "sync",
    ];

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "image/mkosi.extra/usr/lib/couchbox/couchbox-diag")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    public static string Script => Path.Combine(RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/couchbox-diag");

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-diag-");

    public CollectorHarness()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Bin);
        Directory.CreateDirectory(Boot);
        foreach (var tool in RealTools)
        {
            var real = new[] { "/usr/bin", "/bin", "/usr/sbin", "/sbin" }
                .Select(d => Path.Combine(d, tool))
                .FirstOrDefault(File.Exists);
            if (real is not null)
            {
                File.CreateSymbolicLink(Path.Combine(Bin, tool), real);
            }
        }

        // Quiet, quick defaults: a network that works.
        Fake("ip", "case \"$*\" in\n  'route show default') echo 'default via 192.168.1.1 dev eth0';;\n  *) echo 'eth0 UP 192.168.1.20/24';;\nesac");
        Fake("getent", "echo '140.82.112.3 github.com'");
        Fake("curl", "exit 0");
    }

    public string Path_ => _dir.FullName;

    public string Root => Path.Combine(_dir.FullName, "root");

    public string Bin => Path.Combine(_dir.FullName, "bin");

    public string Out => Path.Combine(_dir.FullName, "out");

    public string Run => Path.Combine(_dir.FullName, "run");

    public string Boot => Path.Combine(_dir.FullName, "boot");

    public string BootDirs { get; set; } = "";

    /// <summary>The fake kernel log the collector reads (COUCHBOX_DIAG_KLOG); missing file means an empty log.</summary>
    public string KernelLog => Path.Combine(_dir.FullName, "klog.txt");

    /// <summary>More COUCHBOX_DIAG_* variables for one run.</summary>
    public Dictionary<string, string> ExtraEnv { get; } = new();

    /// <summary>Where the script is told to write; defaults to <see cref="Out"/>.</summary>
    public string? OutOverride { get; set; }

    public DiagnosticsPaths Paths => new()
    {
        ReportDir = Out,
        RunDir = Path.Combine(_dir.FullName, "couch-run"),
        StatusDir = Run,
    };

    public string Latest => Path.Combine(Out, "latest.txt");

    public void Fake(string name, string body) => Tool(name, "#!/bin/bash\n" + body + "\n");

    public void Tool(string name, string content)
    {
        var path = Path.Combine(Bin, name);
        File.Delete(path);
        File.WriteAllText(path, content);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public void Remove(string name) => File.Delete(Path.Combine(Bin, name));

    public void Write(string relative, string content)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>A PCI audio device (class 0x0403 HDA by default) bound to a driver, or to none.</summary>
    public void AudioPci(string address = "0000:00:1f.3", string? driver = "snd_hda_intel", string cls = "0x040380",
        string vendor = "0x8086", string device = "0x7728")
    {
        var dir = Path.Combine(Root, "sys/bus/pci/devices", address);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "class"), cls + "\n");
        File.WriteAllText(Path.Combine(dir, "vendor"), vendor + "\n");
        File.WriteAllText(Path.Combine(dir, "device"), device + "\n");
        if (driver is not null)
        {
            var drivers = Path.Combine(Root, "sys/bus/pci/drivers", driver);
            Directory.CreateDirectory(drivers);
            File.CreateSymbolicLink(Path.Combine(dir, "driver"), drivers);
        }
    }

    /// <summary>A DRM card whose device uses the given kernel driver.</summary>
    public void Gpu(string card, string driver, string? vendor = null, bool render = false)
    {
        var drivers = Path.Combine(Root, "sys/bus/drivers", driver);
        Directory.CreateDirectory(drivers);
        var device = Path.Combine(Root, "sys/class/drm", card, "device");
        Directory.CreateDirectory(device);
        File.CreateSymbolicLink(Path.Combine(device, "driver"), drivers);
        if (vendor is not null)
        {
            File.WriteAllText(Path.Combine(device, "vendor"), vendor + "\n");
        }

        if (render)
        {
            Write("dev/dri/renderD128", "");
        }
    }

    public (int Exit, string Output) RunScript()
    {
        var info = new ProcessStartInfo("/bin/bash", Script)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.Environment.Clear();
        info.Environment["PATH"] = Bin;
        info.Environment["COUCHBOX_DIAG_PATH"] = Bin;
        info.Environment["COUCHBOX_DIAG_ROOT"] = Root;
        info.Environment["COUCHBOX_DIAG_OUT"] = OutOverride ?? Out;
        info.Environment["COUCHBOX_DIAG_RUN"] = Run;
        info.Environment["COUCHBOX_DIAG_BOOT_DIRS"] = BootDirs.Length > 0 ? BootDirs : Boot;
        info.Environment["COUCHBOX_DIAG_BOOT_CHECK"] = "0";
        info.Environment["COUCHBOX_DIAG_KLOG"] = KernelLog;
        info.Environment["TMPDIR"] = _dir.FullName;
        foreach (var (key, value) in ExtraEnv)
        {
            info.Environment[key] = value;
        }
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(true);
            throw new TimeoutException("the collector did not finish");
        }

        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    /// <summary>Runs the script and returns the text of latest.txt.</summary>
    public string Collect()
    {
        var (exit, output) = RunScript();
        Assert.True(exit == 0, "collector failed: " + output);
        return File.ReadAllText(Latest);
    }

    public static string Line(string report, string label) =>
        report.Split('\n').First(l => l.StartsWith(label + ": ", StringComparison.Ordinal))[(label.Length + 2)..].Trim();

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

/// <summary>The "TV sound:" line and the "Sound" details block (0.6.15).</summary>
public class CollectorSoundTests : IDisposable
{
    private readonly CollectorHarness _h = new();

    public void Dispose() => _h.Dispose();

    private const string FirmwareFailure =
        "[    5.101] sof-audio-pci-intel-mtl 0000:00:1f.3: firmware: failed to load intel/sof-ipc4/arl/sof-arl.ri (-2)\n" +
        "[    5.102] sof-audio-pci-intel-mtl 0000:00:1f.3: Topology file: intel/sof-ace-tplg/sof-hda-generic.tplg\n" +
        "[    5.103] sof-audio-pci-intel-mtl 0000:00:1f.3: SOF firmware and/or topology file not found.\n" +
        "[    5.104] sof-audio-pci-intel-mtl 0000:00:1f.3: sof_probe_work failed err: -2\n";

    private const string NoCards = "--- no soundcards ---\n";

    [Fact]
    public void A_card_with_an_HDMI_device_is_ready()
    {
        _h.AudioPci();
        _h.Write("proc/asound/cards", " 0 [PCH            ]: HDA-Intel - HDA Intel PCH\n                      HDA Intel PCH at 0x6000000000 irq 160\n");
        _h.Write("proc/asound/pcm", "00-03: HDMI 0 : HDMI 0 : playback 1\n");

        var report = _h.Collect();

        Assert.Equal("ready.", CollectorHarness.Line(report, "TV sound"));
        Assert.Contains("\nSound\nResult: TV sound: ready.", report);
        Assert.Contains("0000:00:1f.3 8086:7728 class 0x040380 driver snd_hda_intel", report);
        Assert.Contains("0 [PCH            ]: HDA-Intel - HDA Intel PCH", report);
    }

    [Fact]
    public void A_card_without_any_HDMI_device_says_so()
    {
        _h.AudioPci();
        _h.Write("proc/asound/cards", " 0 [PCH            ]: HDA-Intel - HDA Intel PCH\n");
        _h.Write("proc/asound/pcm", "00-00: ALC892 Analog : ALC892 Analog : playback 1 : capture 1\n");

        Assert.Equal("ready, but no HDMI output was found on this sound card.", CollectorHarness.Line(_h.Collect(), "TV sound"));
    }

    [Fact]
    public void A_firmware_failure_with_no_card_says_the_firmware_is_missing()
    {
        _h.AudioPci(driver: "snd_sof_pci_intel_mtl");
        _h.Write("proc/asound/cards", NoCards);
        File.WriteAllText(_h.KernelLog, "[    1.0] i915 0000:00:02.0: firmware: failed to load i915/foo.bin (-2)\n" + FirmwareFailure);

        var report = _h.Collect();

        Assert.Equal("not ready. The sound firmware for this PC is missing.", CollectorHarness.Line(report, "TV sound"));
        // Support details: the file names are allowed here, in the Details block only.
        var summary = report[..report.IndexOf("Details\n-------", StringComparison.Ordinal)];
        Assert.DoesNotContain("sof-arl.ri", summary);
        var details = report[report.IndexOf("Details\n-------", StringComparison.Ordinal)..];
        Assert.Contains("firmware: failed to load intel/sof-ipc4/arl/sof-arl.ri (-2)", details);
        Assert.Contains("SOF firmware and/or topology file not found", details);
        Assert.Contains("sof_probe_work failed err: -2", details);
        Assert.Contains("driver snd_sof_pci_intel_mtl", details);
        Assert.Contains("Sound cards: none listed", details);
        Assert.DoesNotContain("i915/foo.bin", details.Split("\nSound\n")[1].Split("\nInput devices")[0]);
    }

    [Fact]
    public void Missing_firmware_for_another_kind_of_device_is_not_a_sound_failure()
    {
        _h.AudioPci();
        _h.Write("proc/asound/cards", NoCards);
        File.WriteAllText(_h.KernelLog, "[    1.0] iwlwifi 0000:00:14.3: firmware: failed to load iwlwifi-ty-a0-gf-a0-89.ucode (-2)\n");

        Assert.Equal("not ready. The sound hardware did not start.", CollectorHarness.Line(_h.Collect(), "TV sound"));
    }

    [Fact]
    public void Audio_hardware_with_no_card_and_no_firmware_failure_did_not_start()
    {
        _h.AudioPci(driver: null);
        _h.Write("proc/asound/cards", NoCards);
        File.WriteAllText(_h.KernelLog, "[    1.0] nothing about sound\n");

        var report = _h.Collect();

        Assert.Equal("not ready. The sound hardware did not start.", CollectorHarness.Line(report, "TV sound"));
        Assert.Contains("driver none (no driver bound)", report);
        Assert.Contains("Kernel log lines about sound firmware: none", report);
    }

    [Fact]
    public void A_machine_without_audio_hardware_says_so()
    {
        _h.Write("proc/asound/cards", NoCards);
        // A PCI device that is not audio must not count.
        _h.AudioPci("0000:00:02.0", "i915", cls: "0x030000", vendor: "0x8086", device: "0x7d55");

        var report = _h.Collect();

        Assert.Equal("no sound hardware found on this box.", CollectorHarness.Line(report, "TV sound"));
        Assert.Contains("Audio devices (PCI class 0x0403 or 0x0401): none", report);
    }

    [Fact]
    public void Without_any_proc_asound_the_report_still_works()
    {
        var report = _h.Collect();

        Assert.Equal("no sound hardware found on this box.", CollectorHarness.Line(report, "TV sound"));
    }

    [Fact]
    public void A_multimedia_audio_class_0401_counts_as_hardware()
    {
        _h.AudioPci(cls: "0x040100");
        _h.Write("proc/asound/cards", NoCards);

        Assert.Equal("not ready. The sound hardware did not start.", CollectorHarness.Line(_h.Collect(), "TV sound"));
    }

    [Fact]
    public void The_TV_sound_line_comes_right_after_the_HDMI_audio_line_and_that_line_is_kept()
    {
        _h.Write("proc/asound/pcm", "00-03: HDMI 0 : HDMI 0 : playback 1\n");

        var lines = _h.Collect().Split('\n').ToList();
        var hdmi = lines.FindIndex(l => l.StartsWith("HDMI audio: ", StringComparison.Ordinal));

        Assert.True(hdmi > 0);
        Assert.StartsWith("TV sound: ", lines[hdmi + 1]);
        Assert.Contains("HDMI or DisplayPort audio device is listed", lines[hdmi]);
    }

    [Fact]
    public void A_journal_line_is_written_when_logger_exists()
    {
        _h.AudioPci();
        _h.Write("proc/asound/cards", " 0 [PCH            ]: HDA-Intel - HDA Intel PCH\n");
        _h.Write("proc/asound/pcm", "00-03: HDMI 0 : HDMI 0 : playback 1\n");
        var log = Path.Combine(_h.Path_, "logger.out");
        _h.Fake("logger", $"echo \"$*\" >> '{log}'");

        _h.Collect();

        Assert.Equal("-t couchbox-diag TV sound ready", File.ReadAllText(log).Trim());
    }

    [Fact]
    public void The_boot_run_waits_for_a_card_but_only_up_to_the_limit()
    {
        _h.AudioPci();
        _h.Write("proc/asound/cards", NoCards);
        _h.ExtraEnv["COUCHBOX_DIAG_SOUND_WAIT"] = "2";

        var report = _h.Collect();

        Assert.Equal("not ready. The sound hardware did not start.", CollectorHarness.Line(report, "TV sound"));
        Assert.Contains("Waited 2 s for the sound card to appear.", report);
    }

    [Fact]
    public void The_wait_does_not_happen_when_the_log_already_shows_the_firmware_failure()
    {
        _h.AudioPci();
        _h.Write("proc/asound/cards", NoCards);
        File.WriteAllText(_h.KernelLog, FirmwareFailure);
        _h.ExtraEnv["COUCHBOX_DIAG_SOUND_WAIT"] = "30";

        var report = _h.Collect();

        Assert.DoesNotContain("Waited", report);
    }

    [Fact]
    public void The_boot_unit_sets_a_short_sound_wait_inside_its_own_time_limit()
    {
        var unit = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/systemd/system/couchbox-diag-boot.service"));

        Assert.Contains("Environment=COUCHBOX_DIAG_SOUND_WAIT=10", unit);
        Assert.Contains("TimeoutStartSec=420", unit);
    }
}

public class CollectorSummaryTests : IDisposable
{
    private readonly CollectorHarness _h = new();

    public void Dispose() => _h.Dispose();

    private const string FullVainfo =
        "#!/bin/bash\necho 'vainfo: VA-API version: 1.22'\necho '      VAProfileH264Main : VAEntrypointVLD'\necho '      VAProfileH264Main : VAEntrypointEncSlice'";

    [Theory]
    [InlineData("i915")]
    [InlineData("xe")]
    public void A_PC_with_intel_graphics_reports_quick_sync(string driver)
    {
        _h.Gpu("card0", driver, "0x8086", render: true);
        _h.Tool("vainfo", FullVainfo + "\n");

        var report = _h.Collect();

        Assert.Equal("Intel", CollectorHarness.Line(report, "GPU vendor"));
        Assert.Equal(driver, CollectorHarness.Line(report, "GPU driver"));
        Assert.Contains("Quick Sync decode and transcode", CollectorHarness.Line(report, "Video path"));
        Assert.Contains("listed VA profiles", CollectorHarness.Line(report, "VA-API"));
    }

    [Fact]
    public void Intel_where_vainfo_lists_decode_only_is_not_called_transcode()
    {
        _h.Gpu("card0", "xe", "0x8086", render: true);
        _h.Fake("vainfo", "echo 'VAProfileH264Main : VAEntrypointVLD'");

        var report = _h.Collect();

        Assert.Contains("Quick Sync decode", CollectorHarness.Line(report, "Video path"));
        Assert.DoesNotContain("decode and transcode", CollectorHarness.Line(report, "Video path"));
    }

    [Fact]
    public void The_pc_image_fragment_ships_the_va_api_packages_and_the_pi_one_does_not()
    {
        var dir = Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.conf.d");
        var pc = File.ReadAllLines(Path.Combine(dir, "10-pc.conf")).Select(l => l.Trim()).ToArray();
        var pi = File.ReadAllText(Path.Combine(dir, "10-pi.conf"));
        Assert.Contains("vainfo", pc);
        Assert.Contains("intel-media-va-driver-non-free", pc);
        Assert.DoesNotContain("vainfo", pi);
        Assert.DoesNotContain("va-driver", pi);
        Assert.DoesNotContain(pc, l => l.Contains("i965"));

        // The driver is in Debian's non-free component: only the PC fragment enables it.
        Assert.Contains("Repositories=non-free", pc);
        Assert.DoesNotContain(pi.Split('\n').Select(l => l.Trim()), l => l == "Repositories=non-free");
        var common = File.ReadAllText(Path.Combine(dir, "..", "mkosi.conf"));
        Assert.DoesNotContain(common.Split('\n').Select(l => l.Trim()), l => l == "Repositories=non-free");
        Assert.Contains("Repositories=non-free-firmware", common);
    }

    [Fact]
    public void Intel_without_vainfo_or_a_driver_says_so_plainly()
    {
        _h.Gpu("card0", "i915", "0x8086", render: true);

        var report = _h.Collect();

        Assert.Contains("vainfo is not installed", CollectorHarness.Line(report, "VA-API"));
        Assert.Contains("no VA-API driver is installed", CollectorHarness.Line(report, "Video path"));
        Assert.DoesNotContain("Intel Quick Sync decode", CollectorHarness.Line(report, "Video path"));
    }

    [Fact]
    public void Intel_with_a_driver_file_but_no_vainfo_is_not_claimed_to_work()
    {
        _h.Gpu("card0", "i915", "0x8086", render: true);
        _h.Write("usr/lib/x86_64-linux-gnu/dri/iHD_drv_video.so", "");

        var report = _h.Collect();

        Assert.Contains("iHD_drv_video.so", CollectorHarness.Line(report, "VA-API"));
        Assert.Contains("not tested", CollectorHarness.Line(report, "Video path"));
    }

    [Fact]
    public void Intel_where_vainfo_finds_nothing_falls_back_to_software()
    {
        _h.Gpu("card0", "i915", "0x8086", render: true);
        _h.Fake("vainfo", "echo 'libva error: va_getDriverName() failed'; exit 1");

        var report = _h.Collect();

        Assert.Contains("did not list VA profiles", CollectorHarness.Line(report, "VA-API"));
        Assert.DoesNotContain("not installed", CollectorHarness.Line(report, "VA-API"));
        Assert.Contains("software fallback", CollectorHarness.Line(report, "Video path"));
    }

    [Fact]
    public void A_Raspberry_Pi_with_v3d_and_vc4_is_not_called_quick_sync()
    {
        _h.Gpu("card0", "vc4-drm");
        _h.Gpu("card1", "v3d", render: true);
        _h.Write("proc/device-tree/model", "Raspberry Pi 4 Model B Rev 1.5\0");

        var report = _h.Collect();

        Assert.Equal("Raspberry Pi (Broadcom)", CollectorHarness.Line(report, "GPU vendor"));
        var drivers = CollectorHarness.Line(report, "GPU driver");
        Assert.StartsWith("v3d", drivers);
        Assert.Contains("vc4-drm", drivers);
        var path = CollectorHarness.Line(report, "Video path");
        Assert.DoesNotContain("Quick Sync", path);
        Assert.Contains("no VA-API", path);
        Assert.Equal("Raspberry Pi 4 Model B Rev 1.5", CollectorHarness.Line(report, "Machine"));
    }

    [Fact]
    public void A_Pi_with_only_vc4_is_still_a_Pi()
    {
        _h.Gpu("card0", "vc4");

        var report = _h.Collect();

        Assert.Equal("Raspberry Pi (Broadcom)", CollectorHarness.Line(report, "GPU vendor"));
        Assert.Equal("vc4", CollectorHarness.Line(report, "GPU driver"));
    }

    [Theory]
    [InlineData("virtio_gpu")]
    [InlineData("virtio-pci")]
    [InlineData("bochs-drm")]
    [InlineData("bochs")]
    public void QEMU_graphics_are_virtual(string driver)
    {
        _h.Gpu("card0", driver, "0x1af4", render: true);

        var report = _h.Collect();

        Assert.Equal("virtual", CollectorHarness.Line(report, "GPU vendor"));
        Assert.Contains("virtual GPU", CollectorHarness.Line(report, "Video path"));
        Assert.DoesNotContain("Quick Sync", CollectorHarness.Line(report, "Video path"));
    }

    [Fact]
    public void No_gpu_at_all_is_reported_not_guessed()
    {
        var report = _h.Collect();

        Assert.Equal("unknown", CollectorHarness.Line(report, "GPU vendor"));
        Assert.Equal("not found", CollectorHarness.Line(report, "GPU driver"));
        Assert.Contains("software only", CollectorHarness.Line(report, "Video path"));
    }

    [Fact]
    public void An_unknown_driver_with_an_intel_vendor_id_is_still_intel()
    {
        _h.Gpu("card0", "somethingnew", "0x8086", render: true);

        Assert.Equal("Intel", CollectorHarness.Line(_h.Collect(), "GPU vendor"));
    }

    [Fact]
    public void HDMI_audio_is_found_from_proc_asound_without_aplay()
    {
        _h.Write("proc/asound/pcm", "00-03: HDMI 0 : HDMI 0 : playback 1\n");

        Assert.Contains("HDMI or DisplayPort audio device is listed", CollectorHarness.Line(_h.Collect(), "HDMI audio"));
    }

    [Fact]
    public void HDMI_audio_is_found_from_aplay_when_it_exists()
    {
        _h.Fake("aplay", "echo 'card 0: PCH [HDA Intel PCH], device 3: HDMI 0 [HDMI 0]'");

        Assert.Contains("is listed", CollectorHarness.Line(_h.Collect(), "HDMI audio"));
    }

    [Fact]
    public void Analog_only_audio_is_not_hdmi()
    {
        _h.Write("proc/asound/pcm", "00-00: ALC892 Analog : ALC892 Analog : playback 1 : capture 1\n");

        Assert.Contains("no HDMI or DisplayPort audio device", CollectorHarness.Line(_h.Collect(), "HDMI audio"));
    }

    [Fact]
    public void No_sound_at_all_says_no_hdmi_audio()
    {
        Assert.Contains("no HDMI or DisplayPort audio device", CollectorHarness.Line(_h.Collect(), "HDMI audio"));
    }

    [Fact]
    public void Controllers_are_listed_by_name()
    {
        _h.Write(
            "proc/bus/input/devices",
            "I: Bus=0003 Vendor=045e Product=028e\nN: Name=\"Microsoft X-Box 360 pad\"\nH: Handlers=js0 event5\n\n"
            + "I: Bus=0003 Vendor=046d Product=c31c\nN: Name=\"Logitech USB Keyboard\"\nH: Handlers=sysrq kbd event2\n\n"
            + "I: Bus=0003 Vendor=054c Product=0ce6\nN: Name=\"Wireless Controller\"\nH: Handlers=js1 event6\n");

        var line = CollectorHarness.Line(_h.Collect(), "Controllers");

        Assert.Contains("Microsoft X-Box 360 pad", line);
        Assert.Contains("Wireless Controller", line);
        Assert.DoesNotContain("Keyboard", line);
    }

    [Fact]
    public void No_controllers_says_none_detected()
    {
        _h.Write("proc/bus/input/devices", "I: Bus=0003\nN: Name=\"Logitech USB Keyboard\"\nH: Handlers=kbd event2\n");

        Assert.Equal("none detected", CollectorHarness.Line(_h.Collect(), "Controllers"));
    }

    [Fact]
    public void DNS_that_works_is_reported()
    {
        var report = _h.Collect();

        Assert.Contains("github.com resolves", CollectorHarness.Line(report, "DNS"));
        Assert.Contains("140.82.112.3", CollectorHarness.Line(report, "DNS"));
        Assert.Contains("a default route is set", CollectorHarness.Line(report, "Network"));
    }

    [Fact]
    public void DNS_that_fails_is_reported_and_the_report_is_still_written()
    {
        _h.Fake("getent", "exit 2");
        _h.Fake("ip", "exit 0");
        _h.Fake("curl", "exit 7");

        var report = _h.Collect();

        Assert.Equal("github.com did not resolve", CollectorHarness.Line(report, "DNS"));
        var network = CollectorHarness.Line(report, "Network");
        Assert.Contains("no default route", network);
        Assert.Contains("did not answer", network);
    }

    [Fact]
    public void Ping_is_used_when_it_exists()
    {
        _h.Fake("ping", "exit 0");

        Assert.Contains("ping to 1.1.1.1 succeeded", CollectorHarness.Line(_h.Collect(), "Network"));
    }

    [Fact]
    public void Tools_the_image_does_not_have_are_left_out_without_errors()
    {
        // Nothing but the basics on PATH: no lspci, aplay, vainfo, lsusb, rfkill, dpkg-query, resolvectl, ping.
        var report = _h.Collect();

        Assert.Contains("Couchbox hardware readiness report", report);
        Assert.Contains("Summary", report);
        Assert.Contains("Details", report);
        Assert.DoesNotContain("Mesa:", report);
        Assert.Contains("rfkill is not installed", report);
        Assert.Contains("lsusb is not installed", report);
        Assert.DoesNotContain("Plex", report);
        Assert.DoesNotContain("xone", report);
        Assert.DoesNotContain("inputs.json", report);
        Assert.DoesNotContain("Bluetooth", report);
    }

    [Fact]
    public void Mesa_is_shown_only_when_the_package_exists()
    {
        _h.Fake("dpkg-query", "if [[ \"$*\" == *'${Version}'*mesa-libgallium* ]]; then printf '25.0.7-2'; exit 0; fi; exit 1");

        Assert.Equal("25.0.7-2 (mesa-libgallium)", CollectorHarness.Line(_h.Collect(), "Mesa"));
    }

    [Fact]
    public void Versions_come_from_the_image_files()
    {
        _h.Write("usr/lib/couchbox/version", "0.4.0\n");
        _h.Write("usr/lib/os-release", "PRETTY_NAME=\"Debian GNU/Linux 13 (trixie)\"\nIMAGE_VERSION=0.4.0\n");

        var report = _h.Collect();

        Assert.Equal("0.4.0", CollectorHarness.Line(report, "Couchbox version"));
        Assert.Contains("PRETTY_NAME=\"Debian GNU/Linux 13 (trixie)\"", report);
        Assert.False(File.Exists(Path.Combine(_h.Root, "etc/couchbox/image-build-info")));
        Assert.DoesNotContain("Image\n-----", report);
    }

    [Fact]
    public void A_Pulse_Eight_adapter_counts_as_cec()
    {
        var usb = Path.Combine(_h.Root, "sys/bus/usb/devices/1-2");
        Directory.CreateDirectory(usb);
        File.WriteAllText(Path.Combine(usb, "idVendor"), "2548\n");
        File.WriteAllText(Path.Combine(usb, "idProduct"), "1002\n");

        Assert.Contains("Pulse-Eight", CollectorHarness.Line(_h.Collect(), "CEC adapter"));
    }

    [Fact]
    public void No_cec_says_not_present()
    {
        Assert.Equal("not present", CollectorHarness.Line(_h.Collect(), "CEC adapter"));
    }
}

public class CollectorFilesAndSecretsTests : IDisposable
{
    private readonly CollectorHarness _h = new();

    public void Dispose() => _h.Dispose();

    private const string Secret = "hunter2-wifi-secret";

    [Fact]
    public void Wifi_passwords_and_profiles_are_never_in_the_report_or_any_copy()
    {
        // Things a careless collector might sweep up.
        _h.Write("var/lib/couchbox/network/iwd/Home.psk", $"[Security]\nPassphrase={Secret}\nPreSharedKey=abcdef0123456789\n");
        _h.Write("var/lib/couchbox/network/connections.json", $"{{\"wlan0\":{{\"password\":\"{Secret}\"}}}}");
        _h.Write("etc/shadow", $"root:$y$j9T$salt${Secret}:19000:0:99999:7:::\n");
        _h.Write("etc/wpa_supplicant/wpa_supplicant.conf", $"network={{ psk=\"{Secret}\" }}\n");
        // And a tool that prints one anyway: the last-resort filter must hide it.
        _h.Fake("resolvectl", $"echo 'Global'; echo 'Passphrase={Secret}'; echo 'DNS Servers: 1.1.1.1'");

        _h.Collect();

        var everything = Directory.EnumerateFiles(_h.Out).Concat(Directory.EnumerateFiles(_h.Boot))
            .Select(File.ReadAllText).ToList();
        Assert.True(everything.Count >= 3);
        foreach (var text in everything)
        {
            Assert.DoesNotContain(Secret, text);
            Assert.DoesNotContain("PreSharedKey", text);
            Assert.DoesNotContain("abcdef0123456789", text);
        }

        Assert.Contains("DNS Servers: 1.1.1.1", File.ReadAllText(_h.Latest));
        Assert.Contains("line hidden", File.ReadAllText(_h.Latest));
    }

    [Fact]
    public void The_script_never_reads_the_network_state_or_shadow_files()
    {
        var script = File.ReadAllText(CollectorHarness.Script);

        Assert.DoesNotContain("/var/lib/couchbox/network", script);
        Assert.DoesNotContain("connections.json", script);
        Assert.DoesNotContain("/etc/shadow", script);
        Assert.DoesNotContain("sudo", script);
        Assert.DoesNotContain("iwctl", script);
        Assert.DoesNotContain("wpa_cli", script);
    }

    [Fact]
    public void Latest_and_a_timestamped_copy_are_written_world_readable()
    {
        _h.Collect();

        var stamped = Directory.EnumerateFiles(_h.Out, "couchbox-diag-*.txt").ToList();
        Assert.Single(stamped);
        Assert.Matches(@"couchbox-diag-\d{8}T\d{6}Z\.txt$", stamped[0]);
        Assert.Equal(File.ReadAllText(_h.Latest), File.ReadAllText(stamped[0]));

        var readable = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        foreach (var file in new[] { _h.Latest, stamped[0] })
        {
            var mode = File.GetUnixFileMode(file);
            Assert.Equal(readable | UnixFileMode.UserWrite, mode);
        }

        Assert.Equal(
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
            File.GetUnixFileMode(_h.Out));
        Assert.Empty(Directory.EnumerateFiles(_h.Out, "*.tmp"));
    }

    [Fact]
    public void The_boot_partition_gets_one_file_at_the_top_and_the_footer_says_so()
    {
        Directory.CreateDirectory(Path.Combine(_h.Boot, "a"));
        File.WriteAllText(Path.Combine(_h.Boot, "a", "vmlinuz"), "kernel");

        var report = _h.Collect();

        var copy = Path.Combine(_h.Boot, "couchbox-diagnostics.txt");
        Assert.True(File.Exists(copy));
        Assert.Equal(report, File.ReadAllText(copy));
        Assert.Contains($"Boot partition copy: {copy}", report);
        Assert.Contains($"Latest: {_h.Latest}", report);
        // Nothing else was added, and the slot folder was not touched.
        Assert.Equal(
            new[] { "a", "couchbox-diagnostics.txt" },
            Directory.EnumerateFileSystemEntries(_h.Boot).Select(Path.GetFileName).OrderBy(n => n).ToArray());
        Assert.Equal(new[] { "vmlinuz" }, Directory.EnumerateFiles(Path.Combine(_h.Boot, "a")).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void The_Pi_boot_folder_is_preferred_when_both_exist()
    {
        var firmware = Path.Combine(_h.Path_, "boot-firmware");
        Directory.CreateDirectory(firmware);
        _h.BootDirs = $"{firmware} {_h.Boot}";

        _h.Collect();

        Assert.True(File.Exists(Path.Combine(firmware, "couchbox-diagnostics.txt")));
        Assert.False(File.Exists(Path.Combine(_h.Boot, "couchbox-diagnostics.txt")));
    }

    [Fact]
    public void A_missing_boot_partition_is_said_in_the_footer_and_the_data_copies_are_still_written()
    {
        _h.BootDirs = Path.Combine(_h.Path_, "no-such-boot");

        var report = _h.Collect();

        Assert.Contains("Boot partition copy: not written", report);
        Assert.True(File.Exists(_h.Latest));
        Assert.Single(Directory.EnumerateFiles(_h.Out, "couchbox-diag-*.txt"));
    }

    [Fact]
    public void The_status_file_says_done_with_a_time_the_page_can_compare()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        _h.Collect();

        var status = new HardwareReportService(_h.Paths).ReadStatus();

        Assert.NotNull(status);
        Assert.Equal("done", status!.State);
        Assert.True(status.At >= before);
        Assert.Empty(Directory.EnumerateFiles(_h.Run, "*.tmp"));
    }

    [Fact]
    public void When_the_report_cannot_be_written_the_status_says_failed()
    {
        // A file where the report directory should be.
        File.WriteAllText(Path.Combine(_h.Path_, "blocker"), "x");
        _h.OutOverride = Path.Combine(_h.Path_, "blocker", "reports");

        var (exit, _) = _h.RunScript();

        Assert.NotEqual(0, exit);
        Assert.Equal("failed", new HardwareReportService(_h.Paths).ReadStatus()?.State);
    }

    [Fact]
    public void Only_the_newest_timestamped_copies_are_kept_and_latest_is_never_pruned()
    {
        Directory.CreateDirectory(_h.Out);
        for (var i = 1; i <= 25; i++)
        {
            var old = Path.Combine(_h.Out, $"couchbox-diag-2020010{i % 10}T0000{i:00}Z.txt");
            File.WriteAllText(old, "old");
            File.SetLastWriteTimeUtc(old, new DateTime(2020, 1, 1, 0, 0, i, DateTimeKind.Utc));
        }

        _h.Collect();

        Assert.True(File.Exists(_h.Latest));
        Assert.Equal(20, Directory.EnumerateFiles(_h.Out, "couchbox-diag-*.txt").Count());
    }
}

public class RefreshPathTests : IDisposable
{
    private readonly CollectorHarness _h = new();

    public void Dispose() => _h.Dispose();

    private string Unit(string name) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/systemd/system", name));

    [Fact]
    public void The_path_unit_turns_the_request_file_into_the_root_collector()
    {
        var path = Unit("couchbox-diag.path");
        var service = Unit("couchbox-diag.service");

        Assert.Contains("PathExists=/run/couchbox/diag-request", path);
        Assert.Contains("Unit=couchbox-diag.service", path);
        Assert.Contains("ExecStart=/usr/lib/couchbox/couchbox-diag", service);
        Assert.Contains("rm -f /run/couchbox/diag-request", service);
        // Root service: no User= line means root, same as the updater.
        Assert.DoesNotContain("User=", service);
        Assert.Contains("var-lib-couchbox.mount", service);
    }

    [Fact]
    public void The_launcher_runs_as_couch_and_nothing_in_the_report_path_uses_sudo()
    {
        Assert.Contains("User=couch", Unit("couchbox-launcher.service"));

        var root = CollectorHarness.RepoRoot();
        var files = Directory.EnumerateFiles(Path.Combine(root, "src/Couchbox.Launcher/Diagnostics"))
            .Append(Path.Combine(root, "src/Couchbox.Launcher/Components/Pages/Status.razor"))
            .Append(CollectorHarness.Script)
            .Concat(new[] { "couchbox-diag.service", "couchbox-diag.path", "couchbox-diag-boot.service" }
                .Select(n => Path.Combine(root, "image/mkosi.extra/etc/systemd/system", n)));
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("sudo", text);
            // The launcher only writes a request file; it never starts a process.
            if (file.Contains("Diagnostics") || file.EndsWith(".razor"))
            {
                Assert.DoesNotContain("Process.Start", text);
                Assert.DoesNotContain("ProcessStartInfo", text);
            }
        }
    }

    [Fact]
    public void The_boot_service_waits_for_the_data_partition_and_udev_and_the_units_are_enabled()
    {
        var boot = Unit("couchbox-diag-boot.service");
        Assert.Contains("local-fs.target", boot);
        Assert.Contains("var-lib-couchbox.mount", boot);
        Assert.Contains("systemd-udev-trigger.service", boot);
        Assert.Contains("sleep", boot);
        Assert.DoesNotContain("Before=local-fs.target", boot);

        var root = CollectorHarness.RepoRoot();
        var preset = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset"));
        Assert.Contains("enable couchbox-diag-boot.service", preset);
        Assert.Contains("enable couchbox-diag.path", preset);
        var postinst = File.ReadAllText(Path.Combine(root, "image/mkosi.postinst.chroot"));
        Assert.Contains("systemctl enable couchbox-diag-boot.service couchbox-diag.path", postinst);

        var tmpfiles = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        Assert.Contains("d /var/lib/couchbox/diagnostics 0755 root root -", tmpfiles);
        Assert.Contains("d /run/couchbox-diag 0755 root root -", tmpfiles);
        Assert.Contains("d /run/couchbox 0755 couch couch -", tmpfiles);

        Assert.Contains("ImageVersion=0.6.19", File.ReadAllText(Path.Combine(root, "image/mkosi.conf")));
    }

    [Fact]
    public void Pressing_refresh_only_drops_a_request_file_and_returns_at_once()
    {
        var paths = _h.Paths;
        var model = new StatusReportModel(new HardwareReportService(paths));

        model.Refresh();

        Assert.True(model.Collecting);
        Assert.Equal(StatusReportModel.CollectingMessage, model.Message);
        Assert.Equal(new[] { "diag-request" }, Directory.EnumerateFiles(paths.RunDir).Select(Path.GetFileName).ToArray());
        // Nothing was collected by the launcher itself.
        Assert.False(File.Exists(paths.LatestFile));
        Assert.False(File.Exists(paths.StatusFile));
    }

    [Fact]
    public void The_whole_loop_works_with_the_request_file_and_the_real_collector()
    {
        _h.Gpu("card0", "i915", "0x8086", render: true);
        Directory.CreateDirectory(_h.Out);
        File.WriteAllText(_h.Latest, "OLD REPORT\n");
        var paths = _h.Paths;
        var model = new StatusReportModel(new HardwareReportService(paths));
        model.Load();
        Assert.Contains("OLD REPORT", model.Text);

        model.Refresh();
        model.Tick();
        Assert.True(model.Collecting, "nothing has run yet");
        Assert.Contains("OLD REPORT", model.Text);

        // What the path unit and the root service do: remove the request, run the collector.
        File.Delete(paths.RequestFile);
        _h.Collect();
        model.Tick();

        Assert.False(model.Collecting);
        Assert.Contains("Couchbox hardware readiness report", model.Text);
        Assert.DoesNotContain("OLD REPORT", model.Text);
        Assert.Contains("New hardware report collected", model.Message);
    }
}

public class StatusReportModelTests : IDisposable
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-report-");
    private readonly ManualTime _time = new();
    private readonly DiagnosticsPaths _paths;

    public StatusReportModelTests()
    {
        _paths = new DiagnosticsPaths
        {
            ReportDir = Path.Combine(_dir.FullName, "reports"),
            RunDir = Path.Combine(_dir.FullName, "run"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
        };
    }

    public void Dispose() => _dir.Delete(true);

    private StatusReportModel Model() => new(new HardwareReportService(_paths), _time);

    private void WriteReport(string text)
    {
        Directory.CreateDirectory(_paths.ReportDir);
        File.WriteAllText(_paths.LatestFile, text);
    }

    private void WriteStatus(string state, long at)
    {
        Directory.CreateDirectory(_paths.StatusDir);
        File.WriteAllText(_paths.StatusFile, $"state={state}\nat={at}\n");
    }

    private long Now => _time.Now.ToUnixTimeSeconds();

    [Fact]
    public void Opening_reads_the_file_that_is_already_there_and_asks_for_nothing()
    {
        WriteReport("Couchbox hardware readiness report\nGPU vendor: Intel\n");
        var model = Model();

        model.Load();

        Assert.Contains("GPU vendor: Intel", model.Text);
        Assert.False(model.Collecting);
        Assert.Contains("Report from ", model.Message);
        Assert.Contains(" UTC.", model.Message);
        Assert.False(Directory.Exists(_paths.RunDir), "opening must not create a request");
        Assert.False(File.Exists(_paths.RequestFile));
    }

    [Fact]
    public void Opening_with_no_report_gives_a_friendly_message()
    {
        var model = Model();

        model.Load();

        Assert.Null(model.Text);
        Assert.Equal(StatusReportModel.NoReportMessage, model.Message);
        Assert.Contains("Press Refresh report", model.Message);
        Assert.False(File.Exists(_paths.RequestFile));
    }

    [Fact]
    public void A_report_that_cannot_be_read_gives_a_friendly_message()
    {
        WriteReport("secret-free text\n");
        File.SetUnixFileMode(_paths.LatestFile, UnixFileMode.None);
        if (Environment.IsPrivilegedProcess)
        {
            return; // root can read anything, so there is nothing to show
        }

        var model = Model();

        model.Load();

        Assert.Null(model.Text);
        Assert.Equal(StatusReportModel.UnreadableMessage, model.Message);
    }

    [Fact]
    public void A_huge_file_is_cut_short_rather_than_filling_memory()
    {
        WriteReport(new string('x', HardwareReportService.MaxBytes + 5000));
        var model = Model();

        model.Load();

        Assert.True(model.Text!.Length < HardwareReportService.MaxBytes + 200);
        Assert.Contains("The rest of the report is not shown", model.Text);
    }

    [Fact]
    public void Refresh_says_it_is_collecting_and_a_second_press_does_not_ask_again()
    {
        var model = Model();

        model.Refresh();
        Assert.Equal("Collecting a new hardware report.", model.Message);
        File.Delete(_paths.RequestFile);

        model.Refresh();

        Assert.Equal(StatusReportModel.StillCollectingMessage, model.Message);
        Assert.False(File.Exists(_paths.RequestFile));
    }

    [Fact]
    public void A_status_from_an_earlier_run_does_not_finish_a_new_refresh()
    {
        WriteReport("OLD\n");
        WriteStatus("done", Now - 600);
        var model = Model();
        model.Load();

        model.Refresh();
        _time.Now += TimeSpan.FromSeconds(3);
        model.Tick();

        Assert.True(model.Collecting);
        Assert.Contains("OLD", model.Text);
    }

    [Fact]
    public void When_the_collector_finishes_the_new_text_is_shown()
    {
        WriteReport("OLD\n");
        var model = Model();
        model.Load();
        model.Refresh();
        File.Delete(_paths.RequestFile);

        WriteStatus("running", Now + 1);
        _time.Now += TimeSpan.FromSeconds(2);
        model.Tick();
        Assert.True(model.Collecting);

        WriteReport("NEW\n");
        WriteStatus("done", Now);
        model.Tick();

        Assert.False(model.Collecting);
        Assert.Contains("NEW", model.Text);
        Assert.Contains("New hardware report collected", model.Message);
    }

    [Fact]
    public void A_failed_collect_is_explained_and_the_old_report_stays()
    {
        WriteReport("OLD\n");
        var model = Model();
        model.Load();
        model.Refresh();
        File.Delete(_paths.RequestFile);

        _time.Now += TimeSpan.FromSeconds(4);
        WriteStatus("failed", Now);
        model.Tick();

        Assert.False(model.Collecting);
        Assert.Equal(StatusReportModel.CollectFailedMessage, model.Message);
        Assert.Contains("OLD", model.Text);
    }

    [Fact]
    public void A_request_nobody_picks_up_is_given_up_on_politely()
    {
        var model = Model();
        model.Refresh();

        _time.Now += StatusReportModel.StartTimeout + TimeSpan.FromSeconds(1);
        model.Tick();

        Assert.False(model.Collecting);
        Assert.Equal(StatusReportModel.DidNotStartMessage, model.Message);
    }

    [Fact]
    public void A_collect_that_never_ends_stops_the_waiting()
    {
        var model = Model();
        model.Refresh();
        File.Delete(_paths.RequestFile);
        WriteStatus("running", Now);

        _time.Now += StatusReportModel.CollectTimeout + TimeSpan.FromSeconds(1);
        model.Tick();

        Assert.False(model.Collecting);
        Assert.Equal(StatusReportModel.TooSlowMessage, model.Message);
    }

    [Fact]
    public void If_the_request_cannot_be_written_the_message_is_friendly()
    {
        // RunDir is a file, so nothing can be created in it.
        File.WriteAllText(Path.Combine(_dir.FullName, "run"), "x");
        var model = Model();

        model.Refresh();

        Assert.False(model.Collecting);
        Assert.Equal(StatusReportModel.CouldNotAskMessage, model.Message);
    }

    [Fact]
    public void Up_down_left_right_scroll_and_select_refreshes_but_back_is_left_alone()
    {
        var model = Model();
        var seen = new List<ReportScroll>();
        model.ScrollRequested += seen.Add;

        Assert.True(model.Handle(NavCommand.Up)); // on Refresh report: scrolls
        Assert.True(model.Handle(NavCommand.Down)); // moves the highlight, no scroll
        Assert.Equal(StatusButton.PlaySound, model.Focus);
        Assert.True(model.Handle(NavCommand.Down)); // and again
        Assert.Equal(StatusButton.CanRun, model.Focus);
        Assert.True(model.Handle(NavCommand.Right));
        Assert.True(model.Handle(NavCommand.Left));
        Assert.False(model.Handle(NavCommand.Back));

        Assert.Equal(
            new[] { new ReportScroll(-1, false), new ReportScroll(1, true), new ReportScroll(-1, true) },
            seen);
        Assert.Equal(3, model.ScrollCount);
        Assert.False(model.Collecting);

        Assert.True(model.Handle(NavCommand.Up)); // back to Play test sound, no scroll
        Assert.Equal(StatusButton.PlaySound, model.Focus);
        Assert.True(model.Handle(NavCommand.Up)); // back to Refresh report, no scroll
        Assert.Equal(StatusButton.Refresh, model.Focus);
        Assert.Equal(3, model.ScrollCount);

        Assert.True(model.Handle(NavCommand.Select));
        Assert.True(model.Collecting);
    }
}
