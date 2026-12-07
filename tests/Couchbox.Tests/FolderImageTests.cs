using Couchbox.Launcher.Share;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The image files for Network folders: units, directories, packages, install-disk, and what reports may read.</summary>
public class FolderImageTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    private const string Units = "image/mkosi.extra/etc/systemd/system/";

    [Fact]
    public void The_apply_service_waits_only_for_the_data_partition_and_never_for_the_network()
    {
        var unit = Read(Units + "couchbox-mounts-apply.service");
        Assert.Contains("Requires=var-lib-couchbox.mount", unit);
        Assert.Contains("After=var-lib-couchbox.mount couchbox-kiosk.service", unit);
        Assert.Contains("TimeoutStartSec=120", unit);
        Assert.Contains("Type=oneshot", unit);
        Assert.Contains("ExecStart=/usr/lib/couchbox/launcher/Couchbox.Launcher --mountd apply", unit);
        Assert.Contains("WantedBy=multi-user.target", unit);
        var lines = unit.Split('\n').Where(l => !l.TrimStart().StartsWith('#')).ToList();
        foreach (var bad in new[] { "network-online", "remote-fs", "local-fs", "network.target" })
        {
            Assert.DoesNotContain(lines, l => l.Contains(bad));
        }
    }

    [Fact]
    public void Folder_mounts_come_only_from_the_generated_units_and_no_shipped_mount_unit_waits_for_the_network()
    {
        var dir = Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/etc/systemd/system");
        var files = Directory.GetFiles(dir, "couchbox-mount*");
        Assert.NotEmpty(files);
        // No shipped .mount/.automount for folders: those are written at runtime by FolderUnits.
        Assert.DoesNotContain(Directory.GetFiles(dir), f => f.EndsWith(".mount") && Path.GetFileName(f).StartsWith("couchbox-") || f.EndsWith(".automount"));
        foreach (var file in files)
        {
            var lines = File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith('#'));
            foreach (var bad in new[] { "network-online", "wait-online" })
            {
                Assert.DoesNotContain(lines, l => l.Contains(bad));
            }
        }
    }

    [Fact]
    public void The_helper_service_and_socket_follow_the_netd_pattern()
    {
        var socket = Read(Units + "couchbox-mountd.socket");
        Assert.Contains("ListenStream=/run/couchbox-mounts/mounts.sock", socket);
        Assert.Contains("SocketUser=root", socket);
        Assert.Contains("SocketGroup=couch", socket);
        Assert.Contains("SocketMode=0660", socket);
        var service = Read(Units + "couchbox-mountd.service");
        Assert.Contains("ExecStart=/usr/lib/couchbox/launcher/Couchbox.Launcher --mountd serve", service);
        Assert.Contains("NoNewPrivileges=yes", service);
        Assert.Contains("Requires=couchbox-mountd.socket", service);
        Assert.DoesNotContain("network-online", string.Join('\n', service.Split('\n').Where(l => !l.StartsWith('#'))));
    }

    [Fact]
    public void Directories_groups_packages_and_units_are_set_up_in_the_image()
    {
        var tmpfiles = Read("image/mkosi.extra/etc/tmpfiles.d/couchbox.conf");
        Assert.Contains("d /var/lib/couchbox/mounts 0700 root root -", tmpfiles);
        Assert.Contains("d /var/lib/couchbox/mounts/creds 0700 root root -", tmpfiles);
        Assert.Contains("d /var/lib/couchbox/shares 0755 root root -", tmpfiles);
        Assert.Contains("g couchshare 989", Read("image/mkosi.extra/etc/sysusers.d/couchbox.conf"));
        Assert.Contains("m couch couchshare", Read("image/mkosi.extra/etc/sysusers.d/couchbox.conf"));

        // The base package list covers pc, pi4 and pi5 (the per-platform files only add to it).
        var conf = Read("image/mkosi.conf");
        Assert.Contains("        cifs-utils\n", conf);
        Assert.Contains("        nfs-common\n", conf);
        Assert.Contains("ImageVersion=0.6.13", conf);

        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.Contains("systemctl enable couchbox-mounts-apply.service couchbox-mountd.socket couchbox-mountd.service", postinst);
        Assert.Contains("systemctl mask rpcbind.service rpcbind.socket", postinst);
        Assert.Contains("nfs-client.target", postinst);
        var preset = Read("image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset");
        Assert.Contains("enable couchbox-mounts-apply.service", preset);
        Assert.Contains("enable couchbox-mountd.socket", preset);
        Assert.Contains("enable couchbox-mountd.service", preset);
    }

    [Fact]
    public void Install_to_this_pc_carries_the_folder_list_and_never_touches_the_live_mount_points()
    {
        var script = Read("image/mkosi.extra/usr/lib/couchbox/install-disk");
        Assert.Contains("for dir in keys share pin chromium network mounts; do", script);
        Assert.Contains("cp -a \"/var/lib/couchbox/$dir\" \"$DATA/\"", script);

        // "shares" only ever appears in comments: no copy, du, find or ls goes near it.
        var code = script.Split('\n').Where(l => !l.TrimStart().StartsWith('#'));
        Assert.DoesNotContain(code, l => l.Contains("shares"));
        // And the copy loop is the only place the data directory is walked.
        Assert.DoesNotContain(code, l => l.Contains("du ") && l.Contains("/var/lib/couchbox"));
        Assert.DoesNotContain(code, l => l.Contains("find /var/lib/couchbox"));
        Assert.DoesNotContain(code, l => l.Contains("cp -a /var/lib/couchbox "));
        Assert.DoesNotContain(code, l => l.Contains("rsync"));
    }

    [Fact]
    public void The_reports_never_read_the_folder_list_the_status_file_or_the_mount_points()
    {
        foreach (var script in new[]
        {
            Read("image/mkosi.extra/usr/lib/couchbox/couchbox-diag"),
            Read("image/mkosi.extra/usr/lib/couchbox/couchbox-bootlog"),
            Read("image/mkosi.extra/usr/lib/couchbox/couchbox-debug-upload"),
        })
        {
            var code = string.Join('\n', script.Split('\n').Where(l => !l.TrimStart().StartsWith('#')));
            Assert.DoesNotContain("/var/lib/couchbox/mounts", code);
            Assert.DoesNotContain("/run/couchbox-mounts", code);
            Assert.DoesNotContain("/var/lib/couchbox/shares", code);
            Assert.DoesNotContain("mounts.json", code);
            Assert.DoesNotContain(".cred", code);
        }

        // The launcher's own report code (Status page, opt-in report, crash items) never names them either.
        var root = Path.Combine(CollectorHarness.RepoRoot(), "src/Couchbox.Launcher");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Diagnostics"), "*.cs")
                     .Concat(Directory.EnumerateFiles(Path.Combine(root, "Share"), "*.cs")))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("couchbox/mounts", text);
            Assert.DoesNotContain("couchbox-mounts", text);
            Assert.DoesNotContain("couchbox/shares", text);
            Assert.DoesNotContain("FolderPaths", text);
        }
    }

    [Theory]
    [InlineData("mount error: credentials=/var/lib/couchbox/mounts/creds/office.cred")]
    [InlineData("password=hunter2")]
    [InlineData("username=mark")]
    [InlineData("Mounting var-lib-couchbox-shares-unas\\x2dmovies.mount")]
    [InlineData("CIFS: VFS: \\\\nas.example\\Docs Send error")]
    [InlineData("mount.nfs: mounting nas:/var/nfs/shared/Movies failed")]
    public void Crash_excerpts_hide_lines_that_name_folders_servers_or_credentials(string line)
    {
        var cleaned = ExcerptStripper.Strip("before\n" + line + "\nafter");
        Assert.Equal("before\n" + ExcerptStripper.Hidden + "\nafter", cleaned);
    }

    [Fact]
    public void The_boot_log_and_report_scrubbers_hide_the_same_lines()
    {
        foreach (var path in new[]
        {
            "image/mkosi.extra/usr/lib/couchbox/couchbox-bootlog",
            "image/mkosi.extra/usr/lib/couchbox/couchbox-diag",
        })
        {
            var script = Read(path);
            foreach (var needle in new[] { "credentials=", "username=", "cifs", "nfs", "(shares|mounts)" })
            {
                Assert.Contains(needle, script);
            }
        }
    }
}
