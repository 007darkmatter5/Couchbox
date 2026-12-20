using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Hardware;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public class CanRunAuditTests
{
    private static string Report(string machine, string vendor, string driver, string path, string vaapi = "") =>
        "Couchbox hardware readiness report\n==================================\n"
        + (machine.Length > 0 ? $"Machine: {machine}\n" : string.Empty)
        + $"\nSummary\n-------\nGPU vendor: {vendor}\nGPU driver: {driver}\nVideo path: {path}\nVA-API: {vaapi}\nHDMI audio: x\n";

    private static CanRunAudit Intel(string path) => CanRunAudit.FromText(Report("GEEKOM IT15", "Intel", "i915", path));

    [Fact]
    public void Intel_transcode()
    {
        var a = Intel("Intel Quick Sync decode and transcode (VA-API)");
        Assert.Equal(MachineClass.IntelPc, a.Machine);
        Assert.Equal(PlexState.IntelTranscode, a.Plex);
        Assert.Contains("Couchbox has not yet transcoded a real video on this box to confirm it.", a.PlexParagraphs);
    }

    [Theory]
    [InlineData("Intel Quick Sync decode; transcode would fall back to software", PlexState.IntelDecodeOnly)]
    [InlineData("Intel graphics, but VA-API is not working here: software fallback", PlexState.IntelNotWorking)]
    [InlineData("Intel VA-API driver is installed but was not tested (vainfo is not installed)", PlexState.IntelToolMissing)]
    [InlineData("Intel graphics, but no VA-API driver is installed in this image: software fallback", PlexState.IntelNoDriver)]
    [InlineData("software only (no render node)", PlexState.SoftwareOnly)]
    public void Intel_states(string path, PlexState expected)
    {
        Assert.Equal(expected, Intel(path).Plex);
    }

    [Theory]
    [InlineData("VA-API on AMD (decode and transcode)", PlexState.AmdTranscode)]
    [InlineData("VA-API on AMD (decode)", PlexState.AmdDecodeOnly)]
    [InlineData("software fallback", PlexState.SoftwareOnly)]
    public void Amd_states(string path, PlexState expected)
    {
        var a = CanRunAudit.FromText(Report("", "AMD", "amdgpu", path));
        Assert.Equal(MachineClass.AmdPc, a.Machine);
        Assert.Equal(expected, a.Plex);
        Assert.Single(a.Games); // no hardware result passed in: every system is still listed, as "still checking"
    }

    [Fact]
    public void Nvidia_is_software_only_and_never_transcode()
    {
        var a = CanRunAudit.FromText(Report("", "NVIDIA", "nouveau", "software fallback"));
        Assert.Equal(MachineClass.OtherPc, a.Machine);
        Assert.Equal(PlexState.SoftwareOnly, a.Plex);
    }

    [Fact]
    public void Pi4_pi5_and_unknown_pi()
    {
        const string Pi = "Raspberry Pi (Broadcom)";
        var p4 = CanRunAudit.FromText(Report("Raspberry Pi 4 Model B Rev 1.5", Pi, "vc4", "Raspberry Pi graphics"));
        var p5 = CanRunAudit.FromText(Report("Raspberry Pi 5 Model B Rev 1.0", Pi, "vc4", "Raspberry Pi graphics"));
        var other = CanRunAudit.FromText(Report("Raspberry Pi Zero 2 W", Pi, "vc4", "Raspberry Pi graphics"));

        Assert.Equal(MachineClass.Pi4, p4.Machine);
        Assert.Equal(MachineClass.Pi5, p5.Machine);
        Assert.Equal(MachineClass.UnknownPi, other.Machine);
        Assert.Equal(PlexState.UnknownPi, other.Plex);
        Assert.Contains("couldn't identify which Raspberry Pi", other.PlexParagraphs[1]);
    }

    [Fact]
    public void Virtual_machine_by_vendor_or_video_path()
    {
        Assert.Equal(MachineClass.VirtualMachine, CanRunAudit.FromText(Report("", "virtual", "virtio_gpu", "virtual GPU; software only")).Machine);
        Assert.Equal(MachineClass.VirtualMachine, CanRunAudit.FromText(Report("", "unknown", "x", "virtual GPU; software only")).Machine);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage\nnot a report\n")]
    [InlineData("Summary\nGPU vendor: unknown\nGPU driver: not found\nVideo path: software only (no render node)\n")]
    [InlineData("Summary\nGPU vendor: Intel\nGPU driver: not found\n")]
    public void Anything_it_cannot_read_is_not_guessed(string? text)
    {
        var a = CanRunAudit.FromText(text);
        Assert.Equal(MachineClass.Unknown, a.Machine);
        Assert.False(a.HasContent);
        Assert.Empty(a.Games);
        Assert.Empty(a.PlexParagraphs);
        Assert.Equal(CanRunAudit.UnknownMachineMessage, a.Message);
    }

    [Fact]
    public void Missing_and_unreadable_reports_say_to_press_Refresh_report()
    {
        var missing = CanRunAudit.From(new ReportRead(ReportReadKind.Missing));
        var bad = CanRunAudit.From(new ReportRead(ReportReadKind.Unreadable));
        Assert.Equal(CanRunAudit.NoReportMessage, missing.Message);
        Assert.Equal(CanRunAudit.UnreadableMessage, bad.Message);
        Assert.Contains("Refresh report", missing.Message);
        Assert.Contains("Refresh report", bad.Message);
        Assert.Empty(missing.Games);
    }

    private static readonly string[] OldSystems =
    [
        "NES", "SNES", "Game Boy", "Game Boy Color", "Game Boy Advance", "Nintendo 64", "Nintendo DS", "GameCube", "Master System", "Game Gear",
        "Genesis", "Sega CD", "32X", "Dreamcast", "PlayStation", "PSP", "PC Engine", "PC Engine CD", "Neo Geo", "arcade", "Atari 2600", "DOS",
        "Virtual Boy", "WonderSwan", "Wii", "PlayStation 2", "Saturn", "3DS", "MAME",
    ];

    private static string Joined(IEnumerable<GameGroup> groups) => string.Join(", ", groups.Select(g => g.Systems));

    private static IEnumerable<string> Names(IEnumerable<GameGroup> groups) =>
        groups.SelectMany(g => g.Systems.Split(", ")).Select(n => n.Replace(" (not playable yet)", string.Empty));

    private static string Group(IReadOnlyList<GameGroup> groups, string heading) =>
        groups.SingleOrDefault(g => g.Heading == heading)?.Systems ?? string.Empty;

    private static async Task<IReadOnlyList<GameGroup>> GamesOn(string fixture)
    {
        var hw = await HwFx.Detect(fixture);
        return CanRunAudit.RateGames(hw, HwFx.Needs());
    }

    [Fact]
    public void The_two_earlier_sentences_are_gone_from_the_source_and_the_page_text()
    {
        var src = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Diagnostics/CanRunAudit.cs"))
            + File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Components/Pages/StatusCanRun.razor"));
        Assert.DoesNotContain("GEEKOM", src);
        Assert.DoesNotContain("earlier Couchbox Games and Pi designs", src);
        Assert.DoesNotContain("A weaker PC might do less", src);
    }

    [Fact]
    public async Task A_strong_PC_a_Pi_4_a_Pi_5_and_a_box_without_Vulkan_get_different_lists()
    {
        var pc = await GamesOn("geekom");
        var pi4 = await GamesOn("pi4");
        var pi5 = await GamesOn("pi5");
        var noVulkan = await GamesOn("no-vulkan");
        var software = await GamesOn("software-only");

        Assert.Contains("NES", Group(pc, CanRunAudit.HeadWell));
        Assert.Contains("PSP", Group(pc, CanRunAudit.HeadWell));
        Assert.Contains("Dreamcast", Group(pc, CanRunAudit.HeadWell));
        Assert.Contains("3DS", Group(pc, CanRunAudit.HeadHeavy));
        Assert.Contains("PlayStation 2", Group(pc, CanRunAudit.HeadMight));

        Assert.Contains("Game Boy", Group(pi4, CanRunAudit.HeadWell));
        Assert.Contains("Nintendo DS", Group(pi4, CanRunAudit.HeadMight));
        Assert.Contains("GameCube", Group(pi4, CanRunAudit.HeadHeavy));
        Assert.Contains("PlayStation 2", Group(pi4, CanRunAudit.HeadHeavy));

        Assert.Contains("Nintendo DS", Group(pi5, CanRunAudit.HeadWell));
        Assert.Contains("Dreamcast", Group(pi5, CanRunAudit.HeadMight));
        Assert.Contains("Wii", Group(pi5, CanRunAudit.HeadHeavy));

        // No working Vulkan (a VM, or only a software renderer): the Vulkan-only emulators cannot run.
        foreach (var g in new[] { noVulkan, software })
        {
            Assert.Contains("GameCube", Group(g, CanRunAudit.HeadHeavy));
            Assert.Contains("Wii", Group(g, CanRunAudit.HeadHeavy));
            Assert.Contains("PlayStation 2", Group(g, CanRunAudit.HeadHeavy));
            Assert.Contains("NES", Group(g, CanRunAudit.HeadWell));
        }

        var all = new[] { pc, pi4, pi5, noVulkan };
        Assert.Equal(all.Length, all.Select(Joined).Distinct().Count());
    }

    [Fact]
    public async Task The_list_follows_the_hardware_not_the_report_text()
    {
        var needs = HwFx.Needs();
        var report = Report("GEEKOM IT15", "Intel", "i915", "Intel Quick Sync decode and transcode (VA-API)");
        var strong = CanRunAudit.FromText(report, await HwFx.Detect("geekom"), needs);
        var weak = CanRunAudit.FromText(report, await HwFx.Detect("pi4"), needs);
        Assert.Equal(strong.Plex, weak.Plex);
        Assert.NotEqual(Joined(strong.Games), Joined(weak.Games));
        Assert.Contains("GameCube", Group(weak.Games, CanRunAudit.HeadHeavy));
    }

    [Theory]
    [InlineData("geekom")]
    [InlineData("asrock")]
    [InlineData("pi4")]
    [InlineData("pi5")]
    [InlineData("no-vulkan")]
    [InlineData("software-only")]
    [InlineData("no-tools")]
    public async Task Every_system_ever_listed_is_still_listed_exactly_once_on_every_profile(string fixture)
    {
        var names = Names(await GamesOn(fixture)).ToList();
        Assert.Equal(OldSystems.OrderBy(n => n), names.OrderBy(n => n));
    }

    [Fact]
    public void Every_system_ever_listed_is_still_in_the_catalog_and_has_a_row_in_the_image_file()
    {
        var needs = HwFx.Needs();
        Assert.Equal(OldSystems.OrderBy(n => n), CanRunAudit.GameSystems.Select(s => s.Name.Replace(" (not playable yet)", string.Empty)).OrderBy(n => n));
        Assert.All(CanRunAudit.GameSystems, s => Assert.True(needs.Systems.ContainsKey(s.Id), s.Id));
    }

    [Fact]
    public void A_lean_install_without_Retro_Games_still_rates_every_system_from_the_image_file()
    {
        var onlyFile = SystemNeeds.Load(HwFx.NeedsPath)!;
        var hw = HwFx.Detect("geekom").GetAwaiter().GetResult();
        var groups = CanRunAudit.RateGames(hw, onlyFile);
        Assert.DoesNotContain(groups, g => g.Heading is CanRunAudit.HeadNotRated or CanRunAudit.HeadChecking);
        Assert.Equal(OldSystems.Length, Names(groups).Count());
        // Same ratings as with the Retro Games rows merged over it.
        Assert.Equal(Joined(CanRunAudit.RateGames(hw, HwFx.Needs())), Joined(groups));
    }

    [Fact]
    public async Task The_image_file_copies_of_the_Retro_Games_rows_are_identical_to_the_ones_Retro_Games_brings()
    {
        var root = CollectorHarness.RepoRoot();
        var image = SystemNeeds.Load(HwFx.NeedsPath)!;
        foreach (var file in new[] { "src/Couchbox.Apps.RetroGames/Engine/systems-needs.json", "src/Couchbox.Apps.RetroGames/Engine/GameCube/systems-needs-gc.json" })
        {
            var app = System.Text.Json.JsonSerializer.Deserialize<SystemNeeds>(File.ReadAllText(Path.Combine(root, file)), SystemNeeds.Json)!;
            foreach (var (id, row) in app.Systems)
            {
                Assert.True(image.Systems.ContainsKey(id), id);
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(row), System.Text.Json.JsonSerializer.Serialize(image.Systems[id]));
            }
        }

        // The Systems page ratings of the five Retro Games systems are the same with or without the image copies.
        var merged = HwFx.Needs();
        var appOnly = HwFx.Parse("{\"version\":1,\"graphics\":[],\"reasons\":{},\"systems\":{}}");
        Assert.Empty(appOnly.Systems);
        foreach (var fixture in new[] { "geekom", "asrock", "pi4", "pi5", "no-vulkan", "software-only", "no-tools" })
        {
            var hw = await HwFx.Detect(fixture);
            foreach (var id in new[] { "nes", "snes", "arcade", "n64", "gc" })
            {
                Assert.Equal(merged.Rate(id, id, hw), image.Rate(id, id, hw));
            }
        }
    }

    [Fact]
    public async Task An_app_row_wins_over_the_image_file_row()
    {
        var hw = await HwFx.Detect("pi4");
        var appRow = "{\"systems\":{\"ps2\":{\"needsVulkan\":false,\"works\":{\"minScore\":1}}}}";
        var merged = SystemNeeds.Load(HwFx.NeedsPath, [appRow])!;
        Assert.Equal(SystemTag.Works, merged.Rate("ps2", "PlayStation 2", hw).Tag);
        Assert.Equal(SystemTag.WontWork, SystemNeeds.Load(HwFx.NeedsPath)!.Rate("ps2", "PlayStation 2", hw).Tag);
    }

    [Fact]
    public async Task Before_the_check_has_finished_and_for_unrated_systems_every_system_is_still_listed_with_its_own_group()
    {
        var checking = CanRunAudit.RateGames(null, HwFx.Needs());
        Assert.Equal([CanRunAudit.HeadChecking], checking.Select(g => g.Heading));
        Assert.Equal(OldSystems.Length, Names(checking).Count());

        var noFile = CanRunAudit.RateGames(await HwFx.Detect("geekom"), null);
        Assert.Equal([CanRunAudit.HeadNotRated], noFile.Select(g => g.Heading));
        Assert.Equal(OldSystems.Length, Names(noFile).Count());

        var oneRow = HwFx.Parse("{\"version\":1,\"systems\":{\"nes\":{\"works\":{\"minScore\":1}}}}");
        var partly = CanRunAudit.RateGames(await HwFx.Detect("geekom"), oneRow);
        Assert.Equal("NES", Group(partly, CanRunAudit.HeadWell));
        Assert.Equal(OldSystems.Length - 1, Group(partly, CanRunAudit.HeadNotRated).Split(", ").Length);
    }

    [Fact]
    public async Task Rows_for_new_systems_keep_the_old_per_machine_class_ordering()
    {
        // Heavier systems are never rated better than lighter ones on the same box.
        var needs = HwFx.Needs();
        foreach (var fixture in new[] { "geekom", "pi4", "pi5", "no-vulkan" })
        {
            var hw = await HwFx.Detect(fixture);
            SystemTag T(string id) => needs.Rate(id, id, hw).Tag;
            Assert.True(T("wii") >= T("gc") || T("wii") == SystemTag.WontWork, fixture);
            Assert.True(T("3ds") >= T("ps2") || T("3ds") == SystemTag.WontWork, fixture);
        }

        Assert.Equal(SystemTag.WontWork, needs.Rate("3ds", "3DS", await HwFx.Detect("geekom")).Tag);
    }
}

public class CanRunUiTests : TestContext
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-canrun-");
    private DiagnosticsPaths _paths = null!;
    private HardwareReportService _reports = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _dir.Delete(true);
    }

    private static string Report(string machine, string vendor, string driver, string path) =>
        "Couchbox hardware readiness report\n"
        + (machine.Length > 0 ? $"Machine: {machine}\n" : string.Empty)
        + $"Summary\n-------\nGPU vendor: {vendor}\nGPU driver: {driver}\nVideo path: {path}\nVA-API: x\n";

    private void Setup(string? report, string hardware = "geekom")
    {
        _paths = new DiagnosticsPaths
        {
            ReportDir = Path.Combine(_dir.FullName, "reports"),
            RunDir = Path.Combine(_dir.FullName, "run"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
        };
        if (report is not null)
        {
            Directory.CreateDirectory(_paths.ReportDir);
            File.WriteAllText(_paths.LatestFile, report);
        }

        _reports = new HardwareReportService(_paths);
        var hwPaths = new HardwarePaths { StateDir = Path.Combine(_dir.FullName, "hw"), NeedsFile = HwFx.NeedsPath };
        var store = new HardwareStore(hwPaths);
        if (hardware.Length > 0)
        {
            Assert.True(store.Save(HwFx.Detect(hardware).GetAwaiter().GetResult()));
        }

        Services.AddSingleton(new HardwareService(store, new FixtureHardwareSource(HwFx.Dir("geekom")), log: _ => { }));
        Services.AddSingleton(new SystemNeedsLoader(hwPaths, []));
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton(_paths);
        Services.AddSingleton(_reports);
    }

    private (IRenderedComponent<MainLayout> layout, FakeNavigationManager nav, LauncherNavigation tiles) Render<T>(string path)
        where T : IComponent
    {
        var tiles = Services.GetRequiredService<LauncherNavigation>();
        tiles.Apply(NavCommand.Right);
        tiles.Apply(NavCommand.Select); // Home -> Settings
        tiles.Apply(NavCommand.Select); // Settings -> Status (first tile)
        var nav = Services.GetRequiredService<FakeNavigationManager>();
        nav.NavigateTo(path);
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                b.CloseComponent();
            })));
        return (layout, nav, tiles);
    }

    private IRenderedComponent<MainLayout> RenderCanRun(string? report, string hardware = "geekom")
    {
        Setup(report, hardware);
        return Render<StatusCanRun>("/status/can-run").layout;
    }

    private static string Text(IRenderedComponent<MainLayout> layout) => layout.Find(".canrun").TextContent;

    private IReadOnlyList<IReadOnlyList<object?>> Scrolls() =>
        JSInterop.Invocations
            .Where(i => i.Identifier == "couchboxInput.scrollReport")
            .Select(i => (IReadOnlyList<object?>)i.Arguments.ToList())
            .ToList();

    private static string Section(string text, string heading)
    {
        var start = text.IndexOf(heading, StringComparison.Ordinal);
        Assert.True(start >= 0, heading);
        var rest = text[(start + heading.Length)..];
        var next = new[] { "Should run well", "Might run", "Too heavy for this box", "Not rated yet", "Still checking this box" }
            .Select(h => rest.IndexOf(h, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(rest.Length).Min();
        return rest[..next];
    }

    private static void AssertCommon(string text)
    {
        Assert.Contains(CanRunAudit.Intro, text);
        Assert.Contains(CanRunAudit.PlexPassLine, text);
        Assert.DoesNotContain("GEEKOM", text);
        Assert.DoesNotContain("earlier Couchbox Games and Pi designs", text);
        Assert.DoesNotContain("A weaker PC might do less", text);
        Assert.Contains("Should run well", text);
        Assert.Contains("Too heavy for this box", text);
        Assert.DoesNotContain("%", text);
        Assert.DoesNotContain("VA-API", text);
    }

    [Fact]
    public void Intel_transcode_page()
    {
        var layout = RenderCanRun(Report("GEEKOM IT15", "Intel", "i915", "Intel Quick Sync decode and transcode (VA-API)"));
        var text = Text(layout);

        Assert.Equal("What this box can run", layout.Find("h1.settings-title").TextContent);
        Assert.Contains("This PC can hardware-transcode with Intel Quick Sync. That means it can convert a video into a different format for another TV or phone, using the graphics chip, not just the CPU.", text);
        Assert.Contains("Couchbox has not yet transcoded a real video on this box to confirm it.", text);
        Assert.Contains("Might run", text);
        Assert.Contains("PlayStation 2", Section(text, "Might run"));
        Assert.Contains("3DS (not playable yet)", Section(text, "Too heavy for this box"));
        AssertCommon(text);
        Assert.Empty(layout.FindAll("button"));
    }

    [Fact]
    public void Intel_decode_only_page()
    {
        var layout = RenderCanRun(Report("", "Intel", "i915", "Intel Quick Sync decode; transcode would fall back to software"));
        Assert.Contains("This PC can hardware-decode with Intel Quick Sync, so it should play videos smoothly. Turning a video into a different format (transcoding) would use the CPU, which is slower.", Text(layout));
        AssertCommon(Text(layout));
    }

    [Fact]
    public void Pi4_page()
    {
        var layout = RenderCanRun(Report("Raspberry Pi 4 Model B Rev 1.5", "Raspberry Pi (Broadcom)", "vc4", "x"), "pi4");
        var text = Text(layout);
        Assert.Contains("This Raspberry Pi cannot hardware-transcode for Plex. A later Plex app on this box would be for playing files as they are, not for converting them for other TVs.", text);
        Assert.Contains("For playback: 1080p H.264 can use the Pi's hardware decoder. 4K HEVC can too, if the player knows how to use that decoder. 4K H.264 is too much for this board.", text);
        Assert.Contains("GameCube", Section(text, "Too heavy for this box"));
        Assert.Contains("Nintendo DS", Section(text, "Might run"));
        AssertCommon(text);
    }

    [Fact]
    public void Pi5_page()
    {
        var layout = RenderCanRun(Report("Raspberry Pi 5 Model B Rev 1.0", "Raspberry Pi (Broadcom)", "vc4", "x"), "pi5");
        var text = Text(layout);
        Assert.Contains("For playback: this board has no H.264 hardware decoder, so 1080p H.264 would use the CPU (fine for one stream). 4K HEVC can use the hardware decoder if the player knows how to use it. 4K H.264 is not a living-room experience on this board.", text);
        Assert.Contains("Dreamcast", Section(text, "Might run"));
        Assert.Contains("Wii", Section(text, "Too heavy for this box"));
        AssertCommon(text);
    }

    [Fact]
    public void Virtual_machine_page_rates_by_the_real_check_and_marks_Vulkan_only_systems_too_heavy()
    {
        var layout = RenderCanRun(Report("", "virtual", "virtio_gpu", "virtual GPU; software only"), "software-only");
        var text = Text(layout);
        Assert.Contains("This is a virtual machine, so video is software only. It is not a good box for Plex transcoding.", text);
        Assert.Contains("GameCube", Section(text, "Too heavy for this box"));
        Assert.Contains("NES", Section(text, "Should run well"));
        AssertCommon(text);
    }

    [Fact]
    public void Before_the_hardware_check_has_finished_every_system_is_listed_as_still_checking()
    {
        var text = Text(RenderCanRun(Report("", "Intel", "i915", "software only (no render node)"), hardware: ""));
        var checking = Section(text, "Still checking this box");
        Assert.Contains("NES", checking);
        Assert.Contains("3DS (not playable yet)", checking);
        Assert.DoesNotContain("Should run well", text);
        Assert.DoesNotContain("Too heavy for this box", text);
    }

    [Theory]
    [InlineData("geekom")]
    [InlineData("pi4")]
    [InlineData("no-vulkan")]
    public void No_geekom_or_earlier_design_wording_on_any_profile(string hw)
    {
        var text = Text(RenderCanRun(Report("GEEKOM IT15", "Intel", "i915", "software only (no render node)"), hw));
        Assert.DoesNotContain("GEEKOM", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("weaker PC", text);
        Assert.DoesNotContain("earlier", text);
        Assert.DoesNotContain("has not run these games yet", text);
    }

    [Theory]
    [InlineData(null, CanRunAudit.NoReportMessage)]
    [InlineData("garbage", CanRunAudit.UnknownMachineMessage)]
    public void No_usable_report_shows_a_plain_message_and_nothing_else(string? report, string message)
    {
        var layout = RenderCanRun(report);
        var text = Text(layout);

        Assert.Contains(CanRunAudit.Intro, text);
        Assert.Contains(message, text);
        Assert.DoesNotContain("Plex Pass", text);
        Assert.DoesNotContain("Should run well", text);
        Assert.DoesNotContain("Playing games", text);
    }

    [Fact]
    public void Opening_the_page_never_asks_for_a_report()
    {
        var layout = RenderCanRun(Report("", "Intel", "i915", "software only (no render node)"));
        Assert.NotNull(layout.Find(".canrun"));
        Assert.False(_reports.RequestPending);
        Assert.False(File.Exists(_paths.RequestFile));
        Assert.False(Directory.Exists(_paths.RunDir));
    }

    [Fact]
    public async Task Arrows_scroll_select_does_nothing_and_back_goes_to_Status()
    {
        Setup(Report("", "Intel", "i915", "software only (no render node)"));
        var (layout, nav, tiles) = Render<StatusCanRun>("/status/can-run");

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowUp", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowRight", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowLeft", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));

        layout.WaitForAssertion(() => Assert.Equal(4, Scrolls().Count));
        Assert.Equal(new object?[] { 1, false }, Scrolls()[0].ToArray());
        Assert.Equal(new object?[] { -1, false }, Scrolls()[1].ToArray());
        Assert.Equal(new object?[] { 1, true }, Scrolls()[2].ToArray());
        Assert.Equal(new object?[] { -1, true }, Scrolls()[3].ToArray());
        Assert.Equal(LauncherScreen.CanRun, tiles.Screen);
        Assert.False(File.Exists(_paths.RequestFile));

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));
        Assert.Equal(LauncherScreen.Status, tiles.Screen);
        Assert.Equal("/status", new Uri(nav.Uri).AbsolutePath);
    }
}

public class StatusButtonsTests : TestContext
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-buttons-");
    private DiagnosticsPaths _paths = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _dir.Delete(true);
    }

    private (IRenderedComponent<MainLayout> layout, FakeNavigationManager nav, LauncherNavigation tiles) RenderStatus()
    {
        _paths = new DiagnosticsPaths
        {
            ReportDir = Path.Combine(_dir.FullName, "reports"),
            RunDir = Path.Combine(_dir.FullName, "run"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
        };
        Directory.CreateDirectory(_paths.ReportDir);
        File.WriteAllText(_paths.LatestFile, "Summary\nGPU vendor: Intel\nGPU driver: i915\n");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton(_paths);
        Services.AddSingleton(new HardwareReportService(_paths));
        Services.AddSingleton(new SoundTestService(new SoundPaths
        {
            RunDir = Path.Combine(_dir.FullName, "run"),
            SoundDir = Path.Combine(_dir.FullName, "sound"),
        }));

        var tiles = Services.GetRequiredService<LauncherNavigation>();
        tiles.Apply(NavCommand.Select);
        var nav = Services.GetRequiredService<FakeNavigationManager>();
        nav.NavigateTo("/status");
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<Status>(0);
                b.CloseComponent();
            })));
        return (layout, nav, tiles);
    }

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    private int Scrolls() => JSInterop.Invocations.Count(i => i.Identifier == "couchboxInput.scrollReport");

    [Fact]
    public void Model_rules()
    {
        var model = new StatusReportModel(new HardwareReportService(new DiagnosticsPaths()));
        var scrolls = new List<ReportScroll>();
        model.ScrollRequested += scrolls.Add;

        Assert.Equal(StatusButton.Refresh, model.Focus);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(StatusButton.PlaySound, model.Focus);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(StatusButton.CanRun, model.Focus);
        Assert.Empty(scrolls);

        Assert.True(model.Handle(NavCommand.Right));
        Assert.True(model.Handle(NavCommand.Left));
        Assert.Equal(StatusButton.CanRun, model.Focus);
        Assert.Equal(2, scrolls.Count);

        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(new ReportScroll(1, false), scrolls[^1]);

        Assert.True(model.Handle(NavCommand.Up));
        Assert.Equal(StatusButton.PlaySound, model.Focus);
        Assert.True(model.Handle(NavCommand.Up));
        Assert.Equal(StatusButton.Refresh, model.Focus);
        Assert.Equal(3, scrolls.Count);

        Assert.True(model.Handle(NavCommand.Up));
        Assert.Equal(new ReportScroll(-1, false), scrolls[^1]);
        Assert.False(model.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Down_Up_and_Enter_through_the_launcher()
    {
        var (layout, nav, tiles) = RenderStatus();
        Assert.Equal("Refresh report", Focused(layout));

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        Assert.Equal("Play test sound", Focused(layout));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        Assert.Equal("What this box can run", Focused(layout));
        Assert.Equal(0, Scrolls());

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowUp", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowUp", false));
        Assert.Equal("Refresh report", Focused(layout));
        Assert.Equal(0, Scrolls());

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        Assert.False(File.Exists(_paths.RequestFile), "the second button must not refresh");
        Assert.Equal(LauncherScreen.CanRun, tiles.Screen);
        Assert.Equal("/status/can-run", new Uri(nav.Uri).AbsolutePath);

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));
        Assert.Equal(LauncherScreen.Status, tiles.Screen);
        Assert.Equal("/status", new Uri(nav.Uri).AbsolutePath);

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));
        Assert.Equal(LauncherScreen.Settings, tiles.Screen);
        Assert.Equal(LauncherNavigation.StatusMenuId, tiles.MenuFocusId);
    }

    [Fact]
    public async Task Gamepad_A_on_the_second_button_opens_the_screen()
    {
        var (layout, _, tiles) = RenderStatus();

        await layout.InvokeAsync(() => layout.Instance.OnPadButton(13));
        await layout.InvokeAsync(() => layout.Instance.OnPadButton(13));
        await layout.InvokeAsync(() => layout.Instance.OnPadButton(0));

        Assert.Equal(LauncherScreen.CanRun, tiles.Screen);
    }

    [Fact]
    public void Tab_focus_moves_the_highlight()
    {
        var (layout, _, _) = RenderStatus();
        var buttons = layout.FindAll(".setting-button");

        buttons[2].Focus();
        Assert.Equal("What this box can run", Focused(layout));

        layout.FindAll(".setting-button")[1].Focus();
        Assert.Equal("Play test sound", Focused(layout));

        layout.FindAll(".setting-button")[0].Focus();
        Assert.Equal("Refresh report", Focused(layout));
    }

    [Fact]
    public void Clicking_the_second_button_opens_the_screen()
    {
        var (layout, nav, tiles) = RenderStatus();

        layout.FindAll(".setting-button")[2].Click();

        Assert.Equal(LauncherScreen.CanRun, tiles.Screen);
        Assert.Equal("/status/can-run", new Uri(nav.Uri).AbsolutePath);
        Assert.False(File.Exists(_paths.RequestFile));
    }

    [Fact]
    public void Navigation_paths()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/status/can-run");
        Assert.Equal(LauncherScreen.CanRun, nav.Screen);
        Assert.Equal("/status/can-run", nav.Path);

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Status, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.StatusMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }
}
