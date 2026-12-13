using System.Diagnostics;
using System.Globalization;
using System.Text;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Apps;

/// <summary>What one run of the probe program inside Plex's sandbox said.</summary>
public readonly record struct VaapiProbeResult(int ExitCode, string Output, bool TimedOut)
{
    public bool Ok => !TimedOut && ExitCode == 0;
}

/// <summary>Runs a program to the end (or the timeout) and returns its exit code and output. Never throws.</summary>
public delegate Task<VaapiProbeResult> VaapiProbeRunner(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken ct);

/// <summary>
/// Intel video decoding for Plex on chips the Plex flatpak's own driver is too old for (0.6.43, PC images only).
///
/// Plex's runtime (org.freedesktop.Platform 23.08) carries libva 2.19 and intel-media-driver 23.4.4, which does not know Arrow Lake
/// (Intel Core Ultra 200). PC images therefore carry a newer iHD built against that same libva (image/vaapi/, in
/// <see cref="BundleDir"/>) and a small probe program built next to it. Before every Plex start <see cref="ChooseAsync"/> asks, inside
/// Plex's own sandbox: does the stock driver start on the render node mpv uses? If so nothing changes. Only if it does not, and the
/// bundled driver does, Plex is started with LIBVA_DRIVER_NAME / LIBVA_DRIVERS_PATH pointing at the copy of the bundle in Plex's data
/// folder (a flatpak sandbox cannot see /usr). When both fail, or the GPU is not Intel, or there is no bundle (Pi images), Plex is
/// started exactly as before. Every failure of this class means "as before", never a failed start.
/// </summary>
public sealed class PlexVaapi
{
    /// <summary>Where PC images carry the driver bundle (image/vaapi/build.sh lays it out).</summary>
    public const string BundleDir = "/usr/lib/couchbox/vaapi";

    /// <summary>The render node mpv opens first, and so the one the probe opens.</summary>
    public const string RenderNode = "/dev/dri/renderD128";

    public const string DriverName = "iHD";
    public const string ProbeFile = "vaprobe";
    public const string ManifestFile = "MANIFEST";
    public const string DriverFile = "iHD_drv_video.so";
    public const string GmmFile = "libigdgmm.so.12";
    public const string StatusFile = "status.txt";

    /// <summary>Intel's PCI vendor id, as /sys prints it.</summary>
    public const string IntelVendor = "0x8086";

    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);

    private static readonly string DriverPath = Path.Combine("dri", DriverFile);
    private static readonly string GmmPath = Path.Combine("dri", GmmFile);
    private static readonly string[] BundleFiles = [DriverPath, GmmPath, ProbeFile, ManifestFile];

    private readonly AppsPaths _apps;
    private readonly VaapiProbeRunner _run;
    private readonly string _bundle;
    private readonly Func<string?> _renderVendor;
    private readonly Action<string> _log;

    public PlexVaapi(AppsPaths apps, VaapiProbeRunner? run = null, string? bundleDir = null, Func<string?>? renderVendor = null, Action<string>? log = null)
    {
        _apps = apps;
        _run = run ?? RunProcess;
        _bundle = bundleDir ?? BundleDir;
        _renderVendor = renderVendor ?? DefaultRenderVendor;
        _log = log ?? (_ => { });
    }

    /// <summary>The copy of the bundle Plex's sandbox can see: under the app's data folder.</summary>
    public static string TargetDir(AppsPaths apps) => Path.Combine(PlexApp.DataRoot(apps), "vaapi");

    public static string DriversDir(AppsPaths apps) => Path.Combine(TargetDir(apps), "dri");

    /// <summary>The two variables that make libva in Plex's sandbox load the bundled driver and nothing else.</summary>
    public static string[] EnvArgs(AppsPaths apps) =>
    [
        "--env=LIBVA_DRIVER_NAME=" + DriverName,
        "--env=LIBVA_DRIVERS_PATH=" + DriversDir(apps),
    ];

    /// <summary>
    /// The probe in Plex's sandbox: the same installation, app and library path as the real start; <paramref name="bundled"/> adds the
    /// two driver variables. Without them libva searches the runtime's own folders, as Plex does.
    /// </summary>
    public static string[] ProbeArgs(AppsPaths apps, bool bundled)
    {
        var args = new List<string>
        {
            "run",
            FlatpakCommands.Installation,
            "--command=" + Path.Combine(TargetDir(apps), ProbeFile),
            "--env=LD_LIBRARY_PATH=/app/lib/:/app",
            "--env=LC_ALL=C.UTF-8",
        };
        if (bundled)
        {
            args.AddRange(EnvArgs(apps));
        }

        args.Add(PlexApp.AppId);
        args.Add(RenderNode);
        return [.. args];
    }

    /// <summary>True when the bundled driver should be used for this Plex start. Never throws (except when cancelled).</summary>
    public async Task<bool> ChooseAsync(IReadOnlyDictionary<string, string> environment, bool setprivPresent, CancellationToken ct)
    {
        string verdict;
        var use = false;
        try
        {
            (use, verdict) = await DecideAsync(environment, setprivPresent, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            verdict = $"video decoding: the check could not run ({e.GetType().Name}); Plex starts as before";
        }

        _log("couchbox-plex: " + verdict);
        WriteStatus(verdict);
        return use;
    }

    private async Task<(bool Use, string Verdict)> DecideAsync(IReadOnlyDictionary<string, string> environment, bool setprivPresent, CancellationToken ct)
    {
        if (!BundleComplete(_bundle))
        {
            return (false, "video decoding: no bundled driver in this image; Plex starts as before");
        }

        var vendor = _renderVendor();
        if (vendor is null)
        {
            return (false, "video decoding: no render device; Plex starts as before");
        }

        if (!string.Equals(vendor, IntelVendor, StringComparison.OrdinalIgnoreCase))
        {
            return (false, "video decoding: the graphics chip is not Intel's; Plex starts as before");
        }

        if (!CopyBundle(out var copyProblem))
        {
            return (false, $"video decoding: could not place the driver bundle ({copyProblem}); Plex starts as before");
        }

        var stock = await ProbeAsync(false, environment, setprivPresent, ct);
        if (stock.Ok)
        {
            return (false, $"video decoding: Plex's own driver works ({First(stock.Output)}); nothing changed");
        }

        var bundled = await ProbeAsync(true, environment, setprivPresent, ct);
        if (bundled.Ok)
        {
            return (true, $"video decoding: Plex's own driver failed ({Reason(stock)}); using the bundled Intel driver ({First(bundled.Output)})");
        }

        return (false, $"video decoding: neither Plex's own driver ({Reason(stock)}) nor the bundled one ({Reason(bundled)}) starts; Plex starts as before (software decoding)");
    }

    private Task<VaapiProbeResult> ProbeAsync(bool bundled, IReadOnlyDictionary<string, string> environment, bool setprivPresent, CancellationToken ct)
    {
        var (file, args) = GameLaunch.Command(GamePlayer.FlatpakBinary, ProbeArgs(_apps, bundled), setprivPresent);
        return _run(file, args, environment, ProbeTimeout, ct);
    }

    private static string Reason(VaapiProbeResult r) =>
        r.TimedOut ? "timed out" : First(r.Output) is { Length: > 0 } line ? line : $"exit {r.ExitCode.ToString(CultureInfo.InvariantCulture)}";

    private static string First(string text)
    {
        var line = text.Split('\n', 2)[0].Trim();
        if (line.Length > 160)
        {
            line = line[..160];
        }

        var clean = new StringBuilder();
        foreach (var c in line)
        {
            clean.Append(char.IsControl(c) ? '?' : c);
        }

        return clean.ToString();
    }

    public static bool BundleComplete(string bundle) => BundleFiles.All(f => File.Exists(Path.Combine(bundle, f)));

    /// <summary>
    /// Makes the data folder's copy match the image's bundle: copied when the MANIFEST differs or a file is missing or has another size.
    /// Each file is written beside the old one and renamed over it, so a start never sees half a file; the MANIFEST goes last.
    /// </summary>
    private bool CopyBundle(out string problem)
    {
        problem = "";
        try
        {
            var target = TargetDir(_apps);
            var manifest = File.ReadAllText(Path.Combine(_bundle, ManifestFile));
            var targetManifest = Path.Combine(target, ManifestFile);
            var current = BundleFiles.All(f => SameSize(Path.Combine(_bundle, f), Path.Combine(target, f))) && File.ReadAllText(targetManifest) == manifest;
            if (current)
            {
                return true;
            }

            Directory.CreateDirectory(Path.Combine(target, "dri"));
            foreach (var f in BundleFiles.Where(f => f != ManifestFile))
            {
                var dest = Path.Combine(target, f);
                var temp = dest + ".new";
                File.Copy(Path.Combine(_bundle, f), temp, overwrite: true);
                var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
                if (f != GmmPath)
                {
                    mode |= UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                }

                File.SetUnixFileMode(temp, mode);
                File.Move(temp, dest, overwrite: true);
            }

            AtomicFile.Write(targetManifest, manifest);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = e.GetType().Name;
            return false;
        }
    }

    private static bool SameSize(string a, string b) => File.Exists(b) && new FileInfo(a).Length == new FileInfo(b).Length;

    /// <summary>A one-line record next to the copied driver, for support: what the last Plex start decided and why.</summary>
    private void WriteStatus(string verdict)
    {
        try
        {
            // Only where the bundle was placed (an Intel render node): nothing is created for other computers.
            if (Directory.Exists(TargetDir(_apps)))
            {
                AtomicFile.Write(Path.Combine(TargetDir(_apps), StatusFile), verdict + "\n");
            }

        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Only a record; the start goes on.
        }
    }

    /// <summary>The PCI vendor of the render node mpv opens first (null when there is none).</summary>
    private static string? DefaultRenderVendor()
    {
        try
        {
            var vendor = Path.Combine("/sys/class/drm", Path.GetFileName(RenderNode), "device", "vendor");
            return File.Exists(RenderNode) && File.Exists(vendor) ? File.ReadAllText(vendor).Trim() : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task<VaapiProbeResult> RunProcess(string file, IReadOnlyList<string> args, IReadOnlyDictionary<string, string> environment, TimeSpan timeout, CancellationToken ct)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        foreach (var pair in environment)
        {
            info.Environment[pair.Key] = pair.Value;
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return new VaapiProbeResult(-1, "", false);
            }

            var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            _ = process.StandardError.ReadToEndAsync(CancellationToken.None);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                return new VaapiProbeResult(-1, "", true);
            }

            return new VaapiProbeResult(process.ExitCode, await stdout, false);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new VaapiProbeResult(-1, "", false);
        }
    }
}
