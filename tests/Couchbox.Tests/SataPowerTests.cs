using System.Diagnostics;
using Xunit;

namespace Couchbox.Tests;

/// <summary>SATA power and restarts (0.6.3): links stay at max_performance, ATA disks are stopped before a warm reboot.</summary>
public class SataPowerTests : IDisposable
{
    private readonly ScriptBox _b = new();
    private static string Quiesce => ScriptBox.Lib("sata-quiesce");

    public void Dispose() => _b.Dispose();

    private void Host(int n, string policy = "med_power_with_dipm") =>
        _b.Put($"sys/class/scsi_host/host{n}/link_power_management_policy", policy);

    private string Policy(int n) => File.ReadAllText(_b.P($"sys/class/scsi_host/host{n}/link_power_management_policy")).Trim();

    /// <summary>A disk under sys/block whose device link points into the given bus path.</summary>
    private void Disk(string name, string busPath, int type = 0, string[]? parts = null, string dev = "8:0")
    {
        var target = _b.P("sys/devices/" + busPath + "/" + name);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "type"), type + "\n");
        var blk = _b.P("sys/block/" + name);
        Directory.CreateDirectory(blk);
        File.CreateSymbolicLink(Path.Combine(blk, "device"), target);
        File.WriteAllText(Path.Combine(blk, "dev"), dev + "\n");
        var i = 1;
        foreach (var p in parts ?? [])
        {
            _b.Put($"sys/block/{name}/{name}{i}/dev", p + "\n");
            i++;
        }
    }

    private void Ata(string name, string dev, params string[] parts) =>
        Disk(name, "pci0000:00/0000:00:17.0/ata" + (name[^1] - 'a' + 1) + "/host0/target0:0:0", 0, parts, dev);

    private void Mountinfo(params string[] lines) => _b.Put("proc/self/mountinfo", string.Join("\n", lines) + "\n");

    private void Sg(string startBody = "echo \"start $*\" >>\"$LOG\"")
    {
        _b.Fake("fake_sync", "echo \"sync $*\" >>\"$LOG\"");
        _b.Fake("fake_start", startBody);
    }

    private (int Exit, string Out, string Err) Run(int ms = 60_000) => _b.Run(Quiesce, new()
    {
        ["COUCHBOX_SYS"] = _b.P("sys"),
        ["COUCHBOX_PROC"] = _b.P("proc"),
        ["COUCHBOX_SG_START"] = _b.P("bin/fake_start"),
        ["COUCHBOX_SG_SYNC"] = _b.P("bin/fake_sync"),
        ["LOG"] = _b.P("log"),
    }, ms);

    private string Log() => File.Exists(_b.P("log")) ? File.ReadAllText(_b.P("log")) : "";

    [Fact]
    public void Every_host_is_set_to_max_performance()
    {
        Host(0);
        Host(1, "min_power");
        Sg();
        var (exit, o, _) = Run();
        Assert.Equal(0, exit);
        Assert.Equal("max_performance", Policy(0));
        Assert.Equal("max_performance", Policy(1));
        Assert.Contains("couchbox-sata: host0 policy med_power_with_dipm -> max_performance", o);
        Assert.Contains("couchbox-sata: host1 policy min_power -> max_performance", o);
    }

    [Fact]
    public void Only_ata_disks_are_stopped()
    {
        Sg();
        Ata("sda", "8:0");
        Disk("sdb", "pci0000:00/0000:00:14.0/usb1/1-1/host6/target6:0:0", 0, null, "8:16");
        Disk("sdc", "pci0000:00/virtio3/host2/target2:0:0", 0, null, "8:32");
        Disk("sdd", "pci0000:00/0000:00:17.0/ata4/host3/target3:0:0", 5, null, "8:48"); // optical
        Disk("nvme0n1", "pci0000:00/nvme/nvme0", 0, null, "259:0");
        Disk("mmcblk0", "pci0000:00/mmc_host/mmc0", 0, null, "179:0");
        var (exit, o, _) = Run();
        Assert.Equal(0, exit);
        Assert.Equal("sync /dev/sda\nstart --stop /dev/sda\n", Log());
        Assert.Contains("couchbox-sata: sda stopped", o);
    }

    [Fact]
    public void A_disk_with_a_partition_mounted_rw_is_left_alone()
    {
        Sg();
        Ata("sda", "8:0", "8:1", "8:2");
        Mountinfo(
            "20 1 8:2 / / ro,relatime shared:1 - ext4 /dev/sda2 rw,errors=remount-ro",
            "30 20 8:1 /x /boot rw shared:2 - vfat /dev/sda1 rw");
        var (exit, o, _) = Run();
        Assert.Equal(0, exit);
        Assert.Equal("", Log());
        Assert.Contains("couchbox-sata: sda still mounted rw, left alone", o);
    }

    [Fact]
    public void A_disk_whose_partitions_are_all_ro_is_stopped()
    {
        Sg();
        Ata("sda", "8:0", "8:1", "8:2");
        // The mount option says rw, the superblock says ro: only the superblock counts.
        Mountinfo("20 1 8:2 / / rw,relatime shared:1 - ext4 /dev/sda2 ro,errors=remount-ro");
        var (exit, _, _) = Run();
        Assert.Equal(0, exit);
        Assert.Equal("sync /dev/sda\nstart --stop /dev/sda\n", Log());
    }

    [Fact]
    public void A_disk_with_holders_is_left_alone()
    {
        Sg();
        Ata("sda", "8:0");
        _b.Put("sys/block/sda/holders/dm-0/x", "");
        var (_, o, _) = Run();
        Assert.Equal("", Log());
        Assert.Contains("sda still mounted rw, left alone", o);
    }

    [Fact]
    public void A_box_without_hosts_or_ata_disks_is_fine()
    {
        Sg();
        var (exit, o, e) = Run();
        Assert.Equal(0, exit);
        Assert.Equal("", o);
        Assert.Equal("", e);
        Assert.Equal("", Log());
    }

    [Fact]
    public void Missing_sg_tools_still_set_the_policy_and_exit_zero()
    {
        Host(0);
        Ata("sda", "8:0");
        var (exit, o, _) = _b.Run(Quiesce, new()
        {
            ["COUCHBOX_SYS"] = _b.P("sys"),
            ["COUCHBOX_PROC"] = _b.P("proc"),
            ["COUCHBOX_SG_START"] = "no_such_sg_start",
            ["COUCHBOX_SG_SYNC"] = "no_such_sg_sync",
        });
        Assert.Equal(0, exit);
        Assert.Equal("max_performance", Policy(0));
        Assert.Contains("sda sg3-utils missing", o);
    }

    [Fact]
    public void A_hung_sg_start_is_cut_by_the_timeout()
    {
        Sg("sleep 60");
        Ata("sda", "8:0");
        var sw = Stopwatch.StartNew();
        var (exit, _, _) = Run();
        Assert.Equal(0, exit);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), sw.Elapsed.ToString());
    }

    [Theory]
    [InlineData("poweroff", false)]
    [InlineData("halt", false)]
    [InlineData("kexec", false)]
    [InlineData("reboot", true)]
    public void The_shutdown_hook_acts_only_for_reboot(string verb, bool runs)
    {
        var hook = ScriptBox.Image("mkosi.extra/usr/lib/systemd/system-shutdown/couchbox-sata.shutdown");
        Assert.True(File.GetUnixFileMode(hook).HasFlag(UnixFileMode.UserExecute));
        Assert.True(File.GetUnixFileMode(Quiesce).HasFlag(UnixFileMode.UserExecute));
        // The hook calls the helper by its absolute path; a fake timeout records that it ran.
        _b.Fake("timeout", "echo \"$*\" >>\"$LOG\"");
        var (exit, _, _) = _b.Run(hook, new() { ["LOG"] = _b.P("log") }, arg: verb);
        Assert.Equal(0, exit);
        if (runs)
        {
            Assert.Equal("-k 2 20 /usr/lib/couchbox/sata-quiesce\n", Log());
        }
        else
        {
            Assert.Equal("", Log());
        }
    }

    [Fact]
    public void The_hook_exits_zero_when_the_helper_fails()
    {
        _b.Fake("timeout", "exit 124");
        var hook = ScriptBox.Image("mkosi.extra/usr/lib/systemd/system-shutdown/couchbox-sata.shutdown");
        Assert.Equal(0, _b.Run(hook, new(), arg: "reboot").Exit);
    }

    [Fact]
    public void SataPower_writes_every_host_and_tolerates_trouble()
    {
        Host(0);
        Host(1, "min_power");
        Directory.CreateDirectory(_b.P("sys/class/scsi_host/host2")); // no policy file
        var locked = _b.P("sys/class/scsi_host/host3/link_power_management_policy");
        Host(3);
        File.SetUnixFileMode(locked, UnixFileMode.UserRead); // unwritable (unless root)
        var n = Couchbox.Launcher.Install.SataPower.SetMaxPerformance(_b.P("sys"));
        Assert.True(n >= 2);
        Assert.Equal("max_performance", Policy(0));
        Assert.Equal("max_performance", Policy(1));
        Assert.Equal(0, Couchbox.Launcher.Install.SataPower.SetMaxPerformance(_b.P("nothing-here")));
    }

    [Fact]
    public void Pc_cmdline_and_entry_template_keep_sata_at_full_power_and_the_pi_is_unchanged()
    {
        var py = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "scripts/assemble.py"));
        var pc = py[py.IndexOf("PC_CMDLINE = (", StringComparison.Ordinal)..py.IndexOf("PC_ENTRY_TEMPLATE", StringComparison.Ordinal)];
        Assert.Contains("ahci.mobile_lpm_policy=1", pc);
        Assert.Contains("f\"options {PC_CMDLINE}", py);
        var pi = py[py.IndexOf("PI_CMDLINE", StringComparison.Ordinal)..];
        Assert.DoesNotContain("ahci", pi[..pi.IndexOf("panic=10", StringComparison.Ordinal)]);
    }

    [Fact]
    public void Image_installs_sg3_utils_the_udev_rule_and_is_version_063()
    {
        var conf = File.ReadAllText(ScriptBox.Image("mkosi.conf"));
        Assert.Matches(@"(?m)^\s+sg3-utils$", conf);
        Assert.Contains("ImageVersion=0.6.22", conf);
        var rule = File.ReadAllText(ScriptBox.Image("mkosi.extra/usr/lib/udev/rules.d/60-couchbox-sata-lpm.rules"));
        Assert.Contains("ACTION==\"add|change\", SUBSYSTEM==\"scsi_host\", KERNEL==\"host*\", TEST==\"link_power_management_policy\", ATTR{link_power_management_policy}=\"max_performance\"", rule);
        var readme = File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), "README.md"));
        Assert.Contains("## SATA power and restarts (0.6.3)", readme);
    }
}
