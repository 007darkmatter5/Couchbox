using System.Text.RegularExpressions;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.43: the version, the release note, the README text and the pinned, PC-only build of the Intel video driver for Plex.</summary>
public class PlexVaapiReleaseTests
{
    private static string RepoFile(string relative) => Path.Combine(CollectorHarness.RepoRoot(), relative);

    [Fact]
    public void The_release_is_0_6_43_with_one_short_whats_new_bullet_and_the_readme_describes_the_driver()
    {
        Assert.Contains("ImageVersion=0.6.49", File.ReadAllText(RepoFile("image/mkosi.conf")));
        var bullets = File.ReadAllLines(RepoFile("whats-new/0.6.43.md")).Where(l => l.Trim().Length > 0).ToList();
        Assert.Single(bullets);
        Assert.StartsWith("- ", bullets[0]);
        Assert.True(bullets[0].Length <= 200);
        var readme = File.ReadAllText(RepoFile("README.md"));
        Assert.Contains("intel-media-driver 24.2.5", readme);
        Assert.Contains("`PlexVaapi`", readme);
        Assert.DoesNotContain("this waits for a Plex build on a newer runtime", readme);
    }

    [Fact]
    public void The_driver_sources_and_the_sdk_are_pinned_by_checksum_and_the_libva_is_the_runtimes()
    {
        var pins = File.ReadAllText(RepoFile("image/vaapi/pins.env"));
        Assert.Matches(new Regex(@"^MEDIA_SHA256=[0-9a-f]{64}$", RegexOptions.Multiline), pins);
        Assert.Matches(new Regex(@"^GMMLIB_SHA256=[0-9a-f]{64}$", RegexOptions.Multiline), pins);
        Assert.Matches(new Regex(@"^SDK_COMMIT=[0-9a-f]{64}$", RegexOptions.Multiline), pins);
        Assert.Contains("SDK_REF=runtime/org.freedesktop.Sdk/x86_64/23.08", pins);
        Assert.Contains("LIBVA_EXPECT=1.19.0", pins);
        Assert.Contains("MEDIA_VERSION=24.2.5", pins);
        Assert.Contains("intel-media-24.2.5.tar.gz", pins);
    }

    [Fact]
    public void Only_the_pc_build_builds_and_installs_the_driver()
    {
        var build = File.ReadAllText(RepoFile("build.sh"));
        Assert.Equal(2, Regex.Matches(build, @"--extra-tree=""\$\(pwd\)/\$\{vaapi_tree\}""").Count);
        Assert.DoesNotContain("arm64 out/mkosi-arm64 --extra-tree", build);
        foreach (var conf in new[] { "image/mkosi.conf", "image/mkosi.conf.d/10-pi.conf", "image/mkosi.conf.d/10-pc.conf" })
        {
            Assert.DoesNotContain("vaapi", File.ReadAllText(RepoFile(conf)), StringComparison.Ordinal);
        }

        Assert.Contains("No Intel video driver in the Pi image", File.ReadAllText(RepoFile(".github/workflows/image.yml")));
    }

    [Fact]
    public void The_driver_is_never_forced_the_probe_is_the_only_way_it_is_selected()
    {
        // The two variables appear in the launcher only in PlexVaapi.EnvArgs.
        var apps = Path.Combine(CollectorHarness.RepoRoot(), "src", "Couchbox.Launcher");
        var hits = Directory.EnumerateFiles(apps, "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("LIBVA_DRIVER", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .Order()
            .ToList();
        Assert.Equal(["PlexFiles.cs", "PlexVaapi.cs"], hits);
    }
}
