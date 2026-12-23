using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Apps;

/// <summary>What the Store pages talk to: the root helper over its socket, or an in-process fake.</summary>
public interface IAppsClient
{
    /// <summary>The helper's current job. Null when it can't be reached.</summary>
    Task<AppsJobStatus?> StatusAsync(CancellationToken ct = default);

    Task<AppsResult> InstallAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Downloads only the app's own screens for an app that is already installed (no emulator, program or version change).
    /// Used to bring back the screens of an app whose built-in copy is no longer in the image.
    /// </summary>
    Task<AppsResult> InstallScreensAsync(string id, CancellationToken ct = default) => InstallAsync(id, ct);

    /// <summary>Installs (or updates to) the beta build of an app the list offers one for (0.6.66).</summary>
    Task<AppsResult> InstallBetaAsync(string id, CancellationToken ct = default) => Task.FromResult(AppsResult.Fail(AppsCodes.Failed, "Not available."));

    /// <summary>"Go back to the stable version": puts the app on the stable version the list names and takes the newer (beta) copy away.</summary>
    Task<AppsResult> ReturnToStableAsync(string id, CancellationToken ct = default) => Task.FromResult(AppsResult.Fail(AppsCodes.Failed, "Not available."));

    /// <summary>Turns "Include beta apps" on or off (the helper keeps it on the data partition).</summary>
    Task<AppsResult> SetIncludeBetaAsync(bool on, CancellationToken ct = default) => Task.FromResult(AppsResult.Fail(AppsCodes.Failed, "Not available."));

    Task<AppsResult> RemoveAsync(string id, CancellationToken ct = default);

    /// <summary>Asks the helper to look for a newer Store list. Returns at once; the helper does it in the background.</summary>
    Task RefreshFeedAsync(CancellationToken ct = default);

    /// <summary>Asks the helper to restart the launcher (not the box) so it opens the app pieces now on disk.</summary>
    Task<AppsResult> RestartLauncherAsync(CancellationToken ct = default);
}

/// <summary>What the Settings Restart screens (TV and web) talk to: the root helper's clean reboot of the whole box.</summary>
public interface IRebootClient
{
    /// <summary>Asks the helper to restart the box. Success means it has agreed and will restart in a moment; Busy means an update or install is running.</summary>
    Task<AppsResult> RebootAsync(CancellationToken ct = default);
}

/// <summary>What the Tailscale page talks to: the root helper over the same socket, or a fake. Every call has its own time limit.</summary>
public interface ITailscaleClient
{
    /// <summary>The helper's view of Tailscale. Null when the helper can't be reached.</summary>
    Task<TailscaleStatus?> StatusAsync(CancellationToken ct = default);

    Task<AppsResult> SignInAsync(CancellationToken ct = default);

    Task<AppsResult> CancelSignInAsync(CancellationToken ct = default);

    Task<AppsResult> SetOnAsync(bool on, CancellationToken ct = default);

    Task<AppsResult> SignOutAsync(CancellationToken ct = default);

    Task<AppsResult> SetWebDoorAsync(bool on, CancellationToken ct = default);
}

public sealed class SocketAppsClient : IAppsClient, ITailscaleClient, IRebootClient
{
    private readonly string _socketPath;

    public SocketAppsClient(AppsPaths? paths = null) => _socketPath = (paths ?? AppsPaths.Default).SocketPath;

    public async Task<AppsJobStatus?> StatusAsync(CancellationToken ct = default) =>
        (await CallAsync(new AppsRequest("status"), TimeSpan.FromSeconds(8), ct))?.Status;

    public async Task<AppsResult> InstallAsync(string id, CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("install", id), TimeSpan.FromSeconds(40), ct) ?? Unavailable();

    public async Task<AppsResult> InstallBetaAsync(string id, CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("install", id, Channel: Catalog.BetaChannel), TimeSpan.FromSeconds(40), ct) ?? Unavailable();

    public async Task<AppsResult> ReturnToStableAsync(string id, CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("return-to-stable", id), TimeSpan.FromSeconds(40), ct) ?? Unavailable();

    public async Task<AppsResult> SetIncludeBetaAsync(bool on, CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("beta-switch", On: on), TimeSpan.FromSeconds(10), ct) ?? Unavailable();

    public async Task<AppsResult> InstallScreensAsync(string id, CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("install", id, ScreensOnly: true), TimeSpan.FromSeconds(40), ct) ?? Unavailable();

    public async Task<AppsResult> RemoveAsync(string id, CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("remove", id), TimeSpan.FromSeconds(20), ct) ?? Unavailable();

    public async Task RefreshFeedAsync(CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("refresh"), TimeSpan.FromSeconds(8), ct);

    public async Task<AppsResult> RestartLauncherAsync(CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("restart-launcher"), TimeSpan.FromSeconds(10), ct) ?? Unavailable();

    public async Task<AppsResult> RebootAsync(CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("reboot"), TimeSpan.FromSeconds(10), ct) ?? AppsResult.Fail(AppsCodes.Failed, AppsSentences.CouldNotRestart);

    async Task<TailscaleStatus?> ITailscaleClient.StatusAsync(CancellationToken ct) =>
        (await CallAsync(new AppsRequest("ts-status"), TimeSpan.FromSeconds(15), ct))?.Tailscale;

    async Task<AppsResult> ITailscaleClient.SignInAsync(CancellationToken ct) =>
        await CallAsync(new AppsRequest("ts-signin"), TimeSpan.FromSeconds(50), ct) ?? Unavailable();

    async Task<AppsResult> ITailscaleClient.CancelSignInAsync(CancellationToken ct) =>
        await CallAsync(new AppsRequest("ts-cancel"), TimeSpan.FromSeconds(20), ct) ?? Unavailable();

    async Task<AppsResult> ITailscaleClient.SetOnAsync(bool on, CancellationToken ct) =>
        await CallAsync(new AppsRequest(on ? "ts-on" : "ts-off"), TimeSpan.FromSeconds(60), ct) ?? Unavailable();

    async Task<AppsResult> ITailscaleClient.SignOutAsync(CancellationToken ct) =>
        await CallAsync(new AppsRequest("ts-signout"), TimeSpan.FromSeconds(40), ct) ?? Unavailable();

    async Task<AppsResult> ITailscaleClient.SetWebDoorAsync(bool on, CancellationToken ct) =>
        await CallAsync(new AppsRequest(on ? "ts-webdoor-on" : "ts-webdoor-off"), TimeSpan.FromSeconds(60), ct) ?? Unavailable();

    private static AppsResult Unavailable() => AppsResult.Fail(AppsCodes.Failed, AppsSentences.Unavailable);

    private async Task<AppsResult?> CallAsync(AppsRequest request, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), cts.Token);
            using var stream = new NetworkStream(socket, ownsSocket: false);
            var line = JsonSerializer.Serialize(request, AppsJson.Options) + "\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line), cts.Token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var response = await reader.ReadLineAsync(cts.Token);
            return string.IsNullOrWhiteSpace(response)
                ? null
                : JsonSerializer.Deserialize<AppsResult>(response, AppsJson.Options);
        }
        catch (Exception e) when (e is IOException or SocketException or JsonException or OperationCanceledException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// An in-process stand-in for the helper, for tests and screenshots without a box (COUCHBOX_APPS_MOCK=1).
/// A job moves through the four phases by itself, one step per <see cref="Step"/>.
/// </summary>
public sealed class MockAppsClient : IAppsClient, IRebootClient
{
    private readonly object _gate = new();
    private AppsJobStatus _status = AppsJobStatus.Idle;

    public bool Unreachable { get; set; }

    /// <summary>The next install or remove is refused with this result.</summary>
    public AppsResult? Refuse { get; set; }

    public List<string> Installed { get; } = [];

    public List<string> Removed { get; } = [];

    public int Refreshes { get; private set; }

    public int Restarts { get; private set; }

    public int Reboots { get; private set; }

    public Task<AppsResult> RebootAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (Unreachable)
            {
                return Task.FromResult(AppsResult.Fail(AppsCodes.Failed, AppsSentences.CouldNotRestart));
            }

            if (_status.State == AppsJobStates.Running)
            {
                return Task.FromResult(AppsResult.Fail(AppsCodes.Busy, AppsSentences.RestartBusy));
            }

            Reboots++;
            return Task.FromResult(AppsResult.Success(_status));
        }
    }

    public Task<AppsResult> RestartLauncherAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            Restarts++;
            return Task.FromResult(Unreachable ? AppsResult.Fail(AppsCodes.Failed, AppsSentences.Unavailable) : AppsResult.Success(_status));
        }
    }

    public Task RefreshFeedAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            Refreshes++;
        }

        return Task.CompletedTask;
    }

    public Task<AppsJobStatus?> StatusAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult<AppsJobStatus?>(Unreachable ? null : _status);
        }
    }

    public Task<AppsResult> InstallAsync(string id, CancellationToken ct = default) => Begin(AppsJobKinds.Install, id, AppsPhases.Downloading);

    public Task<AppsResult> RemoveAsync(string id, CancellationToken ct = default) => Begin(AppsJobKinds.Remove, id, AppsPhases.Removing);

    /// <summary>Ids asked for as a beta build, ids asked to go back to stable, and the last "Include beta apps" choice (0.6.66).</summary>
    public List<string> InstalledBeta { get; } = [];

    public List<string> ReturnedToStable { get; } = [];

    public bool? IncludeBeta { get; private set; }

    /// <summary>When set, "Include beta apps" is written here as the helper would (tests and the mock).</summary>
    public AppsPaths? BetaPaths { get; set; }

    public Task<AppsResult> InstallBetaAsync(string id, CancellationToken ct = default)
    {
        InstalledBeta.Add(id);
        return Begin(AppsJobKinds.Install, id, AppsPhases.Downloading);
    }

    public Task<AppsResult> ReturnToStableAsync(string id, CancellationToken ct = default)
    {
        ReturnedToStable.Add(id);
        return Begin(AppsJobKinds.Install, id, AppsPhases.Downloading);
    }

    public Task<AppsResult> SetIncludeBetaAsync(bool on, CancellationToken ct = default)
    {
        IncludeBeta = on;
        if (BetaPaths is not null)
        {
            BetaSwitch.Set(BetaPaths, on);
        }

        return Task.FromResult(Unreachable ? AppsResult.Fail(AppsCodes.Failed, AppsSentences.Unavailable) : AppsResult.Success(_status));
    }

    private Task<AppsResult> Begin(string job, string id, string phase)
    {
        lock (_gate)
        {
            if (Unreachable)
            {
                return Task.FromResult(AppsResult.Fail(AppsCodes.Failed, AppsSentences.Unavailable));
            }

            if (Refuse is { } refused)
            {
                return Task.FromResult(refused);
            }

            _status = new AppsJobStatus(AppsJobStates.Running, job, id, phase, 0);
            (job == AppsJobKinds.Install ? Installed : Removed).Add(id);
            return Task.FromResult(AppsResult.Success(_status));
        }
    }

    /// <summary>Set the phase and percent the page will see next.</summary>
    public void Step(string phase, int percent)
    {
        lock (_gate)
        {
            _status = _status with { Phase = phase, Percent = percent };
        }
    }

    public void Finish(bool ok)
    {
        lock (_gate)
        {
            _status = new AppsJobStatus(
                ok ? AppsJobStates.Done : AppsJobStates.Failed,
                _status.Job,
                _status.Id,
                null,
                ok ? 100 : 0,
                ok ? null : _status.Job == AppsJobKinds.Install ? AppsSentences.CouldNotInstall : AppsSentences.CouldNotRemove,
                DateTimeOffset.UtcNow);
        }
    }

    /// <summary>A job that is already running when the page opens.</summary>
    public void StartRunning(string job, string id, string phase, int percent)
    {
        lock (_gate)
        {
            _status = new AppsJobStatus(AppsJobStates.Running, job, id, phase, percent);
        }
    }
}

/// <summary>An in-process stand-in for the Tailscale half of the helper (COUCHBOX_APPS_MOCK=1, and the page tests).</summary>
public sealed class MockTailscaleClient : ITailscaleClient
{
    private readonly object _gate = new();

    public TailscaleStatus? Current { get; set; } = new(TailscaleStates.NotSignedIn);

    /// <summary>The next change is refused with this sentence.</summary>
    public string? Refuse { get; set; }

    public List<string> Calls { get; } = [];

    public int StatusCalls { get; private set; }

    public Task<TailscaleStatus?> StatusAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            StatusCalls++;
            return Task.FromResult(Current);
        }
    }

    public Task<AppsResult> SignInAsync(CancellationToken ct = default) => Change("sign-in", s =>
        new TailscaleStatus(TailscaleStates.Waiting, AuthUrl: "https://login.tailscale.com/a/abc123", Qr: TailscaleSignIn.QrPrefix + "iVBORw0KGgo=", WebDoor: s.WebDoor));

    public Task<AppsResult> CancelSignInAsync(CancellationToken ct = default) => Change("cancel", s => new TailscaleStatus(TailscaleStates.NotSignedIn, WebDoor: s.WebDoor));

    public Task<AppsResult> SetOnAsync(bool on, CancellationToken ct = default) =>
        Change(on ? "on" : "off", s => s with { State = on ? TailscaleStates.SignedIn : TailscaleStates.Off });

    public Task<AppsResult> SignOutAsync(CancellationToken ct = default) => Change("sign-out", _ => new TailscaleStatus(TailscaleStates.NotSignedIn));

    public Task<AppsResult> SetWebDoorAsync(bool on, CancellationToken ct = default) =>
        Change(on ? "web-on" : "web-off", s => s with { WebDoor = on });

    private Task<AppsResult> Change(string call, Func<TailscaleStatus, TailscaleStatus> change)
    {
        lock (_gate)
        {
            Calls.Add(call);
            if (Refuse is { } sentence)
            {
                return Task.FromResult(AppsResult.Fail(AppsCodes.Failed, sentence));
            }

            Current = change(Current ?? new TailscaleStatus(TailscaleStates.NotSignedIn));
            return Task.FromResult(AppsResult.WithTailscale(Current));
        }
    }
}
