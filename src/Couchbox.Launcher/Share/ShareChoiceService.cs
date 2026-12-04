using System.Security.Cryptography;
using System.Text.Json;

namespace Couchbox.Launcher.Share;

/// <summary>
/// Stores whether this box may share anonymous information. This only keeps the choice; sending
/// is ShareSender, which re-reads it before every send. No file, or an unreadable file: not asked yet (and off).
/// </summary>
public sealed class ShareChoiceService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly ShareChoicePaths _paths;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private ShareChoice? _memory;
    private bool _warned;

    public ShareChoiceService(ShareChoicePaths paths, TimeProvider? time = null)
    {
        _paths = paths;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>True from the first-boot redirect until the person leaves the screen.</summary>
    public volatile bool BootAskActive;

    /// <summary>The stored choice, or null if the person has not been asked yet.</summary>
    public ShareChoice? Read()
    {
        lock (_lock)
        {
            if (_memory is not null)
            {
                return _memory;
            }

            try
            {
                var choice = JsonSerializer.Deserialize<ShareChoice>(File.ReadAllText(_paths.ChoiceFile), Json);
                return choice is null || choice.ChangedAt is null ? null : choice;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    public bool Sharing => Read()?.Sharing == true;

    public bool ShouldAskAtBoot() => Read() is null;

    /// <summary>The boot-time decision for one request: only a page load of "/" while no choice is stored.</summary>
    public bool BeginBootAskIfNeeded(string method, string path, string accept)
    {
        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
            || path != "/"
            || !accept.Contains("text/html", StringComparison.OrdinalIgnoreCase)
            || !ShouldAskAtBoot())
        {
            return false;
        }

        BootAskActive = true;
        return true;
    }

    /// <summary>"No thanks", or turning sharing off. A kept install ID stays in the file.</summary>
    public ShareChoice Decline()
    {
        lock (_lock)
        {
            return Store(false, Read()?.InstallId);
        }
    }

    /// <summary>"Share anonymously". The install ID is created only if there is none yet.</summary>
    public ShareChoice Accept()
    {
        ShareChoice choice;
        lock (_lock)
        {
            choice = Store(true, Read()?.InstallId ?? NewInstallId());
        }

        Accepted?.Invoke();
        return choice;
    }

    /// <summary>Raised after "Share anonymously", so a first check-in can follow soon.</summary>
    public event Action? Accepted;

    private static string NewInstallId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    private ShareChoice Store(bool sharing, string? installId)
    {
        var choice = new ShareChoice(sharing, installId, _time.GetUtcNow().UtcDateTime.ToString("O"));
        try
        {
            Write(choice);
            _memory = null;
        }
        catch (Exception)
        {
            // Keep the answer for this run so the person is never asked in a loop.
            _memory = choice;
            if (!_warned)
            {
                _warned = true;
                Console.WriteLine("couchbox-launcher: could not save the Help improve Couchbox choice; keeping it until restart");
            }
        }

        return choice;
    }

    private void Write(ShareChoice choice)
    {
        if (!System.IO.Directory.Exists(_paths.Directory))
        {
            if (OperatingSystem.IsWindows())
            {
                System.IO.Directory.CreateDirectory(_paths.Directory);
            }
            else
            {
                System.IO.Directory.CreateDirectory(
                    _paths.Directory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        var temp = Path.Combine(_paths.Directory, "choice.json.tmp");
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temp, options))
        {
            JsonSerializer.Serialize(stream, choice, Json);
        }

        File.Move(temp, _paths.ChoiceFile, overwrite: true);
    }
}
