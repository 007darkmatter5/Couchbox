using Couchbox.Launcher.Bluetooth;

namespace Couchbox.Tests;

public sealed class FakeBtClock : IBtClock
{
    public TimeSpan Now { get; private set; }

    public void Advance(double seconds) => Now += TimeSpan.FromSeconds(seconds);
}

/// <summary>An adapter that does what it is told and remembers what it was asked.</summary>
public sealed class FakeBtAdapter : IBtAdapter
{
    public bool Present = true;
    public bool Powered = true;
    public bool Discoverable;
    public bool Pairable;
    public bool Discovering;

    public readonly List<BtDevice> Devices = [];
    public readonly List<string> Calls = [];
    public IBtAgent? Agent;

    /// <summary>Decides how a pairing goes. The default pairs at once.</summary>
    public Func<string, CancellationToken, Task<BtPairOutcome>>? PairBehavior;

    public bool TrustFails;
    public bool ConnectFails;
    public bool SetFails;
    public bool ListFails;

    public bool PairingMode => Discoverable || Pairable || Discovering;

    public BtDevice? Find(string id) => Devices.FirstOrDefault(d => d.Id == id);

    public void SetAgent(IBtAgent agent) => Agent = agent;

    public Task<BtAdapterInfo> GetInfoAsync(CancellationToken ct = default) =>
        Task.FromResult(new BtAdapterInfo(Present, Present && Powered, Discoverable, Pairable, Discovering));

    public Task PowerOnAsync(CancellationToken ct = default)
    {
        Calls.Add("power");
        Powered = true;
        return Task.CompletedTask;
    }

    public Task SetPairableAsync(bool on, CancellationToken ct = default)
    {
        Calls.Add("pairable:" + on);
        if (SetFails && on)
        {
            throw new InvalidOperationException();
        }

        Pairable = on;
        return Task.CompletedTask;
    }

    public Task SetDiscoverableAsync(bool on, CancellationToken ct = default)
    {
        Calls.Add("discoverable:" + on);
        Discoverable = on;
        return Task.CompletedTask;
    }

    public Task SetDiscoveringAsync(bool on, CancellationToken ct = default)
    {
        Calls.Add("discovering:" + on);
        Discovering = on;
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<BtDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        if (ListFails)
        {
            throw new InvalidOperationException();
        }

        return Task.FromResult<IReadOnlyList<BtDevice>>(Devices.ToList());
    }

    public async Task<BtPairOutcome> PairAsync(string id, CancellationToken ct)
    {
        Calls.Add("pair");
        var outcome = PairBehavior is null ? BtPairOutcome.Paired : await PairBehavior(id, ct);
        if (outcome == BtPairOutcome.Paired && Find(id) is { } d)
        {
            Devices[Devices.IndexOf(d)] = d with { Paired = true };
        }

        return outcome;
    }

    public Task CancelPairingAsync(string id, CancellationToken ct = default)
    {
        Calls.Add("cancelPairing");
        return Task.CompletedTask;
    }

    public Task TrustAsync(string id, CancellationToken ct = default)
    {
        Calls.Add("trust");
        if (TrustFails)
        {
            throw new InvalidOperationException();
        }

        if (Find(id) is { } d)
        {
            Devices[Devices.IndexOf(d)] = d with { Trusted = true };
        }

        return Task.CompletedTask;
    }

    public Task ConnectAsync(string id, CancellationToken ct = default)
    {
        Calls.Add("connect");
        if (ConnectFails)
        {
            throw new InvalidOperationException();
        }

        if (Find(id) is { } d)
        {
            Devices[Devices.IndexOf(d)] = d with { Connected = true };
        }

        return Task.CompletedTask;
    }

    public Task DisconnectAsync(string id, CancellationToken ct = default)
    {
        Calls.Add("disconnect");
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string id, CancellationToken ct = default)
    {
        Calls.Add("remove");
        Devices.RemoveAll(d => d.Id == id);
        return Task.CompletedTask;
    }
}
