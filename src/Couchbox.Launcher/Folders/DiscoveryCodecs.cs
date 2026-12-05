using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;

namespace Couchbox.Launcher.Folders;

/// <summary>A file server found on the network. The address is what the folder will use.</summary>
public sealed record DiscoveredServer(string Address, string Name);

/// <summary>One record of an mDNS packet, with the name already un-compressed.</summary>
public sealed record MdnsRecord(string Name, int Type, string? Target, int Port, IPAddress? Address, string[] Text);

/// <summary>What a service announcement came to once its PTR, SRV and A records are joined.</summary>
public sealed record MdnsService(string Instance, string HostName, int Port, IPAddress? Address);

/// <summary>Multicast DNS (Bonjour): the PTR query for _smb._tcp.local and the reading of any answer. Never throws on bad packets.</summary>
public static class MdnsCodec
{
    public const string SmbService = "_smb._tcp.local";
    public const int TypeA = 1;
    public const int TypePtr = 12;
    public const int TypeTxt = 16;
    public const int TypeAaaa = 28;
    public const int TypeSrv = 33;
    public static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
    public const int Port = 5353;

    /// <summary>One question. The class has the "answer me directly" bit set, so replies come back to our own port.</summary>
    public static byte[] BuildQuery(string name, int type)
    {
        var bytes = new List<byte> { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var raw = Encoding.UTF8.GetBytes(label);
            bytes.Add((byte)Math.Min(raw.Length, 63));
            bytes.AddRange(raw.Take(63));
        }

        bytes.Add(0);
        bytes.Add((byte)(type >> 8));
        bytes.Add((byte)type);
        bytes.Add(0x80);
        bytes.Add(0x01);
        return bytes.ToArray();
    }

    public static IReadOnlyList<MdnsRecord> Parse(byte[] packet, int length = -1)
    {
        var records = new List<MdnsRecord>();
        var end = length < 0 ? packet.Length : Math.Min(length, packet.Length);
        try
        {
            if (end < 12)
            {
                return records;
            }

            var questions = U16(packet, 4, end);
            var count = U16(packet, 6, end) + U16(packet, 8, end) + U16(packet, 10, end);
            var at = 12;
            for (var i = 0; i < questions; i++)
            {
                ReadName(packet, ref at, end);
                at += 4;
            }

            for (var i = 0; i < count && at < end; i++)
            {
                var name = ReadName(packet, ref at, end);
                var type = U16(packet, at, end);
                var size = U16(packet, at + 8, end);
                var data = at + 10;
                if (data + size > end)
                {
                    break;
                }

                at = data + size;
                switch (type)
                {
                    case TypePtr:
                    {
                        var p = data;
                        records.Add(new MdnsRecord(name, type, ReadName(packet, ref p, end), 0, null, []));
                        break;
                    }

                    case TypeSrv when size >= 7:
                    {
                        var p = data + 6;
                        records.Add(new MdnsRecord(name, type, ReadName(packet, ref p, end), U16(packet, data + 4, end), null, []));
                        break;
                    }

                    case TypeA when size == 4:
                        records.Add(new MdnsRecord(name, type, null, 0, new IPAddress(packet.AsSpan(data, 4)), []));
                        break;
                    case TypeTxt:
                        records.Add(new MdnsRecord(name, type, null, 0, null, ReadText(packet, data, data + size)));
                        break;
                }
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or FormatException or InvalidOperationException)
        {
            // A broken packet gives whatever was read before the break.
        }

        return records;
    }

    /// <summary>Joins PTR (for _smb._tcp.local), SRV and A records, from one packet or several.</summary>
    public static IReadOnlyList<MdnsService> Services(IEnumerable<MdnsRecord> records)
    {
        var all = records.ToList();
        var result = new List<MdnsService>();
        foreach (var ptr in all.Where(r => r.Type == TypePtr && Same(r.Name, SmbService) && r.Target is not null))
        {
            var instanceFull = ptr.Target!;
            var srv = all.FirstOrDefault(r => r.Type == TypeSrv && Same(r.Name, instanceFull));
            var host = srv?.Target ?? string.Empty;
            var address = host.Length == 0
                ? null
                : all.FirstOrDefault(r => r.Type == TypeA && Same(r.Name, host))?.Address;
            result.Add(new MdnsService(InstanceName(instanceFull), HostLabel(host), srv?.Port ?? 0, address));
        }

        return result;
    }

    /// <summary>"My NAS._smb._tcp.local" is "My NAS".</summary>
    public static string InstanceName(string full)
    {
        var suffix = "." + SmbService;
        return full.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? full[..^suffix.Length] : full;
    }

    public static string HostLabel(string host) =>
        host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ? host[..^6] : host;

    public static bool Same(string a, string b) => string.Equals(a.TrimEnd('.'), b.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    private static int U16(byte[] b, int at, int end) =>
        at < 0 || at + 2 > end ? throw new IndexOutOfRangeException() : (b[at] << 8) | b[at + 1];

    private static string[] ReadText(byte[] b, int at, int end)
    {
        var items = new List<string>();
        while (at < end)
        {
            var n = b[at++];
            if (at + n > end)
            {
                break;
            }

            items.Add(Encoding.UTF8.GetString(b, at, n));
            at += n;
        }

        return items.ToArray();
    }

    /// <summary>Reads a DNS name at <paramref name="at"/> and moves past it. Pointers are followed at most a few times.</summary>
    public static string ReadName(byte[] b, ref int at, int end)
    {
        var labels = new List<string>();
        var p = at;
        var resume = -1;
        for (var hops = 0; hops < 64; hops++)
        {
            if (p >= end)
            {
                throw new IndexOutOfRangeException();
            }

            var len = b[p];
            if (len == 0)
            {
                at = resume >= 0 ? resume : p + 1;
                return string.Join('.', labels);
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (p + 1 >= end)
                {
                    throw new IndexOutOfRangeException();
                }

                if (resume < 0)
                {
                    resume = p + 2;
                }

                p = ((len & 0x3F) << 8) | b[p + 1];
                continue;
            }

            if ((len & 0xC0) != 0 || p + 1 + len > end)
            {
                throw new FormatException();
            }

            labels.Add(Encoding.UTF8.GetString(b, p + 1, len));
            p += 1 + len;
        }

        throw new FormatException();
    }
}

/// <summary>WS-Discovery: the Probe sent to 239.255.255.250:3702 and the addresses in a ProbeMatches reply (Windows PCs answer).</summary>
public static class WsDiscoveryCodec
{
    public static readonly IPAddress Group = IPAddress.Parse("239.255.255.250");
    public const int Port = 3702;

    public static byte[] BuildProbe(Guid messageId)
    {
        var xml =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
            "<soap:Envelope xmlns:soap=\"http://www.w3.org/2003/05/soap-envelope\" " +
            "xmlns:wsa=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\" " +
            "xmlns:wsd=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\">" +
            "<soap:Header>" +
            "<wsa:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</wsa:To>" +
            "<wsa:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</wsa:Action>" +
            $"<wsa:MessageID>urn:uuid:{messageId:D}</wsa:MessageID>" +
            "</soap:Header>" +
            "<soap:Body><wsd:Probe/></soap:Body>" +
            "</soap:Envelope>";
        return Encoding.UTF8.GetBytes(xml);
    }

    /// <summary>The IPv4 addresses named in the XAddrs of a ProbeMatches message. Empty for anything else, never an exception.</summary>
    public static IReadOnlyList<IPAddress> ParseProbeMatches(byte[] packet, int length = -1)
    {
        var found = new List<IPAddress>();
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 64 * 1024 };
            using var reader = XmlReader.Create(new MemoryStream(packet, 0, length < 0 ? packet.Length : length), settings);
            var isMatch = false;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (reader.LocalName == "ProbeMatch")
                {
                    isMatch = true;
                }
                else if (reader.LocalName == "XAddrs" && isMatch)
                {
                    foreach (var url in reader.ReadElementContentAsString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)
                            && IPAddress.TryParse(uri.Host, out var ip)
                            && ip.AddressFamily == AddressFamily.InterNetwork
                            && !found.Contains(ip))
                        {
                            found.Add(ip);
                        }
                    }
                }
            }
        }
        catch (Exception e) when (e is XmlException or InvalidOperationException or ArgumentException)
        {
        }

        return found;
    }
}

public sealed record NetBiosName(string Name, byte Suffix, bool IsGroup);

/// <summary>NetBIOS node status ("NBSTAT") over UDP 137: the "*" query and the name table in the answer.</summary>
public static class NetBiosCodec
{
    public const int Port = 137;

    public static byte[] BuildNodeStatusQuery(ushort id)
    {
        var bytes = new List<byte> { (byte)(id >> 8), (byte)id, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        bytes.Add(32);
        // "*" followed by 15 NULs, each byte as two letters (A + nibble).
        var raw = new byte[16];
        raw[0] = (byte)'*';
        foreach (var b in raw)
        {
            bytes.Add((byte)('A' + (b >> 4)));
            bytes.Add((byte)('A' + (b & 0xF)));
        }

        bytes.Add(0);
        bytes.AddRange([0x00, 0x21, 0x00, 0x01]);
        return bytes.ToArray();
    }

    /// <summary>The names the machine registered, or an empty list when the packet isn't a node status answer.</summary>
    public static IReadOnlyList<NetBiosName> ParseNodeStatus(byte[] packet, int length = -1)
    {
        var names = new List<NetBiosName>();
        var end = length < 0 ? packet.Length : Math.Min(length, packet.Length);
        try
        {
            if (end < 12 || (packet[2] & 0x80) == 0 || ((packet[4] << 8) | packet[5]) != 0 || ((packet[6] << 8) | packet[7]) < 1)
            {
                return names;
            }

            var at = 12;
            // The answer's name is either a pointer or a 34-byte encoded name.
            if ((packet[at] & 0xC0) == 0xC0)
            {
                at += 2;
            }
            else
            {
                while (packet[at] != 0)
                {
                    at += packet[at] + 1;
                }

                at++;
            }

            var type = (packet[at] << 8) | packet[at + 1];
            if (type != 0x21)
            {
                return names;
            }

            at += 10;
            var count = packet[at++];
            for (var i = 0; i < count && at + 18 <= end; i++, at += 18)
            {
                var name = Encoding.ASCII.GetString(packet, at, 15).TrimEnd(' ', '\0');
                var flags = (packet[at + 16] << 8) | packet[at + 17];
                if (name.Length > 0 && name.All(c => c >= ' ' && c < 0x7F))
                {
                    names.Add(new NetBiosName(name, packet[at + 15], (flags & 0x8000) != 0));
                }
            }
        }
        catch (IndexOutOfRangeException)
        {
        }

        return names;
    }

    /// <summary>The name the machine answers file requests under: its unique 0x20 name, else its unique workstation (0x00) name.</summary>
    public static string? ServerName(IEnumerable<NetBiosName> names)
    {
        var list = names.Where(n => !n.IsGroup).ToList();
        return (list.FirstOrDefault(n => n.Suffix == 0x20) ?? list.FirstOrDefault(n => n.Suffix == 0x00))?.Name;
    }
}

/// <summary>Collects what the three methods see, one entry per IPv4 address, and settles on the friendliest name.</summary>
public sealed class DiscoveryResults
{
    private sealed class Entry
    {
        public string? Mdns;
        public string? NetBios;
        public string? Reverse;
        public int Port = 445;
        public bool Named => Mdns is not null || NetBios is not null;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _hosts = [];
    private readonly HashSet<string> _own;

    public DiscoveryResults(IEnumerable<IPAddress> ownAddresses) =>
        _own = ownAddresses.Select(a => a.ToString()).ToHashSet();

    /// <summary>False when the address is this box, or not a plain IPv4 address.</summary>
    public bool Accepts(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork
        && !IPAddress.IsLoopback(address)
        && !address.Equals(IPAddress.Any)
        && !address.Equals(IPAddress.Broadcast)
        && !_own.Contains(address.ToString());

    /// <summary>Records a sighting. True when the address was not known before.</summary>
    public bool Add(IPAddress address, string? mdnsName = null, string? netBiosName = null, int port = 0)
    {
        if (!Accepts(address))
        {
            return false;
        }

        lock (_gate)
        {
            var key = address.ToString();
            var isNew = !_hosts.TryGetValue(key, out var entry);
            entry ??= _hosts[key] = new Entry();
            entry.Mdns ??= Clean(mdnsName);
            entry.NetBios ??= Clean(netBiosName);
            if (port > 0)
            {
                entry.Port = port;
            }

            return isNew;
        }
    }

    public void SetReverseName(string address, string? name)
    {
        lock (_gate)
        {
            if (_hosts.TryGetValue(address, out var entry))
            {
                entry.Reverse = Clean(name);
            }
        }
    }

    public int PortOf(string address)
    {
        lock (_gate)
        {
            return _hosts.TryGetValue(address, out var e) ? e.Port : 445;
        }
    }

    public bool HasName(string address)
    {
        lock (_gate)
        {
            return _hosts.TryGetValue(address, out var e) && e.Named;
        }
    }

    public string[] Addresses()
    {
        lock (_gate)
        {
            return _hosts.Keys.ToArray();
        }
    }

    /// <summary>The address of every host seen so far that has no name from mDNS or NetBIOS.</summary>
    public string[] Unnamed()
    {
        lock (_gate)
        {
            return _hosts.Where(h => !h.Value.Named).Select(h => h.Key).ToArray();
        }
    }

    public DiscoveredServer Server(string address)
    {
        lock (_gate)
        {
            var e = _hosts[address];
            return new DiscoveredServer(address, e.Mdns ?? e.NetBios ?? e.Reverse ?? address);
        }
    }

    private static string? Clean(string? name)
    {
        var text = name?.Trim();
        return string.IsNullOrEmpty(text) || text.Length > 60 || FolderValidator.HasControl(text) ? null : text;
    }
}

/// <summary>What the "shares" request may name as a server: a host name or an address, never anything that could be an option.</summary>
public static class SmbHost
{
    public static bool Valid(string? host) =>
        !string.IsNullOrEmpty(host)
        && host.Length <= FolderValidator.MaxServer
        && host[0] != '-'
        && host.All(c => c > ' ' && c < 0x7F)
        && FolderValidator.CheckServer(host) is null;
}
