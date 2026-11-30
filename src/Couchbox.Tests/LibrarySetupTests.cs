using Couchbox.Games;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Games;
using Xunit;

namespace Couchbox.Tests;

public class LibrarySetupTests
{
    [Fact]
    public void A_server_share_and_guest_become_a_choice()
    {
        var setup = new LibrarySetup();
        setup.ShowServers([new DiscoveredServer("UNAS", "unas.local")]);
        Assert.Equal("server:0", setup.FocusId);
        setup.Apply(NavCommand.Select);
        Assert.IsType<OpenServer>(setup.TakeAction());
        setup.RememberGuest();
        setup.ShowShares(["ROMs"]);
        setup.Apply(NavCommand.Select);
        Assert.IsType<OpenShare>(setup.TakeAction());
        setup.ShowFolders([]);
        setup.Apply(NavCommand.Select);
        var choice = setup.TakeChoice();
        Assert.NotNull(choice);
        Assert.Equal("//unas.local/ROMs", choice.Unc);
        Assert.True(choice.Guest);
    }

    [Fact]
    public void A_typed_path_asks_for_an_account()
    {
        var setup = new LibrarySetup();
        setup.ShowServers([]);
        setup.Focus("type-path");
        setup.Apply(NavCommand.Select);
        Assert.True(setup.KeyboardOpen);
        setup.Apply(NavCommand.Select);
        Assert.StartsWith("/", setup.PathText);
        setup.Focus("key:done");
        setup.Apply(NavCommand.Select);
        Assert.Equal("account", setup.Step);
        Assert.False(setup.KeyboardOpen);
    }

    [Fact]
    public void Mount_unit_names_the_share_and_not_the_password()
    {
        var root = Path.Combine(Path.GetTempPath(), "couchbox-mount-" + Guid.NewGuid().ToString("N"));
        var cred = Path.Combine(root, "games.cred");
        ShareMount.Write(root, cred, "//unas/ROMs", false, "mark", "secret-word");
        var unit = File.ReadAllText(Path.Combine(root, "games.mount"));
        Assert.Contains("What=//unas/ROMs", unit);
        Assert.Contains("Where=/srv/shares/games", unit);
        Assert.Contains("credentials=" + cred, unit);
        Assert.DoesNotContain("secret-word", unit);
        var saved = File.ReadAllText(cred);
        Assert.Contains("username=mark", saved);
        Assert.Contains("password=secret-word", saved);
        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(cred, UnixFileMode.None);
            ShareMount.Write(root, cred, "//unas/ROMs", true, null, null);
            Assert.Equal("username=guest\npassword=\n", File.ReadAllText(cred + ".next"));
        }
        Assert.True(File.Exists(Path.Combine(root, "games.automount")));
        Assert.True(ShareMount.IsMounted("/srv/shares/games", "36 35 98:0 / /srv/shares/games rw - cifs //unas/ROMs ro\n"));
        Assert.False(ShareMount.IsMounted("/srv/shares/games", "36 35 98:0 / /var rw - ext4 /dev/vda4 rw\n"));
        Assert.Equal((true, true, false), ShareStatus.Read("guest\n"));
        Assert.Equal((true, false, true), ShareStatus.Read("user\n"));
        Assert.Equal((false, false, false), ShareStatus.Read("username=guest\npassword=secret\n"));
        Assert.DoesNotContain("secret", ShareStatus.Format(false));
    }

    [Fact]
    public void Guest_mount_does_not_point_at_a_password_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "couchbox-mount-" + Guid.NewGuid().ToString("N"));
        ShareMount.Write(root, Path.Combine(root, "games.cred"), "//unas/ROMs", true, null, null);
        var unit = File.ReadAllText(Path.Combine(root, "games.mount"));
        Assert.Contains("guest,", unit);
        Assert.DoesNotContain("credentials=", unit);
        Assert.DoesNotContain("secret", unit);
    }

    [Theory]
    [InlineData("//unas/ROMs", true)]
    [InlineData(@"\\unas\ROMs", true)]
    [InlineData("//unas/ROMs/extra", true)]
    [InlineData("//unas", false)]
    [InlineData("/srv/roms", false)]
    [InlineData("//unas/../etc", false)]
    public void Unc_is_host_and_share_only(string path, bool ok) =>
        Assert.Equal(ok, ShareMount.IsUnc(path));

    [Fact]
    public void Pin_round_trip_keeps_only_the_hash()
    {
        var path = Path.Combine(Path.GetTempPath(), "couchbox-pin-" + Guid.NewGuid().ToString("N"));
        var store = new PinStore(path);
        Assert.False(store.Exists);
        store.Set("1111");
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("1111", text);
        Assert.True(store.Check("1111"));
        Assert.False(store.Check("2222"));
        Assert.False(store.Check("11"));
    }

    [Fact]
    public void Avahi_and_netbios_lines_become_servers()
    {
        var avahi = ShareDiscovery.ParseAvahi("=;eth0;IPv4;UNAS\\032Pro;_smb._tcp;local;unas.local;192.168.1.20;445;\n");
        Assert.Equal("UNAS Pro", avahi[0].Name);
        Assert.Equal("192.168.1.20", avahi[0].Host);
        var bios = ShareDiscovery.ParseNetBios("192.168.1.21 COUCHBOX<20>\n192.168.1.21 COUCHBOX<00>\n");
        Assert.Equal("COUCHBOX", bios[0].Name);
        Assert.Equal("192.168.1.21", bios[0].Host);
    }

    [Fact]
    public void A_refused_listing_asks_for_credentials_and_a_disk_is_kept()
    {
        var refused = ShareDiscovery.ParseListing("session setup failed: NT_STATUS_ACCESS_DENIED", 1);
        Assert.True(refused.NeedsCredentials);
        var listed = ShareDiscovery.ParseListing("Disk|ROMs|Games\nIPC|IPC$|IPC\n", 0);
        Assert.Equal(["ROMs"], listed.Names);
        var folders = ShareDiscovery.ParseFolders("  snes                                D        0  Mon Nov 30\n  readme.txt                          N       12  Mon Nov 30\n");
        Assert.Equal(["snes"], folders);
    }
}
