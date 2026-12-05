using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Couchbox.Launcher.Folders;

/// <summary>Looks for file servers on the local network. Tests replace it, so they never touch a real network.</summary>
public interface ILanScanner
{
    /// <summary>
    /// Search for about <paramref name="duration"/>. <paramref name="reachable"/> says whether a host
    /// accepts a TCP connection on a port; <paramref name="found"/> is called (more than once for the
    /// same address if its name improves) with every server that answered.
    /// </summary>
    Task ScanAsync(
        TimeSpan duration,
        Func<string, int, CancellationToken, Task<bool>> reachable,
        Action<DiscoveredServer> found,
        CancellationToken ct);
}

/// <summary>mDNS, WS-Discovery and NetBIOS, in parallel, on every network card that is up and can multicast.</summary>
public sealed class LanScanner : ILanScanner
{
    private sealed record Card(IPAddress Address, IPAddress Broadcast);

    public async Task ScanAsync(
        TimeSpan duration,
        Func<string, int, CancellationToken, Task<bool>> reachable,
        Action<DiscoveredServer> found,
        CancellationToken ct)
    {
        var (cards, own) = Cards();
        var results = new DiscoveryResults(own);
        var verified = new HashSet<string>();
        var checks = new List<Task>();
        using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
        window.CancelAfter(duration);

        void Sighted(IPAddress address, string? mdns = null, string? netBios = null, int port = 0)
        {
            var isNew = results.Add(address, mdns, netBios, port);
            if (!isNew)
            {
                return;
            }

            var key = address.ToString();
            lock (checks)
            {
                checks.Add(Task.Run(async () =>
                {
                    if (await reachable(key, results.PortOf(key), ct))
                    {
                        lock (verified)
                        {
                            verified.Add(key);
                        }

                        found(results.Server(key));
                    }
                }));
            }
        }

        var work = new List<Task>();
        foreach (var card in cards)
        {
            work.Add(Guard(() => MdnsAsync(card, Sighted, window.Token)));
            work.Add(Guard(() => WsDiscoveryAsync(card, Sighted, window.Token)));
            work.Add(Guard(() => NetBiosAsync(card, results, Sighted, window.Token)));
        }

        await Task.WhenAll(work);
        Task[] pending;
        lock (checks)
        {
            pending = checks.ToArray();
        }

        await Task.WhenAll(pending);

        // Last: a name from reverse DNS for the hosts that still have none, then the final names.
        string[] done;
        lock (verified)
        {
            done = verified.ToArray();
        }

        using var dns = CancellationTokenSource.CreateLinkedTokenSource(ct);
        dns.CancelAfter(TimeSpan.FromSeconds(1.5));
        await Task.WhenAll(done.Where(a => !results.HasName(a)).Select(async a =>
        {
            results.SetReverseName(a, await ReverseAsync(a, dns.Token));
        }));
        foreach (var address in done)
        {
            found(results.Server(address));
        }
    }

    private static async Task Guard(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException or IOException or InvalidOperationException)
        {
        }
    }

    private static async Task<string?> ReverseAsync(string address, CancellationToken ct)
    {
        try
        {
            var entry = await Dns.GetHostEntryAsync(address, ct);
            var host = entry.HostName;
            if (host == address || IPAddress.TryParse(host, out _))
            {
                return null;
            }

            var dot = host.IndexOf('.');
            return dot > 0 ? host[..dot] : host;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ArgumentException)
        {
            return null;
        }
    }

    private static (List<Card> Cards, List<IPAddress> Own) Cards()
    {
        var cards = new List<Card>();
        var own = new List<IPAddress>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            IPInterfaceProperties props;
            try
            {
                props = nic.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            foreach (var u in props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                own.Add(u.Address);
                if (nic.OperationalStatus == OperationalStatus.Up
                    && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && nic.SupportsMulticast
                    && u.IPv4Mask is { } mask)
                {
                    cards.Add(new Card(u.Address, BroadcastOf(u.Address, mask)));
                }
            }
        }

        return (cards, own);
    }

    public static IPAddress BroadcastOf(IPAddress address, IPAddress mask)
    {
        var a = address.GetAddressBytes();
        var m = mask.GetAddressBytes();
        for (var i = 0; i < 4; i++)
        {
            a[i] |= (byte)~m[i];
        }

        return new IPAddress(a);
    }

    private static Socket Open(Card card, bool multicast, bool broadcast = false)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(card.Address, 0));
            if (multicast)
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, card.Address.GetAddressBytes());
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, false);
            }

            if (broadcast)
            {
                socket.EnableBroadcast = true;
            }

            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Receive until the window closes; the callback gets each datagram and where it came from.</summary>
    private static async Task ListenAsync(Socket socket, Action<byte[], int, IPAddress> got, CancellationToken ct)
    {
        var buffer = new byte[9000];
        EndPoint any = new IPEndPoint(IPAddress.Any, 0);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var r = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, ct);
                if (r.RemoteEndPoint is IPEndPoint from)
                {
                    got(buffer, r.ReceivedBytes, from.Address);
                }
            }
            catch (SocketException)
            {
                // An ICMP error for a unicast send (host not there): keep listening.
                await Task.Delay(20, CancellationToken.None);
            }
        }
    }

    private static async Task SendAsync(Socket socket, byte[] data, IPEndPoint to, CancellationToken ct)
    {
        try
        {
            await socket.SendToAsync(data, SocketFlags.None, to, ct);
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    // ---- mDNS ----------------------------------------------------------------------------

    private async Task MdnsAsync(Card card, Action<IPAddress, string?, string?, int> sighted, CancellationToken ct)
    {
        using var socket = Open(card, multicast: true);
        var group = new IPEndPoint(MdnsCodec.Group, MdnsCodec.Port);
        var records = new List<MdnsRecord>();
        var asked = new HashSet<string>();
        var handled = new HashSet<string>();

        void Got(byte[] data, int length, IPAddress from)
        {
            List<MdnsService> services;
            lock (records)
            {
                records.AddRange(MdnsCodec.Parse(data, length));
                services = MdnsCodec.Services(records).ToList();
            }

            foreach (var s in services)
            {
                if (s.Address is { } address && s.Port > 0)
                {
                    var key = $"{address}:{s.Port}:{s.Instance}";
                    lock (handled)
                    {
                        if (!handled.Add(key))
                        {
                            continue;
                        }
                    }

                    sighted(address, s.Instance.Length > 0 ? s.Instance : s.HostName, null, s.Port);
                }
            }

            // Questions for what an answer left out: where an instance lives, and what its host's address is.
            var follow = new List<(string Name, int Type)>();
            lock (records)
            {
                foreach (var s in services.Where(x => x.Port == 0))
                {
                    follow.Add((s.Instance + "." + MdnsCodec.SmbService, MdnsCodec.TypeSrv));
                }

                foreach (var srv in records.Where(r => r.Type == MdnsCodec.TypeSrv && r.Target is not null))
                {
                    if (!records.Any(r => r.Type == MdnsCodec.TypeA && MdnsCodec.Same(r.Name, srv.Target!)))
                    {
                        follow.Add((srv.Target!, MdnsCodec.TypeA));
                    }
                }
            }

            foreach (var (name, type) in follow)
            {
                bool first;
                lock (asked)
                {
                    first = asked.Add($"{type}/{name}");
                }

                if (first)
                {
                    _ = SendAsync(socket, MdnsCodec.BuildQuery(name, type), group, ct);
                }
            }
        }

        var listen = ListenAsync(socket, Got, ct);
        var query = MdnsCodec.BuildQuery(MdnsCodec.SmbService, MdnsCodec.TypePtr);
        // Asked twice: the first question can be lost while a switch or Wi-Fi card wakes up.
        await SendAsync(socket, query, group, ct);
        await Delay(TimeSpan.FromMilliseconds(900), ct);
        await SendAsync(socket, query, group, ct);
        await listen;
    }

    // ---- WS-Discovery --------------------------------------------------------------------

    private async Task WsDiscoveryAsync(Card card, Action<IPAddress, string?, string?, int> sighted, CancellationToken ct)
    {
        using var socket = Open(card, multicast: true);
        var group = new IPEndPoint(WsDiscoveryCodec.Group, WsDiscoveryCodec.Port);
        var listen = ListenAsync(
            socket,
            (data, length, from) =>
            {
                var addresses = WsDiscoveryCodec.ParseProbeMatches(data, length);
                foreach (var a in addresses.Count > 0 ? addresses : [from])
                {
                    sighted(a, null, null, 0);
                }
            },
            ct);
        await SendAsync(socket, WsDiscoveryCodec.BuildProbe(Guid.NewGuid()), group, ct);
        await Delay(TimeSpan.FromMilliseconds(1000), ct);
        await SendAsync(socket, WsDiscoveryCodec.BuildProbe(Guid.NewGuid()), group, ct);
        await listen;
    }

    // ---- NetBIOS -------------------------------------------------------------------------

    private async Task NetBiosAsync(Card card, DiscoveryResults results, Action<IPAddress, string?, string?, int> sighted, CancellationToken ct)
    {
        using var socket = Open(card, multicast: false, broadcast: true);
        var listen = ListenAsync(
            socket,
            (data, length, from) =>
            {
                var names = NetBiosCodec.ParseNodeStatus(data, length);
                if (names.Count > 0)
                {
                    sighted(from, null, NetBiosCodec.ServerName(names), 0);
                }
            },
            ct);
        var query = NetBiosCodec.BuildNodeStatusQuery((ushort)Random.Shared.Next(1, 65535));
        await SendAsync(socket, query, new IPEndPoint(card.Broadcast, NetBiosCodec.Port), ct);

        // Hosts that WS-Discovery or mDNS found without a name get a direct question.
        var asked = new HashSet<string>();
        for (var round = 0; round < 3; round++)
        {
            await Delay(TimeSpan.FromMilliseconds(1000), ct);
            foreach (var address in results.Unnamed().Where(asked.Add))
            {
                await SendAsync(socket, query, new IPEndPoint(IPAddress.Parse(address), NetBiosCodec.Port), ct);
            }
        }

        await listen;
    }

    private static async Task Delay(TimeSpan time, CancellationToken ct)
    {
        try
        {
            await Task.Delay(time, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }
}
