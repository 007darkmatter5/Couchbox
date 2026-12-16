using System.Text.RegularExpressions;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.45: the version, the release note, the README text, the image packages and the public-repo hygiene of everything new.</summary>
public class SystemsReleaseTests
{
    private static string Repo(string relative) => File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    [Fact]
    public void The_version_and_the_release_note_are_in_place_and_each_line_is_short_and_says_only_what_changed()
    {
        Assert.Contains("ImageVersion=0.6.46", Repo("image/mkosi.conf"));
        var lines = Repo("whats-new/0.6.45.md").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.All(lines, l =>
        {
            Assert.StartsWith("- ", l);
            Assert.True(l.Length <= 200, l);
            Assert.DoesNotMatch("(?i)nothing else|did not change|didn't change|unchanged|no other", l);
        });
    }

    [Fact]
    public void The_readme_describes_the_Systems_page_the_defaults_for_existing_boxes_and_the_data_file()
    {
        var readme = Repo("README.md");
        Assert.Contains("## Hardware detection and Retro Games, Systems (0.6.45)", readme);
        Assert.Contains("on only if it is tagged Works, otherwise off", readme);
        Assert.Contains("/usr/share/couchbox/systems.json", readme);
        Assert.Contains("COUCHBOX_HW_FIXTURE", readme);
    }

    [Fact]
    public void The_image_carries_the_detection_tools_and_the_state_folder_and_CI_checks_them_on_pc_and_pi()
    {
        var conf = Repo("image/mkosi.conf");
        foreach (var package in new[] { "pciutils", "vulkan-tools", "vkmark", "mesa-vulkan-drivers", "util-linux" })
        {
            Assert.Matches($@"(?m)^\s+{package}\s*$", conf);
        }

        Assert.Contains("d /var/lib/couchbox/hardware 0755 couch couch -", Repo("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf"));
        var ci = Repo(".github/workflows/image.yml");
        Assert.Equal(2, Regex.Matches(ci, "name: Hardware detection check").Count);
        Assert.Contains("out/mkosi-x86-64/rootfs", ci);
    }

    [Fact]
    public void Nothing_new_names_an_address_a_machine_a_person_or_a_serial()
    {
        var root = CollectorHarness.RepoRoot();
        var files = Directory.GetFiles(Path.Combine(root, "tests/Couchbox.Tests/Fixtures/Hardware"), "*", SearchOption.AllDirectories)
            .Concat(
            [
                Path.Combine(root, "image/mkosi.extra/usr/share/couchbox/systems.json"),
                Path.Combine(root, "whats-new/0.6.45.md"),
            ]);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotMatch(@"\b\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}\b(?<!0\.0\.0\.0)", Regex.Replace(text, @"\b(1\.\d\.\d+|25\.0\.7|0\.0\.1|1\.4\.0\.0|1\.3\.305|1\.4\.30[59]|4\.2\.14\.0|7\.1\.7\.0)\b", string.Empty));
            Assert.DoesNotMatch("(?i)\\.ts\\.net|/home/|dxdiag|serial number|machine id|user ?name", text);
            Assert.DoesNotMatch("(?i)nintendo", Regex.Replace(text, "(?i)super nintendo|nintendo_entertainment|nintendo 64|nintendo entertainment", string.Empty));
        }
    }
}
