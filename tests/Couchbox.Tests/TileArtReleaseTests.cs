using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.41: the version, the release note and the README section.</summary>
public class TileArtReleaseTests
{
    private static string RepoFile(string relative) => Path.Combine(CollectorHarness.RepoRoot(), relative);

    [Fact]
    public void The_release_is_0_6_41_with_one_short_whats_new_bullet_and_a_readme_section()
    {
        Assert.Contains("ImageVersion=0.6.41", File.ReadAllText(RepoFile("image/mkosi.conf")));
        var bullets = File.ReadAllLines(RepoFile("whats-new/0.6.41.md")).Where(l => l.Trim().Length > 0).ToList();
        Assert.Single(bullets);
        Assert.All(bullets, b =>
        {
            Assert.StartsWith("- ", b);
            Assert.True(b.Length <= 200, b);
            Assert.DoesNotContain("Nothing else", b, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains("## Tile artwork (0.6.41)", File.ReadAllText(RepoFile("README.md")));
    }
}
