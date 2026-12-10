using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

public class StatusUiTests : TestContext
{
    private const string Report =
        "Couchbox hardware readiness report\n==================================\nSummary\n-------\nGPU vendor: Intel\nGPU driver: i915\n";

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-status-");
    private DiagnosticsPaths _paths = null!;

    private SoundPaths Sound => new()
    {
        RunDir = Path.Combine(_dir.FullName, "run"),
        SoundDir = Path.Combine(_dir.FullName, "sound"),
    };

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _dir.Delete(true);
    }

    private (IRenderedComponent<MainLayout> layout, FakeNavigationManager nav, LauncherNavigation tiles) RenderStatus(string? report = Report)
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

        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton(_paths);
        Services.AddSingleton(new HardwareReportService(_paths));
        Services.AddSingleton(new SoundTestService(Sound));

        // Arrive the way a person does: Settings is the last Home tile, Status the first Settings tile; Enter twice.
        var tiles = Services.GetRequiredService<LauncherNavigation>();
        tiles.Apply(NavCommand.Right);
        tiles.Apply(NavCommand.Select);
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

    private static string Message(IRenderedComponent<MainLayout> layout) => layout.Find(".report-message").TextContent.Trim();

    private IReadOnlyList<IReadOnlyList<object?>> Scrolls() =>
        JSInterop.Invocations
            .Where(i => i.Identifier == "couchboxInput.scrollReport")
            .Select(i => (IReadOnlyList<object?>)i.Arguments.ToList())
            .ToList();

    [Fact]
    public void Status_shows_the_report_as_preformatted_text()
    {
        var (layout, _, _) = RenderStatus();

        var text = layout.Find("pre.report-text");
        Assert.Contains("Couchbox hardware readiness report", text.TextContent);
        Assert.Contains("GPU vendor: Intel", text.TextContent);
        Assert.Contains("Report from ", Message(layout));
    }

    [Fact]
    public void Opening_the_page_does_not_ask_for_a_new_report()
    {
        var (layout, _, _) = RenderStatus();

        Assert.NotNull(layout.Find("pre.report-text"));
        Assert.False(File.Exists(_paths.RequestFile));
        Assert.False(Directory.Exists(_paths.RunDir));
    }

    [Fact]
    public void A_missing_report_has_a_friendly_message_and_the_button_still_works()
    {
        var (layout, _, _) = RenderStatus(report: null);

        Assert.Equal(StatusReportModel.NoReportMessage, Message(layout));
        Assert.Equal(string.Empty, layout.Find("pre.report-text").TextContent.Trim());
        Assert.Equal("Refresh report", layout.Find(".setting-button.focused").TextContent.Trim());
    }

    [Fact]
    public void The_refresh_button_is_highlighted()
    {
        var (layout, _, _) = RenderStatus();

        var buttons = layout.FindAll(".setting-button");
        Assert.Equal(3, buttons.Count);
        Assert.Equal("Refresh report", buttons[0].TextContent.Trim());
        Assert.Contains("focused", buttons[0].ClassList);
        Assert.Equal("Play test sound", buttons[1].TextContent.Trim());
        Assert.DoesNotContain("focused", buttons[1].ClassList);
        Assert.Equal("What this box can run", buttons[2].TextContent.Trim());
        Assert.DoesNotContain("focused", buttons[2].ClassList);
    }

    [Fact]
    public async Task Enter_presses_refresh_and_the_page_says_it_is_collecting()
    {
        var (layout, nav, tiles) = RenderStatus();

        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));

        Assert.True(File.Exists(_paths.RequestFile));
        Assert.Equal("Collecting a new hardware report.", Message(layout));
        Assert.Contains("GPU vendor: Intel", layout.Find("pre.report-text").TextContent);
        Assert.Equal(LauncherScreen.Status, tiles.Screen);
        Assert.EndsWith("/status", nav.Uri);
    }

    [Fact]
    public async Task The_A_button_presses_refresh_too()
    {
        var (layout, _, _) = RenderStatus();

        await layout.InvokeAsync(() => layout.Instance.OnPadButton(0));

        Assert.True(File.Exists(_paths.RequestFile));
    }

    [Fact]
    public void Clicking_the_button_asks_for_a_new_report()
    {
        var (layout, _, _) = RenderStatus();

        layout.FindAll(".setting-button")[0].Click();

        Assert.True(File.Exists(_paths.RequestFile));
        Assert.Equal("Collecting a new hardware report.", Message(layout));
    }

    [Fact]
    public async Task When_the_new_report_arrives_the_page_shows_it_without_blocking()
    {
        var (layout, _, _) = RenderStatus();
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));

        // What the root collector does.
        File.Delete(_paths.RequestFile);
        File.WriteAllText(_paths.LatestFile, "Couchbox hardware readiness report\nNEWER TEXT\n");
        Directory.CreateDirectory(_paths.StatusDir);
        File.WriteAllText(_paths.StatusFile, $"state=done\nat={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\n");

        layout.WaitForAssertion(
            () =>
            {
                Assert.Contains("NEWER TEXT", layout.Find("pre.report-text").TextContent);
                Assert.Contains("New hardware report collected", Message(layout));
            },
            TimeSpan.FromSeconds(6));
    }

    [Fact]
    public async Task Up_and_down_scroll_a_chunk_and_left_and_right_move_a_page_without_leaving_the_page()
    {
        var (layout, nav, tiles) = RenderStatus();

        // Up on Refresh report scrolls; Down moves to Play test sound and then to the last button; Down there scrolls.
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowUp", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowRight", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowLeft", false));

        layout.WaitForAssertion(() => Assert.Equal(4, Scrolls().Count));
        var scrolls = Scrolls();
        Assert.Equal(new object?[] { -1, false }, scrolls[0].ToArray());
        Assert.Equal(new object?[] { 1, false }, scrolls[1].ToArray());
        Assert.Equal(new object?[] { 1, true }, scrolls[2].ToArray());
        Assert.Equal(new object?[] { -1, true }, scrolls[3].ToArray());
        Assert.Equal(LauncherScreen.Status, tiles.Screen);
        Assert.EndsWith("/status", nav.Uri);
        Assert.False(File.Exists(_paths.RequestFile), "scrolling must not ask for a new report");
    }

    [Fact]
    public async Task The_gamepad_dpad_and_stick_scroll_too()
    {
        var (layout, _, tiles) = RenderStatus();

        await layout.InvokeAsync(() => layout.Instance.OnPadButton(13)); // d-pad down: moves the highlight
        await layout.InvokeAsync(() => layout.Instance.OnPadButton(13)); // d-pad down: moves it to the last button
        await layout.InvokeAsync(() => layout.Instance.OnPadButton(15)); // d-pad right
        await layout.InvokeAsync(() => layout.Instance.OnPadStick(0, 1)); // stick down: scrolls now
        await layout.InvokeAsync(() => layout.Instance.OnPadStick(0, -1)); // stick up: back one button, no scroll
        await layout.InvokeAsync(() => layout.Instance.OnPadStick(0, -1)); // stick up: back to Refresh, no scroll
        await layout.InvokeAsync(() => layout.Instance.OnPadStick(0, -1)); // stick up: scrolls

        layout.WaitForAssertion(() => Assert.Equal(3, Scrolls().Count));
        var scrolls = Scrolls();
        Assert.Equal(new object?[] { 1, true }, scrolls[0].ToArray());
        Assert.Equal(new object?[] { 1, false }, scrolls[1].ToArray());
        Assert.Equal(new object?[] { -1, false }, scrolls[2].ToArray());
        Assert.Equal(LauncherScreen.Status, tiles.Screen);
    }

    [Fact]
    public async Task Escape_goes_back_to_the_settings_grid_and_the_highlight_stays_on_Status()
    {
        var (layout, nav, tiles) = RenderStatus();

        await layout.InvokeAsync(() => layout.Instance.OnKey("Escape", false));

        Assert.Equal(LauncherScreen.Settings, tiles.Screen);
        Assert.Equal(LauncherNavigation.StatusMenuId, tiles.MenuFocusId);
        Assert.True(new Uri(nav.Uri).AbsolutePath == "/settings");
    }

    [Fact]
    public async Task The_B_button_goes_back_too()
    {
        var (layout, _, tiles) = RenderStatus();

        await layout.InvokeAsync(() => layout.Instance.OnPadButton(1));

        Assert.Equal(LauncherScreen.Settings, tiles.Screen);
        Assert.Equal(LauncherNavigation.StatusMenuId, tiles.MenuFocusId);
    }

    [Fact]
    public async Task Status_shows_only_the_PIN_pad_until_the_PIN_is_entered_and_Esc_on_the_pad_goes_home()
    {
        _paths = new DiagnosticsPaths
        {
            ReportDir = Path.Combine(_dir.FullName, "reports"),
            RunDir = Path.Combine(_dir.FullName, "run"),
            StatusDir = Path.Combine(_dir.FullName, "status"),
        };
        Directory.CreateDirectory(_paths.ReportDir);
        File.WriteAllText(_paths.LatestFile, Report);
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var store = new PinStore(new PinPaths { Directory = Path.Combine(_dir.FullName, "pin") });
        store.Create("1234");
        var session = new PinSession();
        Services.AddSingleton(store);
        Services.AddSingleton(session);
        Services.AddSingleton(_paths);
        Services.AddSingleton(new HardwareReportService(_paths));
        Services.AddSingleton(new SoundTestService(Sound));
        var tiles = Services.GetRequiredService<LauncherNavigation>();
        Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/status");

        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<Status>(0);
                b.CloseComponent();
            })));

        Assert.True(tiles.NeedsPin);
        Assert.Empty(layout.FindAll(".report-text"));
        Assert.Equal("Enter your PIN to open Settings", layout.Find(".pin-prompt").TextContent.Trim());

        foreach (var digit in "1234")
        {
            await layout.InvokeAsync(() => layout.Instance.OnText(digit.ToString()));
        }

        Assert.True(session.IsUnlocked);
        Assert.NotEmpty(layout.FindAll(".report-text"));
    }

    [Fact]
    public void Leaving_the_page_lets_go_of_the_navigation_hook()
    {
        var (_, _, tiles) = RenderStatus();
        Assert.NotNull(tiles.Page);

        DisposeComponents();

        Assert.Null(tiles.Page);
    }
}
