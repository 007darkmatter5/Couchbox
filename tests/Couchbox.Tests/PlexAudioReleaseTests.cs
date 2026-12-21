using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.42: the version, the release note and the README line for the shared Plex sound output.</summary>
public class PlexAudioReleaseTests
{
    private static string RepoFile(string relative) => Path.Combine(CollectorHarness.RepoRoot(), relative);

    [Fact]
    public void The_release_is_0_6_42_with_one_short_whats_new_bullet()
    {
        Assert.Contains("ImageVersion=0.6.63", File.ReadAllText(RepoFile("image/mkosi.conf")));
        var bullets = File.ReadAllLines(RepoFile("whats-new/0.6.42.md")).Where(l => l.Trim().Length > 0).ToList();
        Assert.Single(bullets);
        Assert.All(bullets, b =>
        {
            Assert.StartsWith("- ", b);
            Assert.True(b.Length <= 200, b);
            Assert.DoesNotContain("Nothing else", b, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains("shared through `dmix` since 0.6.42", File.ReadAllText(RepoFile("README.md")));
    }
}
