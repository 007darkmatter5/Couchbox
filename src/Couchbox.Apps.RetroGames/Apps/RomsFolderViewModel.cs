using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Apps;

public enum RomsView
{
    Main,
    Browse,

    /// <summary>Step 1 of "Set up library folders": what each starter folder will do, then Proceed or Cancel.</summary>
    Preview,
}

public enum RomsRowKind
{
    /// <summary>A Games network folder (first level) or a folder inside one.</summary>
    Folder,

    /// <summary>"Use this folder": saves the pick.</summary>
    Use,

    /// <summary>"Create ROMs folder": only at the top of a Games folder that has none.</summary>
    Create,
}

/// <summary>One row of the browser. A first-level row carries the network folder it stands for.</summary>
public sealed record RomsRow(RomsRowKind Kind, string Name, FolderItem? Item = null);

/// <summary>
/// Settings > ROMs folder: choose the folder inside a Games network folder that holds the games. It follows the
/// Background browser: levels, Back goes up one, and a look at a share runs on a pool thread with a time limit
/// (inside <see cref="RomsFolderService"/>) while the screen shows "Looking..." and never waits.
/// Paths, folder names and share names are never logged.
/// </summary>
public sealed class RomsFolderViewModel : INavPage
{
    public const string HelpText = "Pick the folder inside your Games folder that holds your games.";
    public const string ChooseText = "Choose ROMs folder";
    public const string CreateFoldersText = StandardFolders.ButtonText;
    public const string FoldersHelpText = "Shows what the Import and Needs attention folders in your ROMs folder need, then makes the missing ones when you press Proceed. Nothing is made until then.";
    public const string PreviewTitle = "Set up library folders";
    public const string NotChosenText = "Not chosen yet";
    public const string UseText = "Use this folder";
    public const string CreateText = "Create ROMs folder";
    public const string LookingText = "Looking...";
    public const string TruncatedText = "Showing the first 500.";
    public const string FirstLevelTitle = "Games folders";

    // One level of the browser. The first level (Folder null) lists the Games network folders.
    private sealed record Level(FolderItem? Folder, string Path, string Title, IReadOnlyList<RomsRow> Rows, bool Truncated, string? Message)
    {
        public int Focus { get; set; }
    }

    private readonly RomsFolderService _service;
    private readonly List<Level> _levels = [];
    private int _generation;

    private readonly StandardFolders? _standard;
    private int _mainFocus;

    public RomsFolderViewModel(RomsFolderService service, StandardFolders? standard = null)
    {
        _service = service;
        _standard = standard;
        Work = LoadCurrentAsync();
    }

    public event Action? Changed;

    /// <summary>The last background step (first look, a listing, a save). Tests await it.</summary>
    public Task Work { get; private set; }

    public RomsView View { get; private set; }

    /// <summary>"Network folder / path" for the saved pick, or null when none.</summary>
    public string? Current { get; private set; }

    /// <summary>"ROMs folder saved." on the main view.</summary>
    public string? Status { get; private set; }

    /// <summary>The look at the ROMs folder shown on the Preview view (nothing made yet).</summary>
    public StandardFoldersPreview? Preview { get; private set; }

    /// <summary>The buttons under the preview: Proceed and Cancel, or just Close when there is nothing to create.</summary>
    public IReadOnlyList<string> PreviewButtons => Preview is { CanProceed: true } ? [StandardFolders.ProceedText, StandardFolders.CancelText] : [StandardFolders.CloseText];

    /// <summary>The focused preview button (Proceed first).</summary>
    public int PreviewFocus { get; private set; }

    /// <summary>True while <see cref="Status"/> says the library folders could not be made.</summary>
    public bool StatusIsProblem { get; private set; }

    /// <summary>The focused button on the main view: 0 Choose ROMs folder, 1 Create library folders.</summary>
    public int MainFocus => _mainFocus;

    /// <summary>True while the library folders are being looked at or made.</summary>
    public bool Making { get; private set; }

    /// <summary>An error line on the browser.</summary>
    public string? Error { get; private set; }

    /// <summary>The wait line while a folder is being listed, else null.</summary>
    public string? Busy { get; private set; }

    public string CurrentText => Current ?? NotChosenText;

    public string Title => _levels.Count == 0 ? FirstLevelTitle : _levels[^1].Title;

    public IReadOnlyList<RomsRow> Rows => _levels.Count == 0 ? [] : _levels[^1].Rows;

    public bool Truncated => _levels.Count > 0 && _levels[^1].Truncated;

    /// <summary>A plain sentence for the level shown (no Games folder yet, a read-only folder).</summary>
    public string? Message => _levels.Count == 0 ? null : _levels[^1].Message;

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
                if (View == RomsView.Preview)
                {
                    CancelPreview();
                    break;
                }

                if (View != RomsView.Browse)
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

    /// <summary>A mouse click on a main button (0 Choose ROMs folder, 1 Create library folders).</summary>
    public void ActivateMain(int index = 0)
    {
        if (View == RomsView.Main)
        {
            _mainFocus = Math.Clamp(index, 0, 1);
            Press();
            Changed?.Invoke();
        }
    }

    /// <summary>A mouse click on a preview button.</summary>
    public void ActivatePreview(int index)
    {
        if (View == RomsView.Preview && index >= 0 && index < PreviewButtons.Count)
        {
            PreviewFocus = index;
            Press();
            Changed?.Invoke();
        }
    }

    /// <summary>A mouse click on a browser row.</summary>
    public void ActivateRow(int index)
    {
        if (View != RomsView.Browse || Busy is not null || _levels.Count == 0 || index < 0 || index >= Rows.Count)
        {
            return;
        }

        _levels[^1].Focus = index;
        Press();
        Changed?.Invoke();
    }

    private void Move(int delta)
    {
        if (View == RomsView.Main)
        {
            _mainFocus = Math.Clamp(_mainFocus + delta, 0, 1);
        }
        else if (View == RomsView.Preview)
        {
            PreviewFocus = Math.Clamp(PreviewFocus + delta, 0, PreviewButtons.Count - 1);
        }
        else if (View == RomsView.Browse && Busy is null && _levels.Count > 0 && Rows.Count > 0)
        {
            var level = _levels[^1];
            level.Focus = Math.Clamp(level.Focus + delta, 0, level.Rows.Count - 1);
        }
    }

    private void Press()
    {
        if (View == RomsView.Main && _mainFocus == 1)
        {
            if (!Making)
            {
                Work = PreviewFoldersAsync();
            }

            return;
        }

        if (View == RomsView.Preview)
        {
            if (!Making && Preview is { CanProceed: true } && PreviewFocus == 0)
            {
                Work = ProceedAsync();
            }
            else if (!Making)
            {
                CancelPreview();
            }

            return;
        }

        if (View == RomsView.Main)
        {
            Status = null;
            StatusIsProblem = false;
            Error = null;
            View = RomsView.Browse;
            _levels.Clear();
            Work = ListAsync(null, string.Empty, FirstLevelTitle);
            return;
        }

        if (Busy is not null || _levels.Count == 0 || Rows.Count == 0)
        {
            return;
        }

        var level = _levels[^1];
        var row = level.Rows[Math.Clamp(level.Focus, 0, level.Rows.Count - 1)];
        Error = null;
        switch (row.Kind)
        {
            case RomsRowKind.Use:
                Work = UseAsync(level);
                break;
            case RomsRowKind.Create:
                Work = CreateAsync(level);
                break;
            case RomsRowKind.Folder when level.Folder is null:
                Work = ListAsync(row.Item, string.Empty, row.Name);
                break;
            default:
                Work = ListAsync(level.Folder, RomsPath.Join(level.Path, row.Name), row.Name);
                break;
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
            // The level we come back to is listed again (a folder may have been made inside it), with the focus
            // on the row we came from. The old rows stay on screen until the new ones are in.
            var from = _levels[^1].Title;
            _levels.RemoveAt(_levels.Count - 1);
            var parent = _levels[^1];
            Work = ListAsync(parent.Folder, parent.Path, parent.Title, from);
        }
        else
        {
            BackToMain();
        }
    }

    // Step 1: look only. Nothing is made until Proceed.
    private async Task PreviewFoldersAsync()
    {
        if (_standard is null)
        {
            return;
        }

        var generation = ++_generation;
        Making = true;
        Status = LookingText;
        StatusIsProblem = false;
        Changed?.Invoke();
        StandardFoldersPreview preview;
        try
        {
            preview = await _standard.PreviewAsync();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            preview = new StandardFoldersPreview(StandardFoldersOutcome.Unreachable, []);
        }

        if (generation != _generation)
        {
            return;
        }

        Making = false;
        Status = null;
        Preview = preview;
        PreviewFocus = 0;
        View = RomsView.Preview;
        Changed?.Invoke();
    }

    // Step 2: make the missing folders, then back to the main view with what happened.
    private async Task ProceedAsync()
    {
        if (_standard is null)
        {
            return;
        }

        var generation = ++_generation;
        Making = true;
        Changed?.Invoke();
        StandardFoldersResult result;
        try
        {
            result = await _standard.CreateAsync();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            result = new StandardFoldersResult(StandardFoldersOutcome.Unreachable, []);
        }

        if (generation != _generation)
        {
            return;
        }

        Making = false;
        Preview = null;
        Status = result.Text;
        StatusIsProblem = result.IsProblem;
        View = RomsView.Main;
        _mainFocus = 1;
        Changed?.Invoke();
    }

    // Back/Esc or Cancel: nothing was made; a late answer is dropped.
    private void CancelPreview()
    {
        _generation++;
        Making = false;
        Preview = null;
        Status = null;
        StatusIsProblem = false;
        View = RomsView.Main;
        _mainFocus = 1;
    }

    private void BackToMain()
    {
        _mainFocus = 0;
        View = RomsView.Main;
        _levels.Clear();
    }

    private async Task LoadCurrentAsync()
    {
        try
        {
            Current = await _service.CurrentAsync();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            Current = null;
        }

        Changed?.Invoke();
    }

    // folder null lists the Games folders; otherwise one folder inside that Games folder. With refocus set, the
    // level shown is replaced by the new listing and the focus goes to the row of that name (else stays put).
    private async Task ListAsync(FolderItem? folder, string path, string title, string? refocus = null)
    {
        var generation = ++_generation;
        Busy = LookingText;
        Changed?.Invoke();

        Level? level = null;
        try
        {
            if (folder is null)
            {
                var items = await _service.GamesFoldersAsync();
                level = new Level(null, string.Empty, FirstLevelTitle,
                    [.. items.Select(i => new RomsRow(RomsRowKind.Folder, i.Name, i))], false,
                    items.Count == 0 ? RomsFolderService.NoGamesFolderText : null);
            }
            else if (await _service.ListAsync(folder, path) is { } listing)
            {
                level = BuildLevel(folder, path, title, listing);
            }
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            // Shown as the one generic sentence.
        }

        if (generation != _generation)
        {
            return;
        }

        Busy = null;
        if (level is null)
        {
            Console.Error.WriteLine("couchbox-games: a folder could not be listed");
            Error = RomsFolderService.CouldNotOpenText;
            if (_levels.Count == 0)
            {
                _levels.Add(new Level(null, string.Empty, FirstLevelTitle, [], false, null));
            }
        }
        else if (refocus is null)
        {
            _levels.Add(level);
        }
        else
        {
            var old = _levels[^1];
            var at = level.Rows.ToList().FindIndex(r => r.Kind == RomsRowKind.Folder && r.Name == refocus);
            level.Focus = Math.Clamp(at >= 0 ? at : old.Focus, 0, Math.Max(level.Rows.Count - 1, 0));
            _levels[^1] = level;
        }

        Changed?.Invoke();
    }

    private static Level BuildLevel(FolderItem folder, string path, string title, RomsListing listing)
    {
        var rows = new List<RomsRow>();
        string? message = null;
        if (path.Length > 0)
        {
            rows.Add(new RomsRow(RomsRowKind.Use, UseText));
        }
        else if (!listing.HasRomsChild)
        {
            // The top of a Games folder with no ROMs folder: make one, or say why Couchbox can't.
            if (folder.Access == FolderAccess.ReadWrite)
            {
                rows.Add(new RomsRow(RomsRowKind.Create, CreateText));
            }
            else
            {
                message = RomsFolderService.ReadOnlyText;
            }
        }

        rows.AddRange(listing.Folders.Select(n => new RomsRow(RomsRowKind.Folder, n)));
        return new Level(folder, path, title, rows, listing.Truncated, message);
    }

    private async Task UseAsync(Level level)
    {
        var generation = ++_generation;
        Busy = LookingText;
        Changed?.Invoke();

        var saved = false;
        try
        {
            saved = await _service.UseAsync(level.Folder?.Id, level.Path);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            // Shown as the one generic sentence.
        }

        if (generation != _generation)
        {
            return;
        }

        Busy = null;
        if (saved)
        {
            Current = await _service.CurrentAsync();
            Status = RomsFolderService.SavedText;
            StatusIsProblem = false;
            BackToMain();
        }
        else
        {
            Error = RomsFolderService.CouldNotOpenText;
        }

        Changed?.Invoke();
    }

    private async Task CreateAsync(Level level)
    {
        var generation = ++_generation;
        Busy = LookingText;
        Changed?.Invoke();

        var outcome = RomsOutcome.Failed;
        try
        {
            outcome = await _service.CreateAsync(level.Folder?.Id);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            // Shown as the one generic sentence.
        }

        if (generation != _generation)
        {
            return;
        }

        if (outcome == RomsOutcome.Ok)
        {
            // Open the new folder: the next row is "Use this folder".
            Work = ListAsync(level.Folder, RomsFolderService.RomsName, RomsFolderService.RomsName);
            await Work;
            return;
        }

        Busy = null;
        Error = outcome == RomsOutcome.ReadOnly ? RomsFolderService.ReadOnlyText : RomsFolderService.CouldNotOpenText;
        Changed?.Invoke();
    }
}
