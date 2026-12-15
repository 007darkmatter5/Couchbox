using System.Diagnostics;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Remote;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Diagnostic mode (0.6.6), launcher side: status reading, formatting, the request file and the page model.</summary>
public sealed class RemoteModeTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cbx-remote-" + Guid.NewGuid().ToString("N"));
    private DateTimeOffset _clock = Now;

    public RemoteModeTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, true);

    private RemotePaths Paths => new() { RunDir = Path.Combine(_dir, "run"), StatusDir = Path.Combine(_dir, "status") };

    private RemoteMode Make() => new(Paths, () => _clock);

    private void WriteStatus(string json)
    {
        Directory.CreateDirectory(Paths.StatusDir);
        File.WriteAllText(Paths.StatusFile, json);
    }

    [Theory]
    [InlineData(0, "less than 1 min")]
    [InlineData(59, "less than 1 min")]
    [InlineData(60, "1 min")]
    [InlineData(35 * 60 + 20, "35 min")]
    [InlineData(59 * 60 + 59, "59 min")]
    [InlineData(3600, "1 h 0 min")]
    [InlineData(11 * 3600 + 52 * 60 + 30, "11 h 52 min")]
    [InlineData(24 * 3600, "24 h 0 min")]
    public void Time_left_is_hours_and_minutes_never_a_clock_time(int seconds, string expected) =>
        Assert.Equal(expected, RemoteMode.FormatLeft(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void The_banner_says_how_long_is_left()
    {
        Assert.Equal("Diagnostic mode is on - remote help ends in 11 h 52 min", RemoteMode.BannerText(TimeSpan.FromMinutes(712)));
        Assert.Equal("Diagnostic mode is on - remote help ends in 5 min", RemoteMode.BannerText(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void A_good_status_is_read()
    {
        WriteStatus($"{{\"on\":true,\"until\":{Now.ToUnixTimeSeconds() + 7200},\"ip\":\"192.168.1.20\"}}");
        var status = Make().ReadStatus();
        Assert.True(status.IsActive(Now));
        Assert.Equal("192.168.1.20", status.Ip);
        Assert.Equal(TimeSpan.FromHours(2), status.TimeLeft(Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"on\":\"yes\",\"until\":99999999999}")]
    [InlineData("{\"on\":true,\"until\":\"soon\"}")]
    [InlineData("{\"on\":false,\"until\":1900000000,\"ip\":\"10.0.0.2\"}")]
    public void A_missing_or_garbage_status_means_off(string text)
    {
        Assert.False(Make().ReadStatus().IsActive(Now), "missing file");
        WriteStatus(text);
        Assert.False(Make().ReadStatus().IsActive(Now));
    }

    [Fact]
    public void An_end_time_in_the_past_means_off_even_when_the_file_says_on()
    {
        WriteStatus($"{{\"on\":true,\"until\":{Now.ToUnixTimeSeconds() - 5},\"ip\":\"\"}}");
        var status = Make().ReadStatus();
        Assert.True(status.On);
        Assert.False(status.IsActive(Now));
        Assert.Equal(TimeSpan.Zero, status.TimeLeft(Now));
    }

    [Theory]
    [InlineData(2, "on 2\n")]
    [InlineData(12, "on 12\n")]
    [InlineData(24, "on 24\n")]
    [InlineData(null, "off\n")]
    public void The_request_text_is_one_of_the_four(int? hours, string expected) =>
        Assert.Equal(expected, RemoteMode.RequestText(hours));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(48)]
    public void Other_hours_are_never_requested(int hours)
    {
        Assert.Null(RemoteMode.RequestText(hours));
        Assert.False(Make().Request(hours));
        Assert.False(File.Exists(Paths.RequestFile));
    }

    [Fact]
    public void A_request_is_written_whole_and_leaves_no_temp_file()
    {
        var remote = Make();
        Assert.True(remote.Request(12));
        Assert.Equal("on 12\n", File.ReadAllText(Paths.RequestFile));
        Assert.True(remote.Request(null));
        Assert.Equal("off\n", File.ReadAllText(Paths.RequestFile));
        Assert.Equal(["remote-request"], Directory.GetFiles(Paths.RunDir).Select(Path.GetFileName));
    }

    [Fact]
    public void The_page_while_off_has_three_buttons_with_12_hours_focused_and_shows_the_address_line()
    {
        var model = new RemotePageModel(Make());
        model.Start();
        Assert.Equal(["Turn on for 2 hours", "Turn on for 12 hours", "Turn on for 24 hours"], model.Buttons);
        Assert.Equal(1, model.Focus);
        Assert.Equal("Not connected to a network", model.AddressLine);
    }

    [Fact]
    public void Pressing_a_button_writes_the_request_waits_and_settles_when_the_status_changes()
    {
        var remote = Make();
        var model = new RemotePageModel(remote);
        model.Start();
        model.Handle(NavCommand.Down);
        model.Handle(NavCommand.Select);
        Assert.Equal("on 24\n", File.ReadAllText(Paths.RequestFile));
        Assert.Equal("Turning on...", model.WaitingText);

        model.Refresh();
        Assert.True(model.Waiting);

        WriteStatus($"{{\"on\":true,\"until\":{Now.ToUnixTimeSeconds() + 86400},\"ip\":\"192.168.1.20\"}}");
        model.Refresh();
        Assert.False(model.Waiting);
        Assert.Equal(["Turn off now"], model.Buttons);
        Assert.Equal(0, model.Focus);
        Assert.Equal("Time left: 24 h 0 min", model.TimeLeftLine);
        Assert.Equal("This box's address: 192.168.1.20", model.AddressLine);

        model.Handle(NavCommand.Select);
        Assert.Equal("off\n", File.ReadAllText(Paths.RequestFile));
        Assert.Equal("Turning off...", model.WaitingText);
        File.Delete(Paths.StatusFile);
        model.Refresh();
        Assert.False(model.Waiting);
        Assert.Null(model.Error);
    }

    [Fact]
    public void No_change_after_15_seconds_shows_an_error()
    {
        var model = new RemotePageModel(Make());
        model.Start();
        model.Handle(NavCommand.Select);
        _clock = Now.AddSeconds(10);
        model.Refresh();
        Assert.True(model.Waiting);
        _clock = Now.AddSeconds(16);
        model.Refresh();
        Assert.False(model.Waiting);
        Assert.NotNull(model.Error);
    }

    [Fact]
    public void Back_is_left_to_the_launcher_and_a_second_press_while_waiting_does_nothing()
    {
        var model = new RemotePageModel(Make());
        model.Start();
        Assert.False(model.Handle(NavCommand.Back));
        model.Handle(NavCommand.Select);
        File.Delete(Paths.RequestFile);
        model.Handle(NavCommand.Select);
        Assert.False(File.Exists(Paths.RequestFile));
    }

    [Fact]
    public void The_menu_entry_opens_the_page_and_back_returns_to_the_list()
    {
        var nav = new LauncherNavigation();
        nav.SyncFromPath("/settings");
        // Page 2 of the grid starts at Help improve Couchbox; Diagnostic mode is its third tile.
        nav.Apply(NavCommand.PageNext);
        nav.Apply(NavCommand.Right);
        nav.Apply(NavCommand.Right);

        Assert.Equal(LauncherNavigation.DiagnosticMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.Diagnostic, nav.Screen);
        Assert.Equal("/settings/diagnostic", nav.Path);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.DiagnosticMenuId, nav.MenuFocusId);
    }

    // The helper's request parsing, run for real with bash (no root, no systemd needed).
    private static (int Code, string Output) Parse(string text)
    {
        var script = Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/couchbox-remote");
        var info = new ProcessStartInfo("/bin/bash", [script, "parse", text]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Trim());
    }

    [Theory]
    [InlineData("on 2", "on 2")]
    [InlineData("on 12\n", "on 12")]
    [InlineData("on 24", "on 24")]
    [InlineData("off\n", "off")]
    public void The_helper_accepts_the_four_commands(string text, string expected) =>
        Assert.Equal((0, expected), Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("on")]
    [InlineData("on 1")]
    [InlineData("on 48")]
    [InlineData("on 012")]
    [InlineData("on 12 ")]
    [InlineData(" on 12")]
    [InlineData("ON 12")]
    [InlineData("off now")]
    [InlineData("on 12; reboot")]
    [InlineData("on 12\non 24")]
    [InlineData("on $(id)")]
    public void The_helper_ignores_everything_else(string text) => Assert.Equal(1, Parse(text).Code);
}
