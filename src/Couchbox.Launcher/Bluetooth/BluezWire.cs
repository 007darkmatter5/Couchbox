using System.Text.RegularExpressions;
using Tmds.DBus.Protocol;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>One D-Bus object's interfaces, each with its properties: what BlueZ's ObjectManager hands out.</summary>
public sealed class BluezObjects : Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>>
{
    public BluezObjects()
        : base(StringComparer.Ordinal)
    {
    }

    public Dictionary<string, VariantValue>? Props(string path, string iface) =>
        TryGetValue(path, out var interfaces) && interfaces.TryGetValue(iface, out var props) ? props : null;
}

/// <summary>
/// Everything that turns BlueZ's D-Bus answers into our own types, and back. All pure: no bus, no clock, so all of
/// it is unit tested with hand-made property dictionaries. Nothing here logs.
/// </summary>
public static class BluezWire
{
    public const string Service = "org.bluez";
    public const string AdapterIface = "org.bluez.Adapter1";
    public const string DeviceIface = "org.bluez.Device1";
    public const string BatteryIface = "org.bluez.Battery1";
    public const string AgentManagerIface = "org.bluez.AgentManager1";
    public const string AgentIface = "org.bluez.Agent1";
    public const string AgentPath = "/org/couchbox/agent";
    public const string Capability = "DisplayYesNo";
    public const int MaxUuids = 64;

    private static readonly Regex AddressText = new("^(?:[0-9A-F]{2}:){5}[0-9A-F]{2}$", RegexOptions.CultureInvariant);

    // ---- Addresses and object paths ---------------------------------------------------------------------

    /// <summary>The canonical id (AA:BB:CC:DD:EE:FF) for an address in any common spelling, or null.</summary>
    public static string? NormalizeId(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var t = text.Trim().ToUpperInvariant().Replace('-', ':').Replace('_', ':');
        return AddressText.IsMatch(t) ? t : null;
    }

    /// <summary>The device id from an object path such as /org/bluez/hci0/dev_AA_BB_CC_DD_EE_FF, or null.</summary>
    public static string? IdFromPath(string? path)
    {
        if (path is null)
        {
            return null;
        }

        var slash = path.LastIndexOf('/');
        var leaf = slash >= 0 ? path[(slash + 1)..] : path;
        return leaf.StartsWith("dev_", StringComparison.Ordinal) ? NormalizeId(leaf[4..]) : null;
    }

    public static string? DevicePath(string adapterPath, string? id) =>
        NormalizeId(id) is { } n ? adapterPath + "/dev_" + n.Replace(':', '_') : null;

    // ---- Adapter -----------------------------------------------------------------------------------------

    /// <summary>The first adapter (hci0 before hci1), or null when BlueZ has none.</summary>
    public static string? FindAdapterPath(BluezObjects objects) =>
        objects.Where(o => o.Value.ContainsKey(AdapterIface)).Select(o => o.Key).Order(StringComparer.Ordinal).FirstOrDefault();

    public static BtAdapterInfo ParseAdapter(IReadOnlyDictionary<string, VariantValue>? props) =>
        props is null
            ? new BtAdapterInfo(false, false, false, false, false)
            : new BtAdapterInfo(true, Bool(props, "Powered"), Bool(props, "Discoverable"), Bool(props, "Pairable"), Bool(props, "Discovering"));

    // ---- Devices -----------------------------------------------------------------------------------------

    public static IReadOnlyList<BtDevice> ParseDevices(BluezObjects objects, string adapterPath)
    {
        var devices = new List<BtDevice>();
        var prefix = adapterPath + "/";
        foreach (var path in objects.Keys.Order(StringComparer.Ordinal))
        {
            if (!path.StartsWith(prefix, StringComparison.Ordinal) || objects.Props(path, DeviceIface) is not { } props)
            {
                continue;
            }

            if (ParseDevice(path, props, objects.Props(path, BatteryIface)) is { } device)
            {
                devices.Add(device);
            }
        }

        return devices;
    }

    /// <summary>One Device1 (and its Battery1 if it has one). Null when it has no usable address.</summary>
    public static BtDevice? ParseDevice(string path, IReadOnlyDictionary<string, VariantValue> props, IReadOnlyDictionary<string, VariantValue>? battery)
    {
        var id = IdFromPath(path) ?? NormalizeId(Str(props, "Address"));
        if (id is null)
        {
            return null;
        }

        // The alias is what the person (or the device) chose to call it; it falls back to the name, then to the address.
        var name = Str(props, "Alias");
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Str(props, "Name");
        }

        return new BtDevice(
            id,
            string.IsNullOrWhiteSpace(name) ? null : name,
            UInt(props, "Class"),
            UShort(props, "Appearance"),
            Str(props, "Icon") is { Length: > 0 } icon ? icon : null,
            Uuids(props),
            Bool(props, "Paired"),
            Bool(props, "Trusted"),
            Bool(props, "Connected"),
            Battery(battery),
            Rssi(props));
    }

    public static IReadOnlyList<string> Uuids(IReadOnlyDictionary<string, VariantValue> props)
    {
        var result = new List<string>();
        if (props.TryGetValue("UUIDs", out var v) && v.Type == VariantValueType.Array)
        {
            for (var i = 0; i < v.Count && result.Count < MaxUuids; i++)
            {
                var item = v.GetItem(i);
                if (item.Type == VariantValueType.String && item.GetString() is { Length: > 0 and <= 40 } s)
                {
                    result.Add(s.ToLowerInvariant());
                }
            }
        }

        return result;
    }

    /// <summary>Battery1.Percentage (a byte). Null when there is no battery interface or the value is nonsense.</summary>
    public static int? Battery(IReadOnlyDictionary<string, VariantValue>? battery) =>
        battery is not null && Int(battery, "Percentage") is { } p and >= 0 and <= 100 ? p : null;

    public static int? Rssi(IReadOnlyDictionary<string, VariantValue> props) =>
        Int(props, "RSSI") is { } r and >= -127 and <= 20 ? r : null;

    // ---- Errors ------------------------------------------------------------------------------------------

    /// <summary>What a failed Device1.Pair means for the session. AlreadyExists counts as paired: it is.</summary>
    public static BtPairOutcome OutcomeFromError(string? errorName) => errorName switch
    {
        "org.bluez.Error.AlreadyExists" => BtPairOutcome.Paired,
        "org.bluez.Error.AuthenticationFailed" or "org.bluez.Error.AuthenticationRejected" or "org.bluez.Error.AuthenticationCanceled" => BtPairOutcome.Refused,
        "org.bluez.Error.AuthenticationTimeout" => BtPairOutcome.TimedOut,
        "org.bluez.Error.DoesNotExist" => BtPairOutcome.NotFound,
        "org.bluez.Error.NotReady" or "org.freedesktop.DBus.Error.ServiceUnknown" or "org.freedesktop.DBus.Error.NameHasNoOwner" => BtPairOutcome.NoRadio,
        // ConnectionAttemptFailed, Failed, InProgress and anything unexpected.
        _ => BtPairOutcome.Failed,
    };

    // ---- Typed reads that never throw ---------------------------------------------------------------------

    public static bool Bool(IReadOnlyDictionary<string, VariantValue> props, string key) =>
        props.TryGetValue(key, out var v) && v.Type == VariantValueType.Bool && v.GetBool();

    public static string? Str(IReadOnlyDictionary<string, VariantValue> props, string key) =>
        props.TryGetValue(key, out var v) && v.Type == VariantValueType.String ? v.GetString() : null;

    public static uint? UInt(IReadOnlyDictionary<string, VariantValue> props, string key) =>
        Int64Of(props, key) is { } n and >= 0 and <= uint.MaxValue ? (uint)n : null;

    public static ushort? UShort(IReadOnlyDictionary<string, VariantValue> props, string key) =>
        Int64Of(props, key) is { } n and >= 0 and <= ushort.MaxValue ? (ushort)n : null;

    public static int? Int(IReadOnlyDictionary<string, VariantValue> props, string key) =>
        Int64Of(props, key) is { } n and >= int.MinValue and <= int.MaxValue ? (int)n : null;

    private static long? Int64Of(IReadOnlyDictionary<string, VariantValue> props, string key)
    {
        if (!props.TryGetValue(key, out var v))
        {
            return null;
        }

        return v.Type switch
        {
            VariantValueType.Byte => v.GetByte(),
            VariantValueType.Int16 => v.GetInt16(),
            VariantValueType.UInt16 => v.GetUInt16(),
            VariantValueType.Int32 => v.GetInt32(),
            VariantValueType.UInt32 => v.GetUInt32(),
            VariantValueType.Int64 => v.GetInt64(),
            _ => null,
        };
    }
}
