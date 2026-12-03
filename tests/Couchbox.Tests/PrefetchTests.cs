using Xunit;

namespace Couchbox.Tests;

/// <summary>The USB-only early prefetch script, run against a fake sysfs and a fake file tree.</summary>
public class PrefetchTests : IDisposable
{
    private readonly ScriptBox _b = new();

    public PrefetchTests()
    {
        // Records every file it is asked to read, in order.
        _b.Fake("cat", "echo \"$1\" >> \"$LOG\"");
        _b.Put("uptime", "12.30 40.00\n");
    }

    public void Dispose() => _b.Dispose();

    /// <summary>A disk with one partition; the device path decides the transport.</summary>
    private void Disk(string disk, string partition, string devicePath, string removable, string readAhead = "128", string partitionSep = "")
    {
        var d = _b.P($"sys/devices/{devicePath}/{disk}");
        Directory.CreateDirectory(d + "/queue");
        File.WriteAllText(d + "/removable", removable + "\n");
        File.WriteAllText(d + "/queue/read_ahead_kb", readAhead + "\n");
        Directory.CreateDirectory($"{d}/{partition}");
        File.WriteAllText($"{d}/{partition}/partition", "3\n");
        Directory.CreateDirectory(_b.P("sys/block"));
        Directory.CreateDirectory(_b.P("sys/class/block"));
        File.CreateSymbolicLink(_b.P($"sys/block/{disk}"), d);
        File.CreateSymbolicLink(_b.P($"sys/class/block/{partition}"), $"{d}/{partition}");
        _ = partitionSep;
    }

    private void Files()
    {
        foreach (var f in new[]
        {
            "usr/lib/chromium/chromium", "usr/lib/chromium/libEGL.so", "usr/lib/chromium/icudtl.dat",
            "usr/lib/chromium/resources.pak", "usr/lib/chromium/v8_context_snapshot.bin",
            "usr/lib/chromium/locales/en-US.pak", "usr/lib/x86_64-linux-gnu/libgtk-3.so.0.2400.1",
            "usr/lib/x86_64-linux-gnu/libLLVM.so.19.1", "usr/lib/x86_64-linux-gnu/libnss3.so",
        })
        {
            _b.Put("files/" + f, "0123456789");
        }

        File.CreateSymbolicLink(_b.P("files/usr/lib/x86_64-linux-gnu/libgtk-3.so.0"), "libgtk-3.so.0.2400.1");
    }

    private (int Exit, string Err) Run(string rootSrc, bool files = true)
    {
        if (files)
        {
            Files();
        }

        var (exit, _, err) = _b.Run(ScriptBox.Lib("couchbox-prefetch"), new()
        {
            ["LOG"] = _b.P("cat.log"),
            ["COUCHBOX_PREFETCH_SYS"] = _b.P("sys"),
            ["COUCHBOX_PREFETCH_ROOTSRC"] = rootSrc,
            ["COUCHBOX_PREFETCH_FILES"] = _b.P("files"),
            ["COUCHBOX_PREFETCH_STATUS_DIR"] = _b.P("status"),
            ["COUCHBOX_PREFETCH_UPTIME_FILE"] = _b.P("uptime"),
        });
        return (exit, err);
    }

    private string Status() => File.ReadAllText(_b.P("status/status")).Trim();

    private string ReadAhead(string disk) => File.ReadAllText(_b.P($"sys/block/{disk}/queue/read_ahead_kb")).Trim();

    [Fact]
    public void A_usb_disk_gets_a_bigger_read_ahead_and_the_files_are_read_in_order()
    {
        Disk("sda", "sda3", "pci0000:00/0000:00:14.0/usb2/2-1/2-1:1.0/host0/target0:0:0/0:0:0:0/block", "1");
        var (exit, err) = Run("/dev/sda3");
        Assert.Equal(0, exit);
        Assert.Equal("4096", ReadAhead("sda"));
        var read = File.ReadAllLines(_b.P("cat.log")).Select(p => p[(_b.P("files").Length)..]).ToArray();
        Assert.Equal(
            [
                "/usr/lib/chromium/chromium", "/usr/lib/chromium/libEGL.so", "/usr/lib/chromium/icudtl.dat",
                "/usr/lib/chromium/resources.pak", "/usr/lib/chromium/v8_context_snapshot.bin",
                "/usr/lib/chromium/locales/en-US.pak", "/usr/lib/x86_64-linux-gnu/libLLVM.so.19.1",
                "/usr/lib/x86_64-linux-gnu/libgtk-3.so.0.2400.1", "/usr/lib/x86_64-linux-gnu/libnss3.so",
            ],
            read);
        var status = Status();
        Assert.Matches(@"^usb=1 removable=1 disk=sda read_ahead_kb=128->4096 started=12\.30 done=12\.30 bytes=90$", status);
        Assert.Contains(status, err);
    }

    [Fact]
    public void A_higher_read_ahead_is_left_alone()
    {
        Disk("sda", "sda3", "pci0000:00/0000:00:14.0/usb2/2-1/2-1:1.0/host0/target0:0:0/0:0:0:0/block", "0", "8192");
        Run("/dev/sda3");
        Assert.Equal("8192", ReadAhead("sda"));
        Assert.Contains("read_ahead_kb=8192 ", Status());
    }

    [Theory]
    [InlineData("nvme0n1", "nvme0n1p3", "pci0000:00/0000:00:1d.0/0000:3d:00.0/nvme/nvme0")]
    [InlineData("vda", "vda3", "pci0000:00/0000:00:05.0/virtio2/block")]
    [InlineData("sda", "sda3", "pci0000:00/0000:00:17.0/ata1/host0/target0:0:0/0:0:0:0/block")]
    [InlineData("mmcblk0", "mmcblk0p3", "platform/soc/fe340000.mmc/mmc_host/mmc0/mmc0:0001/block")]
    public void Internal_disks_do_nothing(string disk, string part, string path)
    {
        Disk(disk, part, path, "0");
        var (exit, _) = Run("/dev/" + part);
        Assert.Equal(0, exit);
        Assert.Equal("128", ReadAhead(disk));
        Assert.False(File.Exists(_b.P("cat.log")));
        Assert.Equal($"skipped: not usb ({disk}) removable=0", Status());
    }

    [Fact]
    public void Missing_files_are_skipped()
    {
        Disk("sda", "sda3", "pci0000:00/usb1/1-2/host0/block", "1");
        var (exit, _) = Run("/dev/sda3", files: false);
        Assert.Equal(0, exit);
        Assert.False(File.Exists(_b.P("cat.log")));
        Assert.Contains("bytes=0", Status());
        Assert.Equal("4096", ReadAhead("sda"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("/dev/../../etc/;rm -rf")]
    [InlineData("/dev/nosuchdisk9")]
    [InlineData("overlay")]
    public void Garbage_input_exits_zero_with_a_skipped_status(string src)
    {
        var (exit, _) = Run(src, files: false);
        Assert.Equal(0, exit);
        Assert.StartsWith("skipped:", Status());
    }

    [Fact]
    public void The_aarch64_library_directory_is_used_when_it_is_the_one_present()
    {
        Disk("sda", "sda3", "pci0000:00/usb1/1-2/host0/block", "1");
        _b.Put("files/usr/lib/aarch64-linux-gnu/libnss3.so", "x");
        Run("/dev/sda3", files: false);
        Assert.Contains("/usr/lib/aarch64-linux-gnu/libnss3.so", File.ReadAllText(_b.P("cat.log")));
    }
}
