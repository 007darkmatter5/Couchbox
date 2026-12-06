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

    Task<AppsResult> RemoveAsync(string id, CancellationToken ct = default);

    /// <summary>Asks the helper to look for a newer Store list. Returns at once; the helper does it in the background.</summary>
    Task RefreshFeedAsync(CancellationToken ct = default);
}

public sealed class SocketAppsClient : IAppsClient
{
    private readonly string _socketPath;

    public SocketAppsClient(AppsPaths? paths = null) => _socketPath = (paths ?? AppsPaths.Default).SocketPath;

    public async Task<AppsJobStatus?> StatusAsync(CancellationToken ct = default) =>
        (await CallAsync(new AppsRequest("status"), TimeSpan.FromSeconds(8), ct))?.Status;

    public async Task<AppsResult> InstallAsync(string id, CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("install", id), TimeSpan.FromSeconds(40), ct) ?? Unavailable();

    public async Task<AppsResult> RemoveAsync(string id, CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("remove", id), TimeSpan.FromSeconds(20), ct) ?? Unavailable();

    public async Task RefreshFeedAsync(CancellationToken ct = default) =>
        await CallAsync(new AppsRequest("refresh"), TimeSpan.FromSeconds(8), ct);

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
public sealed class MockAppsClient : IAppsClient
{
    private readonly object _gate = new();
    private AppsJobStatus _status = AppsJobStatus.Idle;

    public bool Unreachable { get; set; }

    /// <summary>The next install or remove is refused with this result.</summary>
    public AppsResult? Refuse { get; set; }

    public List<string> Installed { get; } = [];

    public List<string> Removed { get; } = [];

    public int Refreshes { get; private set; }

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
