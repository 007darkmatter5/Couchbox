using Couchbox.Launcher.Apps;
using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Look;

public enum BackgroundView
{
    Main,
    Browse,
    Sources,
    Themes,
    Folders,
}

/// <summary>A network folder that can be browsed: what to show and where it is mounted (Id is the network folder's id, for picking it).</summary>
public sealed record BackgroundRoot(string Name, string Path, string? Id = null);

/// <summary>One line of the Sources, Themes and Your folders lists: a switch with a short state, or a plain button.</summary>
public sealed record BackgroundChoice(string Id, string Label, string? Detail, bool Locked = false);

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
    public const string RotationId = "rotation";
    public const string FrequencyId = "frequency";
    public const string SourcesId = "sources";
    public const string ThemesId = "themes";
    public const string FoldersId = "folders";
    public const string PickFolderId = "pick";
    public const string UseFolderText = "Use this folder";
    public const string PicturesFolderTitle = "Pick the pictures folder";
    public const string NoThemeFoldersText = "No folders in the pictures folder yet. Make one folder per theme in it.";
    private const string UseMarker = "\0use-this-folder";
    public const int MaxEntries = 500;

    // A folder with many thousands of matching names is cut here before sorting, so memory stays small.
    private const int MaxScanned = 20_000;

    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg"];

    // One level of the browser. The first level (Path null) lists the network folders.
    private sealed record Level(string? Path, string Title, IReadOnlyList<BackgroundRow> Rows, bool Truncated, string? PickId = null, string PickRel = "")
    {
        public int Focus { get; set; }
    }

    private readonly LookStore _store;
    private readonly Func<CancellationToken, Task<IReadOnlyList<BackgroundRoot>>> _roots;
    private readonly Func<string, BackgroundListing> _list;
    private readonly BackgroundLimits _limits;
    private readonly List<Level> _levels = [];
    private readonly RotationControl? _rotation;
    private readonly Dictionary<string, (string Id, string Name)> _rootIds = [];
    private int _generation;
    private string _mainFocus = ChooseId;
    private int _subFocus;
    private bool _pickingFolder;
    private IReadOnlyList<string>? _themeFolders;
    private bool _themeFoldersAnswered;

    public BackgroundViewModel(LookStore store, Func<CancellationToken, Task<IReadOnlyList<BackgroundRoot>>> roots, BackgroundLimits? limits = null, Func<string, BackgroundListing>? list = null, RotationControl? rotation = null)
    {
        _rotation = rotation;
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

    public bool HasPicture => _store.Single is not null;

    /// <summary>The buttons of the main view, top to bottom.</summary>
    public IReadOnlyList<string> MainItems
    {
        get
        {
            List<string> items = HasPicture ? [ChooseId, ResetId] : [ChooseId];
            if (_rotation is not null)
            {
                items.Add(RotationId);
                if (_rotation.Settings.Enabled)
                {
                    items.AddRange([FrequencyId, SourcesId, ThemesId, FoldersId]);
                }
            }

            return items;
        }
    }

    /// <summary>True when the rotating-backgrounds lines exist at all (the page was given the rotation parts).</summary>
    public bool HasRotation => _rotation is not null;

    /// <summary>"Showing: Photo by X on Unsplash" or the waiting line; null while rotation is off.</summary>
    public string? RotationStatus => _rotation?.StatusLine;

    /// <summary>The text of a main-view line.</summary>
    public string MainLabel(string id) => id switch
    {
        ChooseId => "Choose a picture",
        ResetId => "Reset to default",
        RotationId => "Rotating backgrounds: " + (_rotation!.Settings.Enabled ? "On" : "Off"),
        FrequencyId => "How often: " + RotationText.Every(_rotation!.Settings.Frequency),
        SourcesId => "Sources",
        ThemesId => "Themes",
        _ => "Your folders",
    };

    /// <summary>The lines of the Sources, Themes and Your folders views.</summary>
    public IReadOnlyList<BackgroundChoice> Choices => _rotation is null ? [] : View switch
    {
        BackgroundView.Sources => SourceChoices(),
        BackgroundView.Themes => [.. RotationThemes.All.Select(t => new BackgroundChoice("theme:" + t, t, _rotation.Settings.Themes.Contains(t) ? "On" : "Off"))],
        BackgroundView.Folders => FolderChoices(),
        _ => [],
    };

    public string? SubFocusId => Choices.Count == 0 ? null : Choices[Math.Clamp(_subFocus, 0, Choices.Count - 1)].Id;

    /// <summary>The heading of a sub-view.</summary>
    public string SubTitle => View switch
    {
        BackgroundView.Sources => "Sources",
        BackgroundView.Themes => "Themes",
        _ => "Your folders",
    };

    /// <summary>The plain lines under a sub-view's list: the key help, the custom word, or what is wrong with the folder.</summary>
    public IReadOnlyList<string> SubNotes
    {
        get
        {
            if (_rotation is null)
            {
                return [];
            }

            var s = _rotation.Settings;
            return View switch
            {
                BackgroundView.Sources => [RotationText.KeyHelp],
                BackgroundView.Themes when !string.IsNullOrEmpty(s.CustomWord) => ["Your word: " + s.CustomWord + " (change it on the web page)"],
                BackgroundView.Folders when !s.HasFolder => [RotationText.NoFolder],
                BackgroundView.Folders when Busy is null && _themeFoldersAnswered && _themeFolders is null => [CouldNotOpenText],
                BackgroundView.Folders when Busy is null && _themeFolders is { Count: 0 } => [NoThemeFoldersText],
                _ => [],
            };
        }
    }

    private List<BackgroundChoice> SourceChoices()
    {
        var s = _rotation!.Settings;
        var list = new List<BackgroundChoice>();
        foreach (var kind in Enum.GetValues<RotationSourceKind>())
        {
            var keyed = kind is RotationSourceKind.Unsplash or RotationSourceKind.Pexels;
            var hasKey = !keyed || _rotation.Keys.Has(kind == RotationSourceKind.Unsplash ? RotationKeyKind.Unsplash : RotationKeyKind.Pexels);
            var detail = !hasKey ? RotationText.AddKeyFirst : (keyed ? RotationText.KeySaved + ", " : "") + (s.IsOn(kind) ? "On" : "Off");
            list.Add(new BackgroundChoice("src:" + kind, RotationText.SourceName(kind), detail, !hasKey));
        }

        return list;
    }

    private List<BackgroundChoice> FolderChoices()
    {
        var s = _rotation!.Settings;
        var list = new List<BackgroundChoice> { new(PickFolderId, "Choose the pictures folder", s.HasFolder ? PicturesFolderService.Describe(s) : null) };
        foreach (var name in _themeFolders ?? [])
        {
            list.Add(new BackgroundChoice("fold:" + name, name, s.FolderThemes.Contains(name) ? "On" : "Off"));
        }

        return list;
    }

    public string MainFocusId => MainItems.Contains(_mainFocus) ? _mainFocus : ChooseId;

    /// <summary>The folder name at the top of the browser (a name only, never a path).</summary>
    public string Title => _levels.Count == 0 ? FirstLevelTitle : _levels[^1].Title;

    public IReadOnlyList<BackgroundRow> Rows => _levels.Count == 0 ? [] : _levels[^1].Rows;

    public bool Truncated => _levels.Count > 0 && _levels[^1].Truncated;

    /// <summary>True on the first level when no network folder is there to browse.</summary>
    /// <summary>The browser is picking the pictures folder (not a single picture).</summary>
    public bool PickingFolder => View == BackgroundView.Browse && _pickingFolder;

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
                if (View is BackgroundView.Sources or BackgroundView.Themes or BackgroundView.Folders)
                {
                    LeaveSubView();
                    break;
                }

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

    /// <summary>A mouse click on a line of the Sources, Themes or Your folders view.</summary>
    public void ActivateChoice(string id)
    {
        var index = Choices.ToList().FindIndex(c => c.Id == id);
        if (index < 0 || Busy is not null)
        {
            return;
        }

        _subFocus = index;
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
        else if (View is BackgroundView.Sources or BackgroundView.Themes or BackgroundView.Folders)
        {
            _subFocus = Math.Clamp(_subFocus + delta, 0, Math.Max(Choices.Count - 1, 0));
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
            PressMain();
            return;
        }

        if (View is BackgroundView.Sources or BackgroundView.Themes or BackgroundView.Folders)
        {
            PressChoice();
            return;
        }

        if (Busy is not null || _levels.Count == 0 || Rows.Count == 0)
        {
            return;
        }

        var level = _levels[^1];
        var row = level.Rows[Math.Clamp(level.Focus, 0, level.Rows.Count - 1)];
        Error = null;
        if (_pickingFolder)
        {
            PressPickRow(level, row);
        }
        else if (row.IsFolder)
        {
            _ = ListAsync(row.Path, row.Name);
        }
        else
        {
            _ = PickAsync(row.Path);
        }
    }

    private void PressMain()
    {
        switch (MainFocusId)
        {
            case ChooseId:
                Status = null;
                Error = null;
                _pickingFolder = false;
                View = BackgroundView.Browse;
                _levels.Clear();
                _ = ListAsync(null, FirstLevelTitle);
                break;
            case ResetId:
                _ = ResetAsync();
                break;
            case RotationId:
                Status = _rotation!.SetEnabled(!_rotation.Settings.Enabled) ? null : "We could not save that. Please try again.";
                break;
            case FrequencyId:
                var all = Enum.GetValues<RotationFrequency>();
                var next = all[(Array.IndexOf(all, _rotation!.Settings.Frequency) + 1) % all.Length];
                Status = _rotation.SetFrequency(next) ? null : "We could not save that. Please try again.";
                break;
            default:
                Status = null;
                _subFocus = 0;
                View = MainFocusId == SourcesId ? BackgroundView.Sources : MainFocusId == ThemesId ? BackgroundView.Themes : BackgroundView.Folders;
                if (View == BackgroundView.Folders)
                {
                    _ = LoadThemeFoldersAsync();
                }

                break;
        }
    }

    private void PressChoice()
    {
        var id = SubFocusId;
        if (id is null || _rotation is null)
        {
            return;
        }

        Status = null;
        if (id.StartsWith("src:", StringComparison.Ordinal) && Enum.TryParse<RotationSourceKind>(id[4..], out var kind))
        {
            if (!_rotation.SetSource(kind, !_rotation.Settings.IsOn(kind)))
            {
                Status = RotationText.AddKeyFirst + ".";
            }
        }
        else if (id.StartsWith("theme:", StringComparison.Ordinal))
        {
            var theme = id[6..];
            _rotation.SetTheme(theme, !_rotation.Settings.Themes.Contains(theme));
        }
        else if (id.StartsWith("fold:", StringComparison.Ordinal))
        {
            var name = id[5..];
            _rotation.SetFolderTheme(name, !_rotation.Settings.FolderThemes.Contains(name));
        }
        else if (id == PickFolderId)
        {
            _pickingFolder = true;
            Error = null;
            View = BackgroundView.Browse;
            _levels.Clear();
            _ = ListAsync(null, PicturesFolderTitle);
        }
    }

    // Back from Sources, Themes or Your folders: to the main view, on the line that opened it.
    private void LeaveSubView()
    {
        _generation++;
        Busy = null;
        Error = null;
        _mainFocus = View == BackgroundView.Sources ? SourcesId : View == BackgroundView.Themes ? ThemesId : FoldersId;
        View = BackgroundView.Main;
    }

    // In the folder-picking browser: a network folder or a folder opens, "Use this folder" saves the pick.
    private void PressPickRow(Level level, BackgroundRow row)
    {
        if (row.Path == UseMarker)
        {
            _ = PickFolderAsync(level.PickId!, level.PickRel);
        }
        else if (level.Path is null)
        {
            if (_rootIds.TryGetValue(row.Path, out var root))
            {
                _ = ListAsync(row.Path, row.Name, root.Id, "");
            }
        }
        else
        {
            _ = ListAsync(row.Path, row.Name, level.PickId, RomsPath.Join(level.PickRel, row.Name));
        }
    }

    private async Task PickFolderAsync(string folderId, string relative)
    {
        var generation = ++_generation;
        Busy = LookingText;
        Changed?.Invoke();
        var ok = false;
        try
        {
            ok = await _rotation!.Folders.UseAsync(folderId, relative);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Shown as the one generic sentence.
        }

        if (generation != _generation)
        {
            return;
        }

        Busy = null;
        if (ok)
        {
            Status = PicturesFolderService.SavedText;
            ReturnFromBrowser();
        }
        else
        {
            Console.Error.WriteLine("couchbox-look: a pictures folder could not be used");
            Error = CouldNotOpenText;
        }

        Changed?.Invoke();
    }

    private async Task LoadThemeFoldersAsync()
    {
        var generation = ++_generation;
        _themeFolders = null;
        _themeFoldersAnswered = false;
        if (!_rotation!.Settings.HasFolder)
        {
            return;
        }

        Busy = LookingText;
        Changed?.Invoke();
        IReadOnlyList<string>? names = null;
        try
        {
            names = await _rotation.Folders.ThemeFoldersAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Shown as the one generic sentence.
        }

        if (generation != _generation)
        {
            return;
        }

        Busy = null;
        _themeFolders = names;
        _themeFoldersAnswered = true;
        Changed?.Invoke();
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
        if (_pickingFolder)
        {
            ReturnFromBrowser();
            return;
        }

        View = BackgroundView.Main;
        _levels.Clear();
        _mainFocus = ChooseId;
    }

    // The folder-picking browser goes back to Your folders (and looks at the chosen folder again).
    private void ReturnFromBrowser()
    {
        _pickingFolder = false;
        _levels.Clear();
        _subFocus = 0;
        View = BackgroundView.Folders;
        _ = LoadThemeFoldersAsync();
    }

    private async Task ResetAsync()
    {
        await _store.ResetAsync();
        Status = ResetText;
        _mainFocus = ChooseId;
        Changed?.Invoke();
    }

    private async Task ListAsync(string? path, string title, string? pickId = null, string pickRel = "")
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
                    foreach (var r in roots.Where(r => r.Id is not null))
                    {
                        _rootIds[r.Path] = (r.Id!, r.Name);
                    }

                    return new BackgroundListing([.. roots.Select(r => new BackgroundRow(r.Name, r.Path, true))], false);
                }

                var listed = _list(path);
                return _pickingFolder
                    ? new BackgroundListing([new BackgroundRow(UseFolderText, UseMarker, false), .. listed.Rows.Where(r => r.IsFolder)], listed.Truncated)
                    : listed;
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
            _levels.Add(new Level(path, title, listing.Rows, listing.Truncated, pickId, pickRel));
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
            .Select(i => new BackgroundRoot(i.Name, paths.MountPoint(i.Id), i.Id))];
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
