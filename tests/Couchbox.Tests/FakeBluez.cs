using System.Diagnostics;
using Tmds.DBus.Protocol;

namespace Couchbox.Tests;

/// <summary>A private dbus-daemon in a temporary folder. Null when dbus-daemon is not installed.</summary>
public sealed class PrivateBus : IDisposable
{
    private readonly Process _process;
    private readonly DirectoryInfo _dir;

    private PrivateBus(Process process, DirectoryInfo dir, string address)
    {
        _process = process;
        _dir = dir;
        Address = address;
    }

    public string Address { get; }

    public static PrivateBus? TryStart()
    {
        var exe = new[] { "/usr/bin/dbus-daemon", "/bin/dbus-daemon", "/usr/local/bin/dbus-daemon" }.FirstOrDefault(File.Exists);
        if (exe is null)
        {
            return null;
        }

        var dir = Directory.CreateTempSubdirectory("cbx-bus-");
        var config = Path.Combine(dir.FullName, "bus.conf");
        File.WriteAllText(
            config,
            "<!DOCTYPE busconfig PUBLIC \"-//freedesktop//DTD D-Bus Bus Configuration 1.0//EN\" \"http://www.freedesktop.org/standards/dbus/1.0/busconfig.dtd\">\n"
            + "<busconfig><type>session</type><listen>unix:path=" + Path.Combine(dir.FullName, "bus") + "</listen>"
            + "<auth>EXTERNAL</auth><policy context=\"default\"><allow send_destination=\"*\" eavesdrop=\"true\"/><allow eavesdrop=\"true\"/><allow own=\"*\"/></policy></busconfig>\n");
        var info = new ProcessStartInfo(exe, ["--config-file=" + config, "--nofork", "--print-address"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        var process = Process.Start(info);
        if (process is null)
        {
            dir.Delete(true);
            return null;
        }

        var line = process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        if (string.IsNullOrWhiteSpace(line))
        {
            process.Kill();
            dir.Delete(true);
            return null;
        }

        return new PrivateBus(process, dir, line.Trim());
    }

    public void Dispose()
    {
        try
        {
            _process.Kill();
            _process.WaitForExit(5000);
        }
        catch (InvalidOperationException)
        {
        }

        _process.Dispose();
        _dir.Delete(true);
    }
}

/// <summary>
/// A minimal org.bluez on a private bus: an object manager with one adapter and two devices, the adapter and device
/// methods the helper uses, and a Device1.Pair that calls the agent the way bluetoothd does.
/// </summary>
public sealed class FakeBluez : IPathMethodHandler, IDisposable
{
    public const string AdapterPath = "/org/bluez/hci0";
    public const string PadPath = AdapterPath + "/dev_AA_BB_CC_00_00_01";
    public const string PhonesPath = AdapterPath + "/dev_AA_BB_CC_00_00_02";
    public const string PadId = "AA:BB:CC:00:00:01";
    public const string Code = "123456";

    private readonly object _gate = new();
    private readonly Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>> _objects = [];
    private DBusConnection? _conn;

    public FakeBluez()
    {
        _objects["/org/bluez"] = new() { ["org.bluez.AgentManager1"] = [] };
        _objects[AdapterPath] = new()
        {
            ["org.bluez.Adapter1"] = new()
            {
                ["Powered"] = VariantValue.Bool(false),
                ["Discoverable"] = VariantValue.Bool(true),
                ["Pairable"] = VariantValue.Bool(true),
                ["Discovering"] = VariantValue.Bool(false),
            },
        };
        _objects[PadPath] = new()
        {
            ["org.bluez.Device1"] = DeviceProps("AA:BB:CC:00:00:01", "Xbox Wireless Controller", 0x03C4),
        };
        _objects[PhonesPath] = new()
        {
            ["org.bluez.Device1"] = DeviceProps("AA:BB:CC:00:00:02", "Sony WH-1000XM5", null),
        };
    }

    public string Path => "/";

    public bool HandlesChildPaths => true;

    public List<string> Calls { get; } = [];

    public string? AgentCapability { get; private set; }

    public string? DefaultAgent { get; private set; }

    /// <summary>The bus name that registered the agent (what bluetoothd would call).</summary>
    public string? AgentOwner { get; private set; }

    public bool AgentAnswer { get; set; } = true;

    /// <summary>When set, Device1.Pair answers with this D-Bus error (name, message) instead of asking the agent.</summary>
    public (string Name, string Message)? PairError { get; set; }

    /// <summary>When set, Device1.Connect answers with this D-Bus error (name, message).</summary>
    public (string Name, string Message)? ConnectError { get; set; }

    /// <summary>What the agent said when Pair called RequestConfirmation.</summary>
    public string? AgentReply { get; private set; }

    public bool Adapter(string name) => Get(AdapterPath, "org.bluez.Adapter1", name) is { } v && v.GetBool();

    public bool Device(string path, string name) => Get(path, "org.bluez.Device1", name) is { } v && v.GetBool();

    public bool HasDevice(string path)
    {
        lock (_gate)
        {
            return _objects.ContainsKey(path);
        }
    }

    public bool Called(string what)
    {
        lock (_gate)
        {
            return Calls.Contains(what);
        }
    }

    private static Dictionary<string, VariantValue> DeviceProps(string address, string name, ushort? appearance)
    {
        var p = new Dictionary<string, VariantValue>
        {
            ["Address"] = VariantValue.String(address),
            ["Alias"] = VariantValue.String(name),
            ["UUIDs"] = VariantValue.Array(new[] { appearance is null ? "0000110b-0000-1000-8000-00805f9b34fb" : "00001812-0000-1000-8000-00805f9b34fb" }),
            ["Paired"] = VariantValue.Bool(false),
            ["Trusted"] = VariantValue.Bool(false),
            ["Connected"] = VariantValue.Bool(false),
            ["RSSI"] = VariantValue.Int16(-50),
        };
        if (appearance is { } a)
        {
            p["Appearance"] = VariantValue.UInt16(a);
        }
        else
        {
            p["Class"] = VariantValue.UInt32(0x240404);
        }

        return p;
    }

    private VariantValue? Get(string path, string iface, string name)
    {
        lock (_gate)
        {
            return _objects.TryGetValue(path, out var i) && i.TryGetValue(iface, out var p) && p.TryGetValue(name, out var v) ? v : null;
        }
    }

    private void SetProp(string path, string iface, string name, VariantValue value)
    {
        lock (_gate)
        {
            if (_objects.TryGetValue(path, out var i) && i.TryGetValue(iface, out var p))
            {
                p[name] = value;
            }
        }
    }

    public async Task StartAsync(string address)
    {
        _conn = new DBusConnection(address);
        await _conn.ConnectAsync();
        _conn.AddMethodHandler(this);
        await _conn.RequestNameAsync("org.bluez");
    }

    public void Dispose() => _conn?.Dispose();

    public ValueTask HandleMethodAsync(MethodContext context)
    {
        var request = context.Request;
        var path = request.PathAsString ?? string.Empty;
        var iface = request.InterfaceAsString ?? string.Empty;
        var member = request.MemberAsString ?? string.Empty;
        var sender = request.SenderAsString ?? string.Empty;
        var reader = request.GetBodyReader();
        lock (_gate)
        {
            Calls.Add(member + (path.Contains("/dev_", StringComparison.Ordinal) ? "@device" : string.Empty));
        }

        switch (iface, member)
        {
            case ("org.freedesktop.DBus.ObjectManager", "GetManagedObjects"):
                ReplyObjects(context);
                break;
            case ("org.freedesktop.DBus.Properties", "Set"):
            {
                var target = reader.ReadString();
                var name = reader.ReadString();
                var value = reader.ReadVariantValue();
                SetProp(path, target, name, value);
                ReplyVoid(context);
                break;
            }

            case ("org.bluez.AgentManager1", "RegisterAgent"):
                reader.ReadObjectPathAsString();
                AgentCapability = reader.ReadString();
                AgentOwner = sender;
                ReplyVoid(context);
                break;
            case ("org.bluez.AgentManager1", "RequestDefaultAgent"):
                DefaultAgent = reader.ReadObjectPathAsString();
                ReplyVoid(context);
                break;
            case ("org.bluez.Adapter1", "StartDiscovery"):
                SetProp(AdapterPath, "org.bluez.Adapter1", "Discovering", VariantValue.Bool(true));
                ReplyVoid(context);
                break;
            case ("org.bluez.Adapter1", "StopDiscovery"):
                SetProp(AdapterPath, "org.bluez.Adapter1", "Discovering", VariantValue.Bool(false));
                ReplyVoid(context);
                break;
            case ("org.bluez.Adapter1", "RemoveDevice"):
            {
                var device = reader.ReadObjectPathAsString();
                lock (_gate)
                {
                    if (!_objects.Remove(device))
                    {
                        context.ReplyError("org.bluez.Error.DoesNotExist", "Does Not Exist");
                        break;
                    }
                }

                ReplyVoid(context);
                break;
            }

            case ("org.bluez.Device1", "Pair"):
                context.DisposesAsynchronously = true;
                _ = Task.Run(() => PairAsync(context, path, sender));
                break;
            case ("org.bluez.Device1", "Connect") when ConnectError is { } ce:
                context.ReplyError(ce.Name, ce.Message);
                break;
            case ("org.bluez.Device1", "Connect"):
                SetProp(path, "org.bluez.Device1", "Connected", VariantValue.Bool(true));
                ReplyVoid(context);
                break;
            case ("org.bluez.Device1", "CancelPairing"):
            case ("org.bluez.Device1", "Disconnect"):
                ReplyVoid(context);
                break;
            default:
                context.ReplyUnknownMethodError();
                break;
        }

        return default;
    }

    private async Task PairAsync(MethodContext context, string device, string agentOwner)
    {
        try
        {
            if (PairError is { } pe)
            {
                context.ReplyError(pe.Name, pe.Message);
                return;
            }

            var ok = await AskAgentAsync(agentOwner, device, "RequestConfirmation");
            if (ok)
            {
                SetProp(device, "org.bluez.Device1", "Paired", VariantValue.Bool(true));
                ReplyVoid(context);
            }
            else
            {
                context.ReplyError("org.bluez.Error.AuthenticationRejected", "Authentication Rejected");
            }
        }
        finally
        {
            context.Dispose();
        }
    }

    /// <summary>Calls the agent like bluetoothd would. True when it said yes.</summary>
    public async Task<bool> AskAgentAsync(string owner, string device, string method)
    {
        try
        {
            await _conn!.CallMethodAsync(AgentCall(owner, device, method));
            AgentReply = "ok";
            return true;
        }
        catch (DBusErrorReplyException e)
        {
            AgentReply = e.ErrorName;
            return false;
        }
    }

    private MessageBuffer AgentCall(string owner, string device, string method)
    {
        var w = _conn!.GetMessageWriter();
        try
        {
            w.WriteMethodCallHeader(owner, "/org/couchbox/agent", "org.bluez.Agent1", method, method == "RequestConfirmation" ? "ou" : "o");
            w.WriteObjectPath(device);
            if (method == "RequestConfirmation")
            {
                w.WriteUInt32(uint.Parse(Code));
            }

            return w.CreateMessage();
        }
        finally
        {
            w.Dispose();
        }
    }

    private static void ReplyVoid(MethodContext context)
    {
        using var w = context.CreateReplyWriter(null);
        context.Reply(w.CreateMessage());
    }

    private void ReplyObjects(MethodContext context)
    {
        using var w = context.CreateReplyWriter("a{oa{sa{sv}}}");
        lock (_gate)
        {
            var objects = w.WriteDictionaryStart();
            foreach (var (path, interfaces) in _objects)
            {
                w.WriteDictionaryEntryStart();
                w.WriteObjectPath(path);
                var inner = w.WriteDictionaryStart();
                foreach (var (name, props) in interfaces)
                {
                    w.WriteDictionaryEntryStart();
                    w.WriteString(name);
                    w.WriteDictionary(props);
                }

                w.WriteDictionaryEnd(inner);
            }

            w.WriteDictionaryEnd(objects);
        }

        context.Reply(w.CreateMessage());
    }
}
