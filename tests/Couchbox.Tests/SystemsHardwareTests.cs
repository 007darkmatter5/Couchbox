using Couchbox.Launcher.Hardware;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Saved tool output for the machines the Systems page is checked against (hand-written or taken from a software renderer; no names, serials or addresses).</summary>
public static class HwFx
{
    public static string Dir(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Hardware", name);

    public static Task<HardwareProfile> Detect(string name, Action<string>? stage = null) =>
        new HardwareDetector(new FixtureHardwareSource(Dir(name))).DetectAsync(stage);

    public static string NeedsPath => Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/share/couchbox/systems.json");

    /// <summary>The Systems data as the launcher reads it: the image file with the rows the Retro Games piece brings merged in (0.6.50).</summary>
    public static SystemNeeds Needs() => SystemNeeds.Load(NeedsPath, [new Couchbox.Launcher.Apps.RetroGamesNeeds(new Couchbox.Launcher.Apps.RetroGamesSystems(Couchbox.Launcher.Apps.GameSystemPacks.All)).NeedsJson])!;

    /// <summary>A copy of a fixture folder a test may change.</summary>
    public static string Copy(string name, string into)
    {
        var target = Path.Combine(into, name + "-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(target);
        foreach (var f in Directory.GetFiles(Dir(name)))
        {
            File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
        }

        return target;
    }

    public static SystemNeeds Parse(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), "couchbox-needs-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, json);
        try
        {
            return SystemNeeds.Load(path)!;
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class HardwareParserTests
{
    private static string Read(string dir, string file) => File.ReadAllText(Path.Combine(HwFx.Dir(dir), file));

    [Fact]
    public void An_x86_cpuinfo_gives_the_model_and_the_thread_count()
    {
        var (model, threads) = HardwareParsers.ParseCpuInfo(Read("geekom", "cpuinfo.txt"));
        Assert.Equal("Intel(R) Core(TM) Ultra 5 225H", model);
        Assert.Equal(14, threads);
        Assert.Equal(("12th Gen Intel(R) Core(TM) i5-12400", 12), HardwareParsers.ParseCpuInfo(Read("asrock", "cpuinfo.txt")));
    }

    [Fact]
    public void An_arm_cpuinfo_has_no_model_name_so_the_board_model_is_used()
    {
        Assert.Equal(("Raspberry Pi 4 Model B Rev 1.4", 4), HardwareParsers.ParseCpuInfo(Read("pi4", "cpuinfo.txt")));
        Assert.Equal(("Raspberry Pi 5 Model B Rev 1.0", 4), HardwareParsers.ParseCpuInfo(Read("pi5", "cpuinfo.txt")));
    }

    [Fact]
    public void Lscpu_gives_cores_and_threads()
    {
        Assert.Equal(("Intel(R) Core(TM) Ultra 5 225H", 14, 14), HardwareParsers.ParseLscpu(Read("geekom", "lscpu.txt")));
        Assert.Equal(("12th Gen Intel(R) Core(TM) i5-12400", 6, 12), HardwareParsers.ParseLscpu(Read("asrock", "lscpu.txt")));
        Assert.Equal(("Cortex-A72", 4, 4), HardwareParsers.ParseLscpu(Read("pi4", "lscpu.txt")));
        Assert.Equal(("Cortex-A76", 4, 4), HardwareParsers.ParseLscpu(Read("pi5", "lscpu.txt")));
    }

    [Fact]
    public void Meminfo_gives_megabytes()
    {
        Assert.Equal(31647, HardwareParsers.ParseMeminfo(Read("geekom", "meminfo.txt")));
        Assert.Equal(64000, HardwareParsers.ParseMeminfo(Read("asrock", "meminfo.txt")));
        Assert.Equal(0, HardwareParsers.ParseMeminfo("nothing here"));
    }

    [Fact]
    public void Lspci_lists_the_display_controllers_only()
    {
        var geekom = HardwareParsers.ParseLspci(Read("geekom", "lspci.txt"));
        Assert.Equal([new PciGpu("8086", "7d51", "Intel Corporation Arrow Lake-P [Intel Graphics]")], geekom);

        // The desktop has two: the processor's UHD 730 and the NVIDIA card (its sound function is not a display controller).
        var asrock = HardwareParsers.ParseLspci(Read("asrock", "lspci.txt"));
        Assert.Equal(["8086:4692", "10de:2503"], asrock.Select(g => g.VendorId + ":" + g.DeviceId));

        // A Raspberry Pi's graphics are not on the PCI list.
        Assert.Empty(HardwareParsers.ParseLspci(Read("pi4", "lspci.txt")));
        Assert.Empty(HardwareParsers.ParseLspci(Read("pi5", "lspci.txt")));
    }

    [Fact]
    public void Vulkan_summary_gives_the_version_and_each_device()
    {
        var (version, devices) = HardwareParsers.ParseVulkanSummary(Read("geekom", "vulkan-summary.txt"));
        Assert.Equal("1.4.309", version);
        var d = Assert.Single(devices);
        Assert.Equal(("Intel(R) Graphics (ARL)", "8086", "7d51"), (d.Name, d.VendorId, d.DeviceId));
        Assert.Equal("PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU", d.Type);
        Assert.False(d.IsSoftware);

        Assert.Equal("V3D 4.2.14.0", Assert.Single(HardwareParsers.ParseVulkanSummary(Read("pi4", "vulkan-summary.txt")).Devices).Name);
        Assert.Equal("V3D 7.1.7.0", Assert.Single(HardwareParsers.ParseVulkanSummary(Read("pi5", "vulkan-summary.txt")).Devices).Name);
    }

    [Fact]
    public void A_real_software_renderer_summary_is_read_and_marked_software()
    {
        // vulkaninfo --summary as printed by Mesa's llvmpipe (not hand-written).
        var (version, devices) = HardwareParsers.ParseVulkanSummary(Read("software-only", "vulkan-summary.txt"));
        Assert.Equal("1.4.309", version);
        var d = Assert.Single(devices);
        Assert.StartsWith("llvmpipe", d.Name);
        Assert.True(d.IsSoftware);
    }

    [Fact]
    public void Video_memory_is_the_device_local_heaps_in_device_order()
    {
        Assert.Equal([15823L], HardwareParsers.ParseVulkanMemoryMb(Read("geekom", "vulkan-full.txt")));
        Assert.Equal([32000L], HardwareParsers.ParseVulkanMemoryMb(Read("asrock", "vulkan-full.txt")));
        // The real llvmpipe output: one device-local heap of about 15.6 GiB.
        Assert.Equal([16002L], HardwareParsers.ParseVulkanMemoryMb(Read("software-only", "vulkan-full.txt")));

        const string two = """
            GPU0:
            VkPhysicalDeviceMemoryProperties:
            memoryHeaps: count = 2
                memoryHeaps[0]:
                    size   = 8589934592 (0x200000000) (8.00 GiB)
                    flags: count = 1
                        MEMORY_HEAP_DEVICE_LOCAL_BIT
                memoryHeaps[1]:
                    size   = 1073741824 (0x40000000) (1.00 GiB)
                    flags: count = 0
            memoryTypes: count = 1
            GPU1:
            VkPhysicalDeviceMemoryProperties:
            memoryHeaps: count = 1
                memoryHeaps[0]:
                    size   = 2147483648 (0x80000000) (2.00 GiB)
                    flags: count = 1
                        MEMORY_HEAP_DEVICE_LOCAL_BIT
            """;
        Assert.Equal([8192L, 2048L], HardwareParsers.ParseVulkanMemoryMb(two));
    }

    [Fact]
    public void The_draw_test_output_gives_the_frames_per_second()
    {
        Assert.Equal(5120, HardwareParsers.ParseDrawFps(Read("geekom", "drawtest.txt")));
        Assert.Null(HardwareParsers.ParseDrawFps("Segmentation fault"));
        Assert.Null(HardwareParsers.ParseDrawFps(null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\0\0\0 garbage : : :\n::\n=====")]
    public void Odd_or_empty_text_gives_empty_answers_and_never_throws(string? text)
    {
        Assert.Equal(("", 0), HardwareParsers.ParseCpuInfo(text));
        Assert.Equal(("", 0, 0), HardwareParsers.ParseLscpu(text));
        Assert.Equal(0, HardwareParsers.ParseMeminfo(text));
        Assert.Empty(HardwareParsers.ParseLspci(text));
        Assert.Empty(HardwareParsers.ParseVulkanSummary(text).Devices);
        Assert.Empty(HardwareParsers.ParseVulkanMemoryMb(text));
    }
}

public class HardwareDetectionTests
{
    [Fact]
    public async Task The_GEEKOM_fixture_is_an_Arc_with_Vulkan_and_a_working_draw_test()
    {
        var p = await HwFx.Detect("geekom");
        Assert.Equal("pc", p.Board);
        Assert.Equal(("Intel(R) Core(TM) Ultra 5 225H", 14, 14, 3493), (p.Cpu.Model, p.Cpu.Cores, p.Cpu.Threads, p.Cpu.Score));
        Assert.Equal(31647, p.RamMb);
        Assert.Equal(("8086", "7d51"), (p.Gpu.VendorId, p.Gpu.DeviceId));
        Assert.Equal(("yes", "1.4.309", "Intel(R) Graphics (ARL)", "works"), (p.Gpu.Vulkan, p.Gpu.VulkanVersion, p.Gpu.VulkanDeviceName, p.Gpu.DrawTest));
        Assert.Equal(15823, p.Gpu.VideoMemoryMb);
        Assert.True(p.VulkanUsable);
    }

    [Fact]
    public async Task The_ASRock_fixture_sees_only_the_Intel_UHD_730_through_Vulkan_without_the_NVIDIA_driver()
    {
        var p = await HwFx.Detect("asrock");
        Assert.Equal(("12th Gen Intel(R) Core(TM) i5-12400", 6, 12), (p.Cpu.Model, p.Cpu.Cores, p.Cpu.Threads));
        Assert.Equal(64000, p.RamMb);
        // The card is on the PCI list but not usable: Vulkan, and so the graphics in use, are the Intel ones.
        Assert.Equal(["8086:4692", "10de:2503"], p.Gpu.Pci.Select(g => g.VendorId + ":" + g.DeviceId));
        Assert.Equal(("8086", "4692", "Intel(R) UHD Graphics 730 (ADL GT1)"), (p.Gpu.VendorId, p.Gpu.DeviceId, p.Gpu.VulkanDeviceName));
        Assert.Equal("yes", p.Gpu.Vulkan);
    }

    [Theory]
    [InlineData("pi4", "pi4", 4, 3, "V3D 4.2.14.0")]
    [InlineData("pi5", "pi5", 4, 7, "V3D 7.1.7.0")]
    public async Task The_Pi_fixtures_find_their_board_and_V3D_graphics_without_a_PCI_graphics_line(string dir, string board, int threads, int gbAtLeast, string gpu)
    {
        var p = await HwFx.Detect(dir);
        Assert.Equal(board, p.Board);
        Assert.StartsWith("Raspberry Pi " + board[2] + " Model B", p.Cpu.Model);
        Assert.Equal(threads, p.Cpu.Threads);
        Assert.True(p.RamMb >= gbAtLeast * 1000);
        Assert.Empty(p.Gpu.Pci);
        Assert.Equal((gpu, "14e4"), (p.Gpu.VulkanDeviceName, p.Gpu.VendorId));
        Assert.Equal(("yes", "works"), (p.Gpu.Vulkan, p.Gpu.DrawTest));
    }

    [Fact]
    public async Task No_Vulkan_devices_is_recorded_as_no_and_the_draw_test_is_not_run()
    {
        var p = await HwFx.Detect("no-vulkan");
        Assert.Equal(("no", "unknown"), (p.Gpu.Vulkan, p.Gpu.DrawTest));
        Assert.Null(p.Gpu.VideoMemoryMb);
        Assert.False(p.VulkanUsable);
        Assert.Equal("8086", p.Gpu.VendorId);
    }

    [Fact]
    public async Task A_software_renderer_is_recorded_as_software_not_as_real_graphics()
    {
        var p = await HwFx.Detect("software-only");
        Assert.Equal(("software", "unknown"), (p.Gpu.Vulkan, p.Gpu.DrawTest));
        Assert.False(p.VulkanUsable);
    }

    [Fact]
    public async Task A_box_without_the_tools_records_unknown_gracefully()
    {
        var p = await HwFx.Detect("no-tools");
        Assert.Equal(("unknown", "unknown", "unknown"), (p.Gpu.Vulkan, p.Gpu.DrawTest, p.Board));
        Assert.Null(p.Cpu.Score);
        Assert.Equal(2, p.Cpu.Threads);
        Assert.Empty(p.Gpu.Pci);
    }

    [Fact]
    public async Task A_draw_test_that_prints_no_frames_is_a_failed_draw_test_and_Vulkan_is_not_usable()
    {
        var dir = HwFx.Copy("geekom", Path.GetTempPath());
        File.WriteAllText(Path.Combine(dir, "drawtest.txt"), "vkmark: failed to create device\n");
        var p = await new HardwareDetector(new FixtureHardwareSource(dir)).DetectAsync();
        Assert.Equal("failed", p.Gpu.DrawTest);
        Assert.False(p.VulkanUsable);
        Directory.Delete(dir, true);
    }

    [Fact]
    public async Task Detection_reports_each_step_in_plain_words()
    {
        var stages = new List<string>();
        await HwFx.Detect("geekom", stages.Add);
        Assert.Equal([DetectStages.Processor, DetectStages.Graphics, DetectStages.DrawTest, DetectStages.Speed, DetectStages.Saving], stages);
        Assert.All(stages, s => Assert.DoesNotMatch("(?i)lspci|vulkaninfo|/proc|cpuinfo|sudo|linux|systemd", s));
    }

    [Fact]
    public async Task The_profile_is_small_json_the_page_can_read_back()
    {
        var dir = Directory.CreateTempSubdirectory("couchbox-hw-");
        try
        {
            var store = new HardwareStore(new HardwarePaths { StateDir = dir.FullName });
            Assert.Null(store.Load());
            var p = await HwFx.Detect("geekom");
            Assert.True(store.Save(p));
            Assert.True(new FileInfo(Path.Combine(dir.FullName, "hardware.json")).Length < 4096);
            Assert.Equal(p, store.Load(), HardwareProfileComparer.Instance);
            File.WriteAllText(Path.Combine(dir.FullName, "hardware.json"), "{ not json");
            Assert.Null(store.Load());
            File.WriteAllText(Path.Combine(dir.FullName, "hardware.json"), new string('x', 70_000));
            Assert.Null(store.Load());
        }
        finally
        {
            dir.Delete(true);
        }
    }
}

/// <summary>Records hold lists, so equality is by the saved text.</summary>
internal sealed class HardwareProfileComparer : IEqualityComparer<HardwareProfile?>
{
    public static readonly HardwareProfileComparer Instance = new();

    public bool Equals(HardwareProfile? x, HardwareProfile? y) =>
        System.Text.Json.JsonSerializer.Serialize(x, HardwareStore.Json) == System.Text.Json.JsonSerializer.Serialize(y, HardwareStore.Json);

    public int GetHashCode(HardwareProfile? obj) => 0;
}

public class HardwareFingerprintTests
{
    private static string Fp(string dir) => new HardwareDetector(new FixtureHardwareSource(dir)).QuickFingerprint();

    [Fact]
    public void The_same_hardware_gives_the_same_fingerprint_and_different_machines_differ()
    {
        Assert.Equal(Fp(HwFx.Dir("geekom")), Fp(HwFx.Dir("geekom")));
        var all = new[] { "geekom", "asrock", "pi4", "pi5", "no-vulkan" }.Select(n => Fp(HwFx.Dir(n))).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    [Fact]
    public void A_changed_processor_graphics_or_memory_changes_it_and_nothing_else_does()
    {
        var tmp = Directory.CreateTempSubdirectory("couchbox-fp-");
        try
        {
            var dir = HwFx.Copy("geekom", tmp.FullName);
            var baseline = Fp(dir);

            // Processor.
            File.WriteAllText(Path.Combine(dir, "cpuinfo.txt"), File.ReadAllText(Path.Combine(dir, "cpuinfo.txt")).Replace("Ultra 5 225H", "Ultra 7 255H"));
            Assert.NotEqual(baseline, Fp(dir));

            // Graphics.
            dir = HwFx.Copy("geekom", tmp.FullName);
            File.WriteAllText(Path.Combine(dir, "lspci.txt"), File.ReadAllText(Path.Combine(dir, "lspci.txt")).Replace("7d51", "7d55"));
            Assert.NotEqual(baseline, Fp(dir));

            // Memory: whole gigabytes count; the few megabytes the kernel keeps do not.
            dir = HwFx.Copy("geekom", tmp.FullName);
            File.WriteAllText(Path.Combine(dir, "meminfo.txt"), "MemTotal:       32100000 kB\n");
            Assert.Equal(baseline, Fp(dir));
            File.WriteAllText(Path.Combine(dir, "meminfo.txt"), "MemTotal:       16000000 kB\n");
            Assert.NotEqual(baseline, Fp(dir));

            // Things the fingerprint does not look at: the speed score, the draw test, the Vulkan texts.
            dir = HwFx.Copy("geekom", tmp.FullName);
            File.WriteAllText(Path.Combine(dir, "score.txt"), "100\n");
            File.WriteAllText(Path.Combine(dir, "drawtest.txt"), "nothing\n");
            Assert.Equal(baseline, Fp(dir));
        }
        finally
        {
            tmp.Delete(true);
        }
    }

    [Fact]
    public void The_order_of_the_graphics_cards_does_not_matter()
    {
        var tmp = Directory.CreateTempSubdirectory("couchbox-fp-");
        try
        {
            var dir = HwFx.Copy("asrock", tmp.FullName);
            var baseline = Fp(dir);
            var lines = File.ReadAllLines(Path.Combine(dir, "lspci.txt"));
            File.WriteAllLines(Path.Combine(dir, "lspci.txt"), [lines[1], lines[0], lines[2]]);
            Assert.Equal(baseline, Fp(dir));
        }
        finally
        {
            tmp.Delete(true);
        }
    }
}

/// <summary>A source that counts how often the slow work was asked for (the boot check must not repeat it for nothing).</summary>
public sealed class CountingSource(IHardwareSource inner) : IHardwareSource
{
    public int Scores;
    public int Vulkans;
    public TaskCompletionSource? HoldScore;
    public IHardwareSource Inner { get; set; } = inner;

    public string? Board() => Inner.Board();

    public string? ReadCpuInfo() => Inner.ReadCpuInfo();

    public string? ReadLscpu() => Inner.ReadLscpu();

    public string? ReadMeminfo() => Inner.ReadMeminfo();

    public string? ReadLspci() => Inner.ReadLspci();

    public Task<string?> VulkanSummaryAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Vulkans);
        return Inner.VulkanSummaryAsync(ct);
    }

    public Task<string?> VulkanFullAsync(CancellationToken ct) => Inner.VulkanFullAsync(ct);

    public Task<string?> DrawTestAsync(CancellationToken ct) => Inner.DrawTestAsync(ct);

    public async Task<int?> ScoreAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Scores);
        if (HoldScore is { } hold)
        {
            await hold.Task;
        }

        return await Inner.ScoreAsync(ct);
    }
}

public class HardwareServiceTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-hwsvc-");

    public void Dispose() => _tmp.Delete(true);

    private HardwareStore Store() => new(new HardwarePaths { StateDir = Path.Combine(_tmp.FullName, "state") });

    [Fact]
    public async Task With_no_result_the_boot_check_runs_the_full_detection_and_saves_it()
    {
        var source = new CountingSource(new FixtureHardwareSource(HwFx.Dir("geekom")));
        var service = new HardwareService(Store(), source, log: _ => { });
        Assert.Null(service.Current);
        Assert.True(await service.CheckAtBootAsync());
        Assert.Equal(1, source.Scores);
        Assert.Equal("pc", service.Current!.Board);
        Assert.Equal(service.Current.Fingerprint, Store().Load()!.Fingerprint);
    }

    [Fact]
    public async Task With_nothing_changed_the_next_boot_does_only_the_quick_check()
    {
        var source = new CountingSource(new FixtureHardwareSource(HwFx.Dir("geekom")));
        await new HardwareService(Store(), source, log: _ => { }).CheckAtBootAsync();
        Assert.Equal(1, source.Scores);

        // A new boot is a new service reading the saved file.
        var next = new HardwareService(Store(), source, log: _ => { });
        Assert.False(await next.CheckAtBootAsync());
        Assert.Equal(1, source.Scores);
        Assert.Equal(1, source.Vulkans);
    }

    [Fact]
    public async Task A_changed_fingerprint_reruns_the_full_detection_and_replaces_the_result()
    {
        var source = new CountingSource(new FixtureHardwareSource(HwFx.Dir("geekom")));
        await new HardwareService(Store(), source, log: _ => { }).CheckAtBootAsync();

        source.Inner = new FixtureHardwareSource(HwFx.Dir("pi4"));
        var next = new HardwareService(Store(), source, log: _ => { });
        Assert.True(await next.CheckAtBootAsync());
        Assert.Equal(2, source.Scores);
        Assert.Equal("pi4", next.Current!.Board);
        Assert.Equal("pi4", Store().Load()!.Board);
    }

    [Fact]
    public async Task Check_this_box_again_runs_detection_even_when_nothing_changed_and_shows_its_steps()
    {
        var source = new CountingSource(new FixtureHardwareSource(HwFx.Dir("geekom"))) { HoldScore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var service = new HardwareService(Store(), source, log: _ => { });
        var seen = new List<string>();
        service.Changed += () =>
        {
            if (service.Stage is { } s && seen.LastOrDefault() != s)
            {
                seen.Add(s);
            }
        };

        var run = service.RunAsync();
        for (var i = 0; i < 300 && source.Scores == 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.True(service.Running);
        Assert.Equal(DetectStages.Speed, service.Stage);
        // Pressing it again while it works joins the same run.
        Assert.Same(run, service.RunAsync());
        source.HoldScore.SetResult();
        await run;
        Assert.False(service.Running);
        Assert.Null(service.Stage);
        Assert.Contains(DetectStages.Speed, seen);
        Assert.Equal(1, source.Scores);

        source.HoldScore = null;
        await service.RunAsync();
        Assert.Equal(2, source.Scores);
    }

    [Fact]
    public async Task A_failing_source_never_throws_and_keeps_the_old_result()
    {
        var source = new CountingSource(new FixtureHardwareSource(HwFx.Dir("geekom")));
        var service = new HardwareService(Store(), source, log: _ => { });
        await service.RunAsync();
        var before = service.Current;
        source.Inner = new ThrowingSource();
        await service.RunAsync();
        Assert.Same(before, service.Current);
        Assert.False(service.Running);
    }

    private sealed class ThrowingSource : IHardwareSource
    {
        public string? Board() => throw new InvalidOperationException();

        public string? ReadCpuInfo() => throw new InvalidOperationException();

        public string? ReadLscpu() => null;

        public string? ReadMeminfo() => null;

        public string? ReadLspci() => null;

        public Task<string?> VulkanSummaryAsync(CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> VulkanFullAsync(CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> DrawTestAsync(CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<int?> ScoreAsync(CancellationToken ct) => Task.FromResult<int?>(null);
    }

    [Fact]
    public async Task The_boot_check_service_waits_while_a_game_runs_and_then_checks()
    {
        var source = new CountingSource(new FixtureHardwareSource(HwFx.Dir("geekom")));
        var service = new HardwareService(Store(), source, log: _ => { });
        var busy = true;
        var check = new HardwareBootCheck(service, () => busy, TimeSpan.Zero, TimeSpan.FromMilliseconds(10), _ => { });
        await check.StartAsync(CancellationToken.None);
        await Task.Delay(100);
        Assert.Equal(0, source.Scores);
        busy = false;
        for (var i = 0; i < 300 && service.Current is null; i++)
        {
            await Task.Delay(10);
        }

        Assert.NotNull(service.Current);
        await check.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task The_speed_test_is_short_when_asked_to_be_and_gives_a_positive_whole_number()
    {
        var score = await CpuBenchmark.RunAsync(TimeSpan.FromMilliseconds(300), CancellationToken.None);
        Assert.True(score > 0);
        Assert.Equal(TimeSpan.FromSeconds(5), CpuBenchmark.Duration);
    }
}
