using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Network;

/// <summary>What the Network page talks to: the root service over its socket, or an in-process fake.</summary>
public interface INetClient
{
    /// <summary>Null when the network service can't be reached.</summary>
    Task<NetStatus?> GetStatusAsync(CancellationToken ct = default);

    Task<WifiScan> ScanAsync(string? interfaceName, CancellationToken ct = default);

    Task<NetResult> ConnectAsync(string? interfaceName, string ssid, string? password, CancellationToken ct = default);

    Task<NetResult> ForgetAsync(string? interfaceName, string ssid, CancellationToken ct = default);

    /// <summary>Automatic, or Manual with the typed values (checked again by the service).</summary>
    Task<NetResult> SetAsync(string interfaceName, ConnectionMode mode, ManualFields? manual, CancellationToken ct = default);

    /// <summary>"Keep these settings".</summary>
    Task<NetResult> ConfirmAsync(CancellationToken ct = default);
}

public sealed class SocketNetClient : INetClient
{
    public const string Unavailable = "Network settings aren't available right now.";

    private readonly string _socketPath;

    public SocketNetClient(NetPaths? paths = null) => _socketPath = (paths ?? NetPaths.Default).SocketPath;

    public async Task<NetStatus?> GetStatusAsync(CancellationToken ct = default) =>
        await CallAsync<NetStatus>(new NetRequest("status"), TimeSpan.FromSeconds(8), ct);

    public async Task<WifiScan> ScanAsync(string? interfaceName, CancellationToken ct = default) =>
        await CallAsync<WifiScan>(new NetRequest("scan", interfaceName), TimeSpan.FromSeconds(25), ct)
        ?? new WifiScan(false, []);

    public Task<NetResult> ConnectAsync(string? interfaceName, string ssid, string? password, CancellationToken ct = default) =>
        ResultAsync(new NetRequest("connect", interfaceName, ssid, password), TimeSpan.FromSeconds(70), ct);

    public Task<NetResult> ForgetAsync(string? interfaceName, string ssid, CancellationToken ct = default) =>
        ResultAsync(new NetRequest("forget", interfaceName, ssid), TimeSpan.FromSeconds(20), ct);

    public Task<NetResult> SetAsync(string interfaceName, ConnectionMode mode, ManualFields? manual, CancellationToken ct = default) =>
        ResultAsync(
            new NetRequest(
                "set",
                interfaceName,
                Mode: mode == ConnectionMode.Manual ? "manual" : "automatic",
                Address: manual?.Address,
                Mask: manual?.Mask,
                Gateway: manual?.Gateway,
                Dns1: manual?.Dns1,
                Dns2: manual?.Dns2),
            TimeSpan.FromSeconds(30),
            ct);

    public Task<NetResult> ConfirmAsync(CancellationToken ct = default) =>
        ResultAsync(new NetRequest("confirm"), TimeSpan.FromSeconds(10), ct);

    private async Task<NetResult> ResultAsync(NetRequest request, TimeSpan timeout, CancellationToken ct) =>
        await CallAsync<NetResult>(request, timeout, ct) ?? NetResult.Fail(NetCodes.Failed, Unavailable);

    private async Task<T?> CallAsync<T>(NetRequest request, TimeSpan timeout, CancellationToken ct)
        where T : class
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), cts.Token);
            using var stream = new NetworkStream(socket, ownsSocket: false);
            var line = JsonSerializer.Serialize(request, NetJson.Options) + "\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line), cts.Token);

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var response = await reader.ReadLineAsync(cts.Token);
            return string.IsNullOrWhiteSpace(response)
                ? null
                : JsonSerializer.Deserialize<T>(response, NetJson.Options);
        }
        catch (Exception e) when (e is IOException or SocketException or JsonException or OperationCanceledException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
