using Bunit;
using Bunit.TestDoubles;
using Couchbox.Launcher.Components.Layout;
using Couchbox.Launcher.Components.Pages;
using Couchbox.Launcher.Controls;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.26: Settings is a paged 4 x 2 tile grid. Focus is still one index into the menu; the page is derived from it.</summary>
public class SettingsGridNavigationTests
{
    // 15 entries: Status, the 11 other base ones, plus ROMs folder, Retro Games and Games library. Page 1 holds 8, page 2 holds 7.
    private static LauncherNavigation Menu13()
    {
        var nav = new LauncherNavigation();
        nav.SetGamesAppInstalled(true);
        nav.SyncFromPath("/settings");
        Assert.Equal(15, nav.Menu.Count);
        return nav;
    }

    private static LauncherNavigation At(LauncherNavigation nav, int index)
    {
        nav.FocusMenu(index);
        return nav;
    }

    [Fact]
    public void The_grid_is_four_by_two_and_the_helpers_agree()
    {
        Assert.Equal(4, SettingsGrid.Columns);
        Assert.Equal(2, SettingsGrid.Rows);
        Assert.Equal(8, SettingsGrid.PageSize);
        Assert.Equal(6, SettingsGrid.WebPageSize);
        Assert.Equal(1, SettingsGrid.PageCount(8));
        Assert.Equal(2, SettingsGrid.PageCount(9));
        Assert.Equal(2, SettingsGrid.PageCount(14));
        Assert.Equal(1, SettingsGrid.PageCount(0));
        Assert.Equal(1, SettingsGrid.PageOf(8));
        Assert.Equal(0, SettingsGrid.PageOf(7));
        Assert.Equal(1, SettingsGrid.RowOf(13));
        Assert.Equal(1, SettingsGrid.ColOf(13));
        Assert.Equal(12, SettingsGrid.Landing(1, 1, 3, 13));
    }

    [Fact]
    public void Fifteen_entries_are_page_one_of_two_with_eight_and_seven()
    {
        var nav = Menu13();
        Assert.Equal(2, nav.MenuPageCount);
        Assert.Equal(0, nav.MenuPage);
        nav.FocusMenu(7);
        Assert.Equal(0, nav.MenuPage);
        nav.FocusMenu(8);
        Assert.Equal(1, nav.MenuPage);
        nav.FocusMenu(14);
        Assert.Equal(1, nav.MenuPage);
    }

    [Fact]
    public void Right_on_the_last_column_turns_to_the_next_page_on_the_same_row_first_column()
    {
        var nav = At(Menu13(), 3);
        nav.Apply(NavCommand.Right);
        Assert.Equal(8, nav.MenuIndex);
        // Second row, last column -> page 2, second row, first column (index 12 exists: 15 entries).
        At(nav, 7);
        nav.Apply(NavCommand.Right);
        Assert.Equal(12, nav.MenuIndex);
    }

    [Fact]
    public void Right_into_a_short_page_is_clamped_to_the_last_tile_that_exists()
    {
        // 15 entries: page 2's second row holds indexes 12 to 14, so the first of them exists.
        var nav = new LauncherNavigation();
        nav.SetGamesAppInstalled(true);
        nav.SyncFromPath("/settings");
        Assert.Equal(15, nav.Menu.Count);
        At(nav, 7).Apply(NavCommand.Right);
        Assert.Equal(12, nav.MenuIndex);

        // 12 entries: page 2 has only 8..11, so the second row (12) is clamped to the last tile.
        var small = new LauncherNavigation();
        small.SyncFromPath("/settings");
        Assert.Equal(12, small.Menu.Count);
        At(small, 7).Apply(NavCommand.Right);
        // Page 2 has indexes 8..11: row 1 would be 12, clamped to 11.
        Assert.Equal(11, small.MenuIndex);
    }

    [Fact]
    public void Right_on_the_last_tile_of_a_short_page_goes_on_and_at_the_very_end_nothing_happens()
    {
        var nav = At(Menu13(), 10);
        nav.Apply(NavCommand.Right);
        Assert.Equal(11, nav.MenuIndex);
        // Last column of the last page: nothing beyond, nothing happens.
        nav.Apply(NavCommand.Right);
        Assert.Equal(11, nav.MenuIndex);
        // The very last tile has no page beyond either.
        At(nav, 14).Apply(NavCommand.Right);
        Assert.Equal(14, nav.MenuIndex);
        Assert.Equal(1, nav.MenuPage);

        // A short last page: Right on its last tile (not in the last column) has nowhere to go.
        var small = new LauncherNavigation();
        small.SyncFromPath("/settings");
        At(small, 11).Apply(NavCommand.Right);
        Assert.Equal(11, small.MenuIndex);
    }

    [Fact]
    public void Left_on_the_first_column_goes_back_a_page_to_the_last_column_of_the_same_row()
    {
        var nav = At(Menu13(), 8);
        nav.Apply(NavCommand.Left);
        Assert.Equal(3, nav.MenuIndex);
        At(nav, 12);
        nav.Apply(NavCommand.Left);
        Assert.Equal(7, nav.MenuIndex);
        At(nav, 0);
        nav.Apply(NavCommand.Left);
        Assert.Equal(0, nav.MenuIndex);
    }

    [Fact]
    public void Up_and_Down_move_between_the_two_rows_and_stop_at_the_edges()
    {
        var nav = At(Menu13(), 2);
        nav.Apply(NavCommand.Up);
        Assert.Equal(2, nav.MenuIndex);
        nav.Apply(NavCommand.Down);
        Assert.Equal(6, nav.MenuIndex);
        nav.Apply(NavCommand.Down);
        Assert.Equal(6, nav.MenuIndex);
        nav.Apply(NavCommand.Up);
        Assert.Equal(2, nav.MenuIndex);
    }

    [Fact]
    public void Down_into_a_shorter_bottom_row_lands_on_the_last_tile_of_the_page()
    {
        // Page 2 of 15: top row 8..11, bottom row 12..14: from the last column Down lands on the last tile.
        var nav = At(Menu13(), 11);
        nav.Apply(NavCommand.Down);
        Assert.Equal(14, nav.MenuIndex);
        nav.Apply(NavCommand.Up);
        Assert.Equal(10, nav.MenuIndex);
        // A page with no bottom row at all: Down does nothing.
        var small = new LauncherNavigation();
        small.SyncFromPath("/settings");
        At(small, 9).Apply(NavCommand.Down);
        Assert.Equal(9, small.MenuIndex);
    }

    [Fact]
    public void Page_commands_keep_the_row_and_column_and_clamp_to_the_last_tile()
    {
        var nav = At(Menu13(), 5);
        nav.Apply(NavCommand.PageNext);
        Assert.Equal(13, nav.MenuIndex);
        nav.Apply(NavCommand.PageNext);
        Assert.Equal(13, nav.MenuIndex);
        nav.Apply(NavCommand.PagePrevious);
        Assert.Equal(5, nav.MenuIndex);
        nav.Apply(NavCommand.PagePrevious);
        Assert.Equal(5, nav.MenuIndex);

        // Top row, third column: page 2 has it.
        At(nav, 2);
        nav.Apply(NavCommand.PageNext);
        Assert.Equal(10, nav.MenuIndex);

        // Clamped: second row, last column of page 1 -> page 2 only has one tile on its second row.
        At(nav, 7);
        nav.Apply(NavCommand.PageNext);
        Assert.Equal(14, nav.MenuIndex);
    }

    [Fact]
    public void Select_opens_the_focused_tile_on_either_page_and_back_from_the_grid_goes_home()
    {
        var nav = At(Menu13(), 11);
        nav.Apply(NavCommand.Select);
        Assert.Equal(LauncherNavigation.HelpMenuId, nav.MenuFocusId);
        Assert.Equal(LauncherScreen.Help, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(11, nav.MenuIndex);
        Assert.Equal(1, nav.MenuPage);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
    }

    [Theory]
    [InlineData(LauncherNavigation.DiagnosticMenuId, LauncherScreen.Diagnostic)]
    [InlineData(LauncherNavigation.WebMenuId, LauncherScreen.WebSettings)]
    [InlineData(LauncherNavigation.PinMenuId, LauncherScreen.Pin)]
    [InlineData(LauncherNavigation.TailscaleMenuId, LauncherScreen.Tailscale)]
    [InlineData(LauncherNavigation.InstallMenuId, LauncherScreen.Install)]
    [InlineData(LauncherNavigation.HelpMenuId, LauncherScreen.Help)]
    public void Back_from_a_page_two_entry_returns_to_the_grid_on_page_two_with_the_same_tile(string id, LauncherScreen expected)
    {
        var nav = new LauncherNavigation();
        nav.SetGamesAppInstalled(true);
        nav.SetTailscaleInstalled(true);
        nav.SetInstallOffered(true);
        nav.SyncFromPath("/settings");
        var index = nav.MenuIndexOf(id);
        nav.FocusMenu(index);
        nav.Apply(NavCommand.Select);
        Assert.Equal(expected, nav.Screen);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(id, nav.MenuFocusId);
        Assert.Equal(SettingsGrid.PageOf(index), nav.MenuPage);
        // With Games, Tailscale and Install on (17 entries) every one of these is past page 1.
        Assert.True(nav.MenuPage >= 1);
    }

    [Theory]
    [InlineData("/settings/updates", LauncherNavigation.UpdatesMenuId)]
    [InlineData("/settings/network", LauncherNavigation.NetworkMenuId)]
    [InlineData("/settings/folders", LauncherNavigation.FoldersMenuId)]
    [InlineData("/settings/bluetooth", LauncherNavigation.BluetoothMenuId)]
    [InlineData("/settings/controls", LauncherNavigation.ControlsMenuId)]
    [InlineData("/settings/roms-folder", LauncherNavigation.RomsFolderMenuId)]
    [InlineData("/settings/games", LauncherNavigation.GameSettingsMenuId)]
    [InlineData("/settings/box-art", LauncherNavigation.BoxArtMenuId)]
    [InlineData("/settings/background", LauncherNavigation.BackgroundMenuId)]
    [InlineData("/settings/help", LauncherNavigation.HelpMenuId)]
    [InlineData("/settings/pin", LauncherNavigation.PinMenuId)]
    [InlineData("/settings/diagnostic", LauncherNavigation.DiagnosticMenuId)]
    [InlineData("/settings/web", LauncherNavigation.WebMenuId)]
    [InlineData("/settings/web/accounts", LauncherNavigation.WebMenuId)]
    [InlineData("/settings/tailscale", LauncherNavigation.TailscaleMenuId)]
    [InlineData("/settings/install", LauncherNavigation.InstallMenuId)]
    public void Every_deep_link_lands_Back_on_its_own_tile_and_its_page(string path, string id)
    {
        var nav = new LauncherNavigation();
        nav.SetGamesAppInstalled(true);
        nav.SetTailscaleInstalled(true);
        nav.SetInstallOffered(true);
        nav.SyncFromPath(path);
        Assert.Equal(id, nav.MenuFocusId);
        var expectedPage = SettingsGrid.PageOf(nav.MenuIndexOf(id));
        Assert.Equal(expectedPage, nav.MenuPage);

        // Back (once for the accounts page, which returns to Web settings first).
        for (var i = 0; i < 2 && nav.Screen != LauncherScreen.Settings; i++)
        {
            nav.Apply(NavCommand.Back);
        }

        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(id, nav.MenuFocusId);
        Assert.Equal(expectedPage, nav.MenuPage);
    }

    [Fact]
    public void The_pages_that_set_the_focus_on_their_own_exit_paths_land_on_page_two()
    {
        // 0.6.26 with Games and Tailscale on: Box art is the last tile of page 1; ROMs folder and Retro Games are on page 1 too.
        var nav = new LauncherNavigation();
        nav.SetGamesAppInstalled(true);
        nav.SetTailscaleInstalled(true);

        nav.Go(LauncherScreen.RomsFolder);
        Assert.Equal(LauncherNavigation.RomsFolderMenuId, nav.MenuFocusId);
        nav.Apply(NavCommand.Back);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.RomsFolderMenuId, nav.MenuFocusId);

        nav.Go(LauncherScreen.GameSettings);
        Assert.Equal(LauncherNavigation.GameSettingsMenuId, nav.MenuFocusId);

        // "PIN changed." puts the highlight back on Parental PIN, which is on page 2.
        nav.PinChanged();
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.PinMenuId, nav.MenuFocusId);
        Assert.Equal(1, nav.MenuPage);
        Assert.Equal("PIN changed.", nav.Notice);

        // The remote's Menu key from a page-two sub-page stops at the grid, same tile.
        nav.SyncFromPath("/settings/diagnostic");
        nav.Apply(NavCommand.OpenSettings);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(LauncherNavigation.DiagnosticMenuId, nav.MenuFocusId);
        Assert.Equal(1, nav.MenuPage);
    }

    [Fact]
    public void Clicking_the_page_arrows_focuses_the_first_tile_of_the_new_page()
    {
        var nav = Menu13();
        nav.FocusMenu(5);
        nav.FocusMenuPage(1);
        Assert.Equal(8, nav.MenuIndex);
        nav.FocusMenuPage(0);
        Assert.Equal(0, nav.MenuIndex);
        nav.FocusMenuPage(2);
        Assert.Equal(0, nav.MenuIndex);
        nav.FocusMenuPage(-1);
        Assert.Equal(0, nav.MenuIndex);
    }

    private sealed class CountingPage : INavPage
    {
        public int Seen { get; private set; }

        public bool Handle(NavCommand command)
        {
            Seen++;
            return true;
        }

        public bool HandleText(string key) => false;
    }

    [Theory]
    [InlineData(NavCommand.PagePrevious)]
    [InlineData(NavCommand.PageNext)]
    public void Every_other_screen_ignores_the_page_commands(NavCommand command)
    {
        // Home: the highlight stays on the tile.
        var nav = new LauncherNavigation();
        nav.Apply(NavCommand.Right);
        var before = nav.Index;
        nav.Apply(command);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(before, nav.Index);

        // Sub-pages: the page never sees it, and no screen changes (nothing reads it as Select or Back).
        foreach (var path in new[]
        {
            "/status", "/status/can-run", "/store", "/games", "/settings/updates", "/settings/network", "/settings/folders",
            "/settings/bluetooth", "/settings/help", "/settings/install", "/settings/pin", "/settings/diagnostic", "/settings/web",
            "/settings/web/accounts", "/settings/controls", "/settings/controls/mouse", "/settings/controls/controller", "/settings/box-art",
            "/settings/background",
        })
        {
            var page = new CountingPage();
            var n = new LauncherNavigation { Page = page };
            n.SyncFromPath(path);
            n.Page = page;
            var screen = n.Screen;
            n.Apply(command);
            Assert.Equal(screen, n.Screen);
            Assert.Equal(0, page.Seen);
        }
    }

    [Fact]
    public void The_pin_pad_does_not_get_the_page_commands_either()
    {
        var session = new PinSession();
        var nav = new LauncherNavigation(session);
        nav.SyncFromPath("/settings");
        var page = new CountingPage();
        nav.Page = page;
        Assert.True(nav.NeedsPin);
        nav.Apply(NavCommand.PageNext);
        Assert.Equal(0, page.Seen);
        Assert.Equal(LauncherScreen.Settings, nav.Screen);
        Assert.Equal(0, nav.MenuIndex);
    }

    [Fact]
    public void The_command_enum_only_grew_at_the_end()
    {
        Assert.Equal(7, (int)NavCommand.OpenSettings);
        Assert.Equal(8, (int)NavCommand.PagePrevious);
        Assert.Equal(9, (int)NavCommand.PageNext);
    }
}

public class SettingsGridKeyTests
{
    [Theory]
    [InlineData("PageUp", NavCommand.PagePrevious)]
    [InlineData("ChannelUp", NavCommand.PagePrevious)]
    [InlineData("PageDown", NavCommand.PageNext)]
    [InlineData("ChannelDown", NavCommand.PageNext)]
    public void Keyboard_and_remote_keys_turn_the_page(string key, NavCommand expected)
    {
        Assert.Equal(expected, KeyMap.FromKey(key));
        // A held key does not skip several pages.
        Assert.True(KeyMap.IgnoreRepeat(expected));
    }

    [Fact]
    public void LB_and_RB_page_only_while_they_are_set_to_Nothing()
    {
        var map = new ControlsMap();
        Assert.Equal(NavCommand.PagePrevious, GamepadMap.FromButton(4));
        Assert.Equal(NavCommand.PageNext, GamepadMap.FromButton(5));
        Assert.Equal(NavCommand.PagePrevious, GamepadMap.FromButton(4, null, map));

        // The person's own choice always wins.
        map.TrySet(PadButton.LB, ControlAction.Back);
        map.TrySet(PadButton.RB, ControlAction.Home);
        Assert.Equal(NavCommand.Back, GamepadMap.FromButton(4, null, map));
        Assert.Equal(NavCommand.Home, GamepadMap.FromButton(5, null, map));

        // Other buttons set to Nothing stay silent.
        var quiet = new ControlsMap();
        quiet.TrySet(PadButton.X, ControlAction.Nothing);
        Assert.Null(GamepadMap.FromButton(2, null, quiet));
        Assert.Null(GamepadMap.FromButton(3));
    }

    [Fact]
    public void The_command_list_has_the_one_note_line_and_no_new_assignable_action()
    {
        Assert.Contains("LB and RB turn the page in Settings while they are set to Nothing.", ControlCommands.FixedText);
        Assert.Equal(5, ControlCommands.Actions.Count);
        Assert.Equal(6, ControlCommands.All().Count);
    }

    [Fact]
    public void The_page_script_forwards_the_paging_keys()
    {
        var js = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher/wwwroot/js/input.js"));
        foreach (var key in new[] { "PageUp", "PageDown", "ChannelUp", "ChannelDown" })
        {
            Assert.Contains("\"" + key + "\"", js);
        }
    }

    [Fact]
    public void Game_code_never_reads_the_launcher_pad_map()
    {
        // A game must never get PagePrevious / PageNext: only the launcher's layout maps pad buttons through GamepadMap.
        var root = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher");
        var users = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".razor")) && !f.Contains("/obj/") && !f.Contains("/bin/"))
            .Where(f => File.ReadAllText(f).Contains("GamepadMap.", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f))
            .Order()
            .ToArray();
        Assert.Equal(["MainLayout.razor"], users);
    }
}

/// <summary>The TV page: only the current page's tiles, a clear page line with clickable arrows, the same labels as before.</summary>
public class SettingsGridPageTests : TestContext
{
    private readonly LauncherNavigation _nav;
    private readonly FakeNavigationManager _fake;

    public SettingsGridPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddScoped<LauncherNavigation>();
        _nav = Services.GetRequiredService<LauncherNavigation>();
        _fake = Services.GetRequiredService<FakeNavigationManager>();
    }

    private IRenderedComponent<MainLayout> Render()
    {
        _fake.NavigateTo("/settings");
        return RenderComponent<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b =>
        {
            b.OpenComponent<Settings>(0);
            b.CloseComponent();
        })));
    }

    private static string[] Labels(IRenderedComponent<MainLayout> layout) =>
        layout.FindAll(".settings-tile").Select(b => b.TextContent.Trim()).ToArray();

    private static Task Key(IRenderedComponent<MainLayout> layout, string key) =>
        layout.InvokeAsync(() => layout.Instance.OnKey(key, false));

    private static Task Pad(IRenderedComponent<MainLayout> layout, int button) =>
        layout.InvokeAsync(() => layout.Instance.OnPadButton(button));

    [Fact]
    public void Page_one_draws_eight_tiles_each_with_a_picture_and_the_old_list_class_is_gone()
    {
        var layout = Render();
        Assert.Equal(8, layout.FindAll(".settings-tile").Count);
        Assert.Equal(8, layout.FindAll(".settings-tile svg.settings-icon").Count);
        Assert.Empty(layout.FindAll(".settings-buttons, .setting-button"));
        Assert.Equal("list", layout.Find(".settings-grid").GetAttribute("role"));
        Assert.Equal("Status", layout.Find(".settings-tile.focused").TextContent.Trim());
        Assert.Equal("Status", Labels(layout)[0]);
        Assert.Contains("Page 1 of 2", layout.Find(".settings-pager-text").TextContent);
        Assert.Equal("polite", layout.Find(".settings-pager-text").GetAttribute("aria-live"));
        Assert.True(layout.Find("button[aria-label='Previous page']").HasAttribute("disabled"));
        Assert.False(layout.Find("button[aria-label='Next page']").HasAttribute("disabled"));
    }

    [Fact]
    public async Task Right_past_the_last_column_turns_the_page_and_the_arrows_follow()
    {
        var layout = Render();
        foreach (var _ in new[] { 1, 2, 3 })
        {
            await Key(layout, "ArrowRight");
        }

        Assert.Equal("Network folders", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "ArrowRight");
        Assert.Equal(["Help improve Couchbox", "Parental PIN", "Diagnostic mode", "Web settings"], Labels(layout));
        Assert.Equal("Help improve Couchbox", layout.Find(".settings-tile.focused").TextContent.Trim());
        Assert.Contains("Page 2 of 2", layout.Find(".settings-pager-text").TextContent);
        Assert.False(layout.Find("button[aria-label='Previous page']").HasAttribute("disabled"));
        Assert.True(layout.Find("button[aria-label='Next page']").HasAttribute("disabled"));

        await Key(layout, "ArrowLeft");
        Assert.Equal(8, Labels(layout).Length);
        Assert.Equal("Network folders", layout.Find(".settings-tile.focused").TextContent.Trim());
    }

    [Fact]
    public async Task Page_keys_and_pad_bumpers_turn_the_page()
    {
        var layout = Render();
        await Key(layout, "PageDown");
        Assert.Equal("Help improve Couchbox", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "PageUp");
        Assert.Equal("Status", layout.Find(".settings-tile.focused").TextContent.Trim());
        await Key(layout, "ChannelDown");
        Assert.Contains("Page 2 of 2", layout.Markup);
        await Pad(layout, 4);
        Assert.Contains("Page 1 of 2", layout.Markup);
        await Pad(layout, 5);
        Assert.Contains("Page 2 of 2", layout.Markup);
    }

    [Fact]
    public async Task Clicking_the_arrows_changes_the_page_and_focuses_its_first_tile()
    {
        var layout = Render();
        await layout.InvokeAsync(() => layout.Find("button[aria-label='Next page']").Click());
        Assert.Equal("Help improve Couchbox", layout.Find(".settings-tile.focused").TextContent.Trim());
        Assert.Equal(4, Labels(layout).Length);
        await layout.InvokeAsync(() => layout.Find("button[aria-label='Previous page']").Click());
        Assert.Equal("Status", layout.Find(".settings-tile.focused").TextContent.Trim());
    }

    [Fact]
    public async Task Clicking_a_page_two_tile_opens_it_and_back_returns_to_page_two_with_the_tile_focused()
    {
        var layout = Render();
        await Key(layout, "PageDown");
        layout.FindAll(".settings-tile").First(t => t.TextContent.Trim() == "Diagnostic mode").Click();
        Assert.EndsWith("/settings/diagnostic", _fake.Uri);
        Assert.Equal(LauncherScreen.Diagnostic, _nav.Screen);

        await Key(layout, "Escape");
        Assert.EndsWith("/settings", _fake.Uri);
        Assert.Equal(LauncherNavigation.DiagnosticMenuId, _nav.MenuFocusId);
        Assert.Equal(1, _nav.MenuPage);
        Assert.Equal("Diagnostic mode", layout.Find(".settings-tile.focused").TextContent.Trim());
        Assert.Contains("Page 2 of 2", layout.Markup);
    }

    [Fact]
    public async Task The_status_line_stays_under_the_title_and_an_unmapped_pad_button_does_not_page()
    {
        var layout = Render();
        _nav.SetNotice("Removed Games.");
        layout.Render();
        Assert.Contains("Removed Games.", layout.Find(".settings-status").TextContent);

        await Pad(layout, 2);
        Assert.Contains("Page 1 of 2", layout.Markup);
    }
}
