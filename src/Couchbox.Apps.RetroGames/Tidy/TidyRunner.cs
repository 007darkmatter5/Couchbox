using System.Globalization;

namespace Couchbox.Launcher.Apps;

/// <summary>Test hooks. Real use leaves them all empty.</summary>
public sealed class TidyOptions
{
    /// <summary>Does this folder still answer? Default: the folder exists. A network drop is a folder that stops answering.</summary>
    public Func<TidyRoot, bool>? RootAnswers { get; init; }

    /// <summary>Called right after a step's "start" line (phase "start") and right after its work, before "done" (phase "work"). Throwing stands in for a power loss.</summary>
    public Action<int, string>? Crash { get; init; }

    public Func<DateTimeOffset>? Now { get; init; }

    public string Version { get; init; } = "";

    public int KeepRuns { get; init; } = 10;
}

/// <summary>Stands in for the power going in the middle of a run: nothing more is written to the log.</summary>
public sealed class SimulatedCrash : Exception;

public sealed record ApplyOutcome(
    string RunId,
    bool Stopped,
    int Moved,
    int Converted,
    int NeedsAttention,
    int Failed,
    int DoneSteps,
    int TotalSteps,
    Dictionary<string, string> Moves,
    int Stripped = 0);

/// <summary>
/// Does a plan (journal first), undoes a run, and finishes or settles one that was cut short (design sections 6 and 7.4).
/// Every rename is a "create only if not there" rename; nothing is ever overwritten or deleted, except what the design
/// allows: an empty folder on confirm, and a zip Couchbox made itself when its .7z is put back and the zip is unchanged.
/// </summary>
public sealed class TidyRunner(GamesPaths games, AppsPaths apps, TidyOptions? options = null)
{
    private readonly TidyOptions _o = options ?? new TidyOptions();

    private DateTimeOffset Now => (_o.Now ?? (() => DateTimeOffset.Now))();

    public string RunPath(string id) => Path.Combine(games.RunsDir, id + ".jsonl");

    private string BaseOf(Dictionary<string, TidyRoot> roots, string rootId) => rootId switch
    {
        TidyRoot.SavesId => apps.SavesDir,
        TidyRoot.ArtId => games.ArtDir,
        _ => roots.TryGetValue(rootId, out var r) ? r.Path : "",
    };

    private string? Abs(Dictionary<string, TidyRoot> roots, string rootId, string? rel)
    {
        var b = BaseOf(roots, rootId);
        return b.Length == 0 || rel is null ? null : TidyNames.ToFull(b, rel);
    }

    private bool Answers(Dictionary<string, TidyRoot> roots, string rootId)
    {
        if (!roots.TryGetValue(rootId, out var r))
        {
            return rootId is TidyRoot.SavesId or TidyRoot.ArtId;
        }

        return _o.RootAnswers?.Invoke(r) ?? Directory.Exists(r.Path);
    }

    // ---- apply ----

    private string NewId()
    {
        var baseId = Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var id = baseId;
        for (var i = 2; File.Exists(RunPath(id)); i++)
        {
            id = baseId + "-" + i;
        }

        return id;
    }

    public ApplyOutcome Apply(TidyPlan plan, CancellationToken ct = default, Action<int, int>? tick = null)
    {
        var lines = plan.Number();
        var id = NewId();
        var roots = plan.Roots.ToDictionary(r => r.Id);
        using var w = new RunWriter(RunPath(id));
        w.Write(new JournalLine
        {
            Type = "run", Id = id, What = WhatOf(plan.RunKind), Started = Now.ToString("o", CultureInfo.InvariantCulture),
            Preset = TidySettingsStore.StyleId(plan.Settings.Style), Couchbox = _o.Version,
            Roots = plan.Roots.Select(r => new JournalRoot(r.Id, r.Label)).ToList(),
        });
        foreach (var l in lines)
        {
            w.Write(l);
        }

        var log = TidyJournal.Load(RunPath(id))!;
        var outcome = Process(log, w, lines, roots, ct, tick);
        Archive(log, roots);
        return outcome;
    }

    public static string WhatOf(TidyRunKind k) => k switch
    {
        TidyRunKind.Import => "import",
        TidyRunKind.PutBack => "putback",
        TidyRunKind.Identify => "identify",
        TidyRunKind.Confirm => "confirm",
        TidyRunKind.KeepCopy => "keep",
        _ => "tidy",
    };

    private ApplyOutcome Process(RunLog log, RunWriter w, IReadOnlyList<JournalLine> items, Dictionary<string, TidyRoot> roots, CancellationToken ct, Action<int, int>? tick = null)
    {
        var failed = new HashSet<int>(log.Progress.Where(p => p.Value == "failed").Select(p => p.Key));
        var done = new HashSet<int>(log.Progress.Where(p => p.Value == "done").Select(p => p.Key));
        var next = log.Steps.Keys.DefaultIfEmpty(0).Max() + 1;
        var moves = new Dictionary<string, string>();
        var moved = 0;
        var converted = 0;
        var stripped = 0;
        var needs = 0;
        var failCount = 0;
        var stopped = false;
        var total = items.Count(i => i.Kind is StepKinds.Game or StepKinds.Convert7z or StepKinds.NeedsAttention or StepKinds.Unconvert);

        void Done(JournalLine item, JournalLine? result = null)
        {
            var d = new JournalLine { Type = "done", N = item.N, Size = result?.Size, Crc = result?.Crc };
            w.Write(d);
            done.Add(item.N);
            if (item.Kind is StepKinds.Game or StepKinds.Convert7z or StepKinds.NeedsAttention or StepKinds.Unconvert)
            {
                tick?.Invoke(done.Count(n => log.Steps.TryGetValue(n, out var st) && st.Kind is StepKinds.Game or StepKinds.Convert7z or StepKinds.NeedsAttention or StepKinds.Unconvert), total);
            }
            switch (item.Kind)
            {
                case StepKinds.Game:
                    moved++;
                    Track(item);
                    break;
                case StepKinds.Convert7z:
                    // A disc taken out of an archive, or a ROM made without its copier header, is a game filed, not a conversion of a .7z to .zip.
                    if (item.Strip == true)
                    {
                        stripped++;
                    }
                    else if (TidyConverter.IsZipTarget(item.To ?? ""))
                    {
                        converted++;
                    }
                    else
                    {
                        moved++;
                    }

                    Track(item);
                    break;
                case StepKinds.NeedsAttention when item.Reason != Reasons.Converted:
                    needs++;
                    break;
            }
        }

        void Track(JournalLine item)
        {
            if (Abs(roots, item.Root ?? "", item.From) is { } from && Abs(roots, item.Root ?? "", item.To) is { } to)
            {
                moves[from] = to;
            }
        }

        void Fail(JournalLine item, string why)
        {
            w.Write(new JournalLine { Type = "failed", N = item.N, Why = why });
            failed.Add(item.N);
            failCount++;
        }

        foreach (var item in items)
        {
            if (ct.IsCancellationRequested)
            {
                stopped = true;
                break;
            }

            if (item.Parent is { } parent && (failed.Contains(parent) || !done.Contains(parent)))
            {
                Fail(item, "skipped");
                continue;
            }

            var rootId = item.Root ?? "";
            if (!Answers(roots, rootId))
            {
                stopped = true;
                break;
            }

            w.Write(new JournalLine { Type = "start", N = item.N });
            _o.Crash?.Invoke(item.N, "start");
            var r = Do(item, log.Id, roots, ct);
            _o.Crash?.Invoke(item.N, "work");

            if (!r.Ok && item.Kind == StepKinds.Convert7z && item.Keeper is { } home && r.Why != "missing")
            {
                // A game already in its place was moved to Needs attention to make its clean copy there, and that did not work: it goes straight back.
                var back = new JournalLine { Type = "plan", N = next++, Kind = StepKinds.Game, Root = item.Root, From = item.From, To = home, Reason = "put-back" };
                log.Steps[back.N] = back;
                w.Write(back);
                w.Write(new JournalLine { Type = "start", N = back.N });
                var br = Do(back, log.Id, roots, ct);
                if (br.Ok)
                {
                    w.Write(new JournalLine { Type = "done", N = back.N });
                    done.Add(back.N);
                }
                else
                {
                    Fail(back, br.Why ?? "failed");
                }
            }

            if (r.Why is "exists" && item.Kind is StepKinds.Game or StepKinds.Convert7z && item.Reason != "put-back" && item.Keeper is null)
            {
                Fail(item, "exists");
                failCount--; // Counted below only if the fallback fails too.
                var fb = new JournalLine
                {
                    Type = "plan", N = next++, Kind = StepKinds.NeedsAttention, Root = item.Root, From = item.From, To = NeedsTargetNow(roots, item.Root!, TidyNames.LeafName(item.From!)),
                    Reason = Reasons.TargetTaken, Text = Reasons.TargetTakenText, System = item.System, Name = null,
                };
                log.Steps[fb.N] = fb;
                w.Write(fb);
                w.Write(new JournalLine { Type = "start", N = fb.N });
                var fr = Do(fb, log.Id, roots, ct);
                if (fr.Ok)
                {
                    Done(fb);
                }
                else
                {
                    Fail(fb, fr.Why ?? "failed");
                }

                continue;
            }

            if (r.Why is "exists" && item.Kind == StepKinds.NeedsAttention)
            {
                // Something with that name is in Needs attention already: use the next numbered folder.
                var again = item.Copy();
                again.To = NeedsTargetNow(roots, item.Root!, TidyNames.LeafName(item.From!));
                log.Steps[item.N] = again;
                w.Write(again);
                r = Do(again, log.Id, roots, ct);
            }

            if (r.Ok)
            {
                Done(item, r.Result);
            }
            else if (r.Convert is { PartialPath: { } partial })
            {
                // The conversion didn't check out: its unfinished zip goes to Needs attention; the .7z stays where it was.
                Fail(item, "conversion");
                var partialRel = TidyNames.ToRel(BaseOf(roots, rootId), partial);
                if (partialRel is not null)
                {
                    var name = TidyNames.LeafName(item.To!);
                    var fb = new JournalLine
                    {
                        Type = "plan", N = next++, Kind = StepKinds.NeedsAttention, Root = item.Root, From = partialRel, To = NeedsTargetNow(roots, rootId, name),
                        Reason = Reasons.ConversionFailed, Text = Reasons.ConversionFailedText,
                    };
                    log.Steps[fb.N] = fb;
                    w.Write(fb);
                    w.Write(new JournalLine { Type = "start", N = fb.N });
                    var fr = Do(fb, log.Id, roots, ct);
                    if (fr.Ok)
                    {
                        Done(fb);
                    }
                    else
                    {
                        Fail(fb, fr.Why ?? "failed");
                    }
                }
            }
            else if (!Answers(roots, rootId))
            {
                stopped = true;
                Fail(item, "offline");
                break;
            }
            else
            {
                Fail(item, r.Why ?? "failed");
            }
        }

        var doneSteps = items.Count(i => done.Contains(i.N) && i.Kind is StepKinds.Game or StepKinds.Convert7z or StepKinds.NeedsAttention or StepKinds.Unconvert);
        if (stopped)
        {
            w.Write(new JournalLine { Type = "stopped", Done = doneSteps, Of = total });
        }
        else
        {
            w.Write(new JournalLine { Type = "finished", Moved = moved, Converted = converted, NeedsAttention = needs, Failed = failCount });
        }

        return new ApplyOutcome(log.Id, stopped, moved, converted, needs, failCount, doneSteps, total, moves, stripped);
    }

    private string NeedsTargetNow(Dictionary<string, TidyRoot> roots, string rootId, string name)
    {
        var b = BaseOf(roots, rootId);
        var top = TidyPlanner.FindTop(b, TidyNames.NeedsAttentionFolder) ?? TidyNames.NeedsAttentionFolder;
        for (var i = 1; ; i++)
        {
            var rel = TidyNames.Join(i == 1 ? top : TidyNames.Join(top, i.ToString()), name);
            if (!File.Exists(TidyNames.ToFull(b, rel)) && !Directory.Exists(TidyNames.ToFull(b, rel)))
            {
                return rel;
            }
        }
    }

    private sealed record Step(bool Ok, string? Why, JournalLine? Result = null, ConvertResult? Convert = null);

    private static Step FromMove(MoveResult r) => r switch
    {
        MoveResult.Moved => new Step(true, null),
        MoveResult.TargetExists => new Step(false, "exists"),
        MoveResult.SourceMissing => new Step(false, "missing"),
        _ => new Step(false, "failed"),
    };

    private static string TempName(string runId) => $".couchbox-tidy-{runId}-tmp";

    private Step Do(JournalLine item, string runId, Dictionary<string, TidyRoot> roots, CancellationToken ct)
    {
        var rootId = item.Root ?? "";
        var from = Abs(roots, rootId, item.From);
        var to = Abs(roots, rootId, item.To);
        try
        {
            switch (item.Kind)
            {
                case StepKinds.FolderCreate:
                    Directory.CreateDirectory(to!);
                    return new Step(true, null);
                case StepKinds.FolderRemove:
                    Directory.Delete(from!, false);
                    return new Step(true, null);
                case StepKinds.FolderCase:
                    return TwoStep(from!, to!, runId);
                case StepKinds.Convert7z:
                    {
                        if (!File.Exists(from!))
                        {
                            return new Step(false, "missing");
                        }

                        if (File.Exists(to!))
                        {
                            return new Step(false, "exists");
                        }

                        var c = item.Strip == true ? TidyConverter.Strip(from!, to!, ct)
                            : TidyConverter.IsZipTarget(to!) ? TidyConverter.Convert(from!, to!, ct) : TidyConverter.ExtractDisc(from!, to!, ct);
                        return c.Ok
                            ? new Step(true, null, new JournalLine { Size = c.Size, Crc = c.Crc })
                            : new Step(false, c.Why == "exists" ? "exists" : "conversion", null, c);
                    }

                case StepKinds.Unconvert:
                    return DoUnconvert(item, from!, to!, Abs(roots, rootId, item.Keeper)!);
                default:
                    if (to is not null)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    }

                    return item.CaseOnly == true ? TwoStep(from!, to!, runId) : FromMove(NoOverwrite.Move(from!, to!));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new Step(false, "failed");
        }
    }

    private static Step TwoStep(string from, string to, string runId)
    {
        var tmp = Path.Combine(Path.GetDirectoryName(from)!, TempName(runId));
        var first = NoOverwrite.Move(from, tmp);
        if (first != MoveResult.Moved)
        {
            return FromMove(first);
        }

        var second = NoOverwrite.Move(tmp, to);
        if (second != MoveResult.Moved)
        {
            NoOverwrite.Move(tmp, from);
        }

        return FromMove(second);
    }

    private Step DoUnconvert(JournalLine item, string from, string to, string zip)
    {
        var fp = TidyConverter.FileFingerprint(zip);
        if (fp is null || fp.Value.Size != item.Size || !string.Equals(fp.Value.Crc, item.Crc, StringComparison.OrdinalIgnoreCase))
        {
            return new Step(false, "changed");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (string.Equals(zip, to, StringComparison.OrdinalIgnoreCase))
        {
            // The file Couchbox made stands where the original goes (a game fixed in its place): it steps aside, the original returns, then it is removed.
            var aside = Path.Combine(Path.GetDirectoryName(zip)!, "." + Path.GetFileName(zip) + ".couchbox-undo");
            if (NoOverwrite.Move(zip, aside) != MoveResult.Moved)
            {
                return new Step(false, "failed");
            }

            var back = NoOverwrite.Move(from, to);
            if (back != MoveResult.Moved)
            {
                NoOverwrite.Move(aside, zip);
                return FromMove(back);
            }

            File.Delete(aside);
            return new Step(true, null);
        }

        var moved = NoOverwrite.Move(from, to);
        if (moved != MoveResult.Moved)
        {
            return FromMove(moved);
        }

        File.Delete(zip);
        return new Step(true, null);
    }

    // ---- the copy that stays with the library, and the run list ----

    private void Archive(RunLog log, Dictionary<string, TidyRoot> roots)
    {
        foreach (var r in roots.Values.Where(r => r.Writable))
        {
            try
            {
                var dir = Path.Combine(r.Path, TidyNames.LogFolder);
                Directory.CreateDirectory(dir);
                File.Copy(log.Path, Path.Combine(dir, log.Id + ".jsonl"), true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A read-only or full share: the copy on the box is the record.
            }
        }

        Prune();
    }

    /// <summary>Drops the log of a run in which nothing happened (and its copies). Only logs, never games.</summary>
    public void Discard(string id, IEnumerable<TidyRoot> roots)
    {
        try
        {
            File.Delete(RunPath(id));
            foreach (var r in roots)
            {
                File.Delete(Path.Combine(r.Path, TidyNames.LogFolder, id + ".jsonl"));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left behind; harmless.
        }
    }

    /// <summary>Only the newest runs are kept (design decision 12). Only logs are removed, never games.</summary>
    public void Prune()
    {
        try
        {
            var files = Directory.EnumerateFiles(games.RunsDir, "*.jsonl").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(_o.KeepRuns).ToList();
            foreach (var f in files)
            {
                File.Delete(f);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Left for next time.
        }
    }

    /// <summary>The runs on this box, newest first.</summary>
    public List<RunLog> ListRuns()
    {
        var list = new List<RunLog>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(games.RunsDir, "*.jsonl").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal))
            {
                if (TidyJournal.Load(f) is { } log)
                {
                    list.Add(log);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // No runs yet.
        }

        return list;
    }

    /// <summary>Fills the run list from the copies kept in the Games folders, but only when this box has no runs of its own.</summary>
    public int RefillFromFolders(IEnumerable<TidyRoot> roots)
    {
        if (ListRuns().Count > 0)
        {
            return 0;
        }

        var copied = 0;
        foreach (var r in roots.Where(r => !r.Offline))
        {
            try
            {
                var dir = Path.Combine(r.Path, TidyNames.LogFolder);
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (var f in Directory.EnumerateFiles(dir, "*.jsonl").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Take(_o.KeepRuns))
                {
                    var target = RunPath(Path.GetFileNameWithoutExtension(f));
                    if (!File.Exists(target))
                    {
                        Directory.CreateDirectory(games.RunsDir);
                        File.Copy(f, target);
                        copied++;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Try the next folder.
            }
        }

        Prune();
        return copied;
    }

    // ---- an interrupted run (6.5) ----

    /// <summary>
    /// For every step marked "start" with no answer, looks at where the file really is and records the truth. Nothing is
    /// ever repaired by deleting. Returns the number of steps settled.
    /// </summary>
    public int Settle(RunLog log, Dictionary<string, TidyRoot> roots)
    {
        var settled = 0;
        using var w = new RunWriter(log.Path);
        foreach (var s in log.Steps.Values.Where(s => log.Progress.GetValueOrDefault(s.N) == "started").ToList())
        {
            var from = Abs(roots, s.Root ?? "", s.From);
            var to = Abs(roots, s.Root ?? "", s.To);
            if (from is null && to is null)
            {
                continue;
            }

            bool Has(string? p) => p is not null && (File.Exists(p) || Directory.Exists(p));
            var happened = s.Kind switch
            {
                StepKinds.FolderCreate => Has(to),
                StepKinds.FolderRemove => !Has(from),
                StepKinds.Convert7z when s.Strip == true => Has(to) && Has(from) && TidyConverter.StripMatches(from!, to!),
                StepKinds.Convert7z => Has(to) && Has(from) && (TidyConverter.IsZipTarget(to!) ? ZipMatchesSource(from!, to!) : TidyConverter.DiscMatchesArchive(from!, to!)),
                _ => Has(to) && !Has(from),
            };
            if (happened)
            {
                var fp = s.Kind == StepKinds.Convert7z ? TidyConverter.FileFingerprint(to!) : null;
                w.Write(new JournalLine { Type = "done", N = s.N, Recovered = true, Size = fp?.Size, Crc = fp?.Crc });
                log.Progress[s.N] = "done";
                log.DoneLines[s.N] = new JournalLine { Type = "done", N = s.N, Size = fp?.Size, Crc = fp?.Crc };
            }
            else
            {
                w.Write(new JournalLine { Type = "failed", N = s.N, Why = "interrupted" });
                log.Progress[s.N] = "failed";
                log.FailedWhy[s.N] = "interrupted";

                // A game fixed in its place whose clean file was never made: the original goes straight back (it was only moved aside), recorded like any put-back.
                if (s is { Kind: StepKinds.Convert7z, Strip: true, Keeper: { } home } && !Has(to) && Has(from)
                    && Abs(roots, s.Root ?? "", home) is { } homeAbs && !Has(homeAbs))
                {
                    var back = new JournalLine { Type = "plan", N = log.Steps.Keys.Max() + 1, Kind = StepKinds.Game, Root = s.Root, From = s.From, To = home, Reason = "put-back" };
                    if (NoOverwrite.Move(from!, homeAbs) == MoveResult.Moved)
                    {
                        log.Steps[back.N] = back;
                        w.Write(back);
                        w.Write(new JournalLine { Type = "start", N = back.N });
                        w.Write(new JournalLine { Type = "done", N = back.N });
                        log.Progress[back.N] = "done";
                        log.DoneLines[back.N] = new JournalLine { Type = "done", N = back.N };
                    }
                }
            }

            settled++;
        }

        return settled;
    }

    private static bool ZipMatchesSource(string sevenZip, string zip)
    {
        try
        {
            using var s = new FileStream(sevenZip, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var a = SharpCompress.Archives.SevenZip.SevenZipArchive.Open(s);
            var expected = a.Entries.Where(e => !e.IsDirectory).ToDictionary(e => (e.Key ?? "").Replace('\\', '/').TrimStart('.', '/'), e => (e.Size, (uint)e.Crc));
            using var z = System.IO.Compression.ZipFile.OpenRead(zip);
            var inZip = z.Entries.Where(e => !e.FullName.EndsWith('/')).ToList();
            return inZip.Count == expected.Count && inZip.All(e => expected.TryGetValue(e.FullName, out var w) && w.Size == e.Length && w.Item2 == e.Crc32);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Does what is left of a run that was cut short. Returns what was done.</summary>
    public ApplyOutcome Finish(RunLog log, Dictionary<string, TidyRoot> roots, CancellationToken ct = default)
    {
        Settle(log, roots);
        using var w = new RunWriter(log.Path);
        var pending = log.Pending().OrderBy(s => s.N).ToList();
        var outcome = Process(log, w, pending, roots, ct);
        var reloaded = TidyJournal.Load(log.Path)!;
        Archive(reloaded, roots);
        return outcome;
    }

    // ---- undo (7.4) ----

    public UndoResult Undo(RunLog log, Dictionary<string, TidyRoot> roots, CancellationToken ct = default)
    {
        Settle(log, roots);
        var restored = 0;
        var skipped = 0;
        var offline = false;
        using (var w = new RunWriter(log.Path))
        {
            foreach (var s in log.DoneSteps().Where(s => !log.Undid.Contains(s.N)).OrderByDescending(s => s.N).ToList())
            {
                ct.ThrowIfCancellationRequested();
                if (s.Kind == StepKinds.FolderCreate)
                {
                    w.Write(new JournalLine { Type = "undo", N = s.N, Result = "ok" });
                    continue;
                }

                if (!Answers(roots, s.Root ?? ""))
                {
                    offline = true;
                    break;
                }

                var result = UndoStep(s, log, roots);
                w.Write(new JournalLine { Type = "undo", N = s.N, Result = result });
                if (result == "ok")
                {
                    restored++;
                }
                else
                {
                    skipped++;
                }
            }

            if (offline)
            {
                w.Write(new JournalLine { Type = "undo-partial", Restored = restored, Skipped = skipped });
                return new UndoResult(false, restored, skipped, "A Games folder is offline. Try again when it is back.");
            }

            w.Write(new JournalLine { Type = "undone", Restored = restored, Skipped = skipped });
        }

        var message = skipped == 0
            ? $"Put {restored} {(restored == 1 ? "file" : "files")} back."
            : $"Put {restored} {(restored == 1 ? "file" : "files")} back. {skipped} {(skipped == 1 ? "file" : "files")} couldn't be put back because {(skipped == 1 ? "it was" : "they were")} changed since.";
        return new UndoResult(true, restored, skipped, message);
    }

    private string UndoStep(JournalLine s, RunLog log, Dictionary<string, TidyRoot> roots)
    {
        var rootId = s.Root ?? "";
        var from = Abs(roots, rootId, s.From);
        var to = Abs(roots, rootId, s.To);
        bool Has(string? p) => p is not null && (File.Exists(p) || Directory.Exists(p));
        try
        {
            switch (s.Kind)
            {
                case StepKinds.FolderRemove:
                    Directory.CreateDirectory(from!);
                    return "ok";
                case StepKinds.Convert7z:
                    {
                        // The .7z must be back first; then only the zip Couchbox made, and only if it is still exactly that.
                        if (!File.Exists(from!))
                        {
                            return "changed";
                        }

                        if (!File.Exists(to!))
                        {
                            return "missing";
                        }

                        var done = log.DoneLines.GetValueOrDefault(s.N);
                        var fp = TidyConverter.FileFingerprint(to!);
                        if (done?.Crc is null || fp is null || fp.Value.Size != done.Size || !string.Equals(fp.Value.Crc, done.Crc, StringComparison.OrdinalIgnoreCase))
                        {
                            return "changed";
                        }

                        File.Delete(to!);
                        return "ok";
                    }

                case StepKinds.Unconvert:
                    {
                        // Undoing a put-back of a converted .7z: make the zip again and put the .7z back in Needs attention.
                        var zip = Abs(roots, rootId, s.Keeper)!;
                        if (string.Equals(zip, to, StringComparison.OrdinalIgnoreCase))
                        {
                            // A game fixed in its place: the original goes back to Needs attention and the clean copy is made again where it was.
                            if (!File.Exists(to!) || Has(from))
                            {
                                return "changed";
                            }

                            Directory.CreateDirectory(Path.GetDirectoryName(from!)!);
                            if (NoOverwrite.Move(to!, from!) != MoveResult.Moved)
                            {
                                return "changed";
                            }

                            if (TidyConverter.Strip(from!, zip).Ok)
                            {
                                return "ok";
                            }

                            NoOverwrite.Move(from!, to!);
                            return "changed";
                        }

                        if (!File.Exists(to!) || Has(zip) || Has(from))
                        {
                            return "changed";
                        }

                        var c = s.Strip == true ? TidyConverter.Strip(to!, zip)
                            : TidyConverter.IsZipTarget(zip) ? TidyConverter.Convert(to!, zip) : TidyConverter.ExtractDisc(to!, zip);
                        if (!c.Ok)
                        {
                            return "changed";
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(from!)!);
                        return NoOverwrite.Move(to!, from!) == MoveResult.Moved ? "ok" : "changed";
                    }

                case StepKinds.FolderCase:
                    return TwoStep(to!, from!, log.Id).Ok ? "ok" : "changed";
                default:
                    if (!Has(to))
                    {
                        return "missing";
                    }

                    if (Has(from) && !(s.CaseOnly == true))
                    {
                        return "changed";
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(from!)!);
                    var r = s.CaseOnly == true ? TwoStep(to!, from!, log.Id) : FromMove(NoOverwrite.Move(to!, from!));
                    return r.Ok ? "ok" : "changed";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "changed";
        }
    }

    // ---- empty folders (6.9) ----

    private static readonly HashSet<string> NeverOffered = new(StringComparer.OrdinalIgnoreCase) { TidyNames.NeedsAttentionFolder, TidyNames.ImportFolder };

    private static bool IsEmptyTree(string dir)
    {
        try
        {
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos(
                "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = true }))
            {
                if (e is not DirectoryInfo d || d.LinkTarget is not null || !IsEmptyTree(d.FullName))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Folders the run emptied: the places its files came from (and the folders above them) that hold nothing now.</summary>
    public List<(string RootId, string Rel)> FindEmptyFolders(RunLog log, Dictionary<string, TidyRoot> roots)
    {
        var found = new HashSet<(string, string)>();
        foreach (var s in log.DoneSteps().Where(s => s.Kind is StepKinds.Game or StepKinds.Convert7z or StepKinds.NeedsAttention or StepKinds.Art or StepKinds.Unconvert))
        {
            var rootId = s.Root ?? "";
            if (!roots.TryGetValue(rootId, out var root) || !root.Writable || s.From is null)
            {
                continue;
            }

            var dir = TidyNames.Parent(s.From);
            while (dir.Length > 0)
            {
                var top = dir.Split('/')[0];
                var protectedFolder = NeverOffered.Contains(top) && (dir == top || top.Equals(TidyNames.NeedsAttentionFolder, StringComparison.OrdinalIgnoreCase)) || top.StartsWith('.');
                if (!protectedFolder && IsEmptyTree(TidyNames.ToFull(root.Path, dir)))
                {
                    found.Add((rootId, dir));
                }

                dir = TidyNames.Parent(dir);
            }
        }

        return found.OrderByDescending(f => f.Item2.Count(c => c == '/')).ThenBy(f => f.Item2, StringComparer.Ordinal).ToList();
    }

    /// <summary>Removes the offered folders that are still empty, deepest first, each logged in the same run so undo can make them again.</summary>
    public int RemoveEmptyFolders(RunLog log, IEnumerable<(string RootId, string Rel)> folders, Dictionary<string, TidyRoot> roots)
    {
        var removed = 0;
        var next = log.Steps.Keys.DefaultIfEmpty(0).Max() + 1;
        using var w = new RunWriter(log.Path);
        foreach (var (rootId, rel) in folders.OrderByDescending(f => f.Rel.Count(c => c == '/')))
        {
            if (!roots.TryGetValue(rootId, out var root) || !root.Writable || !Answers(roots, rootId))
            {
                continue;
            }

            var full = TidyNames.ToFull(root.Path, rel);
            if (!Directory.Exists(full) || !IsEmptyTree(full) || new DirectoryInfo(full).EnumerateFileSystemInfos().Any())
            {
                continue; // Something new is in it, or it needs a subfolder removed first that was not offered.
            }

            var line = new JournalLine { Type = "plan", N = next++, Kind = StepKinds.FolderRemove, Root = rootId, From = rel };
            log.Steps[line.N] = line;
            w.Write(line);
            w.Write(new JournalLine { Type = "start", N = line.N });
            try
            {
                Directory.Delete(full, false);
                w.Write(new JournalLine { Type = "done", N = line.N });
                log.Progress[line.N] = "done";
                removed++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                w.Write(new JournalLine { Type = "failed", N = line.N, Why = "failed" });
                log.Progress[line.N] = "failed";
            }
        }

        w.Write(new JournalLine { Type = "finished", Removed = removed });
        Archive(TidyJournal.Load(log.Path)!, roots);
        return removed;
    }
}
