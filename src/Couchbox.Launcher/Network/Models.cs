using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Network;

public enum NetKind
{
    Wired,
    Wifi,
}

public enum LinkState
{
    Connected,
    NotConnected,
    Connecting,
    NoCable,
}

public enum ConnectionMode
{
    Automatic,
    Manual,
}

/// <summary>How one connection gets its address. For Automatic the other fields are unused.</summary>
public sealed record ConnectionConfig(
    ConnectionMode Mode,
    string? Address = null,
    int Prefix = 24,
    string? Gateway = null,
    string[]? Dns = null)
{
    public static ConnectionConfig Automatic { get; } = new(ConnectionMode.Automatic);

    [JsonIgnore]
    public string[] DnsServers => Dns ?? [];

    [JsonIgnore]
    public string? Mask => Mode == ConnectionMode.Manual ? Ipv4.PrefixToMask(Prefix) : null;

    public bool SameAs(ConnectionConfig other) =>
        Mode == other.Mode
        && (Mode == ConnectionMode.Automatic
            || (Address == other.Address && Prefix == other.Prefix && Gateway == other.Gateway
                && DnsServers.SequenceEqual(other.DnsServers)));
}

public sealed record NetInterface(
    string Id,
    NetKind Kind,
    string Name,
    LinkState State,
    string? Ssid,
    string? Address,
    string? SubnetMask,
    string? Gateway,
    string[] Dns,
    ConnectionMode Mode,
    ConnectionConfig? Manual);

public sealed record PendingChange(string Interface, int SecondsLeft);

public sealed record NetStatus(NetInterface[] Interfaces, bool HasWifi, PendingChange? Pending, bool Reverted)
{
    public static NetStatus Empty { get; } = new([], false, null, false);
}

public sealed record WifiNetwork(string Ssid, int Bars, bool Secured, bool Connected, bool Known, bool Supported);

public sealed record WifiScan(bool Ok, WifiNetwork[] Networks);

public static class NetCodes
{
    public const string WrongPassword = "wrong-password";
    public const string CouldNotConnect = "could-not-connect";
    public const string Invalid = "invalid";
    public const string Unsupported = "unsupported";
    public const string NoWifi = "no-wifi";
    public const string Busy = "busy";
    public const string Failed = "failed";
}

/// <summary>Outcome of connect, forget, set and confirm. Errors maps a field key to a friendly sentence.</summary>
public sealed record NetResult(bool Ok, string? Code = null, string? Message = null, Dictionary<string, string>? Errors = null)
{
    public static NetResult Success(string? message = null) => new(true, null, message);

    public static NetResult Fail(string code, string message, Dictionary<string, string>? errors = null) =>
        new(false, code, message, errors);
}

/// <summary>One request line on the privileged service's socket.</summary>
public sealed record NetRequest(
    string Op,
    string? Interface = null,
    string? Ssid = null,
    string? Password = null,
    string? Mode = null,
    string? Address = null,
    string? Mask = null,
    string? Gateway = null,
    string? Dns1 = null,
    string? Dns2 = null);

public static class NetJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
