using System.Text.Json;
using System.Text.Json.Serialization;
using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// The recomps folder pick: which Games network folder, and the folder inside it. Saved in Recomps' own config (recomps.json), never in the
/// Retro Games ROMs setting (roms.json): the two folders are separate and one never changes the other. It goes away when Recomps is removed.
/// </summary>
public sealed class RecompsFolderStore(AppsPaths apps)
{
    public string File => Path.Combine(apps.RecompsConfigDir, "recomps.json");

    public RomsPick? Load()
    {
        try
        {
            var pick = JsonSerializer.Deserialize<RomsPick>(System.IO.File.ReadAllText(File));
            return pick is { FolderId.Length: > 0, Path: not null } && RomsPath.IsSafeRelative(pick.Path) ? pick : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Saves through a temp file and a rename. False when it could not be saved.</summary>
    public bool Save(RomsPick pick)
    {
        if (pick.FolderId.Length == 0 || !RomsPath.IsSafeRelative(pick.Path))
        {
            return false;
        }

        var temp = File + ".tmp";
        try
        {
            Directory.CreateDirectory(apps.RecompsConfigDir);
            System.IO.File.WriteAllText(temp, JsonSerializer.Serialize(pick));
            System.IO.File.Move(temp, File, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                System.IO.File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Nothing more to do.
            }

            return false;
        }
    }
}

/// <summary>What one folder holds for the picker: its subfolders only, and whether one is already named Recomps.</summary>
public sealed record RecompsListing(IReadOnlyList<string> Folders, bool Truncated, bool HasRecompsChild);

/// <summary>
/// What the TV picker needs, same shape as <see cref="RomsFolderService"/>: the online Games folders, a look inside one, saving the pick and
/// making a Recomps folder. Every look at a share runs on a pool thread with a time limit. Nothing here logs a name.
/// </summary>
public sealed class RecompsFolderService(IFolderClient folders, FolderPaths folderPaths, RecompsFolderStore store, AppsPaths apps)
{
    public const string FolderName = "Recomps";
    public const int MaxEntries = 500;
    public const string ReadOnlyText = "This network folder is read only, so Couchbox can't make a folder here. Make a folder named Recomps on it from your computer, or set it to Can change files in Settings, Network folders.";
    public const string NoGamesFolderText = "No Games network folder yet. Add one in Settings, Network folders, and choose Games.";

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);

    public RecompsFolderStore Store => store;

    public bool Installed => InstalledStore.IsInstalled(apps, AppsCore.RecompsId);

    public async Task<IReadOnlyList<FolderItem>> GamesFoldersAsync(CancellationToken ct = default) =>
        [.. (await folders.ListAsync(ct) ?? []).Where(i => GamesFolders.IsGamesFolder(i) && GamesFolders.Reachable(i))];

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

    public async Task<RecompsListing?> ListAsync(FolderItem item, string path, CancellationToken ct = default)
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
            return new RecompsListing(
                names.Take(MaxEntries).ToList(),
                names.Count > MaxEntries,
                names.Any(n => string.Equals(n, FolderName, StringComparison.OrdinalIgnoreCase)));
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

    /// <summary>Makes the folder named Recomps at the top of a Games folder. Never on a read-only folder.</summary>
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
            var full = RomsPath.Resolve(mount, FolderName);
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
                return RomsOutcome.ReadOnly;
            }
        }, Timeout, ct);
        return done ? outcome : RomsOutcome.Failed;
    }

    /// <summary>The full path of the picked folder on the box, or null when none is picked, its network folder is not there, or the path is not allowed.</summary>
    public async Task<(RecompsFolderState State, string? Path)> ResolveAsync(CancellationToken ct = default)
    {
        var pick = store.Load();
        if (pick is null)
        {
            return (RecompsFolderState.NoPick, null);
        }

        var item = (await folders.ListAsync(ct) ?? []).FirstOrDefault(i => i.Id == pick.FolderId && GamesFolders.IsGamesFolder(i));
        if (item is null)
        {
            return (RecompsFolderState.NetworkFolderGone, null);
        }

        if (!GamesFolders.Reachable(item))
        {
            return (RecompsFolderState.Offline, null);
        }

        var mount = folderPaths.MountPoint(item.Id);
        var (done, full) = await RomsPath.LookAsync(
            () => RomsPath.Resolve(mount, pick.Path) is { } p && Directory.Exists(p) ? p : null, Timeout, ct);
        return !done ? (RecompsFolderState.Offline, null) : full is null ? (RecompsFolderState.FolderMissing, null) : (RecompsFolderState.Ok, full);
    }
}

public enum RecompsFolderState
{
    Ok,

    /// <summary>No recomps folder chosen yet (first launch).</summary>
    NoPick,

    /// <summary>The network folder the pick was in is not a Games folder any more.</summary>
    NetworkFolderGone,

    /// <summary>The network folder is not answering.</summary>
    Offline,

    /// <summary>The network folder answers but the picked folder is not there.</summary>
    FolderMissing,
}
