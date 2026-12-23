using Xunit;

namespace Couchbox.Tests;

/// <summary>The image files for Settings > Bluetooth: package drop-in, BlueZ settings, units, enable lines.</summary>
public class BtImageTests
{
    private const string Units = "image/mkosi.extra/etc/systemd/system/";

    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static string Code(string text) =>
        string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith('#') && !l.TrimStart().StartsWith(';')));

    [Fact]
    public void The_dropin_adds_bluez_to_every_image_and_no_audio_server()
    {
        var dropin = Read("image/mkosi.conf.d/20-bluetooth.conf");
        var code = Code(dropin).Split('\n').Select(l => l.Trim()).ToList();
        Assert.Contains("bluez", code);
        Assert.DoesNotContain(code, l => l.StartsWith("Architecture=") || l.StartsWith("[Match]"));
        Assert.Contains("[Content]", code);

        // The shared list keeps its no-recommends rule, and the version is not touched by this feature.
        Assert.Contains("WithRecommends=no", Read("image/mkosi.conf"));
        foreach (var file in new[] { "image/mkosi.conf", "image/mkosi.conf.d/10-pc.conf", "image/mkosi.conf.d/10-pi.conf", "image/mkosi.conf.d/20-bluetooth.conf" })
        {
            var packages = Code(Read(file));
            // 0.6.65: the PC image alone carries PipeWire and WirePlumber (for Steam, on the shared ALSA dmix); Bluetooth sound is still not offered.
            var audioServers = file.EndsWith("10-pc.conf", StringComparison.Ordinal)
                ? new[] { "pulseaudio", "bluez-alsa", "libspa" }
                : new[] { "pipewire", "pulseaudio", "wireplumber", "bluez-alsa", "libspa" };
            foreach (var audio in audioServers)
            {
                Assert.DoesNotContain(audio, packages);
            }
        }
    }

    /// <summary>The settings of main.conf by section (comments dropped).</summary>
    private static Dictionary<string, Dictionary<string, string>> Sections(string text)
    {
        var result = new Dictionary<string, Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is '#' or ';')
            {
                continue;
            }

            if (line[0] == '[' && line[^1] == ']')
            {
                current = result[line[1..^1]] = new Dictionary<string, string>();
            }
            else if (current is not null && line.IndexOf('=') is var eq and > 0)
            {
                current[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }
        }

        return result;
    }

    [Fact]
    public void BlueZ_never_times_pairing_by_itself_and_only_re_pairs_while_Add_a_device_is_open()
    {
        var main = Sections(Read("image/mkosi.extra/etc/bluetooth/main.conf"));
        Assert.Equal(new[] { "General", "LE", "Policy" }, main.Keys.Order().ToArray());
        var general = main["General"];
        Assert.Equal("Couchbox", general["Name"]);
        Assert.Equal("0", general["DiscoverableTimeout"]);
        Assert.Equal("0", general["PairableTimeout"]);
        Assert.Equal("always", general["JustWorksRepairing"]);
        Assert.Equal("device", general["Privacy"]);
        Assert.Equal("true", general["FastConnectable"]);
        Assert.Equal("dual", general["ControllerMode"]);

        var policy = main["Policy"];
        Assert.Equal("true", policy["AutoEnable"]);
        Assert.Equal("7", policy["ReconnectAttempts"]);
        Assert.Equal("1,2,4,8,16,32,64", policy["ReconnectIntervals"]);

        // Never discoverable or pairable by default, in any section.
        foreach (var section in main.Values)
        {
            Assert.False(section.TryGetValue("Discoverable", out var d) && d == "true");
            Assert.False(section.TryGetValue("Pairable", out var p) && p == "true");
            Assert.DoesNotContain("AlwaysPairable", section.Keys);
        }
    }

    [Fact]
    public void Low_Energy_links_use_a_short_interval_and_a_two_second_timeout_inside_the_LE_section()
    {
        var main = Sections(Read("image/mkosi.extra/etc/bluetooth/main.conf"));
        var le = main["LE"];
        Assert.Equal("7", le["MinConnectionInterval"]);
        Assert.Equal("9", le["MaxConnectionInterval"]);
        Assert.Equal("0", le["ConnectionLatency"]);
        Assert.Equal("200", le["ConnectionSupervisionTimeout"]);
        Assert.Equal(4, le.Count);

        foreach (var key in le.Keys)
        {
            Assert.DoesNotContain(key, main["General"].Keys);
            Assert.DoesNotContain(key, main["Policy"].Keys);
        }

        foreach (var key in new[] { "Privacy", "JustWorksRepairing", "FastConnectable", "ControllerMode" })
        {
            Assert.DoesNotContain(key, le.Keys);
        }

        // The timeout (200 x 10 ms) is far longer than the interval (9 x 1.25 ms), as BlueZ requires.
        Assert.True(int.Parse(le["ConnectionSupervisionTimeout"]) * 10 > int.Parse(le["MaxConnectionInterval"]) * 1.25 * 2);
    }

    [Fact]
    public void The_0_6_35_release_has_five_short_plain_notes()
    {
        var bullets = Read("whats-new/0.6.35.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(5, bullets.Length);
        Assert.All(bullets, b =>
        {
            Assert.StartsWith("- ", b);
            Assert.True(b.Length - 2 <= 200, b);
        });
        Assert.Contains("Xbox Wireless Controllers", bullets[0]);
        Assert.Contains("Retro Games", bullets[1]);
        Assert.Contains("Apps update by themselves", bullets[2]);
        Assert.Contains("Update now installs them", bullets[3]);
        Assert.DoesNotContain("Nothing else", string.Join(' ', bullets));
    }

    [Fact]
    public void The_0_6_39_release_has_its_version_and_four_short_plain_notes()
    {
        var bullets = Read("whats-new/0.6.39.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, bullets.Length);
        Assert.All(bullets, b =>
        {
            Assert.StartsWith("- ", b);
            Assert.True(b.Length - 2 <= 200, b);
        });
        Assert.Contains("New Store app: Plex", bullets[0]);
        Assert.Contains("PC only", bullets[0]);
        Assert.Contains("Guide or Home", bullets[1]);
        Assert.Contains("Back stays Back inside Plex", bullets[1]);
        Assert.Contains("Updates and Sign out of Plex", bullets[2]);
        Assert.Contains("Quick Sync", bullets[3]);
        Assert.DoesNotContain("Nothing else", string.Join(' ', bullets));
    }

    [Fact]
    public void The_input_and_Pi_radio_modules_are_loaded_at_boot()
    {
        var modules = Code(Read("image/mkosi.extra/etc/modules-load.d/couchbox-bluetooth.conf")).Split('\n').Select(l => l.Trim()).ToList();
        Assert.Contains("uhid", modules);
        Assert.Contains("hci_uart", modules);
    }

    [Fact]
    public void The_socket_is_root_and_group_couch_like_the_other_helpers()
    {
        var socket = Read(Units + "couchbox-btd.socket");
        Assert.Contains("ListenStream=/run/couchbox-bt/bt.sock", socket);
        Assert.Contains("SocketUser=root", socket);
        Assert.Contains("SocketGroup=couch", socket);
        Assert.Contains("SocketMode=0660", socket);
        Assert.Contains("WantedBy=sockets.target", socket);
    }

    [Fact]
    public void The_service_runs_at_boot_after_bluez_and_never_waits_for_the_network()
    {
        var service = Read(Units + "couchbox-btd.service");
        Assert.Contains("ExecStart=/usr/lib/couchbox/launcher/Couchbox.Launcher --btd serve", service);
        Assert.Contains("Requires=couchbox-btd.socket", service);
        Assert.Contains("bluetooth.service", Code(service).Split('\n').First(l => l.StartsWith("After=")));
        Assert.Contains("dbus.socket", Code(service).Split('\n').First(l => l.StartsWith("After=")));
        Assert.Contains("Wants=bluetooth.service dbus.socket", service);
        Assert.Contains("WantedBy=multi-user.target", service);
        Assert.Contains("Restart=on-failure", service);
        Assert.Contains("NoNewPrivileges=yes", service);
        Assert.Contains("PrivateTmp=yes", service);

        foreach (var unit in new[] { service, Read(Units + "couchbox-btd.socket") })
        {
            var code = Code(unit);
            foreach (var bad in new[] { "network-online", "wait-online", "network.target", "remote-fs", "local-fs" })
            {
                Assert.DoesNotContain(bad, code);
            }
        }
    }

    [Fact]
    public void BlueZ_and_both_helper_units_are_enabled_by_one_line_and_by_preset()
    {
        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl enable bluetooth.service couchbox-btd.socket couchbox-btd.service", postinst);
        var preset = Read("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        foreach (var unit in new[] { "bluetooth.service", "couchbox-btd.socket", "couchbox-btd.service" })
        {
            Assert.Contains("enable " + unit, preset);
        }
    }

    [Fact]
    public void The_reports_and_crash_excerpts_never_read_the_helper_socket_or_BlueZ_state()
    {
        foreach (var script in new[]
        {
            Read("image/mkosi.extra/usr/lib/couchbox/couchbox-diag"),
            Read("image/mkosi.extra/usr/lib/couchbox/couchbox-bootlog"),
        })
        {
            var code = Code(script);
            Assert.DoesNotContain("/var/lib/bluetooth", code);
            Assert.DoesNotContain("/run/couchbox-bt", code);
            Assert.DoesNotContain("bluetoothctl", code);
        }
    }
}
