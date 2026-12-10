using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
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
        Assert.Equal(3, a.Games.Count);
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
        Assert.Empty(other.Games);
        Assert.Equal(CanRunAudit.UnknownPiGamesMessage, other.GamesNote);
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

    [Fact]
    public void Games_groups_follow_the_design()
    {
        var vm = CanRunAudit.FromText(Report("", "virtual", "virtio_gpu", "virtual GPU; software only"));
        Assert.Equal(new[] { "Should run well", "Too heavy for this box" }, vm.Games.Select(g => g.Heading).ToArray());

        var intel = Intel("software only (no render node)");
        Assert.Equal(new[] { "Should run well", "Might run", "Too heavy for this box" }, intel.Games.Select(g => g.Heading).ToArray());
        Assert.Equal("3DS (not playable yet)", intel.Games[2].Systems);
        Assert.Equal(CanRunAudit.IntelListNote, intel.GamesNote);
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

    private void Setup(string? report)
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

    private IRenderedComponent<MainLayout> RenderCanRun(string? report)
    {
        Setup(report);
        return Render<StatusCanRun>("/status/can-run").layout;
    }

    private static string Text(IRenderedComponent<MainLayout> layout) => layout.Find(".canrun").TextContent;

    private IReadOnlyList<IReadOnlyList<object?>> Scrolls() =>
        JSInterop.Invocations
            .Where(i => i.Identifier == "couchboxInput.scrollReport")
            .Select(i => (IReadOnlyList<object?>)i.Arguments.ToList())
            .ToList();

    private static void AssertCommon(string text)
    {
        Assert.Contains(CanRunAudit.Intro, text);
        Assert.Contains(CanRunAudit.PlexPassLine, text);
        Assert.Contains(CanRunAudit.GamesLine, text);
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
        Assert.Contains("Wii, PlayStation 2 (lighter games only), Saturn", text);
        Assert.Contains("3DS (not playable yet)", text);
        Assert.Contains(CanRunAudit.IntelListNote, text);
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
        var layout = RenderCanRun(Report("Raspberry Pi 4 Model B Rev 1.5", "Raspberry Pi (Broadcom)", "vc4", "x"));
        var text = Text(layout);
        Assert.Contains("This Raspberry Pi cannot hardware-transcode for Plex. A later Plex app on this box would be for playing files as they are, not for converting them for other TVs.", text);
        Assert.Contains("For playback: 1080p H.264 can use the Pi's hardware decoder. 4K HEVC can too, if the player knows how to use that decoder. 4K H.264 is too much for this board.", text);
        Assert.Contains("GameCube, Wii, PlayStation 2, 3DS", text);
        Assert.Contains("Nintendo DS, Nintendo 64, PSP, Saturn, Dreamcast, MAME", text);
        AssertCommon(text);
    }

    [Fact]
    public void Pi5_page()
    {
        var layout = RenderCanRun(Report("Raspberry Pi 5 Model B Rev 1.0", "Raspberry Pi (Broadcom)", "vc4", "x"));
        var text = Text(layout);
        Assert.Contains("For playback: this board has no H.264 hardware decoder, so 1080p H.264 would use the CPU (fine for one stream). 4K HEVC can use the hardware decoder if the player knows how to use it. 4K H.264 is not a living-room experience on this board.", text);
        Assert.Contains("Saturn, Dreamcast, MAME, GameCube (lighter games only)", text);
        Assert.Contains("Wii, PlayStation 2, 3DS", text);
        AssertCommon(text);
    }

    [Fact]
    public void Virtual_machine_page_has_no_Might_run_group()
    {
        var layout = RenderCanRun(Report("", "virtual", "virtio_gpu", "virtual GPU; software only"));
        var text = Text(layout);
        Assert.Contains("This is a virtual machine, so video is software only. It is not a good box for Plex transcoding.", text);
        Assert.DoesNotContain("Might run", text);
        AssertCommon(text);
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
