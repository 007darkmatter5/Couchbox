using System.Diagnostics;

namespace Couchbox.Launcher.Bluetooth;

public enum BtPairOutcome
{
    Paired,

    /// <summary>The device or the person said no (or the code did not match).</summary>
    Refused,
    Failed,

    /// <summary>The radio said it timed out waiting for the other side.</summary>
    TimedOut,

    /// <summary>The device is gone (it stopped advertising, or was removed).</summary>
    NotFound,

    /// <summary>No adapter, or it is not ready.</summary>
    NoRadio,
}

/// <summary>
/// What BlueZ calls on our Agent1 while a pairing is going on. <see cref="BluetoothCore"/> implements it and
/// refuses everything unless a pairing session is running for that very device.
/// </summary>
public interface IBtAgent
{
    /// <summary>Legacy PIN wanted. Null refuses.</summary>
    Task<string?> RequestPinCodeAsync(string id);

    /// <summary>The device wants us to type a passkey. We cannot, so this refuses (null).</summary>
    Task<uint?> RequestPasskeyAsync(string id);

    Task DisplayPinCodeAsync(string id, string pin);

    Task DisplayPasskeyAsync(string id, uint passkey, ushort entered);

    Task<bool> RequestConfirmationAsync(string id, uint passkey);

    Task<bool> RequestAuthorizationAsync(string id);

    Task<bool> AuthorizeServiceAsync(string id, string uuid);
}

/// <summary>The only thing that touches BlueZ. Real: BluezAdapter. Tests and mock mode: in-process fakes.</summary>
public interface IBtAdapter
{
    /// <summary>The core hands over its agent once, before anything else.</summary>
    void SetAgent(IBtAgent agent);

    Task<BtAdapterInfo> GetInfoAsync(CancellationToken ct = default);

    Task PowerOnAsync(CancellationToken ct = default);

    Task SetPairableAsync(bool on, CancellationToken ct = default);

    Task SetDiscoverableAsync(bool on, CancellationToken ct = default);

    Task SetDiscoveringAsync(bool on, CancellationToken ct = default);

    Task<IReadOnlyList<BtDevice>> ListDevicesAsync(CancellationToken ct = default);

    /// <summary>Pairs; BlueZ calls the agent for codes meanwhile. Cancelling the token cancels the pairing.</summary>
    Task<BtPairOutcome> PairAsync(string id, CancellationToken ct);

    Task CancelPairingAsync(string id, CancellationToken ct = default);

    Task TrustAsync(string id, CancellationToken ct = default);

    /// <summary>Throws when the device does not answer.</summary>
    Task ConnectAsync(string id, CancellationToken ct = default);

    Task DisconnectAsync(string id, CancellationToken ct = default);

    /// <summary>Forgets the device. Removing one that is already gone is fine.</summary>
    Task RemoveAsync(string id, CancellationToken ct = default);
}

/// <summary>Time the helper counts with. Tests move it by hand; nothing in the core sleeps.</summary>
public interface IBtClock
{
    TimeSpan Now { get; }
}

public sealed class SystemBtClock : IBtClock
{
    private static readonly Stopwatch Watch = Stopwatch.StartNew();

    public TimeSpan Now => Watch.Elapsed;
}
