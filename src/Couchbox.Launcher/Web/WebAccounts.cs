using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Web;

/// <summary>One stored account. The password is never kept, only a salted slow hash of it.</summary>
public sealed record AccountRecord(
    string Username,
    string Salt,
    string Hash,
    int Iterations,
    string Created,
    int Failed,
    string? LockedUntil,
    int Lockouts);

/// <summary>The file on disk.</summary>
public sealed record AccountsFile(int Version, List<AccountRecord> Accounts);

public enum AccountsState
{
    /// <summary>No file, or a file with no accounts: the first web visit uses the PIN and the TV code.</summary>
    None,

    /// <summary>At least one account that can sign in.</summary>
    Ready,

    /// <summary>The file exists but cannot be read. Accounts exist, none can sign in, and the PIN sign-in stays closed.</summary>
    Unreadable,
}

public enum AccountCreateOutcome
{
    Ok,
    BadUsername,
    BadPassword,
    Duplicate,
    TooMany,

    /// <summary>The accounts file cannot be read, so nothing is added.</summary>
    Unreadable,

    /// <summary>Only the first account was allowed, and one exists now.</summary>
    AccountsExist,
    SaveFailed,
}

public sealed record AccountCreateResult(AccountCreateOutcome Outcome, string? Message = null, string? Username = null)
{
    public bool Ok => Outcome == AccountCreateOutcome.Ok;
}

public enum AccountVerifyOutcome
{
    Ok,

    /// <summary>Wrong name or password, or no such account: always the same answer.</summary>
    Wrong,

    /// <summary>Too many tries for this name, or for the whole box: see Wait. Same for known and unknown names.</summary>
    Locked,
}

public sealed record AccountVerifyResult(AccountVerifyOutcome Outcome, string? Username = null, TimeSpan Wait = default);

/// <summary>
/// The web accounts: usernames with salted PBKDF2 password hashes in one small file on the data partition.
/// Like <see cref="Pin.PinStore"/>, a file that exists but cannot be read means "accounts exist, none can sign in",
/// never "no accounts". Nothing here logs or returns a password.
/// </summary>
public sealed class WebAccounts
{
    public const int MaxAccounts = 8;
    public const int MaxUsername = 32;
    public const int MinPassword = 8;
    public const int MaxPassword = 128;
    public const int DefaultIterations = 600_000;
    public const int MaxTries = 5;

    /// <summary>This many wrong password sign-ins (any names) ...</summary>
    public const int GlobalMaxWrong = 20;

    public static readonly TimeSpan GlobalWindow = TimeSpan.FromMinutes(15);

    /// <summary>... and every password sign-in is refused for this long. Memory only.</summary>
    public static readonly TimeSpan GlobalLockout = TimeSpan.FromMinutes(15);

    public const string WrongMessage = "That username or password didn't work.";

    private static readonly TimeSpan FirstLockout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaxLockout = TimeSpan.FromMinutes(60);
    private const int MaxUnknownTracked = 2000;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private sealed class Tries
    {
        public int Failed;
        public int Lockouts;
        public DateTimeOffset LockedUntil;
    }

    private readonly WebSettingsPaths _paths;
    private readonly TimeProvider _time;
    private readonly int _iterations;
    private readonly object _lock = new();
    private readonly Dictionary<string, Tries> _unknown = [];
    private readonly List<DateTimeOffset> _globalWrong = [];
    private DateTimeOffset _globalLockedUntil;
    private bool _warned;

    public WebAccounts(WebSettingsPaths paths, TimeProvider? time = null, int iterations = DefaultIterations)
    {
        _paths = paths;
        _time = time ?? TimeProvider.System;
        _iterations = iterations;
    }

    /// <summary>Raised after an account was added or removed, a password changed or the file was set aside. Any thread.</summary>
    public event Action? Changed;

    /// <summary>Raised when an account's sign-ins must end (removed, password changed): its username, or null for everyone.</summary>
    public event Action<string?>? AccountEnded;

    // ---- rules -------------------------------------------------------------------------------

    /// <summary>A plain-words problem with the username, or null if it is fine.</summary>
    public static string? CheckUsername(string? username)
    {
        if (string.IsNullOrEmpty(username))
        {
            return "Type a username.";
        }

        if (username.Length > MaxUsername)
        {
            return $"The username can have at most {MaxUsername} characters.";
        }

        return username.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '.' or '_' or '-')
            ? null
            : "Use only letters, numbers, dots, dashes and underscores in the username.";
    }

    /// <summary>A plain-words problem with the password, or null if it is fine. Nothing is trimmed.</summary>
    public static string? CheckPassword(string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPassword)
        {
            return $"The password needs at least {MinPassword} characters.";
        }

        return password.Length > MaxPassword ? $"The password can have at most {MaxPassword} characters." : null;
    }

    // ---- reading -----------------------------------------------------------------------------

    public AccountsState State()
    {
        lock (_lock)
        {
            var (file, ok) = Load();
            if (!ok)
            {
                return AccountsState.Unreadable;
            }

            return file is { Accounts.Count: > 0 } ? AccountsState.Ready : AccountsState.None;
        }
    }

    /// <summary>The usernames as typed, in the order they were made. Empty when there are none or the file is unreadable.</summary>
    public IReadOnlyList<string> List()
    {
        lock (_lock)
        {
            var (file, ok) = Load();
            return ok && file is not null ? file.Accounts.Select(a => a.Username).ToList() : [];
        }
    }

    // ---- changing ----------------------------------------------------------------------------

    /// <param name="onlyFirst">True for the first-visit setup: refused (AccountsExist) unless there are no accounts at all.</param>
    public AccountCreateResult Create(string? username, string? password, bool onlyFirst = false)
    {
        AccountCreateResult result;
        lock (_lock)
        {
            result = CreateCore(username, password, onlyFirst);
        }

        if (result.Ok)
        {
            Console.WriteLine("couchbox-launcher: web account added");
            Raise(ended: false, null);
        }

        return result;
    }

    private AccountCreateResult CreateCore(string? username, string? password, bool onlyFirst)
    {
        var (file, ok) = Load();
        if (!ok)
        {
            return new AccountCreateResult(AccountCreateOutcome.Unreadable, "The web accounts can't be read.");
        }

        var accounts = file?.Accounts ?? [];
        if (onlyFirst && accounts.Count > 0)
        {
            return new AccountCreateResult(AccountCreateOutcome.AccountsExist, "An account already exists. Sign in with it.");
        }

        if (CheckUsername(username) is { } badName)
        {
            return new AccountCreateResult(AccountCreateOutcome.BadUsername, badName);
        }

        if (CheckPassword(password) is { } badPassword)
        {
            return new AccountCreateResult(AccountCreateOutcome.BadPassword, badPassword);
        }

        if (accounts.Any(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase)))
        {
            return new AccountCreateResult(AccountCreateOutcome.Duplicate, "That username is already used.");
        }

        if (accounts.Count >= MaxAccounts)
        {
            return new AccountCreateResult(AccountCreateOutcome.TooMany, $"There can be at most {MaxAccounts} accounts.");
        }

        var record = NewRecord(username!, password!);
        return Save([.. accounts, record])
            ? new AccountCreateResult(AccountCreateOutcome.Ok, Username: username)
            : new AccountCreateResult(AccountCreateOutcome.SaveFailed, "The account could not be saved.");
    }

    /// <summary>Remove an account. False if there is no such account or the file could not be written.</summary>
    public bool Remove(string? username)
    {
        string? removed;
        lock (_lock)
        {
            var (file, ok) = Load();
            var match = ok ? file?.Accounts.FirstOrDefault(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase)) : null;
            if (match is null || !Save(file!.Accounts.Where(a => a != match).ToList()))
            {
                return false;
            }

            removed = match.Username;
        }

        Console.WriteLine("couchbox-launcher: web account removed");
        Raise(true, removed);
        return true;
    }

    /// <summary>Give an account a new password (the TV is behind the parental PIN, so no old password is asked). Also clears its lockout.</summary>
    public AccountCreateResult ChangePassword(string? username, string? password)
    {
        string? changed;
        lock (_lock)
        {
            var (file, ok) = Load();
            if (!ok)
            {
                return new AccountCreateResult(AccountCreateOutcome.Unreadable, "The web accounts can't be read.");
            }

            var match = file?.Accounts.FirstOrDefault(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                return new AccountCreateResult(AccountCreateOutcome.BadUsername, "That account isn't there any more.");
            }

            if (CheckPassword(password) is { } bad)
            {
                return new AccountCreateResult(AccountCreateOutcome.BadPassword, bad);
            }

            var fresh = NewRecord(match.Username, password!) with { Created = match.Created };
            if (!Save(file!.Accounts.Select(a => a == match ? fresh : a).ToList()))
            {
                return new AccountCreateResult(AccountCreateOutcome.SaveFailed, "The password could not be saved.");
            }

            changed = match.Username;
        }

        Console.WriteLine("couchbox-launcher: web account password changed");
        Raise(true, changed);
        return new AccountCreateResult(AccountCreateOutcome.Ok, Username: changed);
    }

    /// <summary>
    /// For a file that cannot be read: set it aside as accounts.json.broken-TIMESTAMP (never deleted), so the box has no
    /// accounts again. False if there is nothing to set aside or it could not be renamed.
    /// </summary>
    public bool StartOver()
    {
        lock (_lock)
        {
            var (_, ok) = Load();
            if (ok || !File.Exists(_paths.AccountsFile))
            {
                return false;
            }

            try
            {
                var stamp = _time.GetUtcNow().UtcDateTime.ToString("yyyyMMddTHHmmssZ", System.Globalization.CultureInfo.InvariantCulture);
                var target = _paths.AccountsFile + ".broken-" + stamp;
                for (var n = 2; File.Exists(target); n++)
                {
                    target = _paths.AccountsFile + ".broken-" + stamp + "-" + n;
                }

                File.Move(_paths.AccountsFile, target);
            }
            catch (Exception)
            {
                return false;
            }
        }

        Console.WriteLine("couchbox-launcher: web accounts file set aside");
        Raise(true, null);
        return true;
    }

    private void Raise(bool ended, string? username)
    {
        try
        {
            if (ended)
            {
                AccountEnded?.Invoke(username);
            }

            Changed?.Invoke();
        }
        catch (Exception)
        {
            // A broken subscriber must never undo a change.
        }
    }

    // ---- signing in --------------------------------------------------------------------------

    /// <summary>
    /// Check a username and password. Counts wrong tries per account (kept in the file) and per unknown name (memory),
    /// does the same slow hash work for unknown names, and refuses everything for a while after many wrong tries anywhere.
    /// </summary>
    public AccountVerifyResult Verify(string? username, string? password)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            if (_globalLockedUntil > now)
            {
                return Locked(_globalLockedUntil - now);
            }

            var (file, ok) = Load();
            var key = Key(username);
            var record = ok ? file?.Accounts.FirstOrDefault(a => string.Equals(a.Username, username, StringComparison.OrdinalIgnoreCase)) : null;
            if (record is null)
            {
                return VerifyUnknown(key, password, now);
            }

            var left = Remaining(record, now);
            if (left > TimeSpan.Zero)
            {
                return Locked(left);
            }

            if (Matches(record, password))
            {
                if (record.Failed != 0 || record.LockedUntil is not null || record.Lockouts != 0)
                {
                    Save(file!.Accounts.Select(a => a == record ? record with { Failed = 0, LockedUntil = null, Lockouts = 0 } : a).ToList());
                }

                return new AccountVerifyResult(AccountVerifyOutcome.Ok, record.Username);
            }

            NoteGlobalWrong(now);
            var failed = record.Failed + 1;
            if (failed >= MaxTries)
            {
                var lockouts = record.Lockouts + 1;
                var until = now.UtcDateTime + LockLength(lockouts);
                Save(file!.Accounts.Select(a => a == record ? record with { Failed = 0, Lockouts = lockouts, LockedUntil = until.ToString("O") } : a).ToList());
                return Wrong();
            }

            Save(file!.Accounts.Select(a => a == record ? record with { Failed = failed } : a).ToList());
            return Wrong();
        }
    }

    private AccountVerifyResult VerifyUnknown(string key, string? password, DateTimeOffset now)
    {
        if (_unknown.TryGetValue(key, out var tries) && tries.LockedUntil > now)
        {
            return Locked(tries.LockedUntil - now);
        }

        // The same slow work as a real account, so the time says nothing.
        DummyHash(password);
        NoteGlobalWrong(now);
        if (_unknown.Count >= MaxUnknownTracked)
        {
            foreach (var old in _unknown.Where(e => e.Value.LockedUntil <= now).Select(e => e.Key).ToList())
            {
                _unknown.Remove(old);
            }

            if (_unknown.Count >= MaxUnknownTracked)
            {
                return Wrong();
            }
        }

        if (!_unknown.TryGetValue(key, out tries))
        {
            _unknown[key] = tries = new Tries();
        }

        if (++tries.Failed >= MaxTries)
        {
            tries.Failed = 0;
            tries.Lockouts++;
            tries.LockedUntil = now + LockLength(tries.Lockouts);
        }

        return Wrong();
    }

    private static AccountVerifyResult Wrong() => new(AccountVerifyOutcome.Wrong);

    private static AccountVerifyResult Locked(TimeSpan wait) => new(AccountVerifyOutcome.Locked, Wait: wait);

    private void NoteGlobalWrong(DateTimeOffset now)
    {
        _globalWrong.RemoveAll(t => now - t >= GlobalWindow);
        _globalWrong.Add(now);
        if (_globalWrong.Count >= GlobalMaxWrong)
        {
            _globalWrong.Clear();
            _globalLockedUntil = now + GlobalLockout;
        }
    }

    private static TimeSpan LockLength(int lockouts) =>
        TimeSpan.FromTicks(Math.Min(MaxLockout.Ticks, FirstLockout.Ticks << Math.Min(Math.Max(lockouts - 1, 0), 20)));

    private static string Key(string? username)
    {
        var name = (username ?? string.Empty).ToLowerInvariant();
        return name.Length > 64 ? name[..64] : name;
    }

    private static TimeSpan Remaining(AccountRecord record, DateTimeOffset now)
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

        var left = until.ToUniversalTime() - now.UtcDateTime;
        // A clock set far back must not lock for longer than the longest lockout.
        return left > MaxLockout ? MaxLockout : left;
    }

    // ---- hashing -----------------------------------------------------------------------------

    private AccountRecord NewRecord(string username, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return new AccountRecord(
            username,
            Convert.ToBase64String(salt),
            Convert.ToBase64String(Derive(password, salt, _iterations)),
            _iterations,
            _time.GetUtcNow().UtcDateTime.ToString("O"),
            0,
            null,
            0);
    }

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static bool Matches(AccountRecord record, string? password)
    {
        var salt = Convert.FromBase64String(record.Salt);
        var expected = Convert.FromBase64String(record.Hash);
        return CryptographicOperations.FixedTimeEquals(Derive(password ?? string.Empty, salt, record.Iterations), expected);
    }

    private void DummyHash(string? password) =>
        _ = Derive(password ?? string.Empty, new byte[16], _iterations);

    // ---- the file ----------------------------------------------------------------------------

    /// <summary>(file, true): read fine, file null if there is none. (null, false): exists but could not be read.</summary>
    private (AccountsFile? File, bool Ok) Load()
    {
        string text;
        try
        {
            if (!File.Exists(_paths.AccountsFile))
            {
                return (null, true);
            }

            text = File.ReadAllText(_paths.AccountsFile);
        }
        catch (Exception)
        {
            return Unreadable();
        }

        try
        {
            var file = JsonSerializer.Deserialize<AccountsFile>(text, Json);
            if (file is null || file.Version != 1 || file.Accounts is null || file.Accounts.Count > MaxAccounts)
            {
                return Unreadable();
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in file.Accounts)
            {
                if (a is null || CheckUsername(a.Username) is not null || !names.Add(a.Username)
                    || a.Iterations < 100_000 || a.Iterations > 10_000_000
                    || string.IsNullOrEmpty(a.Salt) || string.IsNullOrEmpty(a.Hash)
                    || Convert.FromBase64String(a.Salt).Length < 8 || Convert.FromBase64String(a.Hash).Length != 32
                    || a.Failed < 0 || a.Lockouts < 0)
                {
                    return Unreadable();
                }
            }

            return (file, true);
        }
        catch (Exception)
        {
            return Unreadable();
        }
    }

    private (AccountsFile?, bool) Unreadable()
    {
        if (!_warned)
        {
            _warned = true;
            Console.WriteLine("couchbox-launcher: web accounts file unreadable");
        }

        return (null, false);
    }

    private bool Save(List<AccountRecord> accounts)
    {
        try
        {
            if (!Directory.Exists(_paths.Directory))
            {
                if (OperatingSystem.IsWindows())
                {
                    Directory.CreateDirectory(_paths.Directory);
                }
                else
                {
                    Directory.CreateDirectory(
                        _paths.Directory,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }
            }

            var temp = _paths.AccountsFile + ".tmp";
            var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temp, options))
            {
                if (!OperatingSystem.IsWindows())
                {
                    // An older temp file keeps its mode when it is reused: set it before anything is written.
                    File.SetUnixFileMode(stream.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                JsonSerializer.Serialize(stream, new AccountsFile(1, accounts), Json);
                stream.Flush(true);
            }

            File.Move(temp, _paths.AccountsFile, overwrite: true);
            SyncDirectory();
            return true;
        }
        catch (Exception)
        {
            if (!_warned)
            {
                _warned = true;
                Console.WriteLine("couchbox-launcher: could not save the web accounts");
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
