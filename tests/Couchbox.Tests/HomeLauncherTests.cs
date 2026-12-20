using System.Text.Json;
using Couchbox.Apps.Home;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Couchbox.Launcher.Updates;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The small generic hook: any installed piece app can put a corner card on the Home and menu screens.</summary>
public class PieceNotificationTests
{
    private static PieceNotice Notice(string key = "k1", string app = "home", string? arg = "camera.a", TimeSpan? show = null) =>
        new(app, key, "Front Door", "Someone is at the door", "/home-data/camera/camera.a", arg, show ?? TimeSpan.FromSeconds(30));

    [Fact]
    public void A_card_shows_until_its_time_is_up()
    {
        var clock = new HomeClock();
        var n = new PieceNotifications(clock);
        Assert.Null(n.Current);
        Assert.True(n.Post(Notice()));
        Assert.Equal("Front Door", n.Current!.Title);
        clock.Add(TimeSpan.FromSeconds(29));
        Assert.NotNull(n.Current);
        clock.Add(TimeSpan.FromSeconds(2));
        Assert.Null(n.Current);
    }

    [Fact]
    public void The_same_key_while_it_shows_only_restarts_the_timer_and_does_not_redraw()
    {
        var clock = new HomeClock();
        var n = new PieceNotifications(clock);
        var changes = 0;
        n.Changed += () => changes++;
        n.Post(Notice());
        clock.Add(TimeSpan.FromSeconds(20));
        n.Post(Notice());
        Assert.Equal(1, changes);
        clock.Add(TimeSpan.FromSeconds(20));
        Assert.NotNull(n.Current);
    }

    [Fact]
    public void Back_closes_it_and_the_same_ring_stays_quiet_but_a_new_key_shows()
    {
        var n = new PieceNotifications(new HomeClock());
        n.Post(Notice());
        n.Dismiss();
        Assert.Null(n.Current);
        Assert.False(n.Post(Notice()));
        Assert.Null(n.Current);
        Assert.True(n.Post(Notice("k2")));
        n.Dismiss();
        n.Forget("home", "k2");
        Assert.True(n.Post(Notice("k2")));
    }

    [Fact]
    public void The_time_is_never_longer_than_two_minutes_or_zero()
    {
        var clock = new HomeClock();
        var n = new PieceNotifications(clock);
        n.Post(Notice(show: TimeSpan.FromHours(5)));
        clock.Add(TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(1));
        Assert.Null(n.Current);
        n.Post(Notice("z", show: TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromSeconds(30), n.Current!.ShowFor);
    }

    [Fact]
    public void Ok_closes_the_card_and_hands_the_app_what_it_named_exactly_once()
    {
        var n = new PieceNotifications(new HomeClock());
        string? asked = null;
        n.OpenRequested += app => asked = app;
        Assert.False(n.Open());
        n.Post(Notice());
        Assert.True(n.Open());
        Assert.Equal("home", asked);
        Assert.Null(n.Current);
        Assert.Null(n.TakeOpen("weather"));
        Assert.Equal("camera.a", n.TakeOpen("home"));
        Assert.Null(n.TakeOpen("home"));
        // A card that names nothing is only closed.
        n.Post(Notice("k3", arg: null));
        asked = null;
        Assert.True(n.Open());
        Assert.Null(asked);
        Assert.Null(n.TakeOpen("home"));
    }
}

public class PieceNoticeNavigationTests
{
    // The page layout offers every key to the card first, then to the navigation.
    private static void Press(LauncherNavigation nav, NavCommand command)
    {
        if (!nav.UseNotice(command))
        {
            nav.Apply(command);
        }
    }

    private static readonly LauncherNavigation.PieceAppInfo Home = new("home", "Home", "/home");

    private static (LauncherNavigation Nav, PieceNotifications Notices, HomeClock Clock) Make()
    {
        var clock = new HomeClock();
        var notices = new PieceNotifications(clock);
        var session = new PinSession();
        var nav = new LauncherNavigation(session)
        {
            PieceAppsSource = () => [Home],
            PieceNotices = notices,
        };
        nav.RefreshPieceApps();
        session.Unlock();
        return (nav, notices, clock);
    }

    private static PieceNotice Ring() => new("home", "ring-1", "Front Door", "Someone is at the door", null, "camera.a", TimeSpan.FromSeconds(30));

    [Fact]
    public void On_the_home_screen_ok_opens_the_app_and_hands_it_the_camera_instead_of_opening_the_tile()
    {
        var (nav, notices, _) = Make();
        notices.Post(Ring());
        Assert.True(nav.NoticeShowing);
        Press(nav, NavCommand.Select);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        Assert.Equal("/home", nav.Path);
        Assert.Null(notices.Current);
        Assert.Equal("camera.a", notices.TakeOpen("home"));
    }

    [Fact]
    public void Back_only_closes_the_card_and_the_screen_stays()
    {
        var (nav, notices, _) = Make();
        notices.Post(Ring());
        Press(nav, NavCommand.Back);
        Assert.Null(notices.Current);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void Other_keys_do_their_normal_job_and_the_card_stays()
    {
        var (nav, notices, _) = Make();
        notices.Post(Ring());
        Press(nav, NavCommand.Right);
        Assert.Equal("home", nav.FocusId);
        Assert.NotNull(notices.Current);
        Press(nav, NavCommand.Home);
        Assert.NotNull(notices.Current);
    }

    [Theory]
    [InlineData(LauncherScreen.Store)]
    [InlineData(LauncherScreen.Settings)]
    [InlineData(LauncherScreen.PieceApp)]
    public void It_shows_on_the_menu_screens_too(LauncherScreen screen)
    {
        var (nav, notices, _) = Make();
        nav.Go(screen);
        notices.Post(Ring());
        Assert.True(nav.NoticeShowing);
    }

    [Theory]
    [InlineData(LauncherScreen.Network)]
    [InlineData(LauncherScreen.Pin)]
    [InlineData(LauncherScreen.PieceAppSettings)]
    [InlineData(LauncherScreen.Diagnostic)]
    public void It_does_not_cover_other_screens_and_back_there_is_untouched(LauncherScreen screen)
    {
        var (nav, notices, _) = Make();
        nav.Go(screen);
        notices.Post(Ring());
        Assert.False(nav.NoticeShowing);
    }

    [Fact]
    public void It_never_takes_keys_from_a_pin_pad()
    {
        var (nav, notices, _) = Make();
        nav.Page = new PinFlowModel(new PinStore(new PinPaths { Directory = Path.Combine(Path.GetTempPath(), "cbx-notice-pin-" + Guid.NewGuid().ToString("N")) }), new PinSession(), PinFlowMode.Unlock);
        notices.Post(Ring());
        Assert.False(nav.NoticeShowing);
        Press(nav, NavCommand.Back);
        Assert.NotNull(notices.Current);
    }

    [Fact]
    public void It_is_gone_by_itself_after_its_time_and_then_the_keys_are_normal_again()
    {
        var (nav, notices, clock) = Make();
        notices.Post(Ring());
        clock.Add(TimeSpan.FromSeconds(31));
        Assert.False(nav.NoticeShowing);
        Press(nav, NavCommand.Right);
        Press(nav, NavCommand.Select);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        Assert.Null(notices.TakeOpen("home"));
    }

    [Fact]
    public void A_box_with_no_notices_service_behaves_exactly_as_before()
    {
        var nav = new LauncherNavigation(new PinSession()) { PieceAppsSource = () => [Home] };
        nav.RefreshPieceApps();
        Assert.False(nav.NoticeShowing);
        Press(nav, NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }
}

/// <summary>Installing and removing Home like any piece app, plus the Store's "keep the connection?" question.</summary>
public class HomeInstallAndRemoveTests : SplitTestBase
{
    private const string PieceUrl = "https://example.invalid/couchbox-app-home-1.0.tar.gz";

    private (AppsCore Core, RoutedSystem Box) Setup(SemVer couchbox, string needs = "0.6.60")
    {
        var dll = global::System.Text.Encoding.UTF8.GetBytes("pretend home dll");
        var manifest = new
        {
            format = 1, id = "home", name = "Home", version = "1.0", compat = 3, assembly = "App.dll", module = "Some.Module",
            routes = new[] { "/home", "/home/settings" }, webRoutes = new[] { "/home-assistant" },
            files = new[] { new { name = "App.dll", sha256 = SplitKit.Sha(dll) } },
        };
        var piece = RecompsKit.Tgz(("app.json", global::System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest))), ("App.dll", dll));
        var catalog = Couchbox.Launcher.Apps.Catalog.Parse("""
            { "version": 1, "serial": 1, "apps": [ {
              "id": "home", "name": "Home", "short": "Control lights", "kind": "piece", "architectures": ["x86_64", "aarch64"],
              "size": "5 MB", "download": "1 MB", "needBytes": 50000000, "tile": { "accent": "#2f8f83", "icon": "home" },
            """ + "\"package\": " + SplitKit.PackageBlock("1.0", 3, needs, PieceUrl, piece) + """
              , "note": "x" } ] }
            """);
        var box = new RoutedSystem(new() { [PieceUrl] = piece }, "x86_64");
        var core = new AppsCore(box, Split, catalog, new AppsTimings { KeepAliveEvery = TimeSpan.FromMilliseconds(30) }, _ => { });
        core.UseCouchboxVersion(() => couchbox);
        return (core, box);
    }

    private async Task Install(AppsCore core)
    {
        Assert.True((await core.StartInstallAsync("home")).Ok);
        await core.Work;
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
    }

    [Fact]
    public async Task Home_installs_as_a_piece_with_its_own_folder_and_no_program()
    {
        var (core, _) = Setup(new SemVer(0, 6, 60));
        await Install(core);
        var record = Assert.Single(InstalledStore.Read(Split));
        Assert.Equal(("home", "piece", "1.0"), (record.Id, record.Kind, record.Version));
        Assert.Empty(record.Emulators ?? []);
        Assert.True(Directory.Exists(Split.PieceDir("home")));
        Assert.False(Directory.Exists(Split.RecompsDir));
    }

    [Fact]
    public async Task A_box_older_than_the_launcher_hook_refuses_the_install_cleanly()
    {
        var (core, _) = Setup(new SemVer(0, 6, 59));
        Assert.False((await core.StartInstallAsync("home")).Ok);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.False(Directory.Exists(Split.PieceDir("home")));
    }

    [Fact]
    public async Task Remove_deletes_the_app_folder_but_leaves_the_keep_folder_alone()
    {
        var (core, _) = Setup(new SemVer(0, 6, 60));
        await Install(core);
        var files = new HomeFiles(Split.PieceDir("home"));
        files.SaveConnection(new HaConnection("http://ha.test:8123", "tok"));
        files.SaveSettings(new HomeSettings(new HashSet<string> { "kitchen" }, new HashSet<string>(), DoorbellSettings.None));
        File.WriteAllText(Path.Combine(Split.PieceDir("home"), "scratch.txt"), "x");
        Directory.CreateDirectory(Path.Combine(Split.PieceDir("home"), "cache"));
        File.WriteAllText(Path.Combine(Split.PieceDir("home"), "cache", "a"), "x");

        Assert.True(core.StartRemove("home").Ok);
        await core.Work;
        Assert.Equal(AppsJobStates.Done, core.Status.State);
        Assert.Empty(InstalledStore.Read(Split));
        Assert.False(File.Exists(Path.Combine(Split.PieceDir("home"), "scratch.txt")));
        Assert.False(Directory.Exists(Path.Combine(Split.PieceDir("home"), "cache")));
        Assert.Equal("tok", new HomeFiles(Split.PieceDir("home")).LoadConnection()!.Token);
        Assert.Contains("kitchen", new HomeFiles(Split.PieceDir("home")).LoadSettings().HiddenAreas);

        // A reinstall finds the connection waiting.
        await Install(core);
        Assert.Equal("http://ha.test:8123", new HomeFiles(Split.PieceDir("home")).LoadConnection()!.Url);
    }

    [Fact]
    public async Task Forgetting_first_then_removing_leaves_nothing_of_home_behind()
    {
        var (core, _) = Setup(new SemVer(0, 6, 60));
        await Install(core);
        var files = new HomeFiles(Split.PieceDir("home"));
        files.SaveConnection(new HaConnection("http://ha.test:8123", "tok"));
        files.ForgetAll();
        Assert.True(core.StartRemove("home").Ok);
        await core.Work;
        Assert.False(Directory.Exists(Split.PieceDir("home")));
    }

    [Fact]
    public async Task A_keep_folder_that_is_really_a_link_is_not_trusted_and_the_folder_is_deleted()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var (core, _) = Setup(new SemVer(0, 6, 60));
        await Install(core);
        var elsewhere = Directory.CreateDirectory(Path.Combine(Tmp.FullName, "elsewhere"));
        File.WriteAllText(Path.Combine(elsewhere.FullName, "precious"), "x");
        Directory.CreateSymbolicLink(Path.Combine(Split.PieceDir("home"), "keep"), elsewhere.FullName);
        Assert.True(core.StartRemove("home").Ok);
        await core.Work;
        Assert.True(File.Exists(Path.Combine(elsewhere.FullName, "precious")));
        Assert.False(Directory.Exists(Split.PieceDir("home")));
    }

    private AppPageViewModel Page(IPieceRemoveChoice? choice, MockAppsClient client)
    {
        var app = Couchbox.Launcher.Apps.Catalog.Parse(File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json"))).Find("home")!;
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("2580");
        return new AppPageViewModel(app, client, pins, Split, "x86_64", removeChoice: choice);
    }

    private sealed class Choice : IPieceRemoveChoice
    {
        public int Forgets;

        public string AppId => "home";

        public string Question => "Remove Home? Forget the connection too?";

        public string KeepLabel => "Remove, keep connection";

        public string ForgetLabel => "Remove and forget connection";

        public void Forget() => Forgets++;
    }

    private void MarkInstalled() => InstalledStore.Write(Split, [new InstalledApp("home", "1.0", "piece", "", "", [], DateTimeOffset.UtcNow)]);

    [Fact]
    public void The_remove_screen_asks_whether_to_forget_the_connection_and_keep_is_still_first()
    {
        MarkInstalled();
        var choice = new Choice();
        var vm = Page(choice, new MockAppsClient());
        vm.Activate(AppPageViewModel.RemoveId);
        Assert.Equal(AppView.Confirm, vm.View);
        Assert.Equal("Remove Home? Forget the connection too?", vm.ConfirmText);
        Assert.Equal(["keep", "confirm-remove", "confirm-remove-forget"], vm.Buttons.Select(b => b.Id).ToArray());
        Assert.Equal(["Keep", "Remove, keep connection", "Remove and forget connection"], vm.Buttons.Select(b => b.Label).ToArray());
        Assert.Equal("keep", vm.FocusId);
    }

    [Fact]
    public async Task Remove_and_keep_asks_the_pin_and_does_not_forget()
    {
        MarkInstalled();
        var choice = new Choice();
        var client = new MockAppsClient();
        var vm = Page(choice, client);
        vm.Activate(AppPageViewModel.RemoveId);
        vm.Activate(AppPageViewModel.ConfirmRemoveId);
        Assert.Equal(AppView.Pin, vm.View);
        foreach (var d in "2580")
        {
            vm.Pin!.Press(d.ToString());
        }

        await vm.Work;
        Assert.Equal(["home"], client.Removed);
        Assert.Equal(0, choice.Forgets);
    }

    [Fact]
    public async Task Remove_and_forget_forgets_only_after_the_right_pin()
    {
        MarkInstalled();
        var choice = new Choice();
        var client = new MockAppsClient();
        var vm = Page(choice, client);
        vm.Activate(AppPageViewModel.RemoveId);
        vm.Activate(AppPageViewModel.ConfirmRemoveForgetId);
        foreach (var d in "1111")
        {
            vm.Pin!.Press(d.ToString());
        }

        Assert.Equal(0, choice.Forgets);
        Assert.Empty(client.Removed);
        foreach (var d in "2580")
        {
            vm.Pin!.Press(d.ToString());
        }

        await vm.Work;
        Assert.Equal(1, choice.Forgets);
        Assert.Equal(["home"], client.Removed);
    }

    [Fact]
    public void An_app_without_a_choice_keeps_the_ordinary_two_button_remove_screen()
    {
        MarkInstalled();
        var vm = Page(null, new MockAppsClient());
        vm.Activate(AppPageViewModel.RemoveId);
        Assert.Equal(["keep", "confirm-remove"], vm.Buttons.Select(b => b.Id).ToArray());
        Assert.Equal("Its saved settings on this box are deleted too.", vm.ConfirmText);
    }

    [Fact]
    public void The_home_remove_choice_forgets_the_whole_keep_folder_and_names_what_it_does()
    {
        using var box = new HomeBox();
        box.Home.Files.SaveSettings(HomeSettings.Empty);
        Assert.True(Directory.Exists(box.Home.Files.Dir));
        var choice = box.Home.RemoveChoice;
        Assert.Equal("home", choice.AppId);
        Assert.Contains("Home Assistant", choice.Question);
        Assert.Contains("keep", choice.KeepLabel);
        Assert.Contains("forget", choice.ForgetLabel);
        choice.Forget();
        Assert.False(Directory.Exists(box.Home.Files.Dir));
        Assert.False(box.Home.Files.HasConnection);
    }
}

public class HomeStoreEntryTests
{
    private static string Repo(string path) => Path.Combine(CollectorHarness.RepoRoot(), path);

    [Fact]
    public void The_store_list_has_home_as_a_piece_for_pcs_and_pis_gated_to_the_first_couchbox_with_the_launcher_hook()
    {
        var app = Couchbox.Launcher.Apps.Catalog.Parse(File.ReadAllText(Repo("store/catalog.json"))).Find("home")!;
        Assert.NotNull(app);
        Assert.True(app.IsPiece);
        Assert.Equal("Home", app.Name);
        Assert.Equal("Control lights, thermostat, cameras and scenes", app.Short);
        Assert.Equal(["x86_64", "aarch64"], app.Architectures);
        Assert.Equal("home", app.Tile!.Icon);
        Assert.Contains(app.Tile.Icon!, TileArtResolver.IconNames);
        Assert.Equal("0.6.60", app.Package!.NeedsCouchbox);
        Assert.EndsWith("/home-1.0/couchbox-app-home-1.0.tar.gz", app.Package.Url);
        Assert.Equal(64, app.Package.Sha256!.Length);
    }

    [Fact]
    public void The_piece_source_names_the_same_app_version_and_pages_as_the_list()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Repo("src/Couchbox.Apps.Home/app.src.json")));
        var root = doc.RootElement;
        Assert.Equal("home", root.GetProperty("id").GetString());
        Assert.Equal("1.0", root.GetProperty("version").GetString());
        Assert.Equal(3, root.GetProperty("compat").GetInt32());
        Assert.Equal(["/home", "/home/settings"], root.GetProperty("routes").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(["/home-assistant"], root.GetProperty("webRoutes").EnumerateArray().Select(r => r.GetString()));
        var module = Type.GetType(root.GetProperty("module").GetString() + ", Couchbox.Apps.Home");
        Assert.NotNull(module);
        Assert.Equal("home", ((ICouchboxApp)Activator.CreateInstance(module!)!).Id);
    }

    [Fact]
    public void The_image_catalog_is_the_same_file_as_the_source_catalog_and_the_os_version_did_not_move()
    {
        Assert.Equal(File.ReadAllText(Repo("store/catalog.json")), File.ReadAllText(Repo("image/mkosi.extra/usr/lib/couchbox/store/catalog.json")));
        Assert.Contains("ImageVersion=0.6.59", File.ReadAllText(Repo("image/mkosi.conf")));
    }

    [Fact]
    public void The_app_registers_its_services_and_its_web_page_and_nothing_in_main_settings()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        new HomeApp().ConfigureServices(services);
        var types = services.Select(s => s.ServiceType).ToList();
        Assert.Contains(typeof(IAppEndpoints), types);
        Assert.Contains(typeof(Couchbox.Launcher.Web.IWebPart), types);
        Assert.Contains(typeof(IPieceRemoveChoice), types);
        // The only Home pages are the app's own two routes (Settings of Home is behind the PIN inside the app); main Settings has nothing named Home.
        Assert.DoesNotContain(Enum.GetNames<LauncherScreen>(), n => n.Contains("Home", StringComparison.Ordinal) && n != "Home");
    }

    [Fact]
    public void The_web_page_and_its_tile_belong_to_home_and_show_only_while_it_is_installed()
    {
        using var box = new HomeBox();
        var paths = new AppsPaths { AppsDir = Path.Combine(box.Dir.FullName, "apps") };
        var part = new HomeWebPart(box.Home, paths);
        Assert.False(part.Available);
        Directory.CreateDirectory(paths.AppsDir);
        InstalledStore.Write(paths, [new InstalledApp("home", "1.0", "piece", "", "", [], DateTimeOffset.UtcNow)]);
        Assert.True(part.Available);
        Assert.Equal("home", part.AppId);
        Assert.Equal(["/home-assistant"], part.Routes);
        Assert.Equal("/home-assistant", part.PageForPost("/home-assistant/test"));
        Assert.Equal("/home-assistant", part.PageForPost("/home-assistant/save"));
        Assert.Equal("/home-assistant", part.PageForPost("/home-assistant/forget"));
        Assert.Null(part.PageForPost("/weather/add"));
    }
}
