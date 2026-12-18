using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Folders;

namespace Couchbox.Launcher.Apps;

public enum RecompsRowKind
{
    /// <summary>A Games network folder (first level) or a folder inside one.</summary>
    Folder,

    /// <summary>"Use this folder": saves the pick.</summary>
    Use,

    /// <summary>"Create Recomps folder": only at the top of a Games folder that has none.</summary>
    Create,
}

public sealed record RecompsRow(RecompsRowKind Kind, string Name, FolderItem? Item = null);

/// <summary>
/// Recomps, Recomps folder: choose the folder inside a Games network folder that holds the recomps. It is the same browser as Retro Games' ROMs folder
/// picker (levels, Back goes up one, a look at a share runs on a pool thread with a time limit while the screen says "Looking..."), but it saves to
/// Recomps' own setting and never touches the ROMs folder. This is the only setting of the app; it sits behind the PIN. Paths and names are never logged.
/// </summary>
public sealed class RecompsFolderViewModel : INavPage
{
    public const string HelpText = "Pick the folder inside your Games folder that holds your recomps. It is not your ROMs folder.";
    public const string ChooseText = "Choose recomps folder";
    public const string NotChosenText = "Not chosen yet";
    public const string UseText = "Use this folder";
    public const string CreateText = "Create Recomps folder";
    public const string LookingText = "Looking...";
    public const string TruncatedText = "Showing the first 500.";
    public const string FirstLevelTitle = "Games folders";
    public const string SavedText = "Recomps folder saved.";
    public const string CouldNotOpenText = "Couldn't open that folder.";

    private sealed record Level(FolderItem? Folder, string Path, string Title, IReadOnlyList<RecompsRow> Rows, bool Truncated, string? Message)
    {
        public int Focus { get; set; }
    }

    private readonly RecompsFolderService _service;
    private readonly List<Level> _levels = [];
    private int _generation;

    public RecompsFolderViewModel(RecompsFolderService service)
    {
        _service = service;
        Work = LoadCurrentAsync();
    }

    public event Action? Changed;

    /// <summary>The pick was saved: the page goes back to the grid, which looks at the new folder.</summary>
    public event Action? Saved;

    public Task Work { get; private set; }

    /// <summary>True on the browser; false on the main view (the saved pick and the one button).</summary>
    public bool Browsing { get; private set; }

    public string? Current { get; private set; }

    public string? Error { get; private set; }

    public string? Busy { get; private set; }

    public string CurrentText => Current ?? NotChosenText;

    public string Title => _levels.Count == 0 ? FirstLevelTitle : _levels[^1].Title;

    public IReadOnlyList<RecompsRow> Rows => _levels.Count == 0 ? [] : _levels[^1].Rows;

    public bool Truncated => _levels.Count > 0 && _levels[^1].Truncated;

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
                if (!Browsing)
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

    /// <summary>A mouse click on the main button.</summary>
    public void ActivateMain()
    {
        if (!Browsing)
        {
            Press();
            Changed?.Invoke();
        }
    }

    /// <summary>A mouse click on a browser row.</summary>
    public void ActivateRow(int index)
    {
        if (!Browsing || Busy is not null || _levels.Count == 0 || index < 0 || index >= Rows.Count)
        {
            return;
        }

        _levels[^1].Focus = index;
        Press();
        Changed?.Invoke();
    }

    private void Move(int delta)
    {
        if (Browsing && Busy is null && _levels.Count > 0 && Rows.Count > 0)
        {
            var level = _levels[^1];
            level.Focus = Math.Clamp(level.Focus + delta, 0, level.Rows.Count - 1);
        }
    }

    private void Press()
    {
        if (!Browsing)
        {
            Error = null;
            Browsing = true;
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
            case RecompsRowKind.Use:
                Work = UseAsync(level);
                break;
            case RecompsRowKind.Create:
                Work = CreateAsync(level);
                break;
            case RecompsRowKind.Folder when level.Folder is null:
                Work = ListAsync(row.Item, string.Empty, row.Name);
                break;
            default:
                Work = ListAsync(level.Folder, RomsPath.Join(level.Path, row.Name), row.Name);
                break;
        }
    }

    // Back while waiting gives up the wait; otherwise one level up, and from the first level to the main view.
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

    private void BackToMain()
    {
        Browsing = false;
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
                    [.. items.Select(i => new RecompsRow(RecompsRowKind.Folder, i.Name, i))], false,
                    items.Count == 0 ? RecompsFolderService.NoGamesFolderText : null);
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
            Error = CouldNotOpenText;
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
            var at = level.Rows.ToList().FindIndex(r => r.Kind == RecompsRowKind.Folder && r.Name == refocus);
            level.Focus = Math.Clamp(at >= 0 ? at : old.Focus, 0, Math.Max(level.Rows.Count - 1, 0));
            _levels[^1] = level;
        }

        Changed?.Invoke();
    }

    private static Level BuildLevel(FolderItem folder, string path, string title, RecompsListing listing)
    {
        var rows = new List<RecompsRow>();
        string? message = null;
        if (path.Length > 0)
        {
            rows.Add(new RecompsRow(RecompsRowKind.Use, UseText));
        }
        else if (!listing.HasRecompsChild)
        {
            // The top of a Games folder with no Recomps folder: make one, or say why Couchbox can't.
            if (folder.Access == FolderAccess.ReadWrite)
            {
                rows.Add(new RecompsRow(RecompsRowKind.Create, CreateText));
            }
            else
            {
                message = RecompsFolderService.ReadOnlyText;
            }
        }

        rows.AddRange(listing.Folders.Select(n => new RecompsRow(RecompsRowKind.Folder, n)));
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
            BackToMain();
            Changed?.Invoke();
            Saved?.Invoke();
            return;
        }

        Error = CouldNotOpenText;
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
            Work = ListAsync(level.Folder, RecompsFolderService.FolderName, RecompsFolderService.FolderName);
            await Work;
            return;
        }

        Busy = null;
        Error = outcome == RomsOutcome.ReadOnly ? RecompsFolderService.ReadOnlyText : CouldNotOpenText;
        Changed?.Invoke();
    }
}
