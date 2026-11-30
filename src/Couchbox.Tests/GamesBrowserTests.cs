using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Games;
using Xunit;

namespace Couchbox.Tests;

public class GamesBrowserTests
{
    [Fact]
    public void The_grid_filters_by_system_and_search_and_hides_empty_rows()
    {
        var browser = new GamesBrowser();
        browser.Load(
        [
            Tile("a", "snes", "Super Nintendo", "Quest"),
            Tile("b", "psx", "PlayStation", "Saga", lastPlayed: "2026-11-01"),
            Tile("c", "unsorted", "Unsorted", "random"),
        ]);

        Assert.Equal("shelf online", browser.ShelfLine);
        Assert.Contains(browser.Grid(), game => game.Id == "c");
        Assert.Single(browser.Recent());
        Assert.Empty(browser.Favorites());

        browser.Focus("sys:snes");
        browser.Apply(NavCommand.Select);
        Assert.Equal("snes", browser.SystemId);
        Assert.Equal(["a"], browser.Grid().Select(game => game.Id));
        Assert.Empty(browser.Recent());

        browser.Focus("sys:all");
        browser.Apply(NavCommand.Select);
        browser.Focus("search");
        browser.Apply(NavCommand.Select);
        Assert.True(browser.KeyboardOpen);
        browser.Apply(NavCommand.Select);
        Assert.StartsWith("q", browser.Query, StringComparison.Ordinal);
        Assert.True(browser.HandleBack());
        Assert.Equal("", browser.Query);
        Assert.True(browser.HandleBack());
        Assert.False(browser.KeyboardOpen);
    }

    [Fact]
    public void Favorite_and_detail_stay_on_the_pad_and_play_does_not_launch()
    {
        var browser = new GamesBrowser();
        browser.Load([Tile("a", "snes", "Super Nintendo", "Quest", slow: true, onBox: true)]);
        browser.Focus("game:a");
        browser.Apply(NavCommand.Favorite);
        var change = browser.TakeFavoriteChange();
        Assert.Equal(("a", true), change);
        Assert.Single(browser.Favorites());

        browser.Apply(NavCommand.Select);
        Assert.True(browser.ShowingDetail);
        Assert.Equal("play", browser.FocusId);
        Assert.Equal("Quest", browser.Detail!.Title);
        browser.Apply(NavCommand.Select);
        Assert.True(browser.ShowingDetail);
        Assert.True(browser.HandleBack());
        Assert.False(browser.ShowingDetail);
        Assert.Equal("game:a", browser.FocusId);
    }

    private static GameTile Tile(
        string id,
        string system,
        string name,
        string title,
        string? lastPlayed = null,
        bool slow = false,
        bool onBox = false) =>
        new(id, system, name, title, 1995, 1, false, system == "psx", slow, onBox, lastPlayed);
}
