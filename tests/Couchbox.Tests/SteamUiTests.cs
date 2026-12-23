using Bunit;
using Bunit.TestDoubles;
using Couchbox.Apps.Steam;
using SteamPage = Couchbox.Apps.Steam.Components.Pages.Steam;
using SteamSettingsPage = Couchbox.Apps.Steam.Components.Pages.SteamSettings;
using Couchbox.Launcher.Apps;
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

/// <summary>The Steam pages rendered like the launcher does: the first-launch tip, the card behind Steam and Steam's own settings.</summary>
public class SteamUiTests : SteamTestBase
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();
    private readonly DirectoryInfo _home = Directory.CreateTempSubdirectory("couchbox-steamui-");

    private IRenderedComponent<MainLayout> Render<T>(string path)
        where T : IComponent
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(_home.FullName, "home"));
        _ctx.Services.AddSingleton(Apps);
        _ctx.Services.AddSingleton(Couchbox.Launcher.Apps.Host.AppRegistry.Empty);
        _ctx.Services.AddSingleton(new Couchbox.Launcher.Apps.Host.AppState(Apps));
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(new PinSession());
        _ctx.Services.AddSingleton<ICatalogSource>(new FixedCatalogSource(Catalog.Load(Path.Combine(CollectorHarness.RepoRoot(), "store/catalog.json"))));
        _ctx.Services.AddSingleton<IAppsClient>(new MockAppsClient());
        _ctx.Services.AddSingleton(Player);
        var folders = new MockFolderClient();
        _ctx.Services.AddSingleton<IFolderClient>(folders);
        _ctx.Services.AddSingleton(new GamePlayer(new FakeGameRunner(), new FakeInput(), Games, Apps, Time, _ => { }, TimeSpan.FromHours(1), fileExists: _ => true));
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo(path);
        return _ctx.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                b.CloseComponent();
            })));
    }

    private void SignIn()
    {
        var file = SteamApp.LoginUsersFile(Apps);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "\"users\"\n{\n\t\"7656\"\n\t{\n\t\t\"MostRecent\"\t\t\"1\"\n\t}\n}\n");
    }

    [Fact]
    public async Task Before_the_first_sign_in_the_tile_shows_the_short_tip_and_does_not_start_steam_yet()
    {
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Contains("scan the QR code with the Steam app on your phone", layout.Markup));
        Assert.Contains("family or child account", layout.Markup);
        Assert.Equal(["Open Steam", "Not now"], layout.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        Assert.Contains("focused", layout.FindAll(".setting-button")[0].ClassList);
        await Task.Delay(150);
        Assert.Empty(Runner.Started);
        Assert.False(Player.IsRunning);
    }

    [Fact]
    public void Open_Steam_on_the_tip_starts_steam_and_the_card_says_opening_steam()
    {
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".setting-button").Count));
        layout.FindAll(".setting-button")[0].Click();
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        layout.WaitForAssertion(() => Assert.Equal("Opening Steam…", layout.Find(".app-playing").TextContent.Trim()));
        Assert.True(Player.IsInFront);
        Assert.Contains("-gamepadui", Runner.Started[0].Args);
    }

    [Fact]
    public void Not_now_goes_back_to_home_without_starting_steam()
    {
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Equal(2, layout.FindAll(".setting-button").Count));
        layout.FindAll(".setting-button")[1].Click();
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll(".setting-button")));
        Assert.Empty(Runner.Started);
    }

    [Fact]
    public void Once_signed_in_the_tile_opens_steam_straight_away_with_no_tip()
    {
        SignIn();
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.Single(Runner.Started));
        Assert.DoesNotContain("scan the QR code", layout.Markup);
        layout.WaitForAssertion(() => Assert.Equal("Opening Steam…", layout.Find(".app-playing").TextContent.Trim()));
    }

    [Fact]
    public async Task While_steam_runs_in_the_background_the_tile_brings_it_back_without_a_tip_or_a_second_steam()
    {
        await Player.LaunchAsync();
        Downloads = new SteamDownloadState(true, false, []);
        Input.Press();
        await Player.LastLeave;
        Assert.True(Player.IsHidden);
        var layout = Render<SteamPage>("/steam");
        layout.WaitForAssertion(() => Assert.True(Player.IsInFront));
        Assert.Single(Runner.Started);
        Assert.Equal(["hide :0", "show :0"], Windows.Calls);
        Assert.DoesNotContain("scan the QR code", layout.Markup);
    }

    [Fact]
    public void Steams_settings_show_free_space_what_steam_uses_the_library_and_the_updates_row_and_nothing_else()
    {
        var layout = Render<SteamSettingsPage>("/steam/settings");
        layout.WaitForAssertion(() => Assert.Contains("Steam settings", layout.Markup));
        layout.WaitForAssertion(() => Assert.Matches("Steam is using [0-9.]+ GB", layout.Markup));
        var text = layout.Markup;
        Assert.Contains("Free space:", text);
        Assert.Contains("Games are kept in /mnt/steam-library", text);
        // The one row; no piece copy is installed in this test, so the generic updates check says a version is waiting.
        var row = Assert.Single(layout.FindAll(".setting-button"));
        Assert.StartsWith("Updates: ", row.TextContent.Trim());
    }

    public override void Dispose()
    {
        _ctx.Dispose();
        base.Dispose();
    }
}
