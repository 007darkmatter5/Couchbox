namespace Couchbox.Launcher.Updates;

/// <summary>
/// Follows how much of the new system has really reached the slot's partition, by
/// the written-sectors counter in sysfs (/sys/class/block/&lt;name&gt;/stat, field 7,
/// 512-byte sectors). dd writes through the page cache, so this is the only honest
/// measure of a slow USB stick. Without a known size there is no percent.
/// </summary>
public sealed class WriteProgress
{
    private const int SectorBytes = 512;
    private const int WrittenSectorsField = 6; // zero-based: field 7 of the stat file

    private readonly string? _statFile;
    private readonly long _uncompressedSize;
    private readonly TimeProvider _time;
    private readonly long _baseline;
    private DateTimeOffset _startedAt;
    private long _last;
    private DateTimeOffset _lastMovedAt;

    /// <param name="device">The slot's device path; symlinks are resolved to the real partition name.</param>
    /// <param name="sysfsBlockDir">/sys/class/block, or a test directory.</param>
    /// <param name="uncompressedSize">Bytes the payload decompresses to, or 0 when not known.</param>
    public WriteProgress(string device, string sysfsBlockDir, long uncompressedSize, TimeProvider time)
    {
        _time = time;
        _uncompressedSize = uncompressedSize;
        _startedAt = _lastMovedAt = time.GetUtcNow();
        var name = PartitionName(device);
        var file = Path.Combine(sysfsBlockDir, name, "stat");
        if (ReadSectors(file) is { } baseline)
        {
            _statFile = file;
            _baseline = _last = baseline;
        }
    }

    /// <summary>The download is over and the saving step begins: elapsed time and stall detection start here.</summary>
    public void BeginSaving()
    {
        _startedAt = _lastMovedAt = _time.GetUtcNow();
    }

    /// <summary>True when the written-sectors counter can be read for this device.</summary>
    public bool CanRead => _statFile is not null;

    /// <summary>True when a real percent can be given.</summary>
    public bool HasPercent => CanRead && _uncompressedSize > 0;

    public static string PartitionName(string device)
    {
        var resolved = device;
        try
        {
            resolved = new FileInfo(device).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? device;
        }
        catch (IOException)
        {
        }

        return Path.GetFileName(resolved);
    }

    /// <summary>The percent so far (0 to 99, or -1 if unknown), seconds saving, seconds without any write (0 until 60).</summary>
    public (int Percent, int ElapsedSeconds, int StalledSeconds) Sample()
    {
        var now = _time.GetUtcNow();
        var percent = -1;
        var stalled = 0;
        if (_statFile is not null && ReadSectors(_statFile) is { } sectors)
        {
            if (sectors != _last)
            {
                _last = sectors;
                _lastMovedAt = now;
            }

            if (_uncompressedSize > 0)
            {
                var written = Math.Max(0, sectors - _baseline) * (decimal)SectorBytes;
                percent = (int)Math.Clamp(written * 100 / _uncompressedSize, 0, 99);
            }
        }

        if (_statFile is not null)
        {
            var idle = (int)(now - _lastMovedAt).TotalSeconds;
            stalled = idle >= StatusText.StalledAfter.TotalSeconds ? idle : 0;
        }

        return (percent, (int)Math.Max(0, (now - _startedAt).TotalSeconds), stalled);
    }

    private static long? ReadSectors(string file)
    {
        try
        {
            var fields = File.ReadAllText(file).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return fields.Length > WrittenSectorsField && long.TryParse(fields[WrittenSectorsField], out var value)
                ? value
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
