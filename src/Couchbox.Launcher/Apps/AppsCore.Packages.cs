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

        Report(AppsPhases.Installing, from + (int)((to - from) * 0.9));
        var idDir = Path.Combine(_paths.PackagesDir, id);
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

        PrunePackages(idDir, manifest.Version);
        _log($"couchbox-apps: app piece {id} {manifest.Version} installed");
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
    /// Restarts the launcher (a few seconds; the box does not restart) so it opens the app pieces now on disk. Refused while a job runs.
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
