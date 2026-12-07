using System.Net.Sockets;
using System.Text;
using Couchbox.Launcher.Bluetooth;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The helper's socket server and the launcher's client, over a temporary unix socket and a fake radio.</summary>
public class BtdSocketTests : IDisposable
{
    private const string Pad = "AA:BB:CC:00:00:01";

    private readonly DirectoryInfo _tmp = Directory.CreateTempSubdirectory("cbx-bt-");
    private readonly FakeBtAdapter _adapter = new();
    private readonly BtPaths _paths;

    public BtdSocketTests() => _paths = new BtPaths { RunDir = _tmp.FullName };

    public void Dispose() => _tmp.Delete(true);

    private Socket Bind()
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(_paths.SocketPath));
        listener.Listen(4);
        return listener;
    }

    [Fact]
    public async Task Server_and_client_talk_over_a_socket_and_the_server_stops_on_cancel_with_pairing_mode_off()
    {
        _adapter.Devices.Add(new BtDevice(Pad, "Xbox Wireless Controller", null, 0x03C4, null, ["1812"], false, false, false, null, -50));
        var core = new BluetoothCore(_adapter, new FakeBtClock(), () => false, _ => { });
        using var stop = new CancellationTokenSource();
        var server = BtdCli.ServeAsync(_paths, core, Bind(), stop.Token);
        var client = new SocketBtClient(_paths);

        var status = await client.StatusAsync();
        Assert.True(status!.Ready);
        var started = await client.StartPairingAsync();
        Assert.Equal(BtPhase.Looking, started!.Phase);
        Assert.True(_adapter.PairingMode);
        var looking = await client.PairingStatusAsync();
        Assert.Single(looking!.Found!);
        Assert.Equal(BtKind.Controller, looking.Found![0].Kind);
        Assert.NotNull(await client.PairAsync(Pad));
        var done = await WaitForAsync(client, BtPhase.Done);
        Assert.Equal(BtKind.Controller, done.Kind);
        var list = await client.ListAsync();
        Assert.Single(list!.Devices);
        Assert.True(await client.ForgetAsync(Pad));
        Assert.Empty((await client.ListAsync())!.Devices);

        // Stopping while a session runs leaves nothing discoverable and the radio on.
        await client.StartPairingAsync();
        Assert.True(_adapter.PairingMode);
        _adapter.Powered = false;
        stop.Cancel();
        await server.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(_adapter.PairingMode);
        Assert.True(_adapter.Powered);
    }

    private static async Task<BtPairingState> WaitForAsync(IBtClient client, BtPhase phase)
    {
        for (var i = 0; i < 500; i++)
        {
            var s = await client.PairingStatusAsync();
            if (s?.Phase == phase)
            {
                return s;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException();
    }

    [Fact]
    public async Task Requests_that_make_no_sense_come_back_as_null_not_as_errors()
    {
        var core = new BluetoothCore(_adapter, new FakeBtClock(), () => false, _ => { });
        using var stop = new CancellationTokenSource();
        var server = BtdCli.ServeAsync(_paths, core, Bind(), stop.Token);
        var client = new SocketBtClient(_paths);
        Assert.Null(await client.PairAsync(Pad));
        Assert.Null(await client.ConfirmAsync(true));
        stop.Cancel();
        await server.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Oversized_request_lines_are_dropped()
    {
        var big = new MemoryStream(Encoding.UTF8.GetBytes(new string('a', 10000) + "\n"));
        Assert.Null(await BtdCli.ReadLineAsync(big, CancellationToken.None));
        var ok = new MemoryStream(Encoding.UTF8.GetBytes("{\"op\":\"status\"}\n"));
        Assert.Equal("{\"op\":\"status\"}", await BtdCli.ReadLineAsync(ok, CancellationToken.None));
    }

    [Fact]
    public void The_client_with_no_helper_answers_null_in_every_call()
    {
        var client = new SocketBtClient(new BtPaths { RunDir = Path.Combine(_tmp.FullName, "none") });
        Assert.Null(client.StatusAsync().GetAwaiter().GetResult());
        Assert.Null(client.ListAsync().GetAwaiter().GetResult());
        Assert.Null(client.StartPairingAsync().GetAwaiter().GetResult());
        Assert.Null(client.PairingStatusAsync().GetAwaiter().GetResult());
        Assert.Null(client.CancelAsync().GetAwaiter().GetResult());
        Assert.False(client.ForgetAsync(Pad).GetAwaiter().GetResult());
    }

    [Fact]
    public void The_default_socket_is_where_the_image_puts_it()
    {
        Assert.Equal("/run/couchbox-bt/bt.sock", BtPaths.Default.SocketPath);
        Assert.Equal(4096, BtdCli.MaxRequestBytes);
    }
}
