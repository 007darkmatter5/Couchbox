using System.Text.Json;
using Couchbox.Launcher.Network;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Web settings (0.6.8), image side: the firewall, port 80 for the couch user, mDNS, off by default.</summary>
public class WebImageTests
{
    private const string Units = "image/mkosi.extra/etc/systemd/system/";
    private const string Ruleset = "image/mkosi.extra/usr/lib/couchbox/websettings/web-firewall.nft";

    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static string[] Lines(string relative) =>
        Read(relative).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToArray();

    [Fact]
    public void The_image_has_nftables_and_names_the_version()
    {
        var conf = Read("image/mkosi.conf");
        Assert.Matches(@"(?m)^\s+nftables\s*$", conf);
        Assert.Contains("ImageVersion=0.6.27", conf);
    }

    [Fact]
    public void The_ruleset_owns_one_table_and_never_flushes_the_ruleset()
    {
        var all = Read(Ruleset);
        var code = string.Join('\n', Lines(Ruleset));
        Assert.DoesNotContain("flush ruleset", code);
        Assert.DoesNotContain("flush", code);
        Assert.Contains("table inet couchbox_web", code);
        Assert.Contains("delete table inet couchbox_web", code);
        // Every table mentioned is ours.
        foreach (var line in Lines(Ruleset).Where(l => l.StartsWith("table ") || l.StartsWith("delete table")))
        {
            Assert.Contains("inet couchbox_web", line);
        }

        Assert.Contains("hook input", code);
        Assert.StartsWith("#!/usr/sbin/nft -f", all);
    }

    [Fact]
    public void The_ruleset_lets_loopback_and_the_private_ranges_reach_port_80_and_resets_everyone_else()
    {
        var lines = Lines(Ruleset);
        var v4 = lines.Single(l => l.StartsWith("iifname != \"tailscale0\" tcp dport 80 ip saddr"));
        foreach (var range in new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" })
        {
            Assert.Contains(range, v4);
        }

        Assert.EndsWith("accept", v4);
        var v6 = lines.Single(l => l.StartsWith("iifname != \"tailscale0\" tcp dport 80 ip6 saddr"));
        foreach (var range in new[] { "::1", "fc00::/7", "fe80::/10" })
        {
            Assert.Contains(range, v6);
        }

        Assert.EndsWith("accept", v6);
        // The reset comes last, after both accepts, and is a reset (not a drop).
        var reject = Array.IndexOf(lines, "tcp dport 80 reject with tcp reset");
        Assert.True(reject > Array.IndexOf(lines, v4) && reject > Array.IndexOf(lines, v6));
        Assert.DoesNotContain(lines, l => l.Contains("drop"));
        Assert.DoesNotContain(lines, l => l.Contains("dport") && !l.Contains("dport 80"));
    }

    [Fact]
    public void The_firewall_unit_is_a_oneshot_before_the_launcher_that_cannot_block_boot_and_is_enabled()
    {
        var unit = Lines(Units + "couchbox-web-firewall.service");
        Assert.Contains("Type=oneshot", unit);
        Assert.Contains("RemainAfterExit=yes", unit);
        Assert.Contains("Before=couchbox-launcher.service", unit);
        Assert.Contains("WantedBy=multi-user.target", unit);
        var exec = Assert.Single(unit, l => l.StartsWith("ExecStart="));
        Assert.StartsWith("ExecStart=-/usr/sbin/nft -f /usr/lib/couchbox/websettings/web-firewall.nft", exec);
        Assert.DoesNotContain(unit, l => l.StartsWith("Requires=") || l.StartsWith("RequiredBy="));

        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl enable couchbox-web-firewall.service", postinst);
    }

    [Fact]
    public void Debians_own_nftables_service_is_never_enabled()
    {
        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.DoesNotContain("enable nftables", postinst);
        Assert.Contains("systemctl mask nftables.service", postinst);
        Assert.DoesNotContain("systemctl disable nftables.service", postinst);
        var preset = Lines("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        Assert.Contains("disable nftables.service", preset);
        Assert.Contains("enable couchbox-web-firewall.service", preset);
        Assert.False(File.Exists(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/systemd/system/multi-user.target.wants/nftables.service")));
        Assert.False(File.Exists(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/nftables.conf")));
    }

    [Fact]
    public void The_launcher_can_open_port_80_as_the_couch_user_and_still_listens_on_the_tv_address()
    {
        var unit = Lines(Units + "couchbox-launcher.service");
        Assert.Contains("User=couch", unit);
        Assert.Contains("Group=couch", unit);
        Assert.Contains("AmbientCapabilities=CAP_NET_BIND_SERVICE", unit);
        Assert.Contains("Environment=ASPNETCORE_URLS=http://127.0.0.1:8080", unit);
        Assert.DoesNotContain(unit, l => l.StartsWith("CapabilityBoundingSet"));
        Assert.DoesNotContain(unit, l => l == "User=root");
    }

    [Fact]
    public void Resolved_answers_multicast_dns_and_both_shipped_network_files_turn_it_on()
    {
        Assert.Contains("MulticastDNS=yes", Lines("image/mkosi.extra/etc/systemd/resolved.conf.d/couchbox-mdns.conf"));
        Assert.Contains("[Resolve]", Lines("image/mkosi.extra/etc/systemd/resolved.conf.d/couchbox-mdns.conf"));
        foreach (var file in new[] { "20-wired.network", "25-wireless.network" })
        {
            var text = Read("image/mkosi.extra/etc/systemd/network/" + file);
            var network = text[text.IndexOf("[Network]", StringComparison.Ordinal)..];
            network = network[..(network.IndexOf("\n[", 1, StringComparison.Ordinal) is var i and > 0 ? i : network.Length)];
            Assert.Contains("MulticastDNS=yes", network);
            // Nothing about waiting for the network changed.
            Assert.DoesNotContain("wait-online", text);
            Assert.Contains("DHCP=yes", network);
            Assert.Contains("IPv6AcceptRA=yes", network);
        }

        Assert.Contains("systemd-resolved", Read("image/mkosi.conf"));
    }

    [Fact]
    public void A_manual_ip_file_written_by_the_network_helper_has_it_too()
    {
        var text = NetworkdFile.Generate("eth0", new ConnectionConfig(ConnectionMode.Manual, "192.168.1.10", 24, "192.168.1.1", ["1.1.1.1"]))!;
        var lines = text.Split('\n');
        var network = Array.IndexOf(lines, "[Network]");
        Assert.True(network >= 0);
        Assert.Contains("MulticastDNS=yes", lines[(network + 1)..]);
        Assert.Contains("DHCP=no", lines);
    }

    [Fact]
    public void The_on_off_choice_lives_on_the_data_partition_and_is_off_by_default()
    {
        var tmp = Lines("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        Assert.Contains("d /var/lib/couchbox/websettings 0700 couch couch -", tmp);
        Assert.Contains("Z /var/lib/couchbox/websettings - couch couch -", tmp);
        Assert.Equal("/var/lib/couchbox/websettings/state", new Couchbox.Launcher.Web.WebSettingsPaths().StateFile);
        // Nothing ships a saved "on": the state file is not in the image.
        Assert.False(File.Exists(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/var/lib/couchbox/websettings/state")));
    }

    [Fact]
    public void The_kiosk_still_allows_only_the_tv_address_and_not_couchbox_local_or_port_80()
    {
        var policy = JsonDocument.Parse(Read("image/mkosi.extra/etc/chromium/policies/managed/couchbox.json")).RootElement;
        var allow = policy.GetProperty("URLAllowlist").EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(
            new[]
            {
                "http://127.0.0.1:8080/", "http://localhost:8080/",
                "ws://127.0.0.1:8080/", "ws://localhost:8080/",
                "file:///usr/lib/couchbox/splash/",
            }.Order(),
            allow.Order());
        foreach (var entry in allow)
        {
            Assert.DoesNotContain("couchbox.local", entry);
            Assert.DoesNotContain(":80/", entry.Replace(":8080/", ""));
        }

        Assert.Contains("*", policy.GetProperty("URLBlocklist").EnumerateArray().Select(x => x.GetString()));
    }

    [Fact]
    public void The_readme_has_a_web_settings_section()
    {
        var readme = Read("README.md");
        Assert.Contains("## Web settings (0.6.8)", readme);
        Assert.Contains("http://couchbox.local", readme);
    }
}
