using System.Reflection;
using Couchbox.Launcher.Bluetooth;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Pin;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The Bluetooth page, driven with arrows, Enter and Esc against the scripted mock, without any markup.</summary>
public class BluetoothViewModelTests
{
    private readonly MockBtClient _client = new() { SessionPolls = 120 };
    private readonly BluetoothViewModel _vm;

    public BluetoothViewModelTests() => _vm = new BluetoothViewModel(_client);

    private async Task<BluetoothViewModel> Open()
    {
        await _vm.TickAsync();
        return _vm;
    }

    private void Press(NavCommand command) => _vm.Handle(command);

    private async Task Choose(string id)
    {
        var direction = NavCommand.Down;
        for (var guard = 0; _vm.FocusId != id; guard++)
        {
            Assert.True(guard < 50, "could not reach " + id);
            var before = _vm.FocusId;
            Press(direction);
            if (_vm.FocusId == before)
            {
                direction = NavCommand.Up;
            }
        }

        Press(NavCommand.Select);
        await _vm.Work;
    }

    private async Task Ticks(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await _vm.TickAsync();
        }
    }

    private async Task StartAdding()
    {
        await Open();
        await Choose(BluetoothViewModel.AddId);
        Assert.Equal(BluetoothView.Add, _vm.View);
    }

    private async Task Pair(string deviceId)
    {
        await StartAdding();
        await Ticks(5);
        await Choose(BluetoothViewModel.FoundPrefix + deviceId);
    }

    [Fact]
    public async Task The_first_look_shows_the_list_with_add_a_device_first_and_the_known_devices_as_rows()
    {
        await Open();
        Assert.Equal(BluetoothView.List, _vm.View);
        Assert.Equal("Add a device", _vm.Items[0].Label);
        Assert.Equal(BluetoothViewModel.AddId, _vm.FocusId);
        Assert.Equal(new[] { "Xbox Wireless Controller", "DualSense Wireless Controller", "Logitech K380" }, _vm.Items.Skip(1).Select(i => i.Label).ToArray());
    }

    [Fact]
    public void Rows_say_the_kind_in_words_connected_or_not_and_the_battery_only_when_known()
    {
        Assert.Equal("controller", BluetoothViewModel.KindWord(BtKind.Controller));
        Assert.Equal("headphones", BluetoothViewModel.KindWord(BtKind.Headphones));
        Assert.Equal("speaker", BluetoothViewModel.KindWord(BtKind.Speaker));
        Assert.Equal("keyboard", BluetoothViewModel.KindWord(BtKind.Keyboard));
        Assert.Equal("mouse", BluetoothViewModel.KindWord(BtKind.Mouse));
        Assert.Equal("remote", BluetoothViewModel.KindWord(BtKind.Remote));
        Assert.Equal("other device", BluetoothViewModel.KindWord(BtKind.Other));
        Assert.Equal("Connected", BluetoothViewModel.ConnectedWord(true));
        Assert.Equal("Not connected", BluetoothViewModel.ConnectedWord(false));
        Assert.Equal("Battery 40%", BluetoothViewModel.BatteryWord(40));
        Assert.Null(BluetoothViewModel.BatteryWord(null));
    }

    [Fact]
    public async Task No_radio_shows_only_back_and_back_is_not_used_so_the_page_is_left()
    {
        var vm = new BluetoothViewModel(new MockBtClient(radio: false));
        await vm.TickAsync();
        Assert.Equal(BluetoothView.NoRadio, vm.View);
        Assert.Equal(new[] { "Back" }, vm.Items.Select(i => i.Label).ToArray());
        Assert.False(vm.Handle(NavCommand.Back));
        Assert.False(vm.LeaveRequested);
        vm.Handle(NavCommand.Select);
        Assert.True(vm.LeaveRequested);
    }

    [Fact]
    public async Task A_helper_that_cannot_be_reached_is_the_same_message()
    {
        _client.Unreachable = true;
        await Open();
        Assert.Equal(BluetoothView.NoRadio, _vm.View);
    }

    [Fact]
    public async Task The_message_comes_back_to_the_list_once_the_radio_is_ready()
    {
        _client.Unreachable = true;
        await Open();
        _client.Unreachable = false;
        await Ticks(BluetoothViewModel.ListEveryTicks + 1);
        Assert.Equal(BluetoothView.List, _vm.View);
    }

    [Fact]
    public async Task Adding_starts_with_cancel_focused_then_found_devices_appear_one_by_one_in_order()
    {
        await StartAdding();
        Assert.Equal(new[] { "Cancel" }, _vm.Items.Select(i => i.Label).ToArray());
        Assert.Equal(BluetoothViewModel.CancelId, _vm.FocusId);

        await Ticks(1);
        Assert.Equal(new[] { "Wireless Keyboard" }, _vm.Found.Select(f => f.Name).ToArray());
        Assert.Equal(BluetoothViewModel.FoundPrefix + MockBtClient.Keyboard, _vm.FocusId);

        await Ticks(4);
        Assert.Equal(5, _vm.Found.Count);
        Assert.Equal(BluetoothViewModel.CancelId, _vm.Items[^1].Id);
        Assert.Equal(BtKind.Headphones, _vm.Found[1].Kind);
    }

    [Fact]
    public async Task The_highlight_stays_put_while_more_devices_turn_up()
    {
        await StartAdding();
        await Ticks(2);
        Press(NavCommand.Down);
        Assert.Equal(BluetoothViewModel.FoundPrefix + MockBtClient.Headphones, _vm.FocusId);
        await Ticks(3);
        Assert.Equal(BluetoothViewModel.FoundPrefix + MockBtClient.Headphones, _vm.FocusId);
    }

    [Fact]
    public async Task A_keyboard_asks_for_a_typed_number_then_is_done()
    {
        await Pair(MockBtClient.Keyboard);
        Assert.Equal(BluetoothView.Pairing, _vm.View);
        Assert.Equal("Wireless Keyboard", _vm.PairingName);

        await Ticks(2);
        Assert.Equal(BluetoothView.Code, _vm.View);
        Assert.Equal(BtCodeKind.TypeOnKeyboard, _vm.CodeKind);
        Assert.Equal("482913", _vm.Code);
        Assert.Equal(new[] { "Cancel" }, _vm.Items.Select(i => i.Label).ToArray());

        await Ticks(2);
        Assert.Equal(BluetoothView.Done, _vm.View);
        Assert.Equal(new[] { "OK" }, _vm.Items.Select(i => i.Label).ToArray());
        Assert.False(_vm.ShowDoneLagWarning);
    }

    [Fact]
    public async Task A_device_that_shows_a_number_gets_yes_and_no_and_yes_finishes()
    {
        await Pair(MockBtClient.Speaker);
        await Ticks(2);
        Assert.Equal(BluetoothView.Code, _vm.View);
        Assert.Equal(BtCodeKind.Confirm, _vm.CodeKind);
        Assert.Equal("730264", _vm.Code);
        Assert.Equal(new[] { "Yes", "No" }, _vm.Items.Select(i => i.Label).ToArray());

        await Choose(BluetoothViewModel.YesId);
        Assert.Equal(BluetoothView.Done, _vm.View);
        Assert.Contains("confirm:yes", _client.Calls);
    }

    [Fact]
    public async Task Saying_no_to_the_number_is_a_failure_with_try_again()
    {
        await Pair(MockBtClient.Speaker);
        await Ticks(2);
        await Choose(BluetoothViewModel.NoId);
        Assert.Equal(BluetoothView.Failed, _vm.View);
        Assert.Equal(new[] { "Try again", "Back" }, _vm.Items.Select(i => i.Label).ToArray());
    }

    [Fact]
    public async Task Headphones_and_speakers_get_the_lag_warning_and_the_sound_note_but_a_remote_does_not()
    {
        await Pair(MockBtClient.Headphones);
        await Ticks(2);
        Assert.Equal(BluetoothView.Done, _vm.View);
        Assert.True(_vm.ShowDoneLagWarning);
        Assert.True(_vm.ShowNoSoundNote);
        await Choose(BluetoothViewModel.OkId);
        Assert.True(_vm.ShowListLagWarning);

        var vm = new BluetoothViewModel(new MockBtClient());
        await vm.TickAsync();
        Assert.False(vm.ShowListLagWarning);
    }

    [Fact]
    public async Task The_sound_note_goes_away_when_sound_is_installed()
    {
        _client.AudioReady = true;
        await Pair(MockBtClient.Headphones);
        await Ticks(2);
        Assert.True(_vm.ShowDoneLagWarning);
        Assert.False(_vm.ShowNoSoundNote);
    }

    [Fact]
    public async Task A_remote_is_done_without_any_sound_words()
    {
        await Pair(MockBtClient.Remote);
        await Ticks(2);
        Assert.Equal(BluetoothView.Done, _vm.View);
        Assert.False(_vm.ShowDoneLagWarning);
        Assert.False(_vm.ShowNoSoundNote);
        await Choose(BluetoothViewModel.OkId);
        Assert.Contains("Smart TV Remote", _vm.Items.Select(i => i.Label));
        Assert.False(_vm.ShowListLagWarning);
    }

    [Fact]
    public async Task The_pad_that_fails_says_so_and_try_again_looks_again_and_back_returns_to_the_list()
    {
        await Pair(MockBtClient.BadPad);
        await Ticks(2);
        Assert.Equal(BluetoothView.Failed, _vm.View);

        await Choose(BluetoothViewModel.RetryId);
        Assert.Equal(BluetoothView.Add, _vm.View);
        Assert.Equal(2, _client.Calls.Count(c => c == "start"));

        Press(NavCommand.Back);
        await _vm.Work;
        Assert.Equal(BluetoothView.List, _vm.View);
    }

    [Fact]
    public async Task A_search_nobody_finishes_times_out_after_the_session_length()
    {
        _client.SessionPolls = 3;
        await StartAdding();
        await Ticks(3);
        Assert.Equal(BluetoothView.Failed, _vm.View);
    }

    [Fact]
    public async Task A_helper_that_forgot_the_session_is_a_failure_not_a_frozen_page()
    {
        await StartAdding();
        _client.Unreachable = true;
        await Ticks(1);
        Assert.Equal(BluetoothView.Failed, _vm.View);
    }

    [Fact]
    public async Task Cancel_and_Back_end_pairing_mode_and_go_to_the_list()
    {
        await StartAdding();
        Assert.True(_client.SessionActive);
        Assert.True(_vm.Handle(NavCommand.Back));
        await _vm.Work;
        Assert.Equal(BluetoothView.List, _vm.View);
        Assert.False(_client.SessionActive);
        Assert.Contains("cancel", _client.Calls);

        await Choose(BluetoothViewModel.AddId);
        await Choose(BluetoothViewModel.CancelId);
        Assert.False(_client.SessionActive);
        Assert.Equal(2, _client.Calls.Count(c => c == "cancel"));
    }

    [Fact]
    public async Task Back_while_pairing_cancels_too()
    {
        await Pair(MockBtClient.Keyboard);
        Assert.True(_vm.Handle(NavCommand.Back));
        Assert.False(_client.SessionActive);
        Assert.Equal(BluetoothView.List, _vm.View);
    }

    [Fact]
    public async Task Leaving_the_page_while_adding_sends_cancel()
    {
        await StartAdding();
        _vm.Leave();
        await Task.Yield();
        Assert.False(_client.SessionActive);
        Assert.Contains("cancel", _client.Calls);
    }

    [Fact]
    public async Task Leaving_the_page_after_a_finished_pairing_clears_it_too_and_leaving_the_list_sends_nothing()
    {
        await Pair(MockBtClient.Remote);
        await Ticks(2);
        _vm.Leave();
        await Task.Yield();
        Assert.Contains("cancel", _client.Calls);

        var quiet = new MockBtClient();
        var vm = new BluetoothViewModel(quiet);
        await vm.TickAsync();
        vm.Leave();
        Assert.DoesNotContain("cancel", quiet.Calls);
        Assert.DoesNotContain("start", quiet.Calls);
    }

    [Fact]
    public async Task A_stopped_page_ignores_late_answers()
    {
        await StartAdding();
        _vm.Leave();
        var view = _vm.View;
        await Ticks(2);
        Assert.Equal(view, _vm.View);
    }

    [Fact]
    public async Task Choosing_a_device_asks_forget_this_device_with_keep_focused_and_keep_changes_nothing()
    {
        await Open();
        Press(NavCommand.Down);
        Press(NavCommand.Select);
        Assert.Equal(BluetoothView.Forget, _vm.View);
        Assert.Equal("Xbox Wireless Controller", _vm.Forgetting?.Name);
        Assert.Equal(new[] { "Forget", "Keep" }, _vm.Items.Select(i => i.Label).ToArray());
        Assert.Equal(BluetoothViewModel.KeepId, _vm.FocusId);

        Press(NavCommand.Select);
        await _vm.Work;
        Assert.Equal(BluetoothView.List, _vm.View);
        Assert.Equal(4, _vm.Items.Count);
        Assert.DoesNotContain(_client.Calls, c => c.StartsWith("forget", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Forget_removes_it_and_says_forgotten()
    {
        await Open();
        Press(NavCommand.Down);
        Press(NavCommand.Select);
        await Choose(BluetoothViewModel.ForgetId);
        Assert.Equal(BluetoothView.List, _vm.View);
        Assert.Equal("Forgotten.", _vm.Message);
        Assert.DoesNotContain("Xbox Wireless Controller", _vm.Items.Select(i => i.Label));
        Assert.Equal(BluetoothViewModel.AddId, _vm.FocusId);
    }

    [Fact]
    public async Task Back_on_the_forget_question_keeps_the_device()
    {
        await Open();
        Press(NavCommand.Down);
        Press(NavCommand.Select);
        Assert.True(_vm.Handle(NavCommand.Back));
        Assert.Equal(BluetoothView.List, _vm.View);
        Assert.Equal(4, _vm.Items.Count);
    }

    [Fact]
    public async Task Back_on_the_list_is_left_to_the_navigation_so_the_page_closes()
    {
        await Open();
        Assert.False(_vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Arrows_stop_at_the_ends_and_never_leave_the_page_items()
    {
        await Open();
        Press(NavCommand.Up);
        Assert.Equal(BluetoothViewModel.AddId, _vm.FocusId);
        for (var i = 0; i < 10; i++)
        {
            Press(NavCommand.Down);
        }

        Assert.Equal(BluetoothViewModel.DevicePrefix + "mock-k380", _vm.FocusId);
    }

    [Fact]
    public async Task The_list_is_asked_for_again_every_few_ticks_not_every_second()
    {
        var counting = new CountingClient();
        var vm = new BluetoothViewModel(counting);
        await vm.TickAsync();
        for (var i = 0; i < BluetoothViewModel.ListEveryTicks * 2; i++)
        {
            await vm.TickAsync();
        }

        Assert.InRange(counting.Lists, 2, 4);
    }

    [Fact]
    public async Task While_adding_only_the_session_is_polled_not_the_list()
    {
        var counting = new CountingClient();
        var vm = new BluetoothViewModel(counting);
        await vm.TickAsync();
        vm.Handle(NavCommand.Select);
        await vm.Work;
        var lists = counting.Lists;
        for (var i = 0; i < 6; i++)
        {
            await vm.TickAsync();
        }

        Assert.Equal(lists, counting.Lists);
        Assert.Equal(6, counting.Polls);
    }

    [Fact]
    public void The_page_model_has_no_pin_of_its_own()
    {
        // Settings asks for the PIN once, on the way in. Nothing in Bluetooth may ask again.
        var types = typeof(BluetoothViewModel).GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(f => f.FieldType)
            .Concat(typeof(BluetoothViewModel).GetProperties(BindingFlags.Instance | BindingFlags.Public).Select(p => p.PropertyType))
            .Concat(typeof(BluetoothViewModel).GetConstructors().SelectMany(c => c.GetParameters().Select(p => p.ParameterType)));
        Assert.DoesNotContain(types, t => t.Namespace == typeof(PinSession).Namespace);
        Assert.DoesNotContain(typeof(BluetoothViewModel).GetMethods().Select(m => m.Name), n => n.Contains("Pin", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_wording_is_exactly_the_agreed_wording()
    {
        Assert.Equal("This box has no Bluetooth, or it isn't ready.", BluetoothViewModel.NoRadioText);
        Assert.Equal("Wired controllers and USB receivers still work.", BluetoothViewModel.NoRadioHelp);
        Assert.Equal("No devices yet. Choose Add a device.", BluetoothViewModel.EmptyText);
        Assert.Equal("Bluetooth sound can lag in games. For play, a cable or the TV speakers is better.", BluetoothViewModel.LagText);
        Assert.Equal("Sound over Bluetooth isn't ready on this box yet.", BluetoothViewModel.NoSoundText);
        Assert.Equal("Put your device in pairing mode, then wait. This box is looking for devices.", BluetoothViewModel.AddText);
        Assert.Equal("Xbox: hold the pairing button on the front until the light blinks fast. PlayStation: hold the PlayStation and Share buttons together. 8BitDo and others: use the device's own pairing switch.", BluetoothViewModel.AddHelp);
        Assert.Equal("Looking for devices…", BluetoothViewModel.LookingText);
        Assert.Equal("Type this number on the keyboard, then press Enter.", BluetoothViewModel.TypeCodeText);
        Assert.Equal("Does the device show this number?", BluetoothViewModel.ConfirmCodeText);
        Assert.Equal("Paired. You can use it now.", BluetoothViewModel.DoneText);
        Assert.Equal("Couldn't pair. Move the device closer and try again.", BluetoothViewModel.FailedText);
        Assert.Equal("Forget this device?", BluetoothViewModel.ForgetQuestion);
        Assert.Equal("Forgotten.", BluetoothViewModel.ForgottenText);
    }

    [Fact]
    public async Task The_mock_with_no_radio_cannot_start_and_says_so()
    {
        var mock = new MockBtClient(radio: false);
        var state = await mock.StartPairingAsync();
        Assert.Equal(BtPhase.Failed, state!.Phase);
        Assert.Equal(BtFailReason.NoRadio, state.Reason);
    }

    [Fact]
    public void The_environment_value_picks_the_mock()
    {
        Assert.NotNull(MockBtClient.FromEnvironment("1"));
        Assert.False(MockBtClient.FromEnvironment("noradio").StatusAsync().Result!.Ready);
        Assert.True(MockBtClient.FromEnvironment("1").StatusAsync().Result!.Ready);
    }

    private sealed class CountingClient : IBtClient
    {
        private readonly MockBtClient _inner = new();

        public int Lists { get; private set; }

        public int Polls { get; private set; }

        public Task<BtStatusInfo?> StatusAsync(CancellationToken ct = default) => _inner.StatusAsync(ct);

        public Task<BtList?> ListAsync(CancellationToken ct = default)
        {
            Lists++;
            return _inner.ListAsync(ct);
        }

        public Task<BtPairingState?> StartPairingAsync(CancellationToken ct = default) => _inner.StartPairingAsync(ct);

        public Task<BtPairingState?> PairingStatusAsync(CancellationToken ct = default)
        {
            Polls++;
            return _inner.PairingStatusAsync(ct);
        }

        public Task<BtPairingState?> PairAsync(string id, CancellationToken ct = default) => _inner.PairAsync(id, ct);

        public Task<BtPairingState?> ConfirmAsync(bool yes, CancellationToken ct = default) => _inner.ConfirmAsync(yes, ct);

        public Task<BtPairingState?> CancelAsync(CancellationToken ct = default) => _inner.CancelAsync(ct);

        public Task<bool> ForgetAsync(string id, CancellationToken ct = default) => _inner.ForgetAsync(id, ct);
    }
}
