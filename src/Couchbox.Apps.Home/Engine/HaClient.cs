using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Home;

/// <summary>
/// The launcher's one connection to Home Assistant (server side only: the TV page never sees the token).
/// It signs in over /api/websocket, reads rooms and devices, follows every state change with subscribe_entities, sends actions with call_service,
/// and reconnects by itself with growing waits when the connection drops. A rejected token stops the retrying until a new one is saved.
/// The token is only ever put in the sign-in message; nothing here writes it anywhere.
/// </summary>
public sealed class HaClient : IAsyncDisposable
{
    public static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(25);
    public static readonly TimeSpan PongWithin = TimeSpan.FromSeconds(10);

    private readonly IHaTransportFactory _factory;
    private readonly Func<HaConnection?> _credentials;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private readonly Dictionary<string, HaState> _states = new(StringComparer.Ordinal);
    private CancellationTokenSource? _stop;
    private CancellationTokenSource? _session;
    private Task? _loop;
    private IHaTransport? _transport;
    private int _nextId;
    private readonly Dictionary<int, TaskCompletionSource<JsonElement>> _pending = [];
    private readonly Dictionary<int, Action<JsonElement>> _events = [];
    private HaConnection? _usedConnection;
    private readonly TimeSpan _pongWithin;
    private int _wake;
    private readonly SemaphoreSlim _wakeSignal = new(0, int.MaxValue);

    public HaClient(IHaTransportFactory factory, Func<HaConnection?> credentials, Func<TimeSpan, CancellationToken, Task>? delay = null, Action<string>? log = null, TimeSpan? pongWithin = null)
    {
        _pongWithin = pongWithin ?? PongWithin;
        _factory = factory;
        _credentials = credentials;
        _delay = delay ?? ((span, ct) => Task.Delay(span, ct));
        _log = log ?? (_ => { });
    }

    public HaStatus Status { get; private set; } = HaStatus.NotSetUp;

    /// <summary>Home Assistant's own words for the version ("2026.12.1"), once connected.</summary>
    public string? Version { get; private set; }

    /// <summary>"°C" or "°F", from Home Assistant's own settings.</summary>
    public string TemperatureUnit { get; private set; } = "°F";

    /// <summary>Rooms, devices and entities, or null when this sign-in may not read them (the dashboard then shows flat lists).</summary>
    public HaRegistry? Registry { get; private set; }

    public bool Loaded { get; private set; }

    /// <summary>The connection itself changed (status, first load, rooms). One state changing is <see cref="StateChanged"/>, not this.</summary>
    public event Action? Changed;

    public event Action<HaStateChange>? StateChanged;

    public event Action? RegistryChanged;

    public IReadOnlyCollection<HaState> States
    {
        get
        {
            lock (_gate)
            {
                return _states.Values.ToList();
            }
        }
    }

    public HaState? Get(string entityId)
    {
        lock (_gate)
        {
            return _states.GetValueOrDefault(entityId);
        }
    }

    /// <summary>The address Home is connected (or trying to connect) to. Never the token.</summary>
    public string? Address => _usedConnection?.Url;

    /// <summary>The sign-in the camera pictures use. Only the launcher's own proxy reads it.</summary>
    internal HaConnection? CurrentConnection => _credentials();

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is not null)
            {
                return;
            }

            _stop = new CancellationTokenSource();
            _loop = Task.Run(() => RunAsync(_stop.Token));
        }
    }

    /// <summary>The address or token changed (or was forgotten): drop the connection and sign in again with what is saved now.</summary>
    public void CredentialsChanged()
    {
        Interlocked.Increment(ref _wake);
        SafeCancel(_session);
        _wakeSignal.Release();
    }

    private static void SafeCancel(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void SetStatus(HaStatus status)
    {
        if (Status == status)
        {
            return;
        }

        Status = status;
        Raise();
    }

    private void Raise()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception)
        {
        }
    }

    internal async Task RunAsync(CancellationToken stop)
    {
        var attempt = 0;
        while (!stop.IsCancellationRequested)
        {
            var wakeAtStart = Volatile.Read(ref _wake);
            var connection = _credentials();
            // A change that came before this read is already in what was read: its wake-up is spent.
            while (_wakeSignal.CurrentCount > 0 && _wakeSignal.Wait(0))
            {
            }

            _usedConnection = connection;
            if (connection is null)
            {
                Clear();
                SetStatus(HaStatus.NotSetUp);
                await WaitForChangeAsync(TimeSpan.FromSeconds(5), stop);
                continue;
            }

            _session = CancellationTokenSource.CreateLinkedTokenSource(stop);
            var outcome = SessionEnd.Dropped;
            var authed = false;
            try
            {
                SetStatus(HaStatus.Connecting);
                (outcome, authed) = await SessionAsync(connection, _session.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _log($"home: connection ended ({e.GetType().Name})");
            }
            finally
            {
                _session.Dispose();
                await CloseAsync();
            }

            if (stop.IsCancellationRequested)
            {
                break;
            }

            if (Volatile.Read(ref _wake) != wakeAtStart)
            {
                // New address or token: connect again at once.
                attempt = 0;
                continue;
            }

            if (outcome == SessionEnd.TokenRejected)
            {
                SetStatus(HaStatus.TokenRejected);
                attempt = 0;
                await WaitForChangeAsync(Timeout.InfiniteTimeSpan, stop);
                continue;
            }

            SetStatus(HaStatus.CantReach);
            attempt = authed ? 0 : attempt;
            var wait = Backoff[Math.Min(attempt, Backoff.Length - 1)];
            attempt++;
            _log($"home: Home Assistant not reachable, trying again in {(int)wait.TotalSeconds} s");
            try
            {
                await WaitForChangeAsync(wait, stop);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    // Waits for the time to pass or for CredentialsChanged, whichever comes first.
    private async Task WaitForChangeAsync(TimeSpan span, CancellationToken stop)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var signal = _wakeSignal.WaitAsync(linked.Token);
        var timer = span == Timeout.InfiniteTimeSpan ? Task.Delay(Timeout.InfiniteTimeSpan, linked.Token) : _delay(span, linked.Token);
        try
        {
            await Task.WhenAny(signal, timer);
        }
        finally
        {
            linked.Cancel();
            try
            {
                await Task.WhenAll(signal, timer);
            }
            catch (OperationCanceledException)
            {
            }
        }

        while (_wakeSignal.CurrentCount > 0 && _wakeSignal.Wait(0))
        {
        }
    }

    private enum SessionEnd
    {
        Dropped,
        TokenRejected,
    }

    private async Task<(SessionEnd End, bool Authed)> SessionAsync(HaConnection connection, CancellationToken ct)
    {
        var transport = _factory.Create();
        _transport = transport;
        using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            connectTimeout.CancelAfter(CommandTimeout);
            try
            {
                await transport.ConnectAsync(connection.WebSocketUri, connectTimeout.Token);
                var hello = ParseOrNull(await transport.ReceiveAsync(connectTimeout.Token));
                if (hello is null || TypeOf(hello.Value) != "auth_required")
                {
                    return (SessionEnd.Dropped, false);
                }

                if (hello.Value.TryGetProperty("ha_version", out var version) && version.ValueKind == JsonValueKind.String)
                {
                    Version = version.GetString();
                }

                await transport.SendAsync(new JsonObject { ["type"] = "auth", ["access_token"] = connection.Token }.ToJsonString(), connectTimeout.Token);
                var answer = ParseOrNull(await transport.ReceiveAsync(connectTimeout.Token));
                switch (answer is null ? null : TypeOf(answer.Value))
                {
                    case "auth_ok":
                        break;
                    case "auth_invalid":
                        return (SessionEnd.TokenRejected, false);
                    default:
                        return (SessionEnd.Dropped, false);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (SessionEnd.Dropped, false);
            }
        }

        var reader = Task.Run(() => ReadLoopAsync(transport, ct), CancellationToken.None);
        try
        {
            await StartSessionAsync(ct);
            var pings = PingLoopAsync(ct);
            await Task.WhenAny(reader, pings);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is TimeoutException or HaCommandException or IOException or System.Net.WebSockets.WebSocketException or JsonException or InvalidOperationException)
        {
            _log($"home: session ended ({e.GetType().Name})");
        }

        FailAllPending();
        try
        {
            await reader.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
        }

        return (SessionEnd.Dropped, true);
    }

    private async Task StartSessionAsync(CancellationToken ct)
    {
        // Home Assistant's own settings (units).
        try
        {
            var config = await CommandAsync(new JsonObject { ["type"] = "get_config" }, ct);
            if (config.TryGetProperty("unit_system", out var units) && units.TryGetProperty("temperature", out var unit) && unit.ValueKind == JsonValueKind.String)
            {
                TemperatureUnit = unit.GetString() ?? TemperatureUnit;
            }
        }
        catch (HaCommandException)
        {
        }

        await LoadRegistryAsync(ct);

        // The first event of subscribe_entities carries every entity; later ones carry only changes.
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _states.Clear();
            Loaded = false;
        }

        var id = NextId();
        _events[id] = e =>
        {
            ApplyEntityEvent(e, initial: !first.Task.IsCompleted);
            first.TrySetResult();
        };
        await CommandAsync(new JsonObject { ["type"] = "subscribe_entities" }, ct, id);
        await first.Task.WaitAsync(CommandTimeout, ct);
        // Connected first, then loaded: anyone who sees "loaded" can already send an action.
        SetStatus(HaStatus.Connected);
        Loaded = true;

        // Rooms, devices and names changed in Home Assistant: read them again (best effort; only some sign-ins may subscribe).
        foreach (var type in new[] { "area_registry_updated", "device_registry_updated", "entity_registry_updated" })
        {
            try
            {
                var subId = NextId();
                _events[subId] = _ => ScheduleRegistryRefresh(ct);
                await CommandAsync(new JsonObject { ["type"] = "subscribe_events", ["event_type"] = type }, ct, subId);
            }
            catch (HaCommandException)
            {
            }
        }

        Raise();
    }

    private int _refreshScheduled;

    private void ScheduleRegistryRefresh(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _refreshScheduled, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _delay(TimeSpan.FromSeconds(2), ct);
                Interlocked.Exchange(ref _refreshScheduled, 0);
                await LoadRegistryAsync(ct);
                RegistryChanged?.Invoke();
                Raise();
            }
            catch (Exception e) when (e is OperationCanceledException or HaCommandException or TimeoutException or IOException)
            {
                Interlocked.Exchange(ref _refreshScheduled, 0);
            }
        }, CancellationToken.None);
    }

    private async Task LoadRegistryAsync(CancellationToken ct)
    {
        try
        {
            var areas = await CommandAsync(new JsonObject { ["type"] = "config/area_registry/list" }, ct);
            var devices = await CommandAsync(new JsonObject { ["type"] = "config/device_registry/list" }, ct);
            var entities = await CommandAsync(new JsonObject { ["type"] = "config/entity_registry/list" }, ct);
            Registry = HaRegistry.Parse(areas, devices, entities);
        }
        catch (HaCommandException)
        {
            // This sign-in may not read rooms (not an administrator): the dashboard shows flat lists instead.
            Registry = null;
        }
    }

    private async Task ReadLoopAsync(IHaTransport transport, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var text = await transport.ReceiveAsync(ct);
                if (text is null)
                {
                    return;
                }

                var message = ParseOrNull(text);
                if (message is null)
                {
                    continue;
                }

                var m = message.Value;
                var id = m.TryGetProperty("id", out var idElement) && idElement.TryGetInt32(out var i) ? i : -1;
                switch (TypeOf(m))
                {
                    case "result":
                    case "pong":
                        TaskCompletionSource<JsonElement>? waiting;
                        lock (_gate)
                        {
                            _pending.Remove(id, out waiting);
                        }

                        waiting?.TrySetResult(m.Clone());
                        break;
                    case "event":
                        Action<JsonElement>? handler;
                        lock (_gate)
                        {
                            _events.TryGetValue(id, out handler);
                        }

                        if (handler is not null && m.TryGetProperty("event", out var ev))
                        {
                            try
                            {
                                handler(ev.Clone());
                            }
                            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
                            {
                                _log("home: ignored an update it could not read");
                            }
                        }

                        break;
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or System.Net.WebSockets.WebSocketException or IOException or InvalidOperationException)
        {
        }
    }

    private async Task PingLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await _delay(PingEvery, ct);
            try
            {
                await CommandAsync(new JsonObject { ["type"] = "ping" }, ct, timeout: _pongWithin);
            }
            catch (Exception e) when (e is TimeoutException or HaCommandException)
            {
                _log("home: Home Assistant stopped answering");
                return;
            }
        }
    }

    private int NextId() => Interlocked.Increment(ref _nextId);

    private void FailAllPending()
    {
        List<TaskCompletionSource<JsonElement>> all;
        lock (_gate)
        {
            all = _pending.Values.ToList();
            _pending.Clear();
            _events.Clear();
        }

        foreach (var tcs in all)
        {
            tcs.TrySetException(new HaCommandException("closed", "The connection to Home Assistant closed."));
        }
    }

    /// <summary>Sends a command and waits for its answer. Returns the "result" part, or throws <see cref="HaCommandException"/> with Home Assistant's error.</summary>
    private async Task<JsonElement> CommandAsync(JsonObject command, CancellationToken ct, int? id = null, TimeSpan? timeout = null)
    {
        var transport = _transport ?? throw new HaCommandException("closed", "Not connected.");
        var useId = id ?? NextId();
        command["id"] = useId;
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _pending[useId] = tcs;
        }

        try
        {
            await transport.SendAsync(command.ToJsonString(), ct);
            JsonElement answer;
            try
            {
                answer = await tcs.Task.WaitAsync(timeout ?? CommandTimeout, ct);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException("Home Assistant did not answer.");
            }

            if (TypeOf(answer) == "pong")
            {
                return answer;
            }

            if (answer.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                return answer.TryGetProperty("result", out var result) ? result : default;
            }

            var code = "failed";
            var text = "Home Assistant said no.";
            if (answer.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object)
            {
                code = error.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? code : code;
                text = error.TryGetProperty("message", out var mm) && mm.ValueKind == JsonValueKind.String ? mm.GetString() ?? text : text;
            }

            throw new HaCommandException(code, text);
        }
        finally
        {
            lock (_gate)
            {
                _pending.Remove(useId);
            }
        }
    }

    /// <summary>Asks Home Assistant to do something (light.turn_on, climate.set_temperature, scene.turn_on, lock.unlock ...).</summary>
    public async Task<HaCallResult> CallServiceAsync(string domain, string service, string? entityId, JsonObject? data = null, CancellationToken ct = default)
    {
        if (Status != HaStatus.Connected || _session is null)
        {
            return new HaCallResult(false, "Can't reach Home Assistant.");
        }

        var command = new JsonObject { ["type"] = "call_service", ["domain"] = domain, ["service"] = service };
        if (data is not null)
        {
            command["service_data"] = data.DeepClone();
        }

        if (entityId is not null)
        {
            command["target"] = new JsonObject { ["entity_id"] = entityId };
        }

        try
        {
            await CommandAsync(command, ct);
            return new HaCallResult(true);
        }
        catch (HaCommandException e)
        {
            return new HaCallResult(false, e.Message);
        }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or IOException or System.Net.WebSockets.WebSocketException or InvalidOperationException)
        {
            return new HaCallResult(false, "Home Assistant did not answer.");
        }
    }

    // subscribe_entities: the first event {"a": {id: {s, a, lc, lu, c}}} lists everything; later ones add ("a"), change ("c": {id: {"+": {...}, "-": {...}}}) and remove ("r").
    private void ApplyEntityEvent(JsonElement e, bool initial)
    {
        var changes = new List<HaStateChange>();
        lock (_gate)
        {
            if (e.TryGetProperty("a", out var added) && added.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in added.EnumerateObject())
                {
                    var old = _states.GetValueOrDefault(p.Name);
                    var state = StateFrom(p.Name, p.Value);
                    _states[p.Name] = state;
                    changes.Add(new HaStateChange(p.Name, old, state, initial));
                }
            }

            if (e.TryGetProperty("c", out var changed) && changed.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in changed.EnumerateObject())
                {
                    var old = _states.GetValueOrDefault(p.Name);
                    if (old is null)
                    {
                        continue;
                    }

                    var state = old.State;
                    var attributes = (JsonObject)old.Attributes.DeepClone();
                    var lastChanged = old.LastChanged;
                    if (p.Value.TryGetProperty("+", out var plus) && plus.ValueKind == JsonValueKind.Object)
                    {
                        if (plus.TryGetProperty("s", out var s) && s.ValueKind == JsonValueKind.String)
                        {
                            state = s.GetString() ?? state;
                        }

                        if (plus.TryGetProperty("a", out var a) && a.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var attribute in a.EnumerateObject())
                            {
                                attributes[attribute.Name] = JsonNode.Parse(attribute.Value.GetRawText());
                            }
                        }

                        if (plus.TryGetProperty("lc", out var lc))
                        {
                            lastChanged = lc.ToString();
                        }
                    }

                    if (p.Value.TryGetProperty("-", out var minus) && minus.ValueKind == JsonValueKind.Object
                        && minus.TryGetProperty("a", out var gone) && gone.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var name in gone.EnumerateArray())
                        {
                            if (name.ValueKind == JsonValueKind.String)
                            {
                                attributes.Remove(name.GetString()!);
                            }
                        }
                    }

                    var next = new HaState(p.Name, state, attributes, lastChanged);
                    _states[p.Name] = next;
                    changes.Add(new HaStateChange(p.Name, old, next, false));
                }
            }

            if (e.TryGetProperty("r", out var removed) && removed.ValueKind == JsonValueKind.Array)
            {
                foreach (var name in removed.EnumerateArray())
                {
                    if (name.ValueKind == JsonValueKind.String && _states.Remove(name.GetString()!, out var old))
                    {
                        changes.Add(new HaStateChange(old.EntityId, old, null, false));
                    }
                }
            }
        }

        foreach (var change in changes)
        {
            try
            {
                StateChanged?.Invoke(change);
            }
            catch (Exception)
            {
            }
        }

    }

    private static HaState StateFrom(string id, JsonElement e)
    {
        var state = e.TryGetProperty("s", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "unknown" : "unknown";
        var attributes = e.TryGetProperty("a", out var a) && a.ValueKind == JsonValueKind.Object ? JsonNode.Parse(a.GetRawText()) as JsonObject ?? new JsonObject() : new JsonObject();
        var changed = e.TryGetProperty("lc", out var lc) ? lc.ToString() : e.TryGetProperty("lu", out var lu) ? lu.ToString() : null;
        return new HaState(id, state, attributes, changed);
    }

    private static JsonElement? ParseOrNull(string? text)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TypeOf(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;

    private void Clear()
    {
        lock (_gate)
        {
            _states.Clear();
            Loaded = false;
        }

        Registry = null;
    }

    private async Task CloseAsync()
    {
        var transport = _transport;
        _transport = null;
        if (transport is not null)
        {
            try
            {
                await transport.DisposeAsync();
            }
            catch (Exception)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        SafeCancel(_stop);
        SafeCancel(_session);
        _wakeSignal.Release();
        if (_loop is not null)
        {
            try
            {
                await _loop.WaitAsync(TimeSpan.FromSeconds(3));
            }
            catch (Exception)
            {
            }
        }
    }
}

/// <summary>Home Assistant answered a command with an error. The message is Home Assistant's own words, never the token.</summary>
public sealed class HaCommandException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
