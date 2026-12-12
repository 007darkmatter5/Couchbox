using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.40: the version, the release note and the README section.</summary>
public class PlayerOneReleaseTests
{
    private static string RepoFile(string relative) => Path.Combine(CollectorHarness.RepoRoot(), relative);

    [Fact]
    public void The_release_is_0_6_40_with_one_short_whats_new_bullet_and_a_readme_section()
    {
        Assert.Contains("ImageVersion=0.6.41", File.ReadAllText(RepoFile("image/mkosi.conf")));
        var bullets = File.ReadAllLines(RepoFile("whats-new/0.6.40.md")).Where(l => l.Trim().Length > 0).ToList();
        Assert.Single(bullets);
        Assert.All(bullets, b =>
        {
            Assert.StartsWith("- ", b);
            Assert.True(b.Length <= 200, b);
            Assert.DoesNotContain("Nothing else", b, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains("## Player 1 is the controller you hold (0.6.40)", File.ReadAllText(RepoFile("README.md")));
    }
}
