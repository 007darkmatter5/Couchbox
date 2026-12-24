using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.65: with PipeWire installed (the PC image) the sound picker writes the shared dmix "couchbox_out" and restarts PipeWire for the launcher user.</summary>
public sealed class SteamSoundPickerTests : IDisposable
{
    private readonly SoundHarness _h = new();
    private readonly string _pipewire;

    public SteamSoundPickerTests()
    {
        _h.Geekom();
        _pipewire = Path.Combine(_h.Bin, "pipewire");
        File.WriteAllText(_pipewire, "#!/bin/sh\n");
        File.SetUnixFileMode(_pipewire, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _h.ExtraEnv["COUCHBOX_SOUND_PIPEWIRE"] = _pipewire;
        _h.ExtraEnv["COUCHBOX_SOUND_PW_RUNTIME"] = Path.Combine(_h.Root, "run-user");
        _h.Fake("id", "echo 4242");
        _h.Fake("runuser", "echo \"$*\" >> \"$SOUND_FAKE_DATA/runuser.log\"; exit 0");
    }

    public void Dispose() => _h.Dispose();

    private string RunUserLog => Path.Combine(_h.Data, "runuser.log");

    private void SessionBus()
    {
        _h.Write("run-user/4242/bus", string.Empty);
    }

    [Fact]
    public void With_PipeWire_the_default_is_the_shared_dmix_on_the_chosen_card_and_the_old_default_keeps_its_card_line()
    {
        _h.Pick();
        var conf = _h.AsoundConf;
        Assert.Contains("pcm.couchbox_out {\n    type dmix\n    ipc_key 7340201\n    ipc_perm 0666\n    slave {\n        pcm \"hw:CARD=sofhdadsp,DEV=4\"\n        rate 48000\n        channels 2\n        format S32_LE\n", conf);
        Assert.Contains("pcm.!default {\n    type plug\n    slave.pcm \"couchbox_out\"\n}\n", conf);
        Assert.Contains("ctl.!default {\n    type hw\n    card \"sofhdadsp\"\n}", conf);
        Assert.DoesNotContain("slave.pcm \"hw:", conf);
    }

    [Fact]
    public void S32_LE_only_HDMI_gets_a_plug_for_PipeWire_so_the_sink_never_falls_back_to_Dummy_Output()
    {
        // 0.6.67 (GEEKOM IT15, sofhdadsp DEV=3): "couchbox_outp: no format found (def:259) formats:S32_LE" left only a Dummy Output.
        _h.Pick();
        var conf = _h.AsoundConf;
        Assert.Contains("format S32_LE", conf);
        Assert.Contains("pcm.couchbox_pw {\n    type plug\n    slave.pcm \"couchbox_out\"\n}\n", conf);
        var sink = File.ReadAllText(Path.Combine(Repo.Root(), "image/pc-extra/etc/pipewire/pipewire.conf.d/10-couchbox-dmix-sink.conf"));
        Assert.Contains("api.alsa.path    = \"couchbox_pw\"", sink);
        Assert.DoesNotContain("api.alsa.path    = \"couchbox_out\"", sink);
        Assert.DoesNotContain("audio.format", sink);
    }

    [Fact]
    public void Without_PipeWire_the_plug_for_PipeWire_is_not_written()
    {
        _h.ExtraEnv["COUCHBOX_SOUND_PIPEWIRE"] = Path.Combine(_h.Root, "missing");
        _h.Pick();
        Assert.DoesNotContain("couchbox_pw", _h.AsoundConf);
    }

    [Fact]
    public void Without_PipeWire_nothing_changes_the_default_is_the_bare_card_and_there_is_no_dmix()
    {
        _h.ExtraEnv["COUCHBOX_SOUND_PIPEWIRE"] = Path.Combine(_h.Root, "missing");
        _h.Pick();
        var conf = _h.AsoundConf;
        Assert.Contains("slave.pcm \"hw:CARD=sofhdadsp,DEV=4\"", conf);
        Assert.DoesNotContain("couchbox_out", conf);
        Assert.DoesNotContain("dmix", conf);
    }

    [Fact]
    public void An_analog_output_asks_for_16_bit_like_the_Plex_sandbox_does()
    {
        _h.Geekom(monitor: null);
        File.WriteAllText(Path.Combine(_h.Data, "choice"), "x");
        var choice = Path.Combine(_h.Root, "choice");
        File.WriteAllText(choice, "default=sofhdadsp:0\n");
        _h.ExtraEnv["COUCHBOX_SOUND_CHOICE"] = choice;
        _h.Pick();
        Assert.Contains("hw:CARD=sofhdadsp,DEV=0", _h.AsoundConf);
        Assert.Contains("format S16_LE", _h.AsoundConf);
        Assert.DoesNotContain("S32_LE", _h.AsoundConf);
    }

    [Fact]
    public void A_USB_interface_is_asked_for_what_its_own_stream_says()
    {
        _h.Cards(
            " 0 [sofhdadsp       ]: sof-hda-dsp - sof-hda-dsp\n                      GEEKOM-IT15-1.0\n" +
            " 1 [USB             ]: USB-Audio - Scarlett 8i6 USB\n                      Focusrite Scarlett 8i6 USB at usb-0000:00:14.0-2, high speed\n");
        _h.Pcms(File.ReadAllText(Path.Combine(_h.Root, "proc/asound/pcm")) + "01-00: USB Audio : USB Audio : playback 1 : capture 1\n");
        _h.Write("proc/asound/card1/usbid", "1235:8203\n");
        _h.Write("proc/asound/USB/stream0", "Focusrite Scarlett 8i6 USB at usb-0000:00:14.0-2, high speed : USB Audio\n\nPlayback:\n  Status: Stop\n  Interface 1\n    Altset 1\n    Format: S24_3LE\n    Channels: 6\n    Endpoint: 0x01 (1 OUT) (ASYNC)\n    Rates: 44100, 48000, 96000\n\nCapture:\n  Status: Stop\n    Format: S32_LE\n    Channels: 8\n    Rates: 44100\n");
        var choice = Path.Combine(_h.Root, "choice");
        File.WriteAllText(choice, "default=USB:0\n");
        _h.ExtraEnv["COUCHBOX_SOUND_CHOICE"] = choice;
        _h.Pick();
        var conf = _h.AsoundConf;
        Assert.Contains("hw:CARD=USB,DEV=0", conf);
        Assert.Contains("rate 48000\n        channels 6\n        format S24_3LE", conf);
    }

    [Fact]
    public void A_USB_interface_without_a_readable_stream_falls_back_to_the_plain_analog_profile()
    {
        _h.Cards(" 1 [USB             ]: USB-Audio - Scarlett 8i6 USB\n                      Focusrite Scarlett 8i6 USB at usb-0000:00:14.0-2, high speed\n");
        _h.Pcms("01-00: USB Audio : USB Audio : playback 1 : capture 1\n");
        _h.Write("proc/asound/card1/usbid", "1235:8203\n");
        _h.Pick();
        Assert.Contains("hw:CARD=USB,DEV=0", _h.AsoundConf);
        Assert.Contains("rate 48000\n        channels 2\n        format S16_LE", _h.AsoundConf);
    }

    [Fact]
    public void A_changed_output_restarts_PipeWire_for_the_launcher_user_through_its_own_session()
    {
        SessionBus();
        _h.Pick();
        var log = File.ReadAllText(RunUserLog);
        Assert.Contains("-u couch -- env XDG_RUNTIME_DIR=", log);
        Assert.Contains("/run-user/4242", log);
        Assert.Contains("systemctl --user try-restart pipewire.service wireplumber.service pipewire-pulse.service", log);
    }

    [Fact]
    public void An_unchanged_output_does_not_restart_PipeWire_again()
    {
        SessionBus();
        _h.Pick();
        File.Delete(RunUserLog);
        _h.Pick();
        Assert.False(File.Exists(RunUserLog));
    }

    [Fact]
    public void A_new_output_choice_restarts_PipeWire_again()
    {
        SessionBus();
        _h.Pick();
        File.Delete(RunUserLog);
        var choice = Path.Combine(_h.Root, "choice");
        File.WriteAllText(choice, "default=sofhdadsp:0\n");
        _h.ExtraEnv["COUCHBOX_SOUND_CHOICE"] = choice;
        _h.Pick();
        Assert.True(File.Exists(RunUserLog));
    }

    [Fact]
    public void No_session_yet_means_no_restart_and_the_pick_still_works()
    {
        var (exit, _, _) = _h.Pick();
        Assert.Equal(0, exit);
        Assert.False(File.Exists(RunUserLog));
        Assert.Contains("couchbox_out", _h.AsoundConf);
    }

    [Fact]
    public void Without_PipeWire_installed_no_restart_is_tried()
    {
        SessionBus();
        _h.ExtraEnv["COUCHBOX_SOUND_PIPEWIRE"] = Path.Combine(_h.Root, "missing");
        _h.Pick();
        Assert.False(File.Exists(RunUserLog));
    }
}
