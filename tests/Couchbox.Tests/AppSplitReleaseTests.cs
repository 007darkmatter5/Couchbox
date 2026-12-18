using Xunit;

namespace Couchbox.Tests;

public class AppSplitReleaseTests
{
    private static string Repo(string relative)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "build.sh")))
        {
            dir = dir.Parent;
        }

        return File.ReadAllText(Path.Combine(dir!.FullName, relative));
    }

    [Fact]
    public void The_0_6_47_release_has_short_notes_that_say_only_what_changed_and_a_readme_section()
    {
        var lines = Repo("whats-new/0.6.47.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.InRange(lines.Length, 1, 4);
        foreach (var line in lines)
        {
            Assert.StartsWith("- ", line);
            Assert.InRange(line.Length, 10, 200);
            Assert.DoesNotContain("still", line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("no change", line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("unchanged", line, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("## Apps are separate from Couchbox (0.6.47)", Repo("README.md"));
    }

    [Fact]
    public void The_image_makes_the_app_folders_and_the_build_puts_no_pieces_in_the_image()
    {
        var tmpfiles = Repo("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        Assert.Contains("d /var/lib/couchbox/app-pkgs 0755 root root -", tmpfiles);
        Assert.Contains("d /var/lib/couchbox/app-state 0755 couch couch -", tmpfiles);
        var build = Repo("build.sh");
        // 0.6.54: the image carries no app copies; the pieces are only built as Store downloads ("./build.sh apps").
        Assert.DoesNotContain("stage_apps", build);
        Assert.DoesNotContain("build-apps.py stage", build);
        Assert.Contains("drop_app_copies", build);
        Assert.Contains("scripts/build-apps.py package", build);
        Assert.Contains("apps)", build);
    }

    [Fact]
    public void The_public_files_name_no_hosts_addresses_or_keys()
    {
        foreach (var file in new[] { "whats-new/0.6.47.md", "scripts/build-apps.py", "tests/Couchbox.Tests/AppSplitTests.cs" })
        {
            var text = Repo(file);
            Assert.DoesNotMatch(@"\b\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}\b", text.Replace("0.6.47", string.Empty).Replace("0.6.46", string.Empty).Replace("0.6.48", string.Empty));
            Assert.DoesNotContain("BEGIN PRIVATE KEY", text);
            Assert.DoesNotContain("BEGIN EC PRIVATE KEY", text);
            Assert.DoesNotContain("tailscale.net", text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
