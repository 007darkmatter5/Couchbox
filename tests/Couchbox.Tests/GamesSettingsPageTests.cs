using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.35: the Retro Games settings page (/games/settings) as drawn: title, the existing rows, the Box art row, and the way back from Box art.</summary>
public class GamesSettingsPageTests : SoundComboBase
{
    private sealed class NoRunner : IGameRunner
    {
        public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment) => null;
    }

    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private bool _registered;

    ~GamesSettingsPageTests() => _ctx.Dispose();

    private IRenderedComponent<GamesSettings> Render(LauncherNavigation? nav = null)
    {
        if (!_registered)
        {
            _registered = true;
            _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
            var chime = Path.Combine(Tmp.FullName, "chime-src.wav");
            _ctx.Services.AddSingleton(nav ?? new LauncherNavigation());
            _ctx.Services.AddSingleton(new LeaveGameStore(Games));
            _ctx.Services.AddSingleton(new Couchbox.Launcher.Hardware.SystemSwitches(
                () => [new GameSystem("nes", "NES", [".nes"], "a"), new GameSystem("snes", "SNES", [".sfc"], "b"), new GameSystem("arcade", "Arcade", [], "c")],
                new Couchbox.Launcher.Hardware.HardwareService(new Couchbox.Launcher.Hardware.HardwareStore(new Couchbox.Launcher.Hardware.HardwarePaths { StateDir = Path.Combine(Tmp.FullName, "hw") }), new Couchbox.Launcher.Hardware.FixtureHardwareSource(HwFx.Dir("geekom")), log: _ => { }),
                HwFx.Needs,
                new Couchbox.Launcher.Hardware.SystemSwitchStore(Games)));
            _ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(TestCatalog.BuildWithArcade()));
            _ctx.Services.AddSingleton(Apps);
            _ctx.Services.AddSingleton(Couchbox.Launcher.Apps.Host.AppRegistry.Empty);
            _ctx.Services.AddSingleton(Sound);
            _ctx.Services.AddSingleton(new SoundChoiceStore(Sound));
            _ctx.Services.AddSingleton(new EvdevGameInput(Path.Combine(Tmp.FullName, "input")));
            _ctx.Services.AddSingleton(new GameSoundTest(new NoRunner(), Games, Apps, () => false, Sound, _ => true, chime, null, _ => { }));
        }

        return _ctx.RenderComponent<GamesSettings>();
    }

    [Fact]
    public void The_page_is_titled_Retro_Games_settings_and_has_the_old_rows_the_side_card_and_a_Box_art_row_last()
    {
        var page = Render();
        Assert.Equal("Retro Games settings", page.Find("h1").TextContent.Trim());
        Assert.Equal(
            ["Leave a game: Hold Start + Select for 2 seconds", "Record your own buttons", "Test game sound", "Send sound to: Use box default", "Box art", "Systems: 3 of 3 on", "Controls", "ROMs folder", "Games library", "Updates: Up to date"],
            page.FindAll(".controls-row").Select(r => r.TextContent.Trim()));
        Assert.Contains("How to leave a game", page.Markup);
        Assert.Contains("The Xbox/Guide button, Home, Back and Esc still work too.", page.Markup);
        Assert.Equal("Leave a game: Hold Start + Select for 2 seconds", page.Find(".controls-row.focused").TextContent.Trim());
    }

    [Fact]
    public void Back_from_Box_art_puts_the_highlight_on_the_Box_art_row()
    {
        var nav = new LauncherNavigation();
        nav.Go(LauncherScreen.BoxArt);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.GameSettings, nav.Screen);
        var page = Render(nav);
        Assert.Equal("Box art", page.Find(".controls-row.focused").TextContent.Trim());
        // Taken once: a fresh visit starts on the first row again.
        _ctx.DisposeComponents();
        var again = Render(nav);
        Assert.Equal("Leave a game: Hold Start + Select for 2 seconds", again.Find(".controls-row.focused").TextContent.Trim());
    }

    [Fact]
    public void Pressing_the_Box_art_row_with_a_click_or_the_keys_opens_the_Box_art_page()
    {
        var nav = new LauncherNavigation();
        var page = Render(nav);
        page.FindAll(".controls-row").First(r => r.TextContent.Trim() == "Box art").Click();
        Assert.Equal(LauncherScreen.BoxArt, nav.Screen);
        Assert.EndsWith("/games/box-art", _ctx.Services.GetRequiredService<FakeNavigationManager>().Uri);

        // The same through the model the launcher's keys talk to.
        var model = new GameSettingsPageModel(new LeaveGameStore(Games), new EvdevGameInput(Path.Combine(Tmp.FullName, "input2")), new GameSoundTest(new NoRunner(), Games, Apps, () => false, Sound, _ => true, null, null, _ => { }));
        var opened = 0;
        model.BoxArtRequested += () => opened++;
        for (var i = 0; i < GameSettingsPageModel.BoxArtRow; i++)
        {
            model.Handle(NavCommand.Down);
        }

        Assert.Equal(GameSettingsPageModel.BoxArtRow, model.Focus);
        model.Handle(NavCommand.Select);
        Assert.Equal(1, opened);
    }

    [Theory]
    [InlineData("Controls", LauncherScreen.ControllerMap, "/games/controller-map", GameSettingsPageModel.ControlsRow, false)]
    [InlineData("ROMs folder", LauncherScreen.RomsFolder, "/games/roms-folder", GameSettingsPageModel.RomsFolderRow, true)]
    [InlineData("Games library", LauncherScreen.GamesLibrary, "/games/library", GameSettingsPageModel.LibraryRow, true)]
    public void Pressing_Controls_ROMs_folder_or_Games_library_opens_its_page_and_Back_returns_with_that_row_highlighted(string label, LauncherScreen screen, string path, int row, bool pinPage)
    {
        var session = new Couchbox.Launcher.Pin.PinSession();
        var nav = new LauncherNavigation(session);
        nav.Go(LauncherScreen.GameSettings);
        session.Unlock();
        Assert.True(nav.NeedsPin);
        var page = Render(nav);
        page.FindAll(".controls-row").First(r => r.TextContent.Trim() == label).Click();
        Assert.Equal(screen, nav.Screen);
        Assert.EndsWith(path, _ctx.Services.GetRequiredService<FakeNavigationManager>().Uri);

        // The PIN is already in: no pad. ROMs folder and Games library ask for it as before (NeedsPin); Controls never did.
        Assert.Equal(pinPage, nav.NeedsPin);

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.GameSettings, nav.Screen);
        Assert.Equal("/games/settings", nav.Path);
        Assert.True(nav.NeedsPin);
        Assert.True(session.IsUnlocked);
        _ctx.DisposeComponents();
        var back = Render(nav);
        Assert.Equal(label, back.Find(".controls-row.focused").TextContent.Trim());

        // Back again goes to Retro Games with the Settings chip to be highlighted; taken once.
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal(GamesEntryIds.SettingsId, nav.TakeGamesReturnEntry());
        Assert.Null(nav.TakeGameSettingsReturnEntry());

        // The model's keys: Down to the row, Select raises the request.
        var model = new GameSettingsPageModel(new LeaveGameStore(Games), new EvdevGameInput(Path.Combine(Tmp.FullName, "input3")), new GameSoundTest(new NoRunner(), Games, Apps, () => false, Sound, _ => true, null, null, _ => { }));
        var asked = 0;
        model.ControlsRequested += () => asked += row == GameSettingsPageModel.ControlsRow ? 1 : 0;
        model.RomsFolderRequested += () => asked += row == GameSettingsPageModel.RomsFolderRow ? 1 : 0;
        model.LibraryRequested += () => asked += row == GameSettingsPageModel.LibraryRow ? 1 : 0;
        for (var i = 0; i < row; i++)
        {
            model.Handle(NavCommand.Down);
        }

        model.Handle(NavCommand.Select);
        Assert.Equal(1, asked);
    }

    [Fact]
    public void Home_from_the_Controller_map_the_ROMs_folder_and_the_Games_library_goes_Home_and_forgets_the_row()
    {
        foreach (var screen in new[] { LauncherScreen.ControllerMap, LauncherScreen.RomsFolder, LauncherScreen.GamesLibrary })
        {
            var session = new Couchbox.Launcher.Pin.PinSession();
            var nav = new LauncherNavigation(session);
            nav.Go(screen);
            session.Unlock();
            nav.Apply(NavCommand.Home);
            Assert.Equal(LauncherScreen.Home, nav.Screen);
            Assert.False(session.IsUnlocked);
            Assert.Null(nav.TakeGameSettingsReturnEntry());
            Assert.Null(nav.TakeGamesReturnEntry());
        }
    }

    [Fact]
    public void The_PIN_pad_in_front_of_the_ROMs_folder_and_the_Games_library_still_shows_and_Esc_on_it_returns_to_Retro_Games()
    {
        foreach (var screen in new[] { LauncherScreen.RomsFolder, LauncherScreen.GamesLibrary })
        {
            var nav = new LauncherNavigation(new Couchbox.Launcher.Pin.PinSession());
            nav.Go(screen);
            Assert.True(nav.NeedsPin);
            nav.Apply(NavCommand.Back);
            Assert.Equal(LauncherScreen.Games, nav.Screen);
            Assert.Equal(GamesEntryIds.SettingsId, nav.TakeGamesReturnEntry());
        }
    }

    [Fact]
    public void Pressing_the_Systems_row_opens_the_Systems_page_and_Back_returns_with_it_highlighted()
    {
        var nav = new LauncherNavigation();
        var page = Render(nav);
        page.FindAll(".controls-row").First(r => r.TextContent.Trim().StartsWith("Systems")).Click();
        Assert.Equal(LauncherScreen.Systems, nav.Screen);
        Assert.EndsWith("/games/systems", _ctx.Services.GetRequiredService<FakeNavigationManager>().Uri);

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.GameSettings, nav.Screen);
        _ctx.DisposeComponents();
        Assert.Equal("Systems: 3 of 3 on", Render(nav).Find(".controls-row.focused").TextContent.Trim());
        _ctx.DisposeComponents();
        Assert.Equal("Leave a game: Hold Start + Select for 2 seconds", Render(nav).Find(".controls-row.focused").TextContent.Trim());
    }

    [Fact]
    public void The_Updates_row_says_Up_to_date_or_the_pending_reason()
    {
        var page = Render();
        Assert.Equal("Updates: Up to date", page.FindAll(".controls-row").Last().TextContent.Trim());

        _ctx.DisposeComponents();
        InstalledStore.Write(Apps, [new InstalledApp("games", "1", "flatpak", "r", "c", [new("fceumm_libretro.so", TestCatalog.Sha(TestCatalog.Nes))], DateTimeOffset.UtcNow)]);
        var pending = Render();
        Assert.Equal("Updates: new arcade emulator", pending.FindAll(".controls-row").Last().TextContent.Trim());
    }

    [Fact]
    public void Pressing_the_Updates_row_opens_the_Retro_Games_updates_screen_and_Back_returns_with_it_highlighted()
    {
        var nav = new LauncherNavigation();
        var page = Render(nav);
        page.FindAll(".controls-row").Last().Click();
        Assert.Equal(LauncherScreen.AppUpdates, nav.Screen);
        Assert.Equal("games", nav.AppUpdatesId);
        Assert.EndsWith("/apps/games/updates", _ctx.Services.GetRequiredService<FakeNavigationManager>().Uri);

        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.GameSettings, nav.Screen);
        _ctx.DisposeComponents();
        var again = Render(nav);
        Assert.Equal("Updates: Up to date", again.Find(".controls-row.focused").TextContent.Trim());
        _ctx.DisposeComponents();
        Assert.Equal("Leave a game: Hold Start + Select for 2 seconds", Render(nav).Find(".controls-row.focused").TextContent.Trim());
    }

    [Fact]
    public void The_keys_reach_the_Updates_row_last()
    {
        var model = new GameSettingsPageModel(new LeaveGameStore(Games), new EvdevGameInput(Path.Combine(Tmp.FullName, "input3")), new GameSoundTest(new NoRunner(), Games, Apps, () => false, Sound, _ => true, null, null, _ => { }));
        var opened = 0;
        model.UpdatesRequested += () => opened++;
        for (var i = 0; i < 10; i++)
        {
            model.Handle(NavCommand.Down);
        }

        Assert.Equal(GameSettingsPageModel.UpdatesRow, model.Focus);
        model.Handle(NavCommand.Select);
        Assert.Equal(1, opened);
    }
}
