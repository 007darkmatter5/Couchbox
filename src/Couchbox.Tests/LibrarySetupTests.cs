using Couchbox.Games;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Games;
using Xunit;

namespace Couchbox.Tests;

public class LibrarySetupTests
{
    [Fact]
    public void A_share_and_guest_become_a_choice()
    {
        var setup = new LibrarySetup();
        setup.Load(["//unas/ROMs", "//nas/games"]);
        Assert.Equal("share:0", setup.FocusId);
        setup.Apply(NavCommand.Select);
        Assert.Equal("account", setup.Step);
        Assert.Equal("//unas/ROMs", setup.PathText);
        setup.Apply(NavCommand.Select);
        var choice = setup.TakeChoice();
        Assert.NotNull(choice);
        Assert.Equal("//unas/ROMs", choice.Unc);
        Assert.True(choice.Guest);
        Assert.Null(setup.TakeChoice());
    }

    [Fact]
    public void A_typed_path_asks_for_an_account()
    {
        var setup = new LibrarySetup();
        setup.Load([]);
        Assert.Equal("type-path", setup.FocusId);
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
        Assert.Contains("username=mark", File.ReadAllText(cred));
        Assert.Contains("password=secret-word", File.ReadAllText(cred));
        Assert.True(File.Exists(Path.Combine(root, "games.automount")));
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
    [InlineData("//unas/ROMs/extra", false)]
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
    public void Share_list_keeps_real_paths_only()
    {
        var path = Path.Combine(Path.GetTempPath(), "couchbox-shares-" + Guid.NewGuid().ToString("N"));
        File.WriteAllLines(path, ["//unas/ROMs", "not a share", "//unas/ROMs", "//nas/games"]);
        var found = ShareFinder.Read(path);
        Assert.Equal(["//unas/ROMs", "//nas/games"], found);
        Assert.Empty(ShareFinder.Read(null));
    }
}
