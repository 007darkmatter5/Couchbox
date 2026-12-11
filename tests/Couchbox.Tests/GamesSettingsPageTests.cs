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
            ["Leave a game: Hold Start + Select for 2 seconds", "Record your own buttons", "Test game sound", "Box art"],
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
        for (var i = 0; i < 3; i++)
        {
            model.Handle(NavCommand.Down);
        }

        Assert.Equal(GameSettingsPageModel.BoxArtRow, model.Focus);
        model.Handle(NavCommand.Select);
        Assert.Equal(1, opened);
    }
}
