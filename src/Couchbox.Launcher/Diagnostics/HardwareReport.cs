using System.Text;

namespace Couchbox.Launcher.Diagnostics;

/// <summary>Where the hardware report lives. Tests point these at a temp directory.</summary>
public sealed record DiagnosticsPaths
{
    /// <summary>Root-owned, on the data partition, world-readable. The collector writes latest.txt here.</summary>
    public string ReportDir { get; init; } = "/var/lib/couchbox/diagnostics";

    /// <summary>Couch-writable. The launcher drops its refresh request here.</summary>
    public string RunDir { get; init; } = "/run/couchbox";

    /// <summary>Root-owned, world-readable. The collector says here whether it is running, done or failed.</summary>
    public string StatusDir { get; init; } = "/run/couchbox-diag";

    public string LatestFile => Path.Combine(ReportDir, "latest.txt");

    /// <summary>What the kiosk script wrote at start: the renderer line and the graphics card lines (0.6.69).</summary>
    public string GraphicsFile { get; init; } = "/run/couchbox/graphics";

    public string RequestFile => Path.Combine(RunDir, "diag-request");

    public string StatusFile => Path.Combine(StatusDir, "status");

    public static DiagnosticsPaths Default { get; } = new();
}

public enum ReportReadKind
{
    Ok,
    Missing,
    Unreadable,
}

public sealed record ReportRead(ReportReadKind Kind, string? Text = null, DateTimeOffset? WrittenAt = null);

/// <summary>What the collector last said about itself: state is running, done or failed; At is Unix seconds.</summary>
public sealed record CollectStatus(string State, long At);

/// <summary>
/// The launcher's side of the hardware report. It only ever reads latest.txt and the status file, and
/// drops a request file. It never starts the collector itself (that needs root) and never elevates:
/// a systemd path unit turns the request file into the root collector.
/// </summary>
public sealed class HardwareReportService
{
    /// <summary>A report is a few tens of kilobytes; anything much bigger is cut short.</summary>
    public const int MaxBytes = 1_000_000;

    private readonly DiagnosticsPaths _paths;

    public HardwareReportService(DiagnosticsPaths paths) => _paths = paths;

    /// <summary>The report as the Status page shows it: <see cref="ReadLatest"/> plus the Graphics line and details (0.6.69).</summary>
    public ReportRead ReadLatestForStatus()
    {
        var read = ReadLatest();
        if (read.Kind != ReportReadKind.Ok || read.Text is null)
        {
            return read;
        }

        try
        {
            var graphics = File.Exists(_paths.GraphicsFile) ? File.ReadAllText(_paths.GraphicsFile) : null;
            return read with { Text = GraphicsStatus.Decorate(read.Text, graphics) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return read;
        }
    }

    /// <summary>Reads the report that is already on disk. Never runs the collector.</summary>
    public ReportRead ReadLatest()
    {
        try
        {
            var file = new FileInfo(_paths.LatestFile);
            if (!file.Exists)
            {
                return new ReportRead(ReportReadKind.Missing);
            }

            using var stream = new FileStream(_paths.LatestFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[(int)Math.Min(stream.Length, MaxBytes)];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = stream.Read(buffer, read, buffer.Length - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            var text = Encoding.UTF8.GetString(buffer, 0, read);
            if (stream.Length > MaxBytes)
            {
                text += "\n\n(The rest of the report is not shown.)";
            }

            return new ReportRead(
                ReportReadKind.Ok,
                text,
                new DateTimeOffset(File.GetLastWriteTimeUtc(_paths.LatestFile), TimeSpan.Zero));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new ReportRead(ReportReadKind.Unreadable);
        }
    }

    /// <summary>Asks for a new report. False if the request file could not be written.</summary>
    public bool RequestRefresh()
    {
        try
        {
            Directory.CreateDirectory(_paths.RunDir);
            // The contents are never read by the root side; the file's existence is the request.
            File.WriteAllText(_paths.RequestFile, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "\n");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True while the request has not been picked up yet.</summary>
    public bool RequestPending => File.Exists(_paths.RequestFile);

    public CollectStatus? ReadStatus()
    {
        try
        {
            if (!File.Exists(_paths.StatusFile))
            {
                return null;
            }

            string? state = null;
            long at = 0;
            foreach (var line in File.ReadAllLines(_paths.StatusFile))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                if (key == "state")
                {
                    state = value;
                }
                else if (key == "at")
                {
                    long.TryParse(value, out at);
                }
            }

            return state is null ? null : new CollectStatus(state, at);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
