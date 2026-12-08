using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Look;

public enum BackgroundView
{
    Main,
    Browse,
}

/// <summary>A network folder that can be browsed: what to show and where it is mounted.</summary>
public sealed record BackgroundRoot(string Name, string Path);

/// <summary>One row of the browser: a folder to open or a picture to pick.</summary>
public sealed record BackgroundRow(string Name, string Path, bool IsFolder);

/// <summary>What one folder holds, in the order it is shown.</summary>
public sealed record BackgroundListing(IReadOnlyList<BackgroundRow> Rows, bool Truncated);

/// <summary>The time limits. Tests shorten them.</summary>
public sealed record BackgroundLimits
{
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromSeconds(8);

    public TimeSpan ReadTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// Settings > Background: pick the Home picture from a network folder, or go back to the default.
/// Every look at a share runs on a pool thread with a time limit and the screen never waits for it.
/// Paths, folder names and file names are never logged and never shown in an error.
/// </summary>
public sealed class BackgroundViewModel : INavPage
{
    public const string HelpText = "Pick a picture from a network folder to use as the Home background.";
    public const string ChooseId = "choose";
    public const string ResetId = "reset";
    public const string ChangedText = "Background changed.";
    public const string ResetText = "Background reset to the default.";
    public const string NoFoldersText = "No network folders yet. Add one in Settings, Network folders.";
    public const string CouldNotOpenText = "Couldn't open that folder.";
    public const string LookingText = "Looking...";
    public const string CopyingText = "Getting your picture...";
    public const string TruncatedText = "Showing the first 500.";
    public const string FirstLevelTitle = "Network folders";
    public const int MaxEntries = 500;

    // A folder with many thousands of matching names is cut here before sorting, so memory stays small.
    private const int MaxScanned = 20_000;

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg"];

    // One level of the browser. The first level (Path null) lists the network folders.
    private sealed record Level(string? Path, string Title, IReadOnlyList<BackgroundRow> Rows, bool Truncated)
    {
        public int Focus { get; set; }
    }

    private readonly LookStore _store;
    private readonly Func<CancellationToken, Task<IReadOnlyList<BackgroundRoot>>> _roots;
    private readonly Func<string, BackgroundListing> _list;
    private readonly BackgroundLimits _limits;
    private readonly List<Level> _levels = [];
    private int _generation;
    private string _mainFocus = ChooseId;

    public BackgroundViewModel(LookStore store, Func<CancellationToken, Task<IReadOnlyList<BackgroundRoot>>> roots, BackgroundLimits? limits = null, Func<string, BackgroundListing>? list = null)
    {
        _store = store;
        _roots = roots;
        _limits = limits ?? new BackgroundLimits();
        _list = list ?? ListFolder;
    }

    public event Action? Changed;

    public BackgroundView View { get; private set; }

    /// <summary>A line on the main view: "Background changed.", a failure sentence, and so on.</summary>
    public string? Status { get; private set; }

    /// <summary>An error line on the browser ("Couldn't open that folder.").</summary>
    public string? Error { get; private set; }

    /// <summary>The wait line while a folder is being listed or a picture copied, else null.</summary>
    public string? Busy { get; private set; }

    public bool HasPicture => _store.Current is not null;

    /// <summary>The buttons of the main view, top to bottom.</summary>
    public IReadOnlyList<string> MainItems => HasPicture ? [ChooseId, ResetId] : [ChooseId];

    public string MainFocusId => MainItems.Contains(_mainFocus) ? _mainFocus : ChooseId;

    /// <summary>The folder name at the top of the browser (a name only, never a path).</summary>
    public string Title => _levels.Count == 0 ? FirstLevelTitle : _levels[^1].Title;

    public IReadOnlyList<BackgroundRow> Rows => _levels.Count == 0 ? [] : _levels[^1].Rows;

    public bool Truncated => _levels.Count > 0 && _levels[^1].Truncated;

    /// <summary>True on the first level when no network folder is there to browse.</summary>
    public bool NoFolders => View == BackgroundView.Browse && Busy is null && Error is null && _levels.Count == 1 && _levels[0].Path is null && _levels[0].Rows.Count == 0;

    public int FocusIndex => _levels.Count == 0 ? 0 : _levels[^1].Focus;

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Left:
                Move(-1);
                break;
            case NavCommand.Down:
            case NavCommand.Right:
                Move(1);
                break;
            case NavCommand.Select:
                Press();
                break;
            case NavCommand.Back:
                if (View != BackgroundView.Browse)
                {
                    return false;
                }

                GoUp();
                break;
            default:
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a main-view button.</summary>
    public void ActivateMain(string id)
    {
        if (View != BackgroundView.Main || !MainItems.Contains(id))
        {
            return;
        }

        _mainFocus = id;
        Press();
        Changed?.Invoke();
    }

    /// <summary>A mouse click on a browser row.</summary>
    public void ActivateRow(int index)
    {
        if (View != BackgroundView.Browse || Busy is not null || _levels.Count == 0 || index < 0 || index >= Rows.Count)
        {
            return;
        }

        _levels[^1].Focus = index;
        Press();
        Changed?.Invoke();
    }

    private void Move(int delta)
    {
        if (View == BackgroundView.Main)
        {
            var items = MainItems.ToList();
            _mainFocus = items[Math.Clamp(items.IndexOf(MainFocusId) + delta, 0, items.Count - 1)];
        }
        else if (Busy is null && _levels.Count > 0 && Rows.Count > 0)
        {
            var level = _levels[^1];
            level.Focus = Math.Clamp(level.Focus + delta, 0, level.Rows.Count - 1);
        }
    }

    private void Press()
    {
        if (View == BackgroundView.Main)
        {
            if (MainFocusId == ChooseId)
            {
                Status = null;
                Error = null;
                View = BackgroundView.Browse;
                _levels.Clear();
                _ = ListAsync(null, FirstLevelTitle);
            }
            else
            {
                _ = ResetAsync();
            }

            return;
        }

        if (Busy is not null || _levels.Count == 0 || Rows.Count == 0)
        {
            return;
        }

        var level = _levels[^1];
        var row = level.Rows[Math.Clamp(level.Focus, 0, level.Rows.Count - 1)];
        Error = null;
        if (row.IsFolder)
        {
            _ = ListAsync(row.Path, row.Name);
        }
        else
        {
            _ = PickAsync(row.Path);
        }
    }

    // Back: while waiting it gives up the wait (the late answer is dropped) and stays on the level shown; otherwise
    // one level up, and from the first level to the main view.
    private void GoUp()
    {
        var waiting = Busy is not null;
        _generation++;
        Busy = null;
        Error = null;
        if (waiting)
        {
            if (_levels.Count == 0)
            {
                BackToMain();
            }

            return;
        }

        if (_levels.Count > 1)
        {
            _levels.RemoveAt(_levels.Count - 1);
        }
        else
        {
            BackToMain();
        }
    }

    private void BackToMain()
    {
        View = BackgroundView.Main;
        _levels.Clear();
        _mainFocus = ChooseId;
    }

    private async Task ResetAsync()
    {
        await _store.ResetAsync();
        Status = ResetText;
        _mainFocus = ChooseId;
        Changed?.Invoke();
    }

    private async Task ListAsync(string? path, string title)
    {
        var generation = ++_generation;
        Busy = LookingText;
        Changed?.Invoke();

        BackgroundListing? listing = null;
        try
        {
            // The pool thread may hang on a dead share; we stop waiting after the limit and leave it behind.
            var work = Task.Run(async () =>
            {
                if (path is null)
                {
                    var roots = await _roots(CancellationToken.None);
                    return new BackgroundListing([.. roots.Select(r => new BackgroundRow(r.Name, r.Path, true))], false);
                }

                return _list(path);
            });
            var done = await Task.WhenAny(work, Task.Delay(_limits.ListTimeout));
            if (done == work)
            {
                listing = await work;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // Shown as the one generic sentence.
        }

        if (generation != _generation)
        {
            return;
        }

        Busy = null;
        if (listing is null)
        {
            Console.Error.WriteLine("couchbox-look: a folder could not be listed");
            Error = CouldNotOpenText;
            if (_levels.Count == 0)
            {
                // The first level failed: show it empty with the message.
                _levels.Add(new Level(null, FirstLevelTitle, [], false));
            }
        }
        else
        {
            _levels.Add(new Level(path, title, listing.Rows, listing.Truncated));
        }

        Changed?.Invoke();
    }

    private async Task PickAsync(string path)
    {
        var generation = ++_generation;
        Busy = CopyingText;
        Changed?.Invoke();

        byte[]? bytes = null;
        try
        {
            var work = Task.Run(() => ReadBounded(path));
            var done = await Task.WhenAny(work, Task.Delay(_limits.ReadTimeout));
            if (done == work)
            {
                bytes = await work;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Shown as the one generic sentence.
        }

        if (generation != _generation)
        {
            return;
        }

        if (bytes is null)
        {
            Console.Error.WriteLine("couchbox-look: a picture could not be read");
            Busy = null;
            Error = CouldNotOpenText;
            Changed?.Invoke();
            return;
        }

        // Over the limit: the first MaxFileBytes + 1 bytes were enough to know; SaveAsync says the sentence.
        var failure = await _store.SaveAsync(bytes);
        if (generation != _generation)
        {
            return;
        }

        Busy = null;
        Status = failure == LookFailure.None ? ChangedText : LookText.For(failure);
        BackToMain();
        Changed?.Invoke();
    }

    // At most 12 MB + 1 byte: one more than allowed tells the store it is too big without reading the rest.
    private static byte[] ReadBounded(string path)
    {
        var limit = BackgroundImage.MaxFileBytes + 1;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[(int)Math.Min(limit, stream.Length > 0 ? stream.Length + 1 : limit)];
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

        return read == buffer.Length ? buffer : buffer[..read];
    }

    /// <summary>The first level: the network folders that are online, by their display names.</summary>
    public static Func<CancellationToken, Task<IReadOnlyList<BackgroundRoot>>> RootsFrom(IFolderClient client, FolderPaths paths) => async ct =>
    {
        var items = await client.ListAsync(ct) ?? [];
        return [.. items
            .Where(i => i.State is not (FolderState.Offline or FolderState.WrongPassword or FolderState.AccessDenied))
            .Select(i => new BackgroundRoot(i.Name, paths.MountPoint(i.Id)))];
    };

    /// <summary>Sub-folders first, then pictures; A to Z ignoring case; hidden names and links to folders skipped.</summary>
    public static BackgroundListing ListFolder(string path)
    {
        var dirs = new List<BackgroundRow>();
        var pictures = new List<BackgroundRow>();
        var scanned = 0;
        foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if (++scanned > MaxScanned)
            {
                break;
            }

            if (info.Name.StartsWith('.'))
            {
                continue;
            }

            if (info is DirectoryInfo)
            {
                if (info.LinkTarget is null)
                {
                    dirs.Add(new BackgroundRow(info.Name, info.FullName, true));
                }
            }
            else if (Extensions.Contains(info.Extension, StringComparer.OrdinalIgnoreCase))
            {
                pictures.Add(new BackgroundRow(info.Name, info.FullName, false));
            }
        }

        dirs.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        pictures.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        var all = dirs.Concat(pictures).ToList();
        return new BackgroundListing(all.Take(MaxEntries).ToList(), all.Count > MaxEntries);
    }
}

/// <summary>Registered by tests to point the first level at a temp directory instead of mounted shares.</summary>
public sealed record BackgroundRootsProvider(Func<CancellationToken, Task<IReadOnlyList<BackgroundRoot>>> Roots);
