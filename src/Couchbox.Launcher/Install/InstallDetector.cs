using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Install;

public enum DiskContents
{
    Empty,
    OtherFiles,
    Windows,
    Couchbox,
}

/// <summary>An internal disk Couchbox could be installed onto. Never carries a serial or a /dev name for display.</summary>
public sealed record InstallDisk(string Kname, long Size, string Description, DiskContents Contents, string? ById);

/// <param name="Offered">Show "Install to this PC": a PC, booted from a removable disk, with an eligible disk.</param>
/// <param name="BootDisk">Kernel name of the disk that holds /, or null if it could not be told.</param>
public sealed record InstallPlan(bool Offered, string? BootDisk, bool RemovableBoot, IReadOnlyList<InstallDisk> Disks)
{
    public static InstallPlan None { get; } = new(false, null, false, []);
}

/// <summary>
/// Decides, from lsblk data alone, whether the box can install itself and onto which disks. The same code runs
/// again as root before anything is erased, so the page and the helper cannot disagree.
/// </summary>
public static partial class InstallDetector
{
    public const long MinimumBytes = 8L * 1024 * 1024 * 1024;

    private static readonly string[] SkippedPrefixes = ["loop", "zram", "ram", "sr", "fd"];
    private static readonly string[] InternalTran = ["nvme", "sata", "ata", "scsi", "raid", "virtio"];

    private const string MsReserved = "E3C9E316-0B5C-4DB8-817D-F92DF00215AE";
    private const string WindowsRecovery = "DE94BBA4-06D1-4D40-A16A-BFD50179D6AC";

    public static InstallPlan Detect(
        IReadOnlyList<BlockDevice> devices,
        Architecture architecture,
        Func<BlockDevice, string?>? byId = null)
    {
        var boot = devices.FirstOrDefault(d => d.Type == "disk"
            && d.Descendants().Any(x => x.MountPoints.Contains("/")));
        if (boot is null)
        {
            return InstallPlan.None;
        }

        var removable = string.Equals(boot.Tran, "usb", StringComparison.OrdinalIgnoreCase) || boot.Removable;
        var disks = new List<InstallDisk>();
        foreach (var device in devices)
        {
            if (!IsEligible(device, boot))
            {
                continue;
            }

            disks.Add(new InstallDisk(
                device.Kname,
                device.Size,
                Describe(device.Model, device.Size, device.Rotational),
                Classify(device),
                byId?.Invoke(device)));
        }

        // A Pi (Arm64) is never offered. Its SD card is the system disk.
        var pc = architecture == Architecture.X64;
        return new InstallPlan(pc && removable && disks.Count > 0, boot.Kname, removable, pc ? disks : []);
    }

    public static bool IsEligible(BlockDevice device, BlockDevice boot)
    {
        if (device.Type != "disk" || device.Kname == boot.Kname)
        {
            return false;
        }

        foreach (var prefix in SkippedPrefixes)
        {
            if (device.Kname.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || device.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (string.Equals(device.Tran, "usb", StringComparison.OrdinalIgnoreCase) || device.Removable)
        {
            return false;
        }

        if (device.Tran is not null && !InternalTran.Contains(device.Tran.ToLowerInvariant()))
        {
            return false;
        }

        return device.Size >= MinimumBytes;
    }

    /// <summary>"Samsung SSD 980 PRO 1TB, 1 TB SSD". Empty model: "Internal disk, 256 GB SSD".</summary>
    public static string Describe(string? model, long bytes, bool? rotational)
    {
        var name = string.IsNullOrWhiteSpace(model) ? "Internal disk" : Spaces().Replace(model.Trim(), " ");
        var kind = rotational switch
        {
            true => " hard drive",
            false => " SSD",
            _ => string.Empty,
        };
        return $"{name}, {SizePhrase(bytes)}{kind}";
    }

    /// <summary>Decimal units, as printed on the box: 16 GB, 256 GB, 1 TB, 1.9 TB.</summary>
    public static string SizePhrase(long bytes)
    {
        var gb = bytes / 1e9;
        if (gb >= 990)
        {
            var tb = Math.Round(gb / 1000, 1, MidpointRounding.AwayFromZero);
            return $"{tb.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} TB";
        }

        return $"{Math.Max(1, (long)Math.Round(gb, MidpointRounding.AwayFromZero))} GB";
    }

    /// <summary>What is on the disk, from partition types and filesystem signatures only. Nothing is mounted.</summary>
    public static DiskContents Classify(BlockDevice disk)
    {
        var all = disk.Descendants().ToList();
        if (all.Any(IsWindows))
        {
            return DiskContents.Windows;
        }

        var labels = all.Select(d => d.PartLabel).Where(l => l is not null).ToHashSet(StringComparer.Ordinal);
        if (labels.Contains("ESP") && labels.Contains("root-a") && labels.Contains("data"))
        {
            return DiskContents.Couchbox;
        }

        return disk.Children.Count > 0 || !string.IsNullOrEmpty(disk.FsType)
            ? DiskContents.OtherFiles
            : DiskContents.Empty;
    }

    private static bool IsWindows(BlockDevice device)
    {
        if (device.FsType is not null
            && (device.FsType.Equals("ntfs", StringComparison.OrdinalIgnoreCase)
                || device.FsType.Equals("BitLocker", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return device.PartType is not null
            && (device.PartType.Equals(MsReserved, StringComparison.OrdinalIgnoreCase)
                || device.PartType.Equals(WindowsRecovery, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Of the /dev/disk/by-id names for one disk: wwn-*, then nvme-eui.*, then any. Never a -part link.</summary>
    public static string? ChooseById(IEnumerable<string> names)
    {
        var usable = names
            .Where(n => !n.Contains("-part", StringComparison.Ordinal) && ValidId(n))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        return usable.FirstOrDefault(n => n.StartsWith("wwn-", StringComparison.Ordinal))
            ?? usable.FirstOrDefault(n => n.StartsWith("nvme-eui.", StringComparison.Ordinal))
            ?? usable.FirstOrDefault();
    }

    public static bool ValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    /// <summary>The by-id names in a directory that point at the given kernel disk name.</summary>
    public static string? FindById(string byIdDir, string kname)
    {
        try
        {
            if (!Directory.Exists(byIdDir))
            {
                return null;
            }

            var names = new List<string>();
            foreach (var entry in new DirectoryInfo(byIdDir).EnumerateFileSystemInfos())
            {
                if (ResolveKname(entry) == kname)
                {
                    names.Add(entry.Name);
                }
            }

            return ChooseById(names);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The kernel name a by-id link points at, or null.</summary>
    public static string? ResolveKname(string byIdDir, string id)
    {
        if (!ValidId(id))
        {
            return null;
        }

        try
        {
            return ResolveKname(new FileInfo(Path.Combine(byIdDir, id)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? ResolveKname(FileSystemInfo link)
    {
        try
        {
            return link.LinkTarget is null ? null : link.ResolveLinkTarget(true)?.Name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^[A-Za-z0-9._:+-]{1,200}$")]
    private static partial Regex IdPattern();
}
