using Couchbox.Launcher.Network;
using Xunit;

namespace Couchbox.Tests;

public class Ipv4Tests
{
    [Theory]
    [InlineData("255.255.255.0", 24)]
    [InlineData("255.255.0.0", 16)]
    [InlineData("255.0.0.0", 8)]
    [InlineData("255.255.255.252", 30)]
    [InlineData("255.255.254.0", 23)]
    public void Mask_and_prefix_round_trip(string mask, int prefix)
    {
        Assert.True(Ipv4.TryMaskToPrefix(mask, out var p));
        Assert.Equal(prefix, p);
        Assert.Equal(mask, Ipv4.PrefixToMask(prefix));
    }

    [Theory]
    [InlineData("255.0.255.0")]
    [InlineData("255.255.255.255")]
    [InlineData("0.0.0.0")]
    [InlineData("255.255.255")]
    [InlineData("255.255.255.256")]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("192.168.1.1/24")]
    [InlineData("128.0.0.0")]
    public void Bad_masks_are_refused(string mask) => Assert.False(Ipv4.TryMaskToPrefix(mask, out _));

    [Theory]
    [InlineData("1.2.3.4", true)]
    [InlineData("192.168.001.1", false)]
    [InlineData("192.168.1", false)]
    [InlineData("192.168.1.1.1", false)]
    [InlineData("192.168.1.-1", false)]
    [InlineData(" 192.168.1.1", false)]
    [InlineData("1e2.1.1.1", false)]
    [InlineData(null, false)]
    public void Parsing(string? text, bool ok) => Assert.Equal(ok, Ipv4.TryParse(text, out _));
}

public class ManualValidatorTests
{
    private static ManualFields Good() => new("192.168.1.50", "255.255.255.0", "192.168.1.1", "1.1.1.1", "8.8.8.8");

    [Fact]
    public void Good_settings_become_a_config()
    {
        var r = ManualValidator.Validate(Good());

        Assert.True(r.Ok);
        Assert.Equal(ConnectionMode.Manual, r.Config!.Mode);
        Assert.Equal(24, r.Config.Prefix);
        Assert.Equal(new[] { "1.1.1.1", "8.8.8.8" }, r.Config.Dns);
    }

    [Fact]
    public void Second_dns_is_optional_and_duplicates_collapse()
    {
        Assert.Equal(new[] { "1.1.1.1" }, ManualValidator.Validate(Good() with { Dns2 = "" }).Config!.Dns);
        Assert.Equal(new[] { "1.1.1.1" }, ManualValidator.Validate(Good() with { Dns2 = "1.1.1.1" }).Config!.Dns);
    }

    [Theory]
    [InlineData("address", "")]
    [InlineData("address", "300.1.1.1")]
    [InlineData("address", "192.168.1.0")]
    [InlineData("address", "192.168.1.255")]
    [InlineData("address", "127.0.0.1")]
    [InlineData("address", "224.0.0.1")]
    [InlineData("mask", "")]
    [InlineData("mask", "255.0.255.0")]
    [InlineData("gateway", "")]
    [InlineData("gateway", "192.168.2.1")]
    [InlineData("gateway", "192.168.1.50")]
    [InlineData("gateway", "192.168.1.255")]
    [InlineData("dns1", "")]
    [InlineData("dns1", "dns.example")]
    [InlineData("dns2", "1.1.1")]
    public void Each_problem_is_reported_on_its_own_field(string field, string value)
    {
        var f = field switch
        {
            "address" => Good() with { Address = value },
            "mask" => Good() with { Mask = value },
            "gateway" => Good() with { Gateway = value },
            "dns1" => Good() with { Dns1 = value },
            _ => Good() with { Dns2 = value },
        };

        var r = ManualValidator.Validate(f);

        Assert.False(r.Ok);
        Assert.True(r.Errors.ContainsKey(field), string.Join(",", r.Errors.Keys));
        Assert.DoesNotContain("DHCP", r.Errors[field]);
    }

    [Fact]
    public void A_mask_that_moves_the_gateway_off_the_network_is_caught()
    {
        var r = ManualValidator.Validate(Good() with { Mask = "255.255.255.128", Gateway = "192.168.1.200" });

        Assert.Equal("The gateway has to be on the same network as the IP address.", r.Errors["gateway"]);
    }
}

public class NetworkdFileTests
{
    [Fact]
    public void Manual_connection_file()
    {
        var text = NetworkdFile.Generate(
            "eth0",
            new ConnectionConfig(ConnectionMode.Manual, "192.168.1.50", 24, "192.168.1.1", ["1.1.1.1", "8.8.8.8"]));

        Assert.Contains("[Match]\nName=eth0\n", text);
        Assert.Contains("DHCP=no\n", text);
        Assert.Contains("Address=192.168.1.50/24\n", text);
        Assert.Contains("Gateway=192.168.1.1\n", text);
        Assert.Contains("DNS=1.1.1.1\nDNS=8.8.8.8\n", text);
    }

    [Fact]
    public void Automatic_has_no_file_and_bad_names_are_refused()
    {
        Assert.Null(NetworkdFile.Generate("eth0", ConnectionConfig.Automatic));
        Assert.Throws<ArgumentException>(() => NetworkdFile.Generate("eth0\nDHCP=yes", ConnectionConfig.Automatic));
        Assert.False(NetworkdFile.ValidInterfaceName("../x"));
        Assert.False(NetworkdFile.ValidInterfaceName("averyveryverylongname"));
        Assert.True(NetworkdFile.ValidInterfaceName("enp1s0"));
    }
}

public class SignalTests
{
    [Theory]
    [InlineData(-3000, 4)]
    [InlineData(-5500, 4)]
    [InlineData(-6000, 3)]
    [InlineData(-7000, 2)]
    [InlineData(-8500, 1)]
    public void Bars(int hundredths, int bars) => Assert.Equal(bars, SignalBars.FromIwd(hundredths));

    [Fact]
    public void Labels_and_glyphs()
    {
        Assert.Equal("Strong", SignalBars.Label(4));
        Assert.Equal("Weak", SignalBars.Label(1));
        Assert.Equal(4, SignalBars.Glyphs(2).Length);
    }
}

public class RevertPolicyTests
{
    [Fact]
    public void Confirm_keeps_at_any_time()
    {
        Assert.Equal(RevertDecision.Keep, RevertPolicy.Decide(true, TimeSpan.FromSeconds(1)));
        Assert.Equal(RevertDecision.Keep, RevertPolicy.Decide(true, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void Waits_for_the_whole_window()
    {
        Assert.Equal(RevertDecision.Wait, RevertPolicy.Decide(false, TimeSpan.FromSeconds(59)));
    }

    [Fact]
    public void Unconfirmed_after_the_window_always_reverts()
    {
        Assert.Equal(RevertDecision.Revert, RevertPolicy.Decide(false, RevertPolicy.Window));
        Assert.Equal(RevertDecision.Revert, RevertPolicy.Decide(false, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void Seconds_left_counts_down_to_zero()
    {
        Assert.Equal(60, RevertPolicy.SecondsLeft(TimeSpan.Zero));
        Assert.Equal(1, RevertPolicy.SecondsLeft(TimeSpan.FromSeconds(59.2)));
        Assert.Equal(0, RevertPolicy.SecondsLeft(TimeSpan.FromSeconds(90)));
    }
}

public class SystemParserTests
{
    public const string AddrJson = """
    [{"ifindex":1,"ifname":"lo","flags":["LOOPBACK","UP","LOWER_UP"],"link_type":"loopback","addr_info":[{"family":"inet","local":"127.0.0.1","prefixlen":8}]},
     {"ifindex":2,"ifname":"eth0","flags":["BROADCAST","MULTICAST","UP","LOWER_UP"],"link_type":"ether","addr_info":[{"family":"inet","local":"192.168.1.42","prefixlen":24},{"family":"inet6","local":"fe80::1","prefixlen":64}]},
     {"ifindex":3,"ifname":"docker0","flags":["BROADCAST","UP"],"link_type":"ether","linkinfo":{"info_kind":"bridge"},"addr_info":[]},
     {"ifindex":4,"ifname":"wlan0","flags":["BROADCAST","MULTICAST","UP"],"link_type":"ether","addr_info":[]}]
    """;

    public const string IwdJson = """
    {"type":"a{oa{sa{sv}}}","data":[{
      "/net/connman/iwd/0/3":{"net.connman.iwd.Device":{"Name":{"type":"s","data":"wlan0"},"Powered":{"type":"b","data":true}},
        "net.connman.iwd.Station":{"State":{"type":"s","data":"connected"},"ConnectedNetwork":{"type":"o","data":"/net/connman/iwd/0/3/486f6d65_psk"},"Scanning":{"type":"b","data":false}}},
      "/net/connman/iwd/0/3/486f6d65_psk":{"net.connman.iwd.Network":{"Name":{"type":"s","data":"Home"},"Type":{"type":"s","data":"psk"},"Device":{"type":"o","data":"/net/connman/iwd/0/3"},"Connected":{"type":"b","data":true},"KnownNetwork":{"type":"o","data":"/net/connman/iwd/486f6d65_psk"}}},
      "/net/connman/iwd/0/3/436166652_psk":{"net.connman.iwd.Network":{"Name":{"type":"s","data":"Cafe"},"Type":{"type":"s","data":"psk"},"Device":{"type":"o","data":"/net/connman/iwd/0/3"},"Connected":{"type":"b","data":false}}},
      "/net/connman/iwd/486f6d65_psk":{"net.connman.iwd.KnownNetwork":{"Name":{"type":"s","data":"Home"},"Type":{"type":"s","data":"psk"}}}
    }]}
    """;

    [Fact]
    public void Links_are_read_with_carrier_kind_and_ipv4_only()
    {
        var links = SystemParsers.ParseLinks(AddrJson);

        Assert.Equal(4, links.Count);
        var eth = links.Single(l => l.Name == "eth0");
        Assert.True(eth.Carrier);
        Assert.Null(eth.Kind);
        Assert.Equal(new[] { ("192.168.1.42", 24) }, eth.V4);
        Assert.Equal("bridge", links.Single(l => l.Name == "docker0").Kind);
        Assert.False(links.Single(l => l.Name == "wlan0").Carrier);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[1,2,3]")]
    [InlineData("[{\"ifname\":5}]")]
    public void Junk_gives_empty_results(string junk)
    {
        Assert.Empty(SystemParsers.ParseLinks(junk));
        Assert.Empty(SystemParsers.ParseDefaultGateways(junk));
        Assert.Empty(SystemParsers.ParseOrderedNetworks(junk));
        Assert.Empty(SystemParsers.ParseIwdObjects(junk).Stations);
    }

    [Fact]
    public void Default_gateway_with_the_lowest_metric_wins()
    {
        var gw = SystemParsers.ParseDefaultGateways(
            """[{"dst":"default","gateway":"10.0.0.1","dev":"wlan0","metric":600},{"dst":"default","gateway":"192.168.1.1","dev":"eth0","metric":100},{"dst":"default","gateway":"192.168.1.254","dev":"eth0","metric":200}]""");

        Assert.Equal("192.168.1.1", gw["eth0"]);
        Assert.Equal("10.0.0.1", gw["wlan0"]);
    }

    [Fact]
    public void Resolvectl_dns_lines()
    {
        var dns = SystemParsers.ParseResolvectlDns(
            "Global: 9.9.9.9\nLink 2 (eth0): 192.168.1.1 1.1.1.1\nLink 4 (wlan0): fe80::1%4\nLink 5 (usb0):\n");

        Assert.Equal(new[] { "192.168.1.1", "1.1.1.1" }, dns["eth0"]);
        Assert.Equal(new[] { "fe80::1" }, dns["wlan0"]);
        Assert.Empty(dns["usb0"]);
        Assert.False(dns.ContainsKey("Global"));
    }

    [Fact]
    public void Iwd_objects()
    {
        var iwd = SystemParsers.ParseIwdObjects(IwdJson);

        var station = Assert.Single(iwd.Stations);
        Assert.Equal("wlan0", station.DeviceName);
        Assert.Equal("connected", station.State);
        Assert.Equal(2, iwd.Networks.Count);
        Assert.True(iwd.Networks.Single(n => n.Name == "Home").Connected);
        Assert.Null(iwd.Networks.Single(n => n.Name == "Cafe").KnownPath);
        Assert.Equal("Home", Assert.Single(iwd.Known).Name);
    }

    [Fact]
    public void Ordered_networks_and_simple_values()
    {
        var ordered = SystemParsers.ParseOrderedNetworks(
            """{"type":"a(on)","data":[[["/a",-4500],["/b",-7200]]]}""");

        Assert.Equal(new[] { ("/a", -4500), ("/b", -7200) }, ordered);
        Assert.Equal("false", SystemParsers.ParseSimpleValue("""{"type":"b","data":false}"""));
        Assert.Equal("connected", SystemParsers.ParseSimpleValue("""{"type":"s","data":"connected"}"""));
        Assert.Null(SystemParsers.ParseSimpleValue("oops"));
    }

    [Theory]
    [InlineData("psk", "Call failed: Operation failed", NetCodes.WrongPassword)]
    [InlineData("psk", "Call failed: Operation timed out", NetCodes.CouldNotConnect)]
    [InlineData("open", "Call failed: Operation failed", NetCodes.CouldNotConnect)]
    [InlineData("psk", "Call failed: Operation aborted", NetCodes.CouldNotConnect)]
    [InlineData("psk", "", NetCodes.CouldNotConnect)]
    public void Connect_failures_are_classified(string type, string error, string code) =>
        Assert.Equal(code, SystemParsers.ClassifyConnectFailure(type, error));
}

public class IwdProfileTests
{
    [Theory]
    [InlineData("Home Wi-Fi_2", ".psk", "Home Wi-Fi_2.psk")]
    [InlineData("Café", ".psk", "=436166c3a9.psk")]
    [InlineData("a/b", ".open", "=612f62.open")]
    public void File_names_follow_iwd(string ssid, string ext, string expected) =>
        Assert.Equal(expected, IwdProfile.FileName(ssid, ext));

    [Fact]
    public void Password_and_ssid_rules()
    {
        Assert.False(IwdProfile.ValidPassword("short"));
        Assert.True(IwdProfile.ValidPassword("12345678"));
        Assert.False(IwdProfile.ValidPassword(new string('a', 64)));
        Assert.False(IwdProfile.ValidPassword("tab\there1"));
        Assert.False(IwdProfile.ValidPassword("line\nbreak12"));
        Assert.False(IwdProfile.ValidSsid(""));
        Assert.False(IwdProfile.ValidSsid(new string('x', 33)));
        Assert.False(IwdProfile.ValidSsid("bad\nname"));
        Assert.True(IwdProfile.ValidSsid("Home"));
    }
}
