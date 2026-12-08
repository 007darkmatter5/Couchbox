using System.Text.Json;

namespace Couchbox.Launcher.Apps;

/// <summary>The household's own ScreenScraper login. The developer pair is required, the user pair is optional.</summary>
public sealed record ScreenScraperLogin(string DevId, string DevPassword, string? User = null, string? UserPassword = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasUser => !string.IsNullOrEmpty(User) && !string.IsNullOrEmpty(UserPassword);

    /// <summary>Never prints a value: this ends up in logs and test output.</summary>
    public override string ToString() => $"ScreenScraperLogin(user login: {(HasUser ? "yes" : "no")})";
}

/// <summary>
/// /var/lib/couchbox/screenscraper/login.json, readable only by the launcher user (directory 0700, file 0600).
/// Written whole to a temp file, then renamed. Nothing here logs a value.
/// </summary>
public sealed class ScreenScraperLoginStore
{
    public const string DefaultPath = "/var/lib/couchbox/screenscraper/login.json";

    private readonly string _path;
    private readonly object _lock = new();

    public ScreenScraperLoginStore(string? path = null)
    {
        _path = path ?? DefaultPath;
    }

    public string FilePath => _path;

    public bool HasLogin => Load() is not null;

    /// <summary>When the login was last saved (UTC), or null if there is none. Art misses are retried after this.</summary>
    public DateTimeOffset? SavedAt
    {
        get
        {
            try
            {
                return File.Exists(_path) ? new DateTimeOffset(File.GetLastWriteTimeUtc(_path), TimeSpan.Zero) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>The saved login, or null if there is none or the file is unusable.</summary>
    public ScreenScraperLogin? Load()
    {
        lock (_lock)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return null;
                }

                var login = JsonSerializer.Deserialize<ScreenScraperLogin>(File.ReadAllText(_path));
                return login is not null && !string.IsNullOrWhiteSpace(login.DevId) && !string.IsNullOrWhiteSpace(login.DevPassword)
                    ? login
                    : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>False if the pair is incomplete (developer pair missing, or only one of the user pair) or the file can't be written.</summary>
    public bool Save(string devId, string devPassword, string? user = null, string? userPassword = null)
    {
        devId = devId?.Trim() ?? "";
        user = string.IsNullOrWhiteSpace(user) ? null : user.Trim();
        userPassword = string.IsNullOrEmpty(userPassword) ? null : userPassword;
        if (devId.Length == 0 || string.IsNullOrEmpty(devPassword) || (user is null) != (userPassword is null))
        {
            return false;
        }

        lock (_lock)
        {
            var temp = "";
            try
            {
                var dir = Path.GetDirectoryName(_path)!;
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }

                temp = Path.Combine(dir, ".login-" + Guid.NewGuid().ToString("N") + ".tmp");
                var json = JsonSerializer.SerializeToUtf8Bytes(new ScreenScraperLogin(devId, devPassword, user, userPassword));
                using (var stream = new FileStream(temp, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                }))
                {
                    stream.Write(json);
                    stream.Flush(true);
                }

                File.Move(temp, _path, overwrite: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                TryDelete(temp);
                return false;
            }
        }
    }

    public void Remove()
    {
        lock (_lock)
        {
            TryDelete(_path);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (path.Length > 0)
            {
                File.Delete(path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing more to do.
        }
    }
}
