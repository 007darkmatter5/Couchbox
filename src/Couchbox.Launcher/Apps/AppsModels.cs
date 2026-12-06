using System.Text.Json;
using System.Text.Json.Serialization;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Apps;

/// <summary>Where the Store helper reads and writes. Tests point these at a temp directory.</summary>
public sealed record AppsPaths
{
    public string CatalogFile { get; init; } = "/usr/lib/couchbox/store/catalog.json";

    public string RepoFile { get; init; } = "/usr/lib/couchbox/store/flathub.flatpakrepo";

    /// <summary>The data partition: the free-space rule looks at this one.</summary>
    public string DataDir { get; init; } = "/var/lib/couchbox";

    /// <summary>Everything the helper installs lives here. Survives OS updates.</summary>
    public string AppsDir { get; init; } = "/var/lib/couchbox/apps";

    public string RunDir { get; init; } = "/run/couchbox-apps";

    /// <summary>The user and group that play games and own the saves.</summary>
    public string PlayUser { get; init; } = "couch";

    public string SocketPath => Path.Combine(RunDir, "apps.sock");

    public string LockFile => Path.Combine(RunDir, "job.lock");

    public string StagingDir => Path.Combine(AppsDir, ".staging");

    public string InstalledFile => Path.Combine(AppsDir, "installed.json");

    /// <summary>The Flatpak installation named "couchbox" (see /etc/flatpak/installations.d/couchbox.conf).</summary>
    public string FlatpakDir => Path.Combine(AppsDir, "flatpak");

    public string GamesDir => Path.Combine(AppsDir, "games");

    public string CoresDir => Path.Combine(GamesDir, "cores");

    public string SavesDir => Path.Combine(GamesDir, "saves");

    public static AppsPaths Default { get; } = new();
}

public static class AppsCodes
{
    public const string Ok = "ok";
    public const string Invalid = "invalid";
    public const string Busy = "busy";
    public const string Arch = "arch";
    public const string Space = "space";
    public const string Offline = "offline";
    public const string Failed = "failed";
}

/// <summary>The sentences the helper itself says. The page shows these as they are.</summary>
public static class AppsSentences
{
    public const string NotEnoughRoom = "Not enough room. Games needs about 3 GB free.";
    public const string NoNetwork = "Can't install right now. This needs a network connection.";
    public const string PcsOnly = "Games works on PCs for now.";
    public const string Busy = "Something else is being installed. Try again in a little while.";
    public const string CouldNotInstall = "Couldn't finish installing Games. Nothing on your box changed. Try again.";
    public const string CouldNotRemove = "Couldn't finish removing Games. Try again.";
    public const string Unavailable = "The Store isn't available right now.";
}

/// <summary>The words the progress screen can show.</summary>
public static class AppsPhases
{
    public const string Downloading = "Downloading";
    public const string Checking = "Checking";
    public const string Installing = "Installing";
    public const string SettingUp = "Setting up";
    public const string Removing = "Removing";
}

public static class AppsJobStates
{
    public const string Idle = "idle";
    public const string Running = "running";
    public const string Done = "done";
    public const string Failed = "failed";
}

public static class AppsJobKinds
{
    public const string Install = "install";
    public const string Remove = "remove";
}

/// <summary>What the helper is doing now, or did last. Never holds a path, a URL or a game name.</summary>
public sealed record AppsJobStatus(
    string State,
    string? Job = null,
    string? Id = null,
    string? Phase = null,
    int Percent = 0,
    string? Message = null,
    DateTimeOffset? FinishedAt = null)
{
    public static AppsJobStatus Idle { get; } = new(AppsJobStates.Idle);

    public bool Running => State == AppsJobStates.Running;
}

/// <summary>One request line. Unknown fields are ignored; only "op" and "id" are ever read.</summary>
public sealed record AppsRequest(string Op = "", string? Id = null);

public sealed record AppsResult(bool Ok, string Code, string? Message = null, AppsJobStatus? Status = null)
{
    public static AppsResult Success(AppsJobStatus? status = null) => new(true, AppsCodes.Ok, null, status);

    public static AppsResult Fail(string code, string message) => new(false, code, message);
}

public static class AppsJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}

/// <summary>One installed app, as it is written to installed.json.</summary>
public sealed record InstalledCore(string File, string Sha256);

public sealed record InstalledApp(
    string Id,
    string Version,
    string Kind,
    string Ref,
    string Commit,
    List<InstalledCore> Cores,
    DateTimeOffset InstalledAt);

/// <summary>/var/lib/couchbox/apps/installed.json. Written whole and renamed into place; root writes, anyone reads.</summary>
public static class InstalledStore
{
    private sealed record Doc(int Version, List<InstalledApp> Apps);

    public const UnixFileMode FileMode =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    /// <summary>The installed apps. A missing, empty or damaged file means none.</summary>
    public static List<InstalledApp> Read(AppsPaths paths)
    {
        try
        {
            if (!File.Exists(paths.InstalledFile))
            {
                return [];
            }

            var doc = JsonSerializer.Deserialize<Doc>(File.ReadAllText(paths.InstalledFile), AppsJson.Options);
            return (doc?.Apps ?? []).Where(a => a is not null && !string.IsNullOrEmpty(a.Id)).ToList();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static bool IsInstalled(AppsPaths paths, string id) => Read(paths).Any(a => a.Id == id);

    /// <summary>Temp file, flushed to disk, then renamed over the real one: a power cut leaves the old file or the new one.</summary>
    public static void Write(AppsPaths paths, IReadOnlyList<InstalledApp> apps) =>
        AtomicFile.Write(paths.InstalledFile, JsonSerializer.Serialize(new Doc(1, apps.ToList()), AppsJson.Options), FileMode);
}
