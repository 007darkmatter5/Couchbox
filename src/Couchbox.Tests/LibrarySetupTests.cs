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
    public void A_password_with_symbols_is_what_connect_sends()
    {
        var setup = new LibrarySetup();
        setup.ShowAccount();
        Assert.Equal("username", setup.FocusId);
        setup.Apply(NavCommand.Select);
        Assert.True(setup.KeyboardOpen);
        Assert.Equal("Username", setup.EntryLabel);
        Press(setup, "key:m");
        Press(setup, "key:shift");
        Press(setup, "key:a");
        Press(setup, "key:done");
        Assert.Equal("password", setup.FocusId);
        Assert.False(setup.KeyboardOpen);
        setup.Type("p");
        setup.Type("@");
        setup.Type("!");
        setup.Type(" ");
        setup.Type("$");
        Assert.Equal("Password", setup.EntryLabel);
        Assert.Equal("•••••", setup.EntryValue);
        setup.FinishField();
        Assert.True(setup.CanConnect);
        setup.Apply(NavCommand.Select);
        var sent = Assert.IsType<SubmitAccount>(setup.TakeAction());
        Assert.False(sent.Guest);
        Assert.Equal("mA", sent.User);
        Assert.Equal("p@! $", sent.Password);
    }

    [Fact]
    public void Connect_without_a_username_stays_on_the_account_screen()
    {
        var setup = new LibrarySetup();
        setup.ShowAccount();
        setup.Focus("connect");
        setup.Apply(NavCommand.Select);
        Assert.Null(setup.TakeAction());
        Assert.Equal("That share didn't open. Check the name and password.", setup.Error);
        setup.Focus("password");
        setup.Type("x");
        Assert.Null(setup.Error);
    }

    [Fact]
    public void A_domain_login_is_split_and_the_password_is_kept_verbatim()
    {
        var text = ShareMount.CredentialText(false, @"HOUSE\mark", "p@ss! $word");
        Assert.Equal("username=mark\npassword=p@ss! $word\ndomain=HOUSE\n", text);
        Assert.Equal("username = mark\npassword = p@ss! $word\ndomain = HOUSE\n", ShareDiscovery.AuthFile(@"HOUSE\mark", "p@ss! $word"));
        Assert.Equal(("mark", "unas.local"), ShareMount.SplitLogin("mark@unas.local"));
        var root = Path.Combine(Path.GetTempPath(), "couchbox-mount-" + Guid.NewGuid().ToString("N"));
        ShareMount.Write(root, Path.Combine(root, "games.cred"), "//unas/ROMs", false, @"HOUSE\mark", "p@ss! $word");
        var unit = File.ReadAllText(Path.Combine(root, "games.mount"));
        Assert.DoesNotContain("p@ss", unit);
        Assert.Contains("domain=HOUSE", File.ReadAllText(Path.Combine(root, "games.cred")));
    }

    [Fact]
    public void A_typed_path_asks_for_an_account()
    {
        var setup = new LibrarySetup();
        setup.ShowServers([]);
        setup.Focus("type-path");
        setup.Apply(NavCommand.Select);
        Assert.True(setup.KeyboardOpen);
        Assert.Contains(setup.Targets(), key => key.Id == "key:shift");
        Press(setup, "key:symbols");
        Press(setup, "key:/");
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
            // Root can still open a mode-000 file, so the launcher would replace it
            // instead of leaving the sibling. That is not the locked-file case.
            if (!CanReadLockedFile(cred))
            {
                ShareMount.Write(root, cred, "//unas/ROMs", true, null, null);
                Assert.Equal("username=guest\npassword=\n", File.ReadAllText(cred + ".next"));
            }
        }
        Assert.True(File.Exists(Path.Combine(root, "games.automount")));
        Assert.True(ShareMount.IsMounted("/srv/shares/games", "36 35 98:0 / /srv/shares/games rw - cifs //unas/ROMs ro\n"));
        Assert.False(ShareMount.IsMounted("/srv/shares/games", "36 35 98:0 / /var rw - ext4 /dev/vda4 rw\n"));
        Assert.Equal((true, true, false), ShareStatus.Read("guest\n"));
        Assert.Equal((true, false, true), ShareStatus.Read("user\n"));
        Assert.Equal((false, false, false), ShareStatus.Read("username=guest\npassword=secret\n"));
        Assert.DoesNotContain("secret", ShareStatus.Format(false));
    }

    private static bool CanReadLockedFile(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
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

    [Fact]
    public void A_path_can_use_capitals_and_the_share_symbols()
    {
        var setup = new LibrarySetup();
        setup.ShowServers([]);
        setup.Focus("type-path");
        setup.Apply(NavCommand.Select);
        Assert.Contains(setup.Targets(), key => key.Id == "key:shift");
        Press(setup, "key:symbols");
        var symbols = setup.Targets();
        foreach (var ch in FieldKeyboard.SymbolCharacters + " 0123456789")
        {
            var id = ch == ' ' ? "key:space" : "key:" + ch;
            Assert.Contains(symbols, key => key.Id == id);
        }

        foreach (var ch in FieldKeyboard.SymbolCharacters)
        {
            Assert.True(setup.Type(ch.ToString()), ch.ToString());
        }

        setup.Type(" ");
        Press(setup, "key:symbols");
        Press(setup, "key:shift");
        Press(setup, "key:s");
        Assert.Equal(FieldKeyboard.SymbolCharacters + " S", setup.PathText);
        setup.FinishField();
        setup.Focus("password");
        setup.Apply(NavCommand.Select);
        Assert.Contains(setup.Targets(), key => key.Id == "key:shift");
        Assert.Contains(setup.Targets(), key => key.Id == "key:symbols");
        Assert.Contains(setup.Targets(), key => key.Id == "key:space");
    }

    private static void Press(LibrarySetup setup, string id)
    {
        setup.Focus(id);
        setup.Apply(NavCommand.Select);
    }
}
