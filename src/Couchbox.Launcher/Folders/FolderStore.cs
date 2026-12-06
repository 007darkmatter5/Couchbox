using System.Text.Json;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Folders;

/// <summary>mounts.json (no secrets), the sign-in files, and the generated units. Everything is root-only.</summary>
public sealed class FolderStore
{
    private const UnixFileMode PrivateDir = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private sealed record MountsFile(int Version, List<FolderEntry> Folders);

    private readonly FolderPaths _paths;

    public FolderStore(FolderPaths paths) => _paths = paths;

    /// <summary>Creates the directories with their modes (mounts and creds 0700, shares 0755).</summary>
    public void EnsureDirectories()
    {
        Private(_paths.MountsDir);
        Private(_paths.CredsDir);
        Directory.CreateDirectory(_paths.SharesDir);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                _paths.SharesDir,
                PrivateDir | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static void Private(string dir)
    {
        Directory.CreateDirectory(dir);
        File.SetUnixFileMode(dir, PrivateDir);
    }

    /// <summary>The saved folders. Entries that were damaged or hand-edited into something unsafe are left out.</summary>
    public List<FolderEntry> Load()
    {
        try
        {
            if (!File.Exists(_paths.MountsFile))
            {
                return [];
            }

            var file = JsonSerializer.Deserialize<MountsFile>(File.ReadAllText(_paths.MountsFile), FolderJson.Options);
            var result = new List<FolderEntry>();
            foreach (var e in file?.Folders ?? [])
            {
                if (e is not null && Sane(e) && result.All(r => r.Id != e.Id))
                {
                    result.Add(e);
                }
            }

            return result;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool Sane(FolderEntry e) =>
        FolderValidator.ValidId(e.Id)
        && FolderTypes.Valid(e.Type)
        && FolderAccess.Valid(e.Access)
        && FolderValidator.CheckServer(e.Server) is null
        && FolderValidator.CheckFolder(e.Type, e.Folder) is null
        && FolderValidator.CheckName(e.Name) is null
        && FolderValidator.ValidVersion(e.Type, e.Version);

    public void Save(IReadOnlyList<FolderEntry> folders)
    {
        Private(_paths.MountsDir);
        AtomicFile.Write(
            _paths.MountsFile,
            JsonSerializer.Serialize(new MountsFile(1, folders.ToList()), FolderJson.Options),
            PrivateFile);
    }

    public bool HasSignIn(string id) => File.Exists(_paths.CredFile(id));

    /// <summary>Writes the sign-in file with mode 0600 from the moment it exists.</summary>
    public void WriteCred(string id, string user, string password)
    {
        Private(_paths.CredsDir);
        AtomicFile.Write(_paths.CredFile(id), FolderUnits.CredFileText(user, password), PrivateFile);
    }

    public void DeleteCred(string id)
    {
        try
        {
            File.Delete(_paths.CredFile(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Writes the .mount and .automount for every folder, and removes the ones for folders that are gone.</summary>
    public void WriteUnits(IReadOnlyList<FolderEntry> folders)
    {
        Directory.CreateDirectory(_paths.UnitDir);
        var wanted = new HashSet<string>();
        foreach (var e in folders)
        {
            var mountPoint = _paths.MountPoint(e.Id);
            var mount = FolderUnits.UnitName(mountPoint, "mount");
            var auto = FolderUnits.UnitName(mountPoint, "automount");
            wanted.Add(mount);
            wanted.Add(auto);
            AtomicFile.Write(Path.Combine(_paths.UnitDir, mount), FolderUnits.MountUnit(e, _paths));
            AtomicFile.Write(Path.Combine(_paths.UnitDir, auto), FolderUnits.AutomountUnit(e, _paths));
        }

        var prefix = FolderUnits.EscapePath(_paths.SharesDir) + "-";
        foreach (var file in Directory.EnumerateFiles(_paths.UnitDir, prefix + "*"))
        {
            var name = Path.GetFileName(file);
            if ((name.EndsWith(".mount", StringComparison.Ordinal) || name.EndsWith(".automount", StringComparison.Ordinal))
                && !wanted.Contains(name))
            {
                File.Delete(file);
            }
        }
    }

    public void DeleteUnits(string id)
    {
        var mountPoint = _paths.MountPoint(id);
        foreach (var suffix in new[] { "mount", "automount" })
        {
            try
            {
                File.Delete(Path.Combine(_paths.UnitDir, FolderUnits.UnitName(mountPoint, suffix)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public void EnsureMountPoint(string id)
    {
        Directory.CreateDirectory(_paths.MountPoint(id));
    }

    /// <summary>Removes the empty mount point. Never recursive: a mount that is still there must not be walked into.</summary>
    public void RemoveMountPoint(string id)
    {
        try
        {
            Directory.Delete(_paths.MountPoint(id), recursive: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>/run/couchbox-mounts/status.json: id to state, written whole and renamed into place.</summary>
public static class FolderStatusFile
{
    public sealed record Entry(FolderState State, DateTimeOffset CheckedAt);

    private sealed record Doc(int Version, Dictionary<string, Entry> Folders);

    public static void Write(FolderPaths paths, IReadOnlyDictionary<string, Entry> states)
    {
        var doc = new Doc(1, new Dictionary<string, Entry>(states));
        AtomicFile.Write(paths.StatusFile, JsonSerializer.Serialize(doc, FolderJson.Options));
    }

    public static Dictionary<string, Entry> Read(FolderPaths paths)
    {
        try
        {
            if (!File.Exists(paths.StatusFile))
            {
                return [];
            }

            return JsonSerializer.Deserialize<Doc>(File.ReadAllText(paths.StatusFile), FolderJson.Options)?.Folders ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
