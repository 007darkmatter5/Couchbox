using Bunit;
using Bunit.TestDoubles;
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

public class StoreUiTests : PlayerTestBase
{
    private sealed class Host : TestContext
    {
    }

    private readonly Host _ctx = new();

    private AppsPaths DataPaths => new() { AppsDir = Apps.AppsDir, DataDir = Tmp.FullName, RunDir = Path.Combine(Tmp.FullName, "run") };

    private IRenderedComponent<MainLayout> Render<T>(string path, bool installed = false, ICatalogSource? source = null, string? id = null)
        where T : IComponent
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddMudServices();
        _ctx.Services.AddScoped<LauncherNavigation>();
        var paths = DataPaths;
        Directory.CreateDirectory(paths.AppsDir);
        if (installed)
        {
            InstalledStore.Write(paths, [new InstalledApp("games", "1", "flatpak", "r", "c", [], DateTimeOffset.UtcNow)]);
        }

        var pins = new PinStore(new PinPaths { Directory = Path.Combine(Tmp.FullName, "pin") });
        pins.Create("1234");
        var folders = new MockFolderClient();
        Couchbox.Tests.Look.HomeTestServices.Add(_ctx.Services, Path.Combine(Tmp.FullName, "home"));
        _ctx.Services.AddSingleton(paths);
        _ctx.Services.AddSingleton(pins);
        _ctx.Services.AddSingleton(new PinSession());
        _ctx.Services.AddSingleton(source ?? new FixedCatalogSource(TestCatalog.Build()));
        _ctx.Services.AddSingleton<IAppsClient>(new MockAppsClient());
        _ctx.Services.AddSingleton<IFolderClient>(folders);
        _ctx.Services.AddSingleton(Player);
        _ctx.Services.AddSingleton(new GameLibrary(folders, new FolderPaths { SharesDir = Path.Combine(Tmp.FullName, "shares") }, Games, () => TestCatalog.Build().Find("games")!.GameSystems));
        _ctx.Services.GetRequiredService<FakeNavigationManager>().NavigateTo(path);
        return _ctx.RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                if (id is not null)
                {
                    b.AddAttribute(1, "Id", id);
                }

                b.CloseComponent();
            })));
    }

    [Fact]
    public void Home_shows_a_games_tile_only_when_installed()
    {
        Assert.Equal(["Status", "Settings", "Store"], Render<Home>("/").FindAll(".tile").Select(t => t.TextContent.Trim()));
    }

    [Fact]
    public void Home_shows_games_after_store_once_installed()
    {
        Assert.Equal(["Status", "Settings", "Store", "Retro Games"], Render<Home>("/", installed: true).FindAll(".tile").Select(t => t.TextContent.Trim()));
    }

    [Fact]
    public void A_system_app_page_works_by_id_with_no_open_button_and_games_is_unchanged()
    {
        var (_, json) = SystemKit.Build();
        var source = new FixedCatalogSource(Catalog.Parse(json));
        var page = Render<StoreApp>("/store/tailnet", source: source, id: "tailnet");
        Assert.Contains("Tail Thing", page.Markup);
        Assert.Contains("Needs about 50 MB free.", page.Markup);
        Assert.Equal(["Install"], page.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
    }

    [Fact]
    public void The_games_page_is_unchanged_by_route_with_an_id()
    {
        var games = Render<StoreApp>("/store/games", id: "games");
        Assert.Equal(["Install"], games.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
        Assert.Contains("Needs about 3 GB free.", games.Markup);
        Assert.DoesNotContain("Installed", games.Markup);
    }

    [Fact]
    public void An_installed_system_app_says_installed_and_offers_only_remove()
    {
        var (_, json) = SystemKit.Build();
        var source = new FixedCatalogSource(Catalog.Parse(json));
        var paths = DataPaths;
        Directory.CreateDirectory(paths.AppsDir);
        InstalledStore.Write(paths, [new InstalledApp("tailnet", "1.2.3", "system", "", "", [], DateTimeOffset.UtcNow)]);
        var page = Render<StoreApp>("/store/tailnet", source: source, id: "tailnet");
        Assert.Contains("Installed", page.Markup);
        Assert.Equal(["Remove"], page.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
    }

    [Fact]
    public void An_installed_system_app_gets_no_home_tile()
    {
        var paths = DataPaths;
        Directory.CreateDirectory(paths.AppsDir);
        InstalledStore.Write(paths, [new InstalledApp("tailnet", "1.2.3", "system", "", "", [], DateTimeOffset.UtcNow)]);
        Assert.Equal(["Status", "Settings", "Store"], Render<Home>("/").FindAll(".tile").Select(t => t.TextContent.Trim()));
    }

    [Fact]
    public void The_store_grid_lists_a_system_app_and_shows_no_refresh_line_when_ok()
    {
        var (_, json) = SystemKit.Build();
        var store = Render<Store>("/store", source: new FixedCatalogSource(Catalog.Parse(json), "ok"));
        Assert.Contains("Tail Thing", store.Markup);
        Assert.DoesNotContain("Couldn't refresh", store.Markup);
    }

    [Fact]
    public void The_store_page_shows_one_plain_line_when_the_list_could_not_be_refreshed()
    {
        var store = Render<Store>("/store", source: new FixedCatalogSource(TestCatalog.Build(), "offline"));
        Assert.Single(store.FindAll("p.settings-status"));
        Assert.Contains("Couldn't refresh the Store list. Showing the last good one.", store.Markup);
    }

    [Fact]
    public void The_store_grid_and_the_app_page_render()
    {
        var store = Render<Store>("/store");
        Assert.Contains("Games", store.Find(".app-tile").TextContent);
        Assert.Contains("Play your NES and SNES games", store.Find(".app-tile").TextContent);
    }

    [Fact]
    public void The_app_page_says_what_it_needs_and_offers_install()
    {
        var page = Render<StoreApp>("/store/games");
        Assert.Contains("Needs about 3 GB free.", page.Markup);
        Assert.Contains("It will use your Games folder (Settings, Network folders).", page.Markup);
        Assert.Equal(["Install"], page.FindAll(".setting-button").Select(b => b.TextContent.Trim()));
    }

    [Fact]
    public async Task Enter_on_install_shows_the_pin_pad()
    {
        var page = Render<StoreApp>("/store/games");
        await page.InvokeAsync(() => page.Instance.OnKey("Enter", false));
        Assert.Contains("Enter your PIN to install Games", page.Markup);
    }

    [Fact]
    public async Task The_games_page_says_to_add_a_folder_when_there_is_none()
    {
        var page = Render<Games>("/games", installed: true);
        await Task.Delay(300);
        page.Render();
        Assert.Contains("Add a Games folder in Settings, Network folders.", page.Markup);
    }

    [Fact]
    public void The_layout_ignores_keys_while_a_game_runs()
    {
        var source = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/Components/Layout/MainLayout.razor"));
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(source, "if \\(GameIsUsingInput\\(\\)\\)").Count);
    }
}
