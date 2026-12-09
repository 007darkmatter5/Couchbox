using System.Runtime.InteropServices;
using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Apps;

/// <summary>Where the libraries to tidy are right now. Tests give their own.</summary>
public interface ITidyRootSource
{
    Task<IReadOnlyList<TidyRoot>> ListAsync(CancellationToken ct = default);
}

/// <summary>
/// The chosen ROMs folder inside the Games network folder (read and write as Network folders says; offline when it doesn't
/// answer), and the box's own games folder (writable only if the launcher user can write it, else it is treated like a
/// read-only folder).
/// </summary>
public sealed class NetworkTidyRoots(IFolderClient folders, FolderPaths folderPaths, RomsFolderStore roms, GamesPaths paths) : ITidyRootSource
{
    public TimeSpan LookTimeout { get; init; } = TimeSpan.FromSeconds(5);

    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    private static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);

    private const int WriteOk = 2;

    public static bool CanWrite(string dir)
    {
        try
        {
            return OperatingSystem.IsLinux() && Access(dir, WriteOk) == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<TidyRoot>> ListAsync(CancellationToken ct = default)
    {
        var roots = new List<TidyRoot>();
        var items = (await folders.ListAsync(ct) ?? []).Where(GameLibrary.IsGamesFolder).ToList();
        var pick = roms.Load();
        var chosen = pick is null ? null : items.FirstOrDefault(i => i.Id == pick.FolderId);
        if (chosen is not null && pick is not null)
        {
            var mount = folderPaths.MountPoint(chosen.Id);
            if (!GameLibrary.Reachable(chosen) || !await FolderProbe.AnswersAsync(mount, LookTimeout, ct))
            {
                roots.Add(new TidyRoot(chosen.Id, chosen.Name, mount, false, Offline: true));
            }
            else
            {
                var (done, dir) = await RomsPath.LookAsync(() => RomsPath.Resolve(mount, pick.Path) is { } full && Directory.Exists(full) ? full : null, LookTimeout, ct);
                if (!done)
                {
                    roots.Add(new TidyRoot(chosen.Id, chosen.Name, mount, false, Offline: true));
                }
                else if (dir is not null)
                {
                    roots.Add(new TidyRoot(chosen.Id, chosen.Name, dir, chosen.Access == FolderAccess.ReadWrite));
                }
            }
        }

        if (Directory.Exists(paths.LocalGamesDir))
        {
            roots.Add(new TidyRoot(TidyRoot.BoxId, "This box", paths.LocalGamesDir, CanWrite(paths.LocalGamesDir)));
        }

        return roots;
    }
}

/// <summary>
/// One run at a time, and never together with a game (design 6.7). The game player asks <see cref="TryClaimGame"/> for the
/// moment it takes the one game slot; tidy-up asks <see cref="TryBegin"/> with a look at whether a game runs. Both go
/// through one lock, so they can't both win.
/// </summary>
public sealed class TidyGate
{
    public const string BusyText = "Tidy-up is working on your games. Try again in a moment.";

    private readonly object _lock = new();
    private bool _busy;

    public bool IsBusy
    {
        get
        {
            lock (_lock)
            {
                return _busy;
            }
        }
    }

    /// <summary>False when a run is already going or a game is running.</summary>
    public bool TryBegin(Func<bool> gameRunning)
    {
        lock (_lock)
        {
            if (_busy || gameRunning())
            {
                return false;
            }

            _busy = true;
            return true;
        }
    }

    public void End()
    {
        lock (_lock)
        {
            _busy = false;
        }
    }

    /// <summary>Runs <paramref name="claim"/> (which takes the game slot) unless a run is working; false then.</summary>
    public bool TryClaimGame(Action claim)
    {
        lock (_lock)
        {
            if (_busy)
            {
                return false;
            }

            claim();
            return true;
        }
    }
}
