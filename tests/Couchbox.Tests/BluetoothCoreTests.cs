using Couchbox.Launcher.Bluetooth;
using Xunit;

namespace Couchbox.Tests;

public class BluetoothCoreTests
{
    private const string Pad = "AA:BB:CC:00:00:01";
    private const string Keys = "AA:BB:CC:00:00:02";
    private const string Phones = "AA:BB:CC:00:00:03";

    private readonly FakeBtAdapter _adapter = new();
    private readonly FakeBtClock _clock = new();
    private readonly List<string> _log = [];
    private bool _audio;

    private BluetoothCore Core() => new(_adapter, _clock, () => _audio, _log.Add);

    private static BtDevice Dev(
        string id,
        string? name,
        uint? cod = null,
        ushort? appearance = null,
        bool paired = false,
        bool trusted = false,
        bool connected = false,
        int? battery = null,
        string[]? uuids = null) =>
        new(id, name, cod, appearance, null, uuids ?? [], paired, trusted, connected, battery, -50);

    private BtDevice AddPad() => AddDevice(Dev(Pad, "Xbox Wireless Controller", appearance: 0x03C4, uuids: ["1812"]));

    private BtDevice AddKeyboard() => AddDevice(Dev(Keys, "Cheap Keyboard", cod: 0x002540));

    private BtDevice AddHeadphones() => AddDevice(Dev(Phones, "Sony WH-1000XM5", cod: 0x240404));

    private BtDevice AddDevice(BtDevice d)
    {
        _adapter.Devices.Add(d);
        return d;
    }

    private async Task<BluetoothCore> StartedAsync()
    {
        var core = Core();
        await core.BootAsync();
        var state = await core.StartPairingAsync();
        Assert.Equal(BtPhase.Looking, state.Phase);
        return core;
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 2000; i++)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(2);
        }

        Assert.Fail("The condition never became true.");
    }

    private static Task<BtPairingState> WaitForPhase(BluetoothCore core, BtPhase phase) => WaitFor(core, s => s.Phase == phase);

    private static async Task<BtPairingState> WaitFor(BluetoothCore core, Func<BtPairingState, bool> test)
    {
        BtPairingState state = BtPairingState.Idle;
        await Eventually(async () =>
        {
            state = await core.PairingStatusAsync();
            return test(state);
        });
        return state;
    }

    // ---- Boot ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Boot_powers_on_and_turns_everything_else_off()
    {
        _adapter.Powered = false;
        _adapter.Discoverable = _adapter.Pairable = _adapter.Discovering = true;
        await Core().BootAsync();
        Assert.True(_adapter.Powered);
        Assert.False(_adapter.Discoverable);
        Assert.False(_adapter.Pairable);
        Assert.False(_adapter.Discovering);
    }

    [Fact]
    public async Task Boot_with_no_radio_touches_nothing()
    {
        _adapter.Present = false;
        await Core().BootAsync();
        Assert.Empty(_adapter.Calls);
    }

    [Fact]
    public async Task A_restart_in_the_middle_of_pairing_never_leaves_the_radio_discoverable()
    {
        var first = await StartedAsync();
        Assert.True(_adapter.PairingMode);
        _ = first; // the helper dies here; a new one starts
        await Core().BootAsync();
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task A_radio_that_shows_up_after_boot_is_reset_too()
    {
        _adapter.Present = false;
        var core = Core();
        await core.BootAsync();
        _adapter.Present = true;
        _adapter.Discoverable = true;
        await core.TickAsync();
        Assert.False(_adapter.Discoverable);
        Assert.Contains("power", _adapter.Calls);
    }

    [Fact]
    public async Task Boot_failures_do_not_throw()
    {
        _adapter.ListFails = true;
        await Core().BootAsync();
    }

    // ---- Starting -----------------------------------------------------------------------------------

    [Fact]
    public async Task Starting_turns_on_pairable_discoverable_and_discovery_and_counts_120_seconds()
    {
        var core = Core();
        await core.BootAsync();
        var state = await core.StartPairingAsync();
        Assert.Equal(BtPhase.Looking, state.Phase);
        Assert.Equal(120, state.SecondsLeft);
        Assert.True(_adapter.Pairable);
        Assert.True(_adapter.Discoverable);
        Assert.True(_adapter.Discovering);
    }

    [Fact]
    public async Task Starting_with_no_radio_says_no_radio_and_turns_nothing_on()
    {
        _adapter.Present = false;
        var state = await Core().StartPairingAsync();
        Assert.Equal(BtPhase.Failed, state.Phase);
        Assert.Equal(BtFailReason.NoRadio, state.Reason);
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Starting_with_the_radio_off_says_no_radio()
    {
        _adapter.Powered = false;
        var state = await Core().StartPairingAsync();
        Assert.Equal(BtFailReason.NoRadio, state.Reason);
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Starting_that_fails_halfway_ends_with_everything_off()
    {
        _adapter.SetFails = true;
        var state = await Core().StartPairingAsync();
        Assert.Equal(BtPhase.Failed, state.Phase);
        Assert.Equal(BtFailReason.Failed, state.Reason);
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Starting_twice_keeps_the_same_session_and_the_same_deadline()
    {
        var core = await StartedAsync();
        _clock.Advance(10);
        var again = await core.StartPairingAsync();
        Assert.Equal(BtPhase.Looking, again.Phase);
        Assert.Equal(110, again.SecondsLeft);
    }

    [Fact]
    public async Task A_finished_session_can_be_started_again()
    {
        var core = await StartedAsync();
        await core.CancelAsync();
        var state = await core.StartPairingAsync();
        Assert.Equal(BtPhase.Looking, state.Phase);
        Assert.Equal(120, state.SecondsLeft);
    }

    [Fact]
    public async Task Without_a_session_the_status_is_idle()
    {
        Assert.Equal(BtPhase.Idle, (await Core().PairingStatusAsync()).Phase);
    }

    // ---- Timeout, cancel, poll-drop -----------------------------------------------------------------------

    [Fact]
    public async Task The_session_ends_after_120_seconds_even_with_polling()
    {
        var core = await StartedAsync();
        for (var i = 0; i < 119; i++)
        {
            _clock.Advance(1);
            await core.TickAsync();
            Assert.Equal(BtPhase.Looking, (await core.PairingStatusAsync()).Phase);
        }

        Assert.Equal(1, (await core.PairingStatusAsync()).SecondsLeft);
        Assert.True(_adapter.PairingMode);
        _clock.Advance(1);
        await core.TickAsync();
        var state = await core.PairingStatusAsync();
        Assert.Equal(BtPhase.Failed, state.Phase);
        Assert.Equal(BtFailReason.Timeout, state.Reason);
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task The_timeout_is_enforced_by_the_helper_without_any_launcher_polling()
    {
        var core = await StartedAsync();
        _clock.Advance(120);
        await core.TickAsync();
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Cancel_ends_the_session_and_turns_everything_off()
    {
        var core = await StartedAsync();
        var state = await core.CancelAsync();
        Assert.Equal(BtPhase.Idle, state.Phase);
        Assert.False(_adapter.PairingMode);
        Assert.Equal(BtPhase.Idle, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task Cancel_with_no_session_is_fine()
    {
        Assert.Equal(BtPhase.Idle, (await Core().CancelAsync()).Phase);
    }

    [Fact]
    public async Task No_poll_for_15_seconds_drops_the_session()
    {
        var core = await StartedAsync();
        _clock.Advance(14);
        await core.TickAsync();
        Assert.True(_adapter.PairingMode);
        _clock.Advance(1);
        await core.TickAsync();
        Assert.False(_adapter.PairingMode);
        Assert.Equal(BtPhase.Idle, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task Polling_keeps_the_session_alive()
    {
        var core = await StartedAsync();
        for (var i = 0; i < 60; i++)
        {
            _clock.Advance(1);
            await core.PairingStatusAsync();
            await core.TickAsync();
        }

        Assert.True(_adapter.PairingMode);
        Assert.Equal(60, (await core.PairingStatusAsync()).SecondsLeft);
    }

    [Fact]
    public async Task The_radio_going_away_ends_the_session_with_no_radio()
    {
        var core = await StartedAsync();
        _adapter.Present = false;
        await core.TickAsync();
        var state = await core.PairingStatusAsync();
        Assert.Equal(BtFailReason.NoRadio, state.Reason);
    }

    [Fact]
    public async Task The_ticker_boots_then_ticks_until_cancelled_without_sleeping()
    {
        _adapter.Discoverable = true;
        var core = Core();
        using var cts = new CancellationTokenSource();
        var delays = 0;
        await core.RunAsync(cts.Token, (span, _) =>
        {
            Assert.Equal(TimeSpan.FromSeconds(1), span);
            _clock.Advance(1);
            if (++delays == 3)
            {
                cts.Cancel();
            }

            return Task.CompletedTask;
        });
        Assert.Equal(3, delays);
        Assert.False(_adapter.Discoverable);
    }

    // ---- The found list --------------------------------------------------------------------------------------

    [Fact]
    public async Task Found_devices_leave_out_paired_ones_and_nameless_other_devices()
    {
        AddPad();
        AddDevice(Dev("AA:BB:CC:00:00:10", "My Old Keyboard", cod: 0x002540, paired: true));
        AddDevice(Dev("AA:BB:CC:00:00:11", null));
        AddDevice(Dev("AA:BB:CC:00:00:12", "AA-BB-CC-00-00-12"));
        var core = await StartedAsync();
        var found = (await core.PairingStatusAsync()).Found!;
        Assert.Equal(Pad, Assert.Single(found).Id);
    }

    [Fact]
    public async Task Known_kinds_come_first_then_named_other_devices_in_the_order_they_appeared()
    {
        AddDevice(Dev("AA:BB:CC:00:00:20", "Smart Lamp"));
        var core = await StartedAsync();
        await core.PairingStatusAsync();
        AddPad();
        AddKeyboard();
        AddDevice(Dev("AA:BB:CC:00:00:21", "Fridge"));
        var found = (await core.PairingStatusAsync()).Found!;
        Assert.Equal(["Xbox Wireless Controller", "Cheap Keyboard", "Smart Lamp", "Fridge"], found.Select(f => f.Name));
        Assert.Equal([BtKind.Controller, BtKind.Keyboard, BtKind.Other, BtKind.Other], found.Select(f => f.Kind));

        var again = (await core.PairingStatusAsync()).Found!;
        Assert.Equal(found.Select(f => f.Id), again.Select(f => f.Id));
    }

    [Fact]
    public async Task A_found_device_with_only_an_address_gets_a_plain_name()
    {
        AddDevice(Dev("AA:BB:CC:00:00:30", "aa-bb-cc-00-00-30", appearance: 0x03C4));
        AddDevice(Dev("AA:BB:CC:00:00:31", null, cod: 0x240404));
        var core = await StartedAsync();
        var found = (await core.PairingStatusAsync()).Found!;
        Assert.Equal(["Controller", "Headphones"], found.Select(f => f.Name));
    }

    [Fact]
    public async Task At_most_twelve_devices_are_shown()
    {
        for (var i = 0; i < 20; i++)
        {
            AddDevice(Dev($"AA:BB:CC:00:01:{i:X2}", $"Pad {i}", appearance: 0x03C4));
        }

        var core = await StartedAsync();
        var found = (await core.PairingStatusAsync()).Found!;
        Assert.Equal(12, found.Count);
        Assert.Equal("Pad 0", found[0].Name);
        Assert.Equal("Pad 11", found[11].Name);
    }

    // ---- Pairing: success, failure ---------------------------------------------------------------------------

    [Fact]
    public async Task A_good_pair_trusts_connects_turns_pairing_mode_off_and_is_done()
    {
        AddPad();
        var core = await StartedAsync();
        var state = await core.PairAsync(Pad);
        Assert.Equal(BtPhase.Pairing, state!.Phase);
        Assert.Equal("Xbox Wireless Controller", state.Name);
        await core.PairTask;

        var done = await core.PairingStatusAsync();
        Assert.Equal(BtPhase.Done, done.Phase);
        Assert.Equal(Pad, done.DeviceId);
        Assert.Equal("Xbox Wireless Controller", done.Name);
        Assert.Equal(BtKind.Controller, done.Kind);
        Assert.False(done.AudioReady);
        Assert.False(_adapter.PairingMode);
        var device = _adapter.Find(Pad)!;
        Assert.True(device.Paired);
        Assert.True(device.Trusted);
        Assert.True(device.Connected);
        Assert.Equal(["pair", "trust", "connect"], _adapter.Calls.Where(c => c is "pair" or "trust" or "connect"));
    }

    [Fact]
    public async Task Done_reports_whether_sound_is_installed()
    {
        _audio = true;
        AddHeadphones();
        var core = await StartedAsync();
        await core.PairAsync(Phones);
        await core.PairTask;
        var done = await core.PairingStatusAsync();
        Assert.Equal(BtKind.Headphones, done.Kind);
        Assert.True(done.AudioReady);
    }

    [Fact]
    public async Task After_done_the_session_is_over_and_cancel_clears_it()
    {
        AddPad();
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await core.PairTask;
        _clock.Advance(500);
        await core.TickAsync();
        Assert.Equal(BtPhase.Done, (await core.PairingStatusAsync()).Phase);
        Assert.Equal(BtPhase.Idle, (await core.CancelAsync()).Phase);
    }

    [Fact]
    public async Task A_refused_pair_removes_the_device_and_turns_pairing_mode_off()
    {
        AddPad();
        _adapter.PairBehavior = (_, _) => Task.FromResult(BtPairOutcome.Refused);
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await core.PairTask;
        var state = await core.PairingStatusAsync();
        Assert.Equal(BtPhase.Failed, state.Phase);
        Assert.Equal(BtFailReason.Refused, state.Reason);
        Assert.Null(_adapter.Find(Pad));
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task A_pair_that_throws_is_a_failure_and_removes_the_device()
    {
        AddPad();
        _adapter.PairBehavior = (_, _) => throw new InvalidOperationException();
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await core.PairTask;
        var state = await core.PairingStatusAsync();
        Assert.Equal(BtFailReason.Failed, state.Reason);
        Assert.Null(_adapter.Find(Pad));
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task A_trust_failure_removes_the_half_paired_device()
    {
        AddPad();
        _adapter.TrustFails = true;
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await core.PairTask;
        Assert.Equal(BtFailReason.Failed, (await core.PairingStatusAsync()).Reason);
        Assert.Null(_adapter.Find(Pad));
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task A_missed_connect_is_fine_for_a_controller()
    {
        AddPad();
        _adapter.ConnectFails = true;
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await core.PairTask;
        Assert.Equal(BtPhase.Done, (await core.PairingStatusAsync()).Phase);
        Assert.True(_adapter.Find(Pad)!.Trusted);
    }

    [Fact]
    public async Task A_missed_connect_is_fine_for_a_keyboard()
    {
        AddKeyboard();
        _adapter.ConnectFails = true;
        var core = await StartedAsync();
        await core.PairAsync(Keys);
        await core.PairTask;
        Assert.Equal(BtPhase.Done, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task A_missed_connect_fails_headphones_and_removes_them()
    {
        AddHeadphones();
        _adapter.ConnectFails = true;
        var core = await StartedAsync();
        await core.PairAsync(Phones);
        await core.PairTask;
        Assert.Equal(BtPhase.Failed, (await core.PairingStatusAsync()).Phase);
        Assert.Null(_adapter.Find(Phones));
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Pairing_a_device_that_is_not_there_is_not_found()
    {
        var core = await StartedAsync();
        await core.PairAsync("AA:BB:CC:99:99:99");
        var state = await core.PairingStatusAsync();
        Assert.Equal(BtFailReason.NotFound, state.Reason);
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Pairing_with_no_session_is_not_allowed()
    {
        AddPad();
        var core = Core();
        await core.BootAsync();
        Assert.Null(await core.PairAsync(Pad));
        Assert.DoesNotContain("pair", _adapter.Calls);
    }

    [Fact]
    public async Task Cancelling_while_pairing_cancels_it_and_removes_the_half_paired_device()
    {
        AddPad();
        var gate = new TaskCompletionSource<BtPairOutcome>();
        _adapter.PairBehavior = async (_, ct) =>
        {
            using var reg = ct.Register(() => gate.TrySetCanceled());
            return await gate.Task;
        };
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        var state = await core.CancelAsync();
        Assert.Equal(BtPhase.Idle, state.Phase);
        Assert.Contains("cancelPairing", _adapter.Calls);
        Assert.Null(_adapter.Find(Pad));
        Assert.False(_adapter.PairingMode);
        await core.PairTask;
        Assert.Equal(BtPhase.Idle, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task The_timeout_during_pairing_cleans_up_too()
    {
        AddPad();
        var gate = new TaskCompletionSource<BtPairOutcome>();
        _adapter.PairBehavior = async (_, ct) =>
        {
            using var reg = ct.Register(() => gate.TrySetCanceled());
            return await gate.Task;
        };
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        _clock.Advance(1);
        await core.PairingStatusAsync();
        _clock.Advance(119);
        await core.TickAsync();
        var state = await core.PairingStatusAsync();
        Assert.Equal(BtFailReason.Timeout, state.Reason);
        Assert.Null(_adapter.Find(Pad));
        Assert.False(_adapter.PairingMode);
    }

    // ---- Codes -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_displayed_passkey_is_a_six_digit_type_on_keyboard_code()
    {
        AddKeyboard();
        _adapter.PairBehavior = async (id, ct) =>
        {
            await _adapter.Agent!.DisplayPasskeyAsync(id, 4821, 0);
            await Task.Delay(Timeout.Infinite, ct);
            return BtPairOutcome.Paired;
        };
        var core = await StartedAsync();
        await core.PairAsync(Keys);
        var state = await WaitForPhase(core, BtPhase.Code);
        Assert.Equal(BtCodeKind.TypeOnKeyboard, state.CodeKind);
        Assert.Equal("004821", state.Code);
        await core.CancelAsync();
    }

    [Fact]
    public async Task A_legacy_pin_for_a_keyboard_is_a_random_six_digits_that_is_shown()
    {
        AddKeyboard();
        string? returned = null;
        _adapter.PairBehavior = async (id, ct) =>
        {
            returned = await _adapter.Agent!.RequestPinCodeAsync(id);
            await Task.Delay(Timeout.Infinite, ct);
            return BtPairOutcome.Paired;
        };
        var core = await StartedAsync();
        await core.PairAsync(Keys);
        var state = await WaitForPhase(core, BtPhase.Code);
        Assert.Equal(BtCodeKind.TypeOnKeyboard, state.CodeKind);
        Assert.Matches("^[0-9]{6}$", state.Code!);
        await Eventually(() => Task.FromResult(returned is not null));
        Assert.Equal(state.Code, returned);
        await core.CancelAsync();
    }

    [Fact]
    public async Task A_legacy_pin_for_anything_else_is_0000_and_nothing_is_shown()
    {
        AddPad();
        string? returned = null;
        _adapter.PairBehavior = async (id, _) =>
        {
            returned = await _adapter.Agent!.RequestPinCodeAsync(id);
            return BtPairOutcome.Paired;
        };
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await core.PairTask;
        Assert.Equal("0000", returned);
        Assert.Equal(BtPhase.Done, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task A_confirm_code_waits_for_yes_and_then_pairs()
    {
        AddPad();
        _adapter.PairBehavior = async (id, _) =>
            await _adapter.Agent!.RequestConfirmationAsync(id, 123456) ? BtPairOutcome.Paired : BtPairOutcome.Refused;
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        var state = await WaitForPhase(core, BtPhase.Code);
        Assert.Equal(BtCodeKind.Confirm, state.CodeKind);
        Assert.Equal("123456", state.Code);

        var after = await core.ConfirmAsync(true);
        Assert.Equal(BtPhase.Pairing, after!.Phase);
        await core.PairTask;
        Assert.Equal(BtPhase.Done, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task Answering_no_to_a_confirm_code_fails_as_refused_and_removes_the_device()
    {
        AddPad();
        _adapter.PairBehavior = async (id, _) =>
            await _adapter.Agent!.RequestConfirmationAsync(id, 654321) ? BtPairOutcome.Paired : BtPairOutcome.Refused;
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await WaitForPhase(core, BtPhase.Code);
        await core.ConfirmAsync(false);
        await core.PairTask;
        var state = await core.PairingStatusAsync();
        Assert.Equal(BtFailReason.Refused, state.Reason);
        Assert.Null(_adapter.Find(Pad));
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Cancelling_while_a_confirm_is_waiting_answers_no()
    {
        AddPad();
        bool? answer = null;
        _adapter.PairBehavior = async (id, _) =>
        {
            answer = await _adapter.Agent!.RequestConfirmationAsync(id, 111111);
            return BtPairOutcome.Refused;
        };
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await WaitForPhase(core, BtPhase.Code);
        await core.CancelAsync();
        await Eventually(() => Task.FromResult(answer is not null));
        Assert.False(answer);
    }

    [Fact]
    public async Task Confirm_with_nothing_to_confirm_is_not_allowed()
    {
        var core = await StartedAsync();
        Assert.Null(await core.ConfirmAsync(true));
    }

    [Fact]
    public async Task The_code_never_reaches_the_log()
    {
        AddPad();
        _adapter.PairBehavior = async (id, _) =>
        {
            await _adapter.Agent!.RequestConfirmationAsync(id, 424242);
            throw new InvalidOperationException("424242 Xbox Wireless Controller " + Pad);
        };
        var core = await StartedAsync();
        await core.PairAsync(Pad);
        await WaitForPhase(core, BtPhase.Code);
        await core.ConfirmAsync(true);
        await core.PairTask;
        Assert.NotEmpty(_log);
        foreach (var line in _log)
        {
            Assert.DoesNotContain("424242", line);
            Assert.DoesNotContain("Xbox", line);
            Assert.DoesNotContain("AA:BB", line);
        }
    }

    // ---- The agent outside a session --------------------------------------------------------------------------

    [Fact]
    public async Task The_agent_refuses_everything_when_there_is_no_session()
    {
        AddPad();
        var core = Core();
        await core.BootAsync();
        Assert.Null(await core.RequestPinCodeAsync(Pad));
        Assert.Null(await core.RequestPasskeyAsync(Pad));
        Assert.False(await core.RequestConfirmationAsync(Pad, 123456));
        Assert.False(await core.RequestAuthorizationAsync(Pad));
        Assert.False(await core.AuthorizeServiceAsync(Pad, "1812"));
        await core.DisplayPasskeyAsync(Pad, 1, 0);
        Assert.Equal(BtPhase.Idle, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task The_agent_refuses_a_device_that_is_not_the_one_being_paired()
    {
        AddPad();
        AddKeyboard();
        var core = await StartedAsync();
        Assert.False(await core.RequestConfirmationAsync(Keys, 123456));
        Assert.Null(await core.RequestPinCodeAsync(Keys));
        Assert.False(await core.RequestAuthorizationAsync(Keys));
        Assert.Equal(BtPhase.Looking, (await core.PairingStatusAsync()).Phase);
    }

    [Fact]
    public async Task While_only_looking_incoming_requests_are_refused()
    {
        AddPad();
        var core = await StartedAsync();
        Assert.False(await core.RequestConfirmationAsync(Pad, 1));
        Assert.False(await core.RequestAuthorizationAsync(Pad));
    }

    [Fact]
    public async Task Services_are_authorised_only_for_trusted_devices_and_at_any_time()
    {
        AddDevice(Dev(Pad, "Xbox Wireless Controller", paired: true, trusted: true));
        AddDevice(Dev(Keys, "Cheap Keyboard", paired: true));
        var core = Core();
        await core.BootAsync();
        Assert.True(await core.AuthorizeServiceAsync(Pad, "1124"));
        Assert.False(await core.AuthorizeServiceAsync(Keys, "1124"));
        Assert.False(await core.AuthorizeServiceAsync("AA:BB:CC:99:99:99", "1124"));
    }

    [Fact]
    public async Task A_service_check_that_fails_refuses()
    {
        AddPad();
        _adapter.ListFails = true;
        Assert.False(await Core().AuthorizeServiceAsync(Pad, "1124"));
    }

    // ---- List, forget, status -----------------------------------------------------------------------------------

    [Fact]
    public async Task The_list_has_only_known_devices_with_kind_connected_and_battery()
    {
        AddDevice(Dev(Pad, "Xbox Wireless Controller", appearance: 0x03C4, paired: true, trusted: true, connected: true, battery: 40));
        AddDevice(Dev(Keys, "Cheap Keyboard", cod: 0x002540, paired: true, trusted: true));
        AddDevice(Dev(Phones, "Nearby Headphones", cod: 0x240404));
        AddDevice(Dev("AA:BB:CC:00:00:04", "Trusted Only", cod: 0x002580, trusted: true));
        var list = await Core().ListAsync();
        Assert.True(list.AdapterReady);
        Assert.Equal(["Xbox Wireless Controller", "Cheap Keyboard", "Trusted Only"], list.Devices.Select(d => d.Name));
        Assert.Equal([BtKind.Controller, BtKind.Keyboard, BtKind.Mouse], list.Devices.Select(d => d.Kind));
        Assert.Equal([true, false, false], list.Devices.Select(d => d.Connected));
        Assert.Equal(40, list.Devices[0].Battery);
        Assert.Null(list.Devices[1].Battery);
    }

    [Fact]
    public async Task A_nonsense_battery_reading_is_left_out()
    {
        AddDevice(Dev(Pad, "Pad", appearance: 0x03C4, paired: true, battery: 250));
        Assert.Null((await Core().ListAsync()).Devices[0].Battery);
    }

    [Fact]
    public async Task A_listed_device_with_only_an_address_for_a_name_gets_a_plain_name()
    {
        AddDevice(Dev(Pad, "AA:BB:CC:00:00:01", appearance: 0x03C4, paired: true));
        AddDevice(Dev(Phones, "dev_AA_BB_CC_00_00_03", cod: 0x240404, trusted: true));
        var list = await Core().ListAsync();
        Assert.Equal(["Controller", "Headphones"], list.Devices.Select(d => d.Name));
    }

    [Fact]
    public async Task The_list_says_when_the_radio_is_not_ready()
    {
        _adapter.Present = false;
        var list = await Core().ListAsync();
        Assert.False(list.AdapterReady);
        Assert.Empty(list.Devices);

        _adapter.Present = true;
        _adapter.Powered = false;
        Assert.False((await Core().ListAsync()).AdapterReady);
    }

    [Fact]
    public async Task Sound_is_ready_only_when_it_is_installed()
    {
        var core = Core();
        Assert.False((await core.ListAsync()).AudioReady);
        Assert.False((await core.StatusAsync()).AudioReady);
        _audio = true;
        Assert.True((await core.ListAsync()).AudioReady);
        Assert.True((await core.StatusAsync()).AudioReady);
    }

    [Fact]
    public async Task The_default_sound_check_is_false_on_this_machine_without_pipewire()
    {
        // The real check is File.Exists("/usr/bin/pipewire"); the test box has none, and the image has none in this milestone.
        var core = new BluetoothCore(_adapter, _clock, log: _log.Add);
        Assert.Equal(File.Exists("/usr/bin/pipewire"), (await core.StatusAsync()).AudioReady);
    }

    [Fact]
    public async Task Status_reports_present_and_ready()
    {
        var core = Core();
        var s = await core.StatusAsync();
        Assert.True(s.Present);
        Assert.True(s.Ready);
        _adapter.Powered = false;
        s = await core.StatusAsync();
        Assert.True(s.Present);
        Assert.False(s.Ready);
        _adapter.Present = false;
        s = await core.StatusAsync();
        Assert.False(s.Present);
        Assert.False(s.Ready);
    }

    [Fact]
    public async Task Forget_removes_the_device_with_no_session_needed()
    {
        AddDevice(Dev(Pad, "Xbox Wireless Controller", paired: true, trusted: true));
        var core = Core();
        await core.ForgetAsync(Pad);
        Assert.Null(_adapter.Find(Pad));
        Assert.Empty((await core.ListAsync()).Devices);
        Assert.False(_adapter.PairingMode);
    }

    [Fact]
    public async Task Forget_works_in_the_middle_of_a_session_too()
    {
        AddDevice(Dev(Pad, "Xbox Wireless Controller", paired: true, trusted: true));
        var core = await StartedAsync();
        await core.ForgetAsync(Pad);
        Assert.Null(_adapter.Find(Pad));
        Assert.Equal(BtPhase.Looking, (await core.PairingStatusAsync()).Phase);
    }
}
