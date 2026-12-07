using System.Text.Json;
using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Remote;

/// <summary>Where Diagnostic mode talks to the root helper. Tests point these at a temp directory.</summary>
public sealed record RemotePaths
{
    /// <summary>Couch-writable. The launcher drops its request here.</summary>
    public string RunDir { get; init; } = "/run/couchbox";

    /// <summary>Root-owned, world-readable. The helper writes status.json here.</summary>
    public string StatusDir { get; init; } = "/run/couchbox-remote";

    public string RequestFile => Path.Combine(RunDir, "remote-request");

    public string StatusFile => Path.Combine(StatusDir, "status.json");

    public static RemotePaths Default { get; } = new();
}

/// <summary>What the root helper last said: on or off, when it ends (Unix seconds) and the box's LAN address.</summary>
public sealed record RemoteStatus(bool On, long Until, string Ip)
{
    public static RemoteStatus Off { get; } = new(false, 0, "");

    /// <summary>On, and with time left. A status whose end is in the past counts as off.</summary>
    public bool IsActive(DateTimeOffset now) => On && Until > now.ToUnixTimeSeconds();

    public TimeSpan TimeLeft(DateTimeOffset now) => IsActive(now) ? TimeSpan.FromSeconds(Until - now.ToUnixTimeSeconds()) : TimeSpan.Zero;
}

/// <summary>
/// The launcher's side of Diagnostic mode. It reads status.json and drops a request file; it never starts
/// anything itself. A systemd path unit hands the request to the root helper, which accepts only
/// "on 2", "on 12", "on 24" and "off".
/// </summary>
public sealed class RemoteMode
{
    public static readonly int[] Hours = [2, 12, 24];

    /// <summary>The one-sentence explanation shown on the TV page and on the web settings page.</summary>
    public const string Explanation = "Lets the Couchbox team connect to this box over your home network to look at problems and fix them. Turns itself off when the time runs out.";

    private readonly RemotePaths _paths;
    private readonly Func<DateTimeOffset> _clock;

    public RemoteMode(RemotePaths paths, Func<DateTimeOffset>? clock = null)
    {
        _paths = paths;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    private readonly object _seenLock = new();
    private RemoteStatus? _seen;

    /// <summary>Raised when a request is written and whenever a read sees a status different from the last one seen.
    /// May come from any thread; handlers must marshal themselves.</summary>
    public event Action? StatusChanged;

    public DateTimeOffset Now => _clock();

    private void RaiseStatusChanged()
    {
        Action? handlers = StatusChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var h in handlers.GetInvocationList())
        {
            try
            {
                ((Action)h)();
            }
            catch (Exception)
            {
                // A broken subscriber must never break reading or requesting.
            }
        }
    }

    /// <summary>The text written to the request file, or null if the hours are not one of 2, 12, 24.</summary>
    public static string? RequestText(int? hours) => hours switch
    {
        null => "off\n",
        2 or 12 or 24 => $"on {hours}\n",
        _ => null,
    };

    /// <summary>Missing, unreadable or garbage status means off.</summary>
    public RemoteStatus ReadStatus()
    {
        var status = ReadStatusCore();
        bool changed;
        lock (_seenLock)
        {
            changed = _seen is not null && _seen != status;
            _seen = status;
        }

        if (changed)
        {
            RaiseStatusChanged();
        }

        return status;
    }

    private RemoteStatus ReadStatusCore()
    {
        try
        {
            var info = new FileInfo(_paths.StatusFile);
            if (!info.Exists || info.Length > 4096)
            {
                return RemoteStatus.Off;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(_paths.StatusFile));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return RemoteStatus.Off;
            }

            var on = root.TryGetProperty("on", out var o) && o.ValueKind == JsonValueKind.True;
            long until = root.TryGetProperty("until", out var u) && u.ValueKind == JsonValueKind.Number && u.TryGetInt64(out var l) ? l : 0;
            var ip = root.TryGetProperty("ip", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "";
            return new RemoteStatus(on, until, ip.Length <= 64 ? ip : "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return RemoteStatus.Off;
        }
    }

    /// <summary>Ask for Diagnostic mode for 2, 12 or 24 hours, or (null) off. False if it could not be written.</summary>
    public bool Request(int? hours)
    {
        var text = RequestText(hours);
        if (text is null)
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(_paths.RunDir);
            // Written beside the request and renamed, so the helper never sees half a file.
            var temp = Path.Combine(_paths.RunDir, ".remote-request.tmp");
            File.WriteAllText(temp, text);
            File.Move(temp, _paths.RequestFile, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        RaiseStatusChanged();
        return true;
    }

    /// <summary>"11 h 52 min", "35 min" or "less than 1 min". Time left, never a clock time.</summary>
    public static string FormatLeft(TimeSpan left)
    {
        if (left < TimeSpan.FromSeconds(60))
        {
            return "less than 1 min";
        }

        var minutes = (int)left.TotalMinutes;
        return minutes >= 60 ? $"{minutes / 60} h {minutes % 60} min" : $"{minutes} min";
    }

    public static string BannerText(TimeSpan left) => $"Diagnostic mode is on - remote help ends in {FormatLeft(left)}";
}

/// <summary>The Diagnostic mode page: three buttons while off, one while on, and a wait for the helper to answer.</summary>
public sealed class RemotePageModel : INavPage
{
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(15);

    private readonly RemoteMode _remote;
    private bool? _target;
    private DateTimeOffset _since;

    public RemotePageModel(RemoteMode remote)
    {
        _remote = remote;
        Status = remote.ReadStatus();
    }

    public RemoteStatus Status { get; private set; }

    public int Focus { get; private set; }

    public string? Error { get; private set; }

    public event Action? Changed;

    public bool IsOn => Status.IsActive(_remote.Now);

    /// <summary>True while a request is waiting for the helper: polls fast.</summary>
    public bool Waiting => _target is not null;

    public string? WaitingText => _target switch { true => "Turning on...", false => "Turning off...", _ => null };

    public IReadOnlyList<string> Buttons => IsOn
        ? ["Turn off now"]
        : [.. RemoteMode.Hours.Select(h => $"Turn on for {h} hours")];

    /// <summary>12 hours is the first thing the cursor lands on while off.</summary>
    public int DefaultFocus => IsOn ? 0 : 1;

    public string TimeLeftLine => "Time left: " + RemoteMode.FormatLeft(Status.TimeLeft(_remote.Now));

    public string AddressLine => string.IsNullOrEmpty(Status.Ip) ? "Not connected to a network" : "This box's address: " + Status.Ip;

    public void Start() => Focus = DefaultFocus;

    public bool Handle(NavCommand command)
    {
        var count = Buttons.Count;
        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                Focus = Math.Max(0, Focus - 1);
                break;
            case NavCommand.Right:
            case NavCommand.Down:
                Focus = Math.Min(count - 1, Focus + 1);
                break;
            case NavCommand.Select:
                Press(Focus);
                break;
            default:
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    public void Press(int index)
    {
        if (Waiting || index < 0 || index >= Buttons.Count)
        {
            return;
        }

        Focus = index;
        var turnOn = !IsOn;
        if (!_remote.Request(turnOn ? RemoteMode.Hours[index] : null))
        {
            Error = "Could not send the request. Try again.";
            Changed?.Invoke();
            return;
        }

        Error = null;
        _target = turnOn;
        _since = _remote.Now;
        Changed?.Invoke();
    }

    /// <summary>Read status.json again; settles a pending request or gives up on it after 15 seconds.</summary>
    public void Refresh()
    {
        Status = _remote.ReadStatus();
        if (_target is { } target)
        {
            if (IsOn == target)
            {
                _target = null;
                Focus = DefaultFocus;
            }
            else if (_remote.Now - _since > GiveUpAfter)
            {
                _target = null;
                Error = target ? "Diagnostic mode did not turn on. Try again." : "Diagnostic mode did not turn off. Try again.";
            }
        }

        Focus = Math.Clamp(Focus, 0, Buttons.Count - 1);
        Changed?.Invoke();
    }
}
