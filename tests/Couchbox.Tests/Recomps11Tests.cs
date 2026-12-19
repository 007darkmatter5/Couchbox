using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Recomps 1.1: the Interface mode (Couchbox view by default, RecompLauncher view), its settings page and where it is reached from.</summary>
public class RecompsInterfaceSettingsTests : IDisposable
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-rc11-");

    private AppsPaths Apps => new() { AppsDir = Path.Combine(_tmp.FullName, "apps") };

    public void Dispose() => _tmp.Delete(true);

    [Fact]
    public void The_interface_mode_is_Couchbox_view_until_someone_changes_it()
    {
        var store = new RecompsInterfaceStore(Apps);
        Assert.Equal(RecompsInterfaceMode.Couchbox, store.Load());
        var model = new RecompsSettingsViewModel(store);
        Assert.Equal(RecompsInterfaceMode.Couchbox, model.Mode);
        Assert.Equal("Interface: Couchbox view", Assert.Single(model.Buttons).Label);
        Assert.Equal(RecompsSettingsViewModel.CouchboxViewHelp, model.Help);
    }

    [Fact]
    public void Select_switches_to_RecompLauncher_view_and_back_and_each_choice_is_saved()
    {
        var store = new RecompsInterfaceStore(Apps);
        var model = new RecompsSettingsViewModel(store);
        Assert.True(model.Handle(NavCommand.Select));
        Assert.Equal(RecompsInterfaceMode.RecompLauncher, model.Mode);
        Assert.Equal("Interface: RecompLauncher view", model.Buttons[0].Label);
        Assert.Equal(RecompsSettingsViewModel.SavedRecompLauncherText, model.Status);
        Assert.Equal(RecompsInterfaceMode.RecompLauncher, new RecompsInterfaceStore(Apps).Load());

        Assert.True(model.Handle(NavCommand.Right));
        Assert.Equal(RecompsInterfaceMode.Couchbox, model.Mode);
        Assert.Equal(RecompsSettingsViewModel.SavedCouchboxText, model.Status);
        Assert.Equal(RecompsInterfaceMode.Couchbox, new RecompsInterfaceStore(Apps).Load());

        model.Activate(RecompsSettingsViewModel.InterfaceId);
        Assert.Equal(RecompsInterfaceMode.RecompLauncher, model.Mode);
    }

    [Fact]
    public void Back_Home_and_Menu_are_the_launchers_and_a_damaged_file_means_Couchbox_view()
    {
        var store = new RecompsInterfaceStore(Apps);
        var model = new RecompsSettingsViewModel(store);
        Assert.False(model.Handle(NavCommand.Back));
        Assert.False(model.Handle(NavCommand.Home));
        Assert.False(model.Handle(NavCommand.OpenSettings));
        Directory.CreateDirectory(Path.GetDirectoryName(store.File)!);
        File.WriteAllText(store.File, "{not json");
        Assert.Equal(RecompsInterfaceMode.Couchbox, store.Load());
        File.WriteAllText(store.File, "{\"interface\":\"something else\"}");
        Assert.Equal(RecompsInterfaceMode.Couchbox, store.Load());
    }

    [Fact]
    public void The_page_tells_how_to_switch_back_later()
    {
        Assert.Equal("To switch back later, open Store → Recomps → Settings.", RecompsSettingsViewModel.SwitchBackText);
    }

    [Fact]
    public void Recomps_settings_are_behind_the_PIN_and_Back_returns_to_the_Recomps_store_page_never_to_the_grid()
    {
        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/recomps/settings");
        Assert.Equal(LauncherScreen.RecompsSettings, nav.Screen);
        Assert.Equal("/recomps/settings", nav.Path);
        Assert.True(nav.NeedsPin);

        // Esc on the PIN pad.
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
        Assert.Equal("/store/recomps", nav.Path);
        Assert.True(nav.TakeRecompsSettingsReturn());
        Assert.False(nav.TakeRecompsSettingsReturn());

        // Back from the rows.
        var plain = new LauncherNavigation();
        plain.SyncFromPath("/recomps/settings");
        plain.Page = new RecompsSettingsViewModel(new RecompsInterfaceStore(Apps));
        plain.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, plain.Screen);
        Assert.Equal("recomps", plain.StoreAppId);
        Assert.True(plain.RecompsSettingsReturns);

        // Home goes Home.
        plain.SyncFromPath("/recomps/settings");
        plain.Page = new RecompsSettingsViewModel(new RecompsInterfaceStore(Apps));
        plain.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, plain.Screen);
    }

    [Fact]
    public void Without_Recomps_the_settings_address_goes_home_quietly()
    {
        var nav = new LauncherNavigation { RecompsInstalledCheck = () => false };
        nav.SyncFromPath("/recomps/settings");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Fact]
    public void The_Recomps_store_page_offers_Settings_next_to_Open_and_Remove_and_Open_still_opens_Recomps()
    {
        var piece = SplitKit.PackageBlock("1.1", 3, "0.6.55", "https://example.invalid/couchbox-app-recomps-1.1.tar.gz", [1]);
        var app = Catalog.Parse(RecompsKit.Catalog(piece)).Find("recomps")!;
        var apps = Apps;
        InstalledStore.Write(apps, [new InstalledApp("recomps", "1.1", "piece", string.Empty, string.Empty, [], DateTimeOffset.UtcNow)]);
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        var vm = new AppPageViewModel(app, new MockAppsClient(), pins, apps, "x86_64");
        Assert.True(vm.HasSettings);
        Assert.Equal(["Open", "Settings", "Remove"], vm.Buttons.Select(b => b.Label));
        Assert.Equal(LauncherScreen.RecompsSettings, vm.SettingsScreen);
        Assert.Equal(LauncherScreen.Recomps, vm.OpenScreen);
        var settings = 0;
        vm.SettingsRequested += () => settings++;
        vm.Handle(NavCommand.Down);
        vm.Handle(NavCommand.Select);
        Assert.Equal(1, settings);
    }

    [Fact]
    public void Not_installed_there_is_no_Settings_button_and_Plex_keeps_its_own()
    {
        var piece = SplitKit.PackageBlock("1.1", 3, "0.6.55", "https://example.invalid/couchbox-app-recomps-1.1.tar.gz", [1]);
        var app = Catalog.Parse(RecompsKit.Catalog(piece)).Find("recomps")!;
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        var vm = new AppPageViewModel(app, new MockAppsClient(), pins, Apps, "x86_64");
        Assert.DoesNotContain("Settings", vm.Buttons.Select(b => b.Label));

        var plex = new AppPageViewModel(PlexKit.Build().Find("plex")!, new MockAppsClient(), pins, Apps, "x86_64");
        Assert.Equal(LauncherScreen.PlexSettings, plex.SettingsScreen);
        Assert.Equal(LauncherScreen.Plex, plex.OpenScreen);
    }

    [Theory]
    [InlineData("recomps")]
    [InlineData("/recomps")]
    [InlineData("recomps/")]
    [InlineData("recomps/settings")]
    public void Opening_Recomps_while_the_launcher_restarts_says_getting_ready_not_Not_found(string path)
    {
        var text = AppRegistry.GettingReady(path);
        Assert.NotNull(text);
        Assert.StartsWith("Recomps is getting ready.", text);
        Assert.Null(AppRegistry.GettingReady("recompsx"));
        Assert.Contains("Plex Player is getting ready", AppRegistry.GettingReady("plex"));
        Assert.Contains("Retro Games is getting ready", AppRegistry.GettingReady("games"));
    }
}

/// <summary>RecompLauncher view: the "Opening RecompLauncher…" start, no watchdog, a clean return Home, and never a loop.</summary>
public class RecompsBigPictureTests : PlayerTestBase
{
    private readonly FolderPaths _folders;
    private int _left;
    private int _settings;

    public RecompsBigPictureTests()
    {
        _folders = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    private RecompsViewModel View(RecompsInterfaceMode mode, bool pick = true, TimeSpan? delay = null, params string[] recomps)
    {
        var root = Path.Combine(_folders.SharesDir, "games", "Recomps");
        Directory.CreateDirectory(root);
        foreach (var f in recomps)
        {
            RecompsKit.Recomp(root, f, "run.x86_64");
        }

        var store = new RecompsFolderStore(Apps);
        var service = new RecompsFolderService(new MockFolderClient(RecompsKit.GamesFolder()), _folders, store, Apps);
        if (pick)
        {
            store.Save(new RomsPick("games", "Recomps"));
        }

        new RecompsInterfaceStore(Apps).Save(mode);
        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
        var library = new RecompsLibrary(service);
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
            engines: () => [new RecompsEngine(Apps), new RecompsBigPictureEngine(library)]);
        var vm = new RecompsViewModel(library, player, new RecompsInterfaceStore(Apps), delay ?? TimeSpan.Zero);
        vm.LeaveRequested += () => _left++;
        vm.SettingsRequested += () => _settings++;
        return vm;
    }

    [Fact]
    public async Task Couchbox_view_is_the_default_and_shows_the_grid_without_starting_RecompLauncher()
    {
        var vm = View(RecompsInterfaceMode.Couchbox, true, null, "Alpha Quest");
        await vm.ScanAsync();
        Assert.Equal(RecompsInterfaceMode.Couchbox, vm.Mode);
        Assert.False(vm.Opening);
        Assert.Equal(["Alpha Quest"], vm.Games.Select(g => g.Title));
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public async Task RecompLauncher_view_starts_RecompLauncher_big_picture_with_no_play_argument()
    {
        var vm = View(RecompsInterfaceMode.RecompLauncher, true, null, "Alpha Quest");
        Assert.True(vm.Opening);
        await vm.ScanAsync();
        var started = Assert.Single(Runner.Started);
        Assert.EndsWith("AppRun", started.File);
        Assert.Equal(["--bigpicture"], started.Args);
        Assert.True(vm.Playing);
        Assert.True(vm.BigPictureStarted);
        Assert.False(vm.Opening);
        // The folder the launcher is pointed at, and the recomp found there.
        var library = Path.Combine(Apps.RecompsDataDir, "data", RecompsEngine.LibraryDirName, "library.json");
        var root = System.Text.Json.JsonDocument.Parse(File.ReadAllText(library)).RootElement;
        // 1.3: the recomp is staged on this box (the test share has no execute bit), so the launcher is pointed at the folder of copies, not the share.
        Assert.Equal(Path.Combine(Apps.RecompsDataDir, "run"), root.GetProperty("settings").GetProperty("library_dir").GetString());
        Assert.Single(root.GetProperty("installed").EnumerateObject());
        Assert.Equal(0, _left);
        await Player.EndAsync();
    }

    [Fact]
    public async Task The_big_picture_start_has_no_failed_launch_watchdog_but_the_Couchbox_view_play_start_does()
    {
        var root = Path.Combine(_folders.SharesDir, "games", "Recomps");
        var dir = RecompsKit.Recomp(root, "Alpha Quest", "run.x86_64");
        var service = new RecompsFolderService(new MockFolderClient(RecompsKit.GamesFolder()), _folders, new RecompsFolderStore(Apps), Apps);
        var library = new RecompsLibrary(service);
        Directory.CreateDirectory(Apps.EmulatorDir(RecompsEngine.EmulatorId));
        File.WriteAllText(Path.Combine(Apps.EmulatorDir(RecompsEngine.EmulatorId), "AppRun"), "#!/bin/sh\n");
        GameLaunchRequest Request(GameEntry game) => new(game, Games, Apps, null, false, false, false, null, new Dictionary<string, string>(), false, _ => { });

        var big = new RecompsBigPictureEngine(library).Prepare(Request(RecompsBigPictureEngine.EntryFor(root)));
        Assert.NotNull(big);
        Assert.Null(big!.Watchdog);
        Assert.Equal(["--bigpicture"], big.Args);

        var recomp = new RecompGame("own-alpha", "Alpha Quest", dir, "run.x86_64", "Alpha Quest");
        var play = new RecompsEngine(Apps).Prepare(Request(recomp.ToEntry()));
        Assert.NotNull(play);
        Assert.IsType<RecompsWatchdog>(play!.Watchdog);
        Assert.Equal(TimeSpan.FromSeconds(10), RecompsWatchdog.StartWait);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_RecompLauncher_that_stays_up_past_ten_seconds_is_not_ended_and_one_that_exits_by_itself_goes_Home_once()
    {
        var vm = View(RecompsInterfaceMode.RecompLauncher, true, null, "Alpha Quest");
        await vm.ScanAsync();
        // No marker file ever shows up (it never does in big picture), and nothing ends the program.
        Time.Advance(TimeSpan.FromSeconds(30));
        await Task.Delay(200);
        Assert.True(vm.Playing);
        Assert.False(Runner.Last!.Terminated);
        Assert.False(Runner.Last!.Exited.IsCompleted);
        Assert.Equal(0, _left);

        // Its own Exit.
        Runner.Last!.Exit(0);
        await Until(() => !Player.IsPlaying);
        await Until(() => _left == 1);
        Assert.Equal(1, _left);
        await Task.Delay(200);
        Assert.Equal(1, _left);
        Assert.Single(Runner.Started);
    }

    [Fact]
    public async Task Home_Guide_or_Esc_end_RecompLauncher_and_go_Home_without_starting_it_again()
    {
        var vm = View(RecompsInterfaceMode.RecompLauncher, true, null, "Alpha Quest");
        await vm.ScanAsync();
        Assert.True(Input.Watching);
        Input.Press();
        await Until(() => !Player.IsPlaying);
        await Until(() => _left == 1);
        // Back on the grid page's VM nothing starts again, however often it is told something changed.
        Time.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(300);
        Assert.Single(Runner.Started);
        Assert.Equal(1, _left);
        Assert.False(vm.Playing);
    }

    [Fact]
    public async Task The_opening_card_waits_and_Settings_stops_the_start()
    {
        var vm = View(RecompsInterfaceMode.RecompLauncher, true, TimeSpan.FromSeconds(30), "Alpha Quest");
        var scan = vm.ScanAsync();
        await Task.Delay(100);
        Assert.True(vm.Opening);
        Assert.Empty(Runner.Started);
        Assert.True(vm.Handle(NavCommand.Select));
        Assert.Equal(1, _settings);
        await scan;
        await Task.Delay(100);
        Assert.Empty(Runner.Started);
        Assert.Equal(0, _left);
    }

    [Fact]
    public async Task Leaving_the_card_before_it_starts_never_starts_RecompLauncher()
    {
        var vm = View(RecompsInterfaceMode.RecompLauncher, true, TimeSpan.FromMilliseconds(300), "Alpha Quest");
        var scan = vm.ScanAsync();
        // Back, Home and Menu are the launcher's while the card shows.
        Assert.False(vm.Handle(NavCommand.Back));
        vm.CancelScan();
        vm.Forget();
        await scan;
        await Task.Delay(500);
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public async Task With_no_recomps_folder_picked_the_normal_page_asks_for_it_and_RecompLauncher_does_not_start()
    {
        var vm = View(RecompsInterfaceMode.RecompLauncher, pick: false);
        await vm.ScanAsync();
        Assert.False(vm.Opening);
        Assert.True(vm.ShowFolderPrompt);
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public async Task A_RecompLauncher_that_cannot_start_leaves_a_plain_notice_and_no_loop()
    {
        var vm = View(RecompsInterfaceMode.RecompLauncher, true, null, "Alpha Quest");
        File.Delete(Path.Combine(Apps.EmulatorDir(RecompsEngine.EmulatorId), "AppRun"));
        await vm.ScanAsync();
        Assert.Empty(Runner.Started);
        Assert.Equal(RecompsViewModel.BigPictureFailedText, vm.Notice);
        Assert.False(vm.Opening);
        Assert.Equal(0, _left);
    }
}

/// <summary>The real pages in the real layout: the settings page and the Store page, and that settings never open RecompLauncher.</summary>
public class RecompsInterfacePageTests : PlayerTestBase, IDisposable
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private readonly FolderPaths _folders;
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;

    public RecompsInterfacePageTests()
    {
        _folders = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    void IDisposable.Dispose()
    {
        _ctx.Dispose();
        Dispose();
    }

    private IRenderedComponent<MainLayout> Render<T>(string path, RecompsInterfaceMode mode, bool unlock, string? id = null)
        where T : IComponent
    {
        InstalledStore.Write(Apps, [new InstalledApp("recomps", "1.1", "piece", string.Empty, string.Empty, [], DateTimeOffset.UtcNow)]);
        var root = Path.Combine(_folders.SharesDir, "games", "Recomps");
        Directory.CreateDirectory(root);
        RecompsKit.Recomp(root, "Alpha Quest", "run.x86_64");
        var store = new RecompsFolderStore(Apps);
        store.Save(new RomsPick("games", "Recomps"));
        var interfaceStore = new RecompsInterfaceStore(Apps);
        interfaceStore.Save(mode);
        var service = new RecompsFolderService(new MockFolderClient(RecompsKit.GamesFolder()), _folders, store, Apps);
        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
        var library = new RecompsLibrary(service);
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") },
            engines: () => [new RecompsEngine(Apps), new RecompsBigPictureEngine(library)]);

        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(Tmp.FullName, "home"));
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        var piece = SplitKit.PackageBlock("1.1", 3, "0.6.55", "https://example.invalid/couchbox-app-recomps-1.1.tar.gz", [1]);
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(_session);
        _ctx.Services.AddSingleton(service);
        _ctx.Services.AddSingleton(library);
        _ctx.Services.AddSingleton(interfaceStore);
        _ctx.Services.AddSingleton(player);
        _ctx.Services.AddSingleton(AppRegistry.Empty);
        _ctx.Services.AddSingleton(new AppState(Apps));
        _ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(Catalog.Parse(RecompsKit.Catalog(piece))));
        _ctx.Services.AddSingleton<IAppsClient>(new MockAppsClient());
        _nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo(path);
        var layout = _ctx.RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<T>(0);
            if (id is not null)
            {
                b.AddAttribute(1, "Id", id);
            }

            b.CloseComponent();
        })));
        _nav.SyncFromPath(path);
        if (unlock)
        {
            _session.Unlock();
            layout.Render();
        }

        return layout;
    }

    [Fact]
    public void Recomps_settings_show_only_after_the_PIN_with_the_interface_toggle_and_the_way_back()
    {
        var page = Render<RecompsSettings>("/recomps/settings", RecompsInterfaceMode.Couchbox, unlock: false);
        Assert.DoesNotContain(RecompsSettingsViewModel.InterfaceLabel, page.Markup);
        _session.Unlock();
        page.Render();
        Assert.Equal(["Interface: Couchbox view"], page.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()));
        Assert.Contains(RecompsSettingsViewModel.SwitchBackText, page.Markup);
        page.Find(".settings-buttons .setting-button").Click();
        Assert.Equal(["Interface: RecompLauncher view"], page.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()));
        Assert.Equal(RecompsInterfaceMode.RecompLauncher, new RecompsInterfaceStore(Apps).Load());
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public void The_settings_address_always_opens_settings_and_never_starts_RecompLauncher_even_in_RecompLauncher_view()
    {
        var page = Render<RecompsSettings>("/recomps/settings", RecompsInterfaceMode.RecompLauncher, unlock: true);
        Assert.Equal(LauncherScreen.RecompsSettings, _nav.Screen);
        Assert.Equal(["Interface: RecompLauncher view"], page.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()));
        Assert.DoesNotContain(RecompsViewModel.OpeningText, page.Markup);
        Task.Delay(300).Wait();
        Assert.Empty(Runner.Started);
        Assert.False(Player.IsPlaying);
    }

    [Fact]
    public void The_Recomps_store_page_shows_Settings_and_it_opens_Recomps_settings()
    {
        var page = Render<StoreApp>("/store/recomps", RecompsInterfaceMode.RecompLauncher, unlock: false, id: "recomps");
        Assert.Equal(["Open", "Settings", "Remove"], page.FindAll(".settings-buttons .setting-button").Select(b => b.TextContent.Trim()));
        page.FindAll(".settings-buttons .setting-button")[1].Click();
        Assert.EndsWith("/recomps/settings", _ctx.Services.GetRequiredService<NavigationManager>().Uri);
        Assert.Equal(LauncherScreen.RecompsSettings, _nav.Screen);
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public async Task The_Recomps_tile_in_RecompLauncher_view_shows_the_opening_card_with_a_Settings_button_that_opens_settings_not_RecompLauncher()
    {
        var page = Render<Couchbox.Launcher.Components.Pages.Recomps>("/recomps", RecompsInterfaceMode.RecompLauncher, unlock: false);
        page.WaitForAssertion(() => Assert.Contains(RecompsViewModel.OpeningText, page.Markup));
        Assert.Contains(RecompsViewModel.SettingsButtonText, page.FindAll("button").Select(b => b.TextContent.Trim()));
        // Select on the card is the Settings button (the 3-second wait has not passed).
        await page.InvokeAsync(() => page.Instance.OnKey("Enter", false));
        page.WaitForAssertion(() => Assert.Equal(LauncherScreen.RecompsSettings, _nav.Screen));
        Assert.EndsWith("/recomps/settings", _ctx.Services.GetRequiredService<NavigationManager>().Uri);
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public void The_Recomps_tile_in_Couchbox_view_shows_the_grid()
    {
        var page = Render<Couchbox.Launcher.Components.Pages.Recomps>("/recomps", RecompsInterfaceMode.Couchbox, unlock: false);
        page.WaitForAssertion(() => Assert.Single(page.FindAll(".app-tile")));
        Assert.DoesNotContain(RecompsViewModel.OpeningText, page.Markup);
        Assert.Empty(Runner.Started);
    }
}
