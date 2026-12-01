namespace Couchbox.Input;

public static class SourceConfig
{
    public static IReadOnlyList<(string Id, bool Enabled)> Load(string path)
    {
        if (!File.Exists(path))
        {
            return
            [
                ("keyboard-mouse", true),
                ("gamepad", true),
                ("cec", false),
                ("flirc", false),
                ("rf-remote", false),
            ];
        }

        var sections = SimpleConfig.Parse(File.ReadAllText(path));
        if (!sections.TryGetValue("sources", out var table))
        {
            throw new InvalidDataException($"No [sources] section in {path}");
        }

        return table.Select(pair => (pair.Key, ParseBool(pair.Value, pair.Key))).ToList();
    }

    private static bool ParseBool(string value, string key)
    {
        if (bool.TryParse(value, out var parsed))
        {
            return parsed;
        }

        throw new InvalidDataException($"Source '{key}' must be true or false, got '{value}'");
    }
}

public static class InputSourceFactory
{
    public static IInputSource Create(string id, string configDirectory)
    {
        return id switch
        {
            "keyboard-mouse" => new EvdevNavSource(
                id,
                "Keyboard and mouse",
                Path.Combine(configDirectory, "keyboard-mouse.toml"),
                node => !InputNodes.IsGamepad(node.Name, node.Joystick),
                axes: false),
            "gamepad" => new EvdevNavSource(
                id,
                "Gamepad",
                Path.Combine(configDirectory, "gamepad.toml"),
                node => InputNodes.IsGamepad(node.Name, node.Joystick),
                axes: true),
            "cec" => new UnavailableSource(id, "HDMI-CEC", "HDMI-CEC arrives in a later milestone (Pulse-Eight adapter)."),
            "flirc" => new UnavailableSource(id, "Flirc IR", "Flirc IR arrives in a later milestone. A programmed Flirc already looks like a keyboard."),
            "rf-remote" => new UnavailableSource(id, "Bluetooth or RF remote", "Bluetooth and RF remotes arrive in a later milestone. Most already look like a keyboard."),
            _ => throw new InvalidDataException($"Unknown input source '{id}'"),
        };
    }
}

public sealed class UnavailableSource : IInputSource
{
    public UnavailableSource(string id, string displayName, string reason)
    {
        Id = id;
        DisplayName = displayName;
        UnavailableReason = reason;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string? UnavailableReason { get; }
    public IReadOnlyList<InputDeviceInfo> Devices { get; } = [];
    public event Action<NavAction, SourceInfo>? Emitted
    {
        add { }
        remove { }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync() => Task.CompletedTask;
}

public sealed class EvdevNavSource : IInputSource
{
    private readonly Func<InputNode, bool> _match;
    private readonly List<InputDeviceInfo> _devices = [];
    private readonly List<Stream> _streams = [];
    private readonly List<Task> _tasks = [];
    private readonly object _gate = new();
    private readonly object _openedGate = new();
    private readonly HashSet<string> _opened = new(StringComparer.Ordinal);
    private CancellationTokenSource? _cts;
    private HomeChord? _chord;
    private AxisTracker? _axesTracker;
    private DirectionHold? _hold;
    private NavAction? _heldFromKey;

    public EvdevNavSource(string id, string displayName, string keymapPath, Func<InputNode, bool> match, bool axes)
    {
        Id = id;
        DisplayName = displayName;
        Keymap = File.Exists(keymapPath)
            ? Couchbox.Input.Keymap.Load(keymapPath)
            : new Dictionary<ushort, NavAction>();
        _match = match;
        if (axes)
        {
            _axesTracker = new AxisTracker();
        }

        if (id == "gamepad")
        {
            _chord = new HomeChord();
            _hold = new DirectionHold();
        }
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string? UnavailableReason => null;
    public IReadOnlyDictionary<ushort, NavAction> Keymap { get; }
    public IReadOnlyList<InputDeviceInfo> Devices
    {
        get
        {
            lock (_gate)
            {
                return _devices.ToList();
            }
        }
    }

    public event Action<NavAction, SourceInfo>? Emitted;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _ = RescanLoop(_cts.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_cts is not null)
        {
            await _cts.CancelAsync();
        }

        lock (_gate)
        {
            foreach (var stream in _streams)
            {
                stream.Dispose();
            }
        }

        try
        {
            await Task.WhenAll(_tasks);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RescanLoop(CancellationToken cancellationToken)
    {
        var nextScan = DateTimeOffset.MinValue;
        while (!cancellationToken.IsCancellationRequested)
        {
            var now = DateTimeOffset.UtcNow;
            if (now < nextScan)
            {
                if (_chord is not null && _chord.Poll(now))
                {
                    Emitted?.Invoke(NavAction.Home, new SourceInfo(Id, "Back+Start", null));
                }

                var repeated = _hold?.Poll(now);
                if (repeated is not null)
                {
                    Emitted?.Invoke(repeated.Value, new SourceInfo(Id, "repeat", null));
                }

                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(40), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            nextScan = now.AddSeconds(2);
            IReadOnlyList<InputNode> nodes;
            try
            {
                nodes = InputNodes.Scan();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine($"couchbox-input: scan failed: {ex.Message}");
                nodes = [];
            }

            foreach (var node in nodes)
            {
                if (!_match(node) || !Claim(node.EventPath))
                {
                    continue;
                }

                Stream? stream = null;
                try
                {
                    stream = new FileStream(node.EventPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"couchbox-input: cannot open {node.EventPath} ({node.Name}): {ex.Message}");
                    Release(node.EventPath);
                    continue;
                }

                lock (_gate)
                {
                    _streams.Add(stream);
                    _devices.Add(new InputDeviceInfo(node.EventPath, node.Name, Id, true));
                }

                Console.WriteLine($"couchbox-input: {Id} reading {node.EventPath} ({node.Name})");

                var task = Task.Run(() => ReadDevice(stream, node, cancellationToken), cancellationToken);
                _tasks.Add(task);
            }

            if (_chord is not null && _chord.Poll(DateTimeOffset.UtcNow))
            {
                Emitted?.Invoke(NavAction.Home, new SourceInfo(Id, "Back+Start", null));
            }

            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(40), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void ReadDevice(Stream stream, InputNode node, CancellationToken cancellationToken)
    {
        var buffer = new byte[EvdevEvent.Size * 16];
        var pending = new byte[EvdevEvent.Size];
        var filled = 0;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int read;
                try
                {
                    read = stream.Read(buffer, 0, buffer.Length);
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    return;
                }

                if (read <= 0)
                {
                    return;
                }

                var incoming = buffer.AsSpan(0, read);
                while (incoming.Length > 0)
                {
                    var take = Math.Min(EvdevEvent.Size - filled, incoming.Length);
                    incoming[..take].CopyTo(pending.AsSpan(filled));
                    filled += take;
                    incoming = incoming[take..];
                    if (filled < EvdevEvent.Size)
                    {
                        continue;
                    }

                    filled = 0;
                    if (!EvdevEvent.TryRead(pending, out var ev))
                    {
                        continue;
                    }

                    Handle(ev, node);
                }
            }
        }
        finally
        {
            // The node can come back on the same event path. Leave it out of the open set.
            Release(node.EventPath);
            lock (_gate)
            {
                _streams.Remove(stream);
                _devices.RemoveAll(device => device.Path == node.EventPath);
            }

            try
            {
                stream.Dispose();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        }
    }

    private bool Claim(string path)
    {
        lock (_openedGate)
        {
            return _opened.Add(path);
        }
    }

    private void Release(string path)
    {
        lock (_openedGate)
        {
            _opened.Remove(path);
        }
    }

    public void Handle(EvdevEvent ev, InputNode node)
    {
        var info = new SourceInfo(Id, node.Name, node.EventPath);
        if (ev.Type == EvdevEvent.EvKey)
        {
            if (_chord is not null && _chord.OnKey(ev.Code, ev.Value, DateTimeOffset.UtcNow))
            {
                Emitted?.Invoke(NavAction.Home, info);
            }

            if (ev.Value == 0)
            {
                if (_hold is not null && Keymap.TryGetValue(ev.Code, out var released) && released == _heldFromKey)
                {
                    _heldFromKey = null;
                    _hold.Set(null, DateTimeOffset.UtcNow);
                }

                return;
            }

            if (ev.Value == 2 && _hold is not null)
            {
                return;
            }

            if (Keymap.TryGetValue(ev.Code, out var action))
            {
                if (_hold is not null && IsDirection(action))
                {
                    _heldFromKey = action;
                    _hold.Set(action, DateTimeOffset.UtcNow);
                }

                Emitted?.Invoke(action, info);
            }

            return;
        }

        if (ev.Type == EvdevEvent.EvAbs && _axesTracker is not null)
        {
            if (!_axesTracker.TryApply(ev.Code, ev.Value, out var action))
            {
                return;
            }

            _hold?.Set(action, DateTimeOffset.UtcNow);
            if (action is not null)
            {
                Emitted?.Invoke(action.Value, info);
            }
        }
    }

    private static bool IsDirection(NavAction action) =>
        action is NavAction.Up or NavAction.Down or NavAction.Left or NavAction.Right;
}
