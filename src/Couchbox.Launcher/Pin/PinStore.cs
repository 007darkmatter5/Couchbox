using System.Security.Cryptography;
using System.Text.Json;

namespace Couchbox.Launcher.Pin;

/// <summary>Where the parental PIN lives: the data partition, so it survives updates and rollbacks.</summary>
public sealed class PinPaths
{
    public string Directory { get; init; } = "/var/lib/couchbox/pin";

    public string PinFile => Path.Combine(Directory, "pin.json");

    public static PinPaths Default => new();
}

/// <summary>What is stored. The PIN itself is never kept, only a salted hash of it.</summary>
public sealed record PinRecord(int Version, int Iterations, string Salt, string Hash, int Failed, string? LockedUntil, int Lockouts);

public enum PinState
{
    /// <summary>No PIN has been chosen yet.</summary>
    NotSet,

    /// <summary>A PIN exists and can be tried.</summary>
    Ready,

    /// <summary>Too many wrong tries; see <see cref="PinStatus.Remaining"/>.</summary>
    Locked,

    /// <summary>The stored PIN could not be read. Treated as locked, never as "no PIN".</summary>
    Unreadable,
}

public sealed record PinStatus(PinState State, TimeSpan Remaining);

public enum PinResult
{
    Correct,
    Wrong,
    Locked,
    Unreadable,
}

/// <summary>
/// One 4-digit PIN, stored as a salted slow hash with the wrong-try count and lock time, so a restart
/// does not give anyone more tries. A broken file means locked, never "no PIN". Nothing here logs or
/// returns the PIN.
/// </summary>
public sealed class PinStore
{
    public const int Length = 4;
    public const int MaxTries = 5;
    public const int Iterations = 120_000;
    private static readonly TimeSpan FirstLockout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxLockout = TimeSpan.FromMinutes(60);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly PinPaths _paths;
    private readonly TimeProvider _time;
    private readonly object _lock = new();
    private bool _warned;

    public PinStore(PinPaths paths, TimeProvider? time = null)
    {
        _paths = paths;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised after the PIN is chosen or changed. Web sign-ins end on it. May come from any thread.</summary>
    public event Action? PinChanged;

    public static bool IsValidPin(string? pin) => pin is { Length: Length } && pin.All(c => c is >= '0' and <= '9');

    public PinStatus Status()
    {
        lock (_lock)
        {
            var (record, ok) = Load();
            if (!ok)
            {
                return new PinStatus(PinState.Unreadable, TimeSpan.Zero);
            }

            if (record is null)
            {
                return new PinStatus(PinState.NotSet, TimeSpan.Zero);
            }

            var left = Remaining(record);
            return left > TimeSpan.Zero ? new PinStatus(PinState.Locked, left) : new PinStatus(PinState.Ready, TimeSpan.Zero);
        }
    }

    /// <summary>Choose the first PIN. False if one exists, the file is unreadable, or the PIN is not 4 digits.</summary>
    public bool Create(string pin)
    {
        lock (_lock)
        {
            var (record, ok) = Load();
            if (!ok || record is not null || !IsValidPin(pin))
            {
                return false;
            }

            var saved = Save(NewRecord(pin));
            if (saved)
            {
                RaisePinChanged();
            }

            return saved;
        }
    }

    private void RaisePinChanged()
    {
        try
        {
            PinChanged?.Invoke();
        }
        catch (Exception)
        {
            // A broken subscriber must never undo a PIN change.
        }
    }

    /// <summary>Try a PIN. Counts wrong tries and applies the lockout; a correct one clears them.</summary>
    public PinResult Verify(string pin)
    {
        lock (_lock)
        {
            var (record, ok) = Load();
            if (!ok || record is null)
            {
                // No PIN at all is not a way in: callers check Status first.
                return PinResult.Unreadable;
            }

            if (Remaining(record) > TimeSpan.Zero)
            {
                return PinResult.Locked;
            }

            if (Matches(record, pin))
            {
                if (record.Failed != 0 || record.LockedUntil is not null || record.Lockouts != 0)
                {
                    Save(record with { Failed = 0, LockedUntil = null, Lockouts = 0 });
                }

                return PinResult.Correct;
            }

            var failed = record.Failed + 1;
            if (failed >= MaxTries)
            {
                var lockouts = record.Lockouts + 1;
                var length = TimeSpan.FromTicks(Math.Min(MaxLockout.Ticks, FirstLockout.Ticks << Math.Min(lockouts - 1, 20)));
                var until = _time.GetUtcNow().UtcDateTime + length;
                Save(record with { Failed = 0, Lockouts = lockouts, LockedUntil = until.ToString("O") });
                return PinResult.Locked;
            }

            Save(record with { Failed = failed });
            return PinResult.Wrong;
        }
    }

    /// <summary>Replace the PIN after the current one checks out. Keeps nothing of the old one.</summary>
    public PinResult Change(string current, string next)
    {
        lock (_lock)
        {
            var result = Verify(current);
            if (result != PinResult.Correct)
            {
                return result;
            }

            if (IsValidPin(next) && Save(NewRecord(next)))
            {
                RaisePinChanged();
                return PinResult.Correct;
            }

            return PinResult.Unreadable;
        }
    }

    private TimeSpan Remaining(PinRecord record)
    {
        if (record.LockedUntil is null)
        {
            return TimeSpan.Zero;
        }

        if (!DateTime.TryParse(record.LockedUntil, null, System.Globalization.DateTimeStyles.RoundtripKind, out var until))
        {
            // An unparseable time must not open the lock.
            return MaxLockout;
        }

        var left = until.ToUniversalTime() - _time.GetUtcNow().UtcDateTime;
        // A clock set far back must not lock for longer than the longest lockout.
        return left > MaxLockout ? MaxLockout : left;
    }

    private static PinRecord NewRecord(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return new PinRecord(1, Iterations, Convert.ToBase64String(salt), Convert.ToBase64String(Derive(pin, salt, Iterations)), 0, null, 0);
    }

    private static byte[] Derive(string pin, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(pin, salt, iterations, HashAlgorithmName.SHA256, 32);

    private static bool Matches(PinRecord record, string pin)
    {
        var salt = Convert.FromBase64String(record.Salt);
        var expected = Convert.FromBase64String(record.Hash);
        return CryptographicOperations.FixedTimeEquals(Derive(pin ?? "", salt, record.Iterations), expected);
    }

    /// <summary>(record, true): read fine, record null if there is no file. (null, false): could not be read.</summary>
    private (PinRecord? Record, bool Ok) Load()
    {
        string text;
        try
        {
            if (!File.Exists(_paths.PinFile))
            {
                return (null, true);
            }

            text = File.ReadAllText(_paths.PinFile);
        }
        catch (Exception)
        {
            return Unreadable();
        }

        try
        {
            var record = JsonSerializer.Deserialize<PinRecord>(text, Json);
            if (record is null || record.Version != 1 || record.Iterations < 100_000 || record.Iterations > 10_000_000
                || string.IsNullOrEmpty(record.Salt) || string.IsNullOrEmpty(record.Hash)
                || Convert.FromBase64String(record.Salt).Length < 8 || Convert.FromBase64String(record.Hash).Length != 32
                || record.Failed < 0 || record.Lockouts < 0)
            {
                return Unreadable();
            }

            return (record, true);
        }
        catch (Exception)
        {
            return Unreadable();
        }
    }

    private (PinRecord?, bool) Unreadable()
    {
        if (!_warned)
        {
            _warned = true;
            Console.WriteLine("couchbox-launcher: pin file unreadable");
        }

        return (null, false);
    }

    private bool Save(PinRecord record)
    {
        try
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

            var temp = _paths.PinFile + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temp, options))
            {
                JsonSerializer.Serialize(stream, record, Json);
                stream.Flush(true);
            }

            File.Move(temp, _paths.PinFile, overwrite: true);
            SyncDirectory();
            return true;
        }
        catch (Exception)
        {
            if (!_warned)
            {
                _warned = true;
                Console.WriteLine("couchbox-launcher: could not save the pin");
            }

            return false;
        }
    }

    private void SyncDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            using var dir = File.OpenHandle(_paths.Directory);
            RandomAccess.FlushToDisk(dir);
        }
        catch (Exception)
        {
            // Best effort; the file itself was already flushed.
        }
    }
}
