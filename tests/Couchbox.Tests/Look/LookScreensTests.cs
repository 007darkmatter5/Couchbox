using System.Text.RegularExpressions;
using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Look;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests.Look;

/// <summary>Home with its label and picture, the Settings entry, and the Background page (0.6.21).</summary>
public sealed class LookScreensTests : TestContext
{
    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("couchbox-lookui-");
    private readonly string _share;
    private LookStore _store = null!;
    private LauncherNavigation _nav = null!;
    private PinSession _session = null!;
    private FakeNavigationManager _fake = null!;

    public LookScreensTests()
    {
        _share = Path.Combine(_tmp.FullName, "share");
        Directory.CreateDirectory(_share);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try
        {
            _tmp.Delete(true);
        }
        catch (IOException)
        {
        }
    }

    private IRenderedComponent<MainLayout> Render<T>(string path, bool unlock = true, string version = "0.6.21", BackgroundLimits? limits = null)
        where T : IComponent
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        _store = HomeTestServices.Add(Services, Path.Combine(_tmp.FullName, "home"), version);
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        Services.AddSingleton(pins);
        Services.AddSingleton(_session);
        Services.AddSingleton<IFolderClient>(new MockFolderClient());
        Services.AddSingleton(new BackgroundRootsProvider(_ => Task.FromResult<IReadOnlyList<BackgroundRoot>>([new BackgroundRoot("Family", _share)])));
        if (limits is not null)
        {
            Services.AddSingleton(limits);
        }

        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
        _fake.NavigateTo(path);
        var layout = RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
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

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static string Focused(IRenderedComponent<MainLayout> layout) =>
        layout.Find(".setting-button.focused").TextContent.Trim();

    // The row names of a browser list (the "Folder" tag on a folder row is not part of the name).
    private static string[] Rows(IRenderedComponent<MainLayout> layout) =>
        [.. layout.FindAll(".net-list .setting-button > span:first-child").Select(b => b.TextContent.Trim())];

    private static string[] Buttons(IRenderedComponent<MainLayout> layout) =>
        [.. layout.FindAll(".setting-button").Select(b => b.TextContent.Trim())];

    private static async Task Until(IRenderedComponent<MainLayout> layout, Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++)
        {
            await Task.Delay(10);
            layout.Render();
        }

        Assert.True(done());
    }

    // ---- Home ----

    [Fact]
    public void Home_has_the_name_and_version_at_the_bottom_right_and_no_header_at_the_top_left()
    {
        var layout = Render<Home>("/");
        Assert.Equal("Couchbox 0.6.21", layout.Find(".home-mark").TextContent.Trim());
        Assert.Empty(layout.FindAll("header"));
        Assert.Empty(layout.FindAll(".wordmark"));
        Assert.Equal(["Store", "Settings"], layout.FindAll(".tile").Select(t => t.TextContent.Trim()));
    }

    [Fact]
    public void The_label_shows_the_installed_version_without_a_leading_v()
    {
        var layout = Render<Home>("/", version: "0.7.3");
        Assert.Equal("Couchbox 0.7.3", layout.Find(".home-mark").TextContent.Trim());
    }

    [Fact]
    public void Home_without_a_picture_has_no_image_and_no_shade()
    {
        var layout = Render<Home>("/");
        Assert.Empty(layout.FindAll("img:not(.tile-art)")); // the tiles' own pictures (0.6.41) are not the background
        Assert.Empty(layout.FindAll(".look-bg"));
        Assert.Empty(layout.FindAll(".look-shade"));
    }

    [Fact]
    public async Task Home_with_a_picture_draws_it_full_screen_with_the_shade_and_keeps_the_tiles_focused()
    {
        _ = Render<Home>("/").Instance;
        Assert.Equal(LookFailure.None, await _store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(10, 120, 200))));

        var layout = Render2();
        var img = layout.Find("img.look-bg");
        Assert.Matches(@"^/look/background\?v=[A-Za-z0-9%\-]+$", img.GetAttribute("src"));
        Assert.Contains(_store.Current!.Version, Uri.UnescapeDataString(img.GetAttribute("src")!));
        Assert.Equal(string.Empty, img.GetAttribute("alt"));
        Assert.Single(layout.FindAll(".look-shade"));
        Assert.Contains("focused", layout.FindAll(".tile")[0].ClassList);
        Assert.Equal("Couchbox 0.6.21", layout.Find(".home-mark").TextContent.Trim());

        // Only Home: no other screen draws it.
        Assert.Empty(layout.FindAll(".settings-title"));
    }

    // Home again on the same services: a new visit reads the store again.
    private IRenderedComponent<MainLayout> Render2() => Render2<Home>();

    [Fact]
    public async Task Reset_takes_the_picture_off_Home_on_the_next_visit()
    {
        _ = Render<Home>("/");
        await _store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(1, 2, 3)));
        Assert.Single(Render2().FindAll("img.look-bg"));
        await _store.ResetAsync();
        Assert.Empty(Render2().FindAll("img.look-bg"));
    }

    [Fact]
    public async Task Home_follows_a_picture_saved_or_reset_while_it_is_showing()
    {
        var layout = Render<Home>("/");
        Assert.Empty(layout.FindAll("img.look-bg"));

        Assert.Equal(LookFailure.None, await _store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(10, 120, 200))));
        layout.WaitForAssertion(() => Assert.Single(layout.FindAll("img.look-bg")));
        Assert.Single(layout.FindAll(".look-shade"));
        Assert.Contains("focused", layout.FindAll(".tile")[0].ClassList);

        await _store.ResetAsync();
        layout.WaitForAssertion(() => Assert.Empty(layout.FindAll("img.look-bg")));
        Assert.Empty(layout.FindAll(".look-shade"));
    }

    [Fact]
    public async Task Home_stops_listening_to_the_store_when_it_goes_away()
    {
        _ = Render<Home>("/");
        DisposeComponents();
        Assert.Equal(LookFailure.None, await _store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(1, 2, 3))));
        await _store.ResetAsync();
    }

    // ---- Settings menu ----

    [Fact]
    public async Task The_settings_menu_has_background_right_after_controls_and_it_opens()
    {
        var layout = Render<Settings>("/settings");
        var labels = layout.FindAll(".settings-tile").Select(b => b.TextContent.Trim()).ToArray();
        Assert.Equal(labels.ToList().IndexOf("Controls") + 1, labels.ToList().IndexOf("Background"));
        Assert.Equal("Help improve Couchbox", _nav.Menu[_nav.MenuIndexOf(LauncherNavigation.BackgroundMenuId) + 1] == LauncherNavigation.HelpMenuId ? "Help improve Couchbox" : "");

        // Second row of the grid: Bluetooth, Sound output, Controls, Background.
        await Key(layout, "ArrowDown");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");
        await Key(layout, "ArrowRight");

        Assert.Equal("Background", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "Enter");
        Assert.EndsWith("/settings/background", _fake.Uri);
        Assert.Equal(LauncherScreen.Background, _nav.Screen);
    }

    [Fact]
    public void Clicking_background_in_the_menu_opens_it()
    {
        var layout = Render<Settings>("/settings");
        layout.FindAll(".settings-tile").First(b => b.TextContent.Trim() == "Background").Click();
        Assert.EndsWith("/settings/background", _fake.Uri);
    }

    [Fact]
    public void The_menu_indexes_and_the_route_know_background()
    {
        Assert.Equal(["status", "updates", "network", "folders", "bluetooth", "sound", "controls", "background", "help", "pin", "diagnostic", "web", "notifications", "restart"], LauncherNavigation.MenuEntries);
        Assert.Equal(7, LauncherNavigation.BackgroundMenuIndex);
        Assert.Equal(8, LauncherNavigation.HelpMenuIndex);
        Assert.Equal(9, LauncherNavigation.PinMenuIndex);
        Assert.Equal(10, LauncherNavigation.DiagnosticMenuIndex);
        Assert.Equal(11, LauncherNavigation.WebMenuIndex);
        Assert.Equal(12, LauncherNavigation.NotificationsMenuIndex);
        Assert.Equal(13, LauncherNavigation.RestartMenuIndex);
        Assert.Equal(14, LauncherNavigation.InstallMenuIndex);
        Assert.Equal(14, LauncherNavigation.TailscaleMenuIndex);

        var nav = new LauncherNavigation(new PinSession());
        nav.SyncFromPath("/settings/background");
        Assert.Equal(LauncherScreen.Background, nav.Screen);
        Assert.Equal(LauncherNavigation.BackgroundMenuIndex, nav.MenuIndex);
        Assert.Equal(LauncherNavigation.BackgroundMenuId, nav.MenuFocusId);
        Assert.Equal("/settings/background", nav.Path);
        Assert.True(nav.NeedsPin);
    }

    // ---- The Background page ----

    [Fact]
    public void The_page_needs_the_pin()
    {
        var layout = Render<SettingsBackground>("/settings/background", unlock: false);
        Assert.Contains("Enter your PIN", layout.Markup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Choose a picture", layout.Markup);
    }

    [Fact]
    public void The_main_view_has_the_help_a_status_line_and_one_button_without_a_picture()
    {
        var layout = Render<SettingsBackground>("/settings/background");
        Assert.Contains("Pick a picture from a network folder to use as the Home background.", layout.Markup);
        Assert.NotEmpty(layout.Find(".settings-status").TextContent.Trim());
        Assert.Equal(["Choose a picture"], Buttons(layout));
        Assert.Equal("Choose a picture", Focused(layout));
    }

    [Fact]
    public async Task With_a_picture_reset_shows_and_selecting_it_resets_and_says_so()
    {
        var layout = Render<SettingsBackground>("/settings/background");
        await _store.SaveAsync(TestPictures.Png(8, 8, TestPictures.Solid(1, 2, 3)));
        // A new visit to the page shows Reset.
        layout = Render2<SettingsBackground>();
        Assert.Equal(["Choose a picture", "Reset to default"], Buttons(layout));

        await Key(layout, "ArrowDown");
        Assert.Equal("Reset to default", Focused(layout));
        await Key(layout, "Enter");
        await Until(layout, () => _store.Current is null);
        await Until(layout, () => layout.Markup.Contains("Background reset to the default."));
        Assert.Equal(["Choose a picture"], Buttons(layout));
    }

    private IRenderedComponent<MainLayout> Render2<T>()
        where T : IComponent
    {
        DisposeComponents();
        return RenderComponent<MainLayout>(p => p.Add(
            l => l.Body,
            (RenderFragment)(b =>
            {
                b.OpenComponent<T>(0);
                b.CloseComponent();
            })));
    }

    [Fact]
    public async Task Back_from_the_main_view_goes_to_the_menu_with_background_highlighted()
    {
        var layout = Render<SettingsBackground>("/settings/background");
        await Key(layout, "Escape");
        Assert.Equal(LauncherScreen.Settings, _nav.Screen);
        Assert.Equal(LauncherNavigation.BackgroundMenuId, _nav.MenuFocusId);
    }

    [Fact]
    public async Task Browsing_with_the_keys_picks_a_picture_and_back_works_at_each_level()
    {
        Directory.CreateDirectory(Path.Combine(_share, "Holidays"));
        File.WriteAllBytes(Path.Combine(_share, "Holidays", "beach.png"), TestPictures.Png(8, 8, TestPictures.Solid(200, 100, 0)));
        File.WriteAllBytes(Path.Combine(_share, "ignore.txt"), [1]);
        var layout = Render<SettingsBackground>("/settings/background");

        await Key(layout, "Enter");
        await Until(layout, () => layout.FindAll(".net-list .setting-button").Count > 0);
        Assert.Equal("Network folders", layout.Find("h1.settings-title").TextContent.Trim());
        Assert.Equal(["Family"], Rows(layout));

        await Key(layout, "Enter");
        await Until(layout, () => layout.Find("h1.settings-title").TextContent.Trim() == "Family");
        Assert.Equal(["Holidays"], Rows(layout));

        await Key(layout, "Enter");
        await Until(layout, () => layout.Find("h1.settings-title").TextContent.Trim() == "Holidays");
        Assert.Equal(["beach.png"], Rows(layout));

        // Back at each level.
        await Key(layout, "Escape");
        await Until(layout, () => layout.Find("h1.settings-title").TextContent.Trim() == "Family");
        await Key(layout, "Escape");
        await Until(layout, () => layout.Find("h1.settings-title").TextContent.Trim() == "Network folders");
        await Key(layout, "Escape");
        Assert.Equal("Background", layout.Find("h1.settings-title").TextContent.Trim());
        Assert.Equal(LauncherScreen.Background, _nav.Screen);

        // And choosing the picture: Choose, Family, Holidays, beach.png.
        await Key(layout, "Enter");
        await Until(layout, () => layout.FindAll(".net-list .setting-button").Count > 0);
        await Key(layout, "Enter");
        await Until(layout, () => layout.Find("h1.settings-title").TextContent.Trim() == "Family");
        await Key(layout, "Enter");
        await Until(layout, () => layout.Find("h1.settings-title").TextContent.Trim() == "Holidays");
        await Key(layout, "Enter");
        await Until(layout, () => layout.Markup.Contains("Background changed."));
        Assert.NotNull(_store.Current);
        Assert.Equal(["Choose a picture", "Reset to default"], Buttons(layout));
    }

    [Fact]
    public async Task A_folder_that_has_gone_gives_the_plain_sentence_and_back_still_works()
    {
        // The share disappears after the first level was listed: the page says the one generic sentence and never the path.
        File.WriteAllText(Path.Combine(_share, "x"), "x");
        var layout = Render<SettingsBackground>("/settings/background", limits: new BackgroundLimits { ListTimeout = TimeSpan.FromMilliseconds(100) });
        await Key(layout, "Enter");
        await Until(layout, () => layout.FindAll(".net-list .setting-button").Count > 0);
        Directory.Delete(_share, true);
        await Key(layout, "Enter");
        await Until(layout, () => layout.Markup.Contains("Couldn't open that folder."));
        Assert.DoesNotContain(_share, layout.Markup);
        await Key(layout, "Escape");
        // The failed folder never became a level, so we are still on the first level: Back leaves the browser.
        await Until(layout, () => layout.Find("h1.settings-title").TextContent.Trim() == "Background");
    }

    [Fact]
    public async Task Without_network_folders_the_page_says_so()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        _store = HomeTestServices.Add(Services, Path.Combine(_tmp.FullName, "home"));
        var pins = new PinStore(new PinPaths { Directory = Path.Combine(_tmp.FullName, "pin") });
        pins.Create("1234");
        _session = new PinSession();
        Services.AddSingleton(pins);
        Services.AddSingleton(_session);
        Services.AddSingleton<IFolderClient>(new MockFolderClient());
        _nav = Services.GetRequiredService<LauncherNavigation>();
        Services.GetRequiredService<FakeNavigationManager>().NavigateTo("/settings/background");
        var layout = Render2<SettingsBackground>();
        _nav.SyncFromPath("/settings/background");
        _session.Unlock();
        layout.Render();

        await Key(layout, "Enter");
        await Until(layout, () => layout.Markup.Contains("No network folders yet. Add one in Settings, Network folders."));
    }

    // ---- CSS ----

    private static string Css() => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/app.css"));

    private static string Rule(string css, string selector)
    {
        var m = Regex.Match(css, Regex.Escape(selector) + @"\s*\{([^}]*)\}");
        Assert.True(m.Success, selector);
        return m.Groups[1].Value;
    }

    [Fact]
    public void The_home_mark_is_small_muted_and_fixed_in_the_bottom_right_corner()
    {
        var rule = Rule(Css(), ".home-mark");
        Assert.Contains("position: fixed", rule);
        Assert.Contains("right: 3vw", rule);
        Assert.Contains("bottom: 3vh", rule);
        Assert.Contains("font-size: clamp(0.7rem, 1.1vw, 1.2rem)", rule);
        Assert.Contains("color: #9aa6ba", rule);
        Assert.Contains("opacity: 0.7", rule);
        Assert.Contains("text-shadow", rule);
        Assert.Contains("pointer-events: none", rule);
        Assert.DoesNotContain("uppercase", rule);
        Assert.DoesNotContain("letter-spacing", rule);
    }

    [Fact]
    public void The_picture_covers_the_screen_and_the_shade_is_dark_and_subtle()
    {
        var css = Css();
        var bg = Rule(css, ".look-bg");
        Assert.Contains("position: fixed", bg);
        Assert.Contains("inset: 0", bg);
        Assert.Contains("object-fit: cover", bg);
        Assert.Contains("z-index: -2", bg);

        var shade = Rule(css, ".look-shade");
        Assert.Contains("background: rgba(7, 8, 12, 0.45)", shade);
        Assert.Contains("z-index: -1", shade);
        Assert.Contains("pointer-events: none", shade);
    }

    [Fact]
    public void The_tiles_are_centred_again_and_the_old_wordmark_is_gone()
    {
        var css = Css();
        Assert.DoesNotContain(".wordmark", css);
        Assert.DoesNotContain("margin-top: -6vh", Rule(css, ".tiles"));
    }

    [Fact]
    public void The_browser_lock_allows_the_launcher_address_the_picture_comes_from()
    {
        // The picture is a same-origin <img>: the lock allows everything under http://127.0.0.1:8080/ and nothing else.
        var policy = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/chromium/policies/managed/couchbox.json"));
        Assert.Contains("\"http://127.0.0.1:8080/\"", policy);
        Assert.DoesNotContain("ImagesBlockedForUrls", policy);
        Assert.DoesNotContain("DefaultImagesSetting", policy);
    }
}
