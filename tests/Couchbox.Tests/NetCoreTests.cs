using Couchbox.Launcher.Network;
using Xunit;

namespace Couchbox.Tests;

public sealed class ManualTime : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => 1000;

    public override long GetTimestamp() => _ticks;

    public void Advance(TimeSpan by) => _ticks += (long)by.TotalMilliseconds;
}

public sealed class FakeRunner : ICommandRunner
{
    public List<string> Calls { get; } = [];

    public string Address { get; set; } = "192.168.1.42";

    public CommandResult ConnectResult { get; set; } = new(0, string.Empty, string.Empty);

    public string IwdJson { get; set; } = SystemParserTests.IwdJson;

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellation = default)
    {
        var line = file + " " + string.Join(' ', args);
        Calls.Add(line);
        var text = (file, args.Count > 0 ? args[^1] : string.Empty) switch
        {
            ("ip", _) when line.Contains("addr show") => Addr(),
            ("ip", _) when line.Contains("route show") =>
                """[{"dst":"default","gateway":"192.168.1.1","dev":"eth0","metric":100}]""",
            ("resolvectl", _) => "Link 2 (eth0): 192.168.1.1 1.1.1.1\nLink 4 (wlan0): 192.168.1.1\n",
            ("busctl", "GetManagedObjects") => IwdJson,
            ("busctl", "Scanning") => """{"type":"b","data":false}""",
            ("busctl", "GetOrderedNetworks") =>
                """{"type":"a(on)","data":[[["/net/connman/iwd/0/3/486f6d65_psk",-4000],["/net/connman/iwd/0/3/436166652_psk",-7000]]]}""",
            _ => string.Empty,
        };
        if (file == "busctl" && args.Contains("Connect"))
        {
            return Task.FromResult(ConnectResult);
        }

        return Task.FromResult(new CommandResult(0, text, string.Empty));
    }

    private string Addr() => SystemParserTests.AddrJson.Replace("192.168.1.42", Address);
}

public class NetCoreTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("couchbox-net-");
    private readonly FakeRunner _run = new();
    private readonly ManualTime _time = new();
    private readonly NetPaths _paths;
    private readonly NetCore _core;

    public NetCoreTests()
    {
        _paths = new NetPaths
        {
            DataDir = Path.Combine(_dir.FullName, "data"),
            NetworkdDir = Path.Combine(_dir.FullName, "networkd"),
            SocketDir = Path.Combine(_dir.FullName, "sock"),
            SysClassNet = Path.Combine(_dir.FullName, "sys"),
        };
        Directory.CreateDirectory(Path.Combine(_paths.SysClassNet, "eth0", "device"));
        Directory.CreateDirectory(Path.Combine(_paths.SysClassNet, "wlan0", "device"));
        Directory.CreateDirectory(Path.Combine(_paths.SysClassNet, "wlan0", "wireless"));
        Directory.CreateDirectory(Path.Combine(_paths.SysClassNet, "docker0"));
        Directory.CreateDirectory(_paths.NetworkdDir);
        _core = new NetCore(_run, _paths, _time);
    }

    public void Dispose() => _dir.Delete(true);

    private static NetRequest Manual(string address = "192.168.1.50", string gateway = "192.168.1.1") =>
        new("set", "eth0", Mode: "manual", Address: address, Mask: "255.255.255.0", Gateway: gateway, Dns1: "1.1.1.1", Dns2: "8.8.8.8");

    private string NetworkdFilePath => Path.Combine(_paths.NetworkdDir, "10-couchbox-eth0.network");

    [Fact]
    public async Task Status_lists_wired_and_wifi_with_addresses_and_skips_virtual_ones()
    {
        var status = await _core.StatusAsync();

        Assert.Equal(new[] { "Wired", "Wi-Fi" }, status.Interfaces.Select(i => i.Name).ToArray());
        var wired = status.Interfaces[0];
        Assert.Equal(LinkState.Connected, wired.State);
        Assert.Equal("192.168.1.42", wired.Address);
        Assert.Equal("255.255.255.0", wired.SubnetMask);
        Assert.Equal("192.168.1.1", wired.Gateway);
        Assert.Equal(new[] { "192.168.1.1", "1.1.1.1" }, wired.Dns);
        Assert.Equal(ConnectionMode.Automatic, wired.Mode);
        Assert.True(status.HasWifi);
        var wifi = status.Interfaces[1];
        Assert.Equal("Home", wifi.Ssid);
        Assert.Equal(LinkState.Connecting, wifi.State); // associated, no address yet in the fixture
        Assert.Null(wifi.Address);
    }

    [Fact]
    public async Task No_wifi_adapter_means_no_wifi_card()
    {
        Directory.Delete(Path.Combine(_paths.SysClassNet, "wlan0"), true);

        var status = await _core.StatusAsync();

        Assert.False(status.HasWifi);
        Assert.Single(status.Interfaces);
    }

    [Fact]
    public async Task Scan_returns_bars_lock_and_saved_flags()
    {
        var scan = await _core.ScanAsync(null);

        Assert.True(scan.Ok);
        Assert.Equal(new[] { "Home", "Cafe" }, scan.Networks.Select(n => n.Ssid).ToArray());
        Assert.Equal(4, scan.Networks[0].Bars);
        Assert.True(scan.Networks[0].Connected);
        Assert.True(scan.Networks[0].Known);
        Assert.Equal(2, scan.Networks[1].Bars);
        Assert.True(scan.Networks[1].Secured);
        Assert.False(scan.Networks[1].Known);
    }

    [Fact]
    public async Task Connecting_writes_a_root_only_profile_and_never_puts_the_password_on_a_command_line()
    {
        var result = await _core.ConnectAsync(null, "Cafe", "hunter2hunter2");

        Assert.True(result.Ok);
        var file = Path.Combine(_paths.IwdStateDir, "Cafe.psk");
        Assert.Contains("Passphrase=hunter2hunter2", File.ReadAllText(file));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.DoesNotContain(_run.Calls, c => c.Contains("hunter2"));
    }

    [Fact]
    public async Task A_refused_password_is_reported_and_the_profile_is_removed()
    {
        _run.ConnectResult = new CommandResult(1, string.Empty, "Call failed: Operation failed");

        var result = await _core.ConnectAsync(null, "Cafe", "wrongwrong1");

        Assert.False(result.Ok);
        Assert.Equal(NetCodes.WrongPassword, result.Code);
        Assert.Equal("Wrong password, try again.", result.Message);
        Assert.False(File.Exists(Path.Combine(_paths.IwdStateDir, "Cafe.psk")));
    }

    [Fact]
    public async Task A_failed_retry_keeps_the_old_saved_password()
    {
        Directory.CreateDirectory(_paths.IwdStateDir);
        var file = Path.Combine(_paths.IwdStateDir, "Home.psk");
        File.WriteAllText(file, "[Security]\nPassphrase=oldoldold1\n");
        _run.ConnectResult = new CommandResult(1, string.Empty, "Call failed: Operation failed");

        await _core.ConnectAsync(null, "Home", "newnewnew1");

        Assert.Contains("oldoldold1", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("Cafe", "short")]
    [InlineData("Cafe", "")]
    [InlineData("", "longenough1")]
    [InlineData("Nowhere", "longenough1")]
    public async Task Bad_connect_requests_are_refused(string ssid, string password)
    {
        var result = await _core.ConnectAsync(null, ssid, password);

        Assert.False(result.Ok);
        Assert.DoesNotContain(_run.Calls, c => c.Contains(" Connect"));
    }

    [Fact]
    public async Task Forget_removes_the_saved_network()
    {
        Directory.CreateDirectory(_paths.IwdStateDir);
        var file = Path.Combine(_paths.IwdStateDir, "Home.psk");
        File.WriteAllText(file, "x");

        var result = await _core.ForgetAsync(null, "Home");

        Assert.True(result.Ok);
        Assert.False(File.Exists(file));
        Assert.Contains(_run.Calls, c => c.Contains("KnownNetwork Forget"));
    }

    [Fact]
    public async Task Manual_settings_are_written_applied_and_put_on_trial()
    {
        var result = await _core.SetAsync(Manual());

        Assert.True(result.Ok);
        Assert.Contains("Address=192.168.1.50/24", File.ReadAllText(NetworkdFilePath));
        Assert.Contains(_run.Calls, c => c == "networkctl reconfigure eth0");
        Assert.True(File.Exists(_paths.PendingFile));
        var status = await _core.StatusAsync();
        Assert.Equal(60, status.Pending!.SecondsLeft);
        Assert.Equal(ConnectionMode.Manual, status.Interfaces[0].Mode);
        Assert.Equal("192.168.1.50", status.Interfaces[0].Manual!.Address);
    }

    [Fact]
    public async Task Invalid_manual_settings_are_refused_again_on_the_privileged_side()
    {
        var result = await _core.SetAsync(Manual(gateway: "10.9.9.9"));

        Assert.False(result.Ok);
        Assert.Contains("gateway", result.Errors!.Keys);
        Assert.False(File.Exists(NetworkdFilePath));
        Assert.False(File.Exists(_paths.PendingFile));
    }

    [Theory]
    [InlineData("lo")]
    [InlineData("docker0")]
    [InlineData("eth0\nDHCP=yes")]
    [InlineData("nope")]
    [InlineData("")]
    public async Task Unknown_or_unsafe_interfaces_are_refused(string name)
    {
        var result = await _core.SetAsync(Manual() with { Interface = name });

        Assert.False(result.Ok);
        Assert.Empty(Directory.GetFiles(_paths.NetworkdDir));
    }

    [Fact]
    public async Task Unconfirmed_goes_back_after_a_minute()
    {
        await _core.SetAsync(Manual());

        _time.Advance(TimeSpan.FromSeconds(59));
        await _core.TickAsync();
        Assert.True(File.Exists(NetworkdFilePath));

        _time.Advance(TimeSpan.FromSeconds(2));
        await _core.TickAsync();

        Assert.False(File.Exists(NetworkdFilePath));
        Assert.False(File.Exists(_paths.PendingFile));
        Assert.Empty(new NetStore(_paths).Load());
        var status = await _core.StatusAsync();
        Assert.Null(status.Pending);
        Assert.True(status.Reverted);
        Assert.Equal(ConnectionMode.Automatic, status.Interfaces[0].Mode);
    }

    [Fact]
    public async Task Unconfirmed_goes_back_even_when_everything_looks_fine()
    {
        await _core.SetAsync(Manual());
        _run.Address = "192.168.1.50"; // the new address is held and the gateway answers; still not kept

        _time.Advance(TimeSpan.FromSeconds(61));
        await _core.TickAsync();

        Assert.False(File.Exists(NetworkdFilePath));
        Assert.True((await _core.StatusAsync()).Reverted);
    }

    [Fact]
    public async Task Confirm_keeps_the_settings_for_good()
    {
        await _core.SetAsync(Manual());

        Assert.True((await _core.ConfirmAsync()).Ok);
        _time.Advance(TimeSpan.FromMinutes(5));
        await _core.TickAsync();

        Assert.True(File.Exists(NetworkdFilePath));
        Assert.False(File.Exists(_paths.PendingFile));
        Assert.Null((await _core.StatusAsync()).Pending);
    }

    [Fact]
    public async Task Automatic_is_always_possible_even_during_a_trial()
    {
        await _core.SetAsync(Manual());

        var result = await _core.SetAsync(new NetRequest("set", "eth0", Mode: "automatic"));

        Assert.True(result.Ok);
        Assert.False(File.Exists(NetworkdFilePath));
        Assert.Null((await _core.StatusAsync()).Pending);
        Assert.Empty(new NetStore(_paths).Load());
    }

    [Fact]
    public async Task A_second_manual_change_waits_for_the_first()
    {
        await _core.SetAsync(Manual());

        var result = await _core.SetAsync(Manual("192.168.1.60"));

        Assert.Equal(NetCodes.Busy, result.Code);
    }

    [Fact]
    public async Task A_restarted_service_picks_the_trial_up_again_from_disk()
    {
        await _core.SetAsync(Manual());
        var again = new NetCore(_run, _paths, _time);

        again.ResumePending();

        Assert.NotNull((await again.StatusAsync()).Pending);
    }

    [Fact]
    public async Task A_power_cut_during_a_trial_puts_the_old_settings_back_at_boot()
    {
        await _core.SetAsync(Manual());
        File.Delete(NetworkdFilePath);

        NetCore.ApplyAtBoot(_paths);

        Assert.False(File.Exists(NetworkdFilePath));
        Assert.False(File.Exists(_paths.PendingFile));
        Assert.True(File.Exists(_paths.NoticeFile));
        Assert.Empty(new NetStore(_paths).Load());
    }

    [Fact]
    public void Boot_writes_networkd_files_for_confirmed_manual_connections_and_makes_the_state_dirs()
    {
        new NetStore(_paths).Set(
            "eth0",
            new ConnectionConfig(ConnectionMode.Manual, "192.168.1.50", 24, "192.168.1.1", ["1.1.1.1"]));
        File.WriteAllText(Path.Combine(_paths.NetworkdDir, "10-couchbox-stale.network"), "old");

        NetCore.ApplyAtBoot(_paths);

        Assert.Contains("Address=192.168.1.50/24", File.ReadAllText(NetworkdFilePath));
        Assert.False(File.Exists(Path.Combine(_paths.NetworkdDir, "10-couchbox-stale.network")));
        Assert.True(Directory.Exists(_paths.IwdStateDir));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(_paths.IwdStateDir));
    }

    [Fact]
    public void A_first_boot_with_nothing_saved_works()
    {
        Directory.Delete(_paths.NetworkdDir);

        NetCore.ApplyAtBoot(_paths);

        Assert.True(Directory.Exists(_paths.IwdStateDir));
        Assert.Empty(Directory.GetFiles(_paths.NetworkdDir));
    }

    [Fact]
    public void A_hand_edited_bad_entry_in_the_saved_file_is_dropped()
    {
        Directory.CreateDirectory(_paths.DataDir);
        File.WriteAllText(
            _paths.ConnectionsFile,
            """{"version":1,"connections":{"eth0":{"mode":"manual","address":"999.1.1.1","prefix":24,"gateway":"192.168.1.1","dns":["1.1.1.1"]},"bad name":{"mode":"automatic"}}}""");

        Assert.Empty(new NetStore(_paths).Load());
    }

    [Fact]
    public async Task The_dispatcher_answers_json_lines_and_rejects_junk()
    {
        var d = new NetDispatcher(_core);

        var status = await d.HandleAsync("""{"op":"status"}""", default);
        var junk = await d.HandleAsync("not json", default);
        var unknown = await d.HandleAsync("""{"op":"reboot"}""", default);

        Assert.Contains("\"interfaces\"", status);
        Assert.Contains("\"ok\":false", junk);
        Assert.Contains("\"ok\":false", unknown);
    }

    [Fact]
    public async Task The_socket_round_trip_works_end_to_end()
    {
        var paths = _paths with { SocketDir = Path.Combine(_dir.FullName, "run") };
        using var stop = new CancellationTokenSource();
        var core = new NetCore(_run, paths, _time);
        var server = NetdCli.ServeAsync(paths, _run, null, stop.Token, core);
        var client = new SocketNetClient(paths);

        NetStatus? status = null;
        for (var i = 0; i < 50 && status is null; i++)
        {
            status = await client.GetStatusAsync();
            if (status is null)
            {
                await Task.Delay(50);
            }
        }

        var bad = await client.SetAsync("eth0", ConnectionMode.Manual, new ManualFields("x", "y", "z", "", null));
        var set = await client.SetAsync("eth0", ConnectionMode.Manual, new ManualFields("192.168.1.50", "255.255.255.0", "192.168.1.1", "1.1.1.1", null));
        var confirm = await client.ConfirmAsync();
        // The server removes the socket file when it stops, so read its mode while it still runs.
        var socketMode = File.GetUnixFileMode(paths.SocketPath);
        stop.Cancel();
        await server;

        Assert.Equal(2, status!.Interfaces.Length);
        Assert.True(set.Ok);
        Assert.False(bad.Ok);
        Assert.True(bad.Errors!.ContainsKey("address"));
        Assert.True(confirm.Ok);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, socketMode);
    }

    [Fact]
    public async Task The_client_says_so_when_the_service_is_not_there()
    {
        var client = new SocketNetClient(_paths with { SocketDir = Path.Combine(_dir.FullName, "nothing") });

        Assert.Null(await client.GetStatusAsync());
        var result = await client.ConfirmAsync();
        Assert.False(result.Ok);
        Assert.Equal(SocketNetClient.Unavailable, result.Message);
    }
}
