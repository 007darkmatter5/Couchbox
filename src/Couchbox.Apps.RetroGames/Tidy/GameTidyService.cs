using System.Security.Cryptography;
using System.Text;

namespace Couchbox.Launcher.Apps;

/// <summary>What the Identify screen shows before the move: the file now and where it will go.</summary>
public sealed record AttentionPreview(string From, string To, string? Note);

/// <summary>
/// "Tidy up my library": the one class the TV page and the web page both call. It looks at the ROMs folders, previews,
/// applies with an undo log, undoes, settles interrupted runs, and runs the Needs attention and Import actions.
/// One run at a time (a second call is told "busy"), never while a game runs, and never logs a path, file or game name.
/// </summary>
public sealed class GameTidyService
{
    public const string ReadOnlyText = "This Games folder is read-only. Change it to read and write in Settings, Network folders.";
    public const string BoxText = TidyPlanner.BoxNote;
    public const string OfflineText = "One Games folder is offline and was skipped.";
    public const string NewerFirstText = "Undo the newer tidy-up first";

    private readonly ITidyRootSource _roots;
    private readonly GamesPaths _games;
    private readonly TidySettingsStore _settings;
    private readonly IdentifiedStore _identified;
    private readonly TidyPlanner _planner;
    private readonly TidyRunner _runner;
    private readonly TidyGate _gate;
    private readonly Func<bool> _gameRunning;
    private readonly Action<string> _log;
    private readonly object _state = new();
    private TidyPlan? _preview;
    private readonly Dictionary<string, (string RunId, List<(string RootId, string Rel)> Folders)> _offers = [];
    private readonly Dictionary<string, (string RootId, string Rel)> _items = [];
    private bool _settled;
    private readonly Func<IReadOnlyList<GameSystem>> _systems;
    private readonly ScanLimits _limits;
    private readonly Func<GameSystem?> _arcade;

    public GameTidyService(
        ITidyRootSource roots,
        GamesPaths games,
        AppsPaths apps,
        Func<IReadOnlyList<GameSystem>> systems,
        TidyGate gate,
        Func<bool> gameRunning,
        string version = "",
        Action<string>? log = null,
        TidyOptions? options = null,
        ScanLimits? limits = null,
        Func<GameSystem?>? arcade = null)
    {
        _systems = systems;
        _limits = limits ?? new ScanLimits();
        _arcade = arcade ?? (() => null);
        _roots = roots;
        _games = games;
        _gate = gate;
        _gameRunning = gameRunning;
        _log = log ?? (line => Console.Error.WriteLine(line));
        _settings = new TidySettingsStore(games);
        _identified = new IdentifiedStore(games);
        _planner = new TidyPlanner(games, apps, new TidyIdentifier(_identified), systems, limits);
        _runner = new TidyRunner(games, apps, new TidyOptions
        {
            RootAnswers = options?.RootAnswers, Crash = options?.Crash, Now = options?.Now, Version = version, KeepRuns = options?.KeepRuns ?? 10,
        });
    }

    /// <summary>The games that moved in the last run: old full path to new, in memory only. The Games grid keeps its highlight with it.</summary>
    public event Action<IReadOnlyDictionary<string, string>>? PathsMoved;

    /// <summary>Raised when something worth redrawing changed (progress, a run starting or ending).</summary>
    public event Action? Changed;

    public bool Working => _gate.IsBusy;

    /// <summary>What it is doing now ("Looking at your games…", "Tidying…") and how far, while a call is running. Null otherwise.</summary>
    public (string Phase, TidyProgress Progress)? Current { get; private set; }

    public TidySettings Settings => _settings.Load();

    public bool SaveSettings(TidySettings settings) => _settings.Save(settings);

    private void Report(string phase, int done, int total)
    {
        Current = (phase, new TidyProgress(done, total));
        Changed?.Invoke();
    }

    private Dictionary<string, TidyRoot> ById(IEnumerable<TidyRoot> roots) => roots.ToDictionary(r => r.Id);

    // ---- status ----

    public async Task<TidyStatus> GetStatusAsync(bool includeImport = true, CancellationToken ct = default)
    {
        var roots = await _roots.ListAsync(ct);
        var online = roots.Where(r => !r.Offline).ToList();
        await Task.Run(() => EnsureSettled(online), ct);
        var notes = new List<string>();
        if (roots.Any(r => r.Offline))
        {
            notes.Add(OfflineText);
        }

        if (online.Any(r => !r.Writable && !r.IsBox))
        {
            notes.Add(ReadOnlyText);
        }

        // The files in Needs attention, and the arcade zips that are only listed (still in their folders).
        var needs = await Task.Run(() => online.Sum(CountNeeds), ct) + (await ScanHiddenArcadeAsync(online, ct)).Count;
        var importCount = 0;
        var unsupported = new List<UnsupportedFolder>();
        if (includeImport)
        {
            (importCount, unsupported) = await Task.Run(() =>
            {
                var n = 0;
                var u = new List<UnsupportedFolder>();
                foreach (var r in online)
                {
                    n += _planner.CountImport(r, out var un, ct);
                    u.AddRange(un);
                }

                return (n, u);
            }, ct);
        }

        var runs = await Task.Run(() => RunSummaries(), ct);
        var interrupted = runs.FirstOrDefault(r => r.State is RunState.Interrupted or RunState.Stopped);
        return new TidyStatus(needs, runs.Where(r => r.State != RunState.Undone).ToList(), interrupted, importCount, unsupported, notes,
            online.Any(r => !r.Writable && !r.IsBox), roots.Any(r => r.Offline), Working, Settings);
    }

    private void EnsureSettled(List<TidyRoot> online)
    {
        lock (_state)
        {
            if (_settled || Working)
            {
                return;
            }

            _settled = true;
        }

        _runner.RefillFromFolders(online);
        var rootMap = ById(online);
        foreach (var run in _runner.ListRuns().Where(r => r.State == RunState.Interrupted))
        {
            var settled = _runner.Settle(run, rootMap);
            _log($"couchbox-tidy: an interrupted tidy-up was found, {settled} steps settled");
        }
    }

    private List<TidyRunSummary> RunSummaries()
    {
        var logs = _runner.ListRuns();
        var newest = logs.FirstOrDefault(l => l.State != RunState.Undone);
        return logs.Select(l =>
        {
            var undoable = l.State != RunState.Undone && l == newest;
            return new TidyRunSummary(l.Id, l.Started, l.Kind, l.State, TidyJournal.Summary(l), undoable,
                undoable || l.State == RunState.Undone ? null : NewerFirstText);
        }).ToList();
    }

    /// <summary>The runs for the Undo list: the last ten, newest first, not the ones already undone.</summary>
    public IReadOnlyList<TidyRunSummary> UndoList() => RunSummaries().Where(r => r.State != RunState.Undone).ToList();

    // ---- preview ----

    public async Task<TidyPreview> BuildPreviewAsync(TidyPreviewKind kind, IProgress<TidyProgress>? progress = null, CancellationToken ct = default)
    {
        var roots = await _roots.ListAsync(ct);
        var settings = Settings;
        var inner = new Progress<TidyProgress>(p =>
        {
            Report("Looking at your games…", p.Done, p.Total);
            progress?.Report(p);
        });
        TidyPlan plan;
        try
        {
            Report("Looking at your games…", 0, 0);
            plan = await Task.Run(() => kind == TidyPreviewKind.Tidy ? _planner.BuildTidy(roots, settings, inner, ct) : _planner.BuildImport(roots, settings, inner, ct), ct);
        }
        finally
        {
            Current = null;
            Changed?.Invoke();
        }

        lock (_state)
        {
            _preview = plan;
        }

        var preview = TidyPlanner.Describe(plan);
        var notes = preview.Notes.Distinct().ToList();
        string? blocked = null;
        if (plan.AnyOffline)
        {
            notes.Add(OfflineText);
        }

        if (plan.AnyReadOnlyWithWork)
        {
            blocked = ReadOnlyText;
        }

        var can = blocked is null && !preview.NothingToDo && plan.Roots.Count > 0;
        _log($"couchbox-tidy: preview ready, {preview.Moved} to move, {preview.Converted} to convert, {preview.NeedsAttention} to Needs attention, {preview.AlreadyTidy} already tidy");
        return preview with { Notes = notes, CanApply = can, Blocked = blocked };
    }

    // ---- apply ----

    private TidyResult Fail(TidyOutcome outcome, string message) => new(outcome, null, 0, 0, 0, 0, 0, 0, null, message);

    public async Task<TidyResult> ApplyAsync(string previewId, IProgress<TidyProgress>? progress = null, CancellationToken ct = default)
    {
        TidyPlan? plan;
        lock (_state)
        {
            plan = _preview is not null && _preview.PreviewId == previewId ? _preview : null;
        }

        if (plan is null)
        {
            return Fail(TidyOutcome.NoPreview, "Please look at the list again first.");
        }

        if (plan.AnyReadOnlyWithWork)
        {
            return Fail(TidyOutcome.ReadOnly, ReadOnlyText);
        }

        if (!plan.HasWork)
        {
            return Fail(TidyOutcome.Done, "Nothing to do.");
        }

        var result = await RunPlanAsync(plan, progress, ct, withEmptyFolders: true);
        lock (_state)
        {
            if (_preview == plan && result.Outcome != TidyOutcome.Busy)
            {
                _preview = null;
            }
        }

        return result;
    }

    private async Task<TidyResult> RunPlanAsync(TidyPlan plan, IProgress<TidyProgress>? progress, CancellationToken ct, bool withEmptyFolders)
    {
        if (!_gate.TryBegin(_gameRunning))
        {
            return Fail(TidyOutcome.Busy, _gameRunning() ? "Tidy-up can't start while a game is playing." : TidyGate.BusyText);
        }

        try
        {
            Report("Tidying…", 0, plan.Steps.Count);
            var outcome = await Task.Run(() => _runner.Apply(plan, ct, (d, t) =>
            {
                Report("Tidying…", d, t);
                progress?.Report(new TidyProgress(d, t));
            }), ct);
            if (outcome.Moves.Count > 0)
            {
                PathsMoved?.Invoke(outcome.Moves);
            }

            EmptyFolderOffer? offer = null;
            if (withEmptyFolders && !outcome.Stopped)
            {
                offer = MakeOffer(outcome.RunId, plan.Roots);
            }

            _log($"couchbox-tidy: run {(outcome.Stopped ? "stopped" : "finished")}, moved {outcome.Moved}, converted {outcome.Converted}, needs attention {outcome.NeedsAttention}, failed {outcome.Failed}");
            return new TidyResult(outcome.Stopped ? TidyOutcome.Stopped : TidyOutcome.Done, outcome.RunId, outcome.Moved, outcome.Converted, outcome.NeedsAttention,
                outcome.Failed, outcome.DoneSteps, outcome.TotalSteps, offer, Sentence(outcome), outcome.Stripped);
        }
        finally
        {
            _gate.End();
            Current = null;
            Changed?.Invoke();
        }
    }

    private static string Sentence(ApplyOutcome o)
    {
        if (o.Stopped)
        {
            return $"Tidy-up stopped because the Games folder went offline. {o.DoneSteps} of {o.TotalSteps} done.";
        }

        var parts = new List<string>();
        if (o.Moved > 0 || o.Stripped == 0)
        {
            parts.Add($"{o.Moved} {(o.Moved == 1 ? "game" : "games")} tidied");
        }

        if (o.Stripped > 0)
        {
            parts.Add(GamesLibraryText.StrippedDone(o.Stripped));
        }

        if (o.Converted > 0)
        {
            parts.Add($"{o.Converted} converted to .zip");
        }

        if (o.NeedsAttention > 0)
        {
            parts.Add($"{o.NeedsAttention} {(o.NeedsAttention == 1 ? "file" : "files")} in Needs attention");
        }

        if (o.Failed > 0)
        {
            parts.Add($"{o.Failed} could not be moved");
        }

        return "Done. " + string.Join(", ", parts) + ".";
    }

    private EmptyFolderOffer? MakeOffer(string runId, IReadOnlyList<TidyRoot> roots)
    {
        var log = TidyJournal.Load(_runner.RunPath(runId));
        if (log is null)
        {
            return null;
        }

        var found = _runner.FindEmptyFolders(log, ById(roots));
        if (found.Count == 0)
        {
            return null;
        }

        var id = Guid.NewGuid().ToString("N")[..12];
        lock (_state)
        {
            _offers[id] = (runId, found);
        }

        return new EmptyFolderOffer(id, found.Count, found.Select(f => roots.Count > 1 ? $"{roots.First(r => r.Id == f.RootId).Label}: {f.Rel}" : f.Rel).ToList());
    }

    /// <summary>Removes the folders that were offered and are still empty. Returns how many went. Each is logged so undo can make it again.</summary>
    public async Task<int> RemoveEmptyFoldersAsync(string offerId, CancellationToken ct = default)
    {
        (string RunId, List<(string RootId, string Rel)> Folders) offer;
        lock (_state)
        {
            if (!_offers.Remove(offerId, out offer))
            {
                return 0;
            }
        }

        if (!_gate.TryBegin(_gameRunning))
        {
            return 0;
        }

        try
        {
            var roots = ById(await _roots.ListAsync(ct));
            return await Task.Run(() =>
            {
                var log = TidyJournal.Load(_runner.RunPath(offer.RunId));
                return log is null ? 0 : _runner.RemoveEmptyFolders(log, offer.Folders, roots);
            }, ct);
        }
        finally
        {
            _gate.End();
            Changed?.Invoke();
        }
    }

    /// <summary>"Keep them": nothing is removed.</summary>
    public void KeepEmptyFolders(string offerId)
    {
        lock (_state)
        {
            _offers.Remove(offerId);
        }
    }

    // ---- undo, and an interrupted run ----

    public async Task<UndoResult> UndoAsync(string runId, CancellationToken ct = default)
    {
        var newest = _runner.ListRuns().FirstOrDefault(l => l.State != RunState.Undone);
        if (newest is null || newest.Id != runId)
        {
            return new UndoResult(false, 0, 0, NewerFirstText + ".");
        }

        if (!_gate.TryBegin(_gameRunning))
        {
            return new UndoResult(false, 0, 0, _gameRunning() ? "Undo can't start while a game is playing." : TidyGate.BusyText);
        }

        try
        {
            Report("Putting things back…", 0, 0);
            var roots = ById(await _roots.ListAsync(ct));
            var result = await Task.Run(() => _runner.Undo(newest, roots, ct), ct);
            var after = TidyJournal.Load(newest.Path);
            if (after is not null)
            {
                PathsMoved?.Invoke(ReverseMoves(newest, roots));
            }

            _log($"couchbox-tidy: undo, restored {result.Restored}, skipped {result.Skipped}");
            return result;
        }
        finally
        {
            _gate.End();
            Current = null;
            Changed?.Invoke();
        }
    }

    private IReadOnlyDictionary<string, string> ReverseMoves(RunLog log, Dictionary<string, TidyRoot> roots)
    {
        var map = new Dictionary<string, string>();
        foreach (var s in log.DoneSteps().Where(s => s.Kind is StepKinds.Game or StepKinds.Convert7z && roots.ContainsKey(s.Root ?? "")))
        {
            var root = roots[s.Root!];
            map[TidyNames.ToFull(root.Path, s.To!)] = TidyNames.ToFull(root.Path, s.From!);
        }

        return map;
    }

    /// <summary>"Finish it" for a run that was cut short.</summary>
    public async Task<TidyResult> FinishInterruptedAsync(string runId, CancellationToken ct = default)
    {
        var log = _runner.ListRuns().FirstOrDefault(l => l.Id == runId);
        if (log is null || log.State is not (RunState.Interrupted or RunState.Stopped))
        {
            return Fail(TidyOutcome.Failed, "There is nothing to finish.");
        }

        if (!_gate.TryBegin(_gameRunning))
        {
            return Fail(TidyOutcome.Busy, TidyGate.BusyText);
        }

        try
        {
            var roots = ById(await _roots.ListAsync(ct));
            var outcome = await Task.Run(() => _runner.Finish(log, roots, ct), ct);
            if (outcome.Moves.Count > 0)
            {
                PathsMoved?.Invoke(outcome.Moves);
            }

            return new TidyResult(outcome.Stopped ? TidyOutcome.Stopped : TidyOutcome.Done, runId, outcome.Moved, outcome.Converted, outcome.NeedsAttention,
                outcome.Failed, outcome.DoneSteps, outcome.TotalSteps, null, Sentence(outcome), outcome.Stripped);
        }
        finally
        {
            _gate.End();
            Changed?.Invoke();
        }
    }

    // ---- Needs attention ----

    private int CountNeeds(TidyRoot root) => NeedsFiles(root).Count;

    private static List<string> NeedsFiles(TidyRoot root)
    {
        var list = new List<string>();
        var top = TidyPlanner.FindTop(root.Path, TidyNames.NeedsAttentionFolder);
        if (top is null)
        {
            return list;
        }

        var stack = new Stack<(string Dir, string Rel, int Depth)>();
        stack.Push((Path.Combine(root.Path, top), top, 0));
        while (stack.Count > 0)
        {
            var (dir, rel, depth) = stack.Pop();
            try
            {
                foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
                {
                    var childRel = TidyNames.Join(rel, e.Name);
                    if (e is DirectoryInfo d)
                    {
                        if (depth < 4 && d.LinkTarget is null)
                        {
                            stack.Push((d.FullName, childRel, depth + 1));
                        }
                    }
                    else if (!e.Name.StartsWith('.'))
                    {
                        list.Add(childRel);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Show what can be read.
            }
        }

        list.Sort(StringComparer.Ordinal);
        return list;
    }

    private static string ItemId(string rootId, string rel) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rootId + "\n" + rel)))[..24].ToLowerInvariant();

    private sealed record Record(RunLog Run, JournalLine Step);

    private Record? FindRecord(List<RunLog> runs, string rootId, string rel)
    {
        foreach (var run in runs.Where(r => r.State != RunState.Undone))
        {
            var step = run.DoneSteps().Where(s => s.Kind == StepKinds.NeedsAttention && s.Root == rootId && string.Equals(s.To, rel, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(s => s.N).FirstOrDefault();
            if (step is not null)
            {
                return new Record(run, step);
            }
        }

        return null;
    }

    public async Task<IReadOnlyList<AttentionItem>> GetNeedsAttentionAsync(CancellationToken ct = default)
    {
        var roots = (await _roots.ListAsync(ct)).Where(r => !r.Offline).ToList();
        var real = await Task.Run(() =>
        {
            var runs = _runner.ListRuns();
            var newest = runs.FirstOrDefault(r => r.State != RunState.Undone);
            var result = new List<AttentionItem>();
            lock (_state)
            {
                _items.Clear();
            }

            foreach (var root in roots)
            {
                foreach (var rel in NeedsFiles(root))
                {
                    var rec = FindRecord(runs, root.Id, rel);
                    var id = ItemId(root.Id, rel);
                    lock (_state)
                    {
                        _items[id] = (root.Id, rel);
                    }

                    result.Add(MakeItem(id, root, rel, rec, runs));
                }
            }

            return (IReadOnlyList<AttentionItem>)result;
        }, ct);
        return await AddArcadeAsync(roots, real, ct);
    }

    /// <summary>The Where line of an arcade item: the root, and the folder the zip is still in ("This box, still in mame/").</summary>
    public static string StillInText(string rootLabel, string folderRel) =>
        folderRel.Length == 0 ? $"{rootLabel}, still in the games folder" : $"{rootLabel}, still in {folderRel}/";

    /// <summary>
    /// After the files tidy-up put in Needs attention: arcade zips that sit in an arcade folder (Arcade, mame ...) but cannot
    /// be played, with why. They are NOT moved, so they are listed only: no actions, and an id no tidy action can resolve
    /// (it is never in <c>_items</c>). Files already inside Needs attention or Import are not looked at again (the scan skips
    /// those folders). Nothing is listed when this version's list has no arcade.
    /// </summary>
    private async Task<IReadOnlyList<AttentionItem>> AddArcadeAsync(List<TidyRoot> roots, IReadOnlyList<AttentionItem> real, CancellationToken ct)
    {
        var all = real.ToList();
        foreach (var (root, rel, h) in await ScanHiddenArcadeAsync(roots, ct))
        {
            all.Add(new AttentionItem(
                ItemId("arcade\n" + root.Id, rel),
                TidyNames.LeafName(rel),
                h.Reason,
                h.ReasonCode,
                null,
                null,
                [],
                null,
                StillInText(root.Label, TidyNames.Parent(rel))));
        }

        return all;
    }

    /// <summary>Every arcade zip in an arcade folder of these roots that cannot be played, by root then path. Empty when the list has no arcade.</summary>
    private async Task<List<(TidyRoot Root, string Rel, HiddenArcade Hidden)>> ScanHiddenArcadeAsync(List<TidyRoot> roots, CancellationToken ct)
    {
        var found = new List<(TidyRoot, string, HiddenArcade)>();
        if (_arcade() is not { } arcade)
        {
            return found;
        }

        var systems = _systems();
        foreach (var root in roots)
        {
            ScanResult scan;
            try
            {
                scan = await GameScanner.ScanAsync(root.Path, systems, _limits, ct, new ArcadeScan(arcade, HiddenOnly: true));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var h in (scan.HiddenArcade ?? []).OrderBy(h => h.Path, StringComparer.Ordinal))
            {
                if (TidyNames.ToRel(root.Path, h.Path) is { } rel)
                {
                    found.Add((root, rel, h));
                }
            }
        }

        return found;
    }

    private static AttentionItem MakeItem(string id, TidyRoot root, string rel, Record? rec, List<RunLog> runs)
    {
        var code = rec?.Step.Reason ?? Reasons.CouldNotIdentify;
        var text = rec?.Step.Text ?? Reasons.CouldNotIdentifyText;
        var name = TidyNames.LeafName(rel);
        List<AttentionAction> actions = code switch
        {
            Reasons.NameOnly => [AttentionAction.Confirm, AttentionAction.Identify, AttentionAction.PutBack],
            Reasons.Duplicate => [AttentionAction.KeepThisCopy, AttentionAction.PutBack],
            Reasons.TargetTaken or Reasons.SavesTaken => [AttentionAction.Identify, AttentionAction.PutBack],
            Reasons.CouldNotIdentify => [AttentionAction.Identify, AttentionAction.PutBack],
            _ => [AttentionAction.PutBack],
        };
        if (rec is null)
        {
            // Nothing says where it came from, so it can't be put back; it can still be named.
            actions = [AttentionAction.Identify];
        }

        string? blocked = null;
        if (rec is not null && IsBlockedByNewer(runs, rec, root.Id, rel))
        {
            blocked = NewerFirstText;
            actions = [];
        }

        return new AttentionItem(id, name, text, code, rec?.Step.Name, rec?.Step.System, actions, blocked, root.Label);
    }

    /// <summary>
    /// File history stays in order (design 8.1), but one-file actions don't block each other: an item is blocked only by
    /// a newer, not-undone run that is a full tidy-up or an import, or that touched this same file (or the kept copy of
    /// its duplicate pair). Small one-file runs on other files leave it alone.
    /// </summary>
    private static bool IsBlockedByNewer(List<RunLog> runs, Record rec, string rootId, string rel)
    {
        foreach (var run in runs)
        {
            if (run.Id == rec.Run.Id)
            {
                return false;
            }

            if (run.State == RunState.Undone)
            {
                continue;
            }

            if (run.Kind is TidyRunKind.Tidy or TidyRunKind.Import)
            {
                return true;
            }

            var keeper = rec.Step.Keeper;
            bool Same(string? path) => path is not null
                && (string.Equals(path, rel, StringComparison.OrdinalIgnoreCase) || (keeper is not null && string.Equals(path, keeper, StringComparison.OrdinalIgnoreCase)));
            if (run.Steps.Values.Any(st => (st.Root is null || st.Root == rootId) && (Same(st.From) || Same(st.To))))
            {
                return true;
            }
        }

        return false;
    }

    private (TidyRoot Root, string Rel, Record? Rec, RunLog? Newest)? Resolve(string itemId, List<TidyRoot> roots, List<RunLog> runs)
    {
        (string RootId, string Rel) key;
        lock (_state)
        {
            if (!_items.TryGetValue(itemId, out key))
            {
                return null;
            }
        }

        var root = roots.FirstOrDefault(r => r.Id == key.RootId);
        if (root is null || !File.Exists(TidyNames.ToFull(root.Path, key.Rel)))
        {
            return null;
        }

        return (root, key.Rel, FindRecord(runs, key.RootId, key.Rel), runs.FirstOrDefault(r => r.State != RunState.Undone));
    }

    private async Task<AttentionResult> ActAsync(string itemId, AttentionAction action, string? systemId, string? name, CancellationToken ct)
    {
        var roots = (await _roots.ListAsync(ct)).Where(r => !r.Offline).ToList();
        var (plan, error, remember) = await Task.Run(() => PlanAction(itemId, action, systemId, name, roots), ct);
        if (plan is null)
        {
            return new AttentionResult(false, error!);
        }

        if (plan.AnyReadOnlyWithWork)
        {
            return new AttentionResult(false, ReadOnlyText);
        }

        var result = await RunPlanAsync(plan, null, ct, withEmptyFolders: false);
        if (result.Outcome is TidyOutcome.Busy or TidyOutcome.Stopped)
        {
            return new AttentionResult(false, result.Message);
        }

        if (result.DoneSteps == 0 && result.RunId is { } empty)
        {
            // A run that moved nothing is not a "newer tidy-up": its log is dropped so it can't block the next action.
            _runner.Discard(empty, roots);
        }

        if (result.Failed > 0 && result.Moved + result.Converted + result.Stripped == 0 && action != AttentionAction.KeepThisCopy)
        {
            return new AttentionResult(false, "That file couldn't be moved. Something else is in its way.", result.RunId);
        }

        if (remember is { } r)
        {
            _identified.Add(r);
        }

        return new AttentionResult(true, action == AttentionAction.PutBack ? "Put back." : "Done. The game was filed in your library.", result.RunId);
    }

    private (TidyPlan? Plan, string? Error, IdentifiedGame? Remember) PlanAction(string itemId, AttentionAction action, string? systemId, string? name, List<TidyRoot> roots)
    {
        var runs = _runner.ListRuns();
        if (Resolve(itemId, roots, runs) is not { } hit)
        {
            return (null, "That file isn't in Needs attention any more.", null);
        }

        var (root, rel, rec, newest) = hit;
        if (!root.Writable)
        {
            return (null, root.IsBox ? BoxText : ReadOnlyText, null);
        }

        if (rec is not null && IsBlockedByNewer(runs, rec, root.Id, rel))
        {
            return (null, NewerFirstText + ".", null);
        }

        var settings = Settings;
        switch (action)
        {
            case AttentionAction.PutBack:
                {
                    if (rec?.Step.From is not { } from)
                    {
                        return (null, "Couchbox doesn't know where this came from.", null);
                    }

                    if (rec.Step.Reason == Reasons.Converted && rec.Step.Keeper is { } zip
                        && rec.Run.Steps.Values.FirstOrDefault(s => s.Kind == StepKinds.Convert7z && s.To == zip) is { } conv
                        && rec.Run.DoneLines.GetValueOrDefault(conv.N) is { Crc: { } crc, Size: { } size })
                    {
                        return (_planner.BuildUnconvert(root, rel, from, zip, size, crc, settings, conv.Strip == true), null, null);
                    }

                    return (_planner.BuildPutBack(root, rel, from, settings), null, null);
                }

            case AttentionAction.Confirm:
                {
                    if (rec?.Step is not { Reason: Reasons.NameOnly, Name: { } suggested, System: { } sys })
                    {
                        return (null, "There is nothing to confirm for this file.", null);
                    }

                    return FilePlan(root, rel, sys, suggested, TidyRunKind.Confirm, settings, null, null);
                }

            case AttentionAction.Identify:
                {
                    if (systemId is null || name is null || GameLists.For(systemId) is not { } list || !list.Names.Contains(name))
                    {
                        return (null, "Please pick a game from the list.", null);
                    }

                    return FilePlan(root, rel, systemId, name, TidyRunKind.Identify, settings, null, null);
                }

            default:
                {
                    if (rec?.Step is not { Reason: Reasons.Duplicate, Keeper: { } keeper, Name: { } gameName, System: { } sys })
                    {
                        return (null, "There is no other copy to swap with.", null);
                    }

                    if (!File.Exists(TidyNames.ToFull(root.Path, keeper)))
                    {
                        return (null, "The copy in your library has changed, so it can't be swapped.", null);
                    }

                    var thisExt = Path.GetExtension(rel).Equals(".7z", StringComparison.OrdinalIgnoreCase) ? ".zip" : Path.GetExtension(rel).ToLowerInvariant();
                    var keeperExt = Path.GetExtension(keeper).ToLowerInvariant();
                    var text = Reasons.DuplicateText(gameName, thisExt == keeperExt ? "other" : thisExt);
                    return FilePlan(root, rel, sys, gameName, TidyRunKind.KeepCopy, settings, keeper, text);
                }
        }
    }

    private (TidyPlan?, string?, IdentifiedGame?) FilePlan(TidyRoot root, string rel, string sys, string name, TidyRunKind kind, TidySettings settings, string? evict, string? evictText)
    {
        var plan = _planner.BuildFile(root, rel, sys, name, kind, settings, evict, evictText);
        if (plan is null)
        {
            return (null, "This file isn't a game for that system.", null);
        }

        var step = plan.Steps.Select(s => s.Line).FirstOrDefault(l => l.Kind is StepKinds.Game or StepKinds.Convert7z);
        if (step is null)
        {
            var needs = plan.Steps.Select(s => s.Line).Where(l => l.Kind == StepKinds.NeedsAttention).ToList();
            if (needs.Any(l => l.Reason == Reasons.SavesTaken))
            {
                return (null, "Both copies have saves with the same name, so they can't be swapped. Couchbox didn't move anything.", null);
            }

            var why = needs.FirstOrDefault(l => l.Reason == Reasons.TargetTaken);
            return (null, why is not null ? "That name is already used in your library." : "It is already where it belongs.", null);
        }

        IdentifiedGame? remember = kind is TidyRunKind.Identify or TidyRunKind.Confirm && step.Crc is { } crc && step.Size is { } size
            ? new IdentifiedGame(size, crc, sys, name)
            : null;
        return (plan, null, remember);
    }

    public Task<AttentionResult> PutBackAsync(string itemId, CancellationToken ct = default) => ActAsync(itemId, AttentionAction.PutBack, null, null, ct);

    public Task<AttentionResult> KeepThisCopyAsync(string itemId, CancellationToken ct = default) => ActAsync(itemId, AttentionAction.KeepThisCopy, null, null, ct);

    public Task<AttentionResult> ConfirmAsync(string itemId, CancellationToken ct = default) => ActAsync(itemId, AttentionAction.Confirm, null, null, ct);

    public Task<AttentionResult> IdentifyAsync(string itemId, string systemId, string gameName, CancellationToken ct = default) =>
        ActAsync(itemId, AttentionAction.Identify, systemId, gameName, ct);

    /// <summary>The systems a file can be named for, and the games of one system whose name has every word typed. For the Identify search.</summary>
    public static IReadOnlyList<(string Id, string Name)> IdentifySystems { get; } = [("nes", "NES"), ("snes", "SNES"), ("n64", "Nintendo 64"), ("gc", "GameCube")];

    public static IReadOnlyList<string> SearchGames(string systemId, string text, int max = 50) =>
        GameLists.For(systemId)?.Search(text, max) ?? [];

    /// <summary>The line the Identify screen shows before "Move it": where the file is now and where it will go.</summary>
    public async Task<AttentionPreview?> PreviewIdentifyAsync(string itemId, string systemId, string gameName, CancellationToken ct = default)
    {
        var roots = (await _roots.ListAsync(ct)).Where(r => !r.Offline).ToList();
        return await Task.Run(() =>
        {
            if (Resolve(itemId, roots, _runner.ListRuns()) is not { } hit || GameLists.For(systemId) is not { } list || !list.Names.Contains(gameName))
            {
                return null;
            }

            var plan = _planner.BuildFile(hit.Root, hit.Rel, systemId, gameName, TidyRunKind.Identify, Settings);
            var step = plan?.Steps.Select(s => s.Line).FirstOrDefault(l => l.Kind is StepKinds.Game or StepKinds.Convert7z);
            return step is null ? null : new AttentionPreview(step.From!, step.To!, plan!.Steps.FirstOrDefault(s => s.Line.Kind == StepKinds.Convert7z) is { } conv ? (TidyConverter.IsZipTarget(conv.Line.To!) ? "The .7z is kept in Needs attention" : "The archive is kept in Needs attention") : null);
        }, ct);
    }
}
