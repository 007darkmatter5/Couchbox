using System.Text.Json;
using Couchbox.Apps.Steam;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Diagnostics;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The download-state parser: every StateFlags case the S0 spike proved.</summary>
public class SteamDownloadStateTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-steamdl-");

    public void Dispose() => _dir.Delete(true);

    private static string Acf(long flags, string appId = "570", string extra = "") =>
        "\"AppState\"\n{\n\t\"appid\"\t\t\"" + appId + "\"\n\t\"name\"\t\t\"Some Game\"\n\t\"StateFlags\"\t\t\"" + flags + "\"\n" + extra + "}\n";

    private SteamDownloadState Read(params (string Id, long Flags)[] manifests)
    {
        foreach (var (id, flags) in manifests)
        {
            File.WriteAllText(Path.Combine(_dir.FullName, $"appmanifest_{id}.acf"), Acf(flags, id, "\t\"BytesToDownload\"\t\t\"1000\"\n\t\"BytesDownloaded\"\t\t\"250\"\n"));
        }

        return SteamDownloads.Read(_dir.FullName);
    }

    [Theory]
    [InlineData(4L, false, false)]            // fully installed
    [InlineData(6L, false, false)]            // installed + update required: queued, not downloading
    [InlineData(1026L, true, false)]          // update started
    [InlineData(1538L, false, true)]          // paused (1024 + 512 + 2)
    [InlineData(1048578L, true, false)]       // downloading + update required
    [InlineData(131076L, false, false)]       // validating: not a download
    [InlineData(2097154L, true, false)]       // staging
    [InlineData(4194304L, true, false)]       // committing
    [InlineData(262148L, true, false)]        // adding files
    [InlineData(524290L, true, false)]        // preallocating
    [InlineData(260L, true, false)]           // update running
    [InlineData(512L, false, true)]           // paused alone
    [InlineData(1L, false, false)]            // uninstalled
    public void Each_flag_value_is_downloading_paused_or_neither_exactly_as_the_spike_found(long flags, bool downloading, bool paused)
    {
        var state = Read(("570", flags));
        Assert.Equal(downloading, state.Downloading);
        Assert.Equal(paused, state.Paused);
    }

    [Fact]
    public void Validating_is_listed_but_is_not_a_download_and_a_bare_update_required_is_queued()
    {
        var validating = Assert.Single(Read(("1", 131076)).Apps);
        Assert.True(validating.Validating);
        Assert.False(validating.Active);
        var queued = Assert.Single(Read(("2", 6)).Apps, a => a.AppId == "2");
        Assert.True(queued.Queued);
        Assert.False(queued.Active);
    }

    [Fact]
    public void One_active_app_among_installed_ones_is_a_download_and_the_bytes_are_read()
    {
        var state = Read(("10", 4), ("20", 1048578), ("30", 4));
        Assert.True(state.Downloading);
        var app = Assert.Single(state.Apps);
        Assert.Equal("20", app.AppId);
        Assert.Equal(1000, app.BytesToDownload);
        Assert.Equal(250, app.BytesDownloaded);
    }

    [Fact]
    public void A_paused_app_next_to_an_active_one_is_still_a_download()
    {
        var state = Read(("10", 1538), ("20", 1048578));
        Assert.True(state.Downloading);
        Assert.False(state.Paused);
    }

    [Fact]
    public void A_missing_folder_an_empty_one_and_junk_files_mean_no_download()
    {
        Assert.False(SteamDownloads.Read(Path.Combine(_dir.FullName, "nope")).Downloading);
        Assert.False(SteamDownloads.Read(_dir.FullName).Downloading);
        File.WriteAllText(Path.Combine(_dir.FullName, "appmanifest_1.acf"), "not vdf at all");
        File.WriteAllText(Path.Combine(_dir.FullName, "appmanifest_2.acf"), Acf(0).Replace("\"0\"", "\"abc\""));
        File.WriteAllText(Path.Combine(_dir.FullName, "other.acf"), Acf(1048576));
        File.WriteAllText(Path.Combine(_dir.FullName, "appmanifest_3.acf"), new string('x', 70_000));
        Assert.False(SteamDownloads.Read(_dir.FullName).Downloading);
    }

    [Fact]
    public void The_manifest_text_parses_flags_name_and_ids()
    {
        var parsed = SteamDownloads.ParseManifest(Acf(1048578, "440"));
        Assert.NotNull(parsed);
        Assert.Equal("440", parsed!.AppId);
        Assert.Equal("Some Game", parsed.Name);
        Assert.Equal(1048578, parsed.Flags);
        Assert.Null(SteamDownloads.ParseManifest("\"AppState\" { }"));
    }
}

public class SteamFilesTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-steamfiles-");

    public SteamFilesTests()
    {
        Apps = new AppsPaths { AppsDir = Path.Combine(_dir.FullName, "apps") };
        Library = Path.Combine(_dir.FullName, "lib");
    }

    private AppsPaths Apps { get; }

    private string Library { get; }

    public void Dispose() => _dir.Delete(true);

    [Fact]
    public void The_steam_home_is_its_own_folder_on_the_data_partition_and_flatpak_keeps_the_data_under_it()
    {
        Assert.Equal(Path.Combine(Apps.AppsDir, "steam", "home"), SteamApp.HomeDir(Apps));
        Assert.Equal(Path.Combine(Apps.AppsDir, "steam", "home", ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"), SteamApp.SteamRoot(Apps));
        Assert.Equal("/mnt/steam-library", SteamApp.LibraryDir);
        Assert.Equal("unix:path=/run/user/988/bus", SteamApp.SessionBus("/run/user/988"));
    }

    [Fact]
    public void A_first_start_writes_both_library_files_naming_mnt_steam_library()
    {
        SteamApp.PreseedLibrary(Apps, Library);
        var inner = File.ReadAllText(Path.Combine(Library, "steamapps", "libraryfolder.vdf"));
        Assert.Contains("\"libraryfolder\"", inner);
        Assert.Contains("\"contentid\"\t\t\"4242424242\"", inner);
        var list = File.ReadAllText(SteamApp.LibraryFoldersFile(Apps));
        Assert.Contains("\"libraryfolders\"", list);
        Assert.Contains("\"path\"\t\t\"" + Library + "\"", list);
        Assert.Contains("\"path\"\t\t\"" + SteamApp.SteamRoot(Apps) + "\"", list);
        Assert.Contains("\"1\"", list);
    }

    [Fact]
    public void The_real_default_points_at_mnt_steam_library()
    {
        var text = SteamApp.LibraryFoldersVdf(Apps, SteamApp.LibraryDir);
        Assert.Contains("\"path\"\t\t\"/mnt/steam-library\"", text);
        Assert.Contains("\"label\"\t\t\"Couchbox games\"", text);
    }

    [Fact]
    public void A_list_steam_already_wrote_with_our_library_is_left_exactly_alone()
    {
        SteamApp.PreseedLibrary(Apps, Library);
        var list = SteamApp.LibraryFoldersFile(Apps);
        var written = File.ReadAllText(list) + "\t\"extra\"\t\t\"steam was here\"\n";
        File.WriteAllText(list, written);
        SteamApp.PreseedLibrary(Apps, Library);
        Assert.Equal(written, File.ReadAllText(list));
    }

    [Fact]
    public void A_list_without_our_library_gets_it_as_the_next_number_and_keeps_everything_else()
    {
        var list = SteamApp.LibraryFoldersFile(Apps);
        Directory.CreateDirectory(Path.GetDirectoryName(list)!);
        File.WriteAllText(list, "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"/x/Steam\"\n\t}\n\t\"3\"\n\t{\n\t\t\"path\"\t\t\"/y\"\n\t}\n}\n");
        SteamApp.PreseedLibrary(Apps, Library);
        var text = File.ReadAllText(list);
        Assert.Contains("\"path\"\t\t\"/x/Steam\"", text);
        Assert.Contains("\"path\"\t\t\"/y\"", text);
        Assert.Contains("\t\"4\"\n\t{\n\t\t\"path\"\t\t\"" + Library + "\"", text);
        Assert.EndsWith("}\n", text);
    }

    [Fact]
    public void A_library_folder_vdf_that_exists_is_not_rewritten()
    {
        var inner = Path.Combine(Library, "steamapps", "libraryfolder.vdf");
        Directory.CreateDirectory(Path.GetDirectoryName(inner)!);
        File.WriteAllText(inner, "steam's own");
        SteamApp.PreseedLibrary(Apps, Library);
        Assert.Equal("steam's own", File.ReadAllText(inner));
    }

    [Fact]
    public void A_library_that_cannot_be_written_only_logs_and_never_throws()
    {
        var log = new List<string>();
        var blocked = Path.Combine(_dir.FullName, "file");
        File.WriteAllText(blocked, "x");
        SteamApp.PreseedLibrary(Apps, Path.Combine(blocked, "inside"), log.Add);
        Assert.Contains(log, l => l.StartsWith("couchbox-steam: could not set up", StringComparison.Ordinal));
    }

    [Fact]
    public void Signed_in_is_a_most_recent_user_in_loginusers_and_nothing_else()
    {
        Assert.False(SteamApp.IsSignedIn(Apps));
        var file = SteamApp.LoginUsersFile(Apps);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "\"users\"\n{\n\t\"7656\"\n\t{\n\t\t\"AccountName\"\t\t\"x\"\n\t\t\"MostRecent\"\t\t\"0\"\n\t}\n}\n");
        Assert.False(SteamApp.IsSignedIn(Apps));
        File.WriteAllText(file, "\"users\"\n{\n\t\"7656\"\n\t{\n\t\t\"MostRecent\"\t\t\"1\"\n\t}\n}\n");
        Assert.True(SteamApp.IsSignedIn(Apps));
    }
}

public class SteamStorageTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-steamstore-");

    public void Dispose() => _dir.Delete(true);

    [Theory]
    [InlineData(0L, "0.0 GB")]
    [InlineData(1_500_000_000L, "1.5 GB")]
    [InlineData(42_300_000_000L, "42.3 GB")]
    [InlineData(250_000_000_000L, "250 GB")]
    public void Sizes_are_in_gigabytes_with_one_decimal_until_a_hundred(long bytes, string text) => Assert.Equal(text, SteamStorage.Gigabytes(bytes));

    [Fact]
    public void The_lines_say_free_space_what_steam_uses_and_the_folder()
    {
        var info = new SteamStorageInfo(42_300_000_000, 58_000_000_000, 12_300_000_000, true);
        Assert.Equal("Free space: 42.3 GB of 58.0 GB", SteamStorage.FreeLine(info));
        Assert.Equal("Steam is using 12.3 GB", SteamStorage.UsingLine(info));
        Assert.Equal("Steam is using 0.0 GB", SteamStorage.UsingLine(info with { UsedByLibraryBytes = 0 }));
        Assert.Equal("Steam is using 5.0 GB or more", SteamStorage.UsingLine(info with { UsedByLibraryBytes = 5_000_000_000, Counted = false }));
        Assert.Equal("Steam is using: checking…", SteamStorage.UsingLine(null));
        Assert.Equal("Steam is using: not available", SteamStorage.UsingLine(SteamStorageInfo.Unknown));
        Assert.Equal("Free space: not available", SteamStorage.FreeLine(SteamStorageInfo.Unknown));
        Assert.Equal("Games are kept in /mnt/steam-library", SteamStorage.LibraryLine("/mnt/steam-library"));
    }

    [Fact]
    public void Used_adds_every_file_under_the_folder_and_ignores_links()
    {
        Directory.CreateDirectory(Path.Combine(_dir.FullName, "steamapps", "common", "Game"));
        File.WriteAllBytes(Path.Combine(_dir.FullName, "steamapps", "a.bin"), new byte[1000]);
        File.WriteAllBytes(Path.Combine(_dir.FullName, "steamapps", "common", "Game", "b.bin"), new byte[2500]);
        File.CreateSymbolicLink(Path.Combine(_dir.FullName, "link.bin"), Path.Combine(_dir.FullName, "steamapps", "a.bin"));
        var (bytes, counted) = SteamStorage.Used(_dir.FullName);
        Assert.Equal(3500, bytes);
        Assert.True(counted);
    }

    [Fact]
    public void An_empty_or_missing_library_is_zero_and_a_time_limit_says_or_more()
    {
        Assert.Equal((0L, true), SteamStorage.Used(_dir.FullName));
        Assert.Equal((0L, true), SteamStorage.Used(Path.Combine(_dir.FullName, "nope")));
        File.WriteAllBytes(Path.Combine(_dir.FullName, "x"), new byte[10]);
        var (_, counted) = SteamStorage.Used(_dir.FullName, limit: TimeSpan.FromSeconds(-1));
        Assert.False(counted);
    }

    [Fact]
    public void The_disk_numbers_come_from_the_folders_own_disk_and_a_missing_folder_is_unknown()
    {
        var (free, total) = SteamStorage.Disk(_dir.FullName);
        Assert.True(total > 0 && free >= 0 && free <= total);
        Assert.Equal((-1L, -1L), SteamStorage.Disk(Path.Combine(_dir.FullName, "nope")));
        var measured = SteamStorage.Measure(_dir.FullName);
        Assert.True(measured.Counted);
    }
}

public class SteamPagesTests
{
    [Fact]
    public void The_tip_is_short_says_scan_the_QR_code_and_warns_gently_about_adult_accounts()
    {
        Assert.Contains("scan the QR code with the Steam app on your phone", SteamPageModel.QrText);
        Assert.Contains("family or child account", SteamPageModel.AccountText);
        Assert.Contains("adult account", SteamPageModel.AccountText);
        Assert.True(SteamPageModel.QrText.Length + SteamPageModel.AccountText.Length < 260);
    }

    [Fact]
    public void The_tip_buttons_work_with_a_controller_or_remote_and_open_starts_steam()
    {
        var model = new SteamPageModel();
        var opened = 0;
        var cancelled = 0;
        model.OpenRequested += () => opened++;
        model.CancelRequested += () => cancelled++;
        Assert.Equal(SteamPageModel.OpenId, model.FocusId);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(SteamPageModel.NotNowId, model.FocusId);
        Assert.True(model.Handle(NavCommand.Select));
        Assert.Equal((0, 1), (opened, cancelled));
        Assert.True(model.Handle(NavCommand.Up));
        Assert.True(model.Handle(NavCommand.Select));
        Assert.Equal((1, 1), (opened, cancelled));
        Assert.True(model.Handle(NavCommand.Up));
        Assert.Equal(SteamPageModel.OpenId, model.FocusId);
        // Back and Home belong to the launcher.
        Assert.False(model.Handle(NavCommand.Back));
        Assert.False(model.Handle(NavCommand.Home));
        model.Activate(SteamPageModel.NotNowId);
        Assert.Equal(2, cancelled);
    }

    [Fact]
    public void The_settings_page_is_free_space_using_the_folder_the_updates_row_and_the_two_1_1_choices()
    {
        var model = new SteamSettingsPageModel(() => new SteamStorageInfo(40_000_000_000, 58_000_000_000, 7_000_000_000, true), libraryDir: "/mnt/steam-library");
        Assert.Equal(3, model.Lines.Count);
        Assert.Equal(["Updates: Up to date", "Keep Steam running for faster game launches: Off", "Games on Home"], model.Buttons.Select(b => b.Label));
        Assert.Equal("Steam is using: checking…", model.Lines[1]);
        Assert.Equal("Games are kept in /mnt/steam-library", model.Lines[2]);
    }

    [Fact]
    public async Task Once_counted_the_page_says_free_space_and_how_much_steam_is_using()
    {
        var model = new SteamSettingsPageModel(() => new SteamStorageInfo(40_000_000_000, 58_000_000_000, 7_000_000_000, true));
        var changed = 0;
        model.Changed += () => changed++;
        await model.LoadAsync();
        Assert.Equal(1, changed);
        Assert.Equal("Free space: 40.0 GB of 58.0 GB", model.Lines[0]);
        Assert.Equal("Steam is using 7.0 GB", model.Lines[1]);
    }

    [Fact]
    public void Ok_on_the_updates_row_opens_the_updates_screen_and_back_is_the_launchers()
    {
        var model = new SteamSettingsPageModel(() => SteamStorageInfo.Unknown);
        var updates = 0;
        model.UpdatesRequested += () => updates++;
        Assert.True(model.Handle(NavCommand.Select));
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(1, updates);
        Assert.False(model.Handle(NavCommand.Back));
        model.Activate(SteamSettingsPageModel.UpdatesId);
        Assert.Equal(2, updates);
    }

    [Fact]
    public void The_updates_row_says_why_an_update_is_waiting()
    {
        var model = new SteamSettingsPageModel(() => SteamStorageInfo.Unknown, () => new PendingAppUpdate("steam", "Steam", "new version"));
        Assert.StartsWith("Updates: ", model.Buttons[0].Label);
        Assert.DoesNotContain("Up to date", model.Buttons[0].Label);
    }
}

public class SteamNavigationTests
{
    private static readonly LauncherNavigation.PieceAppInfo SteamPiece = new("steam", "Steam", "/steam");

    private static (LauncherNavigation Nav, PinSession Pin) Make()
    {
        var pin = new PinSession();
        var nav = new LauncherNavigation(pin) { PieceAppsSource = () => [SteamPiece] };
        nav.RefreshPieceApps();
        return (nav, pin);
    }

    [Fact]
    public void Steam_has_a_home_tile_once_installed_and_it_opens_the_steam_page()
    {
        var (nav, _) = Make();
        Assert.Contains("steam", nav.Tiles);
        nav.FocusTile(nav.Tiles.ToList().IndexOf("steam"));
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        Assert.Equal("/steam", nav.Path);
    }

    [Fact]
    public void No_steam_tile_without_the_app()
    {
        var nav = new LauncherNavigation(new PinSession()) { PieceAppsSource = () => [] };
        nav.RefreshPieceApps();
        Assert.DoesNotContain("steam", nav.Tiles);
    }

    [Fact]
    public void Steam_settings_ask_for_the_pin_and_are_not_a_box_settings_entry()
    {
        var (nav, pin) = Make();
        Assert.DoesNotContain("steam", LauncherNavigation.MenuEntries);
        nav.OpenPieceAppSettings("steam");
        Assert.Equal(LauncherScreen.PieceAppSettings, nav.Screen);
        Assert.Equal("/steam/settings", nav.Path);
        Assert.True(nav.NeedsPin);
        pin.Unlock();
        Assert.True(nav.NeedsPin);
    }

    [Fact]
    public void Back_from_steam_settings_returns_to_steams_store_page_never_to_the_page_that_starts_steam()
    {
        var (nav, pin) = Make();
        pin.Unlock();
        nav.OpenPieceAppSettings("steam");
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
        Assert.Equal("steam", nav.StoreAppId);
        Assert.True(nav.TakeSteamSettingsReturn());
        Assert.False(nav.TakeSteamSettingsReturn());
    }

    [Fact]
    public void Back_with_the_pin_pad_showing_also_returns_to_the_store_page()
    {
        var (nav, _) = Make();
        nav.OpenPieceAppSettings("steam");
        Assert.True(nav.NeedsPin);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.StoreApp, nav.Screen);
    }

    [Fact]
    public void The_updates_row_goes_to_the_generic_screen_and_back_lands_on_steam_settings_with_the_row_highlighted()
    {
        var (nav, pin) = Make();
        pin.Unlock();
        nav.OpenPieceAppSettings("steam");
        nav.OpenAppUpdates("steam");
        Assert.Equal(LauncherScreen.AppUpdates, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.PieceAppSettings, nav.Screen);
        Assert.Equal("/steam/settings", nav.Path);
        Assert.True(nav.TakeSteamSettingsUpdatesReturn());
    }

    [Fact]
    public void Another_piece_apps_settings_still_return_to_the_app()
    {
        var other = new LauncherNavigation.PieceAppInfo("weather", "Weather", "/weather");
        var pin = new PinSession();
        var nav = new LauncherNavigation(pin) { PieceAppsSource = () => [SteamPiece, other] };
        nav.RefreshPieceApps();
        pin.Unlock();
        nav.OpenPieceAppSettings("weather");
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
    }

    [Fact]
    public void When_steam_is_over_or_hidden_home_shows_with_its_tile_highlighted_and_only_from_its_own_page()
    {
        var (nav, _) = Make();
        nav.OpenPieceApp("steam");
        nav.PieceAppClosed("steam", "Steam didn't open. Try again.");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal("steam", nav.FocusId);
        Assert.Equal("Steam didn't open. Try again.", nav.Notice);

        // A person who already went elsewhere is not pulled back.
        nav.Go(LauncherScreen.Settings);
        nav.PieceAppClosed("steam", null);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
    }

    [Fact]
    public void An_address_for_steam_without_the_app_goes_home()
    {
        var nav = new LauncherNavigation(new PinSession()) { PieceAppsSource = () => [] };
        nav.SyncFromPath("/steam");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        nav.SyncFromPath("/steam/settings");
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }
}

public class SteamStoreTests
{
    private static Catalog Real()
    {
        var path = Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json");
        return Catalog.Load(path);
    }

    private static AppsPaths Paths => new() { AppsDir = Path.Combine(Path.GetTempPath(), "cbx-steam-store-" + Guid.NewGuid().ToString("N")) };

    [Fact]
    public void The_store_entry_is_pc_only_flatpak_steam_pinned_to_a_full_commit_with_tile_hints()
    {
        var steam = Real().Find("steam");
        Assert.NotNull(steam);
        Assert.Equal("flatpak", steam!.Kind);
        Assert.Equal(["x86_64"], steam.Architectures);
        Assert.True(steam.SupportsArch("x86_64"));
        Assert.False(steam.SupportsArch("aarch64"));
        Assert.Equal("app/com.valvesoftware.Steam/x86_64/stable", steam.Flatpak!.Ref);
        Assert.Equal("com.valvesoftware.Steam", steam.Flatpak.AppId);
        Assert.Equal("flathub", steam.Flatpak.Remote);
        Assert.Matches("^[0-9a-f]{64}$", steam.Flatpak.Commit!);
        Assert.Equal("gamepad", steam.Tile!.Icon);
        Assert.True(steam.NeedBytes >= 5_000_000_000);
    }

    [Fact]
    public void On_a_pi_steam_is_not_listed_in_the_store_and_on_a_pc_it_is()
    {
        var client = new MockAppsClient();
        var pi4 = new StoreViewModel(Real(), client, Paths, "aarch64");
        Assert.DoesNotContain("steam", pi4.Tiles.Select(t => t.Id));
        var pc = new StoreViewModel(Real(), client, Paths, "x86_64");
        Assert.Contains("steam", pc.Tiles.Select(t => t.Id));
    }

    [Fact]
    public void On_a_pi_the_steam_page_offers_nothing_and_says_not_for_this_box()
    {
        var vm = new AppPageViewModel(Real().Find("steam")!, new MockAppsClient(), new PinStore(new PinPaths { Directory = Path.Combine(Path.GetTempPath(), "cbx-steam-pin-" + Guid.NewGuid().ToString("N")) }), Paths, "aarch64");
        Assert.False(vm.Supported);
        Assert.Empty(vm.Buttons);
        Assert.Equal("Steam isn't available for this box.", vm.UnsupportedText);
    }

    [Fact]
    public void The_steam_page_opens_its_piece_has_settings_behind_the_pin_and_says_what_stays_on_removal()
    {
        var vm = new AppPageViewModel(Real().Find("steam")!, new MockAppsClient(), new PinStore(new PinPaths { Directory = Path.Combine(Path.GetTempPath(), "cbx-steam-pin-" + Guid.NewGuid().ToString("N")) }), Paths, "x86_64");
        Assert.True(vm.OpensPieceApp);
        Assert.True(vm.HasSettings);
        Assert.Equal(LauncherScreen.PieceAppSettings, vm.SettingsScreen);
        Assert.Equal("Your Steam sign-in and your games stay on this box.", vm.ConfirmText);
    }

    [Fact]
    public void An_open_steam_is_never_updated_or_removed_under_the_person()
    {
        Assert.Equal("Steam is open. Close it first, then try again.", AppPageViewModel.SteamIsOpenText);
        Assert.Equal("Steam is open. Close it first, then try again.", AppUpdatePageModel.SteamOpenText);
    }

    [Fact]
    public void The_built_in_copy_of_the_catalog_is_the_same_file_as_the_source_one()
    {
        var root = CollectorHarness.RepoRoot();
        Assert.Equal(File.ReadAllText(Path.Combine(root, "store/catalog.json")), File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/couchbox/store/catalog.json")));
    }

    [Fact]
    public void The_piece_manifest_names_steam_the_two_routes_and_stays_on_the_current_api()
    {
        var root = CollectorHarness.RepoRoot();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "src/Couchbox.Apps.Steam/app.src.json")));
        var json = doc.RootElement;
        Assert.Equal("steam", json.GetProperty("id").GetString());
        Assert.Equal("1.1", json.GetProperty("version").GetString());
        Assert.Equal(["/steam", "/steam/settings"], json.GetProperty("routes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.True(json.GetProperty("compat").GetInt32() <= AppApiNumber);
    }

    private static int AppApiNumber => Couchbox.Launcher.Apps.Host.AppApi.Current;
}

public class SteamSettingsGamesListTests
{
    private static SteamGame G(string id, string name) => new(id, name, "/mnt/steam-library", null);

    [Fact]
    public void The_games_list_is_opened_from_its_row_scrolls_toggles_and_Back_returns_to_the_row()
    {
        var shown = new Dictionary<string, bool>();
        var games = Enumerable.Range(1, 10).Select(i => G(i.ToString(), "Game " + i)).ToList();
        var model = new SteamSettingsPageModel(() => new SteamStorageInfo(1, 2, 0, true), libraryDir: "/mnt/steam-library", games: () => games,
            isShown: id => shown.GetValueOrDefault(id, true), setShown: (id, on) => shown[id] = on);
        Assert.Equal(SteamSettingsPageModel.UpdatesId, model.FocusId);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(SteamSettingsPageModel.KeepId, model.FocusId);
        Assert.Equal(SteamSettingsPageModel.KeepNote, model.Note);
        Assert.True(model.Handle(NavCommand.Down));
        Assert.Equal(SteamSettingsPageModel.GamesId, model.FocusId);
        Assert.True(model.Handle(NavCommand.Select));
        Assert.True(model.ShowingGames);
        Assert.Equal(SteamSettingsPageModel.RowsShown, model.Buttons.Count);
        Assert.Equal("Game 1 · Show on Home: Yes", model.Buttons[0].Label);
        for (var i = 0; i < 8; i++)
        {
            model.Handle(NavCommand.Down);
        }

        Assert.Equal("g:9", model.FocusId);
        Assert.Contains("9 of 10", model.Lines);
        Assert.Contains(model.Buttons, b => b.Id == "g:9");
        model.Handle(NavCommand.Select);
        Assert.False(shown["9"]);
        Assert.Contains(model.Buttons, b => b.Label == "Game 9 · Show on Home: No");
        Assert.True(model.Handle(NavCommand.Back));
        Assert.False(model.ShowingGames);
        Assert.Equal(SteamSettingsPageModel.GamesId, model.FocusId);
        Assert.False(model.Handle(NavCommand.Back));
    }

    [Fact]
    public void With_no_games_the_list_says_so_in_plain_words_and_Back_still_returns()
    {
        var model = new SteamSettingsPageModel(() => new SteamStorageInfo(1, 2, 0, true), libraryDir: "/mnt/steam-library");
        model.Activate(SteamSettingsPageModel.GamesId);
        Assert.True(model.ShowingGames);
        Assert.Equal([SteamSettingsPageModel.NoGamesText], model.Lines);
        Assert.Empty(model.Buttons);
        Assert.True(model.Handle(NavCommand.Select));
        Assert.True(model.Handle(NavCommand.Back));
        Assert.False(model.ShowingGames);
    }

    [Fact]
    public void The_keep_running_row_reads_On_or_Off_and_pressing_it_flips_the_choice()
    {
        var on = false;
        var model = new SteamSettingsPageModel(() => new SteamStorageInfo(1, 2, 0, true), libraryDir: "/mnt/steam-library", keepRunning: () => on, setKeepRunning: v => on = v);
        Assert.Equal("Keep Steam running for faster game launches: Off", model.Buttons[1].Label);
        model.Activate(SteamSettingsPageModel.KeepId);
        Assert.True(on);
        Assert.Equal("Keep Steam running for faster game launches: On", model.Buttons[1].Label);
    }
}
