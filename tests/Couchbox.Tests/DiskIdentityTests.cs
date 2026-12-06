using System.Diagnostics;
using Xunit;

namespace Couchbox.Tests;

/// <summary>
/// Boot and mount identity: a disk never picks its root, /boot or data partition by label or partition
/// name, because after "Install to this PC" the stick and the internal disk share all of them. Runs the real
/// slot helper and couchbox-disk-generator against a fake sysfs, with COUCHBOX_* overrides.
/// </summary>
public sealed class DiskFixture : IDisposable
{
    public const string UuidA = "11111111-2222-4333-8444-000000000002";
    public const string UuidB = "11111111-2222-4333-8444-000000000003";

    readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-disk-");
    public string Root => _dir.FullName;
    public string Boot => Path.Combine(Root, "boot");
    public string Entries => Path.Combine(Boot, "loader/entries");
    public string Sysfs => Path.Combine(Root, "sys");
    public static string Slot => Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/couchbox/slot");
    public static string Generator => Path.Combine(CollectorHarness.RepoRoot(), "image/mkosi.extra/usr/lib/systemd/system-generators/couchbox-disk-generator");

    /// <summary>Makes disk (e.g. nvme0n1) with partitions name1..name4 and the dev/block links; returns the sysfs dir of the partition holding /.</summary>
    public string Disk(string disk, string sep, int rootPartition, string major = "259", int[]? missing = null)
    {
        var diskDir = Path.Combine(Sysfs, "devices", disk);
        Directory.CreateDirectory(Path.Combine(Sysfs, "dev/block"));
        Directory.CreateDirectory(Path.Combine(Sysfs, "class/block"));
        for (var n = 1; n <= 4; n++)
        {
            if (missing is not null && missing.Contains(n))
            {
                continue;
            }

            var part = Path.Combine(diskDir, disk + sep + n);
            Directory.CreateDirectory(part);
            File.WriteAllText(Path.Combine(part, "partition"), n + "\n");
            File.CreateSymbolicLink(Path.Combine(Sysfs, "dev/block", $"{major}:{n}"), part);
        }

        File.CreateSymbolicLink(Path.Combine(Sysfs, "class/block", disk), diskDir);
        return Path.Combine(diskDir, disk + sep + rootPartition);
    }

    public string Tool(string name, string body)
    {
        var path = Path.Combine(Root, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body + "\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>A PARTUUID lookup that answers by the partition number at the end of the device name.</summary>
    public string UuidCmd() => Tool("partuuid", """
        case "${1##*[!0-9]}" in
          2) echo 11111111-2222-4333-8444-000000000002 ;;
          3) echo 11111111-2222-4333-8444-000000000003 ;;
        esac
        """);

    public (int Exit, string Output) Bash(string script, string file, Dictionary<string, string> env, params string[] args)
    {
        var info = new ProcessStartInfo("/bin/bash")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add(script);
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        if (file.Length > 0)
        {
            info.Environment["COUCHBOX_CMDLINE"] = file;
        }

        foreach (var (key, value) in env)
        {
            info.Environment[key] = value;
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(true);
            throw new TimeoutException("the script did not finish");
        }

        return (process.ExitCode, stdout.Result + stderr.Result);
    }

    public string Cmdline(string text)
    {
        var path = Path.Combine(Root, "cmdline");
        File.WriteAllText(path, text + "\n");
        return path;
    }

    public void Dispose()
    {
        try
        {
            _dir.Delete(true);
        }
        catch (IOException)
        {
        }
    }
}

public class SlotIdentityTests
{
    static Dictionary<string, string> PcEnv(DiskFixture d, string rootSys) => new()
    {
        ["COUCHBOX_TARGET"] = "pc",
        ["COUCHBOX_BOOT_DIR"] = d.Boot,
        ["COUCHBOX_ROOT_SYSFS"] = rootSys,
        ["COUCHBOX_SYS_BLOCK"] = Path.Combine(d.Sysfs, "class/block"),
        ["COUCHBOX_PARTUUID_CMD"] = d.UuidCmd(),
    };

    [Fact]
    public void Current_reads_a_gpt_partuuid_from_the_mounted_root_not_the_text()
    {
        using var d = new DiskFixture();
        // The UUID ends in "02" and "03" on purpose: only the Pi's <id>-02 form may be read from the text.
        var b = d.Disk("sda", "", 3);
        var line = $"root=PARTUUID={DiskFixture.UuidA} rw quiet";
        var (exit, output) = d.Bash(DiskFixture.Slot, d.Cmdline(line), PcEnv(d, b), "current");
        Assert.Equal(0, exit);
        Assert.Equal("b", output.Trim());
    }

    [Fact]
    public void Current_still_reads_the_pi_disk_id_and_the_old_partlabel()
    {
        using var d = new DiskFixture();
        var env = new Dictionary<string, string> { ["COUCHBOX_TARGET"] = "pi4" };
        Assert.Equal("b", d.Bash(DiskFixture.Slot, d.Cmdline("console=tty0 root=PARTUUID=0a1b2c3d-03 rw"), env, "current").Output.Trim());
        Assert.Equal("a", d.Bash(DiskFixture.Slot, d.Cmdline("root=PARTUUID=0a1b2c3d-02"), env, "current").Output.Trim());
        Assert.Equal("a", d.Bash(DiskFixture.Slot, d.Cmdline("root=PARTLABEL=root-a rw"), env, "current").Output.Trim());
    }

    [Fact]
    public void Activate_writes_the_partuuid_of_the_slot_on_the_running_disk()
    {
        using var d = new DiskFixture();
        var a = d.Disk("nvme0n1", "p", 2);
        var root = Path.Combine(d.Root, "newroot");
        Directory.CreateDirectory(Path.Combine(root, "usr/lib/couchbox/boot/pc"));
        // An older template: generic, by name.
        File.WriteAllText(Path.Combine(root, "usr/lib/couchbox/boot/pc/entry.conf.in"),
            "title Couchbox\nsort-key couchbox\nversion @VERSION@\nlinux /@SLOT@/vmlinuz\ninitrd /@SLOT@/initrd.img\n" +
            "options root=PARTLABEL=root-@SLOT@ rootfstype=ext4 rootwait rw\n");
        File.WriteAllText(Path.Combine(d.Root, "k"), "k");
        File.WriteAllText(Path.Combine(d.Root, "i"), "i");
        // The running root is slot B here, so slot A is the target.
        var running = Path.Combine(Path.GetDirectoryName(a)!, "nvme0n1p3");
        var script = $"source '{DiskFixture.Slot}'; activate_pc a 0.4.3 '{d.Root}/k' '{d.Root}/i' '{root}'";
        var (exit, output) = d.Bash("-c", "", PcEnv(d, running), script);
        Assert.True(exit == 0, output);
        var entry = File.ReadAllText(Path.Combine(d.Entries, "couchbox-a+3.conf"));
        Assert.Contains($"root=PARTUUID={DiskFixture.UuidA} rootfstype=ext4", entry);
        Assert.DoesNotContain("PARTLABEL", entry);
        Assert.Contains("linux /a/vmlinuz", entry);
    }

    [Fact]
    public void Activate_dies_without_a_partuuid_and_writes_no_entry()
    {
        using var d = new DiskFixture();
        var a = d.Disk("sda", "", 3);
        var root = Path.Combine(d.Root, "newroot");
        Directory.CreateDirectory(Path.Combine(root, "usr/lib/couchbox/boot/pc"));
        File.WriteAllText(Path.Combine(root, "usr/lib/couchbox/boot/pc/entry.conf.in"), "options root=PARTLABEL=root-@SLOT@\n");
        File.WriteAllText(Path.Combine(d.Root, "k"), "k");
        var env = PcEnv(d, a);
        env["COUCHBOX_PARTUUID_CMD"] = d.Tool("nothing", "exit 0");
        var script = $"source '{DiskFixture.Slot}'; activate_pc a 0.4.3 '{d.Root}/k' '{d.Root}/k' '{root}'";
        var (exit, output) = d.Bash("-c", "", env, script);
        Assert.NotEqual(0, exit);
        Assert.Contains("PARTUUID", output);
        Assert.False(Directory.Exists(d.Entries) && Directory.GetFiles(d.Entries).Length > 0);
    }

    [Fact]
    public void Fix_entries_rewrites_partlabel_entries_and_keeps_the_boot_counter_name()
    {
        using var d = new DiskFixture();
        var a = d.Disk("sda", "", 2);
        Directory.CreateDirectory(d.Entries);
        var a2 = Path.Combine(d.Entries, "couchbox-a+2-1.conf");
        var b = Path.Combine(d.Entries, "couchbox-b.conf");
        var other = Path.Combine(d.Entries, "windows.conf");
        File.WriteAllText(a2, "title Couchbox\nversion 0.4.2\noptions root=PARTLABEL=root-a rw quiet\n");
        File.WriteAllText(b, "title Couchbox\noptions rw root=PARTLABEL=root-b\n");
        File.WriteAllText(other, "options root=PARTLABEL=root-a\n");
        var (exit, output) = d.Bash(DiskFixture.Slot, "", PcEnv(d, a), "fix-entries");
        Assert.True(exit == 0, output);
        Assert.Contains($"options root=PARTUUID={DiskFixture.UuidA} rw quiet", File.ReadAllText(a2));
        Assert.Contains($"rw root=PARTUUID={DiskFixture.UuidB}", File.ReadAllText(b));
        Assert.Contains("PARTLABEL", File.ReadAllText(other));
        Assert.Empty(Directory.GetFiles(d.Entries, "*.tmp"));

        // A second run changes nothing.
        var before = File.ReadAllText(a2);
        Assert.Equal(0, d.Bash(DiskFixture.Slot, "", PcEnv(d, a), "fix-entries").Exit);
        Assert.Equal(before, File.ReadAllText(a2));
    }

    [Fact]
    public void Fix_entries_never_fails_and_leaves_an_entry_alone_when_the_uuid_is_unknown()
    {
        using var d = new DiskFixture();
        var a = d.Disk("sda", "", 2);
        Directory.CreateDirectory(d.Entries);
        var entry = Path.Combine(d.Entries, "couchbox-a.conf");
        File.WriteAllText(entry, "options root=PARTLABEL=root-a\n");
        var env = PcEnv(d, a);
        env["COUCHBOX_PARTUUID_CMD"] = d.Tool("nothing", "exit 1");
        Assert.Equal(0, d.Bash(DiskFixture.Slot, "", env, "fix-entries").Exit);
        Assert.Equal("options root=PARTLABEL=root-a\n", File.ReadAllText(entry));

        // On a Pi it does nothing at all.
        env["COUCHBOX_TARGET"] = "pi4";
        Assert.Equal(0, d.Bash(DiskFixture.Slot, "", env, "fix-entries").Exit);
    }
}

public class DiskGeneratorTests
{
    static (int Exit, string Output, string Out, string Run, string Kmsg) Generate(DiskFixture d, string target, string rootDev)
    {
        var output = Path.Combine(d.Root, "gen");
        var run = Path.Combine(d.Root, "run");
        var kmsg = Path.Combine(d.Root, "kmsg");
        Directory.CreateDirectory(output);
        var (exit, text) = d.Bash(DiskFixture.Generator, "", new()
        {
            ["COUCHBOX_SYSFS"] = d.Sysfs,
            ["COUCHBOX_ROOT_DEV"] = rootDev,
            ["COUCHBOX_TARGET"] = target,
            ["COUCHBOX_RUN_DIR"] = run,
            ["COUCHBOX_KMSG"] = kmsg,
        }, output);
        return (exit, text, output, run, File.Exists(kmsg) ? File.ReadAllText(kmsg) : "");
    }

    [Theory]
    [InlineData("nvme0n1", "p", "dev-nvme0n1p4")]
    [InlineData("sda", "", "dev-sda4")]
    public void A_pc_mounts_partitions_1_and_4_of_the_disk_that_holds_root(string disk, string sep, string unit)
    {
        using var d = new DiskFixture();
        d.Disk(disk, sep, 2);
        var (exit, text, gen, run, kmsg) = Generate(d, "pc", "259:2");
        Assert.True(exit == 0, text);
        var boot = File.ReadAllText(Path.Combine(gen, "boot.mount"));
        Assert.Contains($"What=/dev/{disk}{sep}1", boot);
        Assert.Contains("Where=/boot\n", boot);
        Assert.Contains("Type=vfat", boot);
        Assert.Contains("Options=umask=0077,nofail", boot);
        var data = File.ReadAllText(Path.Combine(gen, "var-lib-couchbox.mount"));
        Assert.Contains($"What=/dev/{disk}{sep}4", data);
        Assert.Contains("Where=/var/lib/couchbox", data);
        Assert.Contains("Type=ext4", data);
        Assert.Contains($"Requires=systemd-fsck@{unit}.service", data);
        Assert.Contains("Before=local-fs.target", data);
        Assert.DoesNotContain("by-label", data + boot);
        Assert.True(File.Exists(Path.Combine(gen, "local-fs.target.wants/boot.mount")));
        Assert.True(File.Exists(Path.Combine(gen, "local-fs.target.wants/var-lib-couchbox.mount")));
        Assert.Contains("JobRunningTimeoutSec=30s", File.ReadAllText(Path.Combine(gen, unit + ".device.d/50-couchbox.conf")));

        var dropIn = File.ReadAllText(Path.Combine(gen, "couchbox-grow-root.service.d/50-disk.conf"));
        Assert.Contains($"Wants={unit}.device", dropIn);
        Assert.Contains($"Before=systemd-fsck@{unit}.service var-lib-couchbox.mount", dropIn);

        var env = File.ReadAllText(Path.Combine(run, "disk.env"));
        Assert.Contains($"BOOT_DEV=/dev/{disk}{sep}1\n", env);
        Assert.Contains($"DATA_DEV=/dev/{disk}{sep}4\n", env);
        Assert.Equal($"couchbox-disk: data=/dev/{disk}{sep}4 boot=/dev/{disk}{sep}1 (siblings of /)\n", kmsg);
    }

    [Fact]
    public void A_pi_mounts_the_sd_cards_boot_firmware_and_data_partitions()
    {
        using var d = new DiskFixture();
        d.Disk("mmcblk0", "p", 2, "179");
        var (exit, text, gen, run, _) = Generate(d, "pi5", "179:2");
        Assert.True(exit == 0, text);
        var boot = File.ReadAllText(Path.Combine(gen, "boot-firmware.mount"));
        Assert.Contains("What=/dev/mmcblk0p1", boot);
        Assert.Contains("Where=/boot/firmware", boot);
        Assert.Contains("Options=nofail", boot);
        Assert.False(File.Exists(Path.Combine(gen, "boot.mount")));
        Assert.Contains("What=/dev/mmcblk0p4", File.ReadAllText(Path.Combine(gen, "var-lib-couchbox.mount")));
        Assert.Contains("DATA_DEV=/dev/mmcblk0p4", File.ReadAllText(Path.Combine(run, "disk.env")));
    }

    [Theory]
    [InlineData("0:0", "pc", "ESP")]       // the root's disk cannot be found
    [InlineData("259:2", "pi4", "BOOT")]   // partition 4 is missing
    public void A_strange_boot_falls_back_to_the_labels(string rootDev, string target, string bootLabel)
    {
        using var d = new DiskFixture();
        d.Disk("nvme0n1", "p", 2, missing: new[] { 4 });
        var (exit, text, gen, run, kmsg) = Generate(d, target, rootDev);
        Assert.True(exit == 0, text);
        var data = File.ReadAllText(Path.Combine(gen, "var-lib-couchbox.mount"));
        Assert.Contains("What=/dev/disk/by-label/couchbox-data", data);
        Assert.Contains($"/dev/disk/by-label/{bootLabel}", File.ReadAllText(Path.Combine(run, "disk.env")));
        Assert.Contains("by label", kmsg);
        Assert.Contains(@"dev-disk-by\x2dlabel-couchbox\x2ddata.device", File.ReadAllText(Path.Combine(gen, "couchbox-grow-root.service.d/50-disk.conf")));
    }

    [Fact]
    public void The_image_has_no_label_mounts_and_enables_the_new_units()
    {
        var root = CollectorHarness.RepoRoot();
        var preset = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/usr/lib/systemd/system-preset/80-couchbox.preset"));
        Assert.Contains("enable couchbox-fix-entries.service", preset);
        var grow = File.ReadAllText(Path.Combine(root, "image/mkosi.extra/etc/systemd/system/couchbox-grow-root.service"));
        Assert.DoesNotContain("by\\x2dlabel", grow);
        var tmpl = File.ReadAllText(Path.Combine(root, "image/mkosi.conf.d/10-pc.conf"));
        Assert.Contains("efibootmgr", tmpl);
        Assert.Contains("dosfstools", tmpl);
    }
}
