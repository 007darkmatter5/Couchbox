using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

public enum GlView
{
    Main,
    Looking,
    Preview,
    List,
    Confirm,
    Working,
    Done,
    EmptyOffer,
    Attention,
    AttentionItem,
    IdentifySystem,
    IdentifySearch,
    IdentifyConfirm,
    UndoList,
    UndoConfirm,
    Message,
}

/// <summary>One button of a Games library screen. A greyed one is shown but can't be pressed.</summary>
public sealed record GlItem(string Id, string Label, string? Detail = null, bool Enabled = true);

/// <summary>
/// Retro Games > Games library on the TV. Every key and every mouse click ends in the same few calls on <see cref="TidyJobs"/>
/// and <see cref="GameTidyService"/>, which the web page uses too. A run goes on in the service on its own task, so leaving
/// this page (Back or Home) never stops it, and coming back shows its progress or what it ended with.
/// Back goes one level up and puts the highlight back on the item that was opened. Nothing here logs a path or a name.
/// </summary>
public sealed class GamesLibraryViewModel : INavPage, IDisposable
{
    public const string TidyId = "tidy";
    public const string StyleId = "style";
    public const string PreferId = "prefer";
    public const string ImportId = "import";
    public const string NeedsId = "needs";
    public const string UndoId = "undo";
    public const string UndoRunId = "undo-run";
    public const string FinishId = "finish";
    public const string ListId = "list";
    public const string GoId = "go";
    public const string CancelId = "cancel";
    public const string YesId = "yes";
    public const string DoneId = "done";
    public const string RemoveEmptyId = "remove-empty";
    public const string KeepEmptyId = "keep-empty";
    public const string TypeId = "type";
    public const string MoveItId = "move-it";
    public const string ActIdentifyId = "act-identify";
    public const string ActConfirmId = "act-confirm";
    public const string ActKeepId = "act-keep";
    public const string ActPutBackId = "act-putback";

    public const string TidyText = "Tidy up my library";
    public const string LookingText = "Looking at your games…";
    public const string PleaseWaitText = "Please don't turn off the Couchbox.";
    public const string InterruptedText = "A tidy-up was interrupted.";
    public const string UndoThisRunText = "Undo this run";
    public const string FinishItText = "Finish it";
    public const string NothingToDoText = "Everything is already tidy.";
    public const string NothingNeedsText = "Nothing needs attention.";
    public const string TypeToSearchText = "Type part of the name";
    public const string NoMatchText = "No games match.";
    public const string NewerFirstText = GameTidyService.NewerFirstText;
    public const string SearchLabel = "Search game names";
    private const int MaxSearch = 40;
    private const int Window = 8;
    private const int ListWindow = 11;

    private static readonly TidyStyle[] StyleCycle = [TidyStyle.Couchbox, TidyStyle.EsDe, TidyStyle.Plain];

    private readonly TidyJobs _jobs;
    private readonly GameTidyService _svc;
    private readonly Stack<(GlView View, string FocusId)> _back = new();
    private TidyStatus? _status;
    private IReadOnlyList<AttentionItem> _attention = [];
    private IReadOnlyList<TidyRunSummary> _runs = [];
    private AttentionItem? _item;
    private string? _systemId;
    private string? _gameName;
    private AttentionPreview? _identifyPreview;
    private IReadOnlyList<string> _matches = [];
    private TidyRunSummary? _undoRun;
    private string? _focusId;
    private List<string> _lines = [];
    private bool _disposed;

    public GamesLibraryViewModel(TidyJobs jobs)
    {
        _jobs = jobs;
        _svc = jobs.Service;
        _jobs.Changed += OnJobsChanged;
        Resume();
        Work = LoadAsync();
    }

    public event Action? Changed;

    /// <summary>The last background step. Tests await it.</summary>
    public Task Work { get; private set; }

    public GlView View { get; private set; }

    /// <summary>A plain line above the buttons: what the last action said.</summary>
    public string? Status { get; private set; }

    /// <summary>The wait line while something is looked at or listed.</summary>
    public string? Busy { get; private set; }

    public KeyboardModel? Keyboard { get; private set; }

    public int ListOffset { get; private set; }

    public IReadOnlyList<string> VisibleLines => _lines.Skip(ListOffset).Take(ListWindow).ToList();

    public int LineCount => _lines.Count;

    public AttentionItem? Item => _item;

    public TidyPreview? Preview => _jobs.Preview;

    public TidyResult? Result => _jobs.Result;

    public string? SystemName => GameTidyService.IdentifySystems.FirstOrDefault(s => s.Id == _systemId).Name;

    public AttentionPreview? IdentifyLine => _identifyPreview;

    public bool IsImport => _jobs.Kind == TidyPreviewKind.Import;

    public string FocusId => _focusId ?? FirstEnabled();

    // ---- what each screen shows ----

    public string Title => View switch
    {
        GlView.Main => "Games library",
        GlView.Looking => LookingText,
        GlView.Preview or GlView.List or GlView.Confirm => IsImport ? "Import" : TidyText,
        GlView.Working => _jobs.Progress?.Phase is "Putting things back…" ? "Putting things back" : IsImport ? "Filing your games" : "Tidying your games",
        GlView.Done => "Done",
        GlView.EmptyOffer => "Empty folders",
        GlView.Attention => "Needs attention",
        GlView.AttentionItem => "Needs attention",
        GlView.IdentifySystem or GlView.IdentifySearch or GlView.IdentifyConfirm => "What is this?",
        GlView.UndoList or GlView.UndoConfirm => "Undo tidy-up",
        _ => "Games library",
    };

    /// <summary>The lines of text above the buttons, plain words.</summary>
    public IReadOnlyList<string> Text
    {
        get
        {
            var lines = new List<string>();
            switch (View)
            {
                case GlView.Main:
                    if (_status is { } s)
                    {
                        if (s.Interrupted is not null)
                        {
                            lines.Add(InterruptedText);
                        }

                        lines.AddRange(s.Notes);
                    }

                    break;
                case GlView.Looking:
                    lines.Add(LookingProgress());
                    break;
                case GlView.Preview when Preview is { } p:
                    lines.AddRange(SummaryLines(p));
                    break;
                case GlView.Confirm when Preview is { } p:
                    lines.Add(ConfirmSentence(p));
                    break;
                case GlView.Working:
                    lines.Add(WorkingLine());
                    lines.Add(PleaseWaitText);
                    break;
                case GlView.Done:
                    lines.AddRange(DoneLines());
                    break;
                case GlView.EmptyOffer when Result?.EmptyFolders is { } offer:
                    lines.Add($"{offer.Count} {(offer.Count == 1 ? "folder is" : "folders are")} empty now. Remove {(offer.Count == 1 ? "it" : "them")}?");
                    break;
                case GlView.Attention:
                    if (_attention.Count == 0)
                    {
                        lines.Add(NothingNeedsText);
                    }

                    break;
                case GlView.AttentionItem when _item is { } i:
                    lines.Add(i.FileName);
                    lines.Add(i.Reason);
                    if (i.Blocked is { } blocked)
                    {
                        lines.Add(blocked);
                    }

                    break;
                case GlView.IdentifySystem:
                    lines.Add("Which system is this game for?");
                    break;
                case GlView.IdentifySearch:
                    if (SearchText.Length == 0)
                    {
                        lines.Add(TypeToSearchText);
                    }
                    else if (_matches.Count == 0)
                    {
                        lines.Add(NoMatchText);
                    }

                    break;
                case GlView.IdentifyConfirm when _identifyPreview is { } line:
                    lines.Add(IdentifyLineText(line));
                    if (line.Note is { } note)
                    {
                        lines.Add(note);
                    }

                    break;
                case GlView.UndoList:
                    if (_runs.Count == 0)
                    {
                        lines.Add("Nothing to undo.");
                    }

                    break;
                case GlView.UndoConfirm when _undoRun is { } run:
                    lines.Add(UndoSentence(run));
                    break;
                case GlView.Message:
                    break;
            }

            return lines;
        }
    }

    public IReadOnlyList<GlItem> Items => View switch
    {
        GlView.Main => MainItems(),
        GlView.Preview when Preview is { } p => PreviewItems(p),
        GlView.List => [new GlItem(CancelId, "Back to the summary")],
        GlView.Confirm => [new GlItem(YesId, IsImport ? "Yes, file them" : "Yes, tidy up"), new GlItem(CancelId, "Cancel")],
        GlView.Done => DoneItems(),
        GlView.EmptyOffer => [new GlItem(RemoveEmptyId, "Remove empty folders"), new GlItem(KeepEmptyId, "Keep them")],
        GlView.Attention => _attention.Select(a => new GlItem("a:" + a.Id, a.FileName, a.Reason)).ToList(),
        GlView.AttentionItem when _item is { } i => ActionItems(i),
        GlView.IdentifySystem => GameTidyService.IdentifySystems.Select(s => new GlItem("s:" + s.Id, s.Name)).ToList(),
        GlView.IdentifySearch => SearchItems(),
        GlView.IdentifyConfirm => [new GlItem(MoveItId, "Move it"), new GlItem(CancelId, "Cancel")],
        GlView.UndoList => _runs.Select(r => new GlItem("r:" + r.Id, r.Summary, null, r.CanUndo)).ToList(),
        GlView.UndoConfirm => [new GlItem(YesId, "Yes, undo"), new GlItem(CancelId, "Cancel")],
        GlView.Message => [new GlItem(DoneId, "OK")],
        _ => [],
    };

    /// <summary>The buttons shown now: all of a short list, a window around the highlight in a long one.</summary>
    public IReadOnlyList<GlItem> VisibleItems
    {
        get
        {
            var items = Items;
            return items.Count <= Window ? items : items.Skip(VisibleStart).Take(Window).ToList();
        }
    }

    public int VisibleStart
    {
        get
        {
            var items = Items;
            if (items.Count <= Window)
            {
                return 0;
            }

            var at = Math.Max(0, items.ToList().FindIndex(i => i.Id == FocusId));
            return Math.Clamp(at - (Window / 2), 0, items.Count - Window);
        }
    }

    // An empty box lists nothing (the whole list is not a search).
    private IReadOnlyList<string> Find(string text) =>
        text.Trim().Length == 0 ? [] : GameTidyService.SearchGames(_systemId ?? "nes", text);

    public string SearchText => Keyboard?.Text ?? _search;

    private string _search = string.Empty;

    // ---- labels ----

    public static string StyleName(TidyStyle style) => style switch
    {
        TidyStyle.EsDe => "RetroArch / ES-DE style",
        TidyStyle.Plain => "Plain names",
        _ => "Couchbox style",
    };

    private IReadOnlyList<GlItem> MainItems()
    {
        var items = new List<GlItem>();
        var settings = _svc.Settings;
        var s = _status;
        if (s?.Interrupted is { } cut)
        {
            items.Add(new GlItem(UndoRunId, UndoThisRunText));
            items.Add(new GlItem(FinishId, FinishItText));
        }

        items.Add(new GlItem(TidyId, TidyText));
        items.Add(new GlItem(StyleId, "Style: " + StyleName(settings.Style)));
        items.Add(new GlItem(PreferId, "Prefer compressed copies: " + (settings.PreferCompressed ? "On" : "Off")));
        if (s is { ImportCount: > 0 })
        {
            items.Add(new GlItem(ImportId, $"Import ({s.ImportCount} new)"));
        }

        if (s is { NeedsAttentionCount: > 0 })
        {
            items.Add(new GlItem(NeedsId, $"Needs attention ({s.NeedsAttentionCount})"));
        }

        if (s is { Runs.Count: > 0 })
        {
            items.Add(new GlItem(UndoId, "Undo tidy-up"));
        }

        return items;
    }

    private IReadOnlyList<GlItem> PreviewItems(TidyPreview p)
    {
        var items = new List<GlItem>();
        if (p.Groups.Any(g => g.Count > 0))
        {
            items.Add(new GlItem(ListId, "See the list"));
        }

        items.Add(new GlItem(GoId, IsImport ? "File them" : "Tidy up", null, p.CanApply));
        items.Add(new GlItem(CancelId, "Cancel"));
        return items;
    }

    private IReadOnlyList<string> SummaryLines(TidyPreview p)
    {
        var lines = new List<string> { (IsImport ? "Import" : TidyText) + " — " + StyleName(p.Style) };
        if (IsImport)
        {
            var n = p.Moved + p.Converted;
            lines.Add(n == 0 ? "No new games to file" : $"{n} new {(n == 1 ? "game" : "games")} ready to file");
        }
        else
        {
            if (p.Moved > 0)
            {
                lines.Add($"{p.Moved} {(p.Moved == 1 ? "game" : "games")} will be moved or renamed");
            }

            if (p.Converted > 0)
            {
                lines.Add($"{p.Converted} .7z {(p.Converted == 1 ? "game" : "games")} will be converted to .zip");
            }

            if (p.AlreadyTidy > 0)
            {
                lines.Add($"{p.AlreadyTidy} {(p.AlreadyTidy == 1 ? "game is" : "games are")} already tidy");
            }
        }

        if (p.NeedsAttention > 0)
        {
            lines.Add($"{p.NeedsAttention} {(p.NeedsAttention == 1 ? "file" : "files")} will go to Needs attention");
        }

        foreach (var u in p.Unsupported)
        {
            lines.Add($"{u.Name}: {u.Files} {(u.Files == 1 ? "file" : "files")} — System not supported yet");
        }

        if (p.NothingToDo)
        {
            lines.Add(IsImport ? "Nothing to file." : NothingToDoText);
        }

        lines.AddRange(p.Notes);
        if (p.Blocked is { } blocked)
        {
            lines.Add(blocked);
        }

        return lines;
    }

    public static string ConfirmSentence(TidyPreview p)
    {
        var parts = new List<string>();
        var n = p.Moved;
        if (p.Kind == TidyPreviewKind.Import)
        {
            n += p.Converted;
            parts.Add($"file {n} new {(n == 1 ? "game" : "games")}");
        }
        else
        {
            if (p.Moved > 0)
            {
                parts.Add($"move {p.Moved} {(p.Moved == 1 ? "game" : "games")}");
            }

            if (p.Converted > 0)
            {
                parts.Add($"convert {p.Converted} .7z {(p.Converted == 1 ? "game" : "games")} to .zip");
            }
        }

        if (p.NeedsAttention > 0)
        {
            parts.Add($"put {p.NeedsAttention} {(p.NeedsAttention == 1 ? "file" : "files")} in Needs attention");
        }

        if (parts.Count == 0)
        {
            return "Go ahead?";
        }

        var sentence = parts.Count switch
        {
            1 => parts[0],
            2 => parts[0] + " and " + parts[1],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + ", and " + parts[^1],
        };
        return char.ToUpperInvariant(sentence[0]) + sentence[1..] + "?";
    }

    public static string UndoSentence(TidyRunSummary run) =>
        $"Put the files back the way they were before this? {run.Summary}";

    private string LookingProgress() =>
        _jobs.Progress is { Progress.Total: > 0 } p ? $"{LookingText} {p.Progress.Done} of {p.Progress.Total}" : LookingText;

    public double ProgressFraction => _jobs.Progress is { Progress.Total: > 0 } p ? Math.Clamp((double)p.Progress.Done / p.Progress.Total, 0, 1) : 0;

    private string WorkingLine() =>
        _jobs.Progress is { } p ? (p.Progress.Total > 0 ? $"{p.Phase} {p.Progress.Done} of {p.Progress.Total}" : p.Phase) : "Working…";

    private IReadOnlyList<string> DoneLines()
    {
        var lines = new List<string>();
        if (_jobs.UndoOutcome is { } undo)
        {
            lines.Add(undo.Message);
            return lines;
        }

        if (Result is { } r)
        {
            lines.Add(IsImport && r.Outcome == TidyOutcome.Done ? ImportSentence(r) : r.Message);
        }
        else if (_jobs.Error is { } error)
        {
            lines.Add(error);
        }

        return lines;
    }

    public static string ImportSentence(TidyResult r)
    {
        var parts = new List<string> { $"{r.Moved + r.Converted} new {(r.Moved + r.Converted == 1 ? "game" : "games")} filed" };
        if (r.NeedsAttention > 0)
        {
            parts.Add($"{r.NeedsAttention} {(r.NeedsAttention == 1 ? "file" : "files")} in Needs attention");
        }

        return "Done. " + string.Join(", ", parts) + ".";
    }

    private IReadOnlyList<GlItem> DoneItems()
    {
        var items = new List<GlItem>();
        if (Result is { RunId: not null } r && r.Outcome is TidyOutcome.Done or TidyOutcome.Stopped)
        {
            if (r.Outcome == TidyOutcome.Stopped)
            {
                items.Add(new GlItem(FinishId, FinishItText));
            }

            if (r.DoneSteps > 0 || r.Moved + r.Converted + r.NeedsAttention > 0)
            {
                items.Add(new GlItem(UndoRunId, UndoThisRunText));
            }
        }

        items.Add(new GlItem(DoneId, "Done"));
        return items;
    }

    private IReadOnlyList<GlItem> ActionItems(AttentionItem i)
    {
        var items = new List<GlItem>();
        foreach (var a in i.Actions)
        {
            items.Add(a switch
            {
                AttentionAction.Identify => new GlItem(ActIdentifyId, "Identify"),
                AttentionAction.Confirm => new GlItem(ActConfirmId, i.SuggestedName is { } n ? $"Confirm: {n}" : "Confirm"),
                AttentionAction.KeepThisCopy => new GlItem(ActKeepId, "Keep this copy instead"),
                _ => new GlItem(ActPutBackId, "Put back"),
            });
        }

        items.Add(new GlItem(CancelId, "Back"));
        return items;
    }

    private IReadOnlyList<GlItem> SearchItems()
    {
        var items = new List<GlItem>();
        if (Keyboard is null)
        {
            items.Add(new GlItem(TypeId, SearchText.Length == 0 ? TypeToSearchText : "Search: " + SearchText));
        }

        for (var i = 0; i < _matches.Count; i++)
        {
            items.Add(new GlItem("g:" + i, _matches[i]));
        }

        return items;
    }

    /// <summary>"Needs attention/x.zip -> SNES/Super Mario World (USA).zip": the service's From already starts with the Needs attention folder.</summary>
    public static string IdentifyLineText(AttentionPreview line) => $"{line.From} -> {line.To}";

    // ---- loading ----

    private async Task LoadAsync()
    {
        try
        {
            var status = await _svc.GetStatusAsync();
            if (_disposed)
            {
                return;
            }

            _status = status;
            _runs = status.Runs;
        }
        catch (Exception)
        {
            _status = null;
        }

        Fire();
    }

    // The screen to come back to: a run still going, what it ended with, or a preview still waiting.
    private void Resume()
    {
        View = _jobs.State switch
        {
            TidyJobState.Looking => GlView.Looking,
            TidyJobState.Working => GlView.Working,
            _ => _jobs.Result is not null || _jobs.UndoOutcome is not null || _jobs.Error is not null
                ? GlView.Done
                : _jobs.Preview is not null ? GlView.Preview : GlView.Main,
        };
        _focusId = null;
    }

    private void OnJobsChanged()
    {
        if (_disposed)
        {
            return;
        }

        switch (_jobs.State)
        {
            case TidyJobState.Looking:
                View = GlView.Looking;
                break;
            case TidyJobState.Working:
                View = GlView.Working;
                break;
            default:
                if (View is GlView.Looking or GlView.Working)
                {
                    var wasLooking = View == GlView.Looking;
                    if (wasLooking)
                    {
                        View = _jobs.Preview is not null ? GlView.Preview : GlView.Main;
                        if (_jobs.Error is { } e)
                        {
                            Status = e;
                            _jobs.Clear();
                        }
                    }
                    else
                    {
                        View = GlView.Done;
                        _back.Clear();
                        Work = LoadAsync();
                    }

                    SetFocus(null);
                }

                break;
        }

        Fire();
    }

    private void Fire() => Changed?.Invoke();

    // ---- focus ----

    private string FirstEnabled() => Items.FirstOrDefault(i => i.Enabled)?.Id ?? string.Empty;

    private void SetFocus(string? id) => _focusId = id;

    private int FocusIndex
    {
        get
        {
            var items = Items;
            var at = items.ToList().FindIndex(i => i.Id == FocusId);
            return at < 0 ? 0 : at;
        }
    }

    private void Move(int step)
    {
        var items = Items;
        var at = FocusIndex;
        for (var next = at + step; next >= 0 && next < items.Count; next += step)
        {
            if (items[next].Enabled)
            {
                _focusId = items[next].Id;
                return;
            }
        }
    }

    private void Go(GlView next, string? focus = null, bool push = true)
    {
        if (push)
        {
            _back.Push((View, FocusId));
        }

        View = next;
        _focusId = focus;
        Status = null;
    }

    private void GoBack()
    {
        if (_back.TryPop(out var from))
        {
            View = from.View;
            _focusId = Items.Any(i => i.Id == from.FocusId) ? from.FocusId : null;
        }
        else
        {
            View = GlView.Main;
            _focusId = null;
        }
    }

    // ---- keys ----

    public bool Handle(NavCommand command)
    {
        if (_disposed)
        {
            return false;
        }

        var used = HandleCore(command);
        Fire();
        return used;
    }

    private bool HandleCore(NavCommand command)
    {
        if (Keyboard is { } keyboard)
        {
            var outcome = keyboard.Apply(command);
            _matches = Find(keyboard.Text);
            if (outcome == KeyboardOutcome.Done)
            {
                _search = keyboard.Text;
                Keyboard = null;
                _focusId = _matches.Count > 0 ? "g:0" : TypeId;
            }
            else if (outcome == KeyboardOutcome.Cancelled)
            {
                _search = keyboard.Text;
                Keyboard = null;
                if (_search.Length == 0)
                {
                    GoBack();
                }
                else
                {
                    _focusId = _matches.Count > 0 ? "g:0" : TypeId;
                }
            }

            return true;
        }

        switch (View)
        {
            case GlView.Looking:
                if (command == NavCommand.Back)
                {
                    LeaveLooking();
                }

                return true;
            case GlView.Working:
                // Keys do nothing harmful here. Back leaves the page; the run goes on in the service.
                return command != NavCommand.Back;
            case GlView.List:
                return HandleList(command);
        }

        switch (command)
        {
            case NavCommand.Up or NavCommand.Left:
                Move(-1);
                return true;
            case NavCommand.Down or NavCommand.Right:
                Move(1);
                return true;
            case NavCommand.Select:
                Activate(FocusId);
                return true;
            case NavCommand.Back:
                return BackOne();
        }

        return true;
    }

    private bool HandleList(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Up or NavCommand.Left:
                ListOffset = Math.Max(0, ListOffset - 1);
                return true;
            case NavCommand.Down or NavCommand.Right:
                ListOffset = Math.Max(0, Math.Min(_lines.Count - ListWindow, ListOffset + 1));
                return true;
            case NavCommand.Select or NavCommand.Back:
                GoBack();
                return true;
        }

        return true;
    }

    private void LeaveLooking()
    {
        _jobs.CancelLooking();
        _back.Clear();
        View = GlView.Main;
        _focusId = IsImport ? ImportId : TidyId;
        if (!Items.Any(i => i.Id == _focusId))
        {
            _focusId = null;
        }
    }

    private bool BackOne()
    {
        switch (View)
        {
            case GlView.Main:
                return false;
            case GlView.Preview:
                _jobs.Clear();
                GoBack();
                return true;
            case GlView.Done:
                FinishDone();
                return true;
            case GlView.EmptyOffer:
                KeepEmpty();
                return true;
            case GlView.Message:
                GoBack();
                return true;
            default:
                GoBack();
                return true;
        }
    }

    /// <summary>The Home key: always leaves for Home. A look is stopped (nothing has been changed); a run goes on.</summary>
    public void LeaveForHome()
    {
        if (View == GlView.Looking)
        {
            _jobs.CancelLooking();
        }
        else if (View is GlView.Preview or GlView.List or GlView.Confirm)
        {
            _jobs.Clear();
        }
    }

    // ---- mouse ----

    public void Click(string id)
    {
        if (Keyboard is not null || View is GlView.Looking or GlView.Working || Items.FirstOrDefault(i => i.Id == id) is not { Enabled: true })
        {
            return;
        }

        _focusId = id;
        Activate(id);
        Fire();
    }

    public void ClickKey(int row, int column)
    {
        if (Keyboard is not { } keyboard)
        {
            return;
        }

        var outcome = keyboard.Click(row, column);
        _matches = Find(keyboard.Text);
        if (outcome == KeyboardOutcome.Done)
        {
            _search = keyboard.Text;
            Keyboard = null;
            _focusId = _matches.Count > 0 ? "g:0" : TypeId;
        }

        Fire();
    }

    /// <summary>A key from a physical keyboard while the search keyboard is open.</summary>
    public bool HandleText(string key)
    {
        if (Keyboard is not { } keyboard)
        {
            return false;
        }

        var used = keyboard.TypeFromKeyboard(key);
        _matches = Find(keyboard.Text);
        Fire();
        return used;
    }

    // ---- doing things ----

    private void Activate(string id)
    {
        if (Items.FirstOrDefault(i => i.Id == id) is not { Enabled: true })
        {
            return;
        }

        switch (View)
        {
            case GlView.Main:
                ActivateMain(id);
                break;
            case GlView.Preview:
                ActivatePreview(id);
                break;
            case GlView.Confirm:
                if (id == YesId && Preview is { } p)
                {
                    _back.Clear();
                    _jobs.StartApply(p.Id);
                }
                else
                {
                    GoBack();
                }

                break;
            case GlView.Done:
                ActivateDone(id);
                break;
            case GlView.EmptyOffer:
                if (id == RemoveEmptyId)
                {
                    RemoveEmpty();
                }
                else
                {
                    KeepEmpty();
                }

                break;
            case GlView.Attention:
                OpenAttention(id);
                break;
            case GlView.AttentionItem:
                ActivateAction(id);
                break;
            case GlView.IdentifySystem:
                _systemId = id[2..];
                _search = string.Empty;
                _matches = [];
                Go(GlView.IdentifySearch, TypeId);
                Keyboard = new KeyboardModel(SearchLabel, string.Empty, numeric: false, secret: false, maxLength: MaxSearch);
                break;
            case GlView.IdentifySearch:
                ActivateSearch(id);
                break;
            case GlView.IdentifyConfirm:
                if (id == MoveItId)
                {
                    MoveIt();
                }
                else
                {
                    GoBack();
                }

                break;
            case GlView.UndoList:
                OpenUndo(id);
                break;
            case GlView.UndoConfirm:
                if (id == YesId && _undoRun is { } run)
                {
                    _back.Clear();
                    _svc.KeepEmptyFolders(Result?.EmptyFolders?.Id ?? string.Empty);
                    _jobs.StartUndo(run.Id);
                }
                else
                {
                    GoBack();
                }

                break;
            case GlView.Message:
                GoBack();
                break;
        }
    }

    private void ActivateMain(string id)
    {
        switch (id)
        {
            case StyleId:
            {
                var s = _svc.Settings;
                var next = StyleCycle[(Array.IndexOf(StyleCycle, s.Style) + 1) % StyleCycle.Length];
                Status = _svc.SaveSettings(s with { Style = next }) ? null : "Couldn't save that setting.";
                break;
            }

            case PreferId:
            {
                var s = _svc.Settings;
                Status = _svc.SaveSettings(s with { PreferCompressed = !s.PreferCompressed }) ? null : "Couldn't save that setting.";
                break;
            }

            case TidyId:
            case ImportId:
                Go(GlView.Looking, null);
                if (!_jobs.StartPreview(id == ImportId ? TidyPreviewKind.Import : TidyPreviewKind.Tidy))
                {
                    GoBack();
                    Status = TidyGate.BusyText;
                }

                break;
            case NeedsId:
                Go(GlView.Attention, null);
                Busy = "Looking…";
                Work = LoadAttentionAsync(null);
                break;
            case UndoId:
                _runs = _svc.UndoList();
                Go(GlView.UndoList, _runs.FirstOrDefault(r => r.CanUndo) is { } first ? "r:" + first.Id : null);
                break;
            case UndoRunId when _status?.Interrupted is { } cut:
                AskUndo(cut);
                break;
            case FinishId when _status?.Interrupted is { } cut:
                _back.Clear();
                _jobs.StartFinish(cut.Id);
                break;
        }
    }

    private void ActivatePreview(string id)
    {
        switch (id)
        {
            case ListId when Preview is { } p:
                _lines = ListLines(p);
                ListOffset = 0;
                Go(GlView.List);
                break;
            case GoId:
                Go(GlView.Confirm, YesId);
                break;
            default:
                _jobs.Clear();
                GoBack();
                break;
        }
    }

    public static List<string> ListLines(TidyPreview p)
    {
        var lines = new List<string>();
        foreach (var g in p.Groups.Where(g => g.Count > 0))
        {
            lines.Add($"{g.Title} ({g.Count})");
            foreach (var row in g.Rows)
            {
                lines.Add(row.Reason is { } why ? $"  {row.From} — {why}" : $"  {row.From} -> {row.To}");
                foreach (var note in row.Notes ?? [])
                {
                    lines.Add("      " + note);
                }
            }
        }

        foreach (var u in p.Unsupported)
        {
            lines.Add($"{u.Name}: System not supported yet ({u.Files})");
        }

        return lines;
    }

    private void ActivateDone(string id)
    {
        if (id == UndoRunId && Result?.RunId is { } runId)
        {
            var run = _svc.UndoList().FirstOrDefault(r => r.Id == runId);
            if (run is null || !run.CanUndo)
            {
                Status = NewerFirstText + ".";
                return;
            }

            AskUndo(run);
        }
        else if (id == FinishId && Result?.RunId is { } finish)
        {
            _jobs.StartFinish(finish);
        }
        else
        {
            FinishDone();
        }
    }

    private void FinishDone()
    {
        // The empty-folder offer follows a finished run; with nothing to offer, or after an undo, the page is done.
        if (Result?.EmptyFolders is { Count: > 0 } && _jobs.UndoOutcome is null && View == GlView.Done)
        {
            View = GlView.EmptyOffer;
            _focusId = null;
            return;
        }

        Leave();
    }

    private void Leave()
    {
        _jobs.Clear();
        _back.Clear();
        View = GlView.Main;
        _focusId = null;
        Status = null;
        Work = LoadAsync();
    }

    private void KeepEmpty()
    {
        if (Result?.EmptyFolders is { } offer)
        {
            _svc.KeepEmptyFolders(offer.Id);
        }

        Leave();
    }

    private void RemoveEmpty()
    {
        var offer = Result?.EmptyFolders;
        if (offer is null)
        {
            Leave();
            return;
        }

        Busy = "Removing empty folders…";
        Work = Task.Run(async () =>
        {
            int n;
            try
            {
                n = await _svc.RemoveEmptyFoldersAsync(offer.Id);
            }
            catch (Exception)
            {
                n = 0;
            }

            Busy = null;
            Leave();
            Status = n > 0 ? $"Removed {n} empty {(n == 1 ? "folder" : "folders")}." : null;
            Fire();
        });
    }

    private void AskUndo(TidyRunSummary run)
    {
        _undoRun = run;
        Go(GlView.UndoConfirm, YesId);
    }

    private void OpenUndo(string id)
    {
        if (_runs.FirstOrDefault(r => "r:" + r.Id == id) is { CanUndo: true } run)
        {
            AskUndo(run);
        }
    }

    // ---- Needs attention ----

    private async Task LoadAttentionAsync(string? focusId)
    {
        try
        {
            var list = await _svc.GetNeedsAttentionAsync();
            if (_disposed)
            {
                return;
            }

            _attention = list;
        }
        catch (Exception)
        {
            _attention = [];
        }

        Busy = null;
        if (View == GlView.Attention)
        {
            _focusId = focusId is not null && _attention.Any(a => "a:" + a.Id == focusId) ? focusId : null;
        }

        Fire();
    }

    private void OpenAttention(string id)
    {
        if (_attention.FirstOrDefault(a => "a:" + a.Id == id) is { } item)
        {
            _item = item;
            Go(GlView.AttentionItem, item.Actions.Count > 0 ? ActionFirst(item) : CancelId);
        }
    }

    private string ActionFirst(AttentionItem item) => ActionItems(item)[0].Id;

    private void ActivateAction(string id)
    {
        if (_item is not { } item)
        {
            return;
        }

        switch (id)
        {
            case ActIdentifyId:
                Go(GlView.IdentifySystem, "s:" + GameTidyService.IdentifySystems[0].Id);
                break;
            case ActConfirmId:
                RunOne(() => _svc.ConfirmAsync(item.Id));
                break;
            case ActKeepId:
                RunOne(() => _svc.KeepThisCopyAsync(item.Id));
                break;
            case ActPutBackId:
                RunOne(() => _svc.PutBackAsync(item.Id));
                break;
            default:
                GoBack();
                break;
        }
    }

    // One file moved (or not): say what happened on the list, then look at the list and the counts again.
    private void RunOne(Func<Task<AttentionResult>> act)
    {
        Busy = "Working…";
        Fire();
        Work = Task.Run(async () =>
        {
            AttentionResult result;
            try
            {
                result = await act();
            }
            catch (Exception)
            {
                result = new AttentionResult(false, TidyJobs.FailedText);
            }

            await AfterOne(result);
        });
    }

    private async Task AfterOne(AttentionResult result)
    {
        // Busy stays on until LoadAttentionAsync has swapped in the fresh list (it clears Busy), so nobody sees "done" over a stale list.
        _back.Clear();
        View = GlView.Attention;
        _back.Push((GlView.Main, NeedsId));
        Status = result.Message;
        await LoadAttentionAsync(null);
        _status = await _svc.GetStatusAsync();
        _runs = _status.Runs;
        if (_attention.Count == 0)
        {
            // Nothing is left: the list screen would be empty, so go back to the main one with the line.
            var line = Status;
            Leave();
            Status = line;
        }

        Fire();
    }

    // ---- Identify ----

    private void ActivateSearch(string id)
    {
        if (id == TypeId)
        {
            Keyboard = new KeyboardModel(SearchLabel, _search, numeric: false, secret: false, maxLength: MaxSearch);
            return;
        }

        if (id.StartsWith("g:", StringComparison.Ordinal) && int.TryParse(id[2..], out var at) && at >= 0 && at < _matches.Count && _item is { } item && _systemId is { } sys)
        {
            _gameName = _matches[at];
            var name = _gameName;
            Busy = "Looking…";
            Work = Task.Run(async () =>
            {
                AttentionPreview? line;
                try
                {
                    line = await _svc.PreviewIdentifyAsync(item.Id, sys, name);
                }
                catch (Exception)
                {
                    line = null;
                }

                Busy = null;
                if (line is null)
                {
                    Status = "That one can't be filed right now.";
                }
                else
                {
                    _identifyPreview = line;
                    Go(GlView.IdentifyConfirm, MoveItId);
                }

                Fire();
            });
        }
    }

    private void MoveIt()
    {
        if (_item is not { } item || _systemId is not { } sys || _gameName is not { } name)
        {
            return;
        }

        RunOne(() => _svc.IdentifyAsync(item.Id, sys, name));
    }

    public void Dispose()
    {
        _disposed = true;
        _jobs.Changed -= OnJobsChanged;
        // Leaving while a preview is only waiting forgets it (nothing was changed); a run in the service goes on.
        if (_jobs.State == TidyJobState.Looking)
        {
            _jobs.CancelLooking();
        }
        else if (_jobs.State == TidyJobState.Idle && _jobs.Preview is not null)
        {
            _jobs.Clear();
        }
    }
}
