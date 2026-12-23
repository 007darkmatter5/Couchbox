using System.Diagnostics;
using System.Text.RegularExpressions;
using Xunit;

namespace Couchbox.Tests;

/// <summary>0.6.44: the system pointer is made invisible at the source, the units and files of the sound picker are in the image, the release note.</summary>
public class PointerAndSoundReleaseTests
{
    private static string RepoFile(string relative) => Path.Combine(CollectorHarness.RepoRoot(), relative);

    [Fact]
    public void The_release_note_has_only_what_changed_in_short_lines()
    {
        var lines = File.ReadAllLines(RepoFile("whats-new/0.6.44.md")).Where(l => l.Trim().Length > 0).ToList();
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l =>
        {
            Assert.StartsWith("- ", l);
            Assert.True(l.Length <= 200, l);
            Assert.DoesNotContain("nothing else", l, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void The_pointer_theme_is_made_by_the_image_build_and_the_kiosk_and_its_unit_use_it()
    {
        var post = File.ReadAllText(RepoFile("image/mkosi.postinst.chroot"));
        Assert.Contains("/usr/share/icons/couchbox-blank", post);
        Assert.Contains("Inherits=couchbox-blank", post);
        Assert.Contains("/usr/share/icons/Adwaita/cursors/*", post);
        Assert.Contains("export XCURSOR_THEME=couchbox-blank", File.ReadAllText(RepoFile("image/mkosi.extra/usr/lib/couchbox/kiosk")));
        Assert.Contains("Environment=XCURSOR_THEME=couchbox-blank", File.ReadAllText(RepoFile("image/mkosi.extra/etc/systemd/system/couchbox-kiosk.service")));
        Assert.Matches(new Regex(@"^\*,\s*\*::before,\s*\*::after \{\s*cursor: none !important;", RegexOptions.Multiline), File.ReadAllText(RepoFile("src/Couchbox.Launcher/wwwroot/app.css")));
    }

    [Fact]
    public void The_blank_pointer_file_is_a_valid_one_pixel_transparent_xcursor()
    {
        var line = File.ReadAllLines(RepoFile("image/mkosi.postinst.chroot")).First(l => l.StartsWith("printf '\\130\\143\\165\\162", StringComparison.Ordinal));
        var dir = Directory.CreateTempSubdirectory("couchbox-blank-");
        try
        {
            var target = Path.Combine(dir.FullName, "blank");
            var script = line.Replace("\"$blank/cursors/blank\"", "\"" + target + "\"");
            using var p = Process.Start(new ProcessStartInfo("/bin/bash", ["-c", script]) { UseShellExecute = false })!;
            p.WaitForExit();
            var b = File.ReadAllBytes(target);
            Assert.Equal(68, b.Length);
            Assert.Equal("Xcur", System.Text.Encoding.ASCII.GetString(b, 0, 4));
            uint U(int at) => BitConverter.ToUInt32(b, at);
            Assert.Equal(16u, U(4));       // header size
            Assert.Equal(1u, U(12));       // one table entry
            Assert.Equal(0xfffd0002u, U(16)); // an image
            Assert.Equal(28u, U(24));      // where it is
            Assert.Equal(36u, U(28));      // chunk header size
            Assert.Equal(1u, U(44));       // width
            Assert.Equal(1u, U(48));       // height
            Assert.Equal(0u, U(64));       // the one pixel: alpha 0
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void The_sound_choice_path_unit_the_folder_and_the_enable_lines_are_in_the_image()
    {
        var unit = File.ReadAllText(RepoFile("image/mkosi.extra/etc/systemd/system/couchbox-sound-choice.path"));
        Assert.Contains("PathChanged=/var/lib/couchbox/sound/choice", unit);
        Assert.Contains("Unit=couchbox-sound-pick.service", unit);
        Assert.Contains("d /var/lib/couchbox/sound 0700 couch couch -", File.ReadAllText(RepoFile("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf")));
        Assert.Contains("couchbox-sound-choice.path", File.ReadAllText(RepoFile("image/mkosi.postinst.chroot")));
        Assert.Contains("enable couchbox-sound-choice.path", File.ReadAllText(RepoFile("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset")));
        // Plain ALSA still on the shared list and the Pi images (0.6.65: only the PC image has PipeWire, for Steam, on top of the shared ALSA dmix).
        var conf = File.ReadAllText(RepoFile("image/mkosi.conf")) + File.ReadAllText(RepoFile("image/mkosi.conf.d/10-pi.conf"));
        Assert.DoesNotContain("pipewire", conf, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pulseaudio", File.ReadAllText(RepoFile("image/mkosi.conf.d/10-pc.conf")) + conf, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Apps_in_a_flatpak_sandbox_are_pointed_at_the_blank_pointer_theme()
    {
        Assert.Equal(["--env=XCURSOR_THEME=couchbox-blank", "--env=XCURSOR_PATH=/run/host/share/icons"], Couchbox.Launcher.Apps.GameEnvironment.PointerArgs);
        var apps = new Couchbox.Launcher.Apps.AppsPaths { AppsDir = "/tmp/x-apps" };
        Assert.Contains("args.AddRange(GameEnvironment.PointerArgs);", File.ReadAllText(RepoFile("src/Couchbox.Apps.RetroGames/Engine/RetroArchLaunch.cs")));
        Assert.Subset(Couchbox.Launcher.Apps.PlexApp.FlatpakArgs(false, apps).ToHashSet(), Couchbox.Launcher.Apps.GameEnvironment.PointerArgs.ToHashSet());
    }
}

public class SoundHotplugRuleTests
{
    [Fact]
    public void A_removed_sound_card_starts_the_pick_directly_because_systemd_ignores_wants_on_remove()
    {
        var rules = File.ReadAllLines(Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/udev/rules.d/61-couchbox-sound.rules")).Where(l => !l.StartsWith('#')).ToList();
        Assert.Contains(rules, l => l.Contains("ACTION==\"add|change\"") && l.Contains("SYSTEMD_WANTS"));
        Assert.DoesNotContain(rules, l => l.Contains("remove") && l.Contains("SYSTEMD_WANTS"));
        Assert.Contains(rules, l => l.Contains("ACTION==\"remove\"") && l.Contains("RUN+=\"/usr/bin/systemctl --no-block start couchbox-sound-pick.service\""));
    }
}
