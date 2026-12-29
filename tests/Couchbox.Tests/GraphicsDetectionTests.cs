using Couchbox.Launcher.Diagnostics;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// Graphics card detection (0.6.69): gfx-detect on saved hardware descriptions (fake sysfs trees), the kiosk
/// writing the result next to the unchanged renderer line, and the Graphics line on Settings > Status.
/// </summary>
public sealed class GraphicsDetectionTests : IDisposable
{
    private readonly ScriptBox _b = new();

    public void Dispose() => _b.Dispose();

    // One display card on the fake PCI bus. cardN is its DRM card; connectors are "HDMI-A-1=connected" style.
    private void Card(string slot, string vendor, string device, string module, int drm, bool boot = false, string cls = "0x030000",
        bool render = true, params string[] connectors)
    {
        var dev = _b.P($"sys/bus/pci/devices/{slot}");
        Directory.CreateDirectory(dev);
        File.WriteAllText(Path.Combine(dev, "class"), cls + "\n");
        File.WriteAllText(Path.Combine(dev, "vendor"), "0x" + vendor + "\n");
        File.WriteAllText(Path.Combine(dev, "device"), "0x" + device + "\n");
        if (boot)
        {
            File.WriteAllText(Path.Combine(dev, "boot_vga"), "1\n");
        }

        if (module != "none")
        {
            Directory.CreateDirectory(_b.P($"sys/bus/pci/drivers/{module}"));
            File.CreateSymbolicLink(Path.Combine(dev, "driver"), _b.P($"sys/bus/pci/drivers/{module}"));
        }

        // Like the real tree: card0/device is a link to the PCI device.
        var card = _b.P($"sys/class/drm/card{drm}");
        Directory.CreateDirectory(card);
        File.CreateSymbolicLink(Path.Combine(card, "device"), dev);
        if (render)
        {
            var node = _b.P($"sys/class/drm/renderD{128 + drm}");
            Directory.CreateDirectory(node);
            File.CreateSymbolicLink(Path.Combine(node, "device"), dev);
        }

        foreach (var c in connectors)
        {
            var parts = c.Split('=');
            var conn = _b.P($"sys/class/drm/card{drm}-{parts[0]}");
            Directory.CreateDirectory(conn);
            File.WriteAllText(Path.Combine(conn, "status"), parts[1] + "\n");
            if (parts.Length > 2)
            {
                File.WriteAllBytes(Path.Combine(conn, "edid"), new byte[128]);
            }
        }
    }

    private void Audio(string slot, string vendor, string device)
    {
        var dev = _b.P($"sys/bus/pci/devices/{slot}");
        Directory.CreateDirectory(dev);
        File.WriteAllText(Path.Combine(dev, "class"), "0x040300\n");
        File.WriteAllText(Path.Combine(dev, "vendor"), "0x" + vendor + "\n");
        File.WriteAllText(Path.Combine(dev, "device"), "0x" + device + "\n");
    }

    private Dictionary<string, string> Detect()
    {
        var (exit, output, err) = _b.Run(ScriptBox.Lib("gfx-detect"), new() { ["COUCHBOX_GFX_SYSFS"] = _b.P("sys") });
        Assert.True(exit == 0, err);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(l => l[..l.IndexOf('=')], l => l[(l.IndexOf('=') + 1)..]);
    }

    [Fact]
    public void Intel_only()
    {
        Card("0000:00:02.0", "8086", "7d51", "i915", 0, boot: true, connectors: "HDMI-A-1=connected");
        var r = Detect();
        Assert.Equal("intel", r["gfx.family"]);
        Assert.Equal("Intel graphics", r["gfx.name"]);
        Assert.Equal("8086:7d51", r["gfx.pci"]);
        Assert.Equal("i915", r["gfx.module"]);
        Assert.Equal("1", r["gfx.count"]);
        Assert.Equal("connected", r["gfx.tv"]);
        Assert.Equal("1", r["gfx.render"]);
    }

    [Fact]
    public void Amd_only()
    {
        Card("0000:03:00.0", "1002", "73ff", "amdgpu", 0, boot: true, connectors: "DP-1=connected");
        var r = Detect();
        Assert.Equal("amd", r["gfx.family"]);
        Assert.Equal("AMD graphics", r["gfx.name"]);
        Assert.Equal("amdgpu", r["gfx.module"]);
    }

    [Fact]
    public void Nvidia_current_rtx_3060()
    {
        Card("0000:01:00.0", "10de", "2504", "nouveau", 0, boot: true, connectors: "HDMI-A-1=connected");
        Audio("0000:01:00.1", "10de", "228e");
        var r = Detect();
        Assert.Equal("nvidia", r["gfx.family"]);
        Assert.Equal("NVIDIA GeForce RTX 3060", r["gfx.name"]);
        Assert.Equal("10de:2504", r["gfx.pci"]);
        Assert.Equal("1", r["gfx.count"]);
    }

    [Fact]
    public void Nvidia_pascal_gets_its_own_name()
    {
        Card("0000:01:00.0", "10de", "1c03", "nouveau", 0, boot: true, connectors: "HDMI-A-1=connected");
        var r = Detect();
        Assert.Equal("NVIDIA GeForce GTX 1060", r["gfx.name"]);
        Assert.Equal("nvidia", r["gfx.family"]);
    }

    [Fact]
    public void Unknown_nvidia_gets_the_generic_name()
    {
        Card("0000:01:00.0", "10de", "ffff", "none", 0, boot: true, connectors: "HDMI-A-1=connected");
        var r = Detect();
        Assert.Equal("NVIDIA graphics card", r["gfx.name"]);
        Assert.Equal("none", r["gfx.module"]);
    }

    [Fact]
    public void Intel_plus_nvidia_with_the_tv_on_the_nvidia_card()
    {
        Card("0000:00:02.0", "8086", "4680", "i915", 0, boot: true, connectors: "HDMI-A-1=disconnected");
        Card("0000:01:00.0", "10de", "2504", "nouveau", 1, connectors: "HDMI-A-2=connected");
        var r = Detect();
        Assert.Equal("nvidia", r["gfx.family"]);
        Assert.Equal("2", r["gfx.count"]);
        Assert.Equal("connected", r["gfx.tv"]);
        Assert.Contains("Intel graphics", r["gfx.others"]);
    }

    [Fact]
    public void Intel_plus_nvidia_with_the_tv_on_the_intel_card()
    {
        Card("0000:00:02.0", "8086", "4680", "i915", 0, boot: true, connectors: "HDMI-A-1=connected");
        Card("0000:01:00.0", "10de", "2504", "nouveau", 1, connectors: "HDMI-A-2=disconnected");
        var r = Detect();
        Assert.Equal("intel", r["gfx.family"]);
        Assert.Equal("connected", r["gfx.tv"]);
        Assert.Contains("NVIDIA GeForce RTX 3060", r["gfx.others"]);
    }

    [Fact]
    public void A_tv_on_both_cards_prefers_the_dedicated_card()
    {
        Card("0000:00:02.0", "8086", "4680", "i915", 0, boot: true, connectors: "HDMI-A-1=connected");
        Card("0000:01:00.0", "10de", "2504", "nouveau", 1, connectors: "HDMI-A-2=connected");
        Assert.Equal("nvidia", Detect()["gfx.family"]);
    }

    [Fact]
    public void Tv_off_uses_the_card_the_firmware_started_with()
    {
        Card("0000:00:02.0", "8086", "4680", "i915", 0, connectors: "HDMI-A-1=disconnected");
        Card("0000:01:00.0", "10de", "2504", "nouveau", 1, boot: true, connectors: "HDMI-A-2=disconnected");
        var r = Detect();
        Assert.Equal("nvidia", r["gfx.family"]);
        Assert.Equal("none", r["gfx.tv"]);
    }

    [Fact]
    public void No_connector_at_all_is_not_an_error()
    {
        Card("0000:00:02.0", "8086", "7d51", "i915", 0, boot: true);
        var r = Detect();
        Assert.Equal("intel", r["gfx.family"]);
        Assert.Equal("none", r["gfx.tv"]);
    }

    [Fact]
    public void A_laptop_panel_is_not_a_tv_and_an_unknown_connector_with_an_edid_is()
    {
        Card("0000:00:02.0", "8086", "4680", "i915", 0, boot: true, connectors: "eDP-1=connected");
        Card("0000:01:00.0", "1002", "73ff", "amdgpu", 1, connectors: "HDMI-A-1=unknown=edid");
        var r = Detect();
        Assert.Equal("amd", r["gfx.family"]);
        Assert.Equal("connected", r["gfx.tv"]);
    }

    [Fact]
    public void Nvidia_audio_alone_is_not_a_graphics_card()
    {
        Audio("0000:01:00.1", "10de", "228e");
        var r = Detect();
        Assert.Equal("0", r["gfx.count"]);
        Assert.Equal("none", r["gfx.family"]);
    }

    [Fact]
    public void Virtio_machine()
    {
        Card("0000:00:01.0", "1af4", "1050", "none", 0, boot: true, connectors: "Virtual-1=connected");
        var r = Detect();
        Assert.Equal("virtual", r["gfx.family"]);
        Assert.Equal("Virtual graphics (virtio/QEMU)", r["gfx.name"]);
    }

    [Fact]
    public void Qemu_standard_vga_machine()
    {
        Card("0000:00:02.0", "1234", "1111", "bochs-drm", 0, boot: true);
        var r = Detect();
        Assert.Equal("virtual", r["gfx.family"]);
        Assert.Equal("bochs-drm", r["gfx.module"]);
    }

    [Fact]
    public void An_empty_machine_reports_no_card()
    {
        Directory.CreateDirectory(_b.P("sys"));
        Assert.Equal("0", Detect()["gfx.count"]);
    }

    // ---- the kiosk writes it after the unchanged renderer line ----

    [Fact]
    public void The_kiosk_keeps_the_renderer_line_and_adds_the_card_lines_after_it()
    {
        Card("0000:01:00.0", "10de", "2504", "nouveau", 0, boot: true, connectors: "HDMI-A-1=connected");
        _b.Fake("cage", "exit 0");
        _b.Fake("systemd-detect-virt", "echo none");
        _b.Put("cmdline", "quiet\n");
        var env = new Dictionary<string, string>
        {
            ["COUCHBOX_CAGE"] = _b.P("bin/cage"),
            ["COUCHBOX_CMDLINE_FILE"] = _b.P("cmdline"),
            ["COUCHBOX_GPU_FLAG"] = _b.P("gpu-on"),
            ["COUCHBOX_GPU_OFF_FLAG"] = _b.P("gpu-off"),
            ["COUCHBOX_RUN_DIR"] = _b.P("run/couchbox"),
            ["COUCHBOX_DRM_DIR"] = _b.P("sys/class/drm"),
            ["COUCHBOX_GPU_STATE"] = _b.P("data/graphics/gpu-failed"),
            ["COUCHBOX_OS_RELEASE"] = _b.P("os-release"),
            ["COUCHBOX_GFX_SYSFS"] = _b.P("sys"),
            ["COUCHBOX_GFX_DETECT"] = ScriptBox.Lib("gfx-detect"),
        };
        var (exit, _, err) = _b.Run(ScriptBox.Lib("kiosk"), env);
        Assert.True(exit == 0, err);
        var lines = File.ReadAllLines(_b.P("run/couchbox/graphics"));
        Assert.Equal("renderer=software reason=auto driver=nouveau virt=none", lines[0]);
        Assert.Contains("gfx.name=NVIDIA GeForce RTX 3060", lines);
        Assert.Contains("gfx.pci=10de:2504", lines);
    }

    // ---- the Graphics line ----

    private static string File1(string renderer, params string[] gfx) => renderer + "\n" + string.Join("\n", gfx) + "\n";

    [Fact]
    public void Nvidia_in_software_shows_basic_graphics_and_decoding_off()
    {
        var f = GraphicsStatus.Parse(File1("renderer=software reason=auto driver=nouveau virt=none",
            "gfx.family=nvidia", "gfx.name=NVIDIA GeForce RTX 3060", "gfx.pci=10de:2504", "gfx.module=nouveau", "gfx.render=1"));
        Assert.Equal("NVIDIA GeForce RTX 3060 · Basic graphics · Hardware video decoding: Off", GraphicsStatus.Line(f));
    }

    [Fact]
    public void Intel_on_the_gpu_path_shows_the_intel_driver_and_decoding_on()
    {
        var f = GraphicsStatus.Parse(File1("renderer=gpu reason=auto driver=i915 virt=none",
            "gfx.family=intel", "gfx.name=Intel graphics", "gfx.pci=8086:7d51", "gfx.module=i915", "gfx.render=1"));
        Assert.Equal("Intel graphics · Intel driver · Hardware video decoding: On", GraphicsStatus.Line(f));
    }

    [Fact]
    public void Intel_that_fell_back_to_software_shows_basic_graphics()
    {
        var f = GraphicsStatus.Parse(File1("renderer=software reason=fallback driver=i915 virt=none failed=page",
            "gfx.family=intel", "gfx.name=Intel graphics", "gfx.pci=8086:7d51", "gfx.module=i915", "gfx.render=1"));
        Assert.Equal("Intel graphics · Basic graphics · Hardware video decoding: Off", GraphicsStatus.Line(f));
    }

    [Fact]
    public void A_virtual_machine_line()
    {
        var f = GraphicsStatus.Parse(File1("renderer=software reason=auto driver=virtio_gpu virt=kvm",
            "gfx.family=virtual", "gfx.name=Virtual graphics (virtio/QEMU)", "gfx.pci=1af4:1050", "gfx.module=virtio_gpu", "gfx.render=1"));
        Assert.Equal("Virtual graphics (virtio/QEMU) · Basic graphics · Hardware video decoding: Off", GraphicsStatus.Line(f));
    }

    [Fact]
    public void The_main_line_never_shows_module_names_or_ids_but_the_details_do()
    {
        var f = GraphicsStatus.Parse(File1("renderer=software reason=fallback driver=i915 virt=none failed=cage-exit",
            "gfx.family=intel", "gfx.name=Intel graphics", "gfx.pci=8086:7d51", "gfx.slot=0000:00:02.0", "gfx.module=i915",
            "gfx.version=6.12", "gfx.count=1", "gfx.tv=connected", "gfx.render=1"));
        var line = GraphicsStatus.Line(f)!;
        Assert.DoesNotContain("i915", line);
        Assert.DoesNotContain("8086", line);
        var details = GraphicsStatus.Details(f)!;
        Assert.Contains("8086:7d51", details);
        Assert.Contains("Kernel module: i915", details);
        Assert.Contains("Driver version: 6.12", details);
        Assert.Contains("failed: cage-exit", details);
    }

    [Fact]
    public void Decorate_puts_the_line_in_the_summary_and_the_ids_in_the_details_only()
    {
        const string report = "Header\n\nSummary\n-------\nGPU vendor: NVIDIA\n\nDetails\n-------\n\nGPU and kernel command line\n";
        var file = File1("renderer=software reason=auto driver=nouveau virt=none",
            "gfx.family=nvidia", "gfx.name=NVIDIA GeForce RTX 3060", "gfx.pci=10de:2504", "gfx.slot=0000:01:00.0", "gfx.module=nouveau", "gfx.count=1", "gfx.tv=connected");
        var text = GraphicsStatus.Decorate(report, file);
        var summary = text[..text.IndexOf("Details\n-------", StringComparison.Ordinal)];
        Assert.Contains("Graphics: NVIDIA GeForce RTX 3060 · Basic graphics · Hardware video decoding: Off", summary);
        Assert.DoesNotContain("10de", summary);
        Assert.DoesNotContain("nouveau", summary);
        Assert.Contains("PCI id: 10de:2504", text);
    }

    [Fact]
    public void Without_card_lines_the_report_is_unchanged()
    {
        const string report = "Summary\n-------\nx\n\nDetails\n-------\ny\n";
        Assert.Equal(report, GraphicsStatus.Decorate(report, "renderer=software reason=auto driver=none virt=none\n"));
        Assert.Equal(report, GraphicsStatus.Decorate(report, null));
    }

    [Fact]
    public void The_release_is_0_6_69_with_a_plain_whats_new_line()
    {
        var root = CollectorHarness.RepoRoot();
        Assert.Contains("ImageVersion=0.6.70", File.ReadAllText(Path.Combine(root, "image/mkosi.conf")));
        var notes = File.ReadAllText(Path.Combine(root, "whats-new/0.6.69.md"));
        // The update-list tool only reads lines that start with "- " (whats-new/README.md), so check that exact shape.
        Assert.Contains("- Settings → Status now shows which graphics card Couchbox is using.", notes.Split('\n'));
    }
}
