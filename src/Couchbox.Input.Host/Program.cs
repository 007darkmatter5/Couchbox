using System.Net.Http.Json;
using System.Text.Json;
using Couchbox.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<InputWorker>();
var host = builder.Build();
Console.WriteLine("couchbox-input: starting");
await host.RunAsync();

internal sealed class InputWorker : BackgroundService
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly object _gate = new();
    private string? _lastAction;
    private DateTimeOffset _lastHome;
    private DateTimeOffset _lastActionAt;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var configDir = "/etc/couchbox/input";
        var sources = new List<IInputSource>();
        foreach (var (id, enabled) in SourceConfig.Load(Path.Combine(configDir, "sources.toml")))
        {
            var source = InputSourceFactory.Create(id, configDir);
            if (!enabled)
            {
                sources.Add(source);
                Console.WriteLine($"couchbox-input: {id} off ({source.UnavailableReason ?? "disabled"})");
                continue;
            }

            if (source.UnavailableReason is not null)
            {
                Console.WriteLine($"couchbox-input: {id} not available: {source.UnavailableReason}");
                sources.Add(source);
                continue;
            }

            source.Emitted += (action, info) => OnAction(action, info);
            await source.StartAsync(stoppingToken);
            sources.Add(source);
            Console.WriteLine($"couchbox-input: {id} on");
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                WriteState(sources);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            foreach (var source in sources)
            {
                await source.StopAsync();
            }
        }
    }

    private void OnAction(NavAction action, SourceInfo info)
    {
        lock (_gate)
        {
            _lastAction = action.ToString();
            _lastActionAt = DateTimeOffset.UtcNow;
        }

        // The page handler only runs when Chromium itself has the key.
        // A VNC or USB keyboard is often seen here and not by the page, so
        // both the keyboard and the pad are delivered. The launcher drops
        // the second copy when the page saw the same press.
        var playing = ForegroundIsRetroArch();
        if (!playing && info.SourceId is "gamepad" or "keyboard-mouse")
        {
            Console.WriteLine($"couchbox-input: {info.SourceId} {action} from {info.DeviceName}");
            _ = PostActionAsync(info.SourceId, action);
        }

        if (action != NavAction.Home)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - _lastHome < TimeSpan.FromMilliseconds(400))
        {
            return;
        }

        _lastHome = now;
        Console.WriteLine($"couchbox-input: home from {info.SourceId} {info.DeviceName}");
        _ = Task.Run(async () =>
        {
            try
            {
                await _http.PostAsync("http://127.0.0.1:8080/api/home", JsonContent.Create(new { source = info.SourceId }));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"couchbox-input: home request failed: {ex.Message}");
            }
        });
    }

    private static bool ForegroundIsRetroArch()
    {
        try
        {
            return File.Exists("/run/couchbox/foreground")
                && File.ReadAllText("/run/couchbox/foreground").Trim().Equals("retroarch", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            return false;
        }
    }

    private async Task PostActionAsync(string source, NavAction action)
    {
        try
        {
            await _http.PostAsJsonAsync(
                "http://127.0.0.1:8080/api/input/action",
                new { action = action.ToString(), source });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"couchbox-input: action {action} failed: {ex.Message}");
        }
    }

    private void WriteState(IReadOnlyList<IInputSource> sources)
    {
        string? last;
        DateTimeOffset at;
        lock (_gate)
        {
            last = _lastAction;
            at = _lastActionAt;
        }

        var payload = new
        {
            sources = sources.Select(source => new
            {
                id = source.Id,
                name = source.DisplayName,
                available = source.UnavailableReason is null,
                reason = source.UnavailableReason,
                devices = source.Devices.Select(device => new
                {
                    path = device.Path,
                    name = device.Name,
                    kind = device.Kind,
                    connected = device.Connected,
                }),
            }),
            lastAction = last,
            lastActionAt = at == default ? null : at.ToString("o"),
        };

        try
        {
            Directory.CreateDirectory("/run/couchbox");
            var path = "/run/couchbox/inputs.json";
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(payload, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"couchbox-input: could not write device list: {ex.Message}");
        }
    }
}
