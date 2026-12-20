using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Couchbox.Apps.Home;
using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Pin;

namespace Couchbox.Tests;

/// <summary>A clock the tests move by hand (it makes timers that never fire by themselves).</summary>
internal sealed class HomeClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;

    public void Add(TimeSpan span) => Now += span;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NoTimer();

    private sealed class NoTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>A stand-in for Home Assistant's WebSocket: signs in, answers the registry and service calls, pushes updates, can drop or refuse.</summary>
internal sealed class FakeHa : IHaTransportFactory
{
    public string Token = "test-token-VALUE-123";
    public bool Reachable = true;
    public bool AdminRegistry = true;
    public bool FailCalls;
    public bool IgnorePings;
    public bool NotHomeAssistant;
    public int Connections;
    public int Auths;
    public readonly List<string> TokensSeen = [];
    public readonly List<JsonObject> Calls = [];
    public readonly List<string> Commands = [];
    public readonly List<FakeTransport> Live = [];
    public JsonObject States = new();
    public JsonArray Areas = new();
    public JsonArray Devices = new();
    public JsonArray EntityRegistry = new();
    public string Version = "2026.12.1";
    public string TemperatureUnit = "°F";

    public IHaTransport Create() => new FakeTransport(this);

    public void Set(string id, string state, JsonObject? attributes = null) =>
        States[id] = new JsonObject { ["s"] = state, ["a"] = attributes ?? new JsonObject(), ["c"] = "ctx", ["lc"] = 1.0, ["lu"] = 1.0 };

    public void Area(string id, string name) => Areas.Add(new JsonObject { ["area_id"] = id, ["name"] = name });

    public void Device(string id, string? area) => Devices.Add(new JsonObject { ["id"] = id, ["area_id"] = area });

    public void Reg(string entity, string? area = null, string? device = null, string? hiddenBy = null, string? disabledBy = null, string? category = null) =>
        EntityRegistry.Add(new JsonObject { ["entity_id"] = entity, ["area_id"] = area, ["device_id"] = device, ["hidden_by"] = hiddenBy, ["disabled_by"] = disabledBy, ["entity_category"] = category });

    /// <summary>Pushes a subscribe_entities update (the part after "event") to everyone connected.</summary>
    public void Push(JsonObject entitiesEvent)
    {
        foreach (var t in Live.ToList())
        {
            t.PushEntities(entitiesEvent);
        }
    }

    public void Change(string id, string? state = null, JsonObject? addAttributes = null, string[]? removeAttributes = null)
    {
        var plus = new JsonObject();
        if (state is not null)
        {
            plus["s"] = state;
        }

        if (addAttributes is not null)
        {
            plus["a"] = addAttributes;
        }

        plus["lc"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        var change = new JsonObject { ["+"] = plus };
        if (removeAttributes is not null)
        {
            change["-"] = new JsonObject { ["a"] = new JsonArray(removeAttributes.Select(a => (JsonNode)a).ToArray()) };
        }

        Push(new JsonObject { ["c"] = new JsonObject { [id] = change } });
    }

    public void Remove(string id) => Push(new JsonObject { ["r"] = new JsonArray(id) });

    public void DropAll()
    {
        foreach (var t in Live.ToList())
        {
            t.Close();
        }
    }
}

internal sealed class FakeTransport(FakeHa server) : IHaTransport
{
    private readonly Channel<string?> _inbox = Channel.CreateUnbounded<string?>();
    private int _entitiesSub;
    private bool _authed;

    public Task ConnectAsync(Uri uri, CancellationToken ct)
    {
        if (!server.Reachable)
        {
            throw new HttpRequestException("no route");
        }

        server.Connections++;
        lock (server.Live)
        {
            server.Live.Add(this);
        }

        _inbox.Writer.TryWrite(server.NotHomeAssistant ? "hello" : $"{{\"type\":\"auth_required\",\"ha_version\":\"{server.Version}\"}}");
        return Task.CompletedTask;
    }

    public Task SendAsync(string text, CancellationToken ct)
    {
        var m = JsonNode.Parse(text)!.AsObject();
        var type = m["type"]!.GetValue<string>();
        var id = m["id"]?.GetValue<int>() ?? 0;
        if (type == "auth")
        {
            server.Auths++;
            var token = m["access_token"]!.GetValue<string>();
            server.TokensSeen.Add(token);
            _authed = token == server.Token;
            _inbox.Writer.TryWrite(_authed ? "{\"type\":\"auth_ok\"}" : "{\"type\":\"auth_invalid\",\"message\":\"Invalid access token or password\"}");
            if (!_authed)
            {
                _inbox.Writer.TryComplete();
            }

            return Task.CompletedTask;
        }

        if (!_authed)
        {
            return Task.CompletedTask;
        }

        server.Commands.Add(type);
        switch (type)
        {
            case "get_config":
                Ok(id, new JsonObject { ["unit_system"] = new JsonObject { ["temperature"] = server.TemperatureUnit } });
                break;
            case "config/area_registry/list":
                Registry(id, server.Areas);
                break;
            case "config/device_registry/list":
                Registry(id, server.Devices);
                break;
            case "config/entity_registry/list":
                Registry(id, server.EntityRegistry);
                break;
            case "subscribe_entities":
                _entitiesSub = id;
                Ok(id, null);
                _inbox.Writer.TryWrite(new JsonObject { ["id"] = id, ["type"] = "event", ["event"] = new JsonObject { ["a"] = server.States.DeepClone() } }.ToJsonString());
                break;
            case "subscribe_events":
                Ok(id, null);
                break;
            case "get_states":
                var list = new JsonArray();
                foreach (var (key, value) in server.States)
                {
                    list.Add(new JsonObject { ["entity_id"] = key, ["state"] = value!["s"]!.DeepClone(), ["attributes"] = value["a"]!.DeepClone() });
                }

                Ok(id, list);
                break;
            case "call_service":
                server.Calls.Add(m);
                if (server.FailCalls)
                {
                    _inbox.Writer.TryWrite($"{{\"id\":{id},\"type\":\"result\",\"success\":false,\"error\":{{\"code\":\"home_assistant_error\",\"message\":\"Service blew up\"}}}}");
                }
                else
                {
                    Ok(id, new JsonObject());
                }

                break;
            case "ping":
                if (!server.IgnorePings)
                {
                    _inbox.Writer.TryWrite($"{{\"id\":{id},\"type\":\"pong\"}}");
                }

                break;
            default:
                _inbox.Writer.TryWrite($"{{\"id\":{id},\"type\":\"result\",\"success\":false,\"error\":{{\"code\":\"unknown_command\",\"message\":\"Unknown command.\"}}}}");
                break;
        }

        return Task.CompletedTask;
    }

    private void Registry(int id, JsonArray rows)
    {
        if (!server.AdminRegistry)
        {
            _inbox.Writer.TryWrite($"{{\"id\":{id},\"type\":\"result\",\"success\":false,\"error\":{{\"code\":\"unauthorized\",\"message\":\"Unauthorized\"}}}}");
            return;
        }

        Ok(id, rows);
    }

    private void Ok(int id, JsonNode? result) =>
        _inbox.Writer.TryWrite(new JsonObject { ["id"] = id, ["type"] = "result", ["success"] = true, ["result"] = result?.DeepClone() }.ToJsonString());

    public void PushEntities(JsonObject e)
    {
        if (_entitiesSub != 0)
        {
            _inbox.Writer.TryWrite(new JsonObject { ["id"] = _entitiesSub, ["type"] = "event", ["event"] = e.DeepClone() }.ToJsonString());
        }
    }

    public void Close() => _inbox.Writer.TryComplete();

    public async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        try
        {
            return await _inbox.Reader.ReadAsync(ct);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (server.Live)
        {
            server.Live.Remove(this);
        }

        _inbox.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}

/// <summary>A little house: rooms, lights, a thermostat, cameras, scenes, a lock, a garage door and an alarm.</summary>
internal static class HomeHouse
{
    public static FakeHa Build()
    {
        var ha = new FakeHa();
        ha.Area("living", "Living Room");
        ha.Area("kitchen", "Kitchen");
        ha.Area("garage", "Garage");
        ha.Device("dev-lamp", "living");
        ha.Set("light.ceiling", "on", new JsonObject { ["friendly_name"] = "Ceiling Lights", ["brightness"] = 128, ["supported_color_modes"] = new JsonArray("brightness") });
        ha.Set("light.kitchen", "off", new JsonObject { ["friendly_name"] = "Kitchen Lights", ["supported_color_modes"] = new JsonArray("onoff") });
        ha.Set("light.lamp", "off", new JsonObject { ["friendly_name"] = "Lamp", ["supported_color_modes"] = new JsonArray("brightness") });
        ha.Set("light.hidden_one", "on", new JsonObject { ["friendly_name"] = "Hidden One" });
        ha.Set("light.nowhere", "on", new JsonObject { ["friendly_name"] = "Hall Light" });
        ha.Set("switch.fan", "off", new JsonObject { ["friendly_name"] = "Fan" });
        ha.Set("switch.mystery", "off", new JsonObject { ["friendly_name"] = "Mystery Plug" });
        ha.Set("climate.hvac", "heat", new JsonObject { ["friendly_name"] = "Downstairs", ["temperature"] = 70, ["current_temperature"] = 68, ["min_temp"] = 50, ["max_temp"] = 90, ["hvac_action"] = "heating" });
        ha.Set("camera.front", "idle", new JsonObject { ["friendly_name"] = "Front Door Cam" });
        ha.Set("camera.drive", "idle", new JsonObject { ["friendly_name"] = "Driveway" });
        ha.Set("scene.movie", "scening", new JsonObject { ["friendly_name"] = "Movie night" });
        ha.Set("script.lights_off", "off", new JsonObject { ["friendly_name"] = "All lights off" });
        ha.Set("lock.front", "locked", new JsonObject { ["friendly_name"] = "Front Door Lock" });
        ha.Set("cover.garage", "closed", new JsonObject { ["friendly_name"] = "Garage Door", ["device_class"] = "garage" });
        ha.Set("cover.blind", "open", new JsonObject { ["friendly_name"] = "Blind", ["device_class"] = "blind" });
        ha.Set("alarm_control_panel.house", "disarmed", new JsonObject { ["friendly_name"] = "House Alarm" });
        ha.Set("sensor.battery", "50", new JsonObject { ["friendly_name"] = "Battery" });
        ha.Set("binary_sensor.door_ring", "off", new JsonObject { ["friendly_name"] = "Door ring" });
        ha.Set("binary_sensor.door_person", "off", new JsonObject { ["friendly_name"] = "Door person" });
        ha.Reg("light.ceiling", area: "living");
        ha.Reg("light.kitchen", area: "kitchen");
        ha.Reg("light.lamp", device: "dev-lamp");
        ha.Reg("light.hidden_one", area: "living", hiddenBy: "user");
        ha.Reg("switch.fan", area: "kitchen");
        ha.Reg("switch.mystery");
        ha.Reg("climate.hvac", area: "living");
        ha.Reg("camera.front", area: "garage");
        ha.Reg("lock.front", area: "garage");
        ha.Reg("cover.garage", area: "garage");
        ha.Reg("alarm_control_panel.house", area: "garage");
        ha.Reg("sensor.battery", area: "living", category: "diagnostic");
        return ha;
    }
}

internal sealed class HomeBox : IDisposable
{
    public readonly DirectoryInfo Dir = Directory.CreateTempSubdirectory("couchbox-home-");
    public readonly FakeHa Ha;
    public readonly HomeClock Clock = new();
    public readonly PieceNotifications Notices;
    public readonly HomeServices Home;
    public readonly List<string> Log = [];
    public bool Installed = true;
    public readonly PinStore Pins;

    public HomeBox(FakeHa? ha = null, bool connect = true)
    {
        Ha = ha ?? HomeHouse.Build();
        Notices = new PieceNotifications(Clock);
        Home = new HomeServices(Dir.FullName, Ha, Notices, () => Installed, Clock, delay: Delay);
        Pins = new PinStore(new PinPaths { Directory = Path.Combine(Dir.FullName, "pin") });
        Pins.Create("2580");
        if (connect)
        {
            Home.Files.SaveConnection(new HaConnection("http://ha.test:8123", Ha.Token));
        }
    }

    public readonly List<TimeSpan> Delays = [];

    // Waits that the test cares about are recorded and finish at once; the 30 s ping wait never finishes (so a quiet connection stays quiet).
    private Task Delay(TimeSpan span, CancellationToken ct)
    {
        if (span == HaClient.PingEvery)
        {
            return Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        lock (Delays)
        {
            Delays.Add(span);
        }

        return Task.Delay(1, ct);
    }

    public async Task StartAsync()
    {
        Home.Client.Start();
        await Until(() => Home.Client.Status == HaStatus.Connected && Home.Client.Loaded);
    }

    public static async Task Until(Func<bool> condition, int ms = 5000)
    {
        var end = Environment.TickCount64 + ms;
        while (!condition())
        {
            if (Environment.TickCount64 > end)
            {
                throw new TimeoutException("condition not reached");
            }

            await Task.Delay(5);
        }
    }

    public void Dispose()
    {
        Home.Client.DisposeAsync().AsTask().Wait(3000);
        try
        {
            Dir.Delete(true);
        }
        catch (IOException)
        {
        }
    }
}
