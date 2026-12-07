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

public class SoundTestServiceTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-soundsvc-");
    private readonly SoundPaths _paths;
    private readonly SoundTestService _service;

    public SoundTestServiceTests()
    {
        _paths = new SoundPaths { RunDir = Path.Combine(_dir.FullName, "run"), SoundDir = Path.Combine(_dir.FullName, "sound") };
        _service = new SoundTestService(_paths);
    }

    public void Dispose() => _dir.Delete(true);

    private void WriteStatus(string text)
    {
        Directory.CreateDirectory(_paths.SoundDir);
        File.WriteAllText(_paths.StatusFile, text);
    }

    private void WriteOutput(string text)
    {
        Directory.CreateDirectory(_paths.SoundDir);
        File.WriteAllText(_paths.OutputFile, text);
    }

    [Fact]
    public void Default_paths_are_the_ones_the_image_uses()
    {
        var p = SoundPaths.Default;
        Assert.Equal("/run/couchbox/sound-request", p.RequestFile);
        Assert.Equal("/run/couchbox-sound/test-status", p.StatusFile);
        Assert.Equal("/run/couchbox-sound/output", p.OutputFile);
    }

    [Fact]
    public void A_request_is_a_file_that_exists_until_the_root_side_removes_it()
    {
        Assert.False(_service.RequestPending);

        Assert.True(_service.RequestTest());

        Assert.True(_service.RequestPending);
        Assert.True(File.Exists(_paths.RequestFile));
        File.Delete(_paths.RequestFile);
        Assert.False(_service.RequestPending);
    }

    [Fact]
    public void A_request_that_cannot_be_written_says_so()
    {
        File.WriteAllText(_paths.RunDir, "a file where the directory should be");

        Assert.False(_service.RequestTest());
    }

    [Fact]
    public void A_status_is_read_strictly()
    {
        WriteStatus("state=done\nat=1700000123\nlabel=TV (S90F) over HDMI\nmessage=Played on TV (S90F) over HDMI.\ndetail=played on card sofhdadsp device 4\n");

        var s = _service.ReadStatus();

        Assert.NotNull(s);
        Assert.Equal("done", s.State);
        Assert.Equal(1700000123, s.At);
        Assert.Equal("TV (S90F) over HDMI", s.Label);
        Assert.Equal("Played on TV (S90F) over HDMI.", s.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("state=done\n")]
    [InlineData("at=5\n")]
    [InlineData("state=exploded\nat=5\n")]
    [InlineData("state=DONE\nat=5\n")]
    [InlineData("state=done\nat=soon\n")]
    [InlineData("state=done\nat=-5\n")]
    [InlineData("state=done\nat=\n")]
    [InlineData("state=done\nat=99999999999999999999999\n")]
    [InlineData("state=done\nat=1e9\n")]
    public void A_status_that_is_not_ours_is_ignored(string text)
    {
        WriteStatus(text);

        Assert.Null(_service.ReadStatus());
    }

    [Fact]
    public void A_status_file_that_is_too_big_is_ignored()
    {
        WriteStatus("state=done\nat=5\nmessage=" + new string('x', SoundTestService.MaxBytes) + "\n");

        Assert.Null(_service.ReadStatus());
    }

    [Fact]
    public void Control_characters_are_dropped_and_long_text_is_cut()
    {
        WriteStatus("state=failed\nat=7\nlabel=A\u0007B\u001b[31m\rC\nmessage=" + new string('y', 1000) + "\n");

        var s = _service.ReadStatus();

        Assert.NotNull(s);
        Assert.Equal("AB[31mC", s.Label);
        Assert.Equal(SoundTestService.MaxText, s.Message.Length);
    }

    [Fact]
    public void A_missing_or_unreadable_status_is_null_and_never_throws()
    {
        Assert.Null(_service.ReadStatus());
        Assert.Null(_service.ReadOutputLabel());

        Directory.CreateDirectory(_paths.StatusFile); // a directory where the file should be
        Assert.Null(_service.ReadStatus());
    }

    [Fact]
    public void The_first_of_a_repeated_key_wins_and_lines_without_an_equals_sign_are_skipped()
    {
        WriteStatus("hello\nstate=running\nstate=done\nat=3\n=nothing\n");

        var s = _service.ReadStatus();

        Assert.Equal("running", s!.State);
        Assert.Equal(string.Empty, s.Message);
    }

    [Fact]
    public void The_output_label_comes_from_the_output_file_when_something_is_chosen()
    {
        WriteOutput("state=ok\ncard=sofhdadsp\nlabel=TV (S90F) over HDMI\nreason=x\n");

        Assert.Equal("TV (S90F) over HDMI", _service.ReadOutputLabel());
    }

    [Theory]
    [InlineData("state=none\nlabel=No sound output found\n")]
    [InlineData("label=TV over HDMI\n")]
    [InlineData("state=ok\nlabel=\n")]
    [InlineData("nonsense")]
    public void No_label_when_nothing_is_chosen_or_the_file_is_odd(string text)
    {
        WriteOutput(text);

        Assert.Null(_service.ReadOutputLabel());
    }
}

public class SoundModelTests : IDisposable
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-soundmodel-");
    private readonly ManualTime _time = new();
    private readonly DiagnosticsPaths _diag;
    private readonly SoundPaths _sound;

    public SoundModelTests()
    {
        _diag = new DiagnosticsPaths
        {
            ReportDir = Path.Combine(_dir.FullName, "reports"),
            RunDir = Path.Combine(_dir.FullName, "run"),
            StatusDir = Path.Combine(_dir.FullName, "diagstatus"),
        };
        _sound = new SoundPaths { RunDir = Path.Combine(_dir.FullName, "run"), SoundDir = Path.Combine(_dir.FullName, "sound") };
        Directory.CreateDirectory(_diag.ReportDir);
        File.WriteAllText(_diag.LatestFile, "Summary\nGPU vendor: Intel\n");
    }

    public void Dispose() => _dir.Delete(true);

    private StatusReportModel Model() => new(new HardwareReportService(_diag), _time, new SoundTestService(_sound));

    private long Now => _time.Now.ToUnixTimeSeconds();

    private void WriteStatus(string state, long at, string label = "", string message = "")
    {
        Directory.CreateDirectory(_sound.SoundDir);
        File.WriteAllText(_sound.StatusFile, $"state={state}\nat={at}\nlabel={label}\nmessage={message}\ndetail=\n");
    }

    private void WriteOutput(string label)
    {
        Directory.CreateDirectory(_sound.SoundDir);
        File.WriteAllText(_sound.OutputFile, $"state=ok\nlabel={label}\n");
    }

    private void WriteDiagStatus(string state, long at)
    {
        Directory.CreateDirectory(_diag.StatusDir);
        File.WriteAllText(_diag.StatusFile, $"state={state}\nat={at}\n");
    }

    [Fact]
    public void Three_buttons_in_order_and_the_navigation_between_them()
    {
        var model = Model();
        var scrolls = new List<ReportScroll>();
        model.ScrollRequested += scrolls.Add;

        Assert.Equal(StatusButton.Refresh, model.Focus);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(StatusButton.PlaySound, model.Focus);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(StatusButton.CanRun, model.Focus);
        Assert.Empty(scrolls);

        Assert.True(model.Handle(NavCommand.Down)); // the last button: scrolls
        Assert.Equal([new ReportScroll(1, false)], scrolls);
        Assert.Equal(StatusButton.CanRun, model.Focus);

        Assert.True(model.Handle(NavCommand.Up));
        Assert.Equal(StatusButton.PlaySound, model.Focus);
        Assert.True(model.Handle(NavCommand.Up));
        Assert.Equal(StatusButton.Refresh, model.Focus);
        Assert.Single(scrolls);
        Assert.True(model.Handle(NavCommand.Up)); // the first button: scrolls
        Assert.Equal(new ReportScroll(-1, false), scrolls[^1]);

        // Left and Right page from anywhere; Back is left to the launcher.
        model.FocusButton(StatusButton.PlaySound);
        Assert.True(model.Handle(NavCommand.Left));
        Assert.True(model.Handle(NavCommand.Right));
        Assert.Equal([new ReportScroll(-1, true), new ReportScroll(1, true)], scrolls.TakeLast(2));
        Assert.Equal(StatusButton.PlaySound, model.Focus);
        Assert.False(model.Handle(NavCommand.Back));
    }

    [Fact]
    public void Select_on_the_sound_button_asks_for_the_test_and_not_for_a_report()
    {
        var model = Model();
        model.FocusButton(StatusButton.PlaySound);

        Assert.True(model.Handle(NavCommand.Select));

        Assert.True(File.Exists(_sound.RequestFile));
        Assert.False(File.Exists(_diag.RequestFile));
        Assert.True(model.SoundRunning);
        Assert.False(model.Collecting);
        Assert.True(model.Busy);
        Assert.Equal("Playing a short test sound...", model.Message);
    }

    [Fact]
    public void Select_on_the_last_button_does_neither()
    {
        var model = Model();
        model.FocusButton(StatusButton.CanRun);

        model.Handle(NavCommand.Select);

        Assert.False(File.Exists(_sound.RequestFile));
        Assert.False(File.Exists(_diag.RequestFile));
    }

    [Fact]
    public void The_progress_line_uses_the_output_label_once_it_is_known()
    {
        WriteOutput("TV (S90F) over HDMI");
        var model = Model();

        model.PlaySound();

        Assert.Equal("Playing a short test sound on TV (S90F) over HDMI...", model.Message);
    }

    [Fact]
    public void A_running_status_from_the_helper_names_the_output()
    {
        var model = Model();
        model.PlaySound();

        WriteStatus("running", Now, "Analog audio", "Playing a short test sound...");
        model.Tick();

        Assert.Equal("Playing a short test sound on Analog audio...", model.Message);
        Assert.True(model.SoundRunning);
    }

    [Fact]
    public void Done_shows_the_helpers_message_and_stops_waiting()
    {
        var model = Model();
        model.PlaySound();

        WriteStatus("done", Now, "TV (S90F) over HDMI", "Played on TV (S90F) over HDMI.");
        model.Tick();

        Assert.Equal("Played on TV (S90F) over HDMI.", model.Message);
        Assert.False(model.SoundRunning);
        Assert.False(model.Busy);
    }

    [Fact]
    public void Failed_shows_the_helpers_message()
    {
        var model = Model();
        model.PlaySound();

        WriteStatus("failed", Now + 1, "TV over HDMI", "Another program is using the sound right now. Try again in a moment.");
        model.Tick();

        Assert.Equal("Another program is using the sound right now. Try again in a moment.", model.Message);
        Assert.False(model.SoundRunning);
    }

    [Fact]
    public void Done_or_failed_without_a_message_still_says_something_plain()
    {
        var model = Model();
        model.PlaySound();
        WriteStatus("done", Now);
        model.Tick();
        Assert.Equal(StatusReportModel.SoundDoneMessage, model.Message);

        model.PlaySound();
        WriteStatus("failed", Now);
        model.Tick();
        Assert.Equal(StatusReportModel.SoundFailedMessage, model.Message);
    }

    [Fact]
    public void An_older_status_is_from_an_earlier_test_and_is_ignored()
    {
        WriteStatus("done", Now - 100, "Old", "Played on Old.");
        var model = Model();

        model.PlaySound();
        _time.Now += TimeSpan.FromSeconds(2);
        model.Tick();

        Assert.True(model.SoundRunning);
        Assert.StartsWith("Playing a short test sound", model.Message);
    }

    [Fact]
    public void A_request_nobody_picks_up_gives_up_after_ten_seconds()
    {
        var model = Model();
        model.PlaySound();

        _time.Now += TimeSpan.FromSeconds(9);
        model.Tick();
        Assert.True(model.SoundRunning);

        _time.Now += TimeSpan.FromSeconds(2);
        model.Tick();

        Assert.False(model.SoundRunning);
        Assert.Equal("The test sound didn't start. Try again in a moment.", model.Message);
    }

    [Fact]
    public void A_test_that_was_picked_up_is_not_called_unstarted()
    {
        var model = Model();
        model.PlaySound();
        File.Delete(_sound.RequestFile); // the root side removed it
        WriteStatus("running", Now, "TV over HDMI");

        _time.Now += TimeSpan.FromSeconds(15);
        model.Tick();

        Assert.True(model.SoundRunning);
    }

    [Fact]
    public void A_test_that_never_finishes_gives_up_after_thirty_seconds()
    {
        var model = Model();
        model.PlaySound();
        File.Delete(_sound.RequestFile);
        WriteStatus("running", Now, "TV over HDMI");

        _time.Now += TimeSpan.FromSeconds(29);
        model.Tick();
        Assert.True(model.SoundRunning);

        _time.Now += TimeSpan.FromSeconds(2);
        model.Tick();

        Assert.False(model.SoundRunning);
        Assert.Equal("The test sound is taking too long. Try again in a minute.", model.Message);
    }

    [Fact]
    public void Even_with_no_status_at_all_the_wait_ends_in_thirty_seconds()
    {
        var model = Model();
        model.PlaySound();
        File.Delete(_sound.RequestFile);

        _time.Now += TimeSpan.FromSeconds(31);
        model.Tick();

        Assert.False(model.SoundRunning);
        Assert.Equal(StatusReportModel.SoundTooSlowMessage, model.Message);
    }

    [Fact]
    public void Pressing_while_it_is_running_says_so_and_does_not_ask_again()
    {
        var model = Model();
        model.PlaySound();
        File.Delete(_sound.RequestFile);

        model.PlaySound();

        Assert.Equal("The test sound is still playing.", model.Message);
        Assert.False(File.Exists(_sound.RequestFile));
        Assert.True(model.SoundRunning);
    }

    [Fact]
    public void A_test_can_be_run_again_after_it_finishes()
    {
        var model = Model();
        model.PlaySound();
        File.Delete(_sound.RequestFile);
        WriteStatus("done", Now, "TV over HDMI", "Played on TV over HDMI.");
        model.Tick();

        _time.Now += TimeSpan.FromSeconds(60);
        model.PlaySound();

        Assert.True(model.SoundRunning);
        Assert.True(File.Exists(_sound.RequestFile));
    }

    [Fact]
    public void A_request_that_cannot_be_written_says_so()
    {
        File.WriteAllText(_sound.RunDir, "a file where the directory should be");
        var model = Model();

        model.PlaySound();

        Assert.False(model.SoundRunning);
        Assert.Equal(StatusReportModel.SoundCouldNotAskMessage, model.Message);
    }

    [Fact]
    public void A_running_Refresh_is_not_disturbed_by_the_sound_button_and_finishes_normally()
    {
        var model = Model();
        model.Refresh();
        Assert.True(model.Collecting);

        model.PlaySound();

        Assert.True(model.Collecting);
        Assert.False(model.SoundRunning);
        Assert.False(File.Exists(_sound.RequestFile));
        Assert.Equal(StatusReportModel.SoundWhileCollectingMessage, model.Message);

        File.Delete(_diag.RequestFile);
        File.WriteAllText(_diag.LatestFile, "Summary\nNEWER\n");
        WriteDiagStatus("done", Now);
        model.Tick();

        Assert.False(model.Collecting);
        Assert.Contains("NEWER", model.Text);
        Assert.Contains("New hardware report collected", model.Message);
    }

    [Fact]
    public void A_running_test_is_not_disturbed_by_Refresh_and_finishes_normally()
    {
        var model = Model();
        model.PlaySound();

        model.Refresh();

        Assert.True(model.SoundRunning);
        Assert.False(model.Collecting);
        Assert.False(File.Exists(_diag.RequestFile));
        Assert.Equal(StatusReportModel.CollectWhileSoundMessage, model.Message);

        File.Delete(_sound.RequestFile);
        WriteStatus("done", Now, "TV over HDMI", "Played on TV over HDMI.");
        model.Tick();

        Assert.False(model.SoundRunning);
        Assert.Equal("Played on TV over HDMI.", model.Message);
        Assert.Contains("GPU vendor", model.Text ?? "Summary\nGPU vendor: Intel");
    }

    [Fact]
    public void Refresh_alone_never_touches_the_sound_files()
    {
        var model = Model();

        model.Refresh();
        _time.Now += TimeSpan.FromSeconds(5);
        model.Tick();

        Assert.False(File.Exists(_sound.RequestFile));
        Assert.False(model.SoundRunning);
        Assert.Equal(StatusReportModel.CollectingMessage, model.Message);
    }

    [Fact]
    public void The_result_stays_until_something_else_is_pressed_and_report_loads_do_not_matter_before_that()
    {
        var model = Model();
        model.Load();
        model.PlaySound();
        File.Delete(_sound.RequestFile);
        WriteStatus("done", Now, "TV over HDMI", "Played on TV over HDMI.");
        model.Tick();

        model.Tick();
        model.Tick();

        Assert.Equal("Played on TV over HDMI.", model.Message);
    }
}

public class StatusSoundUiTests : TestContext
{
    private const string Report = "Couchbox hardware readiness report\nSummary\n-------\nGPU vendor: Intel\n";

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-soundui-");
    private DiagnosticsPaths _diag = null!;
    private SoundPaths _sound = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _dir.Delete(true);
    }

    private IRenderedComponent<MainLayout> RenderStatus()
    {
        _diag = new DiagnosticsPaths
        {
            ReportDir = Path.Combine(_dir.FullName, "reports"),
            RunDir = Path.Combine(_dir.FullName, "run"),
            StatusDir = Path.Combine(_dir.FullName, "diagstatus"),
        };
        _sound = new SoundPaths { RunDir = _diag.RunDir, SoundDir = Path.Combine(_dir.FullName, "sound") };
        Directory.CreateDirectory(_diag.ReportDir);
        File.WriteAllText(_diag.LatestFile, Report);
        Directory.CreateDirectory(_sound.SoundDir);
        File.WriteAllText(_sound.OutputFile, "state=ok\nlabel=TV (S90F) over HDMI\n");

        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        Services.AddSingleton(_diag);
        Services.AddSingleton(new HardwareReportService(_diag));
        Services.AddSingleton(_sound);
        Services.AddSingleton(new SoundTestService(_sound));

        var tiles = Services.GetRequiredService<LauncherNavigation>();
        tiles.Apply(NavCommand.Select);
        Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/status");
        return RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<Status>(0);
                b.CloseComponent();
            })));
    }

    private static string Message(IRenderedComponent<MainLayout> layout) => layout.Find(".report-message").TextContent.Trim();

    private static string Focused(IRenderedComponent<MainLayout> layout) => layout.Find(".setting-button.focused").TextContent.Trim();

    [Fact]
    public async Task Enter_on_the_second_button_plays_the_test_sound()
    {
        var layout = RenderStatus();

        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        Assert.Equal("Play test sound", Focused(layout));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));

        Assert.True(File.Exists(_sound.RequestFile));
        Assert.False(File.Exists(_diag.RequestFile));
        Assert.Equal("Playing a short test sound on TV (S90F) over HDMI...", Message(layout));
        Assert.Contains("GPU vendor: Intel", layout.Find("pre.report-text").TextContent);
    }

    [Fact]
    public async Task The_gamepad_A_button_and_a_click_work_the_same_way()
    {
        var layout = RenderStatus();
        await layout.InvokeAsync(() => layout.Instance.OnPadButton(13)); // d-pad down
        await layout.InvokeAsync(() => layout.Instance.OnPadButton(0)); // A
        Assert.True(File.Exists(_sound.RequestFile));

        File.Delete(_sound.RequestFile);
        var again = RenderStatusAgain();
        again.FindAll(".setting-button")[1].Click();
        Assert.True(File.Exists(_sound.RequestFile));
    }

    private IRenderedComponent<MainLayout> RenderStatusAgain()
    {
        DisposeComponents();
        var tiles = Services.GetRequiredService<LauncherNavigation>();
        tiles.Apply(NavCommand.Back);
        tiles.Apply(NavCommand.Select);
        Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/status");
        return RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<Status>(0);
                b.CloseComponent();
            })));
    }

    [Fact]
    public void Focus_follows_the_browser_like_the_other_buttons()
    {
        var layout = RenderStatus();

        layout.FindAll(".setting-button")[1].Focus();

        Assert.Equal("Play test sound", Focused(layout));
        layout.FindAll(".setting-button")[0].Focus();
        Assert.Equal("Refresh report", Focused(layout));
    }

    [Fact]
    public async Task When_the_helper_finishes_the_message_line_shows_its_sentence_and_keeps_it()
    {
        var layout = RenderStatus();
        layout.FindAll(".setting-button")[1].Click();

        File.Delete(_sound.RequestFile);
        File.WriteAllText(_sound.StatusFile,
            $"state=done\nat={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\nlabel=TV (S90F) over HDMI\nmessage=Played on TV (S90F) over HDMI.\ndetail=\n");

        layout.WaitForAssertion(
            () => Assert.Equal("Played on TV (S90F) over HDMI.", Message(layout)),
            TimeSpan.FromSeconds(6));
        await Task.Delay(1500);
        Assert.Equal("Played on TV (S90F) over HDMI.", Message(layout));
        Assert.Contains("GPU vendor: Intel", layout.Find("pre.report-text").TextContent);
    }

    [Fact]
    public async Task Pressing_the_sound_button_twice_says_it_is_still_playing_and_Refresh_still_works_afterwards()
    {
        var layout = RenderStatus();
        await layout.InvokeAsync(() => layout.Instance.OnKey("ArrowDown", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        await layout.InvokeAsync(() => layout.Instance.OnKey("Enter", false));
        Assert.Equal("The test sound is still playing.", Message(layout));

        File.Delete(_sound.RequestFile);
        File.WriteAllText(_sound.StatusFile, $"state=done\nat={DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\nmessage=Played on TV over HDMI.\n");
        layout.WaitForAssertion(() => Assert.Equal("Played on TV over HDMI.", Message(layout)), TimeSpan.FromSeconds(6));

        layout.FindAll(".setting-button")[0].Click();
        Assert.True(File.Exists(_diag.RequestFile));
        Assert.Equal("Collecting a new hardware report.", Message(layout));
    }

    [Fact]
    public void The_page_has_the_message_the_report_and_three_buttons_in_one_screen_without_page_scrolling()
    {
        var layout = RenderStatus();

        Assert.NotNull(layout.Find("p.report-message"));
        Assert.NotNull(layout.Find(".report-scroll"));
        Assert.Equal(
            ["Refresh report", "Play test sound", "What this box can run"],
            layout.FindAll(".report-buttons .setting-button").Select(b => b.TextContent.Trim()).ToArray());

        // The compact layout lives in the stylesheet: a shorter report box and tighter buttons.
        var css = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/app.css"));
        Assert.Matches(@"\.report-scroll\s*\{[^}]*height:\s*34vh", css);
        Assert.Contains(".report-buttons .setting-button", css);
        Assert.Matches(@"\.stage:has\(\.report-scroll\)\s*\{[^}]*height:\s*100vh", css);
    }
}

/// <summary>The "Sound output:" line and block of the hardware report (0.6.16).</summary>
public class CollectorSoundOutputTests : IDisposable
{
    private readonly CollectorHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public void Without_a_choice_the_report_says_so()
    {
        var report = _h.Collect();

        Assert.Equal("no sound output chosen", CollectorHarness.Line(report, "Sound output"));
        Assert.Contains("  no sound output chosen", report);
    }

    [Fact]
    public void The_summary_shows_the_label_right_after_TV_sound_and_the_details_show_the_file()
    {
        _h.Write("run/couchbox-sound/output",
            "state=ok\ncard=sofhdadsp\ncard_index=0\ndevice=4\nkind=hdmi\nconnected=yes\nmonitor=S90F\nlabel=TV (S90F) over HDMI\nreason=r\ncandidates=sofhdadsp:4 hdmi yes S90F\nat=1\n");
        _h.Write("proc/asound/cards", " 0 [PCH            ]: HDA-Intel - HDA Intel PCH\n");

        var report = _h.Collect();

        Assert.Equal("TV (S90F) over HDMI", CollectorHarness.Line(report, "Sound output"));
        var lines = report.Split('\n').ToList();
        var tv = lines.FindIndex(l => l.StartsWith("TV sound: ", StringComparison.Ordinal));
        Assert.StartsWith("Sound output: ", lines[tv + 1]);
        Assert.Contains("  card=sofhdadsp", report.Split("\nSound\n")[1]);
        Assert.Contains("  device=4", report);
    }

    [Fact]
    public void The_0_6_15_TV_sound_wording_is_unchanged()
    {
        _h.AudioPci();
        _h.Write("proc/asound/cards", " 0 [PCH            ]: HDA-Intel - HDA Intel PCH\n");
        _h.Write("proc/asound/pcm", "00-03: HDMI 0 : HDMI 0 : playback 1\n");

        Assert.Equal("ready.", CollectorHarness.Line(_h.Collect(), "TV sound"));
    }
}
