using System.Diagnostics;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Diagnostics;
using Microsoft.Extensions.Hosting;

namespace Couchbox.Launcher.Toast;

/// <summary>
/// The soft sound with each card: `aplay -q -D couchbox_out` through the same shared dmix output Plex plays on. The setup is written for
/// this one process only (a private HOME holding an .asoundrc made by the same code that makes Plex's), so nothing system-wide changes and
/// Plex, RetroArch, Dolphin and the rest of the box's sound behave exactly as before. Fire and forget: a busy device (a game that has the
/// sound card to itself) is a quick error and simply means no chime; it never waits for a game or Plex.
/// </summary>
public sealed class AplayChime : IToastChime
{
    public const string DefaultFile = "/usr/share/couchbox/toast-chime.wav";

    private readonly ToastPaths _paths;
    private readonly SoundPaths _sound;
    private readonly string _wav;
    private readonly string _aplay;
    private readonly Action<string> _log;
    private int _busy;

    public AplayChime(ToastPaths paths, SoundPaths sound, string? wav = null, string aplay = "aplay", Action<string>? log = null)
    {
        _paths = paths;
        _sound = sound;
        _wav = wav ?? DefaultFile;
        _aplay = aplay;
        _log = log ?? (_ => { });
    }

    /// <summary>Exit code of the last chime (0 played), or null before the first one. Read by tests and the walkthrough.</summary>
    public int? LastExitCode { get; private set; }

    public void Play()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                Run();
            }
            catch (Exception e)
            {
                _log($"couchbox-toast: chime skipped ({e.GetType().Name})");
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        });
    }

    private void Run()
    {
        if (!File.Exists(_wav))
        {
            _log("couchbox-toast: chime skipped (no sound file)");
            return;
        }

        var rc = PlexFiles.AsoundRc(GameAudio.Device(_sound), _sound);
        if (rc is null)
        {
            _log("couchbox-toast: chime skipped (no sound output)");
            return;
        }

        Directory.CreateDirectory(_paths.ChimeHome);
        var file = Path.Combine(_paths.ChimeHome, ".asoundrc");
        if (!File.Exists(file) || File.ReadAllText(file) != rc)
        {
            File.WriteAllText(file, rc);
        }

        var info = new ProcessStartInfo(_aplay)
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "-q", "-D", "couchbox_out", _wav })
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment["HOME"] = _paths.ChimeHome;
        using var process = Process.Start(info);
        if (process is null)
        {
            return;
        }

        if (!process.WaitForExit(4000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Already gone.
            }

            LastExitCode = -1;
            _log("couchbox-toast: chime timed out");
            return;
        }

        LastExitCode = process.ExitCode;
        _log(process.ExitCode == 0 ? "couchbox-toast: chime played (rc=0)" : $"couchbox-toast: chime skipped, sound device busy or missing (rc={process.ExitCode})");
    }
}

/// <summary>Makes the X presenter only when the first card is about to show, so a box with notifications off never starts it.</summary>
public sealed class LazyToastPresenter : IToastPresenter
{
    private readonly Func<IToastPresenter> _make;
    private IToastPresenter? _inner;

    public LazyToastPresenter(Func<IToastPresenter> make) => _make = make;

    public void Show(ToastCard card) => (_inner ??= _make()).Show(card);

    public void Hide() => _inner?.Hide();
}

/// <summary>
/// Turns notifications on and off: saves the settings, hands them to the service, opens or closes port 8765 and makes the token the
/// first time. Reads the saved settings again at start, so a box that was left on opens its port after a reboot.
/// </summary>
public sealed class ToastController
{
    private readonly ToastSettingsStore _store;
    private readonly ToastTokenStore _tokens;
    private readonly ToastService _service;
    private readonly ToastDoor _door;
    private readonly int _port;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ToastController(ToastSettingsStore store, ToastTokenStore tokens, ToastService service, ToastDoor door, int port = ToastPaths.Port)
    {
        _store = store;
        _tokens = tokens;
        _service = service;
        _door = door;
        _port = port;
    }

    public event Action? Changed;

    public ToastService Service => _service;

    public ToastTokenStore Tokens => _tokens;

    public int Port => _port;

    /// <summary>A plain sentence when the port could not be opened, else null.</summary>
    public string? Error { get; private set; }

    public ToastSettings Settings => _service.Settings;

    public bool IsListening => _door.IsOpen;

    public async Task StartupAsync()
    {
        await ApplyAsync(_store.Load(), save: false);
    }

    /// <summary>Changes the settings, saves them and applies them at once. Null when it worked, else what went wrong.</summary>
    public async Task<string?> UpdateAsync(Func<ToastSettings, ToastSettings> change)
    {
        return await ApplyAsync(change(_service.Settings), save: true);
    }

    public async Task<string?> ApplyAsync(ToastSettings settings, bool save)
    {
        await _gate.WaitAsync();
        try
        {
            settings = settings.Clamped();
            if (save && !_store.Save(settings))
            {
                return "Could not save the setting.";
            }

            _service.Apply(settings);
            if (settings.Enabled)
            {
                if (_tokens.GetOrCreate() is null)
                {
                    Error = "Could not make the access token.";
                    return Error;
                }

                if (!_door.IsOpen)
                {
                    Error = await _door.StartAsync(_port);
                }
            }
            else
            {
                await _door.StopAsync();
                Error = null;
            }

            return Error;
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke();
        }
    }

    public string? Regenerate()
    {
        var token = _tokens.Regenerate();
        Changed?.Invoke();
        return token;
    }

    /// <summary>The "Send test" button: goes through every rule, and says why when nothing showed.</summary>
    public ToastResult SendTest()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return _service.Post(new ToastRequest("Couchbox", "This is a test notification", ToastSource.Other, Key: "test-" + now, Kind: ToastKind.Test));
    }

    public async Task ShutdownAsync() => await _door.StopAsync();
}

/// <summary>Calls <see cref="ToastService.Pump"/> twice a second, and only while notifications are on.</summary>
public sealed class ToastPump : BackgroundService
{
    private readonly ToastService _service;

    public ToastPump(ToastService service) => _service = service;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    // Even when off: it clears anything left behind, and costs nothing otherwise.
                    _service.Pump();
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine($"couchbox-toast: pump failed ({e.GetType().Name})");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
