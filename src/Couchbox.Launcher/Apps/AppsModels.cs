using System.Text.Json;
using System.Text.Json.Serialization;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Apps;

/// <summary>Where the Store helper reads and writes. Tests point these at a temp directory.</summary>
public sealed record AppsPaths
{
    /// <summary>
    /// The list that ships in the image: a plain catalog (with its "serial"). It has no signature because it is part
    /// of the read-only image, which is as trusted as the code that reads it.
    /// </summary>
    public string BuiltinCatalogFile { get; init; } = "/usr/lib/couchbox/store/catalog.json";

    /// <summary>TEST-ONLY extra keys dir (store.conf TestKeysDir): is this dir/file root-owned and not group/other-writable? Injectable for tests.</summary>
    public Func<string, bool> IsRootOwnedAndTight { get; init; } = TestKeys.RootOwnedAndTight;

    /// <summary>The public keys a feed may be signed with: one NAME.pub.pem per key, NAME = the key id.</summary>
    public string KeysDir { get; init; } = "/usr/lib/couchbox/store/keys";

    /// <summary>Root-owned, on the data partition: the last accepted feed and the state of the last refresh.</summary>
    public string StoreDir { get; init; } = "/var/lib/couchbox/store";

    public string FeedDir => Path.Combine(StoreDir, "feed");

    public string LastGoodFile => Path.Combine(FeedDir, "last-good.json");

    public string FeedStateFile => Path.Combine(FeedDir, "state.json");

    /// <summary>Optional root-owned override (FeedBase=...), for the test harness.</summary>
    public string StoreConfFile => Path.Combine(StoreDir, "store.conf");

    /// <summary>The "Include beta apps" switch (0.6.66): the file is there when it is on. On the data partition, so it survives reboots and updates.</summary>
    public string BetaFile => Path.Combine(StoreDir, "include-beta");

    /// <summary>Held while a feed refresh runs (the helper and the updater both take it).</summary>
    public string FeedLockFile => Path.Combine(RunDir, "feed.lock");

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

    /// <summary>Held by the root updater (and Install to this PC) for as long as an update runs. A restart must never cut one short.</summary>
    public string UpdateLockFile { get; init; } = Couchbox.Launcher.Updates.UpdatePaths.Default.LockFile;

    /// <summary>Written when "Update now" is pressed, taken by the updater a moment later: also an update about to start.</summary>
    public string UpdateRequestFile { get; init; } = Couchbox.Launcher.Updates.UpdatePaths.Default.RequestFile;

    public string StagingDir => Path.Combine(AppsDir, ".staging");

    public string InstalledFile => Path.Combine(AppsDir, "installed.json");

    /// <summary>The Flatpak installation named "couchbox" (see /etc/flatpak/installations.d/couchbox.conf).</summary>
    public string FlatpakDir => Path.Combine(AppsDir, "flatpak");

    /// <summary>RetroArch's own joypad profiles (udev), as the flatpak installed them. "current" is the architecture's folder.</summary>
    public string StockAutoconfigDir => Path.Combine(FlatpakDir, "app", GameApps.RetroArch, "current", "active", "files", "share", "libretro", "autoconfig", "udev");

    /// <summary>System apps: SYSTEMDIR/ID/app (the payload) and SYSTEMDIR/ID/state (kept across updates).</summary>
    public string SystemDir => Path.Combine(AppsDir, "system");

    /// <summary>Where the helper writes the units of system apps. /run, so it is gone at every boot and rebuilt by couchbox-system-apps.</summary>
    public string UnitDir { get; init; } = "/run/systemd/system";

    /// <summary>Where a system app's RuntimeDirectory lives (couchbox-app-ID). Tests point it at a temp directory.</summary>
    public string SystemRunRoot { get; init; } = "/run";

    /// <summary>The root script that opens and closes the tailnet ports (80, 22) from what is installed and switched on.</summary>
    public string TailnetFirewallScript { get; init; } = "/usr/lib/couchbox/couchbox-tailnet-firewall";

    /// <summary>The tun device Tailscale needs.</summary>
    public string TunDevice { get; init; } = "/dev/net/tun";

    /// <summary>The Plex app's own folder (the player's, mode 0700). Stays when Plex is removed: the sign-in is in it.</summary>
    public string PlexDir => Path.Combine(AppsDir, "plex-player");

    /// <summary>Plex's HOME. flatpak keeps the app's data under it (.var/app/tv.plex.PlexHTPC), on the data partition, so it survives restarts and OS updates.</summary>
    public string PlexHomeDir => Path.Combine(PlexDir, "home");

    /// <summary>The app pieces built into the image (one folder per app). Read-only.</summary>
    public string BuiltinAppsDir { get; init; } = Path.Combine(AppContext.BaseDirectory, "apps");

    /// <summary>The app pieces installed from the online list: PACKAGES/ID/VERSION/. Root writes (the helper), anyone reads. Survives OS updates.</summary>
    public string PackagesDir => Path.Combine(DataDir, "app-pkgs");

    /// <summary>What the launcher remembers about each app piece (set aside, on trial, proven): STATE/ID/. The launcher user writes.</summary>
    public string AppStateDir => Path.Combine(DataDir, "app-state");

    public string GamesDir => Path.Combine(AppsDir, "games");

    /// <summary>The Recomps app's own folder (0.6.55). The launcher user owns config/ and data/; it stays when the app is removed (saves).</summary>
    /// <summary>A piece app's own folder (Weather: config.json). The launcher user owns it; it is deleted when the app is removed.</summary>
    public string PieceDir(string id) => Path.Combine(AppsDir, id);

    public string RecompsDir => Path.Combine(AppsDir, "recomps");

    /// <summary>The Recomps app's settings (recomps.json: which network folder holds the recomps). Deleted when Recomps is removed. Never the Retro Games ROMs setting.</summary>
    public string RecompsConfigDir => Path.Combine(RecompsDir, "config");

    /// <summary>Recomps' HOME while a recomp plays: the launcher's own library file, settings and every recomp's saves. Kept when Recomps is removed.</summary>
    public string RecompsDataDir => Path.Combine(RecompsDir, "data");

    /// <summary>Box art Couchbox saved for Recomps (when the share can't take it). Kept when Recomps is removed.</summary>
    public string RecompsArtDir => Path.Combine(RecompsDir, "art");

    public string CoresDir => Path.Combine(GamesDir, "cores");

    public string SavesDir => Path.Combine(GamesDir, "saves");

    /// <summary>Programs a Retro Games piece brought (see <see cref="AppEmulator"/>): EMULATORS/ID/. Root writes (the helper), anyone reads and runs.</summary>
    public string EmulatorsDir => Path.Combine(GamesDir, "emulators");

    public string EmulatorDir(string id) => Path.Combine(EmulatorsDir, id);

    /// <summary>True when the flatpak app is installed in the Couchbox installation (its folder is there).</summary>
    public bool FlatpakAppInstalled(string appId) => Directory.Exists(Path.Combine(FlatpakDir, "app", appId));

    /// <summary>The Games app's own settings (roms.json). Deleted with the cores when Games is removed.</summary>
    public string ConfigDir => Path.Combine(GamesDir, "config");

    public static AppsPaths Default { get; } = Environment.GetEnvironmentVariable("COUCHBOX_APPS_BUILTIN") is { Length: > 1 } dir && dir[0] == '/'
        ? new AppsPaths { BuiltinAppsDir = dir }
        : new AppsPaths();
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
    public const string NotEnoughRoom = "Not enough room. Retro Games needs about 3 GB free.";
    public const string NoNetwork = "Can't install right now. This needs a network connection.";
    public const string PcsOnly = "Retro Games works on PCs for now.";
    public const string Busy = "Something else is being installed. Try again in a little while.";
    public const string RestartBusy = "Can't restart while an update or install is running. Try again once it finishes.";
    public const string CouldNotRestart = "Couldn't restart Couchbox. Try again.";
    public const string CouldNotInstall = "Couldn't finish installing Retro Games. Nothing on your box changed. Try again.";
    public const string CouldNotRemove = "Couldn't finish removing Retro Games. Try again.";

    /// <summary>Retro Games is already installed and the update didn't finish: its cores and its record are as they were.</summary>
    public const string CouldNotUpdate = "Retro Games update didn't work. Kept the old version.";
    public const string Unavailable = "The Store isn't available right now.";

    /// <summary>The one line the Store page shows when the online list could not be refreshed.</summary>
    public const string FeedNotRefreshed = "Couldn't refresh the Store list. Showing the last good one.";

    public static string CouldNotUpdateApp(string name) => $"{name} update didn't work. Kept the old version.";

    public static string CouldNotInstallApp(string name) => $"Couldn't finish installing {name}. Nothing on your box changed. Try again.";

    public static string CouldNotRemoveApp(string name) => $"Couldn't finish removing {name}. Try again.";

    public static string NotEnoughRoomFor(string name, string? size) => $"Not enough room. {name} needs about {size} free.";

    public static string NotForThisBox(string name) => $"{name} isn't available for this box.";
}

/// <summary>The words the progress screen can show.</summary>
public static class AppsPhases
{
    public const string Downloading = "Downloading";
    public const string Checking = "Checking";
    public const string Installing = "Installing";
    public const string Starting = "Starting";
    public const string SettingUp = "Setting up";
    public const string Removing = "Removing";

    /// <summary>A new app's screens are on disk and the launcher is restarting to open them. The job is not over until it is back.</summary>
    public const string Finishing = "Finishing up";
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
public sealed record AppsRequest(string Op = "", string? Id = null, bool ScreensOnly = false, string? Channel = null, bool On = false);

/// <summary>Which Store list is in use: its serial, where it came from (builtin or feed) and how the last refresh went.</summary>
public sealed record AppsFeedInfo(int Serial, string Source, string? LastResult);

public sealed record AppsResult(bool Ok, string Code, string? Message = null, AppsJobStatus? Status = null, AppsFeedInfo? Feed = null, TailscaleStatus? Tailscale = null)
{
    public static AppsResult WithTailscale(TailscaleStatus status) => new(true, AppsCodes.Ok, null, null, null, status);

    public static AppsResult Success(AppsJobStatus? status = null) => new(true, AppsCodes.Ok, null, status);

    public static AppsResult WithFeed(AppsFeedInfo feed) => new(true, AppsCodes.Ok, null, null, feed);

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

/// <summary>A runtime extension installed next to an app (Plex: the Intel VA-API driver), with the commit it was pinned to.</summary>
public sealed record InstalledExtension(string Ref, string Commit);

/// <summary>A file of an installed system app, as it was checked at install (the boot step checks it again).</summary>
public sealed record InstalledFile(string Name, string Sha256, bool Executable);

/// <summary>
/// The last five fields are only there for kind "system" (the others leave them out, so a Games entry is written
/// as before, and an installed.json from an older version still reads).
/// </summary>
public sealed record InstalledApp(
    string Id,
    string Version,
    string Kind,
    string Ref,
    string Commit,
    List<InstalledCore> Cores,
    DateTimeOffset InstalledAt,
    string? Arch = null,
    List<InstalledFile>? Files = null,
    string? Name = null,
    string? Exec = null,
    List<string>? Args = null,
    List<InstalledExtension>? Extensions = null,
    List<InstalledEmulator>? Emulators = null);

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
