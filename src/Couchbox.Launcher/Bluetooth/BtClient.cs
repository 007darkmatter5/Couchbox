using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>
/// What the Bluetooth page talks to: the root helper over its socket, or an in-process fake. Every answer is null
/// when the helper can't be reached, or when the request does not make sense right now (no session, no code to answer).
/// </summary>
public interface IBtClient
{
    Task<BtStatusInfo?> StatusAsync(CancellationToken ct = default);

    /// <summary>The paired devices, with whether the radio is ready and whether sound is installed.</summary>
    Task<BtList?> ListAsync(CancellationToken ct = default);

    /// <summary>Starts looking for devices (pairing mode on, for at most 120 s).</summary>
    Task<BtPairingState?> StartPairingAsync(CancellationToken ct = default);

    /// <summary>The session as it is now. The page asks about once a second; the helper drops the session if it stops.</summary>
    Task<BtPairingState?> PairingStatusAsync(CancellationToken ct = default);

    /// <summary>Pair with one of the devices from the found list.</summary>
    Task<BtPairingState?> PairAsync(string id, CancellationToken ct = default);

    /// <summary>Answer "Does the device show this number?".</summary>
    Task<BtPairingState?> ConfirmAsync(bool yes, CancellationToken ct = default);

    /// <summary>Ends the session (also clears a finished one). Safe to send when nothing is running.</summary>
    Task<BtPairingState?> CancelAsync(CancellationToken ct = default);

    Task<bool> ForgetAsync(string id, CancellationToken ct = default);
}

public sealed class SocketBtClient : IBtClient
{
    private readonly string _socketPath;

    public SocketBtClient(BtPaths? paths = null) => _socketPath = (paths ?? BtPaths.Default).SocketPath;

    public async Task<BtStatusInfo?> StatusAsync(CancellationToken ct = default) =>
        await CallAsync(new BtRequest("status"), TimeSpan.FromSeconds(8), ct) is { Ok: true } r
            ? new BtStatusInfo(r.Present ?? false, r.Ready ?? false, r.AudioReady ?? false)
            : null;

    public async Task<BtList?> ListAsync(CancellationToken ct = default) =>
        await CallAsync(new BtRequest("list"), TimeSpan.FromSeconds(8), ct) is { Ok: true } r
            ? new BtList(r.Ready ?? false, r.AudioReady ?? false, r.Devices ?? [])
            : null;

    public Task<BtPairingState?> StartPairingAsync(CancellationToken ct = default) =>
        PairingAsync(new BtRequest("startPairing"), TimeSpan.FromSeconds(10), ct);

    public Task<BtPairingState?> PairingStatusAsync(CancellationToken ct = default) =>
        PairingAsync(new BtRequest("pairingStatus"), TimeSpan.FromSeconds(5), ct);

    public Task<BtPairingState?> PairAsync(string id, CancellationToken ct = default) =>
        PairingAsync(new BtRequest("pair", Id: id), TimeSpan.FromSeconds(10), ct);

    public Task<BtPairingState?> ConfirmAsync(bool yes, CancellationToken ct = default) =>
        PairingAsync(new BtRequest("confirm", Answer: yes ? "yes" : "no"), TimeSpan.FromSeconds(8), ct);

    public Task<BtPairingState?> CancelAsync(CancellationToken ct = default) =>
        PairingAsync(new BtRequest("cancel"), TimeSpan.FromSeconds(10), ct);

    public async Task<bool> ForgetAsync(string id, CancellationToken ct = default) =>
        await CallAsync(new BtRequest("forget", Id: id), TimeSpan.FromSeconds(15), ct) is { Ok: true };

    private async Task<BtPairingState?> PairingAsync(BtRequest request, TimeSpan timeout, CancellationToken ct) =>
        await CallAsync(request, timeout, ct) is { Ok: true, Pairing: { } state } ? state : null;

    private async Task<BtResponse?> CallAsync(BtRequest request, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), cts.Token);
            using var stream = new NetworkStream(socket, ownsSocket: false);
            var line = JsonSerializer.Serialize(request, BtJson.Options) + "\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line), cts.Token);

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var response = await reader.ReadLineAsync(cts.Token);
            return string.IsNullOrWhiteSpace(response)
                ? null
                : JsonSerializer.Deserialize<BtResponse>(response, BtJson.Options);
        }
        catch (Exception e) when (e is IOException or SocketException or JsonException or OperationCanceledException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
