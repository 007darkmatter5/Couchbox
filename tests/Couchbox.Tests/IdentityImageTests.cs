using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.1: the couch/couchshare IDs are pinned and the data partition's ownership is repaired at boot.</summary>
public class IdentityImageTests
{
    private static string[] Lines(string relative) =>
        File.ReadAllLines(Path.Combine(CollectorHarness.RepoRoot(), relative))
            .Where(l => !l.TrimStart().StartsWith('#') && l.Trim().Length > 0).ToArray();

    [Fact]
    public void Sysusers_pins_couch_988_and_couchshare_989()
    {
        var lines = Lines("image/mkosi.extra/etc/sysusers.d/couchbox.conf");
        Assert.Contains(lines, l => l.StartsWith("u couch 988:988 "));
        var gIdx = Array.FindIndex(lines, l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["g", "couch", "988"]);
        var uIdx = Array.FindIndex(lines, l => l.StartsWith("u couch 988:988 "));
        Assert.True(gIdx >= 0, "'g couch 988' is missing");
        Assert.True(gIdx < uIdx, "'g couch 988' must appear before 'u couch 988:988'");
        Assert.Contains(lines, l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries) is ["g", "couchshare", "989"]);
        Assert.DoesNotContain(lines, l => l.StartsWith("u couch - "));
    }

    [Fact]
    public void Tmpfiles_repairs_ownership_of_the_launchers_directories_only()
    {
        var lines = Lines("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        foreach (var dir in new[] { "keys", "share", "pin", "chromium" })
        {
            Assert.Contains($"Z /var/lib/couchbox/{dir} - couch couch -", lines);
        }
        var z = lines.Where(l => l.StartsWith("Z ")).ToList();
        Assert.DoesNotContain(z, l => l.StartsWith("Z /var/lib/couchbox/shares"));
        Assert.DoesNotContain(z, l => l.StartsWith("Z /var/lib/couchbox "));
        Assert.DoesNotContain(z, l => l.StartsWith("Z /var/lib/couchbox/games"));
    }
}
