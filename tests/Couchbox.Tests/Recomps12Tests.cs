using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using System.Text.Json;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Recomps 1.2: RecompLauncher view stages recomps from a no-execute network folder to a local run folder before registering them.</summary>
public class RecompsStagingTests : PlayerTestBase
{
    private readonly FolderPaths _folders;
    private readonly string _root;

    public RecompsStagingTests()
    {
        _folders = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
        _root = Path.Combine(_folders.SharesDir, "games", "Recomps");
        Directory.CreateDirectory(_root);
        var run = Apps.EmulatorDir(RecompsEngine.EmulatorId);
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "AppRun"), "#!/bin/sh\n");
    }

    // A game on the "share": every file without the execute bit, as the CIFS mount (file_mode=0664) shows them.
    private string ShareGame(string folder, string program = "run.x86_64")
    {
        var dir = RecompsKit.Recomp(_root, folder, program);
        File.WriteAllText(Path.Combine(dir, "assets.dat"), "assets");
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            File.SetUnixFileMode(f, (UnixFileMode)0b110_110_100);
        }

        return dir;
    }

    private async Task<(RecompsBigPictureEngine Engine, GameLaunchRequest Request)> OpenAsync()
    {
        var store = new RecompsFolderStore(Apps);
        store.Save(new RomsPick("games", "Recomps"));
        var service = new RecompsFolderService(new MockFolderClient(RecompsKit.GamesFolder()), _folders, store, Apps);
        var library = new RecompsLibrary(service);
        await library.ScanAsync();
        var request = new GameLaunchRequest(RecompsBigPictureEngine.EntryFor(_root), Games, Apps, null, false, false, false, null, new Dictionary<string, string>(), false, Log.Add);
        return (new RecompsBigPictureEngine(library), request);
    }

    private JsonElement Installed(string id)
    {
        var file = Path.Combine(Apps.RecompsDataDir, "data", RecompsEngine.LibraryDirName, "library.json");
        return JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("installed").GetProperty(id).Clone();
    }

    [Fact]
    public async Task A_recomp_on_a_no_execute_share_is_copied_with_the_execute_bit_and_RecompLauncher_gets_the_copy()
    {
        var dir = ShareGame("Alpha Quest");
        var (engine, request) = await OpenAsync();
        Assert.NotNull(engine.Prepare(request));

        var copy = Path.Combine(Apps.RecompsDataDir, "run", "own-alpha-quest");
        var entry = Installed("own-alpha-quest");
        Assert.Equal(copy, entry.GetProperty("path").GetString());
        Assert.Equal("run.x86_64", entry.GetProperty("exe").GetString());
        var program = Path.Combine(copy, "run.x86_64");
        Assert.True(File.GetUnixFileMode(program).HasFlag(UnixFileMode.UserExecute));
        Assert.False(RecompsRunCopy.NeedsCopy(program));
        Assert.Equal("assets", File.ReadAllText(Path.Combine(copy, "assets.dat")));
        Assert.False(File.GetUnixFileMode(Path.Combine(copy, "assets.dat")).HasFlag(UnixFileMode.UserExecute));
        // The share itself is never touched.
        Assert.False(File.GetUnixFileMode(Path.Combine(dir, "run.x86_64")).HasFlag(UnixFileMode.UserExecute));
        Assert.Contains(Log, l => l.Contains("runs from a copy"));
    }

    [Fact]
    public async Task A_repeat_open_copies_nothing_that_is_unchanged_and_keeps_saves_the_game_wrote()
    {
        var dir = ShareGame("Alpha Quest");
        var (engine, request) = await OpenAsync();
        engine.Prepare(request);
        var copy = Path.Combine(Apps.RecompsDataDir, "run", "own-alpha-quest");

        // The game saves inside its run folder, one file beside its own and one in a saves/ folder.
        File.WriteAllText(Path.Combine(copy, "assets.dat"), "saved by the game");
        Directory.CreateDirectory(Path.Combine(copy, "saves"));
        File.WriteAllText(Path.Combine(copy, "saves", "slot1.sav"), "slot one");
        var stamp = File.GetLastWriteTimeUtc(Path.Combine(copy, "run.x86_64"));
        Thread.Sleep(20);

        engine.Prepare(request);
        Assert.Equal("saved by the game", File.ReadAllText(Path.Combine(copy, "assets.dat")));
        Assert.Equal("slot one", File.ReadAllText(Path.Combine(copy, "saves", "slot1.sav")));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(Path.Combine(copy, "run.x86_64")));

        // Only a file that changed on the share comes again; the save beside it stays.
        File.WriteAllText(Path.Combine(dir, "more.txt"), "new on the share");
        engine.Prepare(request);
        Assert.Equal("new on the share", File.ReadAllText(Path.Combine(copy, "more.txt")));
        Assert.Equal("slot one", File.ReadAllText(Path.Combine(copy, "saves", "slot1.sav")));
        Assert.Equal("saved by the game", File.ReadAllText(Path.Combine(copy, "assets.dat")));
    }

    [Fact]
    public async Task A_recomp_that_already_has_the_execute_bit_is_registered_where_it_is()
    {
        var dir = ShareGame("Beta Run");
        File.SetUnixFileMode(Path.Combine(dir, "run.x86_64"), (UnixFileMode)0b111_101_101);
        var (engine, request) = await OpenAsync();
        Assert.NotNull(engine.Prepare(request));
        Assert.Equal(dir, Installed("own-beta-run").GetProperty("path").GetString());
        Assert.False(Directory.Exists(Path.Combine(Apps.RecompsDataDir, "run")));
    }

    [Fact]
    public async Task A_copy_that_cannot_be_made_registers_the_game_in_place_and_the_other_games_are_still_staged()
    {
        var broken = ShareGame("Broken");
        var good = ShareGame("Good");
        // A run folder that is a file: the copy cannot be made.
        Directory.CreateDirectory(Path.Combine(Apps.RecompsDataDir, "run"));
        File.WriteAllText(Path.Combine(Apps.RecompsDataDir, "run", "own-broken"), "in the way");
        var (engine, request) = await OpenAsync();
        Assert.NotNull(engine.Prepare(request));
        Assert.Equal(broken, Installed("own-broken").GetProperty("path").GetString());
        Assert.Equal(Path.Combine(Apps.RecompsDataDir, "run", "own-good"), Installed("own-good").GetProperty("path").GetString());
        Assert.NotNull(good);
    }
}

/// <summary>Back (158) and Esc (1) never leave a full-screen app. Home (172), Guide (0x13c), F12 (88) and the 2-second pad combo do.</summary>
public class FullScreenLeaveKeysTests
{
    private static InputEvent Down(int code) => new(InputEvent.KeyType, (ushort)code, InputEvent.Down);

    [Theory]
    [InlineData(LeaveKeys.Game)] // RecompLauncher and Retro Games share the game session
    [InlineData(LeaveKeys.Plex)]
    public void Back_and_Esc_stay_inside_and_Home_Guide_and_F12_leave(LeaveKeys keys)
    {
        Assert.Equal(158, InputEvent.KeyBack);
        Assert.Equal(1, InputEvent.KeyEsc);
        Assert.False(Down(158).Leaves(keys));
        Assert.False(Down(1).Leaves(keys));
        Assert.True(Down(172).Leaves(keys));
        Assert.True(Down(0x13c).Leaves(keys));
        Assert.True(Down(88).Leaves(keys));
        // Only a press counts, not a release or a held repeat.
        Assert.False(new InputEvent(InputEvent.KeyType, 172, 0).Leaves(keys));
        Assert.False(new InputEvent(InputEvent.KeyType, 172, 2).Leaves(keys));
    }

    [Fact]
    public void The_two_second_pad_combo_still_leaves_and_one_second_does_not()
    {
        var pair = ((ushort)0x13b, (ushort)0x13a); // Start + Select
        var d = new ComboDetector();
        d.Add("pad", pair);
        d.Feed("pad", new InputEvent(1, 0x13b, 1), TimeSpan.Zero);
        d.Feed("pad", new InputEvent(1, 0x13a, 1), TimeSpan.Zero);
        Assert.False(d.Check(TimeSpan.FromSeconds(1)));
        Assert.True(d.Check(TimeSpan.FromSeconds(2)));
    }
}

/// <summary>The Settings button on the Recomps grid, next to Search and Folder.</summary>
public class RecompsSettingsButtonTests : PlayerTestBase, IDisposable
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private readonly FolderPaths _folders;

    public RecompsSettingsButtonTests()
    {
        _folders = new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") };
    }

    void IDisposable.Dispose()
    {
        _ctx.Dispose();
        Dispose();
    }

    [Fact]
    public void The_grid_shows_Search_Folder_and_Settings_and_Settings_asks_for_the_PIN_before_opening_Recomps_settings()
    {
        InstalledStore.Write(Apps, [new InstalledApp("recomps", "1.2", "piece", string.Empty, string.Empty, [], DateTimeOffset.UtcNow)]);
        var root = Path.Combine(_folders.SharesDir, "games", "Recomps");
        Directory.CreateDirectory(root);
        RecompsKit.Recomp(root, "Alpha Quest", "run.x86_64");
        var store = new RecompsFolderStore(Apps);
        store.Save(new RomsPick("games", "Recomps"));
        var interfaceStore = new RecompsInterfaceStore(Apps);
        interfaceStore.Save(RecompsInterfaceMode.Couchbox);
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
        var session = new PinSession();
        var piece = SplitKit.PackageBlock("1.2", 3, "0.6.57", "https://example.invalid/couchbox-app-recomps-1.2.tar.gz", [1]);
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(session);
        _ctx.Services.AddSingleton(service);
        _ctx.Services.AddSingleton(library);
        _ctx.Services.AddSingleton(interfaceStore);
        _ctx.Services.AddSingleton(player);
        _ctx.Services.AddSingleton(AppRegistry.Empty);
        _ctx.Services.AddSingleton(new AppState(Apps));
        _ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(Catalog.Parse(RecompsKit.Catalog(piece))));
        _ctx.Services.AddSingleton<IAppsClient>(new MockAppsClient());
        var nav = _ctx.Services.GetRequiredService<LauncherNavigation>();
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/recomps");
        var layout = _ctx.RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<Couchbox.Launcher.Components.Pages.Recomps>(0);
            b.CloseComponent();
        })));
        nav.SyncFromPath("/recomps");

        layout.WaitForAssertion(() => Assert.Equal(["Search", "Folder", "Settings"], layout.FindAll(".games-chip").Select(c => c.TextContent.Trim()).ToArray()));
        layout.FindAll(".games-chip")[2].Click();
        layout.WaitForAssertion(() => Assert.Equal(LauncherScreen.RecompsSettings, nav.Screen));
        layout.WaitForAssertion(() => Assert.EndsWith("/recomps/settings", _ctx.Services.GetRequiredService<NavigationManager>().Uri));
        // Locked: the PIN pad is in front, Recomps settings are not shown yet.
        layout.WaitForAssertion(() =>
        {
            layout.Render();
            Assert.Contains("Enter your PIN to open Recomps settings", layout.Markup);
        });
        Assert.DoesNotContain(RecompsSettingsViewModel.InterfaceLabel, layout.Markup);
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public async Task Settings_is_the_third_chip_Select_on_it_asks_to_open_settings_and_Back_there_returns_to_the_grid()
    {
        var root = Path.Combine(_folders.SharesDir, "games", "Recomps");
        Directory.CreateDirectory(root);
        RecompsKit.Recomp(root, "Alpha Quest", "run.x86_64");
        var store = new RecompsFolderStore(Apps);
        store.Save(new RomsPick("games", "Recomps"));
        var library = new RecompsLibrary(new RecompsFolderService(new MockFolderClient(RecompsKit.GamesFolder()), _folders, store, Apps));
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") });
        var vm = new RecompsViewModel(library, player);
        var asked = 0;
        vm.BarSettingsRequested += () => asked++;
        await vm.ScanAsync();
        Assert.Equal([RecompsViewModel.SearchId, RecompsViewModel.FolderChipId, RecompsViewModel.SettingsChipId], vm.Bar.Select(b => b.Id));

        vm.Handle(NavCommand.Up);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right);
        vm.Handle(NavCommand.Right); // stops on the last chip
        Assert.Equal(2, vm.BarIndex);
        vm.Handle(NavCommand.Select);
        Assert.Equal(1, asked);

        // Back from Recomps settings (opened from the grid) returns to the grid with the Settings chip highlighted.
        var nav = new LauncherNavigation { RecompsInstalledCheck = () => true };
        nav.SyncFromPath("/recomps");
        nav.GoRecompsSettingsFromGrid();
        Assert.Equal(LauncherScreen.RecompsSettings, nav.Screen);
        nav.Page = new RecompsSettingsViewModel(new RecompsInterfaceStore(Apps));
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Recomps, nav.Screen);
        Assert.True(nav.TakeRecompsSettingsGridReturn());

        // Opened from Store, Recomps, Settings it still returns to the Store page.
        nav.Go(LauncherScreen.RecompsSettings);
        nav.Page = new RecompsSettingsViewModel(new RecompsInterfaceStore(Apps));
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
    }
}

/// <summary>The SDL3 libraries and the release numbers.</summary>
public class Recomps12ReleaseTests
{
    private static string Repo(string file) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), file));

    [Theory]
    [InlineData("libdecor-0-0")]
    [InlineData("libdecor-0-plugin-1-cairo")]
    [InlineData("libfribidi0")]
    [InlineData("libxss1")]
    [InlineData("libxtst6")]
    [InlineData("libxcursor1")]
    [InlineData("libxi6")]
    [InlineData("libxrandr2")]
    [InlineData("libpulse0")]
    [InlineData("libwayland-egl1")]
    [InlineData("libwayland-client0")]
    [InlineData("libwayland-cursor0")]
    [InlineData("libxkbcommon0")]
    [InlineData("libharfbuzz0b")]
    [InlineData("libfreetype6")]
    public void The_image_installs_the_SDL3_library_package(string package)
    {
        Assert.Contains(Repo("image/mkosi.conf").Split('\n').Select(l => l.Trim()), l => l == package);
    }

    [Fact]
    public void The_changelog_lists_only_what_changed_and_the_versions_are_bumped()
    {
        Assert.Contains("ImageVersion=0.6.67", Repo("image/mkosi.conf"));
        Assert.Contains("\"version\": \"1.3\"", Repo("src/Couchbox.Apps.Recomps/app.src.json"));
        var notes = Repo("whats-new/0.6.57.md");
        Assert.DoesNotContain("Nothing else", notes);
        Assert.DoesNotContain("not changed", notes);
        Assert.DoesNotContain("unchanged", notes, StringComparison.OrdinalIgnoreCase);
    }
}
