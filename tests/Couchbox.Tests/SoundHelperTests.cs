using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// Runs the real helper (image/mkosi.extra/usr/lib/couchbox/couchbox-sound) against a fixture tree: fake
/// /proc/asound and /sys files, and fake amixer and aplay programs on a PATH that holds nothing else.
/// </summary>
public sealed class SoundHarness : IDisposable
{
    private static readonly string[] RealTools =
    [
        "bash", "cat", "date", "mktemp", "mv", "rm", "chmod", "mkdir", "timeout", "flock", "sort", "sleep",
        "head", "tr", "sed", "dirname", "basename", "kill", "env",
    ];

    public static string Script => Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/couchbox-sound");

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-sound-");

    public SoundHarness()
    {
        foreach (var d in new[] { Root, Bin, Data, Path.Combine(Data, "ctl") })
        {
            Directory.CreateDirectory(d);
        }

        foreach (var tool in RealTools)
        {
            var real = new[] { "/usr/bin", "/bin", "/usr/sbin", "/sbin" }
                .Select(d => Path.Combine(d, tool))
                .FirstOrDefault(File.Exists);
            if (real is not null)
            {
                File.CreateSymbolicLink(Path.Combine(Bin, tool), real);
            }
        }

        File.WriteAllText(Chime, "RIFF-not-really-a-wav");
        Fake("amixer", """
            data=$SOUND_FAKE_DATA
            echo "$*" >> "$data/amixer.log"
            if [[ -f $data/hang ]]; then exec sleep 30; fi
            if [[ -f $data/slow ]]; then echo S >> "$data/order.log"; sleep 0.15; echo E >> "$data/order.log"; fi
            [[ $1 == -c && $3 == cget ]] || exit 2
            key=${2}__${4//[^A-Za-z0-9]/_}
            if [[ -f $data/ctl/$key ]]; then cat "$data/ctl/$key"; exit 0; fi
            echo "amixer: Cannot find the given element from control default" >&2
            exit 1
            """);
        Fake("aplay", """
            data=$SOUND_FAKE_DATA
            echo "$*" >> "$data/aplay.log"
            dev=""
            while [[ $# -gt 0 ]]; do if [[ $1 == -D ]]; then dev=$2; fi; shift; done
            key=${dev//[^A-Za-z0-9]/_}
            if [[ -f $data/aplay-hang ]]; then exec sleep 30; fi
            if [[ -f $data/aplay-die ]]; then kill -9 $$; fi
            if [[ -f $data/aplay-fail-$key ]]; then cat "$data/aplay-fail-$key" >&2; exit 1; fi
            exit 0
            """);
    }

    public string Root => Path.Combine(_dir.FullName, "root");

    public string Bin => Path.Combine(_dir.FullName, "bin");

    public string Run => Path.Combine(_dir.FullName, "run");

    public string Data => Path.Combine(_dir.FullName, "data");

    public string Chime => Path.Combine(_dir.FullName, "chime.wav");

    public Dictionary<string, string> ExtraEnv { get; } = new();

    public string TestStatusFile => Path.Combine(Run, "test-status");

    public void Fake(string name, string body)
    {
        var path = Path.Combine(Bin, name);
        File.Delete(path);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public void Write(string relative, string content)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Cards(string text) => Write("proc/asound/cards", text);

    public void Pcms(string text) => Write("proc/asound/pcm", text);

    public void Mark(string flag) => File.WriteAllText(Path.Combine(Data, flag), "");

    public void Unmark(string flag) => File.Delete(Path.Combine(Data, flag));

    /// <summary>What the fake amixer prints for "amixer -c CARD cget SPEC".</summary>
    public void Control(int card, string spec, string output)
    {
        var key = $"{card}__{Regex.Replace(spec, "[^A-Za-z0-9]", "_")}";
        File.WriteAllText(Path.Combine(Data, "ctl", key), output);
    }

    public void Jack(int card, int pcm, bool on, string name = "HDMI/DP,pcm={0} Jack") =>
        Control(card, $"iface=CARD,name='{string.Format(name, pcm)}'",
            $"numid=1,iface=CARD,name='{string.Format(name, pcm)}'\n  ; type=BOOLEAN,access=r-------,values=1\n  : values={(on ? "on" : "off")}\n");

    /// <summary>The ELD control of a PCM: a blob, or the empty form when nothing is connected.</summary>
    public void Eld(int card, int dev, byte[]? blob, string emptyForm = "  ; type=BYTES,access=r--v----,values=0\n  : values=0\n")
    {
        var head = $"numid=7,iface=PCM,name='ELD',device={dev}\n";
        var text = blob is null
            ? head + emptyForm
            : head + $"  ; type=BYTES,access=r--v----,values={blob.Length}\n  : values={string.Join(",", blob.Select(b => $"0x{b:x2}"))}\n";
        Control(card, $"iface=PCM,name='ELD',device={dev}", text);
    }

    public void Drm(string connector, string status) => Write($"sys/class/drm/{connector}/status", status + "\n");

    /// <summary>A CEA-861 ELD: byte 0 = version 2, byte 2 = baseline length in dwords, byte 4 = EDID version and
    /// monitor name length, byte 5 = SAD count, connection type (0 HDMI, 1 DisplayPort), HDCP; the name from byte 20.</summary>
    public static byte[] EldBlob(string name, int conn = 0)
    {
        var mnl = name.Length;
        var blob = new byte[20 + mnl + 3];
        blob[0] = 2 << 3;
        blob[2] = (byte)((blob.Length - 4 + 3) / 4);
        blob[4] = (byte)((3 << 5) | mnl);
        blob[5] = (byte)((1 << 4) | (conn << 2) | 1);
        blob[6] = 0x0a;
        blob[7] = 0x01;
        for (var i = 8; i < 16; i++)
        {
            blob[i] = (byte)(0x40 + i);
        }

        for (var i = 0; i < mnl; i++)
        {
            blob[20 + i] = (byte)name[i];
        }

        blob[20 + mnl] = 0x09;
        blob[21 + mnl] = 0x07;
        blob[22 + mnl] = 0x07;
        return blob;
    }

    /// <summary>The GEEKOM IT15 as seen on the real box: sof-hda-dsp, five playback PCMs, 36 eld files.</summary>
    public void Geekom(int jackOnPcm = 4, string? monitor = "S90F", bool analog = true)
    {
        Cards(" 0 [sofhdadsp       ]: sof-hda-dsp - sof-hda-dsp\n                      GEEKOM-IT15-1.0\n");
        Pcms(
            (analog ? "00-00: HDA Analog : HDA Analog : playback 1 : capture 1\n" : string.Empty) +
            "00-03: HDMI1 : HDMI1 : playback 1\n00-04: HDMI2 : HDMI2 : playback 1\n00-05: HDMI3 : HDMI3 : playback 1\n" +
            (analog ? "00-31: Deepbuffer HDA Analog : Deepbuffer HDA Analog : playback 1\n" : string.Empty));
        for (var n = 0; n < 36; n++)
        {
            Write($"proc/asound/card0/eld#2.{n}", n == 4 ? "monitor_present\t\t1\neld_valid\t\t1\nmonitor_name\t\tS90F\n" : "monitor_present\t\t0\neld_valid\t\t0\n");
        }

        foreach (var pcm in new[] { 3, 4, 5 })
        {
            Jack(0, pcm, pcm == jackOnPcm);
            Eld(0, pcm, pcm == jackOnPcm && monitor is not null ? EldBlob(monitor) : null);
        }
    }

    public (int Exit, string Output, TimeSpan Elapsed) Invoke(params string[] args)
    {
        using var process = Start(args);
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        var watch = Stopwatch.StartNew();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(true);
            throw new TimeoutException("the helper did not finish");
        }

        return (process.ExitCode, stdout.Result + stderr.Result, watch.Elapsed);
    }

    public Process Start(params string[] args)
    {
        var info = new ProcessStartInfo("/bin/bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(Script);
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        info.Environment.Clear();
        info.Environment["PATH"] = Bin;
        info.Environment["COUCHBOX_SOUND_PATH"] = Bin;
        info.Environment["COUCHBOX_SOUND_ROOT"] = Root;
        info.Environment["COUCHBOX_SOUND_RUN"] = Run;
        info.Environment["COUCHBOX_SOUND_CHIME"] = Chime;
        info.Environment["COUCHBOX_SOUND_TIMEOUT"] = "5";
        info.Environment["COUCHBOX_SOUND_PLAY_TIMEOUT"] = "5";
        info.Environment["SOUND_FAKE_DATA"] = Data;
        // 0.6.65: a box without PipeWire (the Pi images, and these tests unless one asks for it) keeps the bare-card default.
        info.Environment["COUCHBOX_SOUND_PIPEWIRE"] = Path.Combine(_dir.FullName, "no-pipewire");
        info.Environment["TMPDIR"] = _dir.FullName;
        foreach (var (key, value) in ExtraEnv)
        {
            info.Environment[key] = value;
        }

        return Process.Start(info)!;
    }

    public (int Exit, string Output, TimeSpan Elapsed) Pick() => Invoke("pick");

    public (int Exit, string Output, TimeSpan Elapsed) Test() => Invoke("test");

    public static Dictionary<string, string> Parse(string path)
    {
        var map = new Dictionary<string, string>();
        foreach (var line in File.ReadAllLines(path))
        {
            var eq = line.IndexOf('=');
            if (eq > 0)
            {
                map[line[..eq]] = line[(eq + 1)..];
            }
        }

        return map;
    }

    public Dictionary<string, string> Output => Parse(Path.Combine(Run, "output"));

    public Dictionary<string, string> TestStatus => Parse(TestStatusFile);

    public string AsoundConf => File.ReadAllText(Path.Combine(Run, "asound.conf"));

    public string[] Candidates => File.ReadAllLines(Path.Combine(Run, "candidates.tsv"))
        .Where(l => l.Length > 0)
        .Select(l => l.Split('\x1f')[1])
        .ToArray();

    public string[] AplayCalls => File.Exists(Path.Combine(Data, "aplay.log")) ? File.ReadAllLines(Path.Combine(Data, "aplay.log")) : [];

    public void Dispose()
    {
        try
        {
            _dir.Delete(true);
        }
        catch (IOException)
        {
        }
    }
}

public class SoundPickTests : IDisposable
{
    private readonly SoundHarness _h = new();

    public void Dispose() => _h.Dispose();

    private const string GeekomConf =
        "# Written by couchbox-sound. /etc/asound.conf loads this file.\n" +
        "pcm.!default {\n    type plug\n    slave.pcm \"hw:CARD=sofhdadsp,DEV=4\"\n}\n" +
        "ctl.!default {\n    type hw\n    card \"sofhdadsp\"\n}\n";

    [Fact]
    public void The_GEEKOM_picks_the_HDMI_port_the_TV_is_on()
    {
        _h.Geekom();

        var (exit, output, _) = _h.Pick();

        Assert.Equal(0, exit);
        Assert.Equal(GeekomConf, _h.AsoundConf);
        var o = _h.Output;
        Assert.Equal("ok", o["state"]);
        Assert.Equal("sofhdadsp", o["card"]);
        Assert.Equal("0", o["card_index"]);
        Assert.Equal("4", o["device"]);
        Assert.Equal("hdmi", o["kind"]);
        Assert.Equal("yes", o["connected"]);
        Assert.Equal("S90F", o["monitor"]);
        Assert.Equal("TV (S90F) over HDMI", o["label"]);
        Assert.Contains("monitor is connected", o["reason"]);
        // HDMI with a TV, then the other HDMI ports, then analog. Deepbuffer is never a candidate.
        Assert.Equal(
            "sofhdadsp:4 hdmi yes S90F; sofhdadsp:3 hdmi no; sofhdadsp:5 hdmi no; sofhdadsp:0 analog unknown",
            o["candidates"]);
        Assert.True(long.Parse(o["at"]) > 1_700_000_000);
        // Nothing the family sees names a file, a card id or a kernel word.
        Assert.DoesNotMatch("sofhdadsp|/proc|hw:|eld", o["label"]);
        Assert.Equal(string.Empty, output.Trim());
    }

    [Fact]
    public void The_files_are_readable_by_everyone_and_no_temporary_file_is_left()
    {
        _h.Geekom();
        _h.Pick();

        foreach (var name in new[] { "asound.conf", "output", "candidates.tsv" })
        {
            var mode = File.GetUnixFileMode(Path.Combine(_h.Run, name));
            Assert.True(mode.HasFlag(UnixFileMode.OtherRead), name);
        }

        Assert.DoesNotContain(Directory.GetFiles(_h.Run, ".*"), f => f.Contains(".tmp") || Path.GetFileName(f).StartsWith('.'));
    }

    [Fact]
    public void ELD_bytes_may_print_without_0x_in_capitals_and_wrapped_over_lines()
    {
        _h.Geekom(monitor: null);
        var blob = SoundHarness.EldBlob("S90F");
        var hex = blob.Select(b => b.ToString("X2")).ToArray();
        var wrapped = string.Join(",\n      ", hex.Chunk(8).Select(c => string.Join(",", c)));
        _h.Control(0, "iface=PCM,name='ELD',device=4",
            $"numid=7,iface=PCM,name='ELD',device=4\n  ; type=BYTES,access=r--v----,values={blob.Length}\n  : values={wrapped}\n");

        _h.Pick();

        Assert.Equal("TV (S90F) over HDMI", _h.Output["label"]);
    }

    [Theory]
    [InlineData("  ; type=BYTES,access=r--v----,values=0\n  : values=\n")]
    [InlineData("  ; type=BYTES,access=r--v----,values=0\n")]
    [InlineData("  ; type=BYTES,access=r--v----,values=0\n  : values=0\n")]
    public void An_empty_ELD_in_any_form_means_no_monitor(string form)
    {
        _h.Geekom(jackOnPcm: 99);
        foreach (var pcm in new[] { 3, 4, 5 })
        {
            _h.Eld(0, pcm, null, form);
        }

        _h.Pick();

        Assert.Equal("no", _h.Output["connected"]);
        Assert.Equal("HDMI port 1 (no TV detected)", _h.Output["label"]);
    }

    [Fact]
    public void A_TV_with_no_name_in_its_ELD_is_still_a_TV()
    {
        _h.Geekom(monitor: null);

        _h.Pick();

        // The jack says on, the ELD is empty: connected, no name.
        Assert.Equal("TV over HDMI", _h.Output["label"]);
        Assert.Equal("4", _h.Output["device"]);
    }

    [Fact]
    public void An_ELD_alone_is_enough_when_there_is_no_jack_control()
    {
        _h.Geekom(jackOnPcm: 99);
        _h.Eld(0, 5, SoundHarness.EldBlob("Bedroom"));
        File.Delete(Path.Combine(_h.Data, "ctl", "0__iface_CARD_name__HDMI_DP_pcm_5_Jack_"));

        _h.Pick();

        Assert.Equal("TV (Bedroom) over HDMI", _h.Output["label"]);
        Assert.Equal("5", _h.Output["device"]);
    }

    [Fact]
    public void Among_several_connected_ports_one_with_a_name_wins_and_then_the_lowest()
    {
        _h.Geekom(jackOnPcm: 3, monitor: null);
        _h.Jack(0, 5, true);
        _h.Eld(0, 5, SoundHarness.EldBlob("Den TV"));

        _h.Pick();

        Assert.Equal("5", _h.Output["device"]);
        Assert.Equal("TV (Den TV) over HDMI", _h.Output["label"]);

        // Neither has a name: the lowest wins.
        _h.Eld(0, 5, null);
        _h.Pick();
        Assert.Equal("3", _h.Output["device"]);
    }

    [Fact]
    public void No_monitor_anywhere_uses_the_first_HDMI_port()
    {
        _h.Geekom(jackOnPcm: 99);

        _h.Pick();

        var o = _h.Output;
        Assert.Equal("3", o["device"]);
        Assert.Equal("hdmi", o["kind"]);
        Assert.Equal("no", o["connected"]);
        Assert.Equal("HDMI port 1 (no TV detected)", o["label"]);
        Assert.Contains("hw:CARD=sofhdadsp,DEV=3", _h.AsoundConf);
    }

    [Fact]
    public void The_port_number_counts_HDMI_ports_on_the_card()
    {
        _h.Geekom(jackOnPcm: 99);
        _h.Pcms("00-04: HDMI2 : HDMI2 : playback 1\n00-05: HDMI3 : HDMI3 : playback 1\n");

        _h.Pick();

        Assert.Equal("4", _h.Output["device"]);
        Assert.Equal("HDMI port 1 (no TV detected)", _h.Output["label"]);
        Assert.Equal(["HDMI port 1 (no TV detected)", "HDMI port 2 (no TV detected)"], _h.Candidates);
    }

    [Fact]
    public void Analog_only_is_Analog_audio()
    {
        _h.Cards(" 0 [Intel           ]: HDA-Intel - HDA Intel\n                      HDA Intel at 0xfebf0000 irq 28\n");
        _h.Pcms("00-00: Generic Analog : Generic Analog : playback 1 : capture 1\n00-01: Generic Digital : Generic Digital : playback 1\n");

        var (exit, _, _) = _h.Pick();

        Assert.Equal(0, exit);
        var o = _h.Output;
        Assert.Equal("ok", o["state"]);
        Assert.Equal("Analog audio", o["label"]);
        Assert.Equal("analog", o["kind"]);
        Assert.Equal("Intel", o["card"]);
        Assert.Equal("0", o["device"]);
        Assert.Contains("hw:CARD=Intel,DEV=0", _h.AsoundConf);
        Assert.Equal("Intel:0 analog unknown; Intel:1 other unknown", o["candidates"]);
    }

    [Fact]
    public void Capture_only_loopback_dummy_and_deepbuffer_are_never_chosen()
    {
        _h.Cards(" 0 [Loopback        ]: Loopback - Loopback\n 1 [Dummy           ]: Dummy - Dummy\n 2 [Mic             ]: USB-Audio - USB Mic\n 3 [PCH             ]: HDA-Intel - HDA Intel PCH\n");
        _h.Pcms(
            "00-00: Loopback PCM : Loopback PCM : playback 8 : capture 8\n" +
            "01-00: Dummy PCM : Dummy PCM : playback 8 : capture 8\n" +
            "02-00: USB Audio : USB Audio : capture 1\n" +
            "03-00: ALC Analog : ALC Analog : playback 1 : capture 1\n" +
            "03-31: Deepbuffer ALC Analog : Deepbuffer ALC Analog : playback 1\n" +
            "03-32: Echo Reference : Echo Reference : playback 1\n");

        _h.Pick();

        Assert.Equal("PCH:0 analog unknown", _h.Output["candidates"]);
        Assert.Equal("3", _h.Output["card_index"]);
    }

    [Fact]
    public void A_headphones_card_says_Headphones_and_Analog_beats_other()
    {
        _h.Cards(" 0 [Headphones      ]: bcm2835_headphonbcm2835 Headphones - bcm2835 Headphones\n 1 [Other           ]: Other - Other\n");
        _h.Pcms("00-00: bcm2835 Headphones : bcm2835 Headphones : playback 8\n01-00: Thing : Thing : playback 1\n");

        _h.Pick();

        Assert.Equal("Headphones", _h.Output["label"]);
        Assert.Equal("Headphones:0 analog unknown; Other:0 other unknown", _h.Output["candidates"]);
    }

    [Fact]
    public void A_Pi_HDMI_card_with_a_disconnected_jack_but_a_connected_DRM_connector_counts_as_connected()
    {
        _h.Cards(" 0 [Headphones      ]: bcm2835_headphonbcm2835 Headphones - bcm2835 Headphones\n 1 [vc4hdmi0       ]: vc4-hdmi - vc4-hdmi-0\n                      vc4-hdmi-0\n");
        _h.Pcms("00-00: bcm2835 Headphones : bcm2835 Headphones : playback 8\n01-00: MAI PCM i2s-hifi-0 : MAI PCM i2s-hifi-0 : playback 1\n");
        _h.Jack(1, 0, false, "HDMI Jack");
        _h.Eld(1, 0, null);
        _h.Drm("card1-HDMI-A-1", "connected");

        _h.Pick();

        var o = _h.Output;
        Assert.Equal("vc4hdmi0", o["card"]);
        Assert.Equal("yes", o["connected"]);
        Assert.Equal("TV over HDMI", o["label"]);
        Assert.Contains("DRM connector", o["reason"]);

        // The same Pi with the connector disconnected: still HDMI first (a TV may be off), not the headphones.
        _h.Drm("card1-HDMI-A-1", "disconnected");
        _h.Pick();
        Assert.Equal("vc4hdmi0", _h.Output["card"]);
        Assert.Equal("no", _h.Output["connected"]);
        Assert.Equal("HDMI port 1 (no TV detected)", _h.Output["label"]);
    }

    private void Pi4(string hdmi0, string hdmi1)
    {
        _h.Cards(
            " 0 [Headphones      ]: bcm2835_headphonbcm2835 Headphones - bcm2835 Headphones\n                      bcm2835 Headphones\n" +
            " 1 [vc4hdmi0        ]: vc4-hdmi - vc4-hdmi-0\n                      vc4-hdmi-0\n" +
            " 2 [vc4hdmi1        ]: vc4-hdmi - vc4-hdmi-1\n                      vc4-hdmi-1\n");
        _h.Pcms(
            "00-00: bcm2835 Headphones : bcm2835 Headphones : playback 8\n" +
            "01-00: MAI PCM i2s-hifi-0 : MAI PCM i2s-hifi-0 : playback 1\n" +
            "02-00: MAI PCM i2s-hifi-0 : MAI PCM i2s-hifi-0 : playback 1\n");
        _h.Drm("card1-HDMI-A-1", hdmi0);
        _h.Drm("card1-HDMI-A-2", hdmi1);
        _h.Jack(1, 0, hdmi0 == "connected", "HDMI Jack");
        _h.Jack(2, 0, hdmi1 == "connected", "HDMI Jack");
        _h.Eld(1, 0, hdmi0 == "connected" ? SoundHarness.EldBlob("LG TV") : null);
        _h.Eld(2, 0, hdmi1 == "connected" ? SoundHarness.EldBlob("LG TV") : null);
    }

    [Fact]
    public void Pi4_with_the_TV_on_the_second_port_picks_it_over_the_first_and_over_headphones()
    {
        Pi4("disconnected", "connected");

        _h.Pick();

        var o = _h.Output;
        Assert.Equal("vc4hdmi1", o["card"]);
        Assert.Equal("2", o["card_index"]);
        Assert.Equal("0", o["device"]);
        Assert.Equal("TV (LG TV) over HDMI", o["label"]);
        Assert.Contains("slave.pcm \"hw:CARD=vc4hdmi1,DEV=0\"", _h.AsoundConf);
        Assert.Equal("vc4hdmi1:0 hdmi yes LG TV; vc4hdmi0:0 hdmi no; Headphones:0 analog unknown", o["candidates"]);
        // A port that is not the first on the box is named by its connector number.
        Assert.Equal(["TV (LG TV) over HDMI", "HDMI port 1 (no TV detected)", "Headphones"], _h.Candidates);
    }

    [Fact]
    public void Pi4_with_nothing_connected_names_the_ports_by_connector_number()
    {
        Pi4("disconnected", "disconnected");

        _h.Pick();

        Assert.Equal(["HDMI port 1 (no TV detected)", "HDMI port 2 (no TV detected)", "Headphones"], _h.Candidates);
    }

    [Fact]
    public void Pi5_has_two_HDMI_cards_and_no_analog()
    {
        _h.Cards(" 0 [vc4hdmi0        ]: vc4-hdmi - vc4-hdmi-0\n                      vc4-hdmi-0\n 1 [vc4hdmi1        ]: vc4-hdmi - vc4-hdmi-1\n                      vc4-hdmi-1\n");
        _h.Pcms("00-00: MAI PCM i2s-hifi-0 : MAI PCM i2s-hifi-0 : playback 1\n01-00: MAI PCM i2s-hifi-0 : MAI PCM i2s-hifi-0 : playback 1\n");
        _h.Drm("card1-HDMI-A-1", "disconnected");
        _h.Drm("card1-HDMI-A-2", "connected");

        _h.Pick();

        // Only the DRM connector speaks here (no jack, no ELD readable): the second port has the TV.
        var o = _h.Output;
        Assert.Equal("vc4hdmi1", o["card"]);
        Assert.Equal("TV over HDMI", o["label"]);
        Assert.Equal("vc4hdmi1:0 hdmi yes; vc4hdmi0:0 hdmi no", o["candidates"]);
    }

    [Fact]
    public void DisplayPort_from_the_ELD_connection_type()
    {
        _h.Geekom(monitor: null);
        _h.Eld(0, 4, SoundHarness.EldBlob("DELL U2720Q", conn: 1));

        _h.Pick();

        var o = _h.Output;
        Assert.Equal("dp", o["kind"]);
        Assert.Equal("Screen (DELL U2720Q) over DisplayPort", o["label"]);
    }

    [Fact]
    public void DisplayPort_by_PCM_name_without_a_monitor_name()
    {
        _h.Cards(" 0 [NVidia           ]: HDA-Intel - HDA NVidia\n");
        _h.Pcms("00-03: DP-1 : DP-1 : playback 1\n00-07: HDMI 1 : HDMI 1 : playback 1\n");
        _h.Jack(0, 3, true);
        _h.Jack(0, 7, false);

        _h.Pick();

        Assert.Equal("Screen over DisplayPort", _h.Output["label"]);
        Assert.Equal("dp", _h.Output["kind"]);
        Assert.Equal(["Screen over DisplayPort", "HDMI port 2 (no TV detected)"], _h.Candidates);
    }

    [Fact]
    public void No_sound_cards_is_a_normal_result()
    {
        _h.Cards("--- no soundcards ---\n");

        var (exit, _, _) = _h.Pick();

        Assert.Equal(0, exit);
        var o = _h.Output;
        Assert.Equal("none", o["state"]);
        Assert.Equal("No sound output found", o["label"]);
        Assert.Equal(string.Empty, o["card"]);
        Assert.Equal(string.Empty, o["candidates"]);
        Assert.All(_h.AsoundConf.Split('\n').Where(l => l.Length > 0), l => Assert.StartsWith("#", l));
        Assert.Single(_h.AsoundConf.Split('\n').Where(l => l.Length > 0));
    }

    [Fact]
    public void No_asound_directory_at_all_is_the_same()
    {
        var (exit, _, _) = _h.Pick();

        Assert.Equal(0, exit);
        Assert.Equal("none", _h.Output["state"]);
    }

    [Fact]
    public void A_card_that_disappears_clears_the_old_choice()
    {
        _h.Geekom();
        _h.Pick();
        Assert.Contains("hw:CARD=sofhdadsp", _h.AsoundConf);

        _h.Cards("--- no soundcards ---\n");
        _h.Pcms("");
        _h.Pick();

        Assert.Equal("none", _h.Output["state"]);
        Assert.DoesNotContain("sofhdadsp", _h.AsoundConf);
    }

    [Fact]
    public void Without_amixer_it_still_picks_sensibly()
    {
        _h.Geekom();
        File.Delete(Path.Combine(_h.Bin, "amixer"));

        var (exit, _, _) = _h.Pick();

        Assert.Equal(0, exit);
        var o = _h.Output;
        Assert.Equal("ok", o["state"]);
        Assert.Equal("3", o["device"]);
        Assert.Equal("unknown", o["connected"]);
        Assert.Equal("HDMI port 1 (no TV detected)", o["label"]);
        Assert.Contains("amixer is not installed", o["reason"]);
    }

    [Fact]
    public void Without_amixer_a_Pi_still_finds_the_TV_through_the_DRM_connector()
    {
        Pi4("disconnected", "connected");
        File.Delete(Path.Combine(_h.Bin, "amixer"));

        _h.Pick();

        Assert.Equal("vc4hdmi1", _h.Output["card"]);
    }

    [Fact]
    public void A_hanging_amixer_is_asked_once_and_the_pick_still_finishes()
    {
        _h.Geekom();
        _h.Mark("hang");
        _h.ExtraEnv["COUCHBOX_SOUND_TIMEOUT"] = "1";

        var (exit, _, elapsed) = _h.Pick();

        Assert.Equal(0, exit);
        Assert.True(elapsed < TimeSpan.FromSeconds(10), $"took {elapsed}");
        Assert.Equal("ok", _h.Output["state"]);
        Assert.Equal("3", _h.Output["device"]);
        Assert.Contains("did not answer", _h.Output["reason"]);
        Assert.Single(File.ReadAllLines(Path.Combine(_h.Data, "amixer.log")));
    }

    [Fact]
    public void Picking_again_after_the_TV_moves_follows_it()
    {
        _h.Geekom();
        _h.Pick();
        Assert.Equal("4", _h.Output["device"]);

        _h.Jack(0, 4, false);
        _h.Eld(0, 4, null);
        _h.Jack(0, 5, true);
        _h.Eld(0, 5, SoundHarness.EldBlob("S95F"));
        _h.Pick();

        Assert.Equal("5", _h.Output["device"]);
        Assert.Equal("TV (S95F) over HDMI", _h.Output["label"]);
        Assert.Contains("DEV=5", _h.AsoundConf);
    }

    [Fact]
    public void Two_runs_at_once_are_serialised()
    {
        _h.Geekom();
        _h.Mark("slow");

        using var a = _h.Start("pick");
        using var b = _h.Start("pick");
        Assert.True(a.WaitForExit(60_000));
        Assert.True(b.WaitForExit(60_000));

        Assert.Equal(0, a.ExitCode);
        Assert.Equal(0, b.ExitCode);
        var order = string.Concat(File.ReadAllLines(Path.Combine(_h.Data, "order.log")));
        Assert.DoesNotContain("SS", order);
        Assert.DoesNotContain("EE", order);
        Assert.True(order.Length > 10);
        Assert.Equal("TV (S90F) over HDMI", _h.Output["label"]);
    }

    [Fact]
    public void An_unknown_verb_is_a_usage_error_but_pick_and_test_never_fail()
    {
        var (exit, output, _) = _h.Invoke("nonsense");
        Assert.Equal(2, exit);
        Assert.Contains("usage", output);

        _h.Write("proc/asound/cards", "garbage\n\u0001\u0002 [[[\n");
        _h.Write("proc/asound/pcm", "not a pcm list\n00-xx: broken\n");
        Assert.Equal(0, _h.Pick().Exit);
        Assert.Equal("none", _h.Output["state"]);
    }

    [Fact]
    public void An_unwritable_run_directory_does_not_fail_the_pick()
    {
        _h.Geekom();
        File.WriteAllText(_h.Run, "a file where the directory should be");

        Assert.Equal(0, _h.Pick().Exit);
    }

    [Fact]
    public void The_info_file_of_a_PCM_can_tell_it_is_HDMI_when_the_list_does_not()
    {
        _h.Cards(" 0 [PCH             ]: HDA-Intel - HDA Intel PCH\n");
        _h.Pcms("00-03: Thing : Thing : playback 1\n00-00: Analog : Analog : playback 1\n");
        _h.Write("proc/asound/card0/pcm3p/info", "card: 0\ndevice: 3\nid: HDMI 0\nname: HDMI 0\n");

        _h.Pick();

        Assert.Equal("3", _h.Output["device"]);
        Assert.Equal("hdmi", _h.Output["kind"]);
    }
}

public class SoundTestRunTests : IDisposable
{
    private readonly SoundHarness _h = new();

    public void Dispose() => _h.Dispose();

    private const string Busy = "aplay: main:831: audio open error: Device or resource busy";

    private void Fail(string device, string text) =>
        File.WriteAllText(Path.Combine(_h.Data, "aplay-fail-" + System.Text.RegularExpressions.Regex.Replace(device, "[^A-Za-z0-9]", "_")), text + "\n");

    [Fact]
    public void A_good_test_plays_the_chime_on_the_chosen_output_and_says_so()
    {
        _h.Geekom();

        var (exit, _, _) = _h.Test();

        Assert.Equal(0, exit);
        var s = _h.TestStatus;
        Assert.Equal("done", s["state"]);
        Assert.Equal("TV (S90F) over HDMI", s["label"]);
        Assert.Equal("Played on TV (S90F) over HDMI.", s["message"]);
        Assert.True(Math.Abs(long.Parse(s["at"]) - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) < 30);
        Assert.Equal([$"-q -D plughw:CARD=sofhdadsp,DEV=4 {_h.Chime}"], _h.AplayCalls);
        // The test re-picked: the output file is there too.
        Assert.Equal("ok", _h.Output["state"]);
        Assert.True(File.GetUnixFileMode(_h.TestStatusFile).HasFlag(UnixFileMode.OtherRead));
    }

    [Fact]
    public void A_test_picks_again_so_it_follows_a_TV_that_moved()
    {
        _h.Geekom();
        _h.Pick();
        _h.Jack(0, 4, false);
        _h.Eld(0, 4, null);
        _h.Jack(0, 5, true);
        _h.Eld(0, 5, SoundHarness.EldBlob("S95F"));

        _h.Test();

        Assert.Equal("Played on TV (S95F) over HDMI.", _h.TestStatus["message"]);
        Assert.Contains("DEV=5", _h.AplayCalls[0]);
    }

    [Fact]
    public void When_the_first_output_fails_the_next_is_tried_and_both_are_named()
    {
        _h.Geekom();
        Fail("plughw:CARD=sofhdadsp,DEV=4", "aplay: main:831: audio open error: Input/output error");

        _h.Test();

        var s = _h.TestStatus;
        Assert.Equal("done", s["state"]);
        Assert.Equal("Analog audio", s["label"]);
        Assert.Equal("Played on Analog audio. TV (S90F) over HDMI didn't respond.", s["message"]);
        Assert.Contains("Input/output error", s["detail"]);
        // The HDMI ports with no TV are not "fallbacks": nothing would hear them.
        Assert.Equal(
            [$"-q -D plughw:CARD=sofhdadsp,DEV=4 {_h.Chime}", $"-q -D plughw:CARD=sofhdadsp,DEV=0 {_h.Chime}"],
            _h.AplayCalls);
    }

    [Fact]
    public void When_the_only_output_fails_the_message_names_it_and_the_detail_has_the_reason()
    {
        _h.Geekom(analog: false);
        Fail("plughw:CARD=sofhdadsp,DEV=4", "aplay: main:831: audio open error: Invalid argument\nsecond line");

        _h.Test();

        var s = _h.TestStatus;
        Assert.Equal("failed", s["state"]);
        Assert.Equal("Couldn't play the test sound on TV (S90F) over HDMI.", s["message"]);
        Assert.Equal("aplay: main:831: audio open error: Invalid argument", s["detail"]);
    }

    [Fact]
    public void When_every_output_fails_the_message_says_any_output()
    {
        _h.Geekom();
        Fail("plughw:CARD=sofhdadsp,DEV=4", "aplay: error one");
        Fail("plughw:CARD=sofhdadsp,DEV=0", "aplay: error two");

        _h.Test();

        var s = _h.TestStatus;
        Assert.Equal("failed", s["state"]);
        Assert.Equal("Couldn't play the test sound on any output.", s["message"]);
        Assert.Equal("aplay: error one", s["detail"]);
    }

    [Fact]
    public void A_busy_sound_device_says_another_program_is_using_it_and_stops()
    {
        _h.Geekom();
        Fail("plughw:CARD=sofhdadsp,DEV=4", Busy);

        _h.Test();

        var s = _h.TestStatus;
        Assert.Equal("failed", s["state"]);
        Assert.Equal("Another program is using the sound right now. Try again in a moment.", s["message"]);
        Assert.Contains("busy", s["detail"]);
        Assert.Single(_h.AplayCalls);
    }

    [Fact]
    public void With_no_sound_output_there_is_nothing_to_play_on()
    {
        _h.Cards("--- no soundcards ---\n");

        var (exit, _, _) = _h.Test();

        Assert.Equal(0, exit);
        Assert.Equal("failed", _h.TestStatus["state"]);
        Assert.Equal("No sound output was found on this box.", _h.TestStatus["message"]);
        Assert.Empty(_h.AplayCalls);
    }

    [Fact]
    public void A_missing_aplay_or_chime_fails_with_a_plain_message()
    {
        _h.Geekom();
        File.Delete(Path.Combine(_h.Bin, "aplay"));
        _h.Test();
        Assert.Equal("failed", _h.TestStatus["state"]);
        Assert.Equal("Couldn't play the test sound on TV (S90F) over HDMI.", _h.TestStatus["message"]);
        Assert.Contains("aplay is not installed", _h.TestStatus["detail"]);

        _h.Fake("aplay", "exit 0");
        File.Delete(_h.Chime);
        _h.Test();
        Assert.Equal("failed", _h.TestStatus["state"]);
        Assert.Contains("missing", _h.TestStatus["message"]);
    }

    [Fact]
    public void A_hanging_player_is_cut_off_and_the_state_is_failed()
    {
        _h.Geekom(analog: false);
        _h.Mark("aplay-hang");
        _h.ExtraEnv["COUCHBOX_SOUND_PLAY_TIMEOUT"] = "1";

        var (exit, _, elapsed) = _h.Test();

        Assert.Equal(0, exit);
        Assert.True(elapsed < TimeSpan.FromSeconds(15), $"took {elapsed}");
        Assert.Equal("failed", _h.TestStatus["state"]);
        Assert.Contains("did not finish", _h.TestStatus["detail"]);
    }

    [Fact]
    public void A_player_that_is_killed_mid_run_leaves_failed_not_running()
    {
        _h.Geekom(analog: false);
        _h.Mark("aplay-die");

        _h.Test();

        Assert.Equal("failed", _h.TestStatus["state"]);
        Assert.NotEqual("running", _h.TestStatus["state"]);
    }

    [Fact]
    public async Task The_page_sees_running_first_and_a_killed_helper_still_ends_in_failed()
    {
        _h.Geekom(analog: false);
        _h.Mark("aplay-hang");
        using var process = _h.Start("test");

        // running is written before anything is played.
        var deadline = DateTime.UtcNow.AddSeconds(20);
        string? state = null;
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(_h.TestStatusFile) && File.Exists(Path.Combine(_h.Data, "aplay.log")))
            {
                state = _h.TestStatus.GetValueOrDefault("state");
                break;
            }

            await Task.Delay(50);
        }

        Assert.Equal("running", state);
        Assert.Equal("TV (S90F) over HDMI", _h.TestStatus["label"]);
        Assert.Contains("Playing", _h.TestStatus["message"]);

        // The service is stopped (systemd sends TERM).
        using var kill = Process.Start("kill", $"-TERM {process.Id}")!;
        await kill.WaitForExitAsync();
        Assert.True(process.WaitForExit(15_000), "the helper did not stop");

        Assert.Equal("failed", _h.TestStatus["state"]);
        Assert.Equal("Couldn't play the test sound.", _h.TestStatus["message"]);
    }

    [Fact]
    public void Test_status_is_always_complete_key_value_text()
    {
        _h.Geekom();

        _h.Test();

        var lines = File.ReadAllLines(_h.TestStatusFile);
        Assert.Equal(["state", "at", "label", "message", "detail"], lines.Select(l => l.Split('=')[0]).ToArray());
    }

    [Fact]
    public void The_helper_is_syntactically_valid_bash()
    {
        using var p = Process.Start(new ProcessStartInfo("/bin/bash", $"-n \"{SoundHarness.Script}\"") { RedirectStandardError = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }
}
