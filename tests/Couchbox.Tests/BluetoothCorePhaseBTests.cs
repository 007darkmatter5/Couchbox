using Couchbox.Launcher.Bluetooth;
using Xunit;

namespace Couchbox.Tests;

/// <summary>What the BlueZ adapter added to the core: more pair outcomes, shutdown, and bluetoothd restarting.</summary>
public class BluetoothCorePhaseBTests
{
    private const string Pad = "AA:BB:CC:00:00:01";

    private readonly FakeBtAdapter _adapter = new();
    private readonly FakeBtClock _clock = new();

    private BluetoothCore Core() => new(_adapter, _clock, () => false, _ => { });

    private void AddPad() =>
        _adapter.Devices.Add(new BtDevice(Pad, "Xbox Wireless Controller", null, 0x03C4, null, ["1812"], false, false, false, null, -50));

    private static async Task<BtPairingState> UntilNotPairingAsync(BluetoothCore core)
    {
        for (var i = 0; i < 2000; i++)
        {
            var s = await core.PairingStatusAsync();
            if (s.Phase != BtPhase.Pairing)
            {
                return s;
            }

            await Task.Delay(2);
        }

        throw new TimeoutException();
    }

    [Theory]
    [InlineData(BtPairOutcome.Refused, BtFailReason.Refused)]
    [InlineData(BtPairOutcome.TimedOut, BtFailReason.Timeout)]
    [InlineData(BtPairOutcome.NotFound, BtFailReason.NotFound)]
    [InlineData(BtPairOutcome.NoRadio, BtFailReason.NoRadio)]
    [InlineData(BtPairOutcome.Failed, BtFailReason.Failed)]
    public async Task Each_pair_outcome_becomes_its_own_failure_reason_and_leaves_nothing_behind(BtPairOutcome outcome, BtFailReason reason)
    {
        AddPad();
        _adapter.PairBehavior = (_, _) => Task.FromResult(outcome);
        var core = Core();
        await core.BootAsync();
        await core.StartPairingAsync();
        await core.PairingStatusAsync();
        await core.PairAsync(Pad);
        var state = await UntilNotPairingAsync(core);
        Assert.Equal(BtPhase.Failed, state.Phase);
        Assert.Equal(reason, state.Reason);
        Assert.Null(_adapter.Find(Pad));
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Shutdown_ends_a_session_and_leaves_the_radio_on_with_pairing_mode_off()
    {
        var core = Core();
        await core.BootAsync();
        await core.StartPairingAsync();
        Assert.True(_adapter.PairingMode);
        _adapter.Powered = false;
        await core.ShutdownAsync();
        Assert.False(_adapter.PairingMode);
        Assert.True(_adapter.Powered);
        Assert.Equal(BtPhase.Idle, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task Shutdown_with_no_radio_does_not_throw()
    {
        _adapter.Present = false;
        await Core().ShutdownAsync();
    }

    [Fact]
    public async Task A_bluetoothd_restart_turns_pairing_mode_off_again()
    {
        var core = Core();
        await core.BootAsync();
        _adapter.Pairable = true;
        _adapter.Discoverable = true;
        await core.RadioRestartedAsync();
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task A_restart_before_the_adapter_is_back_is_finished_by_the_next_tick()
    {
        var core = Core();
        await core.BootAsync();
        _adapter.Present = false;
        await core.RadioRestartedAsync();
        _adapter.Present = true;
        _adapter.Discoverable = true;
        await core.TickAsync();
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task A_restart_during_a_session_leaves_the_session_alone()
    {
        var core = Core();
        await core.BootAsync();
        await core.StartPairingAsync();
        await core.RadioRestartedAsync();
        Assert.True(_adapter.PairingMode);
        Assert.Equal(BtPhase.Looking, (await core.PairingStatusAsync()).Phase);
    }
}
