using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The Update button on Retro Games' Store page, for a box that was installed before arcade.</summary>
public class ArcadeStorePageTests : AppsTestBase
{
    private readonly PinStore _pins;
    private readonly MockAppsClient _client = new();

    public ArcadeStorePageTests()
    {
        _pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        Assert.True(_pins.Create("1234"));
    }

    private AppPageViewModel Page(string arch = "x86_64") =>
        new(TestCatalog.BuildWithArcade().Find("games")!, _client, _pins, Paths, arch);

    private static void Digits(AppPageViewModel vm, string digits)
    {
        foreach (var c in digits)
        {
            Assert.True(vm.HandleText(c.ToString()));
        }
    }

    private static List<InstalledCore> OldCores() =>
        [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes)), new("snes9x_libretro.so", TestCatalog.Sha(TestCatalog.Snes))];

    private static List<InstalledCore> AllCores() => [.. OldCores(), new("mame2010_libretro.so", TestCatalog.Sha(TestCatalog.Mame))];

    private void Installed(List<InstalledCore> cores) =>
        InstalledStore.Write(Paths, [new InstalledApp("games", "1.22.2", "flatpak", "r", "c", cores, DateTimeOffset.UtcNow)]);

    [Fact]
    public void An_install_that_lacks_a_core_the_list_names_offers_update_between_open_and_remove()
    {
        Installed(OldCores());
        var vm = Page();
        Assert.True(vm.NeedsUpdate);
        Assert.Equal(["Open", "Update", "Remove"], vm.Buttons.Select(b => b.Label));
        Assert.Equal(AppPageViewModel.OpenId, vm.FocusId);
        vm.Handle(NavCommand.Down);
        Assert.Equal(AppPageViewModel.UpdateId, vm.FocusId);
    }

    [Fact]
    public void An_install_with_every_core_has_no_update_button()
    {
        Installed(AllCores());
        var vm = Page();
        Assert.False(vm.NeedsUpdate);
        Assert.Equal(["Open", "Remove"], vm.Buttons.Select(b => b.Label));
    }

    [Fact]
    public void A_core_with_another_checksum_than_the_list_counts_as_lacking()
    {
        Installed([.. OldCores(), new("mame2010_libretro.so", new string('0', 64))]);
        Assert.True(Page().NeedsUpdate);
        Installed([.. OldCores(), new("mame2010_libretro.so", TestCatalog.Sha(TestCatalog.Mame).ToUpperInvariant())]);
        Assert.False(Page().NeedsUpdate);
    }

    [Fact]
    public void Nothing_offers_update_when_not_installed_when_the_list_has_no_new_core_or_on_another_kind_of_box()
    {
        Installed([]);
        InstalledStore.Write(Paths, []);
        Assert.Equal(["Install"], Page().Buttons.Select(b => b.Label));
        Installed(OldCores());
        var plain = new AppPageViewModel(TestCatalog.Build().Find("games")!, _client, _pins, Paths, "x86_64");
        Assert.False(plain.NeedsUpdate);
        Assert.Equal(["Open", "Remove"], plain.Buttons.Select(b => b.Label));
        Assert.Empty(Page("aarch64").Buttons);
        Assert.False(Page("aarch64").NeedsUpdate);
    }

    [Fact]
    public async Task Update_asks_for_the_pin_then_runs_the_install_job_with_updating_words()
    {
        Installed(OldCores());
        var vm = Page();
        vm.Activate(AppPageViewModel.UpdateId);
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Equal("Enter your PIN to update Games", vm.Pin!.Prompt);
        Assert.True(vm.Handle(NavCommand.Back));
        Assert.Equal(AppView.Details, vm.View);
        Assert.Empty(_client.Installed);

        vm.Activate(AppPageViewModel.UpdateId);
        Digits(vm, "0000");
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Empty(_client.Installed);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(AppView.Progress, vm.View);
        Assert.Equal(["games"], _client.Installed);
        Assert.Empty(_client.Removed);
        Assert.Equal("Updating Games", vm.Title);
        Assert.True(vm.Updating);

        _client.Step(AppsPhases.Installing, 55);
        await vm.RefreshAsync();
        Assert.Equal("Updating Games", vm.Title);
        Assert.Empty(vm.Buttons);

        Installed(AllCores());
        _client.Finish(true);
        await vm.RefreshAsync();
        Assert.Equal(AppView.Done, vm.View);
        Assert.Equal("Games is up to date.", vm.Title);
        Assert.Equal(["Open"], vm.Buttons.Select(b => b.Label));
    }

    [Fact]
    public async Task A_failed_update_says_so_and_Try_again_asks_for_the_pin_to_update()
    {
        Installed(OldCores());
        var vm = Page();
        vm.Activate(AppPageViewModel.UpdateId);
        Digits(vm, "1234");
        await vm.Work;
        _client.Finish(false);
        await vm.RefreshAsync();
        Assert.Equal(AppView.Failed, vm.View);
        Assert.Equal("Something went wrong", vm.Title);
        vm.Activate(AppPageViewModel.TryAgainId);
        Assert.Equal(AppView.Pin, vm.View);
        Assert.Equal("Enter your PIN to update Games", vm.Pin!.Prompt);
    }

    [Fact]
    public async Task A_refused_update_shows_the_helpers_sentence()
    {
        Installed(OldCores());
        _client.Refuse = AppsResult.Fail(AppsCodes.Space, "Not enough room. Retro Games needs about 3 GB free.");
        var vm = Page();
        vm.Activate(AppPageViewModel.UpdateId);
        Digits(vm, "1234");
        await vm.Work;
        Assert.Equal(AppView.Failed, vm.View);
        Assert.Equal("Not enough room. Retro Games needs about 3 GB free.", vm.FailureText);
    }

    [Fact]
    public async Task A_job_started_elsewhere_on_an_installed_box_reads_as_an_update_and_on_a_fresh_one_as_an_install()
    {
        Installed(OldCores());
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Installing, 30);
        var update = Page();
        await update.RefreshAsync();
        Assert.Equal(AppView.Progress, update.View);
        Assert.Equal("Updating Games", update.Title);

        InstalledStore.Write(Paths, []);
        var fresh = Page();
        await fresh.RefreshAsync();
        Assert.Equal("Installing Games", fresh.Title);
    }

    [Fact]
    public async Task The_store_tile_says_Updating_while_an_installed_games_is_being_updated()
    {
        Installed(OldCores());
        var store = new StoreViewModel(TestCatalog.BuildWithArcade(), _client, Paths, "x86_64");
        Assert.Equal("Installed", store.Tiles.Single(t => t.Id == "games").State);
        _client.StartRunning(AppsJobKinds.Install, "games", AppsPhases.Installing, 10);
        await store.RefreshAsync();
        Assert.Equal("Updating…", store.Tiles.Single(t => t.Id == "games").State);
        InstalledStore.Write(Paths, []);
        await store.RefreshAsync();
        Assert.Equal("Installing…", store.Tiles.Single(t => t.Id == "games").State);
    }
}

/// <summary>Running the install again on a box that already has Retro Games: the emulator stays, the cores are replaced, and a failure puts everything back.</summary>
public class ArcadeUpdateJobTests : AppsTestBase
{
    private const string OldMarker = "old-marker.txt";

    private async Task<AppsJobStatus> RunAsync(AppsCore core)
    {
        var started = await core.StartInstallAsync("games");
        Assert.True(started.Ok, started.Message);
        await core.Work;
        return core.Status;
    }

    private static List<InstalledCore> OldCores() =>
        [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes)), new("snes9x_libretro.so", TestCatalog.Sha(TestCatalog.Snes))];

    // A box with Retro Games as 0.6.33 installed it: the flatpak, two cores, a record naming them.
    private void OldBox()
    {
        System.FlatpakInstalled = true;
        Directory.CreateDirectory(Paths.CoresDir);
        File.WriteAllBytes(Path.Combine(Paths.CoresDir, "fceumm_libretro.so"), TestCatalog.Nes);
        File.WriteAllBytes(Path.Combine(Paths.CoresDir, "snes9x_libretro.so"), TestCatalog.Snes);
        File.WriteAllText(Path.Combine(Paths.CoresDir, OldMarker), "from the old install");
        Directory.CreateDirectory(Paths.SavesDir);
        File.WriteAllText(Path.Combine(Paths.SavesDir, "game.srm"), "a save");
        InstalledStore.Write(Paths, [new InstalledApp("games", "1.22.2", "flatpak", "app/org.libretro.RetroArch/x86_64/stable", TestCatalog.Commit, OldCores(), DateTimeOffset.UtcNow.AddDays(-30))]);
    }

    [Fact]
    public async Task An_update_keeps_the_flatpak_replaces_the_cores_and_writes_the_new_record()
    {
        OldBox();
        var status = await RunAsync(NewCore(TestCatalog.BuildWithArcade()));
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Equal(100, status.Percent);

        Assert.Equal(["fceumm_libretro.so", "mame2010_libretro.so", "snes9x_libretro.so"], Directory.GetFiles(Paths.CoresDir).Select(Path.GetFileName).Order().ToArray());
        Assert.Equal(TestCatalog.Mame, File.ReadAllBytes(Path.Combine(Paths.CoresDir, "mame2010_libretro.so")));
        Assert.False(File.Exists(Path.Combine(Paths.CoresDir, OldMarker)));
        var app = Assert.Single(InstalledStore.Read(Paths));
        Assert.Equal(["fceumm_libretro.so", "mame2010_libretro.so", "snes9x_libretro.so"], app.Cores.Select(c => c.File).Order().ToArray());
        Assert.Equal(TestCatalog.Sha(TestCatalog.Mame), app.Cores.Single(c => c.File == "mame2010_libretro.so").Sha256);
        Assert.Equal("a save", File.ReadAllText(Path.Combine(Paths.SavesDir, "game.srm")));
        Assert.False(Directory.Exists(Paths.StagingDir));

        // The flatpak that was there is never installed again, and never removed.
        var flatpak = System.Calls.Where(c => c.StartsWith("/usr/bin/flatpak", StringComparison.Ordinal)).ToList();
        Assert.DoesNotContain(flatpak, c => c.Contains(" install ") || c.Contains(" uninstall "));
        Assert.True(System.FlatpakInstalled);
        Assert.Contains(System.Calls, c => c.Contains("--strip-components 5") && c.Contains("A/B/C/D/E/mame2010_libretro.so", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Running_the_update_again_is_safe()
    {
        OldBox();
        var core = NewCore(TestCatalog.BuildWithArcade());
        Assert.Equal(AppsJobStates.Done, (await RunAsync(core)).State);
        var first = Assert.Single(InstalledStore.Read(Paths));
        Assert.Equal(AppsJobStates.Done, (await RunAsync(core)).State);
        Assert.Equal(3, Directory.GetFiles(Paths.CoresDir).Length);
        var second = Assert.Single(InstalledStore.Read(Paths));
        Assert.Equal(first.Cores.OrderBy(c => c.File), second.Cores.OrderBy(c => c.File));
        Assert.Equal((first.Commit, first.Ref, first.Version), (second.Commit, second.Ref, second.Version));
        Assert.False(Directory.Exists(Paths.StagingDir));
    }

    [Fact]
    public async Task A_failed_download_or_unpack_leaves_the_old_cores_and_the_record_exactly_as_they_were()
    {
        OldBox();
        var before = File.ReadAllText(Paths.InstalledFile);
        System.TarFails = true;
        var status = await RunAsync(NewCore(TestCatalog.BuildWithArcade()));
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal("Couldn't finish updating Retro Games. Nothing on your box changed. Try again.", status.Message);
        Assert.Equal(AppsSentences.CouldNotUpdate, status.Message);
        Assert.Equal(before, File.ReadAllText(Paths.InstalledFile));
        Assert.Equal("from the old install", File.ReadAllText(Path.Combine(Paths.CoresDir, OldMarker)));
        Assert.Equal(["fceumm_libretro.so", "old-marker.txt", "snes9x_libretro.so"], Directory.GetFiles(Paths.CoresDir).Select(Path.GetFileName).Order().ToArray());
        Assert.True(System.FlatpakInstalled);
    }

    [Fact]
    public async Task A_failure_after_the_new_cores_were_placed_brings_the_old_ones_back()
    {
        OldBox();
        var before = File.ReadAllText(Paths.InstalledFile);
        System.ChownFails = true;
        var status = await RunAsync(NewCore(TestCatalog.BuildWithArcade()));
        Assert.Equal(AppsJobStates.Failed, status.State);
        Assert.Equal(AppsSentences.CouldNotUpdate, status.Message);
        Assert.Equal(before, File.ReadAllText(Paths.InstalledFile));
        Assert.Equal(["fceumm_libretro.so", "old-marker.txt", "snes9x_libretro.so"], Directory.GetFiles(Paths.CoresDir).Select(Path.GetFileName).Order().ToArray());
        Assert.Equal("from the old install", File.ReadAllText(Path.Combine(Paths.CoresDir, OldMarker)));
        Assert.False(Directory.Exists(Paths.StagingDir));
        Assert.True(System.FlatpakInstalled);
    }

    [Fact]
    public async Task A_fresh_install_gets_all_three_cores_and_a_failure_there_still_says_installing()
    {
        var status = await RunAsync(NewCore(TestCatalog.BuildWithArcade()));
        Assert.Equal(AppsJobStates.Done, status.State);
        Assert.Equal(3, Directory.GetFiles(Paths.CoresDir).Length);
        Assert.Equal(3, Assert.Single(InstalledStore.Read(Paths)).Cores.Count);

        InstalledStore.Write(Paths, []);
        Directory.Delete(Paths.CoresDir, true);
        System.ChownFails = true;
        var failed = await RunAsync(NewCore(TestCatalog.BuildWithArcade()));
        Assert.Equal(AppsSentences.CouldNotInstall, failed.Message);
        Assert.False(Directory.Exists(Paths.CoresDir));
        Assert.Empty(InstalledStore.Read(Paths));
    }

    [Fact]
    public async Task An_update_needs_room_only_for_the_cores_while_a_fresh_install_needs_all_of_it()
    {
        // 21 GiB free of 200: a fresh install (3 GB) would leave under the 20 GiB reserve; an update (the cores only) leaves plenty.
        System.Free = 21L * 1024 * 1024 * 1024;
        var fresh = await NewCore(TestCatalog.BuildWithArcade()).StartInstallAsync("games");
        Assert.False(fresh.Ok);
        Assert.Equal(AppsCodes.Space, fresh.Code);

        OldBox();
        var core = NewCore(TestCatalog.BuildWithArcade());
        Assert.Equal(AppsJobStates.Done, (await RunAsync(core)).State);
    }

    [Fact]
    public void A_helper_that_stopped_in_the_middle_of_an_update_finds_its_cores_again_when_it_starts()
    {
        Directory.CreateDirectory(Path.Combine(Paths.StagingDir, "old-cores"));
        File.WriteAllText(Path.Combine(Paths.StagingDir, "old-cores", "fceumm_libretro.so"), "old");
        Assert.False(Directory.Exists(Paths.CoresDir));
        NewCore(TestCatalog.BuildWithArcade()).SweepStaging();
        Assert.Equal("old", File.ReadAllText(Path.Combine(Paths.CoresDir, "fceumm_libretro.so")));
        Assert.False(Directory.Exists(Paths.StagingDir));

        // With the real cores there, whatever was set aside is just thrown away.
        Directory.CreateDirectory(Path.Combine(Paths.StagingDir, "old-cores"));
        File.WriteAllText(Path.Combine(Paths.StagingDir, "old-cores", "other"), "stale");
        NewCore(TestCatalog.BuildWithArcade()).SweepStaging();
        Assert.False(File.Exists(Path.Combine(Paths.CoresDir, "other")));
        Assert.False(Directory.Exists(Paths.StagingDir));
    }

    [Fact]
    public async Task On_a_pi_the_update_is_refused_as_ever()
    {
        OldBox();
        System.Arch = "aarch64";
        var result = await NewCore(TestCatalog.BuildWithArcade()).StartInstallAsync("games");
        Assert.False(result.Ok);
        Assert.Equal(AppsCodes.Arch, result.Code);
        Assert.Equal(AppsSentences.PcsOnly, result.Message);
    }
}
