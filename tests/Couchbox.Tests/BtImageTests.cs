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
            foreach (var audio in new[] { "pipewire", "pulseaudio", "wireplumber", "bluez-alsa", "libspa" })
            {
                Assert.DoesNotContain(audio, packages);
            }
        }
    }

    [Fact]
    public void BlueZ_never_times_pairing_by_itself_and_never_re_pairs_silently()
    {
        var main = Code(Read("image/mkosi.extra/etc/bluetooth/main.conf"));
        Assert.Contains("DiscoverableTimeout = 0", main);
        Assert.Contains("PairableTimeout = 0", main);
        Assert.Contains("JustWorksRepairing = never", main);
        Assert.Contains("Name = Couchbox", main);
        Assert.Contains("[Policy]", main);
        Assert.Contains("AutoEnable = true", main);
        Assert.Contains("ReconnectAttempts = 7", main);
        Assert.Contains("ReconnectIntervals = 1,2,4,8,16,32,64", main);

        // Never discoverable or pairable by default.
        Assert.DoesNotContain("Discoverable = true", main);
        Assert.DoesNotContain("Pairable = true", main);
        Assert.DoesNotContain("AlwaysPairable", main);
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
