using System.Runtime.InteropServices;
using Couchbox.Launcher.Install;
using Xunit;

namespace Couchbox.Tests;

/// <summary>Builds lsblk -J text the way a PC prints it. Flags are raw JSON so tests can use true, "1" or 0.</summary>
public static class LsblkFixture
{
    public const long Gib16 = 17_179_869_184;
    public const long Tb1 = 1_000_204_886_016;

    private static string Q(string? text) => text is null ? "null" : "\"" + text + "\"";

    private static string Mounts(string[] mounts) =>
        "[" + (mounts.Length == 0 ? "null" : string.Join(",", mounts.Select(Q))) + "]";

    public static string Part(string name, string? parttype = null, string? fstype = null, string? label = null, params string[] mounts) =>
        $"{{\"name\":\"{name}\",\"kname\":\"{name}\",\"path\":\"/dev/{name}\",\"type\":\"part\",\"size\":1000000000,\"rm\":false,\"rota\":false," +
        $"\"tran\":null,\"model\":null,\"serial\":null,\"wwn\":null,\"pkname\":null,\"parttype\":{Q(parttype)},\"fstype\":{Q(fstype)}," +
        $"\"partlabel\":{Q(label)},\"label\":null,\"mountpoints\":{Mounts(mounts)}}}";

    public static string Disk(string name, long size, string? tran, string rm, string rota, string? model, string type = "disk", string? fstype = null, params string[] children) =>
        $"{{\"name\":\"{name}\",\"kname\":\"{name}\",\"path\":\"/dev/{name}\",\"type\":\"{type}\",\"size\":{size},\"rm\":{rm},\"rota\":{rota}," +
        $"\"tran\":{Q(tran)},\"model\":{Q(model)},\"serial\":\"SECRET-SERIAL\",\"wwn\":null,\"pkname\":null,\"parttype\":null,\"fstype\":{Q(fstype)}," +
        $"\"partlabel\":null,\"label\":null,\"mountpoints\":[null]" +
        (children.Length > 0 ? ",\"children\":[" + string.Join(",", children) + "]" : string.Empty) + "}";

    public static string All(params string[] disks) => "{\"blockdevices\":[" + string.Join(",", disks) + "]}";

    /// <summary>A Couchbox stick (or disk) booted from: ESP, root-a with /, root-b, data.</summary>
    public static string Stick(string name = "sda", string sep = "", string tran = "usb", string rm = "false") =>
        Disk(name, Gib16, tran, rm, "false", "Cruzer Blade", "disk", null,
            Part(name + sep + "1", "c12a7328-f81f-11d2-ba4b-00a0c93ec93b", "vfat", "ESP", "/boot"),
            Part(name + sep + "2", "0fc63daf-8483-4772-8e79-3d69d8477de4", "ext4", "root-a", "/"),
            Part(name + sep + "3", "0fc63daf-8483-4772-8e79-3d69d8477de4", "ext4", "root-b"),
            Part(name + sep + "4", "0fc63daf-8483-4772-8e79-3d69d8477de4", "ext4", "data", "/var/lib/couchbox"));

    public static string Nvme(string name = "nvme0n1", long size = Gib16, string model = "QEMU NVMe Ctrl", params string[] children) =>
        Disk(name, size, "nvme", "false", "false", model, "disk", null, children);

    public static IReadOnlyList<BlockDevice> Parse(params string[] disks) => LsblkParser.Parse(All(disks));

    public static InstallPlan Plan(Architecture arch, params string[] disks) =>
        InstallDetector.Detect(Parse(disks), arch);
}

public class InstallDetectionTests
{
    private static InstallPlan Plan(params string[] disks) => LsblkFixture.Plan(Architecture.X64, disks);

    [Fact]
    public void A_usb_stick_with_one_nvme_offers_the_install_and_never_the_stick()
    {
        var plan = Plan(LsblkFixture.Stick(), LsblkFixture.Nvme());

        Assert.True(plan.Offered);
        Assert.Equal("sda", plan.BootDisk);
        Assert.True(plan.RemovableBoot);
        var disk = Assert.Single(plan.Disks);
        Assert.Equal("nvme0n1", disk.Kname);
        Assert.Equal("QEMU NVMe Ctrl, 17 GB SSD", disk.Description);
        Assert.Equal(DiskContents.Empty, disk.Contents);
        Assert.DoesNotContain("SECRET", disk.Description);
        Assert.DoesNotContain("/dev", disk.Description);
    }

    [Fact]
    public void Two_nvme_disks_are_both_offered_in_order()
    {
        var plan = Plan(LsblkFixture.Stick(), LsblkFixture.Nvme("nvme0n1", model: "First"), LsblkFixture.Nvme("nvme1n1", model: "Second"));

        Assert.True(plan.Offered);
        Assert.Equal(new[] { "nvme0n1", "nvme1n1" }, plan.Disks.Select(d => d.Kname));
    }

    [Fact]
    public void A_windows_disk_is_described_and_classified()
    {
        var windows = LsblkFixture.Nvme("nvme0n1", LsblkFixture.Tb1, "Samsung SSD 980 PRO 1TB",
            LsblkFixture.Part("nvme0n1p1", "c12a7328-f81f-11d2-ba4b-00a0c93ec93b", "vfat", "EFI system partition"),
            LsblkFixture.Part("nvme0n1p2", "E3C9E316-0B5C-4DB8-817D-F92DF00215AE"),
            LsblkFixture.Part("nvme0n1p3", "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7", "ntfs", "Basic data partition"),
            LsblkFixture.Part("nvme0n1p4", "de94bba4-06d1-4d40-a16a-bfd50179d6ac", "ntfs"));

        var disk = Assert.Single(Plan(LsblkFixture.Stick(), windows).Disks);

        Assert.Equal("Samsung SSD 980 PRO 1TB, 1 TB SSD", disk.Description);
        Assert.Equal(DiskContents.Windows, disk.Contents);
    }

    [Theory]
    [InlineData("BitLocker")]
    [InlineData("ntfs")]
    [InlineData("NTFS")]
    public void Ntfs_or_bitlocker_anywhere_means_windows(string fstype)
    {
        var disk = LsblkFixture.Nvme(children: new[] { LsblkFixture.Part("nvme0n1p1", null, fstype) });
        Assert.Equal(DiskContents.Windows, Assert.Single(Plan(LsblkFixture.Stick(), disk).Disks).Contents);
    }

    [Fact]
    public void An_existing_couchbox_layout_is_recognised_by_its_partition_names()
    {
        var disk = LsblkFixture.Nvme(children: new[]
        {
            LsblkFixture.Part("nvme0n1p1", null, "vfat", "ESP"),
            LsblkFixture.Part("nvme0n1p2", null, "ext4", "root-a"),
            LsblkFixture.Part("nvme0n1p3", null, "ext4", "root-b"),
            LsblkFixture.Part("nvme0n1p4", null, "ext4", "data"),
        });
        Assert.Equal(DiskContents.Couchbox, Assert.Single(Plan(LsblkFixture.Stick(), disk).Disks).Contents);
    }

    [Fact]
    public void Other_partitions_or_a_filesystem_on_the_whole_disk_mean_other_files()
    {
        var linux = LsblkFixture.Nvme(children: new[] { LsblkFixture.Part("nvme0n1p1", null, "ext4", "home") });
        var whole = LsblkFixture.Disk("nvme1n1", LsblkFixture.Gib16, "nvme", "false", "false", "Raw", "disk", "ext4");

        var plan = Plan(LsblkFixture.Stick(), linux, whole);

        Assert.Equal(new[] { DiskContents.OtherFiles, DiskContents.OtherFiles }, plan.Disks.Select(d => d.Contents));
    }

    [Fact]
    public void Booted_from_the_internal_disk_is_not_offered()
    {
        var internalBoot = LsblkFixture.Stick("nvme0n1", "p", tran: "nvme");
        var plan = Plan(internalBoot, LsblkFixture.Stick("sda", tran: "usb"));

        Assert.False(plan.Offered);
        Assert.False(plan.RemovableBoot);
        Assert.Equal("nvme0n1", plan.BootDisk);
    }

    [Fact]
    public void A_single_virtio_disk_with_no_usb_is_not_offered()
    {
        var plan = Plan(LsblkFixture.Stick("vda", tran: "virtio"));

        Assert.False(plan.Offered);
        Assert.Empty(plan.Disks);
    }

    [Fact]
    public void A_removable_flag_alone_makes_the_boot_disk_removable()
    {
        var plan = Plan(LsblkFixture.Stick("sda", tran: "sata", rm: "true"), LsblkFixture.Nvme());
        Assert.True(plan.Offered);
    }

    [Fact]
    public void A_pi_is_never_offered()
    {
        var plan = LsblkFixture.Plan(Architecture.Arm64, LsblkFixture.Stick(), LsblkFixture.Nvme());

        Assert.False(plan.Offered);
        Assert.Empty(plan.Disks);
    }

    [Fact]
    public void No_disk_holding_root_means_not_offered()
    {
        var plan = Plan(LsblkFixture.Nvme());
        Assert.False(plan.Offered);
        Assert.Null(plan.BootDisk);
    }

    [Theory]
    [InlineData(8L * 1024 * 1024 * 1024, true)]
    [InlineData(8L * 1024 * 1024 * 1024 - 1, false)]
    [InlineData(4_000_000_000, false)]
    public void A_disk_under_eight_gib_is_too_small(long size, bool eligible)
    {
        var plan = Plan(LsblkFixture.Stick(), LsblkFixture.Nvme(size: size));
        Assert.Equal(eligible, plan.Offered);
    }

    [Fact]
    public void A_second_stick_and_usb_adapters_are_not_eligible()
    {
        var plan = Plan(
            LsblkFixture.Stick(),
            LsblkFixture.Stick("sdb", tran: "usb"),
            LsblkFixture.Disk("sdc", LsblkFixture.Tb1, "sata", "true", "true", "Card reader"),
            LsblkFixture.Disk("sdd", LsblkFixture.Tb1, "usb", "false", "true", "Passport"));

        Assert.False(plan.Offered);
        Assert.Empty(plan.Disks);
    }

    [Fact]
    public void Loop_zram_ram_and_optical_devices_are_skipped()
    {
        var plan = Plan(
            LsblkFixture.Stick(),
            LsblkFixture.Disk("loop0", LsblkFixture.Gib16, null, "false", "false", null, "loop"),
            LsblkFixture.Disk("zram0", LsblkFixture.Gib16, null, "false", "false", null),
            LsblkFixture.Disk("ram0", LsblkFixture.Gib16, null, "false", "false", null),
            LsblkFixture.Disk("sr0", LsblkFixture.Gib16, "sata", "true", "true", "DVD", "rom"));

        Assert.False(plan.Offered);
    }

    [Theory]
    [InlineData("nvme")]
    [InlineData("sata")]
    [InlineData("ata")]
    [InlineData("scsi")]
    [InlineData("raid")]
    [InlineData("virtio")]
    [InlineData(null)]
    public void These_transports_count_as_internal(string? tran)
    {
        var disk = LsblkFixture.Disk("sdb", LsblkFixture.Gib16, tran, "false", "false", "Disk");
        Assert.True(Plan(LsblkFixture.Stick(), disk).Offered);
    }

    [Fact]
    public void The_by_id_name_is_looked_up_for_each_disk()
    {
        var plan = InstallDetector.Detect(
            LsblkFixture.Parse(LsblkFixture.Stick(), LsblkFixture.Nvme()),
            Architecture.X64,
            d => "wwn-" + d.Kname);

        Assert.Equal("wwn-nvme0n1", Assert.Single(plan.Disks).ById);
    }

    // ---- descriptions ----

    [Theory]
    [InlineData(17_179_869_184L, "17 GB")]
    [InlineData(16_000_000_000L, "16 GB")]
    [InlineData(256_060_514_304L, "256 GB")]
    [InlineData(512_110_190_592L, "512 GB")]
    [InlineData(960_197_124_096L, "960 GB")]
    [InlineData(1_000_204_886_016L, "1 TB")]
    [InlineData(2_000_398_934_016L, "2 TB")]
    [InlineData(1_920_383_410_176L, "1.9 TB")]
    public void Sizes_use_decimal_units(long bytes, string phrase) => Assert.Equal(phrase, InstallDetector.SizePhrase(bytes));

    [Theory]
    [InlineData("Samsung SSD 980 PRO 1TB", 1_000_204_886_016L, false, "Samsung SSD 980 PRO 1TB, 1 TB SSD")]
    [InlineData("  WDC   WD10EZEX  ", 1_000_204_886_016L, true, "WDC WD10EZEX, 1 TB hard drive")]
    [InlineData("", 256_060_514_304L, false, "Internal disk, 256 GB SSD")]
    [InlineData(null, 256_060_514_304L, null, "Internal disk, 256 GB")]
    public void Descriptions_are_model_then_size_and_kind(string? model, long bytes, bool? rotational, string expected) =>
        Assert.Equal(expected, InstallDetector.Describe(model, bytes, rotational));

    // ---- parsing ----

    [Fact]
    public void The_parser_accepts_flags_as_booleans_strings_or_numbers_and_nulls_everywhere()
    {
        var json = """
            {"blockdevices":[
              {"name":"a","kname":"a","type":"disk","size":"9000000000","rm":"1","rota":0,"tran":null,"model":null,
               "mountpoints":[null,"/","/x"],"children":[{"name":"a1","type":"part","size":5,"rm":true,"rota":"false","mountpoints":null}]},
              {"name":"b","type":"disk","size":8589934592,"rm":false,"rota":true,"tran":"nvme","model":"  M  "}
            ]}
            """;

        var devices = LsblkParser.Parse(json);

        Assert.Equal(2, devices.Count);
        Assert.Equal(9_000_000_000, devices[0].Size);
        Assert.True(devices[0].Removable);
        Assert.False(devices[0].Rotational);
        Assert.Equal(new[] { "/", "/x" }, devices[0].MountPoints);
        Assert.True(devices[0].Children[0].Removable);
        Assert.False(devices[0].Children[0].Rotational);
        Assert.Equal("b", devices[1].Kname);
        Assert.True(devices[1].Rotational);
        Assert.Equal("M", devices[1].Model);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"blockdevices\":5}")]
    public void Garbage_parses_to_nothing(string? text) => Assert.Empty(LsblkParser.Parse(text));

    // ---- by-id ----

    [Fact]
    public void The_by_id_choice_prefers_wwn_then_nvme_eui_and_never_a_part_link()
    {
        Assert.Equal("wwn-0x5", InstallDetector.ChooseById(new[] { "nvme-Samsung_1", "wwn-0x5", "nvme-eui.0025", "wwn-0x5-part1" }));
        Assert.Equal("nvme-eui.0025", InstallDetector.ChooseById(new[] { "nvme-Samsung_1", "nvme-eui.0025", "nvme-eui.0025-part1" }));
        Assert.Equal("ata-X_1", InstallDetector.ChooseById(new[] { "ata-X_1-part1", "ata-X_1" }));
        Assert.Null(InstallDetector.ChooseById(new[] { "wwn-0x5-part1", "bad name" }));
        Assert.Null(InstallDetector.ChooseById([]));
    }

    [Theory]
    [InlineData("wwn-0x5002538e40a7b2c1", true)]
    [InlineData("nvme-eui.002538b411a3c5d2", true)]
    [InlineData("usb-Cruzer_Blade_4C53:0-0", true)]
    [InlineData("", false)]
    [InlineData("a b", false)]
    [InlineData("../sda", false)]
    [InlineData("a/b", false)]
    [InlineData("x;rm", false)]
    public void Ids_must_match_the_safe_pattern(string id, bool valid) => Assert.Equal(valid, InstallDetector.ValidId(id));

    [Fact]
    public void By_id_links_are_resolved_both_ways_in_a_directory()
    {
        using var f = new InstallFixture();
        f.Link("wwn-0x1", "nvme0n1");
        f.Link("nvme-eui.1", "nvme0n1");
        f.Link("nvme-eui.1-part1", "nvme0n1");
        f.Link("wwn-0x9", "sda");

        Assert.Equal("wwn-0x1", InstallDetector.FindById(f.Paths.ByIdDir, "nvme0n1"));
        Assert.Equal("wwn-0x9", InstallDetector.FindById(f.Paths.ByIdDir, "sda"));
        Assert.Null(InstallDetector.FindById(f.Paths.ByIdDir, "nvme1n1"));
        Assert.Equal("nvme0n1", InstallDetector.ResolveKname(f.Paths.ByIdDir, "nvme-eui.1"));
        Assert.Null(InstallDetector.ResolveKname(f.Paths.ByIdDir, "missing"));
        Assert.Null(InstallDetector.ResolveKname(f.Paths.ByIdDir, "../escape"));
        Assert.Null(InstallDetector.FindById(Path.Combine(f.Root, "nope"), "sda"));
    }
}
