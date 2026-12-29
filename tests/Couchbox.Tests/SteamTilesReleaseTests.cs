using System.Text.Json;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Couchbox 0.6.70 + Steam 1.1 (a Home tile for every installed Steam game): version, notes, catalog entry and README.</summary>
public class SteamTilesReleaseTests
{
    private static string RepoFile(string relative) => Path.Combine(CollectorHarness.RepoRoot(), relative);

    [Fact]
    public void The_release_is_0_6_70_with_one_plain_whats_new_bullet_that_only_says_what_changed()
    {
        Assert.Contains("ImageVersion=0.6.70", File.ReadAllText(RepoFile("image/mkosi.conf")));
        var bullets = File.ReadAllLines(RepoFile("whats-new/0.6.70.md")).Where(l => l.Trim().Length > 0).ToList();
        Assert.Single(bullets);
        Assert.StartsWith("- ", bullets[0]);
        Assert.True(bullets[0].Length <= 200);
        Assert.DoesNotContain("not change", bullets[0], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Nothing else", bullets[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Steam_1_1_needs_0_6_70_and_both_catalog_copies_agree()
    {
        var source = File.ReadAllText(RepoFile("store/catalog.json"));
        Assert.Equal(source, File.ReadAllText(RepoFile("image/mkosi.extra/usr/lib/couchbox/store/catalog.json")));
        using var doc = JsonDocument.Parse(source);
        var steam = doc.RootElement.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("id").GetString() == "steam");
        var package = steam.GetProperty("package");
        Assert.Equal("1.1", package.GetProperty("version").GetString());
        Assert.Equal("0.6.70", package.GetProperty("needsCouchbox").GetString());
        Assert.Equal("0.6.70", package.GetProperty("testedWith").GetString());
        Assert.EndsWith("/steam-1.1/couchbox-app-steam-1.1.tar.gz", package.GetProperty("url").GetString());
        Assert.Equal(64, package.GetProperty("sha256").GetString()!.Length);
        Assert.True(package.GetProperty("size").GetInt64() > 1000);
        var notes = package.GetProperty("notes").EnumerateArray().Select(n => n.GetString()!).ToList();
        Assert.NotEmpty(notes);
        Assert.All(notes, n => Assert.DoesNotContain("not change", n, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_readme_describes_game_tiles_removing_restoring_and_keeping_Steam_running()
    {
        var readme = File.ReadAllText(RepoFile("README.md"));
        Assert.Contains("Steam game tiles (0.6.70, with Steam 1.1)", readme);
        Assert.Contains("Steam game tiles", readme);
        Assert.Contains("Remove from Home", readme);
        Assert.Contains("Keep Steam running for faster game launches", readme);
        Assert.Contains("IHomeTileProvider", readme);
    }

    [Fact]
    public void F12_never_reaches_Chromiums_blocked_DevTools_notice_while_the_launcher_page_is_in_front_of_a_starting_game()
    {
        var js = File.ReadAllText(RepoFile("src/Couchbox.Launcher/wwwroot/js/input.js"));
        Assert.Contains("state.onF12 = (event) => {", js);
        Assert.Contains("event.key === \"F12\"", js);
        Assert.Contains("window.addEventListener(\"keydown\", state.onF12, true);", js);
        Assert.Contains("window.removeEventListener(\"keydown\", state.onF12, true);", js);
    }
}
