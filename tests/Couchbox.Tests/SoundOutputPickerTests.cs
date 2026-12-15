using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.44: the helper lists every output by a plain name and honours the person's choice (the real script on a fixture tree).</summary>
public sealed class SoundOutputPickerTests : IDisposable
{
    private readonly SoundHarness _h = new();
    private readonly string _choice;

    public SoundOutputPickerTests()
    {
        _choice = Path.Combine(_h.Data, "choice");
        _h.ExtraEnv["COUCHBOX_SOUND_CHOICE"] = _choice;
        _h.Geekom();
    }

    public void Dispose() => _h.Dispose();

    private void PlugScarlett()
    {
        _h.Cards(
            " 0 [sofhdadsp       ]: sof-hda-dsp - sof-hda-dsp\n                      GEEKOM-IT15-1.0\n" +
            " 1 [USB             ]: USB-Audio - Scarlett 8i6 USB\n                      Focusrite Scarlett 8i6 USB at usb-0000:00:14.0-2, high speed\n");
        _h.Pcms(File.ReadAllText(Path.Combine(_h.Root, "proc/asound/pcm")) + "01-00: USB Audio : USB Audio : playback 1 : capture 1\n");
        _h.Write("proc/asound/card1/usbid", "1235:8203\n");
    }

    private void Unplug() => _h.Geekom();

    private string[][] Outputs() => File.ReadAllLines(Path.Combine(_h.Run, "outputs.tsv")).Where(l => l.Length > 0).Select(l => l.Split('\x1f')).ToArray();

    [Fact]
    public void Every_output_is_listed_by_a_plain_name_and_the_TV_stays_the_default()
    {
        PlugScarlett();
        _h.Pick();
        var rows = Outputs();
        Assert.Equal(["TV (HDMI)", "HDMI port 1", "HDMI port 3", "Headphone jack", "Scarlett 8i6 USB"], rows.Select(r => r[1]).ToArray());
        var tv = rows[0];
        Assert.Equal(["sofhdadsp:4", "TV (HDMI)", "sofhdadsp", "4", "hdmi", "yes"], tv);
        Assert.Equal(["USB:0", "Scarlett 8i6 USB", "USB", "0", "usb", "unknown"], rows[^1]);
        Assert.Equal("sofhdadsp", _h.Output["card"]);
        Assert.Equal("4", _h.Output["device"]);
        Assert.Equal("none", _h.Output["choice_state"]);
        Assert.Contains("hw:CARD=sofhdadsp,DEV=4", _h.AsoundConf);
    }

    [Fact]
    public void Without_a_choice_file_nothing_changes_for_an_existing_box()
    {
        _h.Pick();
        Assert.Equal("none", _h.Output["choice_state"]);
        Assert.Equal("sofhdadsp", _h.Output["card"]);
        Assert.Equal(["TV (HDMI)", "HDMI port 1", "HDMI port 3", "Headphone jack"], Outputs().Select(r => r[1]).ToArray());
    }

    [Fact]
    public void A_chosen_USB_output_becomes_the_default_and_the_list_keeps_its_order()
    {
        PlugScarlett();
        File.WriteAllText(_choice, "default=USB:0\napp.plex=sofhdadsp:0\n");
        _h.Pick();
        Assert.Equal("USB", _h.Output["card"]);
        Assert.Equal("ok", _h.Output["choice_state"]);
        Assert.Equal("USB:0", _h.Output["choice"]);
        Assert.Equal("Scarlett 8i6 USB", _h.Output["label"]);
        Assert.Contains("slave.pcm \"hw:CARD=USB,DEV=0\"", _h.AsoundConf);
        Assert.Contains("card \"USB\"", _h.AsoundConf);
        Assert.Equal("TV (HDMI)", Outputs()[0][1]);
    }

    [Fact]
    public void An_unplugged_choice_falls_back_to_the_TV_and_comes_back_when_the_device_returns()
    {
        PlugScarlett();
        File.WriteAllText(_choice, "default=USB:0\n");
        _h.Pick();
        Assert.Equal("USB", _h.Output["card"]);

        Unplug();
        _h.Pick();
        Assert.Equal("sofhdadsp", _h.Output["card"]);
        Assert.Equal("missing", _h.Output["choice_state"]);
        Assert.DoesNotContain(Outputs(), r => r[0] == "USB:0");
        Assert.Contains("not connected", _h.Output["reason"]);

        PlugScarlett();
        _h.Pick();
        Assert.Equal("USB", _h.Output["card"]);
        Assert.Equal("ok", _h.Output["choice_state"]);
    }

    [Theory]
    [InlineData("default=../../etc:0")]
    [InlineData("default=USB:0; rm -rf /")]
    [InlineData("default=USB:000")]
    [InlineData("  default=USB:0")]
    [InlineData("app.default=USB:0")]
    public void A_choice_line_that_is_not_exactly_an_output_id_is_ignored(string line)
    {
        PlugScarlett();
        File.WriteAllText(_choice, line + "\n");
        _h.Pick();
        Assert.Equal("sofhdadsp", _h.Output["card"]);
        Assert.Equal("none", _h.Output["choice_state"]);
    }

    [Fact]
    public void A_choice_file_that_is_a_link_is_never_followed()
    {
        PlugScarlett();
        var target = Path.Combine(_h.Data, "elsewhere");
        File.WriteAllText(target, "default=USB:0\n");
        File.CreateSymbolicLink(_choice, target);
        _h.Pick();
        Assert.Equal("sofhdadsp", _h.Output["card"]);
    }

    [Fact]
    public void Two_outputs_with_the_same_plain_name_get_numbers_and_the_files_are_world_readable()
    {
        _h.Cards(" 0 [A              ]: USB-Audio - Speaker box\n   x\n 1 [B              ]: USB-Audio - Speaker box\n   y\n");
        _h.Pcms("00-00: USB Audio : USB Audio : playback 1\n01-00: USB Audio : USB Audio : playback 1\n");
        _h.Write("proc/asound/card0/usbid", "1:1\n");
        _h.Write("proc/asound/card1/usbid", "2:2\n");
        _h.Pick();
        Assert.Equal(["Speaker box", "Speaker box 2"], Outputs().Select(r => r[1]).ToArray());
        var mode = File.GetUnixFileMode(Path.Combine(_h.Run, "outputs.tsv"));
        Assert.True(mode.HasFlag(UnixFileMode.OtherRead));
    }
}

public sealed class SoundSettleTests : IDisposable
{
    private readonly SoundHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public void With_a_settle_time_a_card_that_goes_while_the_pick_runs_is_noticed_and_the_pick_runs_again()
    {
        _h.ExtraEnv["COUCHBOX_SOUND_CHOICE"] = Path.Combine(_h.Data, "choice");
        _h.ExtraEnv["COUCHBOX_SOUND_SETTLE"] = "1";
        File.WriteAllText(Path.Combine(_h.Data, "choice"), "default=USB:0\n");
        _h.Geekom();
        _h.Cards(File.ReadAllText(Path.Combine(_h.Root, "proc/asound/cards")) + " 1 [USB             ]: USB-Audio - Scarlett 8i6 USB\n   x\n");
        _h.Pcms(File.ReadAllText(Path.Combine(_h.Root, "proc/asound/pcm")) + "01-00: USB Audio : USB Audio : playback 1\n");
        _h.Write("proc/asound/card1/usbid", "1:1\n");
        using var p = _h.Start("pick");
        // The pick has run once (USB chosen); now the interface goes, as in a real unplug.
        for (var i = 0; i < 100 && !File.Exists(Path.Combine(_h.Run, "output")); i++)
        {
            Thread.Sleep(20);
        }

        _h.Geekom();
        p.WaitForExit(20_000);
        Assert.Equal("sofhdadsp", _h.Output["card"]);
        Assert.Equal("missing", _h.Output["choice_state"]);
    }
}
