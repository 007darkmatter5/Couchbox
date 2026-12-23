using Couchbox.Launcher.Apps.Host;
namespace Couchbox.Launcher.Apps;

/// <summary>How much room an install needs: after it, at least 2 GiB or a tenth of the partition must still be free.</summary>
public static class AppsSpace
{
    public const long TwoGiB = 2L * 1024 * 1024 * 1024;

    public static long Reserve(long total) => Math.Max(TwoGiB, total / 10);

    public static bool EnoughRoom(long free, long total, long need) => free - need >= Reserve(total);
}

/// <summary>The exact flatpak command lines. Always the "couchbox" installation, never a general update.</summary>
public static class FlatpakCommands
{
    public const string Binary = "/usr/bin/flatpak";
    public const string Installation = "--installation=couchbox";

    public static string[] RemoteAdd(string repoFile) =>
        [Installation, "remote-add", "--if-not-exists", "flathub", repoFile];

    public static string[] Install(string remote, string reference, bool noStaticDeltas = false) =>
        noStaticDeltas
            ? [Installation, "install", "-y", "--noninteractive", "--no-static-deltas", remote, reference]
            : [Installation, "install", "-y", "--noninteractive", remote, reference];

    public static string[] UpdateToCommit(string commit, string appId, bool noStaticDeltas = false) =>
        noStaticDeltas
            ? [Installation, "update", "-y", "--noninteractive", "--no-static-deltas", "--commit=" + commit, appId]
            : [Installation, "update", "-y", "--noninteractive", "--commit=" + commit, appId];

    public static string[] Info(string appId) => [Installation, "info", appId];

    public static string[] InfoCommit(string appId) => [Installation, "info", "--show-commit", appId];

    public static string[] Uninstall(string appId) => [Installation, "uninstall", "-y", "--noninteractive", appId];

    public static string[] UninstallUnused() => [Installation, "uninstall", "-y", "--noninteractive", "--unused"];
}

/// <summary>Timing knobs. Tests make them small.</summary>
public sealed record AppsTimings
{
    public TimeSpan ProgressEvery { get; init; } = TimeSpan.FromSeconds(3);

    public TimeSpan KeepAliveEvery { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan FlatpakTimeout { get; init; } = TimeSpan.FromHours(3);

    /// <summary>A system app's unit has to be running, and stay running for <see cref="SystemSettle"/>, within this long.</summary>
    public TimeSpan SystemStartWindow { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan SystemSettle { get; init; } = TimeSpan.FromSeconds(2);

    public TimeSpan SystemPoll { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>A restart asked for by someone else (the launcher itself) waits this long so the answer goes out first. An install's own restart does not wait at all.</summary>
    public TimeSpan RestartAnswerFirst { get; init; } = TimeSpan.FromMilliseconds(300);

    /// <summary>After an install the launcher has to be back (new process, answering) within this long, or the install ends anyway.</summary>
    public TimeSpan LauncherBackWindow { get; init; } = TimeSpan.FromSeconds(60);

    public TimeSpan LauncherBackPoll { get; init; } = TimeSpan.FromMilliseconds(200);
}

/// <summary>
/// The Store helper's brain: validates a request, runs one install or remove at a time in the background,
/// and says what it is doing. It never logs a path, a URL or a game name, only step names and exit codes.
/// </summary>
public sealed partial class AppsCore
{
    /// <summary>The flatpak app with cores, saves and a games folder (RetroArch).</summary>
    public const string GamesId = "games";

    /// <summary>The Plex flatpak app (Plex HTPC). Pc only. Its sign-in lives on the data partition and stays when it is removed.</summary>
    public const string PlexId = "plex";

    /// <summary>Recomps (0.6.55): a Store app that is only its piece plus the RecompLauncher program the piece names (see <see cref="Catalog.PieceKind"/>).</summary>
    public const string RecompsId = "recomps";

    private const int DownloadEnd = 18;
    private const int CheckEnd = 20;
    private const int InstallEnd = 94;
    private const long ExpectedInstalledBytes = 2_400_000_000;

    private readonly IAppsSystem _system;
    private readonly AppsPaths _paths;
    private readonly Func<Catalog> _catalog;
    private readonly AppsTimings _timings;
    private readonly Action<string> _log;
    private readonly TimeProvider _time;
    private string _loggedPhase = string.Empty;
    private DateTimeOffset _loggedAt;
    private readonly object _gate = new();
    private AppsJobStatus _status = AppsJobStatus.Idle;
    private bool _busy;
    private FileStream? _lock;

    public AppsCore(IAppsSystem system, AppsPaths paths, Catalog? catalog = null, AppsTimings? timings = null, Action<string>? log = null, TimeProvider? time = null, Func<string?>? hostName = null, TailscaleTimings? tailscaleTimings = null)
    {
        _system = system;
        _paths = paths;
        // Without a fixed list, the list in use is looked at again for every request: the feed may have moved on.
        _catalog = catalog is null ? () => StoreFeed.Load(paths, log).Catalog : () => catalog;
        _timings = timings ?? new AppsTimings();
        _log = log ?? (line => Console.Error.WriteLine(line));
        _time = time ?? TimeProvider.System;
        Tailscale = new TailscaleHelper(system, paths, _log, _time, hostName, tailscaleTimings);
    }

    /// <summary>The root half of the Tailscale app (status, sign-in, on and off, sign out, the web switch).</summary>
    public TailscaleHelper Tailscale { get; }

    /// <summary>The last background job. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public AppsJobStatus Status
    {
        get
        {
            lock (_gate)
            {
                return _status;
            }
        }
    }

    public AppsResult GetStatus() => AppsResult.Success(Status);

    /// <summary>
    /// The id must be in the list in use (the built-in one or the verified feed) and of a kind this version can
    /// install: any flatpak app of the list (Retro Games, Plex) or a system app.
    /// </summary>
    private CatalogApp? Resolve(string? id)
    {
        var app = _catalog().Find(id);
        return app switch
        {
            null => null,
            { Kind: Catalog.FlatpakKind, Flatpak: not null } => app,
            { Kind: Catalog.SystemKind } => app,
            { Kind: Catalog.PieceKind, Package: not null } => app,
            _ => null,
        };
    }

    private string OldCoresDir => Path.Combine(_paths.StagingDir, "old-cores");

    // Puts the cores that were set aside back, when the real folder is not there. Never throws.
    private void RestoreOldCores()
    {
        try
        {
            if (Directory.Exists(OldCoresDir) && !Directory.Exists(_paths.CoresDir))
            {
                Directory.CreateDirectory(_paths.GamesDir);
                Directory.Move(OldCoresDir, _paths.CoresDir);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"couchbox-apps: could not put the old cores back: {e.GetType().Name}");
        }
    }

    /// <summary>Throws away anything a job that was cut short left in staging. Run when the helper starts.</summary>
    public void SweepStaging()
    {
        // A job cut short in the middle of an update must not leave the box without its cores.
        RestoreOldCores();
        try
        {
            if (Directory.Exists(_paths.StagingDir))
            {
                Directory.Delete(_paths.StagingDir, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"couchbox-apps: could not clear staging: {e.GetType().Name}");
        }
    }

    // ---- install ------------------------------------------------------------------------

    public async Task<AppsResult> StartInstallAsync(string? id, CancellationToken ct = default, bool screensOnly = false, string? channel = null)
    {
        var app = Resolve(id);
        // The beta build of an existing app (0.6.66): only while "Include beta apps" is on and the list has one. Everything else below is the same as for any piece update.
        var betaBuild = channel == Catalog.BetaChannel;
        if (betaBuild)
        {
            app = app is not null && !screensOnly && _catalog().BetaBuildOf(app) is not null ? app.AsBetaBuild() : null;
        }
        else if (channel is not null)
        {
            app = null;
        }

        if (app is null)
        {
            return AppsResult.Fail(AppsCodes.Invalid, "Unknown request.");
        }

        if (!TryBegin())
        {
            return AppsResult.Fail(AppsCodes.Busy, AppsSentences.Busy);
        }

        var isFlatpak = !app.IsSystem;
        var isPiece = app.IsPiece;
        var isGames = app.Id == GamesId;
        // Install on a box that already has the app is an update: the same job, run again (see InstallAsync).
        var updating = isFlatpak && InstalledStore.IsInstalled(_paths, app.Id!);
        // The app's own piece (its screens), when the list has a newer one that fits this Couchbox (0.6.47). On a box whose app parts are
        // already current, that is all this job does: no emulator or flatpak step runs.
        if (isPiece && !updating)
        {
            // A new install starts from nothing: copies a Remove or an earlier failure left behind (set aside, damaged, half moved) go first.
            ClearStalePieceLeftovers(app.Id!);
        }

        var offer = isFlatpak ? PackageToInstall(app) : null;
        // A removed piece app keeps its screens on the box: installing it again with nothing newer in the list uses them (a Remove, then Install).
        var onDiskPiece = app.IsPiece && !updating && offer is null ? AppPackages.BestOnDisk(_paths, app.Id!, AppApi.Supported) : null;
        // Only the app's screens (an installed app whose screens are not on the box): never a new version of its programs.
        var packageOnly = offer is not null && updating && (screensOnly || AppUpdates.For(app, InstalledStore.Read(_paths), _system.Arch) is null);
        if (screensOnly && (offer is null || !updating))
        {
            return Refuse(AppsCodes.Invalid, "Unknown request.");
        }

        try
        {
            if (!app.SupportsArch(_system.Arch))
            {
                return Refuse(AppsCodes.Arch, isGames ? AppsSentences.PcsOnly : AppsSentences.NotForThisBox(app.Name!));
            }

            // A new install brings the app's screens (the image carries no copy). When the list names them but they cannot be had now
            // (they need a newer Couchbox, or that version was set aside), the app is not installed at all rather than left without screens.
            if (isFlatpak && !updating && offer is null && app.Package is not null && AppPackages.BestOnDisk(_paths, app.Id!, AppApi.Supported) is null)
            {
                _log($"couchbox-apps: install {app.Id} refused: no app screens to download");
                return Refuse(AppsCodes.Failed, isGames ? AppsSentences.CouldNotInstall : AppsSentences.CouldNotInstallApp(app.Name!));
            }

            var (free, total) = _system.DiskSpace(_paths.DataDir);
            // Retro Games that is already installed keeps its emulator: an update only needs room for the cores (the archive and what is unpacked).
            var need = packageOnly ? app.Package!.Size * 4 : updating && isGames ? Math.Min(app.NeedBytes, app.Cores!.Size * 2) : app.NeedBytes;
            if (!AppsSpace.EnoughRoom(free, total, need))
            {
                return Refuse(AppsCodes.Space, isGames ? AppsSentences.NotEnoughRoom : AppsSentences.NotEnoughRoomFor(app.Name!, app.Size));
            }

            var endpoints = new List<(string Host, int Port)>();
            var url = packageOnly ? app.Package!.Url : isGames ? app.Cores!.Url : isFlatpak ? null : app.System!.PayloadFor(_system.Arch)!.Url;
            if (url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                endpoints.Add((uri.Host, uri.Port));
            }

            if (offer?.Version is not null && !packageOnly && Uri.TryCreate(app.Package!.Url, UriKind.Absolute, out var pieceUri))
            {
                endpoints.Add((pieceUri.Host, pieceUri.Port));
            }

            // A piece app has no flatpak; a new one needs its piece: one to download, or the one a Remove left on the box (same version, so no offer).
            if (isPiece && !updating && offer is null && onDiskPiece is null)
            {
                _log($"couchbox-apps: install {app.Id} refused: no app piece to download");
                return Refuse(AppsCodes.Failed, AppsSentences.CouldNotInstallApp(app.Name!));
            }

            if (isFlatpak && !isPiece && !packageOnly)
            {
                endpoints.Add(("dl.flathub.org", 443));
            }

            // Installing again from the piece on the box: the program it names is still downloaded, so that address is what has to be reachable.
            if (onDiskPiece is not null && PieceInUse(app.Id!) is { } onBox)
            {
                foreach (var payload in onBox.EmulatorList.Select(e => e.PayloadFor(_system.Arch)))
                {
                    if (payload?.Url is { } payloadUrl && Uri.TryCreate(payloadUrl, UriKind.Absolute, out var payloadUri))
                    {
                        endpoints.Add((payloadUri.Host, payloadUri.Port));
                    }
                }
            }

            // Nothing to reach (every file is already on the box): there is no network to check.
            if (endpoints.Count > 0 && !await _system.IsOnlineAsync(endpoints, ct))
            {
                return Refuse(AppsCodes.Offline, AppsSentences.NoNetwork);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: install preflight failed: {e.GetType().Name}");
            return Refuse(AppsCodes.Failed, isGames ? AppsSentences.CouldNotInstall : AppsSentences.CouldNotInstallApp(app.Name!));
        }

        SetStatus(new AppsJobStatus(AppsJobStates.Running, AppsJobKinds.Install, app.Id, AppsPhases.Downloading, 0));
        var packagesDirExisted = Directory.Exists(Path.Combine(_paths.PackagesDir, app.Id!));
        // A new app's screens are on disk only after the launcher restarts (it opens its apps at start), so it restarts once the job has ended.
        var restartAfter = isFlatpak && ((!updating && (offer is not null || onDiskPiece is not null)) || (betaBuild && updating && offer is not null));
        Work = Task.Run(() => RunJobAsync(AppsJobKinds.Install, app, async () =>
        {
            if (!packageOnly)
            {
                // Retro Games with no newer piece to install: the piece already on the box still names emulators (Dolphin), and they come back too.
                if (isGames && offer is null)
                {
                    await InstallWithPieceEmulatorsAsync(app);
                }
                else if (isPiece)
                {
                    // The program comes with the piece (below); a new install only needs its record and its own folders first.
                    if (!updating && offer is null)
                    {
                        // Installing again after a Remove: the piece is still on the box, so the program it names is fetched again and the app recorded.
                        await InstallPieceFromDiskAsync(app, onDiskPiece!.ToString());
                    }
                    else if (!updating)
                    {
                        await InstallPieceRecordAsync(app, offer!.Version);
                    }
                }
                else
                {
                    await (isFlatpak ? InstallAsync(app) : InstallSystemAsync(app));
                }
            }

            if (offer is not null)
            {
                try
                {
                    await InstallPackageAsync(app, offer, packageOnly ? 0 : 98, packageOnly ? 99 : 99);
                }
                catch when (!updating)
                {
                    // A new install whose screens did not download is undone: an app is never left half installed.
                    await UndoNewInstallAsync(app, packagesDirExisted);
                    throw;
                }
            }
        }, updating, restartAfter));
        return AppsResult.Success(Status);
    }

    private AppsResult Refuse(string code, string message)
    {
        End();
        return AppsResult.Fail(code, message);
    }

    private async Task InstallAsync(CatalogApp app)
    {
        var flatpak = app.Flatpak!;
        var cores = app.Cores;
        // Only Retro Games has cores, saves and a games folder; every other flatpak app is the pinned flatpak (and a folder of its own).
        var isGames = app.Id == GamesId;
        var ourFlatpak = false;
        var addedExtensions = new List<string>();
        var coresPlaced = false;
        var oldCoresKept = false;
        var extracted = string.Empty;
        try
        {
            if (isGames)
            {
                // Phase 1: the emulator files.
                ResetStaging();
                var archive = Path.Combine(_paths.StagingDir, "cores.7z");
                _log("couchbox-apps: step download cores");
                await _system.DownloadAsync(
                    cores!.Url!,
                    archive,
                    cores.Size,
                    bytes => Report(AppsPhases.Downloading, (int)(DownloadEnd * Math.Min(1.0, (double)bytes / cores.Size))),
                    Cancel);

                Report(AppsPhases.Checking, DownloadEnd);
                if (new FileInfo(archive).Length != cores.Size
                    || !Same(await _system.Sha256Async(archive, Cancel), cores.Sha256!))
                {
                    throw new InvalidDataException("cores archive did not match");
                }

                extracted = Path.Combine(_paths.StagingDir, "cores");
                Directory.CreateDirectory(extracted);
                var strip = cores.Prefix!.Split('/', StringSplitOptions.RemoveEmptyEntries).Length;
                var names = cores.Files!.Select(f => cores.Prefix + f.Name).ToList();
                var tar = await _system.RunAsync(
                    "/usr/bin/bsdtar",
                    ["-xf", archive, "-C", extracted, "--strip-components", strip.ToString(System.Globalization.CultureInfo.InvariantCulture), .. names],
                    TimeSpan.FromMinutes(10),
                    Cancel);
                _log($"couchbox-apps: step extract exit={tar.ExitCode}");
                if (!tar.Ok)
                {
                    throw new InvalidDataException("could not unpack cores");
                }

                foreach (var file in cores.Files!)
                {
                    var path = Path.Combine(extracted, file.Name!);
                    if (!File.Exists(path) || !Same(await _system.Sha256Async(path, Cancel), file.Sha256!))
                    {
                        throw new InvalidDataException("a core did not match");
                    }
                }

                File.Delete(archive);
            }

            Report(AppsPhases.Checking, CheckEnd);

            // Phase 2: the app itself, pinned to the tested commit.
            var appId = flatpak.AppId!;
            var alreadyThere = (await Flatpak(FlatpakCommands.Info(appId), "info", TimeSpan.FromMinutes(5))).Ok;
            Report(AppsPhases.Installing, CheckEnd);
            Require(await Flatpak(FlatpakCommands.RemoteAdd(_paths.RepoFile), "remote-add", TimeSpan.FromMinutes(20)));
            if (!alreadyThere)
            {
                ourFlatpak = true;
                var baseline = UsedBytes();
                using var watching = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
                var watcher = WatchFlatpakGrowthAsync(baseline, ExpectedBytes(app), watching.Token);
                try
                {
                    // Flathub's static delta can be unavailable (HTTP 503): then fetch the plain objects.
                    var first = await Flatpak(FlatpakCommands.Install(flatpak.Remote!, flatpak.Ref!), "install", _timings.FlatpakTimeout);
                    if (!first.Ok)
                    {
                        Require(await Flatpak(FlatpakCommands.Install(flatpak.Remote!, flatpak.Ref!, noStaticDeltas: true), "install retry without deltas", _timings.FlatpakTimeout));
                    }
                }
                finally
                {
                    await watching.CancelAsync();
                    await watcher;
                }
            }

            Report(AppsPhases.Installing, InstallEnd);
            var update = await Flatpak(FlatpakCommands.UpdateToCommit(flatpak.Commit!, appId), "update to the tested version", _timings.FlatpakTimeout);
            if (!update.Ok)
            {
                update = await Flatpak(FlatpakCommands.UpdateToCommit(flatpak.Commit!, appId, noStaticDeltas: true), "update retry without deltas", _timings.FlatpakTimeout);
            }

            Require(update);
            var info = await Flatpak(FlatpakCommands.InfoCommit(appId), "info", TimeSpan.FromMinutes(5));
            if (!info.Ok || !Same(info.Output.Trim(), flatpak.Commit!))
            {
                throw new InvalidDataException("installed version is not the tested one");
            }

            // The app's pinned extensions (Plex: the Intel VA-API driver), after the app itself.
            var extensions = await InstallExtensionsAsync(flatpak, addedExtensions);

            // Phase 3: put things where the launcher looks, and only then say it is installed.
            Report(AppsPhases.SettingUp, InstallEnd + 1);
            _log("couchbox-apps: step set up");
            if (!isGames)
            {
                await SetUpAppFoldersAsync(app);
                Report(AppsPhases.SettingUp, 98);
                var others = InstalledStore.Read(_paths).Where(a => a.Id != app.Id).ToList();
                others.Add(new InstalledApp(app.Id!, flatpak.Version ?? string.Empty, app.Kind!, flatpak.Ref!, flatpak.Commit!, [], _time.GetUtcNow(), Extensions: extensions.Count > 0 ? extensions : null));
                InstalledStore.Write(_paths, others);
                return;
            }

            var previous = InstalledStore.Read(_paths).FirstOrDefault(a => a.Id == app.Id);
            Directory.CreateDirectory(_paths.GamesDir);
            Chmod(_paths.GamesDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            if (Directory.Exists(_paths.CoresDir))
            {
                // The cores of an install that is already there are set aside, not thrown away: if anything below fails they come back.
                Directory.Move(_paths.CoresDir, OldCoresDir);
                oldCoresKept = true;
            }

            coresPlaced = true;
            Directory.Move(extracted, _paths.CoresDir);
            Chmod(_paths.CoresDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            foreach (var file in cores!.Files!)
            {
                Chmod(Path.Combine(_paths.CoresDir, file.Name!), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }

            Directory.CreateDirectory(_paths.SavesDir);
            Chmod(_paths.SavesDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var owner = await _system.RunAsync("/usr/bin/chown", [_paths.PlayUser + ":" + _paths.PlayUser, _paths.SavesDir], TimeSpan.FromSeconds(10), Cancel);
            if (!owner.Ok)
            {
                throw new IOException("could not give the saves folder to the player");
            }

            Report(AppsPhases.SettingUp, 98);
            var apps = InstalledStore.Read(_paths).Where(a => a.Id != app.Id).ToList();
            apps.Add(new InstalledApp(
                app.Id!,
                flatpak.Version ?? string.Empty,
                app.Kind!,
                flatpak.Ref!,
                flatpak.Commit!,
                cores.Files!.Select(f => new InstalledCore(f.Name!, f.Sha256!)).ToList(),
                _time.GetUtcNow(),
                Emulators: previous?.Emulators));
            InstalledStore.Write(_paths, apps);
        }
        catch
        {
            // Put the box back as it was: no new app, no new cores (the old ones back, if there were any), installed.json untouched.
            if (coresPlaced)
            {
                TryDelete(_paths.CoresDir);
                if (oldCoresKept)
                {
                    RestoreOldCores();
                }
            }

            // Only the extensions this job added go again; one that was already there stays.
            if (addedExtensions.Count > 0)
            {
                await UndoExtensionsAsync(addedExtensions);
            }

            if (ourFlatpak)
            {
                await UndoFlatpakAsync(flatpak.AppId!);
            }

            throw;
        }
    }

    // Each extension of the app's flatpak block: installed from the same remote when it is not there (again without static deltas when
    // that fails), pinned to the tested commit, and checked. The refs this job installed are added to "added" for the undo.
    private async Task<List<InstalledExtension>> InstallExtensionsAsync(CatalogFlatpak flatpak, List<string> added)
    {
        var done = new List<InstalledExtension>();
        foreach (var extension in flatpak.ExtensionList)
        {
            var reference = extension.Ref!;
            var commit = extension.Commit!;
            var there = (await Flatpak(FlatpakCommands.Info(reference), "info extension", TimeSpan.FromMinutes(5))).Ok;
            if (!there)
            {
                added.Add(reference);
                var first = await Flatpak(FlatpakCommands.Install(flatpak.Remote!, reference), "install extension", _timings.FlatpakTimeout);
                if (!first.Ok)
                {
                    Require(await Flatpak(FlatpakCommands.Install(flatpak.Remote!, reference, noStaticDeltas: true), "install extension retry without deltas", _timings.FlatpakTimeout));
                }
            }

            var update = await Flatpak(FlatpakCommands.UpdateToCommit(commit, reference), "update extension to the tested version", _timings.FlatpakTimeout);
            if (!update.Ok)
            {
                update = await Flatpak(FlatpakCommands.UpdateToCommit(commit, reference, noStaticDeltas: true), "update extension retry without deltas", _timings.FlatpakTimeout);
            }

            Require(update);
            var info = await Flatpak(FlatpakCommands.InfoCommit(reference), "info extension", TimeSpan.FromMinutes(5));
            if (!info.Ok || !Same(info.Output.Trim(), commit))
            {
                throw new InvalidDataException("installed extension is not the tested one");
            }

            done.Add(new InstalledExtension(reference, commit));
        }

        return done;
    }

    private async Task UndoExtensionsAsync(IEnumerable<string> references)
    {
        foreach (var reference in references)
        {
            try
            {
                var gone = await _system.RunAsync(FlatpakCommands.Binary, FlatpakCommands.Uninstall(reference), TimeSpan.FromMinutes(10), CancellationToken.None);
                _log($"couchbox-apps: step undo extension exit={gone.ExitCode}");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-apps: step undo extension failed: {e.GetType().Name}");
            }
        }
    }

    // The folders a flatpak app of its own needs before it is recorded as installed. Plex: its home on the data partition, given to the player.
    // A piece app (Recomps): its record, and the folders its player needs. The program itself is installed with the piece by InstallPackageAsync.
    private async Task InstallPieceRecordAsync(CatalogApp app, string version)
    {
        Report(AppsPhases.SettingUp, 5);
        _log("couchbox-apps: step set up");
        await SetUpPieceFoldersAsync(app);
        var others = InstalledStore.Read(_paths).Where(a => a.Id != app.Id).ToList();
        others.Add(new InstalledApp(app.Id!, version, app.Kind!, string.Empty, string.Empty, [], _time.GetUtcNow()));
        InstalledStore.Write(_paths, others);
    }

    // recomps/ stays root's; config/, data/ and art/ are the player's (the launcher writes the folder pick, RecompLauncher writes its library and saves).
    private async Task SetUpPieceFoldersAsync(CatalogApp app)
    {
        if (app.Id != RecompsId)
        {
            await SetUpGenericPieceFolderAsync(app);
            return;
        }

        var rwx = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var rootDir = rwx | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        if (Directory.Exists(_paths.RecompsDir) || File.Exists(_paths.RecompsDir) || IsLink(_paths.RecompsDir))
        {
            if (!IsRealDirectory(_paths.RecompsDir))
            {
                throw new IOException("the Recomps folder is not a real folder");
            }
        }
        else
        {
            Directory.CreateDirectory(_paths.RecompsDir);
        }

        Chmod(_paths.RecompsDir, rootDir);
        foreach (var sub in new[] { _paths.RecompsConfigDir, _paths.RecompsDataDir, _paths.RecompsArtDir })
        {
            if (Directory.Exists(sub) || File.Exists(sub) || IsLink(sub))
            {
                if (!IsRealDirectory(sub))
                {
                    throw new IOException("a Recomps folder is not a real folder");
                }
            }
            else
            {
                Directory.CreateDirectory(sub);
            }

            var owner = await _system.RunAsync("/usr/bin/chown", ["-h", _paths.PlayUser + ":" + _paths.PlayUser, sub], TimeSpan.FromSeconds(10), Cancel);
            if (!owner.Ok)
            {
                throw new IOException("could not give a Recomps folder to the player");
            }

            Chmod(sub, rwx);
        }
    }

    // Any other piece app (Weather): one folder of its own, APPS/ID, that the launcher user can write (its settings file lives there).
    private async Task SetUpGenericPieceFolderAsync(CatalogApp app)
    {
        var dir = _paths.PieceDir(app.Id!);
        if (Directory.Exists(dir) || File.Exists(dir) || IsLink(dir))
        {
            if (!IsRealDirectory(dir))
            {
                throw new IOException("an app folder is not a real folder");
            }
        }
        else
        {
            Directory.CreateDirectory(dir);
        }

        var owner = await _system.RunAsync("/usr/bin/chown", ["-h", _paths.PlayUser + ":" + _paths.PlayUser, dir], TimeSpan.FromSeconds(10), Cancel);
        if (!owner.Ok)
        {
            throw new IOException("could not give an app folder to the launcher");
        }

        Chmod(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    // Removing a piece app: the record goes first (the tile is gone whatever happens next), then the program its piece brought, then its settings.
    // Its data/ (saves) and art/ stay, like the saves of Retro Games, so a reinstall finds them.
    private async Task RemovePieceAsync(CatalogApp app)
    {
        var apps = InstalledStore.Read(_paths);
        var emulators = apps.FirstOrDefault(a => a.Id == app.Id)?.Emulators ?? [];
        if (apps.Any(a => a.Id == app.Id))
        {
            InstalledStore.Write(_paths, apps.Where(a => a.Id != app.Id).ToList());
        }

        Report(AppsPhases.Removing, 20);
        foreach (var emulator in emulators)
        {
            if (emulator.Kind == AppEmulator.PayloadKind && Path.GetFullPath(_paths.EmulatorDir(emulator.Id)).StartsWith(Path.GetFullPath(_paths.EmulatorsDir) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                TryDelete(_paths.EmulatorDir(emulator.Id));
            }
        }

        Report(AppsPhases.Removing, 70);
        if (app.Id == RecompsId && Directory.Exists(_paths.RecompsConfigDir))
        {
            foreach (var entry in new DirectoryInfo(_paths.RecompsConfigDir).EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo dir)
                {
                    dir.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }

        // Any other piece app (Weather): its own settings folder goes with it (a reinstall starts clean, like Recomps' settings).
        if (app.Id != RecompsId && AppIdOk(app.Id!) && Directory.Exists(_paths.PieceDir(app.Id!)) && IsRealDirectory(_paths.PieceDir(app.Id!)))
        {
            DeletePieceFolder(_paths.PieceDir(app.Id!));
        }

        await Task.CompletedTask;
    }

    // Removing a piece app takes its screens (app-pkgs/ID) and what the launcher kept about them (app-state/ID: set-aside list, trial, proven mark) with it,
    // whether the app was healthy or had been set aside. A reinstall then downloads the piece again and starts clean.
    private async Task RemovePieceAndFilesAsync(CatalogApp app)
    {
        await RemovePieceAsync(app);
        RemovePieceFiles(app.Id!);
    }

    private static readonly System.Text.RegularExpressions.Regex PieceId = new("^[a-z0-9][a-z0-9-]{0,30}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private void RemovePieceFiles(string id)
    {
        if (!PieceId.IsMatch(id))
        {
            return;
        }

        foreach (var dir in new[] { Path.Combine(_paths.PackagesDir, id), Path.Combine(_paths.AppStateDir, id) })
        {
            if (!Directory.Exists(dir))
            {
                continue;
            }

            if (!IsRealDirectory(dir))
            {
                // A link is never followed: only the link goes.
                try
                {
                    File.Delete(dir);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }

                continue;
            }

            TryDelete(dir);
            if (Directory.Exists(dir))
            {
                _log("couchbox-apps: could not clear every leftover file of a removed app");
            }
        }
    }

    // Before a new install of a piece app: installed copies that are set aside or damaged, and leftover *.old folders, are cleared away
    // (with their set-aside marks and trial count) so the install can put a clean copy in their place instead of failing on them.
    private void ClearStalePieceLeftovers(string id)
    {
        if (!PieceId.IsMatch(id))
        {
            return;
        }

        try
        {
            var state = new AppState(_paths);
            foreach (var candidate in AppHost.Discover(_paths).Where(c => c.Manifest.Id == id && c.Source == AppSource.Installed))
            {
                var version = candidate.Manifest.Version!;
                if (state.IsSetAside(id, version) || !AppHost.FilesMatch(candidate, out _))
                {
                    TryDelete(candidate.Dir);
                    state.Clear(id, version);
                    state.ResetTrial(id);
                    _log($"couchbox-apps: cleared a stale copy of {id} before installing");
                }
            }

            var idDir = Path.Combine(_paths.PackagesDir, id);
            if (Directory.Exists(idDir))
            {
                foreach (var leftover in Directory.EnumerateDirectories(idDir, "*.old"))
                {
                    TryDelete(leftover);
                }
            }

            // Set-aside marks for copies that are no longer on the box mean nothing and would only hide a fresh download of that version.
            var present = AppHost.Discover(_paths).Where(c => c.Manifest.Id == id && c.Source == AppSource.Installed).Select(c => c.Manifest.Version).ToHashSet();
            foreach (var version in state.SetAside(id).Where(v => !present.Contains(v)).ToList())
            {
                state.Clear(id, version);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"couchbox-apps: could not clear stale app files: {e.GetType().Name}");
        }
    }

    private static bool AppIdOk(string id) => System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9][a-z0-9-]{0,30}$") && id is not ("games" or "plex" or "recomps" or "emulators" or "packages" or "app-state");

    private async Task SetUpAppFoldersAsync(CatalogApp app)
    {
        if (app.Id == SteamApp.Id)
        {
            // Steam (0.6.65): its own folder (the launcher user's), where its HOME is made at the first start. It stays when Steam is removed
            // (the sign-in is in it); the games are in /mnt/steam-library and stay too.
            await SetUpGenericPieceFolderAsync(app);
            return;
        }

        if (app.Id != PlexId)
        {
            return;
        }

        // plex-player stays root's (the player cannot swap anything inside it); only home is the player's.
        var rwx = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var rootDir = rwx | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        if (Directory.Exists(_paths.PlexDir) || File.Exists(_paths.PlexDir) || IsLink(_paths.PlexDir))
        {
            if (!IsRealDirectory(_paths.PlexDir))
            {
                throw new IOException("the Plex folder is not a real folder");
            }

            // An older test build may have left it owned by the player.
            var back = await _system.RunAsync("/usr/bin/chown", ["-h", "root:root", _paths.PlexDir], TimeSpan.FromSeconds(10), Cancel);
            if (!back.Ok)
            {
                throw new IOException("could not take the Plex folder back");
            }
        }
        else
        {
            Directory.CreateDirectory(_paths.PlexDir);
        }

        Chmod(_paths.PlexDir, rootDir);

        if (IsLink(_paths.PlexHomeDir) || File.Exists(_paths.PlexHomeDir))
        {
            throw new IOException("the Plex home is not a real folder");
        }

        Directory.CreateDirectory(_paths.PlexHomeDir);
        if (!IsRealDirectory(_paths.PlexHomeDir))
        {
            throw new IOException("the Plex home is not a real folder");
        }

        Chmod(_paths.PlexHomeDir, rwx);
        var owner = await _system.RunAsync("/usr/bin/chown", ["-h", _paths.PlayUser + ":" + _paths.PlayUser, _paths.PlexHomeDir], TimeSpan.FromSeconds(10), Cancel);
        if (!owner.Ok)
        {
            throw new IOException("could not give the Plex folder to the player");
        }
    }

    private static bool IsLink(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget is not null;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static bool IsRealDirectory(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && info.LinkTarget is null && !info.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch (IOException)
        {
            return false;
        }
    }

    // How much the partition grows for this app, for the progress bar: the games figure as ever, else 70% of what the list says it needs (about its installed size).
    private static long ExpectedBytes(CatalogApp app) =>
        app.Id == GamesId ? ExpectedInstalledBytes : Math.Max(1, app.NeedBytes / 10 * 7);

    private async Task UndoFlatpakAsync(string appId)
    {
        try
        {
            var gone = await _system.RunAsync(FlatpakCommands.Binary, FlatpakCommands.Uninstall(appId), TimeSpan.FromMinutes(10), CancellationToken.None);
            var unused = await _system.RunAsync(FlatpakCommands.Binary, FlatpakCommands.UninstallUnused(), TimeSpan.FromMinutes(10), CancellationToken.None);
            _log($"couchbox-apps: step undo exit={gone.ExitCode},{unused.ExitCode}");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: step undo failed: {e.GetType().Name}");
        }
    }

    // Used bytes of the data partition: one cheap call, never a walk of the ostree repo.
    private long UsedBytes()
    {
        try
        {
            var (free, total) = _system.DiskSpace(_paths.DataDir);
            return total - free;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return 0;
        }
    }

    // While flatpak runs, the bar follows how much has landed on the partition, against the app's own size (about 2.4 GB for Retro Games).
    private async Task WatchFlatpakGrowthAsync(long baseline, long expected, CancellationToken stop)
    {
        try
        {
            using var timer = new PeriodicTimer(_timings.ProgressEvery);
            while (await timer.WaitForNextTickAsync(stop))
            {
                var grown = UsedBytes() - baseline;
                var share = Math.Clamp((double)grown / expected, 0, 1);
                Report(AppsPhases.Installing, CheckEnd + (int)((InstallEnd - CheckEnd - 1) * share));
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ---- remove -------------------------------------------------------------------------

    public AppsResult StartRemove(string? id)
    {
        var app = Resolve(id);
        if (app is null)
        {
            return AppsResult.Fail(AppsCodes.Invalid, "Unknown request.");
        }

        if (!TryBegin())
        {
            return AppsResult.Fail(AppsCodes.Busy, AppsSentences.Busy);
        }

        SetStatus(new AppsJobStatus(AppsJobStates.Running, AppsJobKinds.Remove, app.Id, AppsPhases.Removing, 5));
        Work = Task.Run(() => RunJobAsync(AppsJobKinds.Remove, app, () => app.IsSystem ? RemoveSystemAsync(app) : app.IsPiece ? RemovePieceAndFilesAsync(app) : RemoveAsync(app)));
        return AppsResult.Success(Status);
    }

    private async Task RemoveAsync(CatalogApp app)
    {
        // The entry goes first: from here on the tile is gone, whatever happens next.
        var apps = InstalledStore.Read(_paths);
        // The extensions to take off with the app: the list's and the record's, as plain runtime refs, and none that another installed app also has.
        var others = apps.Where(a => a.Id != app.Id).ToList();
        var extensionRefs = app.Flatpak!.ExtensionList.Select(e => e.Ref)
            .Concat(apps.FirstOrDefault(a => a.Id == app.Id)?.Extensions?.Select(e => e.Ref) ?? [])
            .Where(r => Catalog.IsExtensionRef(r) && !others.Any(o => o.Extensions?.Any(e => e.Ref == r) == true))
            .Distinct()
            .ToList();
        var emulators = apps.FirstOrDefault(a => a.Id == app.Id)?.Emulators ?? [];
        if (apps.Any(a => a.Id == app.Id))
        {
            InstalledStore.Write(_paths, others);
        }

        var appId = app.Flatpak!.AppId!;
        Report(AppsPhases.Removing, 10);
        var there = (await Flatpak(FlatpakCommands.Info(appId), "info", TimeSpan.FromMinutes(5))).Ok;
        if (there)
        {
            Require(await Flatpak(FlatpakCommands.Uninstall(appId), "uninstall", TimeSpan.FromMinutes(20)));
        }

        foreach (var reference in extensionRefs)
        {
            if ((await Flatpak(FlatpakCommands.Info(reference!), "info extension", TimeSpan.FromMinutes(5))).Ok)
            {
                Require(await Flatpak(FlatpakCommands.Uninstall(reference!), "uninstall extension", TimeSpan.FromMinutes(20)));
            }
        }

        // The emulators a Retro Games piece brought go with it (the saves stay).
        foreach (var emulator in emulators)
        {
            if (emulator.Kind == AppEmulator.FlatpakKind && emulator.Ref is { } emulatorRef && AppEmulatorRef(emulatorRef) is { } emulatorApp
                && (await Flatpak(FlatpakCommands.Info(emulatorApp), "info emulator", TimeSpan.FromMinutes(5))).Ok)
            {
                Require(await Flatpak(FlatpakCommands.Uninstall(emulatorApp), "uninstall emulator", TimeSpan.FromMinutes(20)));
            }
            else if (emulator.Kind == AppEmulator.PayloadKind && Path.GetFullPath(_paths.EmulatorDir(emulator.Id)).StartsWith(Path.GetFullPath(_paths.EmulatorsDir) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                TryDelete(_paths.EmulatorDir(emulator.Id));
            }
        }

        Report(AppsPhases.Removing, 70);
        Require(await Flatpak(FlatpakCommands.UninstallUnused(), "uninstall unused", TimeSpan.FromMinutes(20)));
        Report(AppsPhases.Removing, 90);
        if (app.Id != GamesId)
        {
            // Plex: its folder with the sign-in stays, so a reinstall comes back signed in.
            return;
        }

        // The saves stay, so a reinstall finds them.
        if (Directory.Exists(_paths.CoresDir))
        {
            Directory.Delete(_paths.CoresDir, recursive: true);
        }

        // The Games settings (the ROMs folder pick) go too. The folder itself stays: the launcher user owns it
        // and could not make it again until the next boot.
        if (Directory.Exists(_paths.ConfigDir))
        {
            foreach (var entry in new DirectoryInfo(_paths.ConfigDir).EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo dir)
                {
                    dir.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }
    }

    // The app id inside an "app/ID/ARCH/BRANCH" ref, or null.
    private static string? AppEmulatorRef(string reference)
    {
        var parts = reference.Split('/');
        return parts.Length == 4 && parts[0] == "app" && parts[1].Length > 0 ? parts[1] : null;
    }

    // ---- shared -------------------------------------------------------------------------

    private CancellationToken Cancel => CancellationToken.None;

    private async Task RunJobAsync(string kind, CatalogApp app, Func<Task> job, bool updating = false, bool restartLauncherAfter = false)
    {
        using var keepAlive = new CancellationTokenSource();
        var heartbeat = KeepAliveAsync(keepAlive.Token);
        var done = false;
        try
        {
            await job();
            done = true;
            _log($"couchbox-apps: {kind} done");
            if (restartLauncherAfter)
            {
                // The new app's screens open only when the launcher starts again. Until it is back the job is still running ("Finishing up"),
                // so no page says "ready" and lets the person back out to a Home that does not have the tile yet.
                SetStatus(new AppsJobStatus(AppsJobStates.Running, kind, app.Id, AppsPhases.Finishing, 100));
                await RestartLauncherAndWaitAsync();
            }

            SetStatus(new AppsJobStatus(AppsJobStates.Done, kind, app.Id, null, 100, null, _time.GetUtcNow()));
        }
        catch (Exception e)
        {
            // Only the kind of error, never its text: it could name a path.
            _log($"couchbox-apps: {kind} failed: {e.GetType().Name}");
            SetStatus(new AppsJobStatus(
                AppsJobStates.Failed,
                kind,
                app.Id,
                null,
                0,
                kind == AppsJobKinds.Install
                    ? (app.Id != GamesId ? (updating ? AppsSentences.CouldNotUpdateApp(app.Name!) : AppsSentences.CouldNotInstallApp(app.Name!)) : updating ? AppsSentences.CouldNotUpdate : AppsSentences.CouldNotInstall)
                    : (app.Id != GamesId ? AppsSentences.CouldNotRemoveApp(app.Name!) : AppsSentences.CouldNotRemove),
                _time.GetUtcNow()));
        }
        finally
        {
            await keepAlive.CancelAsync();
            await heartbeat;
            if (kind == AppsJobKinds.Install)
            {
                SweepStaging();
            }

            End();
        }
    }

    private const string LauncherUnit = "couchbox-launcher.service";

    // The launcher's main process id, or null when systemd does not say.
    private async Task<string?> LauncherPidAsync()
    {
        try
        {
            var shown = await _system.RunAsync("/usr/bin/systemctl", ["show", "--property=MainPID", "--value", LauncherUnit], TimeSpan.FromSeconds(10), Cancel);
            var pid = shown.Output.Trim();
            return shown.Ok && pid.Length > 0 ? pid : null;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Restarts the launcher right now and returns once the new one is answering on its port (a different process, so the old one can't be mistaken for it).
    /// It gives up after <see cref="AppsTimings.LauncherBackWindow"/> and says so in the log. Never throws.
    /// </summary>
    private async Task RestartLauncherAndWaitAsync()
    {
        try
        {
            var before = await LauncherPidAsync();
            var result = await _system.RunAsync("/usr/bin/systemctl", ["restart", "--no-block", LauncherUnit], TimeSpan.FromSeconds(30), Cancel);
            _log($"couchbox-apps: restart launcher exit={result.ExitCode}");
            if (!result.Ok)
            {
                return;
            }

            var began = _time.GetTimestamp();
            var sawDown = false;
            while (_time.GetElapsedTime(began) < _timings.LauncherBackWindow)
            {
                var up = await _system.IsOnlineAsync([("127.0.0.1", LauncherPort)], Cancel);
                sawDown |= !up;
                var now = await LauncherPidAsync();
                // A new process answering is the new launcher. When systemd gives no process id, a port that went away and came back is the same thing.
                if (up && (before is not null && now is not null && now != "0" ? now != before : sawDown))
                {
                    _log("couchbox-apps: launcher is back");
                    return;
                }

                await Task.Delay(_timings.LauncherBackPoll);
            }

            _log("couchbox-apps: launcher did not come back in time");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: restart launcher failed: {e.GetType().Name}");
        }
    }

    /// <summary>The port the launcher listens on (couchbox-launcher.service: ASPNETCORE_URLS).</summary>
    public const int LauncherPort = 8080;

    // Takes a new install back out after its screens would not download: the app, its programs and its record go (sign-ins and saves stay, as for Remove), and the screens folder if this job made it.
    private async Task UndoNewInstallAsync(CatalogApp app, bool packagesDirExisted)
    {
        try
        {
            await (app.IsPiece ? RemovePieceAsync(app) : RemoveAsync(app));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: could not fully undo the install: {e.GetType().Name}");
            // The record goes whatever else happened: the tile must not stay for an app that is not usable.
            var left = InstalledStore.Read(_paths).Where(a => a.Id != app.Id).ToList();
            InstalledStore.Write(_paths, left);
        }

        if (!packagesDirExisted)
        {
            TryDelete(Path.Combine(_paths.PackagesDir, app.Id!));
        }
    }

    // Once a minute while a job runs, so the overnight OS update never restarts the box in the middle.
    private async Task KeepAliveAsync(CancellationToken stop)
    {
        try
        {
            _system.TouchLastInput();
            using var timer = new PeriodicTimer(_timings.KeepAliveEvery);
            while (await timer.WaitForNextTickAsync(stop))
            {
                _system.TouchLastInput();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task<Network.CommandResult> Flatpak(string[] args, string step, TimeSpan timeout)
    {
        var result = await _system.RunAsync(FlatpakCommands.Binary, args, timeout, Cancel);
        _log($"couchbox-apps: step {step} exit={result.ExitCode}");
        if (!result.Ok)
        {
            foreach (var line in LastLines(result.Error + "\n" + result.Output))
            {
                _log($"couchbox-apps: step {step} output: {line}");
            }
        }

        return result;
    }

    /// <summary>The last few lines of a failed step, without progress lines, each at most 200 characters.</summary>
    public static IReadOnlyList<string> LastLines(string text) =>
        text.Split('\n')
            .Where(l => !l.Contains('\r') && !l.Contains('%'))
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .Select(l => l.Length > 200 ? l[..200] : l)
            .TakeLast(5)
            .ToList();

    private static void Require(Network.CommandResult result)
    {
        if (!result.Ok)
        {
            throw new InvalidOperationException("a step failed");
        }
    }

    private void ResetStaging()
    {
        SweepStaging();
        Directory.CreateDirectory(_paths.StagingDir);
        Chmod(_paths.StagingDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>The name of the folder inside a piece app's folder that Remove leaves alone (Home 1.0: the Home Assistant connection). The app's own Remove question deletes it.</summary>
    public const string KeepFolderName = "keep";

    // A piece app's folder goes with the app, except a real "keep" folder inside it (what the person said to keep when the Store asked).
    private void DeletePieceFolder(string dir)
    {
        var keep = Path.Combine(dir, KeepFolderName);
        if (!(Directory.Exists(keep) && IsRealDirectory(keep)))
        {
            TryDelete(dir);
            return;
        }

        try
        {
            foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if (entry.Name == KeepFolderName)
                {
                    continue;
                }

                if (entry is DirectoryInfo sub && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    sub.Delete(recursive: true);
                }
                else
                {
                    entry.Delete();
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void Chmod(string path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private void Report(string phase, int percent)
    {
        string? line = null;
        lock (_gate)
        {
            if (_status.Running)
            {
                // Never goes backwards while a job runs.
                _status = _status with { Phase = phase, Percent = Math.Max(_status.Percent, Math.Clamp(percent, 0, 99)) };
                var now = _time.GetUtcNow();
                if (phase != _loggedPhase || now - _loggedAt >= TimeSpan.FromSeconds(60))
                {
                    _loggedPhase = phase;
                    _loggedAt = now;
                    line = $"couchbox-apps: progress {phase} {_status.Percent}%";
                }
            }
        }

        if (line is not null)
        {
            _log(line);
        }
    }

    private void SetStatus(AppsJobStatus status)
    {
        lock (_gate)
        {
            _status = status;
        }
    }

    // One job at a time: a flag in this process and a lock file for anything else that might try.
    private bool TryBegin()
    {
        lock (_gate)
        {
            if (_busy)
            {
                return false;
            }

            try
            {
                Directory.CreateDirectory(_paths.RunDir);
                _lock = new FileStream(_paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }

            _busy = true;
            return true;
        }
    }

    private void End()
    {
        lock (_gate)
        {
            _lock?.Dispose();
            _lock = null;
            _busy = false;
        }
    }
}
