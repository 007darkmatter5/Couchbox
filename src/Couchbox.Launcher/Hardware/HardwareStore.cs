using System.Text.Json;

namespace Couchbox.Launcher.Hardware;

/// <summary>
/// hardware.json in the box's state folder: the last detection, as a small JSON file the pages read. Strict and never throws: a
/// missing, big or odd file means "no result yet". Written through a temp file and a rename.
/// </summary>
public sealed class HardwareStore(HardwarePaths paths)
{
    public const int MaxBytes = 64 * 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public HardwareProfile? Load()
    {
        try
        {
            var info = new FileInfo(paths.File);
            if (!info.Exists || info.Length > MaxBytes)
            {
                return null;
            }

            var profile = JsonSerializer.Deserialize<HardwareProfile>(File.ReadAllBytes(paths.File), Json);
            return profile is { Version: HardwareProfile.CurrentVersion, Cpu: not null, Gpu: not null, Fingerprint.Length: > 0 } ? profile : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public bool Save(HardwareProfile profile)
    {
        var temp = paths.File + ".tmp";
        try
        {
            Directory.CreateDirectory(paths.StateDir);
            File.WriteAllText(temp, JsonSerializer.Serialize(profile, Json) + "\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }

            File.Move(temp, paths.File, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// Owns the detection: the saved result, the check at boot (the quick fingerprint; a full detection only when it changed or
/// there is no result) and "Check this box again". Runs in the background and never throws; one detection at a time.
/// </summary>
public sealed class HardwareService(HardwareStore store, IHardwareSource source, TimeProvider? time = null, Action<string>? log = null)
{
    private readonly HardwareDetector _detector = new(source, time);
    private readonly Lock _lock = new();
    private HardwareProfile? _current;
    private bool _loaded;
    private Task _running = Task.CompletedTask;

    public event Action? Changed;

    /// <summary>The saved result, or null while there is none.</summary>
    public HardwareProfile? Current
    {
        get
        {
            lock (_lock)
            {
                if (!_loaded)
                {
                    _current = store.Load();
                    _loaded = true;
                }

                return _current;
            }
        }
    }

    public bool Running { get; private set; }

    /// <summary>What the detection is doing now, in plain words (null when idle).</summary>
    public string? Stage { get; private set; }

    /// <summary>True when the last detection ran but could not be saved.</summary>
    public bool SaveFailed { get; private set; }

    public Task Pending => _running;

    /// <summary>
    /// The boot check: compares the quick fingerprint with the saved one and runs the full detection only when it differs or there is
    /// no result. Returns whether a detection ran. Cheap when nothing changed.
    /// </summary>
    public async Task<bool> CheckAtBootAsync(CancellationToken ct = default)
    {
        string now;
        try
        {
            now = await Task.Run(_detector.QuickFingerprint, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }

        if (Current is { } saved && saved.Fingerprint == now)
        {
            return false;
        }

        await RunAsync(ct);
        return true;
    }

    /// <summary>"Check this box again": runs the detection now (if one is already running, waits for that one).</summary>
    public Task RunAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (Running)
            {
                return _running;
            }

            Running = true;
            Stage = DetectStages.Processor;
            _running = DetectAndSaveAsync(ct);
            return _running;
        }
    }

    private async Task DetectAndSaveAsync(CancellationToken ct)
    {
        Changed?.Invoke();
        try
        {
            var profile = await Task.Run(() => _detector.DetectAsync(s =>
            {
                Stage = s;
                Changed?.Invoke();
            }, ct), ct);
            SaveFailed = !store.Save(profile);
            lock (_lock)
            {
                _current = profile;
                _loaded = true;
            }

            (log ?? Console.Error.WriteLine)($"couchbox-hardware: detection done (board {profile.Board}, {profile.Cpu.Threads} threads, graphics {profile.Gpu.Vulkan}, score {profile.Cpu.Score?.ToString() ?? "none"})");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            (log ?? Console.Error.WriteLine)($"couchbox-hardware: detection failed: {e.GetType().Name}");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            lock (_lock)
            {
                Running = false;
                Stage = null;
            }

            Changed?.Invoke();
        }
    }
}
