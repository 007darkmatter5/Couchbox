using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Hardware;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Retro Games settings, Systems as drawn and driven: the PIN, the rows, the keys a TV remote and a pad send, the warning, the check button.</summary>
public class SystemsPageTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-systems-");
    private readonly CountingSource _source = new(new FixtureHardwareSource(HwFx.Dir("pi4")));
    private GamesPaths _games = null!;
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private SystemSwitches _switches = null!;
    private HardwareService _hardware = null!;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        _tmp.Delete(true);
    }

    private async Task<IRenderedComponent<MainLayout>> Render(bool unlock = true, SystemNeeds? needs = null, string fixture = "pi4")
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        _games = new GamesPaths { ConfigDir = Path.Combine(_tmp.FullName, "config") };
        _source.Inner = new FixtureHardwareSource(HwFx.Dir(fixture));
        _hardware = new HardwareService(new HardwareStore(new HardwarePaths { StateDir = Path.Combine(_tmp.FullName, "hw") }), _source, log: _ => { });
        await _hardware.RunAsync();
        var systems = new List<GameSystem> { new("nes", "NES", [".nes"], "a"), new("snes", "SNES", [".sfc"], "b"), new("arcade", "Arcade", [], "c") };
        _switches = new SystemSwitches(() => systems, _hardware, () => needs ?? HwFx.Needs(), new SystemSwitchStore(_games));
        Services.AddSingleton(pins);
        Services.AddSingleton(_session);
        Services.AddSingleton(_switches);
        _nav = Services.GetRequiredService<LauncherNavigation>();
        var fake = Services.GetRequiredService<FakeNavigationManager>();
        fake.NavigateTo("/games/systems");
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<GamesSystems>(0);
                b.CloseComponent();
            })));
        _nav.SyncFromPath("/games/systems");
        if (unlock)
        {
            _session.Unlock();
            layout.Render();
        }

        return layout;
    }

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static string Row(IRenderedComponent<MainLayout> layout, string id) =>
        string.Join(" | ", layout.Find($"[data-system='{id}']").QuerySelectorAll("span.systems-name, span.systems-tag, span.systems-switch, span.systems-reason").Select(e => e.TextContent.Trim()));

    private static string Focused(IRenderedComponent<MainLayout> layout) => layout.Find(".setting-button.focused").TextContent.Trim();

    // A needs file where SNES is a Won't work on this machine.
    private static SystemNeeds WontSnes() => HwFx.Parse("""
        {"version":1,"systems":{
          "nes":{"works":{"minScore":1}},
          "snes":{"works":{"minScore":99999},"reasons":{"wontScore":"The processor is too slow for this system."}},
          "arcade":{"works":{"minScore":1}}}}
        """);

    [Fact]
    public async Task The_page_asks_for_the_PIN_first_and_shows_nothing_until_it_is_in()
    {
        var layout = await Render(unlock: false);
        Assert.Contains("Enter your PIN", layout.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("systems-row", layout.Markup);
        Assert.DoesNotContain("Check this box again", layout.Markup);
        Assert.True(_nav.NeedsPin);
        Assert.Equal(LauncherScreen.Systems, _nav.Screen);

        _session.Unlock();
        layout.Render();
        Assert.Contains("Check this box again", layout.Markup);
    }

    [Fact]
    public async Task Each_row_has_the_system_its_tag_a_plain_reason_and_a_switch_and_the_button_comes_last()
    {
        var layout = await Render();
        Assert.Equal("Systems", layout.Find("h1").TextContent.Trim());
        Assert.Equal("NES | Works | On | Runs well on this box.", Row(layout, "nes"));
        Assert.Equal("SNES | Cautioned | Off | Some games may slow down: the processor is below the recommended speed.", Row(layout, "snes"));
        Assert.Equal("Arcade | Cautioned | Off | Some games may slow down: the processor is below the recommended speed.", Row(layout, "arcade"));
        Assert.Equal(["data-system", "data-system", "data-system", "data-systems"], layout.FindAll(".systems-row, .systems-recheck").Select(e => e.HasAttribute("data-system") ? "data-system" : "data-systems"));
        Assert.Equal("Check this box again", layout.Find(".systems-recheck").TextContent.Trim());
        Assert.Contains("This box: Raspberry Pi 4 Model B, V3D 4.2.14.0 graphics, 4 GB memory", layout.Find("[data-systems='hardware']").TextContent);
        Assert.StartsWith("NES", Focused(layout));
    }

    [Fact]
    public async Task The_page_shows_no_Linux_words_and_no_emulator_words()
    {
        var layout = await Render();
        Assert.DoesNotMatch("(?i)lspci|vulkaninfo|vkmark|/proc|cpuinfo|sudo|linux|systemd|retroarch|libretro|core|\\.so\\b|mesa|llvm", layout.Find(".stage, main, body").TextContent);
    }

    [Fact]
    public async Task The_hardware_line_names_the_GEEKOM_like_box_in_plain_words()
    {
        var layout = await Render(fixture: "geekom");
        Assert.Equal("This box: Intel Core Ultra 5 225H, Intel Graphics (ARL), 31 GB memory", layout.Find("[data-systems='hardware']").TextContent.Trim());
        Assert.Equal("NES | Works | On | Runs well on this box.", Row(layout, "nes"));
        Assert.Equal("Arcade | Works | On | Runs well on this box.", Row(layout, "arcade"));
    }

    [Fact]
    public async Task A_remote_can_do_everything_with_the_arrows_Enter_and_Esc()
    {
        var layout = await Render();
        // Down to SNES, Enter switches it on and the choice is saved; Enter again switches it off.
        await Key(layout, "ArrowDown");
        Assert.StartsWith("SNES", Focused(layout));
        await Key(layout, "Enter");
        Assert.Contains("| On |", Row(layout, "snes").Replace("|", "|"), StringComparison.Ordinal);
        Assert.True(new SystemSwitchStore(_games).Load()["snes"]);
        await Key(layout, "Enter");
        Assert.False(new SystemSwitchStore(_games).Load()["snes"]);

        // Right switches on, Left switches off.
        await Key(layout, "ArrowRight");
        Assert.True(_switches.IsOn("snes"));
        await Key(layout, "ArrowLeft");
        Assert.False(_switches.IsOn("snes"));

        // Up and Down stop at the ends; the button is the last stop.
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        Assert.StartsWith("Check this box again", Focused(layout));
        Assert.Equal(LauncherScreen.Systems, _nav.Screen);
    }

    [Fact]
    public async Task A_mouse_click_flips_a_switch()
    {
        var layout = await Render();
        layout.Find("[data-system='arcade']").Click();
        Assert.True(_switches.IsOn("arcade"));
        Assert.Equal("on", layout.Find("[data-system='arcade']").GetAttribute("data-on"));
    }

    [Fact]
    public async Task Switching_on_a_Wont_work_system_warns_first_and_a_second_press_confirms()
    {
        var layout = await Render(needs: WontSnes());
        Assert.Equal("SNES | Won't work | Off | The processor is too slow for this system.", Row(layout, "snes"));
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.Contains("This box probably can't run SNES. Press again to switch it on anyway.", layout.Find(".systems-warning").TextContent);
        Assert.False(_switches.IsOn("snes"));
        await Key(layout, "Enter");
        Assert.True(_switches.IsOn("snes"));
        Assert.Empty(layout.FindAll(".systems-warning"));
        // Switching it off needs no warning.
        await Key(layout, "Enter");
        Assert.False(_switches.IsOn("snes"));
    }

    [Fact]
    public async Task Moving_away_or_Back_takes_the_warning_back_and_switches_nothing()
    {
        var layout = await Render(needs: WontSnes());
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        Assert.NotEmpty(layout.FindAll(".systems-warning"));
        await Key(layout, "Escape");
        Assert.Empty(layout.FindAll(".systems-warning"));
        Assert.Equal(LauncherScreen.Systems, _nav.Screen);
        Assert.False(_switches.IsOn("snes"));

        await Key(layout, "Enter");
        await Key(layout, "ArrowDown");
        Assert.Empty(layout.FindAll(".systems-warning"));
        await Key(layout, "ArrowUp");
        await Key(layout, "Enter");
        Assert.False(_switches.IsOn("snes"));   // the first press after moving only warns again
    }

    [Fact]
    public async Task Esc_and_Back_leave_to_Retro_Games_settings_with_the_Systems_row_and_Home_goes_Home()
    {
        var layout = await Render();
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.GameSettings, _nav.Screen);
        Assert.True(_nav.TakeGameSettingsSystemsReturn());
        Assert.False(_nav.TakeGameSettingsSystemsReturn());

        _nav.SyncFromPath("/games/systems");
        _nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, _nav.Screen);
        Assert.False(_nav.TakeGameSettingsSystemsReturn());
        Assert.False(_session.IsUnlocked);
    }

    [Fact]
    public async Task Check_this_box_again_shows_its_steps_then_recalculates_the_tags_and_keeps_a_hand_switch()
    {
        var layout = await Render();
        _switches.Set("snes", true);
        layout.Render();
        _source.HoldScore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _source.Inner = new FixtureHardwareSource(HwFx.Dir("geekom"));

        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowDown");
        await Key(layout, "Enter");
        for (var i = 0; i < 300 && _source.Scores < 2; i++)
        {
            await Task.Delay(10);
        }

        layout.WaitForAssertion(() => Assert.Contains(DetectStages.Speed, layout.Find(".systems-recheck").TextContent), TimeSpan.FromSeconds(3));
        Assert.NotEmpty(layout.FindAll(".systems-recheck .fold-spinner"));
        // A second press while it works does nothing more.
        await Key(layout, "Enter");
        _source.HoldScore.SetResult();
        layout.WaitForAssertion(() => Assert.Equal("Check this box again", layout.Find(".systems-recheck").TextContent.Trim()), TimeSpan.FromSeconds(3));
        Assert.Equal(2, _source.Scores);

        // The GEEKOM-like box: every tag is Works now; SNES stays on by hand, the rest follow their new default.
        layout.WaitForAssertion(() => Assert.Equal("SNES | Works | On | Runs well on this box.", Row(layout, "snes")), TimeSpan.FromSeconds(3));
        Assert.Equal("Arcade | Works | On | Runs well on this box.", Row(layout, "arcade"));
        Assert.True(_switches.Rows().First(r => r.Id == "snes").Manual);
        Assert.False(_switches.Rows().First(r => r.Id == "arcade").Manual);
    }
}

public class SystemsNavigationTests
{
    private static LauncherNavigation At(string path, bool installed = true, bool locked = true)
    {
        var nav = new LauncherNavigation(locked ? new PinSession() : null) { GamesInstalledCheck = () => installed };
        nav.SyncFromPath(path);
        return nav;
    }

    [Fact]
    public void The_route_is_under_games_behind_the_PIN_and_only_there_while_Retro_Games_is_installed()
    {
        var nav = At("/games/systems");
        Assert.Equal(LauncherScreen.Systems, nav.Screen);
        Assert.Equal("/games/systems", nav.Path);
        Assert.True(nav.NeedsPin);

        // Retro Games removed: the page is not there.
        var gone = At("/games/systems", installed: false);
        Assert.Equal(LauncherScreen.Home, gone.Screen);
        Assert.True(gone.GamesPathBlocked);
    }

    [Fact]
    public void Esc_on_the_PIN_pad_in_front_of_the_page_returns_to_Retro_Games_with_the_settings_chip()
    {
        var nav = At("/games/systems");
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Games, nav.Screen);
        Assert.Equal(GamesViewModel.SettingsId, nav.TakeGamesReturnEntry());
    }

    [Fact]
    public void Home_goes_Home_even_while_the_page_keeps_Back_for_a_warning()
    {
        var nav = At("/games/systems", locked: false);
        nav.Page = new AlwaysBack();
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Systems, nav.Screen);
        nav.Apply(NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    private sealed class AlwaysBack : INavPage
    {
        public bool Handle(NavCommand command) => true;

        public bool HandleText(string key) => false;
    }

    [Fact]
    public void There_is_no_Systems_entry_in_the_main_Settings()
    {
        Assert.DoesNotContain(LauncherNavigation.MenuEntries, e => e.Contains("system", StringComparison.OrdinalIgnoreCase));
        var nav = new LauncherNavigation();
        foreach (var tailscale in new[] { false, true })
        {
            foreach (var install in new[] { false, true })
            {
                nav.SetTailscaleInstalled(tailscale);
                nav.SetInstallOffered(install);
                Assert.DoesNotContain(nav.Menu, e => e.Contains("system", StringComparison.OrdinalIgnoreCase));
            }
        }

        Assert.Equal(13, LauncherNavigation.MenuEntries.Length);
        var settings = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Components/Pages/Settings.razor"));
        Assert.DoesNotContain("Systems", settings);
    }
}

public class SystemsSettingsRowTests : SwitchesBase
{
    [Fact]
    public async Task Retro_Games_settings_has_a_Systems_row_that_opens_the_page_and_Back_returns_to_it()
    {
        InstallGames();
        var switches = await Detected("pi4");
        var model = new GameSettingsPageModel(new LeaveGameStore(Games), new NoRecorder(), new GameSoundTest(new NoRunner(), Games, Apps, () => false, Sound, _ => true, Path.Combine(Tmp.FullName, "chime.wav"), null, _ => { }), systems: switches);
        var rows = model.Rows.Select(GameSettingsPageModel.Text).ToList();
        Assert.Equal(["Systems: 1 of 3 on"], rows.Where(r => r.StartsWith("Systems")));
        Assert.Equal("Systems: 1 of 3 on", rows[GameSettingsPageModel.SystemsRow]);
        Assert.Equal("Updates: Up to date", rows[GameSettingsPageModel.UpdatesRow]);

        var opened = 0;
        model.SystemsRequested += () => opened++;
        model.Press(GameSettingsPageModel.SystemsRow);
        Assert.Equal(1, opened);
    }

    private sealed class NoRunner : IGameRunner
    {
        public IRunningGame? Start(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment) => null;
    }

    private sealed class NoRecorder : IComboRecorder
    {
        public Task<(ushort A, ushort B)?> RecordAsync(TimeSpan time, CancellationToken ct) => Task.FromResult<(ushort A, ushort B)?>(null);
    }
}
