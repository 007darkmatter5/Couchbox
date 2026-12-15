using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.44: the output list, the saved choices, an app's own output, the Settings page and the app rows.</summary>
public sealed class SoundChoiceTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-choice-");
    private const char Sep = '\u001f';

    public SoundChoiceTests()
    {
        Paths = new SoundPaths
        {
            SoundDir = Path.Combine(_tmp.FullName, "sound"),
            ChoiceDir = Path.Combine(_tmp.FullName, "choice"),
            ProcAsound = Path.Combine(_tmp.FullName, "proc"),
        };
        Directory.CreateDirectory(Paths.SoundDir);
        Store = new SoundChoiceStore(Paths);
    }

    private SoundPaths Paths { get; }

    private SoundChoiceStore Store { get; }

    public void Dispose() => _tmp.Delete(true);

    private void Outputs(params string[] lines) => File.WriteAllText(Paths.OutputsFile, string.Join("\n", lines.Select(l => l.Replace('|', Sep))) + "\n");

    private void Output(string card, string device) =>
        File.WriteAllText(Paths.OutputFile, $"state=ok\ncard={card}\ndevice={device}\nlabel=TV (S90F) over HDMI\n");

    private void TvAndScarlett()
    {
        Outputs("sofhdadsp:4|TV (HDMI)|sofhdadsp|4|hdmi|yes", "sofhdadsp:0|Headphone jack|sofhdadsp|0|analog|unknown", "USB:0|Scarlett 8i6 USB|USB|0|usb|unknown");
        Output("sofhdadsp", "4");
    }

    [Fact]
    public void The_list_is_read_strictly_and_a_bad_line_is_skipped()
    {
        Outputs("sofhdadsp:4|TV (HDMI)|sofhdadsp|4|hdmi|yes", "../x:1|Evil|../x|1|hdmi|yes", "USB:0|Name|OTHER|0|usb|unknown", "USB:0|Scarlett|USB|0|usb|unknown", "short|line");
        var list = SoundOutputs.Read(Paths);
        Assert.Equal(["sofhdadsp:4", "USB:0"], list.Select(o => o.Id).ToArray());
        Assert.Equal("plughw:CARD=sofhdadsp,DEV=4", list[0].PlayDevice);
        Assert.Empty(SoundOutputs.Read(new SoundPaths { SoundDir = Path.Combine(_tmp.FullName, "nothing") }));
    }

    [Fact]
    public void Choices_are_saved_whole_read_back_and_never_trust_a_bad_line()
    {
        Assert.Null(Store.Load().Default);
        Assert.True(Store.SetDefault("USB:0"));
        Assert.True(Store.SetApp("plex", "sofhdadsp:0"));
        Assert.True(Store.SetApp("games", "USB:0"));
        var c = Store.Load();
        Assert.Equal("USB:0", c.Default);
        Assert.Equal("sofhdadsp:0", c.For("plex"));
        Assert.Equal("USB:0", c.For("games"));
        Assert.Equal("default=USB:0\napp.games=USB:0\napp.plex=sofhdadsp:0\n", File.ReadAllText(Paths.ChoiceFile));
        Assert.Empty(Directory.GetFiles(Paths.ChoiceDir, "*.tmp.*"));
        Assert.False(Store.SetDefault("x; rm -rf /"));
        Assert.False(Store.SetApp("../plex", "USB:0"));
        Assert.True(Store.SetApp("plex", null));
        Assert.Null(Store.Load().For("plex"));
        File.WriteAllText(Paths.ChoiceFile, "default=bad id\napp.Plex=USB:0\napp.ok=USB:1\ngarbage\n");
        var bad = Store.Load();
        Assert.Null(bad.Default);
        Assert.Equal(["ok"], bad.Apps.Keys.ToArray());
    }

    [Fact]
    public void An_app_without_a_choice_gets_the_box_default_and_one_with_a_choice_gets_its_own_output()
    {
        TvAndScarlett();
        Assert.Equal("plughw:CARD=sofhdadsp,DEV=4", AppSound.Device("plex", Paths));
        Store.SetApp("plex", "USB:0");
        Assert.Equal("plughw:CARD=USB,DEV=0", AppSound.Device("plex", Paths));
        Assert.Equal("Scarlett 8i6 USB", AppSound.Output("plex", Paths)!.Label);
        // Only that app: the other one and the box default are untouched.
        Assert.Equal("plughw:CARD=sofhdadsp,DEV=4", AppSound.Device("games", Paths));
    }

    [Fact]
    public void An_unplugged_own_output_falls_back_to_the_box_default_and_returns_when_it_is_back()
    {
        TvAndScarlett();
        Store.SetApp("games", "USB:0");
        Outputs("sofhdadsp:4|TV (HDMI)|sofhdadsp|4|hdmi|yes");
        Assert.Equal("plughw:CARD=sofhdadsp,DEV=4", AppSound.Device("games", Paths));
        TvAndScarlett();
        Assert.Equal("plughw:CARD=USB,DEV=0", AppSound.Device("games", Paths));
    }

    [Fact]
    public void The_row_steps_through_use_box_default_and_every_output_and_says_when_a_device_is_gone()
    {
        TvAndScarlett();
        var row = new AppSoundRow("plex", Store, Paths);
        Assert.Equal("Send sound to: Use box default", row.Text());
        Assert.True(row.Step(1));
        Assert.Equal("Send sound to: TV (HDMI)", row.Text());
        row.Step(1);
        row.Step(1);
        Assert.Equal("Send sound to: Scarlett 8i6 USB", row.Text());
        row.Step(1);
        Assert.Equal("Send sound to: Use box default", row.Text());
        row.Step(-1);
        Assert.Equal("Send sound to: Scarlett 8i6 USB", row.Text());
        Outputs("sofhdadsp:4|TV (HDMI)|sofhdadsp|4|hdmi|yes");
        Assert.Equal("Send sound to: USB (not connected)", row.Text());
        row.Step(1);
        Assert.Equal("Send sound to: TV (HDMI)", row.Text());
    }

    [Fact]
    public void The_settings_page_lists_automatic_first_then_every_output_and_choosing_saves_it()
    {
        TvAndScarlett();
        var page = new SoundPageModel(Store, Paths);
        Assert.Equal(["Automatic", "TV (HDMI)", "Headphone jack", "Scarlett 8i6 USB"], page.Rows.Select(r => r.Name).ToArray());
        Assert.Equal("In use", page.Rows[1].Detail);
        Assert.True(page.Rows[0].InUse);
        Assert.True(page.Handle(NavCommand.Down));
        Assert.True(page.Handle(NavCommand.Down));
        Assert.True(page.Handle(NavCommand.Down));
        Assert.True(page.Handle(NavCommand.Select));
        Assert.Equal("USB:0", Store.Load().Default);
        Assert.Contains("Scarlett 8i6 USB", page.Status);
        Assert.Equal("USB:0", page.FocusId);
        Assert.True(page.Rows[3].InUse);
        Assert.False(page.Rows[0].InUse);
        // Back, Home and Menu are the launcher's.
        Assert.False(page.Handle(NavCommand.Back));
        // Automatic clears the choice.
        page.Activate(0);
        Assert.Null(Store.Load().Default);
    }

    [Fact]
    public void A_device_plugged_in_appears_on_refresh_and_the_highlight_stays_on_the_same_output()
    {
        Outputs("sofhdadsp:4|TV (HDMI)|sofhdadsp|4|hdmi|yes");
        Output("sofhdadsp", "4");
        var page = new SoundPageModel(Store, Paths);
        Assert.Equal(["Automatic", "TV (HDMI)"], page.Rows.Select(r => r.Name).ToArray());
        page.Handle(NavCommand.Down);
        TvAndScarlett();
        page.Refresh();
        Assert.Equal(4, page.Rows.Count);
        Assert.Equal("sofhdadsp:4", page.FocusId);
        Outputs();
        page.Refresh();
        Assert.Equal(SoundPageModel.NoneText, page.Status);
        Assert.Equal(1, page.Rows.Count);
    }

    [Fact]
    public void Plex_keeps_the_0_6_42_setup_on_HDMI_and_asks_an_analog_or_USB_output_for_what_it_plays()
    {
        TvAndScarlett();
        var hdmi = PlexFiles.AsoundRc("plughw:CARD=sofhdadsp,DEV=4", Paths)!;
        Assert.Contains("rate 48000\n        channels 2\n        format S32_LE", hdmi);
        Assert.Contains("type dmix", hdmi);
        Assert.Contains("pcm \"hw:CARD=sofhdadsp,DEV=4\"", hdmi);
        Assert.Equal(PlexFiles.AsoundRc("plughw:CARD=sofhdadsp,DEV=4"), hdmi);

        var analog = PlexFiles.AsoundRc("plughw:CARD=sofhdadsp,DEV=0", Paths)!;
        Assert.Contains("rate 48000\n        channels 2\n        format S16_LE", analog);

        Directory.CreateDirectory(Path.Combine(Paths.ProcAsound, "USB"));
        File.WriteAllText(Path.Combine(Paths.ProcAsound, "USB", "stream0"),
            "Focusrite Scarlett 8i6 USB at usb-0000:00:14.0-2, high speed : USB Audio\n\nPlayback:\n  Status: Stop\n  Interface 2\n    Altset 1\n    Format: S32_LE\n    Channels: 4\n    Endpoint: 0x01 (1 OUT) (ASYNC)\n    Rates: 44100, 48000, 96000\n\nCapture:\n  Status: Stop\n  Interface 1\n    Altset 1\n    Format: S24_3LE\n    Channels: 18\n    Rates: 192000\n");
        var usb = PlexFiles.AsoundRc("plughw:CARD=USB,DEV=0", Paths)!;
        Assert.Contains("rate 48000\n        channels 4\n        format S32_LE", usb);
        Assert.Contains("type plug", usb);
        Assert.Contains("card \"USB\"", usb);

        // Not understood: the plain analog setup, never a guess.
        File.WriteAllText(Path.Combine(Paths.ProcAsound, "USB", "stream0"), "Playback:\n  Format: not a format\n");
        Assert.Contains("channels 2\n        format S16_LE", PlexFiles.AsoundRc("plughw:CARD=USB,DEV=0", Paths));
        File.Delete(Path.Combine(Paths.ProcAsound, "USB", "stream0"));
        Assert.Contains("channels 2\n        format S16_LE", PlexFiles.AsoundRc("plughw:CARD=USB,DEV=0", Paths));
    }
}

public class PlexClosingCardTests : PlexTestBase
{
    [Fact]
    public async Task The_card_says_Opening_while_Plex_starts_and_Closing_the_moment_Plex_is_over_on_every_exit()
    {
        Assert.Equal("Opening Plex…", Player.CardText);
        await Player.LaunchAsync();
        Assert.False(Player.Closing);
        Assert.Equal("Opening Plex…", Player.CardText);
        // Plex's window went away but its process lingers: never "Opening" then.
        Time.Advance(TimeSpan.FromSeconds(21));
        Assert.Equal(string.Empty, Player.CardText);
        var changes = 0;
        var seenClosing = false;
        Player.Changed += () =>
        {
            changes++;
            seenClosing |= Player.Closing;
        };
        // A normal exit, a quit from inside Plex and a crash all end the same way: the process ends.
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsRunning);
        Assert.True(seenClosing, "the card changed to Closing before Plex counted as over");
        Assert.True(changes >= 2);
        Assert.False(Player.Closing);
        Assert.Equal("Opening Plex…", Player.CardText);
    }

    [Fact]
    public async Task A_crash_also_closes_and_goes_home_with_the_notice()
    {
        await Player.LaunchAsync();
        var seenClosing = false;
        Player.Changed += () => seenClosing |= Player.Closing;
        Runner.Last!.Exit(1);
        await Until(() => !Player.IsRunning);
        Assert.True(seenClosing);
        Assert.True(Player.DidNotOpen);
    }

    [Fact]
    public async Task Plex_uses_its_own_output_when_it_has_one()
    {
        var sound = new SoundPaths { SoundDir = Sound.SoundDir, ChoiceDir = Path.Combine(Tmp.FullName, "choice") };
        var tsv = "USB:0|Scarlett 8i6 USB|USB|0|usb|unknown".Replace('|', '\u001f');
        File.WriteAllText(sound.OutputsFile, tsv + "\n");
        File.WriteAllText(sound.OutputFile, "state=ok\ncard=sofhdadsp\ndevice=4\nlabel=TV\n");
        new SoundChoiceStore(sound).SetApp("plex", "USB:0");
        using var player = new PlexPlayer(
            Runner, Input, Injector, Games, Apps, new RunGate(), Time, line => Log.Add(line), TimeSpan.FromHours(1),
            fileExists: _ => true, leave: new LeaveGameStore(Games), sound: sound, x11Sockets: () => Sockets, kill: _ => Task.CompletedTask);
        Assert.Equal(PlexOutcome.Started, await player.LaunchAsync());
        var rc = File.ReadAllText(Path.Combine(DataRoot, "config", "alsa", "asoundrc"));
        Assert.Contains("pcm \"hw:CARD=USB,DEV=0\"", rc);
    }

    [Fact]
    public async Task A_leave_key_means_Plex_is_up_so_the_card_never_says_Opening_even_in_the_first_seconds()
    {
        await Player.LaunchAsync();
        Assert.Equal("Opening Plex…", Player.CardText);
        Time.Advance(TimeSpan.FromSeconds(5));
        var told = 0;
        Player.Changed += () => told++;
        Input.Press();
        // The page redraws only when told: the leave key must raise Changed.
        Assert.True(told >= 1);
        Assert.Equal(string.Empty, Player.CardText);
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsRunning);
    }
}
