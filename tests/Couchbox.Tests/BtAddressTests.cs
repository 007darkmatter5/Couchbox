using Couchbox.Launcher.Bluetooth;
using Couchbox.Launcher.Share;
using Xunit;

namespace Couchbox.Tests;

public class BtAddressTests
{
    [Theory]
    [InlineData("device aa:bb:cc:dd:ee:ff paired", "device [address] paired")]
    [InlineData("device AA:BB:CC:DD:EE:FF paired", "device [address] paired")]
    [InlineData("device Aa:bB:cC:dD:eE:fF paired", "device [address] paired")]
    [InlineData("AA-BB-CC-DD-EE-FF", "[address]")]
    [InlineData("/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF", "/org/bluez/hci0/dev_[address]")]
    [InlineData("/org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF/fd3", "/org/bluez/hci0/dev_[address]/fd3")]
    [InlineData("/org/bluez/hci0/dev_aa_bb_cc_dd_ee_ff/player0", "/org/bluez/hci0/dev_[address]/player0")]
    [InlineData("(aa:bb:cc:dd:ee:ff)", "([address])")]
    [InlineData("a aa:bb:cc:dd:ee:ff b 11:22:33:44:55:66 c", "a [address] b [address] c")]
    [InlineData("aa:bb:cc:dd:ee:ff,11:22:33:44:55:66", "[address],[address]")]
    [InlineData("nothing to see", "nothing to see")]
    [InlineData("time 12:34:56 and 0.6.14", "time 12:34:56 and 0.6.14")]
    [InlineData("too short aa:bb:cc:dd:ee", "too short aa:bb:cc:dd:ee")]
    [InlineData("longer aa:bb:cc:dd:ee:ff:00", "longer [address]:00")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Addresses_are_scrubbed(string? text, string expected)
    {
        Assert.Equal(expected, BtAddress.Scrub(text));
    }

    [Fact]
    public void A_replacement_can_be_chosen()
    {
        Assert.Equal("x  y", BtAddress.Scrub("x aa:bb:cc:dd:ee:ff y", string.Empty));
    }

    [Theory]
    [InlineData("aa:bb:cc:dd:ee:ff", true)]
    [InlineData("AA-BB-CC-DD-EE-FF", true)]
    [InlineData("dev_AA_BB_CC_DD_EE_FF", true)]
    [InlineData(" aa:bb:cc:dd:ee:ff ", true)]
    [InlineData("Xbox Wireless Controller", false)]
    [InlineData("Controller aa:bb:cc:dd:ee:ff", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_whole_address_is_recognised(string? text, bool expected)
    {
        Assert.Equal(expected, BtAddress.IsAddress(text));
    }

    [Fact]
    public void Contains_finds_an_address_in_the_middle_of_text()
    {
        Assert.True(BtAddress.Contains("hello aa:bb:cc:dd:ee:ff there"));
        Assert.False(BtAddress.Contains("hello there"));
    }

    // ---- The existing crash-excerpt scrubber now strips them too ------------------------------------------

    [Fact]
    public void Crash_excerpts_hide_every_form_of_Bluetooth_address()
    {
        var text = string.Join('\n',
            "bluetoothd: connected aa:bb:cc:dd:ee:ff",
            "bluetoothd: removed AA-BB-CC-DD-EE-FF",
            "dbus path /org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF/sep1 gone",
            "after");
        var cleaned = ExcerptStripper.Strip(text);
        Assert.DoesNotMatch("(?i)[0-9a-f]{2}[:_-][0-9a-f]{2}[:_-][0-9a-f]{2}[:_-][0-9a-f]{2}[:_-][0-9a-f]{2}[:_-][0-9a-f]{2}", cleaned);
        Assert.Equal(
            "bluetoothd: connected [address]\nbluetoothd: removed [address]\ndbus path /org/bluez/hci0/dev_[address]/sep1 gone\nafter",
            cleaned);
    }

    [Fact]
    public void The_boot_log_scrubber_hides_them_too()
    {
        var script = File.ReadAllText(Path.Combine(RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/couchbox-bootlog"));
        Assert.Contains("[:_-]", script);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "image")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException();
    }

    // ---- Friendly names -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("Xbox Wireless Controller", BtKind.Controller, "Xbox Wireless Controller")]
    [InlineData("  Xbox   Wireless  Controller ", BtKind.Controller, "Xbox Wireless Controller")]
    [InlineData("aa:bb:cc:dd:ee:ff", BtKind.Controller, "Controller")]
    [InlineData("AA-BB-CC-DD-EE-FF", BtKind.Headphones, "Headphones")]
    [InlineData("dev_AA_BB_CC_DD_EE_FF", BtKind.Speaker, "Speaker")]
    [InlineData("", BtKind.Keyboard, "Keyboard")]
    [InlineData(null, BtKind.Mouse, "Mouse")]
    [InlineData("   ", BtKind.Remote, "Remote")]
    [InlineData("aa:bb:cc:dd:ee:ff", BtKind.Other, "Bluetooth device")]
    [InlineData("Pad (aa:bb:cc:dd:ee:ff)", BtKind.Controller, "Pad")]
    [InlineData("Pad\u0007 One", BtKind.Controller, "Pad One")]
    public void Friendly_names_never_show_an_address(string? name, BtKind kind, string expected)
    {
        Assert.Equal(expected, BtNames.Friendly(name, kind));
    }

    [Fact]
    public void A_very_long_name_is_cut()
    {
        var friendly = BtNames.Friendly(new string('x', 200), BtKind.Other);
        Assert.Equal(BtNames.MaxLength, friendly.Length);
    }

    [Fact]
    public void Every_kind_has_plain_words()
    {
        foreach (var kind in Enum.GetValues<BtKind>())
        {
            Assert.NotEmpty(BtNames.Generic(kind));
            Assert.NotEmpty(BtNames.KindWord(kind));
            Assert.False(BtAddress.Contains(BtNames.Generic(kind)));
        }

        Assert.Equal("other device", BtNames.KindWord(BtKind.Other));
        Assert.Equal("controller", BtNames.KindWord(BtKind.Controller));
    }
}
