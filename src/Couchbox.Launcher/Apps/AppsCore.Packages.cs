using Couchbox.Launcher.Apps.Host;
using Couchbox.Launcher.Updates;

namespace Couchbox.Launcher.Apps;

public sealed partial class AppsCore
{
    private const int PackageKeep = 2;

    private Func<SemVer>? _couchbox;

    /// <summary>The Couchbox version this helper belongs to (tests set it; the real one reads the image's version file).</summary>
    public void UseCouchboxVersion(Func<SemVer> version) => _couchbox = version;

    private SemVer CouchboxVersion => (_couchbox ?? (() => VersionInfo.Read(UpdatePaths.Default)))();

    /// <summary>
    /// "Go back to the stable version" (0.6.66): the app is installed with a newer copy than the stable one the list names (a beta build). The stable
    /// copy is put back if it is not on the box (it normally is: the last two versions are kept), every newer installed copy goes, and the launcher
    /// restarts to open the stable one. The app's saved settings (its state folder) and its record are not touched.
    /// </summary>
    public AppsResult StartReturnToStable(string? id)
    {
        var app = Resolve(id);
        if (app is null || !app.IsPiece || app.Package is not { Downloadable: true } package
            || AppManifest.ParseVersion(package.Version) is not { } stable
            || !InstalledStore.IsInstalled(_paths, app.Id!)
            || AppPackages.BestOnDisk(_paths, app.Id!, AppApi.Supported) is not { } best || best <= stable)
        {
            return AppsResult.Fail(AppsCodes.Invalid, "Unknown request.");
        }

        if (!TryBegin())
        {
            return AppsResult.Fail(AppsCodes.Busy, AppsSentences.Busy);
        }

        SetStatus(new AppsJobStatus(AppsJobStates.Running, AppsJobKinds.Install, app.Id, AppsPhases.Downloading, 0));
        Work = Task.Run(() => RunJobAsync(AppsJobKinds.Install, app, async () =>
        {
            var have = AppHost.Discover(_paths).Any(c => c.Manifest.Id == app.Id && c.Manifest.ParsedVersion == stable
                && AppApi.Supported.Contains(c.Manifest.Compat) && AppHost.FilesMatch(c, out _));
            if (!have)
            {
                if (!await _system.IsOnlineAsync([Endpoint(package.Url!)], Cancel))
                {
                    throw new IOException("no network");
                }

                await InstallPackageAsync(app, new PackageOffer(app.Id!, app.Name!, package.Version!, package.NoteList, PackageStatus.Update, package.NeedsCouchbox), 0, 90);
            }

            var state = new AppState(_paths);
            foreach (var newer in AppHost.Discover(_paths).Where(c => c.Manifest.Id == app.Id && c.Source == AppSource.Installed && c.Manifest.ParsedVersion > stable).ToList())
            {
                TryDelete(newer.Dir);
                state.Clear(app.Id!, newer.Manifest.Version!);
            }

            state.ResetTrial(app.Id!);
            Report(AppsPhases.Installing, 95);
            _log($"couchbox-apps: {app.Id} is back on the stable version {package.Version}");
        }, updating: true, restartLauncherAfter: true));
        return AppsResult.Success(Status);
    }

    /// <summary>Turns "Include beta apps" on or off (the launcher asks, after its own PIN check). It lives on the data partition.</summary>
    public AppsResult SetIncludeBeta(bool on)
    {
        try
        {
            BetaSwitch.Set(_paths, on);
            _log($"couchbox-apps: include beta apps is {(on ? "on" : "off")}");
            return AppsResult.Success(Status);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return AppsResult.Fail(AppsCodes.Failed, "Something went wrong.");
        }
    }

    private static (string Host, int Port) Endpoint(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? (uri.Host, uri.Port) : ("localhost", 0);

    /// <summary>The app piece to install for this app now, or null (nothing newer, or it needs a newer Couchbox first).</summary>
    private PackageOffer? PackageToInstall(CatalogApp app) =>
        AppPackages.Evaluate(app, _paths, AppApi.Supported, CouchboxVersion) is { Status: PackageStatus.Update } offer ? offer : null;

    /// <summary>
    /// Downloads the app piece, checks its checksum and every file in it, and puts it in PACKAGES/ID/VERSION in one rename.
    /// Anything wrong throws and leaves what was there. The newest <see cref="PackageKeep"/> versions are kept (the one in use and the one before).
    /// </summary>
    private async Task InstallPackageAsync(CatalogApp app, PackageOffer offer, int from, int to)
    {
        var package = app.Package!;
        var id = app.Id!;
        var work = Path.Combine(_paths.StagingDir, "package");
        if (Directory.Exists(work))
        {
            Directory.Delete(work, recursive: true);
        }

        Directory.CreateDirectory(work);
        var archive = Path.Combine(work, "piece.tar.gz");
        _log("couchbox-apps: step download app piece");
        await _system.DownloadAsync(
            package.Url!,
            archive,
            package.Size,
            bytes => Report(AppsPhases.Downloading, from + (int)((to - from) * 0.7 * Math.Min(1.0, (double)bytes / package.Size))),
            Cancel);

        Report(AppsPhases.Checking, from + (int)((to - from) * 0.75));
        if (new FileInfo(archive).Length != package.Size || !Same(await _system.Sha256Async(archive, Cancel), package.Sha256!))
        {
            throw new InvalidDataException("app piece did not match");
        }

        var unpacked = Path.Combine(work, "files");
        Directory.CreateDirectory(unpacked);
        var tar = await _system.RunAsync("/usr/bin/bsdtar", ["-xf", archive, "-C", unpacked, "--no-same-owner", "--no-same-permissions"], TimeSpan.FromMinutes(2), Cancel);
        _log($"couchbox-apps: step extract app piece exit={tar.ExitCode}");
        if (!tar.Ok)
        {
            throw new InvalidDataException("could not unpack app piece");
        }

        // What is inside must be what the list promised: same app, same version, an API number this Couchbox runs, every file as it says.
        var manifest = AppManifest.Read(unpacked) ?? throw new InvalidDataException("app piece has no usable manifest");
        if (manifest.Id != id || manifest.Version != package.Version || manifest.Compat != package.Compat
            || !AppApi.Supported.Contains(manifest.Compat))
        {
            throw new InvalidDataException("app piece is not the one listed");
        }

        var names = Directory.EnumerateFileSystemEntries(unpacked).Select(Path.GetFileName).ToHashSet();
        if (names.Count != manifest.Files!.Count + 1 || manifest.Files.Any(f => !names.Contains(f.Name)))
        {
            throw new InvalidDataException("app piece has other files than its manifest lists");
        }

        if (!AppHost.FilesMatch(new AppCandidate(manifest, unpacked, AppSource.Installed), out _))
        {
            throw new InvalidDataException("app piece files do not match their checksums");
        }

        // Programs the piece names (a standalone emulator) go in first: if one cannot be installed the piece is not, and the old version stays.
        var idDir = Path.Combine(_paths.PackagesDir, id);
        var undo = new List<Func<Task>>();
        var commit = new List<Action>();
        List<InstalledEmulator> emulators;
        try
        {
            emulators = await InstallEmulatorsAsync(manifest, package.Url!.StartsWith("http://", StringComparison.OrdinalIgnoreCase), undo, commit, from, to);
            Report(AppsPhases.Installing, from + (int)((to - from) * 0.9));
            var final = Path.Combine(idDir, manifest.Version);
            Directory.CreateDirectory(idDir);
            foreach (var path in Directory.EnumerateFiles(unpacked))
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }

            File.SetUnixFileMode(unpacked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            if (Directory.Exists(final))
            {
                // The same version again (it was damaged or set aside): the old folder goes first, the new one takes its place in one rename.
                var aside = final + ".old";
                if (Directory.Exists(aside))
                {
                    Directory.Delete(aside, recursive: true);
                }

                Directory.Move(final, aside);
                try
                {
                    Directory.Move(unpacked, final);
                }
                catch
                {
                    Directory.Move(aside, final);
                    throw;
                }

                Directory.Delete(aside, recursive: true);
            }
            else
            {
                Directory.Move(unpacked, final);
            }

            RecordEmulators(id, emulators);
        }
        catch
        {
            for (var i = undo.Count - 1; i >= 0; i--)
            {
                try
                {
                    await undo[i]();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log($"couchbox-apps: could not undo an emulator step: {e.GetType().Name}");
                }
            }

            throw;
        }

        foreach (var done in commit)
        {
            done();
        }

        // A fresh copy of a version that had been set aside starts clean: its old mark and trial count must not follow it.
        var freshState = new AppState(_paths);
        freshState.Clear(id, manifest.Version);
        if (freshState.Proven(id) != manifest.Version)
        {
            freshState.ResetTrial(id);
        }

        PrunePackages(idDir, manifest.Version);
        _log($"couchbox-apps: app piece {id} {manifest.Version} installed");
    }

    private static readonly UnixFileMode EmulatorDirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    /// <summary>
    /// Installs the emulators a piece names for this box's architecture (the piece's app.json, checked against its files before this runs).
    /// Each step that changes the box adds its way back to <paramref name="undo"/>; what only cleans up afterwards goes to <paramref name="commit"/>.
    /// An emulator that is already there at the same commit or checksum is left alone (nothing is downloaded again).
    /// </summary>
    private async Task<List<InstalledEmulator>> InstallEmulatorsAsync(AppManifest manifest, bool allowHttp, List<Func<Task>> undo, List<Action> commit, int from, int to)
    {
        var done = new List<InstalledEmulator>();
        var wanted = manifest.EmulatorList.Where(e => e.SupportsArch(_system.Arch)).ToList();
        if (wanted.Count == 0)
        {
            return done;
        }

        if (manifest.EmulatorList.Any(e => !e.IsValid(allowHttp)))
        {
            throw new InvalidDataException("an emulator in the app piece is not allowed");
        }

        // Room is only needed for what is not on the box yet.
        var missing = new List<AppEmulator>();
        foreach (var emulator in wanted)
        {
            if (!await EmulatorPresentAsync(emulator))
            {
                missing.Add(emulator);
            }
        }

        var (free, total) = _system.DiskSpace(_paths.DataDir);
        if (missing.Count > 0 && !AppsSpace.EnoughRoom(free, total, missing.Sum(e => e.NeedBytes)))
        {
            throw new IOException("not enough room for the emulator");
        }

        var known = InstalledStore.Read(_paths).FirstOrDefault(a => a.Id == manifest.Id)?.Emulators ?? [];
        var number = 0;
        foreach (var emulator in wanted)
        {
            number++;
            var step = from + (int)((to - from) * 0.5 * number / wanted.Count);
            _log($"couchbox-apps: step emulator {emulator.Id}");
            if (emulator.IsFlatpak)
            {
                done.Add(await InstallFlatpakEmulatorAsync(emulator, undo, step));
            }
            else
            {
                done.Add(await InstallPayloadEmulatorAsync(emulator, known, undo, commit, step));
            }
        }

        return done;
    }

    // True when the emulator is already on the box (the flatpak is installed, or the payload folder holds this very file).
    private async Task<bool> EmulatorPresentAsync(AppEmulator emulator)
    {
        if (emulator.IsFlatpak)
        {
            return (await Flatpak(FlatpakCommands.Info(emulator.AppId!), "info emulator", TimeSpan.FromMinutes(5))).Ok;
        }

        var marker = Path.Combine(_paths.EmulatorDir(emulator.Id!), ".payload-sha256");
        return emulator.PayloadFor(_system.Arch) is { } payload && File.Exists(marker) && Same(File.ReadAllText(marker).Trim(), payload.Sha256!);
    }

    /// <summary>
    /// The piece of this app the launcher would run now (newest that fits this Couchbox, in the image or installed; an installed one that was
    /// set aside or does not match its checksums is skipped), or null. Reinstalling the app brings back the emulators this piece names.
    /// </summary>
    private AppManifest? PieceInUse(string id)
    {
        var state = new AppState(_paths);
        foreach (var candidate in AppHost.Order(AppHost.Discover(_paths).Where(c => c.Manifest.Id == id), AppApi.Supported))
        {
            if (candidate.Source == AppSource.Installed
                && (state.IsSetAside(id, candidate.Manifest.Version!) || !AppHost.FilesMatch(candidate, out _)))
            {
                continue;
            }

            return candidate.Manifest;
        }

        return null;
    }

    /// <summary>
    /// Installing the app (no newer piece to install): the emulators the piece already on the box names go in first, then the app itself.
    /// If anything fails, the emulators this job added go again, like a piece install. One that was already there stays and is not fetched again.
    /// </summary>
    private async Task InstallWithPieceEmulatorsAsync(CatalogApp app)
    {
        var undo = new List<Func<Task>>();
        var commit = new List<Action>();
        try
        {
            var emulators = new List<InstalledEmulator>();
            if (PieceInUse(app.Id!) is { } piece && piece.EmulatorList.Count > 0)
            {
                emulators = await InstallEmulatorsAsync(piece, false, undo, commit, 0, 98);
            }

            await InstallAsync(app);
            RecordEmulators(app.Id!, emulators);
        }
        catch
        {
            for (var i = undo.Count - 1; i >= 0; i--)
            {
                try
                {
                    await undo[i]();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log($"couchbox-apps: could not undo an emulator step: {e.GetType().Name}");
                }
            }

            throw;
        }

        foreach (var done in commit)
        {
            done();
        }
    }

    /// <summary>
    /// Installing a piece app again after a Remove (its piece is still on the box and the list has nothing newer): its folders, the program the piece
    /// names, then the record. If the program cannot be had, what this job added goes again and the app is not recorded.
    /// </summary>
    private async Task InstallPieceFromDiskAsync(CatalogApp app, string version)
    {
        var undo = new List<Func<Task>>();
        var commit = new List<Action>();
        try
        {
            Report(AppsPhases.SettingUp, 5);
            _log("couchbox-apps: step set up (the app piece is already on this box)");
            await SetUpPieceFoldersAsync(app);
            var piece = PieceInUse(app.Id!) ?? throw new InvalidDataException("no usable app piece on the box");
            var allowHttp = app.Package?.Url?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true;
            var emulators = await InstallEmulatorsAsync(piece, allowHttp, undo, commit, 5, 98);
            var others = InstalledStore.Read(_paths).Where(a => a.Id != app.Id).ToList();
            others.Add(new InstalledApp(app.Id!, version, app.Kind!, string.Empty, string.Empty, [], _time.GetUtcNow()));
            InstalledStore.Write(_paths, others);
            RecordEmulators(app.Id!, emulators);
        }
        catch
        {
            for (var i = undo.Count - 1; i >= 0; i--)
            {
                try
                {
                    await undo[i]();
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    _log($"couchbox-apps: could not undo an emulator step: {e.GetType().Name}");
                }
            }

            throw;
        }

        foreach (var done in commit)
        {
            done();
        }
    }

    private async Task<InstalledEmulator> InstallFlatpakEmulatorAsync(AppEmulator emulator, List<Func<Task>> undo, int percent)
    {
        var appId = emulator.AppId!;
        Report(AppsPhases.Installing, percent);
        Require(await Flatpak(FlatpakCommands.RemoteAdd(_paths.RepoFile), "remote-add", TimeSpan.FromMinutes(20)));
        var there = (await Flatpak(FlatpakCommands.Info(appId), "info emulator", TimeSpan.FromMinutes(5))).Ok;
        if (!there)
        {
            undo.Add(async () =>
            {
                var gone = await _system.RunAsync(FlatpakCommands.Binary, FlatpakCommands.Uninstall(appId), TimeSpan.FromMinutes(10), CancellationToken.None);
                _log($"couchbox-apps: step undo emulator exit={gone.ExitCode}");
            });
            var first = await Flatpak(FlatpakCommands.Install(emulator.Remote!, emulator.Ref!), "install emulator", _timings.FlatpakTimeout);
            if (!first.Ok)
            {
                Require(await Flatpak(FlatpakCommands.Install(emulator.Remote!, emulator.Ref!, noStaticDeltas: true), "install emulator retry without deltas", _timings.FlatpakTimeout));
            }
        }

        var update = await Flatpak(FlatpakCommands.UpdateToCommit(emulator.Commit!, appId), "update emulator to the tested version", _timings.FlatpakTimeout);
        if (!update.Ok)
        {
            update = await Flatpak(FlatpakCommands.UpdateToCommit(emulator.Commit!, appId, noStaticDeltas: true), "update emulator retry without deltas", _timings.FlatpakTimeout);
        }

        Require(update);
        var info = await Flatpak(FlatpakCommands.InfoCommit(appId), "info emulator", TimeSpan.FromMinutes(5));
        if (!info.Ok || !Same(info.Output.Trim(), emulator.Commit!))
        {
            throw new InvalidDataException("installed emulator is not the tested one");
        }

        return new InstalledEmulator(emulator.Id!, AppEmulator.FlatpakKind, emulator.Ref, emulator.Commit);
    }

    private async Task<InstalledEmulator> InstallPayloadEmulatorAsync(AppEmulator emulator, List<InstalledEmulator> known, List<Func<Task>> undo, List<Action> commit, int percent)
    {
        var payload = emulator.PayloadFor(_system.Arch)!;
        var final = _paths.EmulatorDir(emulator.Id!);
        // Already there from this very file: nothing to fetch again.
        var marker = Path.Combine(final, ".payload-sha256");
        if (Directory.Exists(final) && File.Exists(marker) && Same(File.ReadAllText(marker).Trim(), payload.Sha256!))
        {
            _log("couchbox-apps: emulator already there");
            return new InstalledEmulator(emulator.Id!, AppEmulator.PayloadKind, null, payload.Sha256);
        }

        var work = Path.Combine(_paths.StagingDir, "emulator-" + emulator.Id);
        if (Directory.Exists(work))
        {
            Directory.Delete(work, recursive: true);
        }

        Directory.CreateDirectory(work);
        var archive = Path.Combine(work, "payload.tgz");
        Report(AppsPhases.Downloading, percent);
        await _system.DownloadAsync(payload.Url!, archive, payload.Size, _ => { }, Cancel);
        if (new FileInfo(archive).Length != payload.Size || !Same(await _system.Sha256Async(archive, Cancel), payload.Sha256!))
        {
            throw new InvalidDataException("the emulator download did not match");
        }

        var staged = Path.Combine(work, "files");
        Directory.CreateDirectory(staged);
        Chmod(staged, EmulatorDirMode);
        SystemArchive.Extract(archive, payload.Prefix, payload.Files!, staged, emulator.NeedBytes > 0 ? emulator.NeedBytes : 2L * 1024 * 1024 * 1024);
        foreach (var file in payload.Files!)
        {
            var path = Path.Combine(staged, file.Name!);
            if (!Same(await _system.Sha256Async(path, Cancel), file.Sha256!))
            {
                throw new InvalidDataException("an emulator file did not match");
            }

            Chmod(path, file.Executable ? EmulatorDirMode : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        }

        foreach (var dir in Directory.EnumerateDirectories(staged, "*", SearchOption.AllDirectories))
        {
            Chmod(dir, EmulatorDirMode);
        }

        File.WriteAllText(Path.Combine(staged, ".payload-sha256"), payload.Sha256 + "\n");
        Report(AppsPhases.Installing, percent + 1);
        Directory.CreateDirectory(_paths.EmulatorsDir);
        Chmod(_paths.EmulatorsDir, EmulatorDirMode);
        var aside = final + ".old";
        if (Directory.Exists(aside))
        {
            Directory.Delete(aside, recursive: true);
        }

        var hadOld = Directory.Exists(final);
        if (hadOld)
        {
            Directory.Move(final, aside);
        }

        undo.Add(() =>
        {
            if (Directory.Exists(final))
            {
                Directory.Delete(final, recursive: true);
            }

            if (hadOld && Directory.Exists(aside))
            {
                Directory.Move(aside, final);
            }

            return Task.CompletedTask;
        });
        Directory.Move(staged, final);
        commit.Add(() => TryDelete(aside));
        commit.Add(() => TryDelete(work));
        return new InstalledEmulator(emulator.Id!, AppEmulator.PayloadKind, null, payload.Sha256);
    }

    // The record of what the helper installed for the app, so removing the app takes it away. A piece that names none changes nothing.
    private void RecordEmulators(string id, List<InstalledEmulator> installed)
    {
        if (installed.Count == 0)
        {
            return;
        }

        var apps = InstalledStore.Read(_paths);
        var at = apps.FindIndex(a => a.Id == id);
        if (at < 0)
        {
            return;
        }

        var merged = (apps[at].Emulators ?? []).Where(e => installed.All(n => n.Id != e.Id)).Concat(installed).ToList();
        apps[at] = apps[at] with { Emulators = merged };
        InstalledStore.Write(_paths, apps);
    }

    // Keeps the newest few versions; never the one just installed, never anything newer than it.
    private void PrunePackages(string idDir, string justInstalled)
    {
        try
        {
            var versions = Directory.EnumerateDirectories(idDir)
                .Select(d => (Dir: d, Version: AppManifest.ParseVersion(Path.GetFileName(d))))
                .Where(x => x.Version is not null)
                .OrderByDescending(x => x.Version)
                .ToList();
            foreach (var old in versions.Skip(PackageKeep).Where(x => Path.GetFileName(x.Dir) != justInstalled))
            {
                Directory.Delete(old.Dir, recursive: true);
            }

            foreach (var leftover in Directory.EnumerateDirectories(idDir, "*.old"))
            {
                Directory.Delete(leftover, recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"couchbox-apps: could not tidy old app pieces: {e.GetType().Name}");
        }
    }

    /// <summary>
    /// Restarts the whole box (a clean <c>systemctl reboot</c>, so the shutdown hooks run, including the SATA quiesce).
    /// Refused while any job runs: an app install or removal here, or an OS update or Install to this PC (their lock file is held,
    /// or an update was just requested). The answer goes out first, then the restart. After a successful reboot request the box
    /// stays "busy" so nothing else starts while it goes down.
    /// </summary>
    public AppsResult RebootBox()
    {
        if (!TryBegin())
        {
            return AppsResult.Fail(AppsCodes.Busy, AppsSentences.RestartBusy);
        }

        if (OsUpdateRunning())
        {
            End();
            return AppsResult.Fail(AppsCodes.Busy, AppsSentences.RestartBusy);
        }

        Work = Task.Run(async () =>
        {
            var ok = false;
            try
            {
                await Task.Delay(_timings.RestartAnswerFirst);
                var result = await _system.RunAsync("/usr/bin/systemctl", ["reboot", "--no-block"], TimeSpan.FromSeconds(30), CancellationToken.None);
                _log($"couchbox-apps: reboot exit={result.ExitCode}");
                ok = result.ExitCode == 0;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-apps: reboot failed: {e.GetType().Name}");
            }
            finally
            {
                if (!ok)
                {
                    End();
                }
            }
        });
        return AppsResult.Success(Status);
    }

    // True while the root updater (or Install to this PC) holds the update lock, or an update has been asked for and not yet started.
    private bool OsUpdateRunning()
    {
        try
        {
            if (File.Exists(_paths.UpdateRequestFile))
            {
                return true;
            }

            if (!File.Exists(_paths.UpdateLockFile))
            {
                return false;
            }

            using var probe = new FileStream(_paths.UpdateLockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Can't tell: refuse rather than risk cutting an update short.
            return true;
        }
    }

    /// <summary>
    /// Restarts the launcher (a few seconds; the box does not restart) so it opens the app pieces now on disk. Refused while a job runs.
    /// An install does its own restart and waits for it (see RestartLauncherAndWaitAsync); this one is for the launcher asking for itself.
    /// The answer goes out first, then the restart.
    /// </summary>
    public AppsResult RestartLauncher()
    {
        if (!TryBegin())
        {
            return AppsResult.Fail(AppsCodes.Busy, AppsSentences.Busy);
        }

        Work = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1.5));
                var result = await _system.RunAsync("/usr/bin/systemctl", ["restart", "--no-block", "couchbox-launcher.service"], TimeSpan.FromSeconds(30), CancellationToken.None);
                _log($"couchbox-apps: restart launcher exit={result.ExitCode}");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-apps: restart launcher failed: {e.GetType().Name}");
            }
            finally
            {
                End();
            }
        });
        return AppsResult.Success(Status);
    }
}
