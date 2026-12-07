using System.Net;
using System.Text;
using System.Text.Json;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;
using Couchbox.Launcher.Network;
using Xunit;

namespace Couchbox.Tests;

internal static class Dns53
{
    public static void Name(List<byte> b, string name)
    {
        foreach (var l in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var raw = Encoding.UTF8.GetBytes(l);
            b.Add((byte)raw.Length);
            b.AddRange(raw);
        }

        b.Add(0);
    }

    public static void U16(List<byte> b, int v)
    {
        b.Add((byte)(v >> 8));
        b.Add((byte)v);
    }

    public static void Header(List<byte> b, int answers)
    {
        U16(b, 0);
        U16(b, 0x8400);
        U16(b, 0);
        U16(b, answers);
        U16(b, 0);
        U16(b, 0);
    }

    public static void Record(List<byte> b, int type, Action<List<byte>> name, byte[] data)
    {
        name(b);
        U16(b, type);
        U16(b, 1);
        b.AddRange([0, 0, 0, 120]);
        U16(b, data.Length);
        b.AddRange(data);
    }
}

public class MdnsCodecTests
{
    [Fact]
    public void The_query_asks_for_ptr_of_smb_tcp_local()
    {
        var q = MdnsCodec.BuildQuery("_smb._tcp.local", MdnsCodec.TypePtr);
        Assert.Equal(1, (q[4] << 8) | q[5]);
        Assert.Equal(4, q[12]);
        Assert.Equal("_smb", Encoding.ASCII.GetString(q, 13, 4));
        Assert.Equal(new byte[] { 0, 12, 0x80, 1 }, q[^4..]);
    }

    private static byte[] Answer()
    {
        var b = new List<byte>();
        Dns53.Header(b, 3);
        // PTR _smb._tcp.local -> "My NAS._smb._tcp.local"; the name starts at offset 12 so pointers can aim at it.
        var service = b.Count;
        Dns53.Record(b, 12, x => Dns53.Name(x, "_smb._tcp.local"), InstanceBytes(service));
        var instanceAt = b.Count - InstanceBytes(service).Length;
        // SRV for the instance via a pointer, target "nas.local".
        var srv = new List<byte>();
        Dns53.U16(srv, 0);
        Dns53.U16(srv, 0);
        Dns53.U16(srv, 445);
        Dns53.Name(srv, "nas.local");
        Dns53.Record(b, 33, x => x.AddRange([(byte)(0xC0 | (instanceAt >> 8)), (byte)instanceAt]), srv.ToArray());
        Dns53.Record(b, 1, x => Dns53.Name(x, "nas.local"), [192, 168, 1, 20]);
        return b.ToArray();
    }

    private static byte[] InstanceBytes(int serviceAt)
    {
        var d = new List<byte>();
        var raw = Encoding.UTF8.GetBytes("My NAS");
        d.Add((byte)raw.Length);
        d.AddRange(raw);
        d.Add((byte)(0xC0 | (serviceAt >> 8)));
        d.Add((byte)serviceAt);
        return d.ToArray();
    }

    [Fact]
    public void A_ptr_srv_a_answer_with_compression_pointers_joins_into_one_service()
    {
        var services = MdnsCodec.Services(MdnsCodec.Parse(Answer()));
        var s = Assert.Single(services);
        Assert.Equal("My NAS", s.Instance);
        Assert.Equal("nas", s.HostName);
        Assert.Equal(445, s.Port);
        Assert.Equal(IPAddress.Parse("192.168.1.20"), s.Address);
    }

    [Fact]
    public void Broken_packets_never_throw()
    {
        var good = Answer();
        for (var cut = 0; cut < good.Length; cut++)
        {
            MdnsCodec.Parse(good[..cut]);
        }

        var loop = new List<byte>();
        Dns53.Header(loop, 1);
        loop.AddRange([0xC0, 12, 0, 12, 0, 1, 0, 0, 0, 0, 0, 0]);
        Assert.Empty(MdnsCodec.Parse(loop.ToArray()));
        var rnd = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            var junk = new byte[rnd.Next(0, 120)];
            rnd.NextBytes(junk);
            MdnsCodec.Parse(junk);
        }
    }
}

public class WsDiscoveryCodecTests
{
    [Fact]
    public void The_probe_is_valid_xml_with_the_probe_action_and_message_id()
    {
        var id = Guid.NewGuid();
        var text = Encoding.UTF8.GetString(WsDiscoveryCodec.BuildProbe(id));
        var doc = System.Xml.Linq.XDocument.Parse(text);
        Assert.Contains("discovery/Probe", text);
        Assert.Contains(id.ToString("D"), text);
        Assert.Contains("Probe", doc.Descendants().Select(e => e.Name.LocalName));
    }

    [Fact]
    public void A_probe_match_gives_its_ipv4_addresses_only()
    {
        const string xml = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\"><s:Body><d:ProbeMatches><d:ProbeMatch><d:XAddrs>http://192.168.1.30:5357/abc http://[fe80::1]:5357/abc</d:XAddrs></d:ProbeMatch></d:ProbeMatches></s:Body></s:Envelope>";
        var found = WsDiscoveryCodec.ParseProbeMatches(Encoding.UTF8.GetBytes(xml));
        Assert.Equal([IPAddress.Parse("192.168.1.30")], found);
    }

    [Fact]
    public void Garbage_and_dtds_give_nothing_and_do_not_throw()
    {
        Assert.Empty(WsDiscoveryCodec.ParseProbeMatches([1, 2, 3]));
        Assert.Empty(WsDiscoveryCodec.ParseProbeMatches(Encoding.UTF8.GetBytes("<!DOCTYPE a [<!ENTITY x \"y\">]><a/>")));
    }
}

public class NetBiosCodecTests
{
    [Fact]
    public void The_query_is_a_node_status_question_for_star()
    {
        var q = NetBiosCodec.BuildNodeStatusQuery(0x1234);
        Assert.Equal(50, q.Length);
        Assert.Equal(0x12, q[0]);
        Assert.Equal(32, q[12]);
        Assert.Equal("CKAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", Encoding.ASCII.GetString(q, 13, 32));
        Assert.Equal(new byte[] { 0, 0, 0x21, 0, 1 }, q[45..]);
    }

    private static byte[] Response(params (string Name, byte Suffix, ushort Flags)[] names)
    {
        var b = new List<byte> { 0x12, 0x34, 0x84, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0xC0, 0x0C, 0, 0x21, 0, 1, 0, 0, 0, 0 };
        Dns53.U16(b, 1 + names.Length * 18 + 46);
        b.Add((byte)names.Length);
        foreach (var n in names)
        {
            b.AddRange(Encoding.ASCII.GetBytes(n.Name.PadRight(15)));
            b.Add(n.Suffix);
            Dns53.U16(b, n.Flags);
        }

        b.AddRange(new byte[46]);
        return b.ToArray();
    }

    [Fact]
    public void The_name_table_gives_the_server_name_and_group_flags()
    {
        var names = NetBiosCodec.ParseNodeStatus(Response(("WORKGROUP", 0x00, 0x8400), ("UNAS", 0x00, 0x0400), ("UNAS", 0x20, 0x0400)));
        Assert.Equal(3, names.Count);
        Assert.True(names[0].IsGroup);
        Assert.False(names[1].IsGroup);
        Assert.Equal("UNAS", NetBiosCodec.ServerName(names));
        Assert.Equal((byte)0x20, names[2].Suffix);
    }

    [Fact]
    public void A_group_name_is_never_the_server_name_and_junk_does_not_throw()
    {
        Assert.Null(NetBiosCodec.ServerName(NetBiosCodec.ParseNodeStatus(Response(("WORKGROUP", 0x20, 0x8400)))));
        var good = Response(("A", 0x20, 0));
        for (var i = 0; i < good.Length; i++)
        {
            NetBiosCodec.ParseNodeStatus(good[..i]);
        }

        Assert.Empty(NetBiosCodec.ParseNodeStatus([1, 2, 3]));
    }
}

public class SmbSharesTests
{
    private static CommandResult Done(int code, string output = "", string error = "") => new(code, output, error);

    [Fact]
    public void Only_disk_shares_without_dollar_names_are_kept()
    {
        var shares = SmbShares.Parse("Disk|Movies|films\nDisk|ADMIN$|Remote Admin\nIPC|IPC$|IPC\nPrinter|HP|\nDisk|Shows|\nDisk|Movies|dup\nReconnecting with SMB1\r\n");
        Assert.Equal(["Movies", "Shows"], shares);
    }

    [Fact]
    public void Failures_are_sorted_into_sign_in_needed_and_unreachable()
    {
        Assert.Equal(ShareOutcome.SignInNeeded, SmbShares.Classify(Done(1, "", "session setup failed: NT_STATUS_LOGON_FAILURE"), true));
        Assert.Equal(ShareOutcome.SignInNeeded, SmbShares.Classify(Done(1, "", "tree connect failed: NT_STATUS_ACCESS_DENIED"), false));
        Assert.Equal(ShareOutcome.Unreachable, SmbShares.Classify(Done(1, "", "Connection to 1.2.3.4 failed (Error NT_STATUS_HOST_UNREACHABLE)"), false));
        Assert.Equal(ShareOutcome.Unreachable, SmbShares.Classify(Done(124), false));
        Assert.Equal(ShareOutcome.Listed, SmbShares.Classify(Done(0, "Disk|A|\n"), false));
        Assert.Equal(ShareOutcome.SignInNeeded, SmbShares.Classify(Done(0, "IPC|IPC$|\n"), false));
        Assert.Equal(ShareOutcome.Listed, SmbShares.Classify(Done(0, "IPC|IPC$|\n"), true));
    }

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("nas.local", true)]
    [InlineData("-oProxy", false)]
    [InlineData("a b", false)]
    [InlineData("a;rm", false)]
    [InlineData("$(x)", false)]
    [InlineData("", false)]
    public void Hosts_are_checked(string host, bool ok) => Assert.Equal(ok, SmbHost.Valid(host));
}

public class DiscoveryResultsTests
{
    [Fact]
    public void Sightings_merge_by_address_drop_own_addresses_and_pick_the_friendliest_name()
    {
        var r = new DiscoveryResults([IPAddress.Parse("192.168.1.2")]);
        Assert.False(r.Add(IPAddress.Parse("192.168.1.2")));
        Assert.False(r.Add(IPAddress.Parse("127.0.0.1")));
        Assert.True(r.Add(IPAddress.Parse("192.168.1.20")));
        Assert.False(r.Add(IPAddress.Parse("192.168.1.20"), netBiosName: "UNAS"));
        Assert.Equal("UNAS", r.Server("192.168.1.20").Name);
        r.Add(IPAddress.Parse("192.168.1.20"), mdnsName: "Mark's NAS");
        Assert.Equal("Mark's NAS", r.Server("192.168.1.20").Name); // mDNS outranks NetBIOS
    }

    [Fact]
    public void Mdns_beats_netbios_beats_reverse_dns_beats_the_ip()
    {
        var r = new DiscoveryResults([]);
        var ip = IPAddress.Parse("10.0.0.5");
        r.Add(ip);
        Assert.Equal("10.0.0.5", r.Server("10.0.0.5").Name);
        r.SetReverseName("10.0.0.5", "dns");
        Assert.Equal("dns", r.Server("10.0.0.5").Name);
        r.Add(ip, netBiosName: "NB");
        Assert.Equal("NB", r.Server("10.0.0.5").Name);
        r.Add(ip, mdnsName: "MD", port: 4450);
        Assert.Equal("MD", r.Server("10.0.0.5").Name);
        Assert.Equal(4450, r.PortOf("10.0.0.5"));
        Assert.Empty(r.Unnamed());
    }
}

public sealed class FakeLanScanner : ILanScanner
{
    public DiscoveredServer[] Hosts { get; set; } = [];

    public Task? Gate { get; set; }

    public List<(string Host, int Port)> Checked { get; } = [];

    public async Task ScanAsync(TimeSpan duration, Func<string, int, CancellationToken, Task<bool>> reachable, Action<DiscoveredServer> found, CancellationToken ct)
    {
        foreach (var h in Hosts)
        {
            Checked.Add((h.Address, 445));
            if (await reachable(h.Address, 445, ct))
            {
                found(h);
            }

            if (Gate is { } g)
            {
                await g;
            }
        }
    }
}

public sealed class FakeSmbRunner : ICommandRunner
{
    public List<(string File, string[] Args)> Calls { get; } = [];

    public List<string> AuthFileSeen { get; } = [];

    public List<UnixFileMode> AuthModes { get; } = [];

    public CommandResult Result { get; set; } = new(0, "Disk|Movies|\nDisk|C$|\n", string.Empty);

    public Task<CommandResult> RunAsync(string file, IReadOnlyList<string> args, TimeSpan timeout, CancellationToken cancellation = default)
    {
        Calls.Add((file, args.ToArray()));
        var i = args.ToList().IndexOf("-A");
        if (i >= 0)
        {
            AuthFileSeen.Add(File.ReadAllText(args[i + 1]));
            AuthModes.Add(File.GetUnixFileMode(args[i + 1]));
        }

        return Task.FromResult(Result);
    }
}

public class FindNetworkCoreTests : FolderTestBase
{
    private readonly FakeLanScanner _scanner = new();
    private readonly FakeSmbRunner _runner = new();
    private readonly FolderCore _core;

    public FindNetworkCoreTests() => _core = new FolderCore(Sys, Paths, log: l => Log.Add(l), runner: _runner, scanner: _scanner);

    [Fact]
    public async Task Discover_returns_at_once_and_results_arrive_while_the_search_runs()
    {
        var gate = new TaskCompletionSource();
        _scanner.Gate = gate.Task;
        _scanner.Hosts = [new DiscoveredServer("192.168.1.30", "PC"), new DiscoveredServer("192.168.1.20", "UNAS")];
        Assert.True(_core.StartDiscover().Ok);
        var mid = await Wait(() => _core.DiscoverResult().Servers is { Length: > 0 });
        Assert.False(mid.Done);
        Assert.Equal("192.168.1.30", mid.Servers![0].Address);
        gate.SetResult();
        await _core.DiscoverTask;
        var end = _core.DiscoverResult();
        Assert.True(end.Done);
        Assert.Equal(["PC", "UNAS"], end.Servers!.Select(s => s.Name));
        Assert.Contains("192.168.1.20:445", Sys.Tcp);
    }

    private async Task<FolderResult> Wait(Func<bool> until)
    {
        for (var i = 0; i < 200 && !until(); i++)
        {
            await Task.Delay(10);
        }

        return _core.DiscoverResult();
    }

    [Fact]
    public async Task Hosts_that_refuse_port_445_are_dropped_and_a_second_start_joins_the_running_search()
    {
        Sys.TcpUp = false;
        _scanner.Hosts = [new DiscoveredServer("192.168.1.9", "printer")];
        _core.StartDiscover();
        _core.StartDiscover();
        await _core.DiscoverTask;
        Assert.Empty(_core.DiscoverResult().Servers!);
        Assert.Single(_scanner.Checked);
    }

    [Fact]
    public async Task Anonymous_listing_uses_N_and_no_auth_file_and_hides_admin_shares()
    {
        var r = await _core.SharesAsync(new FolderRequest("shares", Server: "192.168.1.20"));
        Assert.Equal(["Movies"], r.Shares);
        var call = Assert.Single(_runner.Calls);
        Assert.Equal(SmbShares.SmbClient, call.File);
        Assert.Contains("-N", call.Args);
        Assert.DoesNotContain("-A", call.Args);
        Assert.Contains("//192.168.1.20", call.Args);
    }

    [Fact]
    public async Task The_password_goes_only_into_a_private_auth_file_that_is_deleted_and_never_logged_or_in_argv()
    {
        var r = await _core.SharesAsync(new FolderRequest("shares", Server: "nas", User: "mark", Password: Secret));
        Assert.True(r.Ok);
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(r, FolderJson.Options));
        Assert.DoesNotContain(_runner.Calls[0].Args, a => a.Contains(Secret) || a.Contains("mark"));
        Assert.Contains(Secret, Assert.Single(_runner.AuthFileSeen));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, _runner.AuthModes[0]);
        Assert.Empty(Directory.GetFiles(Paths.ScratchDir));
        Assert.DoesNotContain(Log, l => l.Contains(Secret));
    }

    [Fact]
    public async Task Login_failures_unreachable_servers_and_bad_hosts_are_told_apart()
    {
        _runner.Result = new CommandResult(1, "", "NT_STATUS_LOGON_FAILURE");
        var login = await _core.SharesAsync(new FolderRequest("shares", Server: "nas"));
        Assert.Equal(FolderCodes.WrongPassword, login.Code);
        var wrong = await _core.SharesAsync(new FolderRequest("shares", Server: "nas", User: "u", Password: "p"));
        Assert.Equal(FolderSentences.SignInFailed, wrong.Message);
        _runner.Result = new CommandResult(1, "", "NT_STATUS_HOST_UNREACHABLE");
        Assert.Equal(FolderSentences.NoShares, (await _core.SharesAsync(new FolderRequest("shares", Server: "nas"))).Message);
        var calls = _runner.Calls.Count;
        Assert.Equal(FolderCodes.Invalid, (await _core.SharesAsync(new FolderRequest("shares", Server: "-oProxy"))).Code);
        Assert.Equal(FolderCodes.Invalid, (await _core.SharesAsync(new FolderRequest("shares", Server: "nas", User: "u"))).Code);
        Assert.Equal(calls, _runner.Calls.Count);
    }

    [Fact]
    public async Task The_new_requests_travel_through_the_dispatcher_and_leave_the_secret_out_of_logs()
    {
        var d = new FolderDispatcher(_core, l => Log.Add(l));
        Assert.True(JsonDocument.Parse(await d.HandleAsync("{\"op\":\"discover\"}", default)).RootElement.GetProperty("ok").GetBoolean());
        await _core.DiscoverTask;
        using var res = JsonDocument.Parse(await d.HandleAsync("{\"op\":\"discoverResult\"}", default));
        Assert.True(res.RootElement.GetProperty("done").GetBoolean());
        var line = JsonSerializer.Serialize(new FolderRequest("shares", Server: "nas", User: "mark", Password: Secret), FolderJson.Options);
        Assert.True(line.Length < MountdCli.MaxRequestBytes);
        var answer = await d.HandleAsync(line, default);
        Assert.Contains("Movies", answer);
        Assert.DoesNotContain(Secret, answer);
        Assert.DoesNotContain(Log, l => l.Contains(Secret));
        Assert.DoesNotContain(Secret, new FolderRequest("shares", Password: Secret).ToString());
    }

    [Fact]
    public void A_guest_sign_in_has_no_password_but_a_normal_user_still_needs_one()
    {
        var guest = new FolderRequest("add", Name: "G", Type: FolderTypes.Smb, Server: "nas", Folder: "Pub", User: "guest", Password: "");
        Assert.Empty(FolderValidator.CheckAll(guest));
        Assert.NotEmpty(FolderValidator.CheckAll(guest with { User = "mark" }));
    }
}

public class FindNetworkFlowTests
{
    private readonly MockFolderClient _client = new();
    private readonly FoldersViewModel _vm;

    public FindNetworkFlowTests()
    {
        _client.Servers = [new DiscoveredServer("192.168.1.20", "UNAS"), new DiscoveredServer("192.168.1.30", "PC")];
        _client.Shares["192.168.1.20"] = new MockFolderClient.MockShares(["Movies", "Games"], "mark", "pw");
        _client.Shares["192.168.1.30"] = new MockFolderClient.MockShares(["Public"]);
        _client.Shares["192.168.1.40"] = new MockFolderClient.MockShares([]);
        _vm = new FoldersViewModel(_client) { SearchPollEvery = TimeSpan.Zero };
    }

    private async Task Choose(string id)
    {
        var dir = NavCommand.Down;
        for (var guard = 0; _vm.FocusId != id && guard < 50; guard++)
        {
            var before = _vm.FocusId;
            _vm.Handle(dir);
            if (_vm.FocusId == before)
            {
                dir = NavCommand.Up;
            }
        }

        Assert.Equal(id, _vm.FocusId);
        _vm.Handle(NavCommand.Select);
        if (!_vm.TestRunning)
        {
            await _vm.Work;
        }
    }

    private async Task Type(string text)
    {
        await Choose(FoldersViewModel.FieldId);
        foreach (var c in text)
        {
            _vm.HandleText(c.ToString());
        }

        var kb = _vm.Keyboard!;
        _vm.ClickKey(kb.Rows.Count - 1, kb.Rows[^1].Count - 1);
        await Choose(FoldersViewModel.NextId);
    }

    private async Task Find()
    {
        await _vm.RefreshAsync();
        await Choose(FoldersViewModel.FindId);
        Assert.Equal(FoldersView.Servers, _vm.View);
    }

    [Fact]
    public async Task A_server_that_signs_the_user_in_but_refuses_the_folders_says_so_and_does_not_ask_for_a_password_again()
    {
        _client.Shares["192.168.1.20"] = new MockFolderClient.MockShares(["Movies"], "mark", "pw", DeniedForUser: true);
        await Find();
        await Choose("srv:192.168.1.20");
        Assert.Equal(FoldersView.User, _vm.View);
        await Type("mark");
        await Type("pw");

        Assert.Equal(FoldersView.Shares, _vm.View);
        Assert.Equal(FolderSentences.AccessDenied, _vm.StatusLine);
        Assert.DoesNotContain("password", _vm.StatusLine, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["back"], _vm.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task The_whole_flow_from_find_to_the_test_step_asks_only_what_is_unknown()
    {
        await Find();
        Assert.False(_vm.Searching);
        Assert.Equal(["srv:192.168.1.20", "srv:192.168.1.30", "search", "manual"], _vm.Items.Select(i => i.Id));
        Assert.Equal("192.168.1.20", _vm.Detail("srv:192.168.1.20"));
        await Choose("srv:192.168.1.20");
        // Needs a sign-in: the existing User then Password questions.
        Assert.Equal(FoldersView.User, _vm.View);
        await Type("mark");
        Assert.Equal(FoldersView.Password, _vm.View);
        await Type("bad");
        Assert.Equal(FoldersView.User, _vm.View);
        Assert.Equal(FolderSentences.SignInFailed, _vm.Message);
        Assert.Equal("mark", _vm.FieldText);
        await Choose(FoldersViewModel.NextId);
        await Type("pw");
        Assert.Equal(FoldersView.Shares, _vm.View);
        Assert.Equal(["share:0", "share:1"], _vm.Items.Select(i => i.Id));
        await Choose("share:1");
        Assert.Equal(FoldersView.Browse, _vm.View);
        Assert.Equal("Games", _vm.Question);
        await Choose("use");
        Assert.Equal(FoldersView.Start, _vm.View);
        Assert.Equal("What is this folder for?", _vm.Question);
        await Choose("tpl:games");
        Assert.Equal(FoldersView.Name, _vm.View);
        Assert.Equal("Games", _vm.Draft.Name);
        await Choose(FoldersViewModel.NextId);
        Assert.Equal(FoldersView.Access, _vm.View);
        await Choose("access:ro");
        Assert.Equal(FoldersView.Test, _vm.View);
        await _vm.Work;
        var tested = Assert.Single(_client.Tested);
        Assert.Equal((FolderTypes.Smb, "192.168.1.20", "Games", "mark", "pw", "ROMs"), (tested.Type, tested.Server, tested.Folder, tested.User, tested.Password, tested.UsedFor));
        await Choose("save");
        var added = Assert.Single(_client.Added);
        Assert.Equal("mark", added.User);
        Assert.Equal(FoldersView.List, _vm.View);
    }

    [Fact]
    public async Task A_server_that_lets_guests_look_goes_straight_to_its_folders_and_adds_as_guest()
    {
        await Find();
        await Choose("srv:192.168.1.30");
        Assert.Equal(FoldersView.Shares, _vm.View);
        await Choose("share:0");
        await Choose("use");
        await Choose("tpl:none");
        Assert.Equal("Public", _vm.Draft.Name);
        Assert.Equal(("guest", ""), (_vm.Draft.User, _vm.Draft.Password));
    }

    [Fact]
    public async Task Nothing_found_offers_search_again_and_enter_address_instead()
    {
        _client.Servers = [];
        await Find();
        Assert.Equal(FolderSentences.NothingFound, _vm.StatusLine);
        Assert.Equal(["search", "manual"], _vm.Items.Select(i => i.Id));
        _client.Servers = [new DiscoveredServer("192.168.1.30", "PC")];
        await Choose("search");
        Assert.Equal(2, _client.DiscoverStarts);
        Assert.Equal(3, _vm.Items.Count);
        await Choose("manual");
        Assert.Equal(FoldersView.Start, _vm.View);
        Assert.False(_vm.Found);
        Assert.Equal(4, _vm.Items.Count);
    }

    [Fact]
    public async Task The_search_shows_servers_while_it_is_still_going()
    {
        _client.DiscoverPolls = 3;
        _vm.SearchPollEvery = TimeSpan.FromMilliseconds(30);
        await _vm.RefreshAsync();
        _vm.Handle(NavCommand.Down);
        _vm.Handle(NavCommand.Select);
        Assert.True(_vm.Searching);
        Assert.Equal("Searching your network…", _vm.StatusLine);
        Assert.Contains("manual", _vm.Items.Select(i => i.Id));
        await _vm.Work;
        Assert.False(_vm.Searching);
    }

    [Fact]
    public async Task A_server_with_no_folders_or_out_of_reach_says_so_and_back_goes_up_one_level_at_a_time()
    {
        _client.Servers = [new DiscoveredServer("192.168.1.40", "Empty"), new DiscoveredServer("192.168.1.99", "Gone")];
        await Find();
        await Choose("srv:192.168.1.40");
        Assert.Equal(FolderSentences.NoShares, _vm.StatusLine);
        Assert.Equal(["back"], _vm.Items.Select(i => i.Id));
        Assert.True(_vm.Handle(NavCommand.Back));
        Assert.Equal(FoldersView.Servers, _vm.View);
        await Choose("srv:192.168.1.99");
        Assert.Equal(FolderSentences.NoShares, _vm.StatusLine);
        _vm.Handle(NavCommand.Back);
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.List, _vm.View);
        Assert.False(_vm.Handle(NavCommand.Back));
    }

    [Fact]
    public async Task Back_from_the_sign_in_and_from_the_shortcut_question_each_go_up_one_level()
    {
        await Find();
        await Choose("srv:192.168.1.20");
        Assert.Equal(FoldersView.User, _vm.View);
        await Type("mark");
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.User, _vm.View);
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Servers, _vm.View);
        await Choose("srv:192.168.1.30");
        await Choose("share:0");
        Assert.Equal(FoldersView.Browse, _vm.View);
        await Choose("use");
        Assert.Equal(FoldersView.Start, _vm.View);
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Browse, _vm.View);
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Shares, _vm.View);
        Assert.Equal(["share:0"], _vm.Items.Select(i => i.Id));
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.Servers, _vm.View);
        _vm.Handle(NavCommand.Back);
        Assert.Equal(FoldersView.List, _vm.View);
    }

    [Fact]
    public async Task Leaving_the_page_forgets_the_typed_password()
    {
        await Find();
        await Choose("srv:192.168.1.20");
        await Type("mark");
        await Type("pw");
        _vm.Forget();
        Assert.Equal(string.Empty, _vm.Draft.Password);
    }
}

public class FindNetworkImageTests
{
    private static string Read(string relative) =>
        File.ReadAllText(Path.Combine(CollectorHarness.RepoRoot(), relative));

    [Fact]
    public void The_image_installs_smbclient_next_to_cifs_utils_and_checks_for_it_and_starts_no_samba_service()
    {
        var conf = Read("image/mkosi.conf");
        Assert.Contains("        cifs-utils\n        smbclient\n", conf);
        Assert.DoesNotMatch(@"(?m)^\s+(samba|winbind|nmbd|avahi-daemon)\s*$", conf);
        var postinst = Read("image/mkosi.postinst.chroot");
        Assert.Contains("smbclient", postinst);
        Assert.Contains("couchbox: missing smbclient", postinst);
        Assert.DoesNotMatch(@"systemctl enable[^\n]*(smbd|nmbd|winbind|avahi)", postinst);
    }
}
