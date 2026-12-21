using Couchbox.Launcher.Focus;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Home tiles: 4 per row, Left/Right walk the tiles, Up/Down move between rows, no cap on the tile count.</summary>
public class HomeGridTests
{
    private static LauncherNavigation WithTiles(int count)
    {
        // Store + Settings are always there; the rest are generic piece apps (any number).
        var pieces = Enumerable.Range(1, Math.Max(0, count - 2))
            .Select(i => new LauncherNavigation.PieceAppInfo($"app{i}", $"App {i}", $"/app{i}"))
            .ToList();
        var nav = new LauncherNavigation { PieceAppsSource = () => pieces };
        nav.RefreshPieceApps();
        Assert.Equal(count, nav.Tiles.Count);
        return nav;
    }

    private static void Press(LauncherNavigation nav, params NavCommand[] commands)
    {
        foreach (var c in commands)
        {
            nav.Apply(c);
        }
    }

    [Fact]
    public void Four_columns()
    {
        Assert.Equal(4, LauncherNavigation.HomeColumns);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void One_row_up_and_down_stay_put(int count)
    {
        var nav = WithTiles(count);
        Press(nav, NavCommand.Right);
        var at = nav.Index;
        Press(nav, NavCommand.Down);
        Assert.Equal(at, nav.Index);
        Press(nav, NavCommand.Up);
        Assert.Equal(at, nav.Index);
    }

    [Fact]
    public void Left_and_right_stop_at_the_ends()
    {
        var nav = WithTiles(6);
        Press(nav, NavCommand.Left);
        Assert.Equal(0, nav.Index);
        for (var i = 0; i < 10; i++)
        {
            Press(nav, NavCommand.Right);
        }

        Assert.Equal(5, nav.Index);
    }

    [Fact]
    public void Right_at_the_end_of_row_one_continues_on_row_two_and_Left_comes_back()
    {
        var nav = WithTiles(6);
        nav.FocusTile(3);
        Press(nav, NavCommand.Right);
        Assert.Equal(4, nav.Index);
        Press(nav, NavCommand.Left);
        Assert.Equal(3, nav.Index);
    }

    [Theory]
    [InlineData(5, 0, 4)]
    [InlineData(5, 1, 4)]
    [InlineData(5, 3, 4)]
    [InlineData(6, 0, 4)]
    [InlineData(6, 1, 4)]
    [InlineData(6, 2, 5)]
    [InlineData(6, 3, 5)]
    [InlineData(7, 0, 4)]
    [InlineData(7, 1, 4)]
    [InlineData(7, 2, 5)]
    [InlineData(7, 3, 6)]
    [InlineData(8, 2, 6)]
    [InlineData(8, 3, 7)]
    public void Down_from_row_one_lands_on_the_nearest_tile_on_screen_in_a_centred_short_row(int count, int from, int expected)
    {
        var nav = WithTiles(count);
        nav.FocusTile(from);
        Press(nav, NavCommand.Down);
        Assert.Equal(expected, nav.Index);
    }

    [Fact]
    public void Down_on_the_last_row_stays_put()
    {
        var nav = WithTiles(6);
        nav.FocusTile(5);
        Press(nav, NavCommand.Down);
        Assert.Equal(5, nav.Index);
    }

    [Fact]
    public void Up_goes_to_the_tile_above_and_row_one_stays_put()
    {
        var nav = WithTiles(6);
        nav.FocusTile(5); // Settings, centred under Retro Games (tile 2)
        Press(nav, NavCommand.Up);
        Assert.Equal(2, nav.Index);
        Press(nav, NavCommand.Up);
        Assert.Equal(2, nav.Index);
        nav.FocusTile(4); // Home, centred under Plex (tile 1)
        Press(nav, NavCommand.Up);
        Assert.Equal(1, nav.Index);
    }

    [Fact]
    public void Down_into_a_partial_row_then_Up_returns_to_row_one()
    {
        var nav = WithTiles(6);
        nav.FocusTile(3);
        Press(nav, NavCommand.Down);
        Assert.Equal(5, nav.Index);
        Press(nav, NavCommand.Up);
        Assert.Equal(2, nav.Index);
    }

    [Fact]
    public void Eight_tiles_are_two_full_rows()
    {
        var nav = WithTiles(8);
        nav.FocusTile(2);
        Press(nav, NavCommand.Down);
        Assert.Equal(6, nav.Index);
        Press(nav, NavCommand.Up);
        Assert.Equal(2, nav.Index);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(13)]
    [InlineData(20)]
    public void There_is_no_cap_on_tiles_and_every_one_can_be_reached(int count)
    {
        var nav = WithTiles(count);
        var seen = new HashSet<string> { nav.FocusId };
        for (var i = 0; i < count; i++)
        {
            Press(nav, NavCommand.Right);
            seen.Add(nav.FocusId);
        }

        Assert.Equal(count, seen.Count);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);
    }

    [Fact]
    public void Three_rows_walk_down_and_up_one_row_at_a_time()
    {
        var nav = WithTiles(10);
        nav.FocusTile(1);
        Press(nav, NavCommand.Down);
        Assert.Equal(5, nav.Index);
        Press(nav, NavCommand.Down);
        Assert.Equal(8, nav.Index); // row 3 has 2 tiles (8, 9), centred: tile 8 is under tile 5
        Press(nav, NavCommand.Down);
        Assert.Equal(8, nav.Index);
        Press(nav, NavCommand.Up);
        Assert.Equal(5, nav.Index);
    }

    [Fact]
    public void Select_on_row_two_opens_that_tile_and_Back_returns_with_it_highlighted()
    {
        var nav = WithTiles(6);
        nav.FocusTile(0);
        Press(nav, NavCommand.Down);
        Assert.Equal(4, nav.Index);
        var id = nav.FocusId;
        Press(nav, NavCommand.Select);
        Assert.Equal(LauncherScreen.PieceApp, nav.Screen);
        Press(nav, NavCommand.Home);
        Assert.Equal(LauncherScreen.Home, nav.Screen);
        Assert.Equal(id, nav.FocusId);
        Assert.Equal(4, nav.Index);
    }

    [Fact]
    public void Removing_tiles_keeps_the_highlight_on_a_tile_that_exists()
    {
        var pieces = Enumerable.Range(1, 6).Select(i => new LauncherNavigation.PieceAppInfo($"app{i}", $"App {i}", $"/app{i}")).ToList();
        var nav = new LauncherNavigation { PieceAppsSource = () => pieces };
        nav.RefreshPieceApps();
        nav.FocusTile(nav.Tiles.Count - 1);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);

        pieces.RemoveRange(0, 5);
        nav.RefreshPieceApps();

        Assert.Equal(3, nav.Tiles.Count);
        Assert.True(nav.Index < nav.Tiles.Count);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);
    }

    [Fact]
    public void Adding_a_tile_keeps_the_highlight_on_the_same_tile_and_navigation_still_works()
    {
        var pieces = new List<LauncherNavigation.PieceAppInfo>();
        var nav = new LauncherNavigation { PieceAppsSource = () => pieces };
        nav.RefreshPieceApps();
        Assert.Equal(2, nav.Tiles.Count);
        Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);

        for (var i = 1; i <= 7; i++)
        {
            pieces.Add(new($"app{i}", $"App {i}", $"/app{i}"));
            nav.RefreshPieceApps();
            Assert.Equal(LauncherNavigation.StoreId, nav.FocusId);
        }

        Assert.Equal(9, nav.Tiles.Count);
        Press(nav, NavCommand.Down, NavCommand.Down);
        Assert.Equal(8, nav.Index);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);
    }

    [Fact]
    public void Plex_Games_and_Recomps_tiles_sit_in_the_same_grid()
    {
        var nav = new LauncherNavigation();
        nav.SetPlexInstalled(true);
        nav.SetGamesInstalled(true);
        nav.SetRecompsInstalled(true);
        Assert.Equal(5, nav.Tiles.Count);
        nav.FocusTile(0);
        Press(nav, NavCommand.Down);
        Assert.Equal(LauncherNavigation.SettingsId, nav.FocusId);
        Press(nav, NavCommand.Up); // Settings sits between Plex and Retro Games: a tie goes to the left one
        Assert.Equal(LauncherNavigation.PlexId, nav.FocusId);
    }

    private static string Read(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    [Fact]
    public void Home_page_does_not_index_tiles_into_a_fixed_array()
    {
        var razor = Read("src/Couchbox.Launcher/Components/Pages/Home.razor");
        Assert.DoesNotContain("new ElementReference[", razor);
        Assert.DoesNotContain("_refs[index]", razor);
        Assert.Contains("Dictionary<string, ElementReference>", razor);
    }

    [Fact]
    public void Home_css_is_a_wrapping_fixed_size_grid()
    {
        var css = Read("src/Couchbox.Launcher/wwwroot/app.css");
        var tiles = css[css.IndexOf("\n.tiles {", StringComparison.Ordinal)..];
        tiles = tiles[..tiles.IndexOf('}')];
        Assert.Contains("flex-wrap: wrap", tiles);
        Assert.Contains("justify-content: center", tiles);
        Assert.Contains("--home-tile-w", tiles);
        var tile = css[css.IndexOf("\n.tile {", StringComparison.Ordinal)..];
        tile = tile[..tile.IndexOf('}')];
        Assert.Contains("width: var(--home-tile-w)", tile);
        Assert.Contains("flex: 0 0 auto", tile);
    }
}
