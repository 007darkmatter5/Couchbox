using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.14: the image files for the boot-time update list refresh.</summary>
public class UpdateListImageTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static List<string> Lines(string text) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();

    private const string Units = "image/mkosi.extra/etc/systemd/system/";
    private const string Preset = "image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset";

    [Fact]
    public void The_list_unit_waits_for_the_network_but_can_never_hold_anything_up()
    {
        var lines = Lines(Read(Units + "couchbox-update-list.service"));
        Assert.Contains("Type=oneshot", lines);
        Assert.Contains("WantedBy=multi-user.target", lines);
        Assert.Contains("Wants=network-online.target", lines);
        Assert.Contains(lines, l => l.StartsWith("After=") && l.Contains("network-online.target") && l.Contains("systemd-networkd.service"));
        // Ordered after multi-user.target, so that target (and the boot) never waits for it.
        Assert.Contains(lines, l => l.StartsWith("After=") && l.Contains("multi-user.target"));
        Assert.DoesNotContain(lines, l => l.StartsWith("Before="));
        Assert.DoesNotContain(lines, l => l.StartsWith("Requires=") || l.StartsWith("RequiredBy=") || l.StartsWith("Requisite="));
        Assert.DoesNotContain(lines, l => l.Contains("boot-complete"));
        Assert.Contains("ExecStart=/usr/lib/couchbox/launcher/Couchbox.Launcher --updater refresh-list", lines);
        Assert.Contains("ExecStopPost=+/usr/lib/couchbox/launcher/Couchbox.Launcher --report-exit updater", lines);
    }

    [Fact]
    public void The_preset_and_postinst_enable_it()
    {
        Assert.Contains("enable couchbox-update-list.service", Lines(Read(Preset)));
        Assert.Contains("couchbox-update-list.service", Read("image/mkosi.postinst.chroot"));
    }

    [Fact]
    public void Only_the_list_unit_orders_itself_after_network_online_and_the_health_check_does_not()
    {
        var health = Lines(Read(Units + "couchbox-health.service"));
        Assert.DoesNotContain(health, l => l.Contains("network-online") || l.Contains("wait-online") || l.Contains("network.target"));
        Assert.Contains("ExecStart=/usr/lib/couchbox/launcher/Couchbox.Launcher --updater boot-check", health);

        foreach (var file in Directory.GetFiles(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/systemd/system"), "*.service"))
        {
            if (Path.GetFileName(file) == "couchbox-update-list.service")
            {
                continue;
            }

            var lines = Lines(File.ReadAllText(file));
            Assert.DoesNotContain(lines, l => (l.StartsWith("After=") || l.StartsWith("Wants=") || l.StartsWith("Requires=")) && l.Contains("network-online"));
        }
    }

    [Fact]
    public void The_network_wait_is_short_and_one_working_link_is_enough()
    {
        Assert.Contains("enable systemd-networkd-wait-online.service", Lines(Read(Preset)));
        var drop = Lines(Read(Units + "systemd-networkd-wait-online.service.d/couchbox.conf"));
        Assert.Contains(drop, l => l.StartsWith("ExecStart=") && l.Contains("--any") && l.Contains("--timeout="));
    }
}
