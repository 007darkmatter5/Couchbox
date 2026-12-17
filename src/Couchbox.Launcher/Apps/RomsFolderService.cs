using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Apps;

public enum RomsOutcome
{
    Ok,

    /// <summary>The network folder is read only (or refused): Couchbox can't make a folder there.</summary>
    ReadOnly,

    /// <summary>The folder is not there, not allowed, or the share did not answer in time.</summary>
    Failed,
}

/// <summary>What one folder holds for the picker: its subfolders only, and whether a folder named ROMs is among them.</summary>
public sealed record RomsListing(IReadOnlyList<string> Folders, bool Truncated, bool HasRomsChild);

/// <summary>
/// What the TV picker and the web page both need: the online Games folders, a look inside one, saving the pick and
/// making a ROMs folder. Every look at a share runs on a pool thread with a time limit. Nothing here logs a name.
/// </summary>
public sealed class RomsFolderService(IFolderClient folders, FolderPaths folderPaths, RomsFolderStore store, AppsPaths apps)
{
    public const string ReadOnlyText = "This network folder is read only, so Couchbox can't make a folder here. Make a folder named ROMs on it from your computer, or set it to Can change files in Settings, Network folders.";
    public const string NoGamesFolderText = "No Games network folder yet. Add one in Settings, Network folders, and choose Games.";
    public const string SavedText = "ROMs folder saved.";
    public const string CouldNotOpenText = "Couldn't open that folder.";
    public const string RomsName = "ROMs";
    public const int MaxEntries = 500;

    /// <summary>How long one look at a share may take. Tests shorten it.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);

    public RomsFolderStore Store => store;

    /// <summary>The Games app is installed (the ROMs folder setting only exists then).</summary>
    public bool GamesInstalled => InstalledStore.IsInstalled(apps, AppsCore.GamesId);

    /// <summary>The Games network folders that answer, in the order the folder list gives them.</summary>
    public async Task<IReadOnlyList<FolderItem>> GamesFoldersAsync(CancellationToken ct = default) =>
        [.. (await folders.ListAsync(ct) ?? []).Where(i => GamesFolders.IsGamesFolder(i) && GamesFolders.Reachable(i))];

    /// <summary>One online Games folder by id, or null (never a folder that is not a Games folder).</summary>
    public async Task<FolderItem?> FindAsync(string? id, CancellationToken ct = default) =>
        (await GamesFoldersAsync(ct)).FirstOrDefault(i => i.Id == id);

    /// <summary>"Network folder name / path" for the saved pick, or null when none is saved or its folder is gone.</summary>
    public async Task<string?> CurrentAsync(CancellationToken ct = default)
    {
        var pick = store.Load();
        if (pick is null)
        {
            return null;
        }

        var item = (await folders.ListAsync(ct) ?? []).FirstOrDefault(i => i.Id == pick.FolderId && GamesFolders.IsGamesFolder(i));
        return item is null ? null : item.Name + " / " + pick.Path.Replace("/", " / ");
    }

    /// <summary>The subfolders of a folder inside a Games folder; null when it can't be opened or the path is not allowed.</summary>
    public async Task<RomsListing?> ListAsync(FolderItem item, string path, CancellationToken ct = default)
    {
        var mount = folderPaths.MountPoint(item.Id);
        var (done, listing) = await RomsPath.LookAsync(() =>
        {
            var full = RomsPath.Resolve(mount, path, allowRoot: true);
            if (full is null || !Directory.Exists(full))
            {
                return null;
            }

            var names = RomsPath.SubfolderNames(full);
            return new RomsListing(
                names.Take(MaxEntries).ToList(),
                names.Count > MaxEntries,
                names.Any(n => string.Equals(n, RomsName, StringComparison.OrdinalIgnoreCase)));
        }, Timeout, ct);
        return done ? listing : null;
    }

    /// <summary>Saves the pick. The folder must be an online Games folder and the path an existing subfolder (never the root).</summary>
    public async Task<bool> UseAsync(string? folderId, string path, CancellationToken ct = default)
    {
        if (path.Length == 0 || await FindAsync(folderId, ct) is not { } item)
        {
            return false;
        }

        var mount = folderPaths.MountPoint(item.Id);
        var (done, exists) = await RomsPath.LookAsync(
            () => RomsPath.Resolve(mount, path) is { } full && Directory.Exists(full), Timeout, ct);
        return done && exists && store.Save(new RomsPick(item.Id, path));
    }

    /// <summary>Makes the folder named ROMs at the top of a Games folder. Never on a read-only folder.</summary>
    public async Task<RomsOutcome> CreateAsync(string? folderId, CancellationToken ct = default)
    {
        if (await FindAsync(folderId, ct) is not { } item)
        {
            return RomsOutcome.Failed;
        }

        if (item.Access != FolderAccess.ReadWrite)
        {
            return RomsOutcome.ReadOnly;
        }

        var mount = folderPaths.MountPoint(item.Id);
        var (done, outcome) = await RomsPath.LookAsync(() =>
        {
            var full = RomsPath.Resolve(mount, RomsName);
            if (full is null)
            {
                return RomsOutcome.Failed;
            }

            try
            {
                Directory.CreateDirectory(full);
                return RomsOutcome.Ok;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                // A share that is really read only answers "denied" even when the list says it can change files.
                return RomsOutcome.ReadOnly;
            }
        }, Timeout, ct);
        return done ? outcome : RomsOutcome.Failed;
    }
}
