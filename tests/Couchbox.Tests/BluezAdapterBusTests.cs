using Couchbox.Launcher.Bluetooth;
using Xunit;

namespace Couchbox.Tests;

/// <summary>A fact that is skipped (not failed) when dbus-daemon is not installed.</summary>
public sealed class DbusFactAttribute : FactAttribute
{
    public DbusFactAttribute()
    {
        if (!new[] { "/usr/bin/dbus-daemon", "/bin/dbus-daemon", "/usr/local/bin/dbus-daemon" }.Any(File.Exists))
        {
            Skip = "dbus-daemon is not installed.";
        }
    }
}

/// <summary>
/// BluetoothCore + BluezAdapter against a fake org.bluez on a private bus: the real wire, no radio. What it
/// cannot show is how a real bluetoothd and a real device behave (see the notes in the phase B summary).
/// </summary>
public class BluezAdapterBusTests : IAsyncLifetime
{
    private PrivateBus? _bus;
    private FakeBluez? _bluez;
    private BluezAdapter? _adapter;
    private readonly List<string> _log = [];

    public async Task InitializeAsync()
    {
        _bus = PrivateBus.TryStart();
        if (_bus is null)
        {
            return;
        }

        _bluez = new FakeBluez();
        await _bluez.StartAsync(_bus.Address);
        _adapter = new BluezAdapter(_bus.Address, _log.Add);
    }

    public Task DisposeAsync()
    {
        _adapter?.Dispose();
        _bluez?.Dispose();
        _bus?.Dispose();
        return Task.CompletedTask;
    }

    private BluetoothCore Core() => new(_adapter!, log: _log.Add);

    private static async Task<BtPairingState> WaitForAsync(BluetoothCore core, Func<BtPairingState, bool> test)
    {
        for (var i = 0; i < 1000; i++)
        {
            var s = await core.PairingStatusAsync();
            if (test(s))
            {
                return s;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("The pairing state never matched.");
    }

    [DbusFact]
    public async Task Boot_turns_the_radio_on_and_pairing_mode_off_and_registers_a_DisplayYesNo_agent()
    {
        var core = Core();
        await core.BootAsync();
        Assert.True(_bluez!.Adapter("Powered"));
        Assert.False(_bluez.Adapter("Discoverable"));
        Assert.False(_bluez.Adapter("Pairable"));
        Assert.False(_bluez.Adapter("Discovering"));
        Assert.Equal("DisplayYesNo", _bluez.AgentCapability);
        Assert.Equal("/org/couchbox/agent", _bluez.DefaultAgent);
        var status = await core.StatusAsync();
        Assert.True(status.Present);
        Assert.True(status.Ready);
    }

    [DbusFact]
    public async Task A_whole_pairing_with_a_code_to_confirm_works_over_the_bus()
    {
        var core = Core();
        await core.BootAsync();

        var started = await core.StartPairingAsync();
        Assert.Equal(BtPhase.Looking, started.Phase);
        Assert.True(_bluez!.Adapter("Pairable"));
        Assert.True(_bluez.Adapter("Discoverable"));
        Assert.True(_bluez.Adapter("Discovering"));

        var looking = await WaitForAsync(core, s => s.Found is { Count: 2 });
        Assert.Contains(looking.Found!, f => f.Kind == BtKind.Controller && f.Name == "Xbox Wireless Controller");
        Assert.Contains(looking.Found!, f => f.Kind == BtKind.Headphones);

        await core.PairAsync(FakeBluez.PadId);
        var code = await WaitForAsync(core, s => s.Phase == BtPhase.Code);
        Assert.Equal(BtCodeKind.Confirm, code.CodeKind);
        Assert.Equal(FakeBluez.Code, code.Code);

        await core.ConfirmAsync(true);
        var done = await WaitForAsync(core, s => s.Phase == BtPhase.Done);
        Assert.Equal(BtKind.Controller, done.Kind);

        Assert.Equal("ok", _bluez.AgentReply);
        Assert.True(_bluez.Device(FakeBluez.PadPath, "Paired"));
        Assert.True(_bluez.Device(FakeBluez.PadPath, "Trusted"));
        Assert.True(_bluez.Device(FakeBluez.PadPath, "Connected"));
        Assert.False(_bluez.Adapter("Pairable"));
        Assert.False(_bluez.Adapter("Discoverable"));
        Assert.False(_bluez.Adapter("Discovering"));

        var list = await core.ListAsync();
        var item = Assert.Single(list.Devices);
        Assert.Equal(BtKind.Controller, item.Kind);
        Assert.True(item.Connected);

        await core.ForgetAsync(FakeBluez.PadId);
        Assert.False(_bluez.HasDevice(FakeBluez.PadPath));
        await core.ForgetAsync(FakeBluez.PadId); // already gone: fine
        Assert.Empty((await core.ListAsync()).Devices);
    }

    [DbusFact]
    public async Task A_failed_Pair_logs_one_line_with_the_error_name_and_message_and_no_address()
    {
        _bluez!.PairError = ("org.bluez.Error.AuthenticationFailed", "Authentication Failed");
        var core = Core();
        await core.BootAsync();
        await core.StartPairingAsync();
        await WaitForAsync(core, s => s.Found is { Count: 2 });
        await core.PairAsync(FakeBluez.PadId);
        var failed = await WaitForAsync(core, s => s.Phase == BtPhase.Failed);
        Assert.Equal(BtFailReason.Refused, failed.Reason);
        var lines = _log.Where(l => l.Contains("pair failed")).ToList();
        Assert.Equal(["couchbox-bt: pair failed: org.bluez.Error.AuthenticationFailed: Authentication Failed"], lines);
        Assert.DoesNotContain(_log, l => BtAddress.Contains(l) || l.Contains(FakeBluez.PadId, StringComparison.OrdinalIgnoreCase));
    }

    [DbusFact]
    public async Task A_failed_Connect_logs_the_error_name_and_message_sanitized_and_capped()
    {
        var nasty = "Page timeout\r\nfor 00:11:22:33:44:55 \u001b[31m" + new string('x', 400);
        _bluez!.ConnectError = ("org.bluez.Error.ConnectionAttemptFailed", nasty);
        var core = Core();
        await core.BootAsync();
        await core.StartPairingAsync();
        await WaitForAsync(core, s => s.Found is { Count: 2 });
        await core.PairAsync(FakeBluez.PadId);
        await WaitForAsync(core, s => s.Phase == BtPhase.Code);
        await core.ConfirmAsync(true);
        await WaitForAsync(core, s => s.Phase == BtPhase.Done);
        var line = Assert.Single(_log, l => l.Contains("connect failed"));
        Assert.StartsWith("couchbox-bt: connect failed: org.bluez.Error.ConnectionAttemptFailed: Page timeout for [address] ", line);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain('\r', line);
        Assert.DoesNotContain('\u001b', line);
        Assert.DoesNotContain("00:11:22", line);
        Assert.True(line.Length <= "couchbox-bt: connect failed: org.bluez.Error.ConnectionAttemptFailed: ".Length + BtLogText.MaxMessage);
    }

    [Fact]
    public void The_log_text_is_one_clean_capped_line_and_non_bus_errors_show_only_the_type()
    {
        Assert.Equal("org.bluez.Error.Failed: a b", BtLogText.Error("org.bluez.Error.Failed", "a\tb\n"));
        Assert.Equal("org.bluez.Error.Failed", BtLogText.Error("org.bluez.Error.Failed", ""));
        Assert.Equal("unknown", BtLogText.Error(null, null));
        Assert.Equal(BtLogText.MaxMessage, BtLogText.Clean(new string('y', 999), BtLogText.MaxMessage).Length);
        Assert.Equal("at [address].", BtLogText.Clean("at AA:BB:CC:DD:EE:FF.", 200));
        Assert.Equal("InvalidOperationException", BtLogText.Describe(new InvalidOperationException("secret 123456")));
    }

    [DbusFact]
    public async Task Saying_no_to_the_code_fails_the_session_removes_the_device_and_ends_pairing_mode()
    {
        var core = Core();
        await core.BootAsync();
        await core.StartPairingAsync();
        await WaitForAsync(core, s => s.Found is { Count: 2 });
        await core.PairAsync(FakeBluez.PadId);
        await WaitForAsync(core, s => s.Phase == BtPhase.Code);
        await core.ConfirmAsync(false);
        var failed = await WaitForAsync(core, s => s.Phase == BtPhase.Failed);
        Assert.Equal(BtFailReason.Refused, failed.Reason);
        Assert.Equal("org.bluez.Error.Rejected", _bluez!.AgentReply);
        Assert.False(_bluez.HasDevice(FakeBluez.PadPath));
        Assert.False(_bluez.Adapter("Pairable"));
        Assert.False(_bluez.Adapter("Discoverable"));
    }

    [DbusFact]
    public async Task Cancelling_ends_pairing_mode_and_removes_nothing_that_was_not_chosen()
    {
        var core = Core();
        await core.BootAsync();
        await core.StartPairingAsync();
        await core.CancelAsync();
        Assert.False(_bluez!.Adapter("Pairable"));
        Assert.False(_bluez.Adapter("Discoverable"));
        Assert.False(_bluez.Adapter("Discovering"));
        Assert.True(_bluez.HasDevice(FakeBluez.PadPath));
    }

    [DbusFact]
    public async Task The_agent_refuses_a_pairing_request_when_no_session_is_running()
    {
        var core = Core();
        await core.BootAsync();
        var owner = await OwnerOfAgentAsync();
        Assert.False(await _bluez!.AskAgentAsync(owner, FakeBluez.PadPath, "RequestConfirmation"));
        Assert.Equal("org.bluez.Error.Rejected", _bluez.AgentReply);
        Assert.False(await _bluez.AskAgentAsync(owner, FakeBluez.PadPath, "RequestAuthorization"));
    }

    private Task<string> OwnerOfAgentAsync() => Task.FromResult(_bluez!.AgentOwner!);

    [DbusFact]
    public async Task With_no_bluez_on_the_bus_the_adapter_says_not_present_without_throwing()
    {
        _bluez!.Dispose();
        var info = await _adapter!.GetInfoAsync();
        Assert.False(info.Present);
        Assert.False(info.Ready);
        await Assert.ThrowsAnyAsync<Exception>(() => _adapter.PowerOnAsync());
        Assert.Equal(BtPairOutcome.NoRadio, await _adapter.PairAsync(FakeBluez.PadId, CancellationToken.None));
        await _adapter.RemoveAsync(FakeBluez.PadId);
    }

    [DbusFact]
    public async Task When_bluetoothd_restarts_the_agent_is_registered_again_and_pairing_mode_is_turned_off()
    {
        var restarted = new TaskCompletionSource();
        _adapter!.Restarted += () => restarted.TrySetResult();
        var core = Core();
        await core.BootAsync();
        _adapter.Restarted += () => _ = core.RadioRestartedAsync();

        _bluez!.Dispose();
        using var second = new FakeBluez(); // comes back with pairing mode left on, as a fresh bluetoothd might
        await second.StartAsync(_bus!.Address);
        await restarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        for (var i = 0; i < 500 && (second.AgentCapability is null || second.Adapter("Discoverable")); i++)
        {
            await Task.Delay(10);
        }

        Assert.Equal("DisplayYesNo", second.AgentCapability);
        Assert.Equal("/org/couchbox/agent", second.DefaultAgent);
        Assert.False(second.Adapter("Discoverable"));
        Assert.False(second.Adapter("Pairable"));
    }

    [DbusFact]
    public async Task A_missing_bus_is_just_no_radio()
    {
        using var adapter = new BluezAdapter("unix:path=/nonexistent/cbx-no-bus", _log.Add);
        Assert.False((await adapter.GetInfoAsync()).Present);
        Assert.Empty(_log.Where(l => l.Contains("AA:BB", StringComparison.OrdinalIgnoreCase)));
    }

    [DbusFact]
    public async Task Ids_that_are_not_addresses_never_reach_the_bus()
    {
        await _adapter!.GetInfoAsync();
        Assert.Equal(BtPairOutcome.NotFound, await _adapter.PairAsync("/org/bluez/../x", CancellationToken.None));
        await _adapter.RemoveAsync("not-an-address");
        Assert.False(_bluez!.Called("RemoveDevice"));
    }

    [DbusFact]
    public async Task Nothing_the_adapter_logs_names_a_device_or_an_address()
    {
        var core = Core();
        await core.BootAsync();
        await core.StartPairingAsync();
        await core.PairAsync(FakeBluez.PadId);
        await WaitForAsync(core, s => s.Phase == BtPhase.Code);
        await core.CancelAsync();
        Assert.DoesNotContain(_log, l => BtAddress.Contains(l) || l.Contains("Xbox", StringComparison.OrdinalIgnoreCase) || l.Contains(FakeBluez.Code));
    }
}
