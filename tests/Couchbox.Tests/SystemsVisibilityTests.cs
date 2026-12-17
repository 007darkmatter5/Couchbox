using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Hardware;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A switched-off system is invisible everywhere in Retro Games (grid, filter, search, launch); switching it on shows its games at once, with no rescan.</summary>
public class SystemsVisibilityTests : GamesScreenBase
{
    private readonly SwappableSource _source = new("pi4");

    // On the Pi 4 fixture SNES and Arcade are Cautioned (off by default), NES is Works (on).
    private async Task<(SystemSwitches Switches, GameLibrary Library)> Setup(string fixture = "pi4")
    {
        _source.Fixture = fixture;
        var hw = new HardwareService(new HardwareStore(new HardwarePaths { StateDir = Path.Combine(Tmp.FullName, "hw") }), _source, log: _ => { });
        await hw.RunAsync();
        var lib = Library();
        var switches = new SystemSwitches(() => lib.ChipSystems, hw, HwFx.Needs, new SystemSwitchStore(Games));
        return (switches, lib);
    }

    private static string[] Titles(GamesViewModel vm) => vm.Games.Select(g => g.Title).ToArray();

    [Fact]
    public async Task A_system_that_starts_off_has_no_games_no_chip_and_no_search_hits()
    {
        FourGames();
        var (switches, lib) = await Setup();
        var vm = new GamesViewModel(lib, Player, switches: switches);
        await vm.ScanAsync();

        // SNES is Cautioned on a Pi 4 and so off: only the NES games, no SNES chip, and a search for a SNES game finds nothing.
        Assert.Equal(["Contra", "Metroid"], Titles(vm));
        Assert.Equal(["Search", "All", "NES", "Controls", "View", "ROMs folder", "Games library", "Settings"], vm.Bar.Select(b => b.Label));
        foreach (var c in "zelda")
        {
            vm.HandleText(c.ToString());
        }

        Assert.Empty(vm.Games);
        Assert.True(vm.ShowBar);
    }

    [Fact]
    public async Task On_a_box_where_everything_works_all_the_games_and_chips_show()
    {
        FourGames();
        var (switches, lib) = await Setup("geekom");
        var vm = new GamesViewModel(lib, Player, switches: switches);
        await vm.ScanAsync();
        Assert.Equal(["Contra", "Metroid", "Super Mario World", "Zelda"], Titles(vm));
        Assert.Equal(["Search", "All", "NES", "SNES", "Controls", "View", "ROMs folder", "Games library", "Settings"], vm.Bar.Select(b => b.Label));
    }

    [Fact]
    public async Task A_switched_off_system_cannot_be_chosen_as_the_filter_even_by_a_stale_click()
    {
        FourGames();
        var (switches, lib) = await Setup("geekom");
        var vm = new GamesViewModel(lib, Player, switches: switches);
        await vm.ScanAsync();
        var snesChip = vm.Bar.ToList().FindIndex(b => b.Id == "snes");
        vm.ActivateBar(snesChip);
        Assert.Equal("snes", vm.SystemFilter);
        Assert.Equal(["Super Mario World", "Zelda"], Titles(vm));

        // Switch SNES off while its chip is the filter: the filter is dropped and only the NES games show.
        switches.Set("snes", false);
        vm.RefreshVisibility();
        Assert.Null(vm.SystemFilter);
        Assert.Equal(["Contra", "Metroid"], Titles(vm));
        Assert.DoesNotContain(vm.Bar, b => b.Id == "snes");
    }

    [Fact]
    public async Task Switching_on_shows_the_games_at_once_with_no_rescan_and_switching_off_hides_them_again()
    {
        FourGames();
        var (switches, lib) = await Setup();
        var vm = new GamesViewModel(lib, Player, switches: switches);
        await vm.ScanAsync();
        Assert.Equal(["Contra", "Metroid"], Titles(vm));

        // Prove there is no rescan: the files are gone from disk before the switch is turned on.
        Directory.Delete(Path.Combine(Tmp.FullName, "shares"), true);
        Assert.True(switches.Set("snes", true));
        vm.RefreshVisibility();
        Assert.Equal(["Super Mario World", "Zelda"], Titles(vm).Where(t => t is "Zelda" or "Super Mario World").Order());
        Assert.Contains(vm.Bar, b => b.Id == "snes");

        Assert.True(switches.Set("snes", false));
        vm.RefreshVisibility();
        Assert.Equal([], Titles(vm).Where(t => t is "Zelda" or "Super Mario World"));
        Assert.DoesNotContain(vm.Bar, b => b.Id == "snes");
    }

    [Fact]
    public async Task Opening_the_Games_page_right_after_a_switch_uses_the_scan_it_has_and_does_not_look_again()
    {
        FourGames();
        var (switches, lib) = await Setup();
        var first = new GamesViewModel(lib, Player, switches: switches);
        await first.ScanAsync();
        Directory.Delete(Path.Combine(Tmp.FullName, "shares"), true);

        switches.Set("snes", true);
        var next = new GamesViewModel(lib, Player, switches: switches);
        await next.ScanAsync();
        Assert.Equal(["Contra", "Metroid", "Super Mario World", "Zelda"], Titles(next));

        // A later visit with no switch in between looks again (and finds the games gone).
        var later = new GamesViewModel(lib, Player, switches: switches);
        await later.ScanAsync();
        Assert.Empty(later.Games);
    }

    [Fact]
    public async Task When_every_system_is_off_the_page_says_so_and_keeps_its_buttons()
    {
        FourGames();
        var (switches, lib) = await Setup("geekom");
        foreach (var id in new[] { "nes", "snes" })
        {
            switches.Set(id, false);
        }

        var vm = new GamesViewModel(lib, Player, switches: switches);
        await vm.ScanAsync();
        Assert.Empty(vm.Games);
        Assert.False(vm.ShowBar);
        Assert.Equal(GamesViewModel.AllOffText, vm.EmptyMessage);
        Assert.True(vm.ShowSettingsButton);
        Assert.DoesNotContain("Zelda", vm.EmptyMessage);

        switches.Set("nes", true);
        vm.RefreshVisibility();
        Assert.Equal(["Contra", "Metroid"], Titles(vm));
        Assert.Null(vm.EmptyMessage);
    }

    [Fact]
    public async Task A_game_of_a_switched_off_system_cannot_be_launched_however_it_is_reached()
    {
        FourGames();
        var (switches, lib) = await Setup();
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") }, systemOn: switches.IsOn, engines: EngineKit.RetroArch(Apps));
        var snes = new GameEntry("Zelda", "snes", "SNES", "snes9x_libretro.so", Path.Combine(Tmp.FullName, "shares", "games", "ROMs", "Zelda.sfc"));
        Assert.Equal(LaunchOutcome.SystemOff, await player.LaunchAsync(snes));
        Assert.Empty(Runner.Started);
        Assert.False(player.IsPlaying);

        switches.Set("snes", true);
        Assert.Equal(LaunchOutcome.Started, await player.LaunchAsync(snes));
        Assert.Single(Runner.Started);
        await player.EndAsync();
        player.Dispose();
    }

    [Fact]
    public async Task The_grid_cannot_start_a_game_of_a_system_that_is_off()
    {
        FourGames();
        var (switches, lib) = await Setup();
        var player = new GamePlayer(Runner, Input, Games, Apps, Time, line => Log.Add(line), TimeSpan.FromHours(1), fileExists: _ => true,
            leave: new LeaveGameStore(Games), sound: new Couchbox.Launcher.Diagnostics.SoundPaths { SoundDir = Path.Combine(Tmp.FullName, "sound") }, systemOn: switches.IsOn, engines: EngineKit.RetroArch(Apps));
        var vm = new GamesViewModel(lib, player, switches: switches);
        await vm.ScanAsync();
        // Every tile on the page is an NES game; selecting any of them starts only NES.
        for (var i = 0; i < vm.Games.Count; i++)
        {
            Assert.Equal("nes", vm.Games[i].SystemId);
        }

        Assert.Empty(Runner.Started);
        player.Dispose();
    }

    [Fact]
    public async Task Box_art_is_fetched_only_for_systems_that_are_on_and_a_system_switched_on_later_gets_its_art_then()
    {
        FourGames();
        var (switches, lib) = await Setup();
        var handler = new FakeHandler(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        var art = new GameArtResolver(Games, new ScreenScraperLoginStore(Path.Combine(Tmp.FullName, "ss", "login.json")), new HttpClient(handler), log: _ => { });
        var vm = new GamesViewModel(lib, Player, art, switches: switches);
        await vm.ScanAsync();
        await Idle(art);
        var first = handler.Urls.ToArray();
        Assert.NotEmpty(first);
        Assert.All(first, u => Assert.DoesNotContain("Super_Nintendo", u));
        Assert.Contains(first, u => u.Contains("Nintendo_Entertainment_System", StringComparison.Ordinal) && !u.Contains("Super", StringComparison.Ordinal));

        switches.Set("snes", true);
        vm.RefreshVisibility();
        await Idle(art);
        Assert.Contains(handler.Urls, u => u.Contains("Super_Nintendo", StringComparison.Ordinal));

        // Switching off again fetches no more for it.
        var count = handler.Urls.Count(u => u.Contains("Super_Nintendo", StringComparison.Ordinal));
        switches.Set("snes", false);
        vm.RefreshVisibility();
        await Idle(art);
        Assert.Equal(count, handler.Urls.Count(u => u.Contains("Super_Nintendo", StringComparison.Ordinal)));
        art.Dispose();
    }

    [Fact]
    public async Task Switching_off_deletes_no_game_files_and_no_box_art()
    {
        FourGames();
        var (switches, lib) = await Setup("geekom");
        var art = Path.Combine(Tmp.FullName, "art", "snes", "Zelda.png");
        Directory.CreateDirectory(Path.GetDirectoryName(art)!);
        File.WriteAllText(art, "png");
        switches.Set("snes", false);
        var vm = new GamesViewModel(lib, Player, switches: switches);
        await vm.ScanAsync();
        Assert.True(File.Exists(art));
        Assert.True(File.Exists(Path.Combine(Tmp.FullName, "shares", "games", "ROMs", "Zelda.sfc")));
        // The scan still finds every system's games; visibility is only a filter.
        var all = await lib.ScanAsync();
        Assert.Equal(4, all.Games.Count);
    }

    [Fact]
    public async Task The_controller_map_has_no_pad_for_a_switched_off_system_and_never_ends_up_empty()
    {
        var (switches, lib) = await Setup();
        // Pi 4 profile: SNES and Arcade are off, NES is on.
        var pads = new ControllerMapViewModel(switches.Visible(lib.ChipSystems), new ControllerMapStore(Games), new NoControllers(), null);
        Assert.Equal(["nes"], pads.Pads.Select(p => p.SystemId));

        switches.Set("nes", false);
        // Every system off: the page still gets its list, so it can open.
        Assert.Equal(lib.ChipSystems.Select(s => s.Id), switches.Visible(lib.ChipSystems).Select(s => s.Id));
        switches.Set("snes", true);
        Assert.Equal(["snes"], switches.Visible(lib.ChipSystems).Select(s => s.Id));
    }

    private sealed class NoControllers : IControllerSource
    {
        public IReadOnlyList<ConnectedController> Connected() => [];

        public string FriendlyName(ControllerKey key) => "pad";
    }
}
