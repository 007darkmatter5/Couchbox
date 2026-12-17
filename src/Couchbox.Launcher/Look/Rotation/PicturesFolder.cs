using System.Security.Cryptography;
using System.Text;
using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Look;

/// <summary>
/// The pictures folder for rotating backgrounds: one online network folder plus a path inside it, whose direct subfolders
/// are the user's themes. The TV and the web page both use it. Paths are checked with <see cref="RomsPath"/> (the same
/// helper the ROMs folder uses), every look at a share runs on a pool thread with a time limit, and nothing here logs a
/// name or a path.
/// </summary>
public sealed class PicturesFolderService(IFolderClient folders, FolderPaths folderPaths, RotationSettingsStore settings)
{
    public const string SavedText = "Pictures folder saved.";
    public const string CouldNotOpenText = "Couldn't open that folder.";
    public const int MaxEntries = 500;

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg"];

    /// <summary>How long one look at a share may take. Tests shorten it.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>The network folders that answer, in the order the folder list gives them.</summary>
    public async Task<IReadOnlyList<FolderItem>> OnlineFoldersAsync(CancellationToken ct = default) =>
        [.. (await folders.ListAsync(ct) ?? []).Where(GamesFolders.Reachable)];

    public async Task<FolderItem?> FindAsync(string? id, CancellationToken ct = default) =>
        (await OnlineFoldersAsync(ct)).FirstOrDefault(i => i.Id == id);

    /// <summary>The subfolders of a folder inside a network folder; null when it can't be opened or the path is not allowed.</summary>
    public async Task<(IReadOnlyList<string> Names, bool Truncated)?> ListAsync(FolderItem item, string path, CancellationToken ct = default)
    {
        var mount = folderPaths.MountPoint(item.Id);
        var (done, names) = await RomsPath.LookAsync(() =>
        {
            var full = RomsPath.Resolve(mount, path, allowRoot: true);
            return full is null || !Directory.Exists(full) ? null : RomsPath.SubfolderNames(full);
        }, Timeout, ct);
        return done && names is not null ? (names.Take(MaxEntries).ToList(), names.Count > MaxEntries) : null;
    }

    /// <summary>Saves the pick: an online folder and an existing folder inside it (the top of the folder is allowed).</summary>
    public async Task<bool> UseAsync(string? folderId, string path, CancellationToken ct = default)
    {
        if (!RomsPath.IsSafeRelative(path, allowRoot: true) || await FindAsync(folderId, ct) is not { } item)
        {
            return false;
        }

        var mount = folderPaths.MountPoint(item.Id);
        var (done, exists) = await RomsPath.LookAsync(
            () => RomsPath.Resolve(mount, path, allowRoot: true) is { } full && Directory.Exists(full), Timeout, ct);
        if (!done || !exists)
        {
            return false;
        }

        // A different folder starts with no subfolders ticked.
        return settings.Update(s => s with
        {
            FolderId = item.Id,
            FolderName = item.Name,
            FolderPath = path,
            FolderThemes = s.FolderId == item.Id && s.FolderPath == path ? s.FolderThemes : [],
        });
    }

    /// <summary>The subfolders of the saved pictures folder (the user's themes); null when none is chosen or it is not online.</summary>
    public async Task<IReadOnlyList<string>?> ThemeFoldersAsync(CancellationToken ct = default)
    {
        var s = settings.Current;
        if (!s.HasFolder || await FindAsync(s.FolderId, ct) is not { } item)
        {
            return null;
        }

        return (await ListAsync(item, s.FolderPath!, ct))?.Names;
    }

    /// <summary>"Network folder / path" for the saved pick, or just the folder name.</summary>
    public static string Describe(RotationSettings s) =>
        s.HasFolder ? (s.FolderPath!.Length == 0 ? s.FolderName ?? "" : (s.FolderName ?? "") + " / " + s.FolderPath.Replace("/", " / ")) : "";

    /// <summary>The picture files (png, jpg, jpeg) directly inside one theme subfolder; not looked into any deeper.</summary>
    public async Task<IReadOnlyList<string>?> PicturesAsync(RotationSettings s, string theme, CancellationToken ct = default)
    {
        if (!s.HasFolder || !s.FolderThemes.Contains(theme) || await FindAsync(s.FolderId, ct) is not { } item)
        {
            return null;
        }

        var mount = folderPaths.MountPoint(item.Id);
        var relative = RomsPath.Join(s.FolderPath!, theme);
        var (done, files) = await RomsPath.LookAsync(() =>
        {
            var full = RomsPath.Resolve(mount, relative);
            if (full is null || !Directory.Exists(full))
            {
                return null;
            }

            var found = new List<string>();
            foreach (var info in new DirectoryInfo(full).EnumerateFiles())
            {
                if (!info.Name.StartsWith('.') && Extensions.Contains(info.Extension, StringComparer.OrdinalIgnoreCase) && found.Count < 2000)
                {
                    found.Add(info.FullName);
                }
            }

            return found;
        }, Timeout, ct);
        return done ? files : null;
    }
}

/// <summary>
/// The user's own pictures: the ticked theme subfolders of the pictures folder. Only while the network folder is online
/// (an offline share is never waited on), landscape preferred (clearly portrait pictures are skipped, judged from the
/// header only), and no minimum size. The credit is just the theme folder's name.
/// </summary>
public sealed class FolderSource(PicturesFolderService pictures, Func<RotationSettings> settings) : IRotationSource
{
    private const int HeaderBytes = 64 * 1024;
    private const int LookAt = 5;

    public RotationSourceKind Kind => RotationSourceKind.Folders;

    public bool CanGive(RotationSettings s) => s.Folders && s.HasFolder && s.FolderThemes.Count > 0;

    public IReadOnlyList<string> ThemesFor(RotationSettings s) => s.HasFolder ? s.FolderThemes : [];

    public async Task<IReadOnlyList<RotationCandidate>> FindAsync(RotationRequest request, CancellationToken ct)
    {
        var files = await pictures.PicturesAsync(settings(), request.Theme, ct);
        if (files is null)
        {
            return [];
        }

        var found = new List<RotationCandidate>();
        foreach (var file in files.OrderBy(_ => request.Rng.Next()))
        {
            var id = Id(request.Theme, file);
            if (request.Avoid.Contains(id))
            {
                continue;
            }

            var (done, head) = await RomsPath.LookAsync(() => ReadHead(file), pictures.Timeout, ct);
            if (!done || head is null)
            {
                continue;
            }

            var info = BackgroundImage.Inspect(head);
            var (w, h) = info.Orientation >= 5 ? (info.Height, info.Width) : (info.Width, info.Height);
            if (info.Kind == PictureKind.None || h > w)
            {
                continue;
            }

            found.Add(new RotationCandidate(id, Kind, request.Theme, null, w, h, "Your pictures: " + RotationText.Plain(request.Theme, 60), null, file));
            if (found.Count >= LookAt)
            {
                break;
            }
        }

        return found;
    }

    public async Task<byte[]?> FetchAsync(RotationCandidate candidate, CancellationToken ct)
    {
        if (candidate.Local is not { } file)
        {
            return null;
        }

        var (done, bytes) = await RomsPath.LookAsync(() => ReadBounded(file), TimeSpan.FromSeconds(30), ct);
        return done ? bytes : null;
    }

    public Task NotifyShownAsync(string pingUrl, CancellationToken ct) => Task.CompletedTask;

    /// <summary>A stable id from the theme and file name; the name itself is not kept.</summary>
    public static string Id(string theme, string file) =>
        "fo" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(theme + "/" + Path.GetFileName(file)))).ToLowerInvariant()[..16];

    private static byte[]? ReadHead(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[(int)Math.Min(HeaderBytes, stream.Length)];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = stream.Read(buffer, read, buffer.Length - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        return buffer[..read];
    }

    private static byte[]? ReadBounded(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > RotationLimits.MaxPictureBytes)
        {
            return null;
        }

        var buffer = new byte[stream.Length];
        stream.ReadExactly(buffer);
        return buffer;
    }
}
