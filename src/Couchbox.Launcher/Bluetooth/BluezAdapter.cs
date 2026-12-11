using Tmds.DBus.Protocol;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>There is no Bluetooth adapter (or BlueZ is not running).</summary>
public sealed class BtNoAdapterException : InvalidOperationException
{
    public BtNoAdapterException()
        : base("No Bluetooth adapter.")
    {
    }
}

/// <summary>
/// <see cref="IBtAdapter"/> over BlueZ on D-Bus (org.bluez, the system bus). All parsing of what BlueZ says lives in
/// <see cref="BluezWire"/> (pure, unit tested); this class is the plumbing: the connection, the calls, and our
/// exported org.bluez.Agent1. It never logs device names, addresses or codes; a failed call logs BlueZ's error name and message (addresses hidden, see BtLogText).
/// </summary>
public sealed class BluezAdapter : IBtAdapter, IDisposable
{
    public const string BusEnv = "COUCHBOX_BT_BUS";

    private const string Props = "org.freedesktop.DBus.Properties";
    private const string ObjectManager = "org.freedesktop.DBus.ObjectManager";
    private const string BusName = "org.freedesktop.DBus";

    private delegate void WriteBody(ref MessageWriter writer);

    private readonly string _address;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private DBusConnection? _conn;
    private IBtAgent? _agent;
    private string? _bluezOwner;
    private bool _agentRegistered;
    private string? _lastProblem;

    /// <summary>The bus to talk to: the argument, else COUCHBOX_BT_BUS (tests), else the system bus.</summary>
    public BluezAdapter(string? busAddress = null, Action<string>? log = null)
    {
        _address = busAddress
            ?? Environment.GetEnvironmentVariable(BusEnv)
            ?? DBusAddress.System
            ?? "unix:path=/var/run/dbus/system_bus_socket";
        _log = log ?? (line => Console.Error.WriteLine(line));
    }

    /// <summary>BlueZ came back (bluetoothd restarted). The agent is registered again by the next call.</summary>
    public event Action? Restarted;

    public void SetAgent(IBtAgent agent) => _agent = agent;

    public void Dispose()
    {
        _conn?.Dispose();
        _conn = null;
    }

    // ---- IBtAdapter -----------------------------------------------------------------------------------

    public async Task<BtAdapterInfo> GetInfoAsync(CancellationToken ct = default)
    {
        try
        {
            var conn = await ConnectAsync(ct);
            var objects = await ObjectsAsync(conn, ct);
            var info = BluezWire.FindAdapterPath(objects) is { } path
                ? BluezWire.ParseAdapter(objects.Props(path, BluezWire.AdapterIface))
                : BluezWire.ParseAdapter(null);
            if (info.Present && !_agentRegistered)
            {
                await RegisterAgentAsync(conn, ct);
            }

            _lastProblem = null;
            return info;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Quiet while it stays broken: one line when the problem changes, not one a second.
            if (_lastProblem != e.GetType().Name)
            {
                _lastProblem = e.GetType().Name;
                _log($"couchbox-bt: bluez not usable: {_lastProblem}");
            }

            return BluezWire.ParseAdapter(null);
        }
    }

    public async Task PowerOnAsync(CancellationToken ct = default)
    {
        var (conn, adapter) = await WithAdapterAsync(ct);
        await SetAsync(conn, adapter, BluezWire.AdapterIface, "Powered", (ref MessageWriter w) => w.WriteVariantBool(true), ct);
    }

    public async Task SetPairableAsync(bool on, CancellationToken ct = default)
    {
        var (conn, adapter) = await WithAdapterAsync(ct);
        if (on)
        {
            // The helper owns the timer (120 s), so BlueZ must never time out by itself.
            await SetAsync(conn, adapter, BluezWire.AdapterIface, "PairableTimeout", (ref MessageWriter w) => w.WriteVariantUInt32(0), ct);
        }

        await SetAsync(conn, adapter, BluezWire.AdapterIface, "Pairable", (ref MessageWriter w) => w.WriteVariantBool(on), ct);
    }

    public async Task SetDiscoverableAsync(bool on, CancellationToken ct = default)
    {
        var (conn, adapter) = await WithAdapterAsync(ct);
        if (on)
        {
            await SetAsync(conn, adapter, BluezWire.AdapterIface, "DiscoverableTimeout", (ref MessageWriter w) => w.WriteVariantUInt32(0), ct);
        }

        await SetAsync(conn, adapter, BluezWire.AdapterIface, "Discoverable", (ref MessageWriter w) => w.WriteVariantBool(on), ct);
    }

    public async Task SetDiscoveringAsync(bool on, CancellationToken ct = default)
    {
        var (conn, adapter) = await WithAdapterAsync(ct);
        try
        {
            await CallAsync(conn, adapter, BluezWire.AdapterIface, on ? "StartDiscovery" : "StopDiscovery", null, null, ct);
        }
        catch (DBusErrorReplyException e) when (e.ErrorName is "org.bluez.Error.InProgress" or "org.bluez.Error.Failed" or "org.bluez.Error.NotReady")
        {
            // Already scanning (start), or nobody of ours was scanning (stop): the state is what we wanted.
        }
    }

    public async Task<IReadOnlyList<BtDevice>> ListDevicesAsync(CancellationToken ct = default)
    {
        var conn = await ConnectAsync(ct);
        var objects = await ObjectsAsync(conn, ct);
        return BluezWire.FindAdapterPath(objects) is { } adapter ? BluezWire.ParseDevices(objects, adapter) : [];
    }

    public async Task<BtPairOutcome> PairAsync(string id, CancellationToken ct)
    {
        try
        {
            var conn = await ConnectAsync(ct);
            var objects = await ObjectsAsync(conn, ct);
            if (BluezWire.FindAdapterPath(objects) is not { } adapter)
            {
                return BtPairOutcome.NoRadio;
            }

            var path = BluezWire.DevicePath(adapter, id);
            if (path is null || objects.Props(path, BluezWire.DeviceIface) is null)
            {
                return BtPairOutcome.NotFound;
            }

            await RegisterAgentAsync(conn, ct);
            await CallAsync(conn, path, BluezWire.DeviceIface, "Pair", null, null, ct);
            return BtPairOutcome.Paired;
        }
        catch (DBusErrorReplyException e)
        {
            var outcome = BluezWire.OutcomeFromError(e.ErrorName);
            if (outcome != BtPairOutcome.Paired)
            {
                _log($"couchbox-bt: pair failed: {BtLogText.Describe(e)}");
            }

            return outcome;
        }
        catch (BtNoAdapterException)
        {
            return BtPairOutcome.NoRadio;
        }
    }

    public async Task CancelPairingAsync(string id, CancellationToken ct = default)
    {
        var (conn, adapter) = await WithAdapterAsync(ct);
        if (BluezWire.DevicePath(adapter, id) is { } path)
        {
            try
            {
                await CallAsync(conn, path, BluezWire.DeviceIface, "CancelPairing", null, null, ct);
            }
            catch (DBusErrorReplyException)
            {
                // Nothing to cancel any more.
            }
        }
    }

    public async Task TrustAsync(string id, CancellationToken ct = default)
    {
        var (conn, adapter) = await WithAdapterAsync(ct);
        var path = BluezWire.DevicePath(adapter, id) ?? throw new ArgumentException("Not a device id.", nameof(id));
        await SetAsync(conn, path, BluezWire.DeviceIface, "Trusted", (ref MessageWriter w) => w.WriteVariantBool(true), ct);
    }

    public async Task ConnectAsync(string id, CancellationToken ct = default)
    {
        var (conn, adapter) = await WithAdapterAsync(ct);
        var path = BluezWire.DevicePath(adapter, id) ?? throw new ArgumentException("Not a device id.", nameof(id));
        await CallAsync(conn, path, BluezWire.DeviceIface, "Connect", null, null, ct);
    }

    public async Task DisconnectAsync(string id, CancellationToken ct = default)
    {
        var (conn, adapter) = await WithAdapterAsync(ct);
        var path = BluezWire.DevicePath(adapter, id) ?? throw new ArgumentException("Not a device id.", nameof(id));
        await CallAsync(conn, path, BluezWire.DeviceIface, "Disconnect", null, null, ct);
    }

    public async Task RemoveAsync(string id, CancellationToken ct = default)
    {
        try
        {
            var (conn, adapter) = await WithAdapterAsync(ct);
            if (BluezWire.DevicePath(adapter, id) is not { } path)
            {
                return;
            }

            await CallAsync(conn, adapter, BluezWire.AdapterIface, "RemoveDevice", "o", (ref MessageWriter w) => w.WriteObjectPath(path), ct);
        }
        catch (BtNoAdapterException)
        {
            // No radio, nothing to forget.
        }
        catch (DBusErrorReplyException e) when (e.ErrorName is "org.bluez.Error.DoesNotExist" or "org.bluez.Error.InvalidArguments")
        {
            // Already gone.
        }
    }

    // ---- Connection, objects, calls -------------------------------------------------------------------

    private async Task<DBusConnection> ConnectAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_conn is { } existing)
            {
                return existing;
            }

            var conn = new DBusConnection(_address);
            await conn.ConnectAsync();
            conn.AddMethodHandler(new AgentHandler(this));
            _agentRegistered = false;
            await conn.WatchSignalAsync(
                BusName,
                "/org/freedesktop/DBus",
                BusName,
                "NameOwnerChanged",
                static (Message m, object? _) =>
                {
                    var reader = m.GetBodyReader();
                    return (Name: reader.ReadString(), Old: reader.ReadString(), New: reader.ReadString());
                },
                (Notification<(string Name, string Old, string New)> n) =>
                {
                    if (n.HasValue && n.Value.Name == BluezWire.Service)
                    {
                        OwnerChanged(n.Value.New);
                    }
                },
                ObserverFlags.None);
            _conn = conn;
            _ = conn.DisconnectedAsync().ContinueWith(
                _ =>
                {
                    if (ReferenceEquals(_conn, conn))
                    {
                        _conn = null;
                        _agentRegistered = false;
                    }

                    conn.Dispose();
                },
                TaskScheduler.Default);
            return conn;
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OwnerChanged(string newOwner)
    {
        _agentRegistered = false;
        _bluezOwner = newOwner.Length == 0 ? null : newOwner;
        if (_bluezOwner is not null)
        {
            Restarted?.Invoke();
        }
    }

    private static async Task<BluezObjects> ObjectsAsync(DBusConnection conn, CancellationToken ct)
    {
        var message = Build(conn, BluezWire.Service, "/", ObjectManager, "GetManagedObjects", null, null);
        try
        {
            return await conn.CallMethodAsync(message, static (Message m, object? _) => ReadObjects(m), null).WaitAsync(ct);
        }
        catch (DBusErrorReplyException e) when (e.ErrorName is "org.freedesktop.DBus.Error.ServiceUnknown" or "org.freedesktop.DBus.Error.NameHasNoOwner")
        {
            throw new BtNoAdapterException(); // bluetoothd is not running
        }
    }

    private async Task<(DBusConnection Conn, string Adapter)> WithAdapterAsync(CancellationToken ct)
    {
        var conn = await ConnectAsync(ct);
        var objects = await ObjectsAsync(conn, ct);
        return BluezWire.FindAdapterPath(objects) is { } adapter ? (conn, adapter) : throw new BtNoAdapterException();
    }

    private static Task SetAsync(DBusConnection conn, string path, string iface, string name, WriteBody value, CancellationToken ct)
    {
        var message = Build(conn, BluezWire.Service, path, Props, "Set", "ssv", (ref MessageWriter w) =>
        {
            w.WriteString(iface);
            w.WriteString(name);
            value(ref w);
        });
        return Wait(conn.CallMethodAsync(message), ct);
    }

    private static Task CallAsync(DBusConnection conn, string path, string iface, string member, string? signature, WriteBody? body, CancellationToken ct) =>
        Wait(conn.CallMethodAsync(Build(conn, BluezWire.Service, path, iface, member, signature, body)), ct);

    /// <summary>Waits for a reply, but lets the caller stop waiting. The abandoned call's late answer is ignored.</summary>
    private static async Task Wait(Task call, CancellationToken ct)
    {
        _ = call.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        await call.WaitAsync(ct);
    }

    private static MessageBuffer Build(DBusConnection conn, string destination, string path, string iface, string member, string? signature, WriteBody? body)
    {
        var writer = conn.GetMessageWriter();
        try
        {
            writer.WriteMethodCallHeader(destination, path, iface, member, signature);
            body?.Invoke(ref writer);
            return writer.CreateMessage();
        }
        finally
        {
            writer.Dispose();
        }
    }

    private static BluezObjects ReadObjects(Message message)
    {
        var reader = message.GetBodyReader();
        var result = new BluezObjects();
        var end = reader.ReadDictionaryStart();
        while (reader.HasNext(end))
        {
            var path = reader.ReadObjectPathAsString();
            var interfaces = new Dictionary<string, Dictionary<string, VariantValue>>(StringComparer.Ordinal);
            var interfacesEnd = reader.ReadDictionaryStart();
            while (reader.HasNext(interfacesEnd))
            {
                var name = reader.ReadString();
                interfaces[name] = new Dictionary<string, VariantValue>(reader.ReadDictionaryOfStringToVariantValue(), StringComparer.Ordinal);
            }

            result[path] = interfaces;
        }

        return result;
    }

    // ---- The agent --------------------------------------------------------------------------------------

    /// <summary>Registers our agent as the default one. Done again whenever BlueZ restarts.</summary>
    private async Task RegisterAgentAsync(DBusConnection conn, CancellationToken ct)
    {
        _bluezOwner = await OwnerAsync(conn, ct);
        try
        {
            await CallAsync(conn, "/org/bluez", BluezWire.AgentManagerIface, "RegisterAgent", "os", (ref MessageWriter w) =>
            {
                w.WriteObjectPath(BluezWire.AgentPath);
                w.WriteString(BluezWire.Capability);
            }, ct);
        }
        catch (DBusErrorReplyException e) when (e.ErrorName == "org.bluez.Error.AlreadyExists")
        {
            // Ours already (the connection is the same).
        }

        await CallAsync(conn, "/org/bluez", BluezWire.AgentManagerIface, "RequestDefaultAgent", "o", (ref MessageWriter w) => w.WriteObjectPath(BluezWire.AgentPath), ct);
        _agentRegistered = true;
    }

    private static async Task<string?> OwnerAsync(DBusConnection conn, CancellationToken ct)
    {
        var message = Build(conn, BusName, "/org/freedesktop/DBus", BusName, "GetNameOwner", "s", (ref MessageWriter w) => w.WriteString(BluezWire.Service));
        return await conn.CallMethodAsync(message, static (Message m, object? _) => m.GetBodyReader().ReadString(), null).WaitAsync(ct);
    }

    /// <summary>The exported org.bluez.Agent1. Only BlueZ itself may call it; the core decides what to answer.</summary>
    private sealed class AgentHandler(BluezAdapter owner) : IPathMethodHandler
    {
        public string Path => BluezWire.AgentPath;

        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            var request = context.Request;
            if (request.InterfaceAsString != BluezWire.AgentIface || request.MemberAsString is not { } member)
            {
                context.ReplyUnknownMethodError();
                return default;
            }

            var from = request.SenderAsString;
            if (owner._bluezOwner is not { } bluez || from != bluez)
            {
                context.ReplyError("org.freedesktop.DBus.Error.AccessDenied", "Only BlueZ may call the agent.");
                return default;
            }

            // Read the arguments now, answer later: a code on the TV can take a person many seconds.
            var reader = request.GetBodyReader();
            Func<Task> work;
            try
            {
                work = Prepare(context, member, ref reader);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                context.ReplyError("org.bluez.Error.Rejected", "Bad request.");
                return default;
            }

            context.DisposesAsynchronously = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await work();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    owner._log($"couchbox-bt: agent {member} failed: {e.GetType().Name}");
                    if (!context.ReplySent)
                    {
                        context.ReplyError("org.bluez.Error.Rejected", "Rejected.");
                    }
                }
                finally
                {
                    context.Dispose();
                }
            });
            return default;
        }

        private Func<Task> Prepare(MethodContext context, string member, ref Reader reader)
        {
            var agent = owner._agent;
            switch (member)
            {
                case "Release":
                    return () => Task.FromResult(Done(context, () => owner._agentRegistered = false));
                case "Cancel":
                    return () => Task.FromResult(Done(context, null));
                case "RequestPinCode":
                {
                    var id = DeviceId(reader.ReadObjectPathAsString());
                    return async () =>
                    {
                        var pin = id is null || agent is null ? null : await agent.RequestPinCodeAsync(id);
                        if (pin is null)
                        {
                            Reject(context);
                            return;
                        }

                        using var w = context.CreateReplyWriter("s");
                        w.WriteString(pin);
                        context.Reply(w.CreateMessage());
                    };
                }

                case "RequestPasskey":
                {
                    var id = DeviceId(reader.ReadObjectPathAsString());
                    return async () =>
                    {
                        var key = id is null || agent is null ? null : await agent.RequestPasskeyAsync(id);
                        if (key is null)
                        {
                            Reject(context);
                            return;
                        }

                        using var w = context.CreateReplyWriter("u");
                        w.WriteUInt32(key.Value);
                        context.Reply(w.CreateMessage());
                    };
                }

                case "DisplayPinCode":
                {
                    var id = DeviceId(reader.ReadObjectPathAsString());
                    var pin = reader.ReadString();
                    return async () =>
                    {
                        if (id is not null && agent is not null)
                        {
                            await agent.DisplayPinCodeAsync(id, pin);
                        }

                        Done(context, null);
                    };
                }

                case "DisplayPasskey":
                {
                    var id = DeviceId(reader.ReadObjectPathAsString());
                    var passkey = reader.ReadUInt32();
                    var entered = reader.ReadUInt16();
                    return async () =>
                    {
                        if (id is not null && agent is not null)
                        {
                            await agent.DisplayPasskeyAsync(id, passkey, entered);
                        }

                        Done(context, null);
                    };
                }

                case "RequestConfirmation":
                {
                    var id = DeviceId(reader.ReadObjectPathAsString());
                    var passkey = reader.ReadUInt32();
                    return async () => Answer(context, id is not null && agent is not null && await agent.RequestConfirmationAsync(id, passkey));
                }

                case "RequestAuthorization":
                {
                    var id = DeviceId(reader.ReadObjectPathAsString());
                    return async () => Answer(context, id is not null && agent is not null && await agent.RequestAuthorizationAsync(id));
                }

                case "AuthorizeService":
                {
                    var id = DeviceId(reader.ReadObjectPathAsString());
                    var uuid = reader.ReadString();
                    return async () => Answer(context, id is not null && agent is not null && await agent.AuthorizeServiceAsync(id, uuid));
                }

                default:
                    throw new InvalidOperationException("Unknown agent method.");
            }
        }

        private static string? DeviceId(string path) => BluezWire.IdFromPath(path);

        private static bool Done(MethodContext context, Action? also)
        {
            also?.Invoke();
            using var w = context.CreateReplyWriter(null);
            context.Reply(w.CreateMessage());
            return true;
        }

        private static void Answer(MethodContext context, bool yes)
        {
            if (yes)
            {
                Done(context, null);
            }
            else
            {
                Reject(context);
            }
        }

        private static void Reject(MethodContext context) => context.ReplyError("org.bluez.Error.Rejected", "Rejected.");
    }
}
