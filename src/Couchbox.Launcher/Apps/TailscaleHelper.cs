using Couchbox.Launcher.Web;

namespace Couchbox.Launcher.Apps;

public sealed record TailscaleTimings
{
    /// <summary>How long a sign-in may take to print its address.</summary>
    public TimeSpan AddressWait { get; init; } = TimeSpan.FromSeconds(12);

    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Running but unable to reach Tailscale's servers for this long means "can't reach".</summary>
    public TimeSpan UnreachableGrace { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a sign-in waits for a stopped Tailscale to start answering.</summary>
    public TimeSpan DaemonWait { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan StatusTimeout { get; init; } = TimeSpan.FromSeconds(8);

    public TimeSpan UpTimeout { get; init; } = TimeSpan.FromSeconds(20);

    public TimeSpan LogoutTimeout { get; init; } = TimeSpan.FromSeconds(15);
}

public static class TailscaleSentences
{
    public const string DidNotWork = "That didn't work. Try again.";
    public const string NotReady = "Tailscale isn't ready yet. Try again in a moment.";
    public const string NotInstalled = "Tailscale isn't installed.";
}

/// <summary>
/// The root half of Tailscale: every <c>tailscale</c> call is made here, as root, with fixed arguments, a socket in
/// /run/couchbox-app-tailscale and a time limit. The launcher user never runs it and nothing from the feed or the
/// TV reaches a command line, except the box name (letters, digits and hyphens).
/// </summary>
public sealed class TailscaleHelper
{
    public const string AppId = "tailscale";
    public const string SignInUnit = "couchbox-tailscale-signin";

    private readonly IAppsSystem _system;
    private readonly AppsPaths _paths;
    private readonly Action<string> _log;
    private readonly TimeProvider _time;
    private readonly Func<string?> _hostName;
    private readonly TailscaleTimings _timings;
    private readonly SemaphoreSlim _changes = new(1, 1);
    private DateTimeOffset? _unreachableSince;

    public TailscaleHelper(IAppsSystem system, AppsPaths paths, Action<string> log, TimeProvider time, Func<string?>? hostName = null, TailscaleTimings? timings = null)
    {
        _system = system;
        _paths = paths;
        _log = log;
        _time = time;
        _hostName = hostName ?? (() => new HostNameSource().Current());
        _timings = timings ?? new TailscaleTimings();
    }

    // ---- where things are -----------------------------------------------------------------

    private string AppRoot => Path.Combine(_paths.SystemDir, AppId);

    public string WebDoorFlag => Path.Combine(AppRoot, "web-door");

    private string Cli => Path.Combine(SystemUnit.AppDir(_paths, AppId), "tailscale");

    private string RunDir => Path.Combine(_paths.SystemRunRoot, "couchbox-app-" + AppId);

    public string Socket => Path.Combine(RunDir, "tailscaled.sock");

    public string SignInFile => Path.Combine(RunDir, "signin.json");

    public bool Installed => InstalledStore.Read(_paths).Any(a => a.Id == AppId && a.Kind == Catalog.SystemKind) && File.Exists(Cli);

    // ---- running things -------------------------------------------------------------------

    private async Task<Network.CommandResult> CliAsync(string[] args, TimeSpan timeout, string step)
    {
        var result = await _system.RunAsync(Cli, args, timeout, CancellationToken.None);
        _log($"couchbox-apps: tailscale {step} exit={result.ExitCode}");
        return result;
    }

    private async Task<bool> SystemctlOkAsync(string step, params string[] args)
    {
        var result = await _system.RunAsync(SystemUnit.Binary, args, TimeSpan.FromSeconds(30), CancellationToken.None);
        _log($"couchbox-apps: tailscale {step} exit={result.ExitCode}");
        return result.Ok;
    }

    private Task<bool> SignInRunningAsync() => SystemctlOkAsync("sign-in unit check", "is-active", "--quiet", SignInUnit + ".service");

    private async Task StopSignInAsync()
    {
        await SystemctlOkAsync("stop sign-in", "stop", SignInUnit + ".service");
        TryDeleteFile(SignInFile);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>/dev/net/tun has to exist for tailscaled to make tailscale0. A best effort; the image also loads the module at boot.</summary>
    public async Task EnsureTunAsync()
    {
        try
        {
            if (!File.Exists(_paths.TunDevice))
            {
                var result = await _system.RunAsync("/usr/sbin/modprobe", ["tun"], TimeSpan.FromSeconds(15), CancellationToken.None);
                _log($"couchbox-apps: tailscale modprobe tun exit={result.ExitCode}");
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale modprobe failed: {e.GetType().Name}");
        }
    }

    /// <summary>Opens or closes the tailnet ports from what is installed and switched on. Never throws.</summary>
    public async Task RefreshFirewallAsync()
    {
        try
        {
            var result = await _system.RunAsync(_paths.TailnetFirewallScript, [], TimeSpan.FromSeconds(30), CancellationToken.None);
            _log($"couchbox-apps: tailscale firewall exit={result.ExitCode}");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale firewall failed: {e.GetType().Name}");
        }
    }

    // ---- status ---------------------------------------------------------------------------

    public async Task<TailscaleStatus> StatusAsync()
    {
        var webDoor = File.Exists(WebDoorFlag);
        try
        {
            if (!Installed)
            {
                return TailscaleStatus.NotInstalled;
            }

            var result = await CliAsync(TailscaleFlags.Status(Socket), _timings.StatusTimeout, "status");
            if (!result.Ok)
            {
                // The daemon is not answering yet (it just started), or it is not running at all.
                var running = await SystemctlOkAsync("daemon check", "is-active", "--quiet", SystemUnit.UnitName(AppId));
                return new TailscaleStatus(running ? TailscaleStates.Starting : TailscaleStates.Error, WebDoor: webDoor);
            }

            var reading = TailscaleParser.Read(result.Output, _time.GetUtcNow());
            var now = _time.GetUtcNow();
            if (TailscaleParser.Unreachable(reading))
            {
                _unreachableSince ??= now;
            }
            else
            {
                _unreachableSince = null;
            }

            var signInRunning = reading is { Backend: "NeedsLogin" } && await SignInRunningAsync();
            var status = TailscaleParser.Map(reading, signInRunning, _unreachableSince is { } since ? now - since : TimeSpan.Zero, _timings.UnreachableGrace);
            if (status.State == TailscaleStates.Waiting)
            {
                var seen = TailscaleSignIn.Parse(ReadSignInFile());
                var url = TailscaleSignIn.ValidAuthUrl(reading!.AuthUrl) ? reading.AuthUrl : seen.AuthUrl;
                status = status with { AuthUrl = url, Qr = url is not null && url == seen.AuthUrl ? seen.Qr : null };
            }

            return status with { WebDoor = webDoor };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale status failed: {e.GetType().Name}");
            return new TailscaleStatus(TailscaleStates.Error, WebDoor: webDoor);
        }
    }

    private string? ReadSignInFile()
    {
        try
        {
            var info = new FileInfo(SignInFile);
            return info.Exists && info.Length < 2 * TailscaleSignIn.MaxQrBytes ? File.ReadAllText(SignInFile) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // ---- sign in --------------------------------------------------------------------------

    public async Task<AppsResult> SignInAsync()
    {
        await _changes.WaitAsync();
        try
        {
            var before = await StatusAsync();
            if (before.State == TailscaleStates.Error)
            {
                before = await StartDaemonAsync();
            }

            switch (before.State)
            {
                case TailscaleStates.NotInstalled:
                    return AppsResult.Fail(AppsCodes.Invalid, TailscaleSentences.NotInstalled);
                case TailscaleStates.Starting or TailscaleStates.Error:
                    return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.NotReady);
                case TailscaleStates.SignedIn or TailscaleStates.Off or TailscaleStates.CantReach:
                    return AppsResult.WithTailscale(before);
            }

            // A new sign-in replaces an older one.
            await StopSignInAsync();
            Directory.CreateDirectory(RunDir);
            var run = await _system.RunAsync(
                "/usr/bin/systemd-run",
                [
                    "--quiet",
                    "--unit=" + SignInUnit,
                    "--collect",
                    "--property=RuntimeMaxSec=600",
                    "--property=UMask=0077",
                    "--property=StandardOutput=truncate:" + SignInFile,
                    "--property=StandardError=null",
                    "--",
                    Cli,
                    .. TailscaleFlags.SignIn(Socket, TailscaleFlags.Hostname(_hostName())),
                ],
                TimeSpan.FromSeconds(30),
                CancellationToken.None);
            _log($"couchbox-apps: tailscale start sign-in exit={run.ExitCode}");
            if (!run.Ok)
            {
                return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
            }

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            TailscaleSignIn.Output seen;
            do
            {
                await Task.Delay(_timings.Poll);
                seen = TailscaleSignIn.Parse(ReadSignInFile());
            }
            while (seen.AuthUrl is null && seen.Backend != "Running" && System.Diagnostics.Stopwatch.GetElapsedTime(started) < _timings.AddressWait && await SignInRunningAsync());

            if (seen.AuthUrl is null || seen.Qr is null)
            {
                // Nothing usable: no address, no picture, or one that does not look right.
                await StopSignInAsync();
                return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
            }

            await CliAsync(TailscaleFlags.NoAutoUpdate(Socket), TimeSpan.FromSeconds(10), "no auto update");
            return AppsResult.WithTailscale(await StatusAsync());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale sign-in failed: {e.GetType().Name}");
            return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
        }
        finally
        {
            _changes.Release();
        }
    }

    /// <summary>Tailscale is not running: start its unit and wait a little for it to answer. Returns the status afterwards.</summary>
    private async Task<TailscaleStatus> StartDaemonAsync()
    {
        await SystemctlOkAsync("start daemon", "start", SystemUnit.UnitName(AppId));
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        TailscaleStatus status;
        do
        {
            await Task.Delay(_timings.Poll);
            status = await StatusAsync();
        }
        while (status.State is TailscaleStates.Error or TailscaleStates.Starting && System.Diagnostics.Stopwatch.GetElapsedTime(started) < _timings.DaemonWait);

        return status;
    }

    public async Task<AppsResult> CancelSignInAsync()
    {
        await _changes.WaitAsync();
        try
        {
            await StopSignInAsync();
            return AppsResult.WithTailscale(await StatusAsync());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale cancel failed: {e.GetType().Name}");
            return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
        }
        finally
        {
            _changes.Release();
        }
    }

    // ---- on, off, sign out ----------------------------------------------------------------

    public async Task<AppsResult> SetOnAsync(bool on)
    {
        await _changes.WaitAsync();
        try
        {
            if (!Installed)
            {
                return AppsResult.Fail(AppsCodes.Invalid, TailscaleSentences.NotInstalled);
            }

            if (on)
            {
                var name = TailscaleFlags.Hostname(_hostName());
                var up = await CliAsync(TailscaleFlags.On(Socket, name), _timings.UpTimeout, "up");
                if (!up.Ok)
                {
                    // Settings that differ from what "up" remembers are refused without --reset; ours are always the same set.
                    up = await CliAsync(TailscaleFlags.OnWithReset(Socket, name), _timings.UpTimeout, "up again");
                }

                if (!up.Ok)
                {
                    return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
                }

                await CliAsync(TailscaleFlags.NoAutoUpdate(Socket), TimeSpan.FromSeconds(10), "no auto update");
            }
            else if (!(await CliAsync(TailscaleFlags.Down(Socket), TimeSpan.FromSeconds(15), "down")).Ok)
            {
                return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
            }

            return AppsResult.WithTailscale(await StatusAsync());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale on/off failed: {e.GetType().Name}");
            return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
        }
        finally
        {
            _changes.Release();
        }
    }

    /// <summary>Closes the web door first (that can't fail), then deletes this box's key at Tailscale.</summary>
    public async Task<AppsResult> SignOutAsync()
    {
        await _changes.WaitAsync();
        try
        {
            if (!Installed)
            {
                return AppsResult.Fail(AppsCodes.Invalid, TailscaleSentences.NotInstalled);
            }

            await CloseWebDoorAsync();
            await StopSignInAsync();
            var result = await CliAsync(TailscaleFlags.Logout(Socket), _timings.LogoutTimeout, "logout");
            if (!result.Ok)
            {
                return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
            }

            return AppsResult.WithTailscale(await StatusAsync());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale sign-out failed: {e.GetType().Name}");
            return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
        }
        finally
        {
            _changes.Release();
        }
    }

    /// <summary>Before Remove: sign out as well as we can (15 s), stop the sign-in, delete the web-door flag. Never throws.</summary>
    public async Task BeforeRemoveAsync()
    {
        try
        {
            await CloseWebDoorAsync();
            await StopSignInAsync();
            if (Installed)
            {
                await CliAsync(TailscaleFlags.Logout(Socket), _timings.LogoutTimeout, "logout before remove");
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale sign-out before remove failed: {e.GetType().Name}");
        }
    }

    // ---- the web door switch --------------------------------------------------------------

    public async Task<AppsResult> SetWebDoorAsync(bool on)
    {
        await _changes.WaitAsync();
        try
        {
            if (!Installed)
            {
                return AppsResult.Fail(AppsCodes.Invalid, TailscaleSentences.NotInstalled);
            }

            if (on)
            {
                Directory.CreateDirectory(AppRoot);
                Network.AtomicFile.Write(WebDoorFlag, "on\n", InstalledStore.FileMode);
            }
            else
            {
                TryDeleteFile(WebDoorFlag);
            }

            await RefreshFirewallAsync();
            return AppsResult.WithTailscale(await StatusAsync());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: tailscale web door failed: {e.GetType().Name}");
            return AppsResult.Fail(AppsCodes.Failed, TailscaleSentences.DidNotWork);
        }
        finally
        {
            _changes.Release();
        }
    }

    private async Task CloseWebDoorAsync()
    {
        TryDeleteFile(WebDoorFlag);
        await RefreshFirewallAsync();
    }
}
