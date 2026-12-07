using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

namespace Couchbox.Launcher.Apps;

/// <summary>The unit of a system app. The helper writes it itself; no unit text ever comes from the feed.</summary>
public static class SystemUnit
{
    public const string Binary = "/usr/bin/systemctl";

    public static string UnitName(string id) => $"couchbox-app-{id}.service";

    public static string AppDir(AppsPaths paths, string id) => Path.Combine(paths.SystemDir, id, "app");

    public static string StateDir(AppsPaths paths, string id) => Path.Combine(paths.SystemDir, id, "state");

    public static string RunDir(string id) => $"/run/couchbox-app-{id}";

    public static string UnitFile(AppsPaths paths, string id) => Path.Combine(paths.UnitDir, UnitName(id));

    /// <summary>{state}, {run} and {app} become paths. The arguments were checked when the catalog was read.</summary>
    public static string Expand(string arg, AppsPaths paths, string id) =>
        arg.Replace("{state}", StateDir(paths, id), StringComparison.Ordinal)
           .Replace("{run}", RunDir(id), StringComparison.Ordinal)
           .Replace("{app}", AppDir(paths, id), StringComparison.Ordinal);

    /// <summary>One word for ExecStart: in double quotes, with the characters systemd treats specially escaped.</summary>
    public static string Quote(string word) =>
        "\"" + word.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
                   .Replace("%", "%%", StringComparison.Ordinal).Replace("$", "$$", StringComparison.Ordinal) + "\"";

    private static string PlainName(string name)
    {
        var text = new string(name.Select(c => c is >= ' ' and <= '~' && c != '%' && c != '$' ? c : ' ').ToArray()).Trim();
        return text.Length == 0 ? "app" : text;
    }

    /// <summary>
    /// No wait for the network to be online (that made the 0.6.7 mounts hang): only network.target and the data
    /// partition. It has no [Install] section: it lives in /run and couchbox-system-apps starts it at every boot.
    /// </summary>
    public static string Build(AppsPaths paths, string id, string name, string exec, IReadOnlyList<string> args)
    {
        var line = new StringBuilder(Path.Combine(AppDir(paths, id), exec));
        foreach (var arg in args)
        {
            line.Append(' ').Append(Quote(Expand(arg, paths, id)));
        }

        return string.Join('\n',
            "[Unit]",
            $"Description=Couchbox app {PlainName(name)}",
            "After=network.target var-lib-couchbox.mount",
            "RequiresMountsFor=/var/lib/couchbox",
            string.Empty,
            "[Service]",
            "Type=simple",
            $"ExecStart={line}",
            "Restart=on-failure",
            "RestartSec=5",
            $"RuntimeDirectory=couchbox-app-{id}",
            "User=root",
            string.Empty);
    }
}

/// <summary>Unpacks only the files a catalog entry lists out of a .tar.gz, with no outside tools.</summary>
public static class SystemArchive
{
    /// <summary>
    /// Entries are matched by their exact name (prefix + listed name), so nothing in the archive can choose where a
    /// file lands. Only regular files are taken; a listed file that is a link or anything else is an error, and so
    /// is one that appears twice or not at all. Everything else in the archive is skipped. Hashes are checked by the caller.
    /// </summary>
    public static void Extract(string archive, string? prefix, IReadOnlyCollection<SystemFile> files, string destination, long maxBytes)
    {
        var wanted = files.ToDictionary(f => (prefix ?? string.Empty) + f.Name, f => f);
        var done = new HashSet<string>();
        long total = 0;
        using var input = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress);
        using var tar = new TarReader(input);
        while (tar.GetNextEntry(copyData: false) is { } entry)
        {
            var name = entry.Name.StartsWith("./", StringComparison.Ordinal) ? entry.Name[2..] : entry.Name;
            if (!wanted.TryGetValue(name, out var file))
            {
                continue;
            }

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null
                || !done.Add(name))
            {
                throw new InvalidDataException("a listed file is not a plain file");
            }

            var target = Path.Combine(destination, file.Name!);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = entry.DataStream.Read(buffer, 0, buffer.Length)) > 0)
            {
                total += read;
                if (total > maxBytes)
                {
                    throw new InvalidDataException("the archive unpacks to more than it should");
                }

                output.Write(buffer, 0, read);
            }
        }

        if (done.Count != wanted.Count)
        {
            throw new InvalidDataException("a listed file is missing from the archive");
        }
    }
}

public sealed partial class AppsCore
{
    private const UnixFileMode DirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const UnixFileMode ExecMode = DirMode;

    private const UnixFileMode PlainMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private const UnixFileMode PrivateDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // ---- install ------------------------------------------------------------------------

    private async Task InstallSystemAsync(CatalogApp app)
    {
        var id = app.Id!;
        var sys = app.System!;
        var payload = sys.PayloadFor(_system.Arch)!;
        var service = sys.Service!;
        var root = Path.Combine(_paths.SystemDir, id);
        var appDir = SystemUnit.AppDir(_paths, id);
        var staged = Path.Combine(_paths.StagingDir, "app");
        var previous = Path.Combine(_paths.StagingDir, "previous");
        var rootExisted = Directory.Exists(root);
        var previousEntry = InstalledStore.Read(_paths).FirstOrDefault(a => a.Id == id);
        var movedPrevious = false;
        var placed = false;
        try
        {
            ResetStaging();
            var archive = Path.Combine(_paths.StagingDir, "payload.tgz");
            _log("couchbox-apps: step download");
            await _system.DownloadAsync(
                payload.Url!,
                archive,
                payload.Size,
                bytes => Report(AppsPhases.Downloading, (int)(DownloadEnd * Math.Min(1.0, (double)bytes / payload.Size))),
                Cancel);

            Report(AppsPhases.Checking, DownloadEnd);
            if (new FileInfo(archive).Length != payload.Size || !Same(await _system.Sha256Async(archive, Cancel), payload.Sha256!))
            {
                throw new InvalidDataException("the download did not match");
            }

            Report(AppsPhases.Installing, CheckEnd);
            Directory.CreateDirectory(staged);
            Chmod(staged, DirMode);
            _log("couchbox-apps: step extract");
            SystemArchive.Extract(archive, payload.Prefix, payload.Files!, staged, app.NeedBytes > 0 ? app.NeedBytes : 2L * 1024 * 1024 * 1024);
            foreach (var file in payload.Files!)
            {
                var path = Path.Combine(staged, file.Name!);
                if (!Same(await _system.Sha256Async(path, Cancel), file.Sha256!))
                {
                    throw new InvalidDataException("a file did not match");
                }

                Chmod(path, file.Executable ? ExecMode : PlainMode);
            }

            foreach (var dir in Directory.EnumerateDirectories(staged, "*", SearchOption.AllDirectories))
            {
                Chmod(dir, DirMode);
            }

            File.Delete(archive);

            // From here on the box changes, and any failure puts it back.
            Report(AppsPhases.Installing, 60);
            Directory.CreateDirectory(_paths.SystemDir);
            Chmod(_paths.SystemDir, DirMode);
            Directory.CreateDirectory(root);
            Chmod(root, DirMode);
            var stateDir = SystemUnit.StateDir(_paths, id);
            Directory.CreateDirectory(stateDir);
            Chmod(stateDir, PrivateDir);
            if (Directory.Exists(appDir))
            {
                Directory.Move(appDir, previous);
                movedPrevious = true;
            }

            Directory.Move(staged, appDir);
            placed = true;

            Report(AppsPhases.Starting, 80);
            if (id == TailscaleHelper.AppId)
            {
                await Tailscale.EnsureTunAsync();
            }

            var args = service.Args ?? [];
            WriteUnit(id, app.Name!, service.Exec!, args);
            await SystemctlAsync(["daemon-reload"], "daemon-reload", required: true);
            Report(AppsPhases.Starting, 85);
            await SystemctlAsync(["restart", SystemUnit.UnitName(id)], "start", required: true);
            if (!await StaysRunningAsync(id))
            {
                throw new InvalidOperationException("the new version did not start");
            }

            Report(AppsPhases.SettingUp, 98);
            var apps = InstalledStore.Read(_paths).Where(a => a.Id != id).ToList();
            apps.Add(new InstalledApp(
                id,
                sys.Version!,
                app.Kind!,
                string.Empty,
                string.Empty,
                [],
                _time.GetUtcNow(),
                _system.Arch,
                payload.Files!.Select(f => new InstalledFile(f.Name!, f.Sha256!, f.Executable)).ToList(),
                app.Name,
                service.Exec,
                args.ToList()));
            InstalledStore.Write(_paths, apps);
            if (id == TailscaleHelper.AppId)
            {
                await Tailscale.RefreshFirewallAsync();
            }
        }
        catch
        {
            await UndoSystemInstallAsync(id, root, appDir, previous, previousEntry, rootExisted, movedPrevious, placed);
            throw;
        }
    }

    // Put the box back as it was: the old version (if there was one) back in place and running, or nothing at all.
    private async Task UndoSystemInstallAsync(string id, string root, string appDir, string previous, InstalledApp? before, bool rootExisted, bool movedPrevious, bool placed)
    {
        try
        {
            if (!placed && !movedPrevious)
            {
                // Nothing on the running side changed, so a version that is running is not touched at all.
                if (!rootExisted)
                {
                    TryDelete(root);
                }

                return;
            }

            if (placed)
            {
                TryDelete(appDir);
            }

            if (movedPrevious)
            {
                Directory.Move(previous, appDir);
            }

            if (before?.Exec is not null && before.Name is not null)
            {
                // The old version carries on (or comes back).
                WriteUnit(id, before.Name, before.Exec, before.Args ?? []);
                await SystemctlAsync(["daemon-reload"], "undo daemon-reload", required: false);
                await SystemctlAsync(["restart", SystemUnit.UnitName(id)], "undo start", required: false);
            }
            else
            {
                await SystemctlAsync(["stop", SystemUnit.UnitName(id)], "undo stop", required: false);
                TryDeleteFile(SystemUnit.UnitFile(_paths, id));
                await SystemctlAsync(["daemon-reload"], "undo daemon-reload", required: false);
                if (!rootExisted)
                {
                    TryDelete(root);
                }
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"couchbox-apps: step undo failed: {e.GetType().Name}");
        }
    }

    private void WriteUnit(string id, string name, string exec, IReadOnlyList<string> args)
    {
        Directory.CreateDirectory(_paths.UnitDir);
        Network.AtomicFile.Write(SystemUnit.UnitFile(_paths, id), SystemUnit.Build(_paths, id, name, exec, args), PlainMode);
    }

    private async Task SystemctlAsync(string[] args, string step, bool required)
    {
        var result = await _system.RunAsync(SystemUnit.Binary, args, TimeSpan.FromSeconds(60), Cancel);
        _log($"couchbox-apps: step {step} exit={result.ExitCode}");
        if (required)
        {
            Require(result);
        }
    }

    // Running within the window, and still running when the settle time is over.
    private async Task<bool> StaysRunningAsync(string id)
    {
        var deadline = DateTimeOffset.UtcNow + _timings.SystemStartWindow;
        DateTimeOffset? since = null;
        while (true)
        {
            var result = await _system.RunAsync(SystemUnit.Binary, ["is-active", SystemUnit.UnitName(id)], TimeSpan.FromSeconds(20), Cancel);
            if (result.Ok)
            {
                since ??= DateTimeOffset.UtcNow;
                if (DateTimeOffset.UtcNow - since >= _timings.SystemSettle)
                {
                    return true;
                }
            }
            else
            {
                since = null;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(_timings.SystemPoll);
        }
    }

    // ---- remove -------------------------------------------------------------------------

    // Every step can be done again, so a Remove that failed half way can simply be tried again. The entry goes last.
    private async Task RemoveSystemAsync(CatalogApp app)
    {
        var id = app.Id!;
        Report(AppsPhases.Removing, 10);
        if (id == TailscaleHelper.AppId)
        {
            // Sign out as well as we can, stop a sign-in that is waiting, and close the web door. None of it can fail the Remove.
            await Tailscale.BeforeRemoveAsync();
        }

        await SystemctlAsync(["stop", SystemUnit.UnitName(id)], "stop", required: false);
        Report(AppsPhases.Removing, 40);
        var unit = SystemUnit.UnitFile(_paths, id);
        if (File.Exists(unit))
        {
            File.Delete(unit);
        }

        await SystemctlAsync(["daemon-reload"], "daemon-reload", required: true);
        Report(AppsPhases.Removing, 60);
        var root = Path.Combine(_paths.SystemDir, id);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        Report(AppsPhases.Removing, 90);
        var apps = InstalledStore.Read(_paths);
        if (apps.Any(a => a.Id == id))
        {
            InstalledStore.Write(_paths, apps.Where(a => a.Id != id).ToList());
        }

        if (id == TailscaleHelper.AppId)
        {
            await Tailscale.RefreshFirewallAsync();
        }
    }

    // ---- boot ---------------------------------------------------------------------------

    /// <summary>
    /// <c>--appsd boot</c>: /run is empty after a boot, so for every installed system app check its files against the
    /// hashes recorded at install, write its unit again and start it. An app whose files do not match is not started.
    /// Never throws: a problem with one app does not stop the others, and none of it holds up the boot.
    /// </summary>
    public async Task BootSystemAppsAsync()
    {
        var started = new List<string>();
        foreach (var entry in InstalledStore.Read(_paths).Where(a => a.Kind == Catalog.SystemKind))
        {
            try
            {
                if (!await BootOneAsync(entry))
                {
                    continue;
                }

                started.Add(entry.Id);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"couchbox-apps: boot: {entry.Id} could not be started: {e.GetType().Name}");
            }
        }

        if (started.Count > 0)
        {
            await SystemctlAsync(["daemon-reload"], "boot daemon-reload", required: false);
            foreach (var id in started)
            {
                await SystemctlAsync(["start", "--no-block", SystemUnit.UnitName(id)], "boot start", required: false);
            }
        }
    }

    private async Task<bool> BootOneAsync(InstalledApp entry)
    {
        var id = entry.Id;
        if (!System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9][a-z0-9-]{0,30}$") || entry.Files is not { Count: > 0 }
            || entry.Exec is null || !Catalog.SafeName(entry.Exec) || (entry.Args ?? []).Any(a => !Catalog.ValidArg(a)))
        {
            _log($"couchbox-apps: boot: {id} has no usable record; not started");
            return false;
        }

        var appDir = SystemUnit.AppDir(_paths, id);
        foreach (var file in entry.Files)
        {
            var path = Path.Combine(appDir, file.Name);
            if (!Catalog.SafeName(file.Name) || !File.Exists(path) || new FileInfo(path).LinkTarget is not null
                || !Same(await _system.Sha256Async(path, Cancel), file.Sha256))
            {
                _log($"couchbox-apps: boot: {id} files do not match what was installed; not started");
                return false;
            }
        }

        if (id == TailscaleHelper.AppId)
        {
            await Tailscale.EnsureTunAsync();
        }

        WriteUnit(id, entry.Name ?? id, entry.Exec, entry.Args ?? []);
        return true;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
