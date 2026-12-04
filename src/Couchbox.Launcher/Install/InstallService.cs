using System.Runtime.InteropServices;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Install;

/// <summary>
/// What the Settings screens talk to. Detection runs in this process (lsblk works as the launcher user).
/// The install itself needs root, so it only drops a request file that a systemd path unit turns into
/// <c>Couchbox.Launcher --installer run</c>; progress comes back through status.json.
/// </summary>
public sealed class InstallService
{
    /// <summary>No status from the root side this long after the request: nothing picked it up.</summary>
    public static readonly TimeSpan RequestGrace = TimeSpan.FromSeconds(30);

    /// <summary>A status that has not been re-stamped for this long belongs to an install that is gone.</summary>
    public static readonly TimeSpan Alive = TimeSpan.FromSeconds(60);

    private readonly InstallPaths _paths;
    private readonly Func<string?> _lsblk;
    private readonly Architecture _architecture;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private InstallPlan _plan = InstallPlan.None;
    private DateTimeOffset? _requestedAt;

    public InstallService(
        InstallPaths paths,
        Func<string?>? lsblk = null,
        Architecture? architecture = null,
        TimeProvider? time = null)
    {
        _paths = paths;
        _lsblk = lsblk ?? InstallCli.ReadLsblk;
        _architecture = architecture ?? RuntimeInformation.ProcessArchitecture;
        _time = time ?? TimeProvider.System;
    }

    public InstallPlan Plan
    {
        get
        {
            lock (_gate)
            {
                return _plan;
            }
        }
    }

    public bool Offered => Plan.Offered;

    /// <summary>Look at the disks again. Cheap; called whenever Settings opens.</summary>
    public InstallPlan Detect()
    {
        InstallPlan plan;
        try
        {
            var devices = LsblkParser.Parse(_lsblk());
            plan = InstallDetector.Detect(devices, _architecture, d => InstallDetector.FindById(_paths.ByIdDir, d.Kname));
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            plan = InstallPlan.None;
        }

        lock (_gate)
        {
            _plan = plan;
        }

        return plan;
    }

    /// <summary>Drop the request. False if it could not be written, or the disk has no stable id to name it by.</summary>
    public bool Start(InstallDisk disk)
    {
        if (!InstallDetector.ValidId(disk.ById))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(_paths.RunDir);
            AtomicFile.Write(_paths.RequestFile, new InstallRequest(disk.ById!, disk.Size).Text);
            lock (_gate)
            {
                _requestedAt = _time.GetUtcNow();
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The status for the install this process started: null while nothing has answered yet. A status older than
    /// the request is a previous attempt. 30 seconds of silence is a failure that never touched the disk.
    /// </summary>
    public InstallStatusFile? ReadFresh()
    {
        var file = InstallStatusFile.Read(_paths.StatusFile);
        DateTimeOffset? requested;
        lock (_gate)
        {
            requested = _requestedAt;
        }

        var now = _time.GetUtcNow();
        if (file is not null && !string.IsNullOrEmpty(file.State)
            && (requested is null || DateTimeOffset.FromUnixTimeSeconds(file.UpdatedAt) >= requested.Value.AddSeconds(-1)))
        {
            return file;
        }

        if (requested is not null && now - requested.Value > RequestGrace)
        {
            return new InstallStatusFile { State = InstallStatusFile.Failed };
        }

        return null;
    }

    /// <summary>An install that is running (or just finished) when the page opens, for a page that was reloaded.</summary>
    public InstallStatusFile? Running()
    {
        var file = InstallStatusFile.Read(_paths.StatusFile);
        if (file is null)
        {
            return null;
        }

        var age = _time.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(file.UpdatedAt);
        return (file.IsActive && age <= Alive) || file.State == InstallStatusFile.Done ? file : null;
    }

    /// <summary>OK on the success screen. Only does anything once status.json says done.</summary>
    public bool RequestReboot()
    {
        try
        {
            Directory.CreateDirectory(_paths.RunDir);
            AtomicFile.Write(_paths.RebootRequestFile, "reboot\n");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
