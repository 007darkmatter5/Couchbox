using System.Text.Json;

namespace Couchbox.Launcher.Network;

public sealed record LinkInfo(string Name, string LinkType, bool Carrier, string? Kind, List<(string Address, int Prefix)> V4);

public sealed record IwdStation(string Path, string DeviceName, string State, string? ConnectedNetworkPath);

public sealed record IwdNetwork(string Path, string Name, string Type, string? StationPath, bool Connected, string? KnownPath);

public sealed record IwdKnown(string Path, string Name, string Type);

public sealed record IwdState(
    List<IwdStation> Stations,
    List<IwdNetwork> Networks,
    List<IwdKnown> Known)
{
    public static IwdState Empty => new([], [], []);
}

/// <summary>
/// Reads the output of ip, resolvectl and busctl. Every function tolerates missing keys, odd
/// shapes and empty text, and returns something empty instead of throwing.
/// </summary>
public static class SystemParsers
{
    /// <summary>ip -j -d addr show</summary>
    public static List<LinkInfo> ParseLinks(string? json)
    {
        var result = new List<LinkInfo>();
        foreach (var item in Array(json))
        {
            var name = Str(item, "ifname");
            if (name is null)
            {
                continue;
            }

            var carrier = false;
            if (item.TryGetProperty("flags", out var flags) && flags.ValueKind == JsonValueKind.Array)
            {
                carrier = flags.EnumerateArray().Any(f => f.ValueKind == JsonValueKind.String && f.GetString() == "LOWER_UP");
            }

            string? kind = null;
            if (item.TryGetProperty("linkinfo", out var info) && info.ValueKind == JsonValueKind.Object)
            {
                kind = Str(info, "info_kind");
            }

            var v4 = new List<(string, int)>();
            if (item.TryGetProperty("addr_info", out var addrs) && addrs.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in addrs.EnumerateArray())
                {
                    var local = Str(a, "local");
                    if (Str(a, "family") == "inet" && local is not null
                        && a.TryGetProperty("prefixlen", out var p) && p.ValueKind == JsonValueKind.Number)
                    {
                        v4.Add((local, p.GetInt32()));
                    }
                }
            }

            result.Add(new LinkInfo(name, Str(item, "link_type") ?? string.Empty, carrier, kind, v4));
        }

        return result;
    }

    /// <summary>ip -j -4 route show default. The default route with the lowest metric wins per device.</summary>
    public static Dictionary<string, string> ParseDefaultGateways(string? json)
    {
        var best = new Dictionary<string, (string Gateway, long Metric)>();
        foreach (var item in Array(json))
        {
            var dev = Str(item, "dev");
            var gateway = Str(item, "gateway");
            if (dev is null || gateway is null || (Str(item, "dst") is { } dst && dst != "default"))
            {
                continue;
            }

            long metric = item.TryGetProperty("metric", out var m) && m.ValueKind == JsonValueKind.Number ? m.GetInt64() : 0;
            if (!best.TryGetValue(dev, out var current) || metric < current.Metric)
            {
                best[dev] = (gateway, metric);
            }
        }

        return best.ToDictionary(kv => kv.Key, kv => kv.Value.Gateway);
    }

    /// <summary>resolvectl dns: lines like "Link 2 (enp1s0): 192.168.1.1 fe80::1". The Global line is ignored.</summary>
    public static Dictionary<string, string[]> ParseResolvectlDns(string? text)
    {
        var result = new Dictionary<string, string[]>();
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("Link ", StringComparison.Ordinal))
            {
                continue;
            }

            var open = line.IndexOf('(');
            var close = line.IndexOf("):", StringComparison.Ordinal);
            if (open < 0 || close < open)
            {
                continue;
            }

            var name = line[(open + 1)..close];
            var servers = line[(close + 2)..]
                .Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Contains('%') ? s[..s.IndexOf('%')] : s)
                .Where(s => !s.Contains('#'))
                .ToArray();
            result[name] = servers;
        }

        return result;
    }

    /// <summary>busctl --json=short call net.connman.iwd / org.freedesktop.DBus.ObjectManager GetManagedObjects</summary>
    public static IwdState ParseIwdObjects(string? json)
    {
        var state = IwdState.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return state;
            }

            using var doc = JsonDocument.Parse(json);
            var objects = Unwrap(doc.RootElement);
            if (objects.ValueKind == JsonValueKind.Array)
            {
                objects = objects.EnumerateArray().FirstOrDefault(e => e.ValueKind == JsonValueKind.Object);
            }

            if (objects.ValueKind != JsonValueKind.Object)
            {
                return state;
            }

            var devices = new Dictionary<string, string>();
            foreach (var obj in objects.EnumerateObject())
            {
                if (obj.Value.ValueKind == JsonValueKind.Object
                    && obj.Value.TryGetProperty("net.connman.iwd.Device", out var dev)
                    && Prop(dev, "Name") is { } n)
                {
                    devices[obj.Name] = n;
                }
            }

            foreach (var obj in objects.EnumerateObject())
            {
                if (obj.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (obj.Value.TryGetProperty("net.connman.iwd.Station", out var st))
                {
                    state.Stations.Add(new IwdStation(
                        obj.Name,
                        devices.GetValueOrDefault(obj.Name, string.Empty),
                        Prop(st, "State") ?? "disconnected",
                        Prop(st, "ConnectedNetwork")));
                }

                if (obj.Value.TryGetProperty("net.connman.iwd.Network", out var net) && Prop(net, "Name") is { } name)
                {
                    state.Networks.Add(new IwdNetwork(
                        obj.Name,
                        name,
                        Prop(net, "Type") ?? "open",
                        Prop(net, "Device"),
                        PropBool(net, "Connected"),
                        Prop(net, "KnownNetwork")));
                }

                if (obj.Value.TryGetProperty("net.connman.iwd.KnownNetwork", out var kn) && Prop(kn, "Name") is { } kname)
                {
                    state.Known.Add(new IwdKnown(obj.Name, kname, Prop(kn, "Type") ?? "psk"));
                }
            }
        }
        catch (JsonException)
        {
        }

        return state;
    }

    /// <summary>busctl --json=short call ... Station GetOrderedNetworks, an a(on): (network path, signal in 1/100 dBm).</summary>
    public static List<(string Path, int Signal)> ParseOrderedNetworks(string? json)
    {
        var result = new List<(string, int)>();
        try
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return result;
            }

            using var doc = JsonDocument.Parse(json);
            var data = Unwrap(doc.RootElement);
            // The return value is wrapped once more: data is [ [ [path, signal], ... ] ].
            if (data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 1
                && data[0].ValueKind == JsonValueKind.Array
                && (data[0].GetArrayLength() == 0 || data[0][0].ValueKind == JsonValueKind.Array))
            {
                data = data[0];
            }

            if (data.ValueKind != JsonValueKind.Array)
            {
                return result;
            }

            foreach (var entry in data.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.Array && entry.GetArrayLength() >= 2
                    && entry[0].ValueKind == JsonValueKind.String && entry[1].ValueKind == JsonValueKind.Number)
                {
                    result.Add((entry[0].GetString()!, entry[1].GetInt32()));
                }
            }
        }
        catch (JsonException)
        {
        }

        return result;
    }

    /// <summary>The value of a busctl get-property reply, as text. Booleans come back as "true"/"false".</summary>
    public static string? ParseSimpleValue(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            using var doc = JsonDocument.Parse(json);
            return Text(Unwrap(doc.RootElement));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Decide Wrong password or Couldn't connect from what busctl printed when iwd refused.</summary>
    public static string ClassifyConnectFailure(string networkType, string? busctlError)
    {
        var text = (busctlError ?? string.Empty).ToLowerInvariant();
        if (text.Contains("timed out") || text.Contains("not found") || text.Contains("not supported")
            || text.Contains("already in progress") || text.Contains("no agent") || text.Contains("not configured")
            || text.Contains("aborted") || text.Contains("not available"))
        {
            return NetCodes.CouldNotConnect;
        }

        // iwd answers a failed 4-way handshake, the usual result of a wrong key, with a plain "Operation failed".
        return networkType == "psk" && text.Contains("operation failed")
            ? NetCodes.WrongPassword
            : NetCodes.CouldNotConnect;
    }

    private static IEnumerable<JsonElement> Array(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    /// <summary>busctl wraps values as {"type":"s","data":...}. Strip that, once.</summary>
    private static JsonElement Unwrap(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("type", out _) && e.TryGetProperty("data", out var data)
            ? data
            : e;

    private static string? Text(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Array && e.GetArrayLength() == 1)
        {
            e = e[0];
        }

        e = Unwrap(e);
        return e.ValueKind switch
        {
            JsonValueKind.String => e.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => e.GetRawText(),
            _ => null,
        };
    }

    private static string? Prop(JsonElement props, string name) =>
        props.ValueKind == JsonValueKind.Object && props.TryGetProperty(name, out var v) ? Text(v) : null;

    private static bool PropBool(JsonElement props, string name) => Prop(props, name) == "true";
}
