using Couchbox.Launcher.Share;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The image files for the Store and Games (0.6.0): packages, units, directories, and what must not be copied.</summary>
public class StoreImageTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private static string Code(string text) =>
        string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));

    private const string Units = "image/mkosi.extra/etc/systemd/system/";

    [Fact]
    public void The_image_installs_flatpak_and_bsdtar_for_every_platform_and_names_the_version()
    {
        var conf = Read("image/mkosi.conf");
        Assert.Contains("        flatpak\n", conf);
        Assert.Contains("        libarchive-tools\n", conf);
        Assert.Contains("ImageVersion=0.6.13", conf);
        Assert.DoesNotContain("flatpak", Read("image/mkosi.conf.d/10-pc.conf"));
        Assert.DoesNotContain("flatpak", Read("image/mkosi.conf.d/10-pi.conf"));
    }

    [Fact]
    public void The_flatpak_installation_is_on_the_data_partition()
    {
        var conf = Read("image/mkosi.extra/etc/flatpak/installations.d/couchbox.conf");
        Assert.Contains("[Installation \"couchbox\"]", conf);
        Assert.Contains("Path=/var/lib/couchbox/apps/flatpak", conf);
        Assert.Contains("DisplayName=Couchbox", conf);
        Assert.Contains("StorageType=harddisk", conf);
    }

    [Fact]
    public void The_flathub_repo_file_is_the_one_that_was_provided()
    {
        var repo = Read("image/mkosi.extra/usr/lib/couchbox/store/flathub.flatpakrepo");
        Assert.Contains("[Flatpak Repo]", repo);
        Assert.Contains("https://dl.flathub.org/repo/", repo);
        Assert.Contains("GPGKey=", repo);
    }

    [Fact]
    public void The_helper_socket_and_service_follow_the_mountd_pattern()
    {
        var socket = Read(Units + "couchbox-appsd.socket");
        Assert.Contains("ListenStream=/run/couchbox-apps/apps.sock", socket);
        Assert.Contains("SocketUser=root", socket);
        Assert.Contains("SocketGroup=couch", socket);
        Assert.Contains("SocketMode=0660", socket);
        Assert.Contains("WantedBy=sockets.target", socket);
        var service = Read(Units + "couchbox-appsd.service");
        Assert.Contains("ExecStart=/usr/lib/couchbox/launcher/Couchbox.Launcher --appsd serve", service);
        Assert.Contains("Requires=couchbox-appsd.socket", service);
        Assert.Contains("NoNewPrivileges=yes", service);
    }

    [Fact]
    public void Nothing_new_is_ordered_on_the_network_or_wanted_before_the_kiosk()
    {
        foreach (var name in new[] { "couchbox-appsd.socket", "couchbox-appsd.service" })
        {
            var code = Code(Read(Units + name));
            foreach (var bad in new[] { "network-online", "network.target", "remote-fs", "local-fs", "Before=", "multi-user.target", "couchbox-kiosk", "couchbox-launcher" })
            {
                Assert.DoesNotContain(bad, code);
            }
        }

        // The service has no [Install]: only the socket is enabled, and the service starts when the Store first asks.
        Assert.DoesNotContain("[Install]", Read(Units + "couchbox-appsd.service"));
        var preset = Read("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        Assert.Contains("enable couchbox-appsd.socket", preset);
        Assert.DoesNotContain("enable couchbox-appsd.service", preset);
        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl enable couchbox-appsd.socket", postinst);
        Assert.DoesNotContain("enable couchbox-appsd.service", postinst);
        Assert.Contains("for tool in flatpak bsdtar", postinst);
        // The existing units are unchanged in what they wait for.
        Assert.DoesNotContain("appsd", Read(Units + "couchbox-kiosk.service"));
        Assert.DoesNotContain("appsd", Read(Units + "couchbox-launcher.service"));
    }

    [Fact]
    public void The_launcher_service_gets_no_new_privileges_and_no_new_groups()
    {
        var before = Read(Units + "couchbox-launcher.service");
        Assert.DoesNotContain("NoNewPrivileges=no", before);
        // 0.6.8: the one exception, so the couch user can open port 80 for Web settings.
        Assert.DoesNotContain("AmbientCapabilities", before.Replace("AmbientCapabilities=CAP_NET_BIND_SERVICE", ""));
        Assert.DoesNotContain("CapabilityBoundingSet", before);
    }

    [Fact]
    public void Tmpfiles_make_the_apps_and_games_folders_and_the_helpers_run_folder()
    {
        var tmpfiles = Read("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        Assert.Contains("d /var/lib/couchbox/apps 0755 root root -", tmpfiles);
        Assert.Contains("d /var/lib/couchbox/games 0755 root root -", tmpfiles);
        Assert.Contains("d /run/couchbox-apps 0755 root root -", tmpfiles);
    }

    [Fact]
    public void Install_to_this_pc_does_not_carry_apps_games_or_their_saves()
    {
        var script = Read("image/mkosi.extra/usr/lib/couchbox/install-disk");
        Assert.Contains("for dir in keys share pin chromium network mounts; do", script);
        var code = Code(script);
        Assert.DoesNotContain("apps", code);
        Assert.DoesNotContain("flatpak", code);
        Assert.DoesNotContain("games", code);
        Assert.DoesNotContain("installed.json", code);
        // The carry list is the one loop, and it is the same as before.
        var loop = code.Split('\n').Single(l => l.StartsWith("for dir in ", StringComparison.Ordinal));
        Assert.Equal(["keys", "share", "pin", "chromium", "network", "mounts"], loop.Replace("for dir in ", "").Replace("; do", "").Split(' '));
    }

    [Fact]
    public void The_reports_and_crash_excerpts_hide_lines_about_games()
    {
        foreach (var path in new[] { "image/mkosi.extra/usr/lib/couchbox/couchbox-bootlog", "image/mkosi.extra/usr/lib/couchbox/couchbox-diag" })
        {
            var script = Read(path);
            Assert.Contains("couchbox\\/(games|apps)", script);
            Assert.Contains("retroarch|libretro", script);
        }

        foreach (var line in new[]
        {
            "[INFO] Loading content file: /var/lib/couchbox/shares/games/Mario.sfc",
            "RetroArch 1.22.2 started",
            "loading /var/lib/couchbox/apps/games/cores/snes9x_libretro.so",
            "opened Zelda.nes",
            "opened Mario.SMC for reading",
        })
        {
            Assert.Equal("a\n" + ExcerptStripper.Hidden + "\nb", ExcerptStripper.Strip("a\n" + line + "\nb"));
        }

        // Ordinary journal lines still pass.
        Assert.Equal("a\ncouchbox-games: a game started\nb", ExcerptStripper.Strip("a\ncouchbox-games: a game started\nb"));
    }

    [Fact]
    public void The_games_code_is_not_named_in_any_report_collector()
    {
        foreach (var script in new[]
        {
            Read("image/mkosi.extra/usr/lib/couchbox/couchbox-diag"),
            Read("image/mkosi.extra/usr/lib/couchbox/couchbox-bootlog"),
            Read("image/mkosi.extra/usr/lib/couchbox/couchbox-debug-upload"),
        })
        {
            var code = Code(script);
            Assert.DoesNotContain("/var/lib/couchbox/apps", code.Replace("games|apps", string.Empty));
            Assert.DoesNotContain("/var/lib/couchbox/games", code);
            Assert.DoesNotContain("installed.json", code);
        }
    }

    [Fact]
    public void The_game_process_output_is_thrown_away_not_sent_to_the_journal()
    {
        var source = Read("src/Couchbox.Launcher/Apps/GamePlayer.cs");
        Assert.Contains("RedirectStandardOutput = true", source);
        Assert.Contains("RedirectStandardError = true", source);
    }

    [Fact]
    public void The_readme_has_a_store_and_games_section_in_plain_words()
    {
        var readme = Read("README.md");
        Assert.Contains("## Store and Games (0.6.0)", readme);
        Assert.Contains("/var/lib/couchbox/games", readme);
        Assert.Contains("Add a Games folder", readme);
    }
}
