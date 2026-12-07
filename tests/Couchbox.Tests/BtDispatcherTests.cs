using System.Text.Json;
using Couchbox.Launcher.Bluetooth;
using Xunit;

namespace Couchbox.Tests;

public class BtDispatcherTests
{
    private const string Pad = "AA:BB:CC:00:00:01";

    private readonly FakeBtAdapter _adapter = new();
    private readonly FakeBtClock _clock = new();
    private readonly List<string> _log = [];
    private readonly BtDispatcher _dispatcher;
    private readonly BluetoothCore _core;

    public BtDispatcherTests()
    {
        _core = new BluetoothCore(_adapter, _clock, () => false, _log.Add);
        _dispatcher = new BtDispatcher(_core, _log.Add);
    }

    private async Task<JsonElement> Send(string line)
    {
        var reply = await _dispatcher.HandleAsync(line, CancellationToken.None);
        Assert.DoesNotContain('\n', reply);
        return JsonDocument.Parse(reply).RootElement.Clone();
    }

    private void AddPad() =>
        _adapter.Devices.Add(new BtDevice(Pad, "Xbox Wireless Controller", null, 0x03C4, null, ["1812"], false, false, false, null, null));

    [Fact]
    public async Task Status_says_present_ready_and_sound()
    {
        var r = await Send("""{"op":"status"}""");
        Assert.True(r.GetProperty("ok").GetBoolean());
        Assert.True(r.GetProperty("present").GetBoolean());
        Assert.True(r.GetProperty("ready").GetBoolean());
        Assert.False(r.GetProperty("audioReady").GetBoolean());
    }

    [Fact]
    public async Task Status_with_no_radio()
    {
        _adapter.Present = false;
        var r = await Send("""{"op":"status"}""");
        Assert.False(r.GetProperty("present").GetBoolean());
        Assert.False(r.GetProperty("ready").GetBoolean());
    }

    [Fact]
    public async Task List_has_names_kinds_connected_and_battery_in_camel_case()
    {
        _adapter.Devices.Add(new BtDevice(Pad, "Xbox Wireless Controller", null, 0x03C4, null, [], true, true, true, 40, null));
        var r = await Send("""{"op":"list"}""");
        Assert.True(r.GetProperty("ready").GetBoolean());
        var d = r.GetProperty("devices")[0];
        Assert.Equal("Xbox Wireless Controller", d.GetProperty("name").GetString());
        Assert.Equal("controller", d.GetProperty("kind").GetString());
        Assert.True(d.GetProperty("connected").GetBoolean());
        Assert.Equal(40, d.GetProperty("battery").GetInt32());
    }

    [Fact]
    public async Task Null_fields_are_left_out()
    {
        var r = await Send("""{"op":"cancel"}""");
        Assert.False(r.GetProperty("pairing").TryGetProperty("secondsLeft", out _));
        Assert.False(r.TryGetProperty("code", out _));
        Assert.False(r.TryGetProperty("devices", out _));
    }

    [Fact]
    public async Task The_whole_pairing_dance_over_the_wire()
    {
        AddPad();
        var start = await Send("""{"op":"startPairing"}""");
        Assert.Equal("looking", start.GetProperty("pairing").GetProperty("phase").GetString());
        Assert.Equal(120, start.GetProperty("pairing").GetProperty("secondsLeft").GetInt32());

        var poll = await Send("""{"op":"pairingStatus"}""");
        var found = poll.GetProperty("pairing").GetProperty("found")[0];
        Assert.Equal("Xbox Wireless Controller", found.GetProperty("name").GetString());
        Assert.Equal("controller", found.GetProperty("kind").GetString());
        var id = found.GetProperty("id").GetString();

        var pair = await Send($$"""{"op":"pair","id":"{{id}}"}""");
        Assert.Equal("pairing", pair.GetProperty("pairing").GetProperty("phase").GetString());
        await _core.PairTask;

        var done = (await Send("""{"op":"pairingStatus"}""")).GetProperty("pairing");
        Assert.Equal("done", done.GetProperty("phase").GetString());
        Assert.Equal("controller", done.GetProperty("kind").GetString());
        Assert.False(done.GetProperty("audioReady").GetBoolean());
    }

    [Fact]
    public async Task Confirm_goes_through_with_yes_and_no_only()
    {
        AddPad();
        _adapter.PairBehavior = async (id, _) =>
            await _adapter.Agent!.RequestConfirmationAsync(id, 7) ? BtPairOutcome.Paired : BtPairOutcome.Refused;
        await Send("""{"op":"startPairing"}""");
        await Send($$"""{"op":"pair","id":"{{Pad}}"}""");
        for (var i = 0; i < 2000; i++)
        {
            var p = (await Send("""{"op":"pairingStatus"}""")).GetProperty("pairing");
            if (p.GetProperty("phase").GetString() == "code")
            {
                Assert.Equal("confirm", p.GetProperty("codeKind").GetString());
                Assert.Equal("000007", p.GetProperty("code").GetString());
                break;
            }

            await Task.Delay(2);
        }

        Assert.False((await Send("""{"op":"confirm","answer":"maybe"}""")).GetProperty("ok").GetBoolean());
        Assert.False((await Send("""{"op":"confirm"}""")).GetProperty("ok").GetBoolean());
        Assert.True((await Send("""{"op":"confirm","answer":"yes"}""")).GetProperty("ok").GetBoolean());
        await _core.PairTask;
        Assert.Equal("done", (await Send("""{"op":"pairingStatus"}""")).GetProperty("pairing").GetProperty("phase").GetString());
    }

    [Fact]
    public async Task Cancel_and_forget_work()
    {
        _adapter.Devices.Add(new BtDevice(Pad, "Pad", null, 0x03C4, null, [], true, true, false, null, null));
        await Send("""{"op":"startPairing"}""");
        var cancel = await Send("""{"op":"cancel"}""");
        Assert.Equal("idle", cancel.GetProperty("pairing").GetProperty("phase").GetString());
        Assert.False(_adapter.PairingMode);

        var forget = await Send($$"""{"op":"forget","id":"{{Pad}}"}""");
        Assert.True(forget.GetProperty("ok").GetBoolean());
        Assert.Empty(_adapter.Devices);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("{}")]
    [InlineData("""{"op":null}""")]
    [InlineData("""{"op":7}""")]
    [InlineData("""{"op":"dance"}""")]
    [InlineData("""{"op":"pair"}""")]
    [InlineData("""{"op":"pair","id":""}""")]
    [InlineData("""{"op":"forget"}""")]
    [InlineData("""{"op":"forget","id":"   "}""")]
    [InlineData("""{"op":"pair","id":"a\u0001b"}""")]
    [InlineData("""{"op":"confirm","answer":"YES"}""")]
    [InlineData("""{"op":"pair","id":"x"}""")]
    [InlineData("""{"op":"confirm","answer":"yes"}""")]
    public async Task Bad_input_is_invalid_and_never_throws(string line)
    {
        var r = await Send(line);
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Equal("invalid", r.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_oversized_request_is_invalid()
    {
        var r = await Send("{\"op\":\"forget\",\"id\":\"" + new string('a', BtDispatcher.MaxRequestChars) + "\"}");
        Assert.Equal("invalid", r.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_over_long_id_is_invalid()
    {
        var r = await Send("{\"op\":\"forget\",\"id\":\"" + new string('a', BtDispatcher.MaxIdChars + 1) + "\"}");
        Assert.Equal("invalid", r.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_adapter_exception_becomes_failed_and_only_the_op_and_exception_type_are_logged()
    {
        _adapter.Devices.Add(new BtDevice(Pad, "Secret Device Name", null, null, null, [], true, true, false, null, null));
        _adapter.ListFails = true;
        var r = await Send("""{"op":"list"}""");
        Assert.False(r.GetProperty("ok").GetBoolean());
        Assert.Equal("failed", r.GetProperty("code").GetString());
        var line = Assert.Single(_log);
        Assert.Contains("list", line);
        Assert.Contains("InvalidOperationException", line);
        Assert.DoesNotContain("Secret", line);
        Assert.DoesNotContain("AA:BB", line);
    }

    [Fact]
    public async Task A_bad_op_name_is_never_logged()
    {
        var r = await Send("""{"op":"dance AA:BB:CC:00:00:01"}""");
        Assert.Equal("invalid", r.GetProperty("code").GetString());
        Assert.Empty(_log);
    }

    [Fact]
    public async Task Requests_with_extra_fields_and_other_casing_are_accepted()
    {
        var r = await Send("""{"OP":"status","extra":[1,2,3]}""");
        Assert.True(r.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task Cancellation_passes_through_rather_than_becoming_an_error()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _dispatcher.HandleAsync("""{"op":"startPairing"}""", cts.Token));
    }
}
