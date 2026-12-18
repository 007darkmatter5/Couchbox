using System.Text.RegularExpressions;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Works out what a tidy-up, an import or a one-file action would do, without changing anything (design sections
/// 4 to 6 and 8). Reads each Games folder like the scanner does, tells what each file is, decides which copy stays,
/// where everything goes under the chosen style, and what follows it (pictures, saves).
/// </summary>
public sealed class TidyPlanner(GamesPaths games, AppsPaths apps, TidyIdentifier identifier, Func<IReadOnlyList<GameSystem>> systems, ScanLimits? limits = null)
{
    /// <summary>Shown when the box's own games folder (which the launcher can't write) holds games that were left out.</summary>
    public const string BoxNote = "The games on the box itself can't be tidied.";

    /// <summary>RetroArch's save files for a game: .srm .rtc .sav .state .state1.. .state.auto, and the same with .png.</summary>
    private static readonly Regex SaveSuffix = new(@"^\.(srm|rtc|sav|state\d*|state\.auto)(\.png)?$", RegexOptions.CultureInvariant);

    // Walking and hashing is heavier than the grid's scan, so the time limit is longer; depth and entry limits are the same.
    private readonly ScanLimits _limits = limits ?? new ScanLimits { TimeLimit = TimeSpan.FromMinutes(10) };

    public TidyPlan BuildTidy(IReadOnlyList<TidyRoot> roots, TidySettings settings, IProgress<TidyProgress>? progress, CancellationToken ct) =>
        Build(TidyRunKind.Tidy, roots, settings, progress, ct);

    public TidyPlan BuildImport(IReadOnlyList<TidyRoot> roots, TidySettings settings, IProgress<TidyProgress>? progress, CancellationToken ct) =>
        Build(TidyRunKind.Import, roots, settings, progress, ct);

    // ---- the Import folder's hints ----------------------------------------------------------------

    private static readonly Dictionary<string, HintKind> Hints = BuildHints();

    private static Dictionary<string, HintKind> BuildHints()
    {
        var d = new Dictionary<string, HintKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in new[] { "nes", "famicom", "fc", "nintendo" })
        {
            d[n] = HintKind.Nes;
        }

        foreach (var n in new[] { "snes", "sfc", "superfamicom", "supernintendo" })
        {
            d[n] = HintKind.Snes;
        }

        foreach (var n in new[] { "n64", "nintendo64", "nintendo 64" })
        {
            d[n] = HintKind.N64;
        }

        foreach (var n in new[] { "gc", "gamecube", "ngc", "nintendo gamecube" })
        {
            d[n] = HintKind.GameCube;
        }

        foreach (var n in new[] { "mame", "arcade", "mame2010" })
        {
            d[n] = HintKind.Arcade;
        }

        foreach (var n in new[]
        {
            "wii", "psx", "ps1", "ps2", "psp", "gb", "gbc", "gba", "nds", "genesis", "megadrive", "md",
            "sms", "gamegear", "gg", "pce", "tg16", "segacd", "saturn", "dreamcast", "dc", "3do", "atari2600", "lynx", "neogeo", "fbneo",
            "fba", "mastersystem", "wiiu", "switch", "3ds", "ps3", "xbox", "atari7800", "jaguar", "pcengine", "colecovision", "vectrex",
        })
        {
            d[n] = HintKind.Unsupported;
        }

        return d;
    }

    public static HintKind HintFor(string folderName) => Hints.TryGetValue(folderName, out var h) ? h : HintKind.None;

    // ---- the whole-library plans -------------------------------------------------------------------

    private sealed class RootWork(TidyRoot root)
    {
        public TidyRoot Root { get; } = root;

        public List<Candidate> Subjects { get; } = [];

        /// <summary>For an import: the names (no extension, any case) of the zips already in the library.</summary>
        public HashSet<string> LibraryZips { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private TidyPlan Build(TidyRunKind kind, IReadOnlyList<TidyRoot> roots, TidySettings settings, IProgress<TidyProgress>? progress, CancellationToken ct)
    {
        var plan = new TidyPlan { PreviewId = Guid.NewGuid().ToString("N")[..12], RunKind = kind, Settings = settings };
        var sys = systems();
        var work = new List<RootWork>();
        var total = 0;
        foreach (var root in roots)
        {
            if (root.Offline)
            {
                plan.AnyOffline = true;
                continue;
            }

            var w = new RootWork(root);
            var library = TidyWalker.Walk(root.Path, "", true, sys, _limits, ct);
            if (root.IsBox && !root.Writable)
            {
                // The box's own folder is root-owned on a real box, so it is left out like an offline folder; one
                // line says so, but only when there is something in it that would have been looked at.
                if (library.Files.Count > 0)
                {
                    plan.Notes.Add(BoxNote);
                }

                continue;
            }

            if (library.Truncated || library.TimedOut)
            {
                plan.Notes.Add("There are a lot of games here, so some may not have been looked at yet.");
            }

            if (kind == TidyRunKind.Tidy)
            {
                w.Subjects.AddRange(library.Files.Select(f => TidyWalker.Classify(root, f, sys)));
            }
            else
            {
                foreach (var f in library.Files.Where(f => GameArchives.IsArchive(f.Full)))
                {
                    w.LibraryZips.Add(Path.GetFileNameWithoutExtension(f.Full));
                }

                CollectImport(plan, w, sys, ct);
            }

            total += w.Subjects.Count;
            work.Add(w);
        }

        var done = 0;
        foreach (var w in work)
        {
            foreach (var c in w.Subjects)
            {
                ct.ThrowIfCancellationRequested();
                if (c.Kind == CandidateKind.Cartridge)
                {
                    c.Identity = identifier.Identify(c);
                }

                progress?.Report(new TidyProgress(++done, total));
            }
        }

        foreach (var w in work)
        {
            var rp = new RootPlanner(this, plan, w.Root, settings, sys);
            rp.Run(w.Subjects, w.LibraryZips, kind == TidyRunKind.Import);
            plan.Roots.Add(w.Root);
            if (!w.Root.Writable && rp.HadWork)
            {
                plan.AnyReadOnlyWithWork = true;
            }
        }

        plan.Number();
        return plan;
    }

    private void CollectImport(TidyPlan plan, RootWork w, IReadOnlyList<GameSystem> sys, CancellationToken ct)
    {
        var import = FindTop(w.Root.Path, TidyNames.ImportFolder);
        if (import is null)
        {
            return;
        }

        var found = TidyWalker.Walk(Path.Combine(w.Root.Path, import), import, false, sys, _limits, ct);
        foreach (var f in found.Files)
        {
            var parts = f.Rel.Split('/');
            var hint = parts.Length > 2 ? HintFor(parts[1]) : HintKind.None;
            if (hint == HintKind.Unsupported)
            {
                continue;
            }

            var c = TidyWalker.Classify(w.Root, f, sys);
            c.Hint = hint;
            w.Subjects.Add(c);
        }

        foreach (var dir in SafeDirs(Path.Combine(w.Root.Path, import)))
        {
            if (HintFor(Path.GetFileName(dir)) == HintKind.Unsupported)
            {
                var files = CountFiles(dir);
                if (files > 0)
                {
                    var name = Path.GetFileName(dir);
                    var i = plan.Unsupported.FindIndex(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));
                    if (i >= 0)
                    {
                        plan.Unsupported[i] = plan.Unsupported[i] with { Files = plan.Unsupported[i].Files + files };
                    }
                    else
                    {
                        plan.Unsupported.Add(new UnsupportedFolder(name, files));
                    }
                }
            }
        }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateDirectories().Where(d => !d.Name.StartsWith('.') && d.LinkTarget is null).Select(d => d.FullName).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static int CountFiles(string dir)
    {
        var n = 0;
        try
        {
            var stack = new Stack<(string, int)>();
            stack.Push((dir, 0));
            while (stack.Count > 0 && n < 10_000)
            {
                var (d, depth) = stack.Pop();
                foreach (var e in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if (e.Name.StartsWith('.'))
                    {
                        continue;
                    }

                    if (e is DirectoryInfo)
                    {
                        if (depth < 4 && e.LinkTarget is null)
                        {
                            stack.Push((e.FullName, depth + 1));
                        }
                    }
                    else
                    {
                        n++;
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Count what was seen.
        }

        return n;
    }

    /// <summary>The real name of a folder directly inside the root, whatever its capitals; null if there is none.</summary>
    public static string? FindTop(string rootPath, string name)
    {
        try
        {
            return new DirectoryInfo(rootPath).EnumerateDirectories().FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase))?.Name;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>How many new games wait in Import: cartridge files and archives, not looked inside, not counting unsupported folders.</summary>
    public int CountImport(TidyRoot root, out List<UnsupportedFolder> unsupported, CancellationToken ct)
    {
        unsupported = [];
        var import = FindTop(root.Path, TidyNames.ImportFolder);
        if (import is null)
        {
            return 0;
        }

        var sys = systems();
        var found = TidyWalker.Walk(Path.Combine(root.Path, import), import, false, sys, _limits, ct);
        var count = found.Files.Count(f =>
        {
            var parts = f.Rel.Split('/');
            return !(parts.Length > 2 && HintFor(parts[1]) == HintKind.Unsupported);
        });
        var plan = new TidyPlan { PreviewId = "", RunKind = TidyRunKind.Import, Settings = TidySettings.Default };
        CollectUnsupportedOnly(plan, root, import);
        unsupported = plan.Unsupported;
        return count;
    }

    private void CollectUnsupportedOnly(TidyPlan plan, TidyRoot root, string import)
    {
        foreach (var dir in SafeDirs(Path.Combine(root.Path, import)))
        {
            if (HintFor(Path.GetFileName(dir)) == HintKind.Unsupported && CountFiles(dir) is > 0 and var files)
            {
                plan.Unsupported.Add(new UnsupportedFolder(Path.GetFileName(dir), files));
            }
        }
    }

    // ---- one-file plans ---------------------------------------------------------------------------

    /// <summary>
    /// Files one file out of Needs attention as the named game (Confirm, Identify, Keep this copy instead). With
    /// <paramref name="evictRel"/> the copy that stayed in the library goes to Needs attention first, as a duplicate.
    /// Null when the file is not a cartridge game.
    /// </summary>
    public TidyPlan? BuildFile(TidyRoot root, string rel, string systemId, string name, TidyRunKind kind, TidySettings settings, string? evictRel = null, string? evictKeptText = null)
    {
        var sys = systems();
        var full = TidyNames.ToFull(root.Path, rel);
        var c = TidyWalker.Classify(root, new TidyWalker.Found(full, rel, new FileInfo(full).Length), sys);
        if (c.Kind != CandidateKind.Cartridge || c.System is null || !string.Equals(c.System.Id, systemId, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var raw = identifier.Identify(c);
        c.Identity = TidyIdentifier.WithStrip(c, raw with { Kind = IdentityKind.User, SystemId = systemId, Name = name, StripHeader = false, CleanCrc = null });
        var plan = new TidyPlan { PreviewId = Guid.NewGuid().ToString("N")[..12], RunKind = kind, Settings = settings };
        var rp = new RootPlanner(this, plan, root, settings, sys);
        rp.RunSingle(c, evictRel, evictKeptText);
        plan.Roots.Add(root);
        plan.Number();
        return plan;
    }

    /// <summary>Puts one file back where it was: a plain move, with its folders made again if they are gone.</summary>
    public TidyPlan BuildPutBack(TidyRoot root, string fromRel, string toRel, TidySettings settings)
    {
        var plan = new TidyPlan { PreviewId = Guid.NewGuid().ToString("N")[..12], RunKind = TidyRunKind.PutBack, Settings = settings };
        var rp = new RootPlanner(this, plan, root, settings, systems());
        rp.RunPutBack(fromRel, toRel);
        plan.Roots.Add(root);
        plan.Number();
        return plan;
    }

    /// <summary>Puts a converted .7z back and removes the zip Couchbox made from it (only if unchanged; checked when it is done).</summary>
    public TidyPlan BuildUnconvert(TidyRoot root, string sevenZipInNeeds, string sevenZipOriginal, string zipRel, long zipSize, string zipCrc, TidySettings settings, bool strip = false)
    {
        var plan = new TidyPlan { PreviewId = Guid.NewGuid().ToString("N")[..12], RunKind = TidyRunKind.PutBack, Settings = settings };
        var rp = new RootPlanner(this, plan, root, settings, systems());
        rp.RunUnconvert(sevenZipInNeeds, sevenZipOriginal, zipRel, zipSize, zipCrc, strip);
        plan.Roots.Add(root);
        plan.Number();
        return plan;
    }

    // ---- the preview ------------------------------------------------------------------------------

    public static TidyPreview Describe(TidyPlan plan, bool singleRoot = true)
    {
        string P(TidyRoot? r, string rel) => plan.Roots.Count > 1 && r is not null ? $"{r.Label}: {rel}" : rel;
        var moved = new List<PreviewRow>();
        var folders = new List<PreviewRow>();
        var converted = new List<PreviewRow>();
        var stripped = new List<PreviewRow>();
        var needs = new List<PreviewRow>();
        foreach (var s in plan.Steps)
        {
            var l = s.Line;
            var root = plan.RootById(l.Root ?? "");
            var shownFrom = s.DisplayFrom ?? l.From;
            var notes = plan.Steps.Where(c => c.Parent == s && c.Line.Kind is StepKinds.Art or StepKinds.Save).SelectMany(c => c.Notes).Concat(s.Notes).ToList();
            switch (l.Kind)
            {
                case StepKinds.Game:
                    moved.Add(new PreviewRow(P(root, shownFrom!), P(root, l.To!), null, notes));
                    break;
                case StepKinds.FolderCase:
                    folders.Add(new PreviewRow(P(root, l.From!), P(root, l.To!)));
                    break;
                case StepKinds.Convert7z when l.Strip == true:
                    // A file already in its place is shown where it is (its step reads the copy in Needs attention).
                    notes.Insert(0, "The 512-byte copier header is removed; the original is kept in Needs attention");
                    stripped.Add(new PreviewRow(P(root, l.Keeper ?? shownFrom!), P(root, l.To!), null, notes));
                    break;
                case StepKinds.Convert7z when !TidyConverter.IsZipTarget(l.To!):
                    notes.Insert(0, "The disc is taken out of the archive, which is kept in Needs attention");
                    moved.Add(new PreviewRow(P(root, shownFrom!), P(root, l.To!), null, notes));
                    break;
                case StepKinds.Convert7z or StepKinds.Unconvert:
                    notes.Insert(0, "The .7z is kept in Needs attention");
                    converted.Add(new PreviewRow(P(root, shownFrom!), P(root, l.To!), null, notes));
                    break;
                case StepKinds.NeedsAttention when l.Reason != Reasons.Converted:
                    needs.Add(new PreviewRow(P(root, shownFrom!), P(root, l.To!), l.Text, notes));
                    break;
            }
        }

        var groups = new List<PreviewGroup>
        {
            new("moved", "Will be moved or renamed", moved.Count, moved),
            new("stripped", "Will have the copier header removed", stripped.Count, stripped),
            new("converted", "Will be converted to .zip", converted.Count, converted),
            new("needs", "Going to Needs attention", needs.Count, needs),
            new("folders", "Folders renamed to the usual capitals", folders.Count, folders),
        };
        return new TidyPreview(plan.PreviewId, plan.RunKind == TidyRunKind.Import ? TidyPreviewKind.Import : TidyPreviewKind.Tidy, plan.Settings.Style,
            moved.Count, converted.Count, plan.AlreadyTidy, needs.Count, groups, plan.Notes, true, null, plan.Unsupported, stripped.Count);
    }

    // ---- one root --------------------------------------------------------------------------------

    private sealed class Decision
    {
        public required Candidate C { get; init; }

        public string? NeedsCode { get; set; }

        public string? NeedsText { get; set; }

        public string? Suggest { get; set; }

        public string? Keeper { get; set; }

        public bool IsExisting { get; init; }
    }

    private sealed class RootPlanner
    {
        private readonly TidyPlanner _p;
        private readonly TidyPlan _plan;
        private readonly TidyRoot _root;
        private readonly TidySettings _s;
        private readonly IReadOnlyList<GameSystem> _sys;
        private readonly Dictionary<string, Dictionary<string, string>> _listings = [];
        private readonly HashSet<string> _plannedTargets = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _plannedNeeds = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _plannedDirs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _freed = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _claimed = new(StringComparer.Ordinal);
        private readonly HashSet<string> _saveTargets = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _caseMap = new(StringComparer.Ordinal);
        private readonly List<PlanStep> _caseSteps = [];
        private readonly List<PlanStep> _steps = [];
        private HashSet<string>? _saves;

        public RootPlanner(TidyPlanner p, TidyPlan plan, TidyRoot root, TidySettings s, IReadOnlyList<GameSystem> sys)
        {
            _p = p;
            _plan = plan;
            _root = root;
            _s = s;
            _sys = sys;
        }

        public bool HadWork { get; private set; }

        // ---- the disk, looked at once per folder ----

        private Dictionary<string, string> Names(string absDir)
        {
            if (_listings.TryGetValue(absDir, out var known))
            {
                return known;
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var e in new DirectoryInfo(absDir).EnumerateFileSystemInfos())
                {
                    map.TryAdd(e.Name, e.Name);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not there: nothing in it.
            }

            return _listings[absDir] = map;
        }

        // A relative path as it will be after the capital-letter folder renames, and back to what is on disk now.
        private string Eff(string rel) => Remap(rel, _caseMap);

        private string Disk(string eff) => Remap(eff, _caseMap.ToDictionary(kv => kv.Value, kv => kv.Key, StringComparer.Ordinal));

        private static string Remap(string rel, Dictionary<string, string> map)
        {
            var slash = rel.IndexOf('/');
            var top = slash < 0 ? rel : rel[..slash];
            return map.TryGetValue(top, out var to) ? to + (slash < 0 ? "" : rel[slash..]) : rel;
        }

        private bool Exists(string effRel)
        {
            if (_freed.Contains(effRel))
            {
                return false;
            }

            var disk = Disk(effRel);
            var parent = TidyNames.Parent(disk);
            return Names(TidyNames.ToFull(_root.Path, parent)).ContainsKey(TidyNames.LeafName(disk));
        }

        private bool DirExists(string effRel) => Exists(effRel) || _plannedDirs.Contains(effRel);

        private PlanStep Add(JournalLine line, PlanStep? parent = null)
        {
            line.Root ??= _root.Id;
            var step = new PlanStep(line, parent) { DisplayFrom = line.From is null || line.Root != _root.Id ? line.From : Disk(line.From) };
            _steps.Add(step);
            return step;
        }

        private void EnsureDirs(string effRelDir)
        {
            if (effRelDir.Length == 0)
            {
                return;
            }

            var built = "";
            foreach (var part in effRelDir.Split('/'))
            {
                built = TidyNames.Join(built, part);
                if (!DirExists(built))
                {
                    _plannedDirs.Add(built);
                    Add(new JournalLine { Type = "plan", Kind = StepKinds.FolderCreate, To = built });
                }
            }
        }

        // ---- the saves and the saved box art on this box ----

        private HashSet<string> Saves()
        {
            if (_saves is not null)
            {
                return _saves;
            }

            _saves = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                foreach (var f in Directory.EnumerateFiles(_p._apps.SavesDir))
                {
                    _saves.Add(Path.GetFileName(f));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // No saves yet.
            }

            return _saves;
        }

        private List<(string From, string To)> SavePairs(string oldBase, string newBase)
        {
            var pairs = new List<(string, string)>();
            if (string.Equals(oldBase, newBase, StringComparison.Ordinal))
            {
                return pairs;
            }

            foreach (var name in Saves().Where(n => n.StartsWith(oldBase + ".", StringComparison.Ordinal) && SaveSuffix.IsMatch(n[oldBase.Length..])).OrderBy(n => n, StringComparer.Ordinal))
            {
                pairs.Add((name, newBase + name[oldBase.Length..]));
            }

            return pairs;
        }

        private bool SaveTargetTaken(List<(string From, string To)> pairs) =>
            pairs.Any(p => (Saves().Contains(p.To) && !pairs.Any(q => q.From == p.To)) || _saveTargets.Contains(p.To));

        // ---- pictures that follow a game ----

        private static readonly (string Sub, string Suffix)[] Places =
            [("", ""), ("boxart", ""), ("images", "-image"), ("images", ""), ("media/box2dfront", ""), ("covers", "")];

        private void FollowArt(Candidate c, PlanStep game, string newFolderEff, string newBase)
        {
            var oldFolderEff = Eff(TidyNames.Parent(c.Rel));
            var oldFolderDisk = c.Folder;
            var bases = new List<(string Stem, bool Rename)> { (c.FileBase, true) };
            if (c.InnerBase is { Length: > 0 } inner && !string.Equals(inner, c.FileBase, StringComparison.Ordinal))
            {
                bases.Add((inner, false));
            }

            foreach (var (stem, rename) in bases)
            {
                foreach (var (sub, suffix) in Places)
                {
                    var dirDisk = sub.Length == 0 ? oldFolderDisk : Path.Combine(oldFolderDisk, sub.Replace('/', Path.DirectorySeparatorChar));
                    var listing = Names(dirDisk);
                    foreach (var ext in GameArtFiles.Extensions)
                    {
                        if (!listing.TryGetValue(stem + suffix + ext, out var actual))
                        {
                            continue;
                        }

                        var fromDisk = Path.Combine(dirDisk, actual);
                        if (!_claimed.Add(fromDisk))
                        {
                            continue;
                        }

                        var fromRel = TidyNames.Join(sub.Length == 0 ? oldFolderEff : TidyNames.Join(oldFolderEff, sub), actual);
                        var newStem = rename ? newBase : stem;
                        var toDir = sub.Length == 0 ? newFolderEff : TidyNames.Join(newFolderEff, sub);
                        var toRel = TidyNames.Join(toDir, newStem + suffix + Path.GetExtension(actual));
                        if (string.Equals(fromRel, toRel, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        var sameFile = string.Equals(fromRel, toRel, StringComparison.OrdinalIgnoreCase);
                        if (!sameFile && (_plannedTargets.Contains(toRel) || Exists(toRel)))
                        {
                            game.Notes.Add($"The picture stays where it is: its new name is taken ({actual})");
                            continue;
                        }

                        _plannedTargets.Add(toRel);
                        EnsureDirs(toDir);
                        var step = Add(new JournalLine { Type = "plan", Kind = StepKinds.Art, From = fromRel, To = toRel, CaseOnly = sameFile ? true : null }, game);
                        step.Notes.Add($"The picture moves too: {fromRel} → {toRel}");
                    }
                }
            }
        }

        private void FollowBoxArt(Candidate c, PlanStep game, string newBase)
        {
            if (c.System is null || string.Equals(c.FileBase, newBase, StringComparison.Ordinal))
            {
                return;
            }

            var dir = GameArtFiles.BoxDir(_p._games, c.System.Id);
            var oldStem = GameArtFiles.SafeBase(c.FileBase);
            var newStem = GameArtFiles.SafeBase(newBase);
            foreach (var ext in new[] { ".png", ".jpg", ".miss" })
            {
                if (!File.Exists(Path.Combine(dir, oldStem + ext)))
                {
                    continue;
                }

                if (File.Exists(Path.Combine(dir, newStem + ext)) || !_saveTargets.Add("art/" + c.System.Id + "/" + newStem + ext))
                {
                    game.Notes.Add("The saved picture stays where it is: its new name is taken");
                    continue;
                }

                Add(new JournalLine { Type = "plan", Kind = StepKinds.Art, Root = TidyRoot.ArtId, From = c.System.Id + "/" + oldStem + ext, To = c.System.Id + "/" + newStem + ext }, game);
            }
        }

        // ---- the steps for one game or one Needs attention move ----

        private string NeedsTop => _needsTop ??= TidyPlanner.FindTop(_root.Path, TidyNames.NeedsAttentionFolder) ?? TidyNames.NeedsAttentionFolder;

        private string? _needsTop;

        private string NeedsTarget(string name)
        {
            for (var i = 1; ; i++)
            {
                var folder = i == 1 ? NeedsTop : TidyNames.Join(NeedsTop, i.ToString());
                var rel = TidyNames.Join(folder, name);
                if (!_plannedNeeds.Contains(rel) && !Exists(rel))
                {
                    _plannedNeeds.Add(rel);
                    return rel;
                }
            }
        }

        private PlanStep AddNeeds(Candidate c, string code, string text, string? suggest = null, string? suggestSystem = null, string? keeper = null, PlanStep? parent = null)
        {
            var to = NeedsTarget(c.Name);
            EnsureDirs(TidyNames.Parent(to));
            HadWork = true;
            return Add(new JournalLine
            {
                Type = "plan", Kind = StepKinds.NeedsAttention, From = Eff(c.Rel), To = to, Reason = code, Text = text,
                Name = suggest, System = suggestSystem ?? c.Identity?.SystemId, Keeper = keeper, Size = c.Identity?.Size, Crc = c.Identity?.Crc,
            }, parent);
        }

        // ---- the whole root ----

        public void Run(List<Candidate> subjects, HashSet<string> libraryZips, bool isImport)
        {
            var decisions = new Dictionary<Candidate, Decision>();
            var winners = new List<Candidate>();
            foreach (var c in subjects)
            {
                switch (c.Kind)
                {
                    case CandidateKind.LeaveAlone:
                        break;
                    case CandidateKind.NotAGameFile:
                        decisions[c] = new Decision { C = c, NeedsCode = Reasons.NotAGameFile, NeedsText = Reasons.NotAGameFileText };
                        break;
                    case CandidateKind.SeveralGames:
                        decisions[c] = new Decision { C = c, NeedsCode = Reasons.SeveralGames, NeedsText = Reasons.SeveralGamesText };
                        break;
                    case CandidateKind.NotPlayable:
                        decisions[c] = new Decision { C = c, NeedsCode = Reasons.NotPlayable, NeedsText = Reasons.NotPlayableText };
                        break;
                    case CandidateKind.Arcade:
                        break; // below
                    case CandidateKind.Cartridge:
                        var id = c.Identity!;
                        if (id.Sure)
                        {
                            winners.Add(c);
                        }
                        else if (id.Kind == IdentityKind.NameOnly)
                        {
                            decisions[c] = new Decision { C = c, NeedsCode = Reasons.NameOnly, NeedsText = Reasons.NameOnlyText(id.Name!), Suggest = id.Name };
                        }
                        else
                        {
                            decisions[c] = new Decision { C = c, NeedsCode = Reasons.CouldNotIdentify, NeedsText = Reasons.CouldNotIdentifyText };
                        }

                        break;
                }
            }

            // Arcade zips: a split clone needs its parent zip in the library (or the BIOS zip); repeat until nothing changes.
            var arcade = subjects.Where(c => c.Kind == CandidateKind.Arcade).ToList();
            var missing = new HashSet<Candidate>();
            bool Present(string name) => libraryZips.Contains(name) || arcade.Any(a => !missing.Contains(a) && string.Equals(a.FileBase, name, StringComparison.OrdinalIgnoreCase));
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var a in arcade.Where(a => !missing.Contains(a) && a.Arcade!.Needs is { } need && !Present(need)))
                {
                    missing.Add(a);
                    changed = true;
                }
            }

            foreach (var a in missing)
            {
                decisions[a] = new Decision { C = a, NeedsCode = Reasons.NeedsParent, NeedsText = Reasons.NeedsParentText(a.Arcade!.Needs + ".zip") };
            }

            var arcadeOk = arcade.Where(a => !missing.Contains(a)).ToList();

            // Import: a copy of the same game already in the folder it would go to takes part in the duplicate check.
            var twins = new List<Candidate>();
            if (isImport)
            {
                foreach (var c in winners)
                {
                    twins.AddRange(FindTwins(c));
                }
            }

            DecideDuplicates(winners, twins, decisions);
            foreach (var t in twins.Where(t => decisions.ContainsKey(t)))
            {
                // A library copy that lost to the new one goes to Needs attention too (it is a step of its own).
            }

            // Where each stays: top-level folders first, so a folder with other capitals is renamed once.
            var wantedTops = new List<string>();
            foreach (var c in winners.Where(w => !decisions.ContainsKey(w)))
            {
                wantedTops.Add(TidyNames.SystemFolder(_s.Style, c.Identity!.SystemId!, c.System!.Name));
            }

            if (arcadeOk.Count > 0)
            {
                wantedTops.Add(TidyNames.ArcadeFolder(_s.Style));
            }

            ResolveTops(wantedTops.Distinct().ToList());

            // Plain names: two different games that would share a name both keep their region.
            var keepRegion = new HashSet<string>(StringComparer.Ordinal);
            if (_s.Style == TidyStyle.Plain)
            {
                var plain = winners.Where(w => !decisions.ContainsKey(w))
                    .GroupBy(w => w.Identity!.SystemId + "/" + TidyNames.FileBase(_s.Style, w.Identity!.Name!).ToLowerInvariant());
                foreach (var g in plain.Where(g => g.Select(w => w.Identity!.Name).Distinct().Count() > 1))
                {
                    foreach (var w in g)
                    {
                        keepRegion.Add(w.Identity!.SystemId + "/" + w.Identity!.Name);
                        _plan.Notes.Add("Some games share a name without their region, so they keep it.");
                    }
                }
            }

            foreach (var c in subjects.Where(s => s.Kind != CandidateKind.LeaveAlone).OrderBy(s => s.Rel, StringComparer.Ordinal))
            {
                if (decisions.TryGetValue(c, out var d))
                {
                    AddNeeds(c, d.NeedsCode!, d.NeedsText!, d.Suggest, null, d.Keeper);
                }
                else if (c.Kind == CandidateKind.Arcade)
                {
                    PlanArcade(c);
                }
                else
                {
                    PlanGame(c, keepRegion.Contains(c.Identity!.SystemId + "/" + c.Identity!.Name));
                }
            }

            // Library copies that lost to a new one.
            foreach (var t in twins.Where(t => decisions.TryGetValue(t, out var d) && d.IsExisting))
            {
                var d = decisions[t];
                AddNeeds(t, d.NeedsCode!, d.NeedsText!, null, null, d.Keeper);
            }

            Finish();
        }

        private void Finish()
        {
            for (var i = 0; i < _caseSteps.Count; i++)
            {
                _plan.Steps.Add(_caseSteps[i]);
            }

            _plan.Steps.AddRange(_steps);
        }

        private IEnumerable<Candidate> FindTwins(Candidate c)
        {
            var id = c.Identity!;
            var top = TidyNames.SystemFolder(_s.Style, id.SystemId!, c.System!.Name);
            var topDisk = TidyPlanner.FindTop(_root.Path, top);
            if (topDisk is null)
            {
                yield break;
            }

            var dir = Path.Combine(_root.Path, topDisk);
            var targetBase = TidyNames.FileBase(_s.Style, id.Name!);
            foreach (var name in Names(dir).Values.Where(n => string.Equals(Path.GetFileNameWithoutExtension(n), targetBase, StringComparison.OrdinalIgnoreCase)))
            {
                var full = Path.Combine(dir, name);
                if (!File.Exists(full) || (!GameArchives.IsArchive(name) && GameTitles.SystemFor(name, _sys) is null))
                {
                    continue;
                }

                var t = TidyWalker.Classify(_root, new TidyWalker.Found(full, TidyNames.Join(topDisk, name), new FileInfo(full).Length), _sys);
                if (t.Kind != CandidateKind.Cartridge)
                {
                    continue;
                }

                t.Identity = _p.identifier.Identify(t);
                if (t.Identity.Sure && t.Identity.SystemId == id.SystemId && t.Identity.Name == id.Name)
                {
                    yield return t;
                }
            }
        }

        private (int, int, int, int, string) Rank(Candidate c, string name)
        {
            var compressed = c.IsArchive;
            // Dolphin cannot open a .zip or .7z, so for GameCube the plain disc is always the copy that stays.
            var format = c.Identity!.SystemId == GameCubeSystems.Id ? (compressed ? 1 : 0)
                : _s.PreferCompressed ? (compressed ? 0 : 1) : (compressed ? 1 : 0);
            var inPlace = string.Equals(Eff(c.Rel), InPlaceTarget(c, name), StringComparison.Ordinal) ? 0 : 1;
            return (c.Identity!.Kind == IdentityKind.Content ? 0 : 1, format, c.IsSevenZip ? 1 : 0, inPlace, c.Rel);
        }

        private string InPlaceTarget(Candidate c, string name)
        {
            var folder = TidyNames.SystemFolder(_s.Style, c.Identity!.SystemId!, c.System!.Name);
            return TidyNames.Join(folder, TidyNames.FileBase(_s.Style, name) + TargetExt(c));
        }

        // The extension a game gets: a .7z becomes .zip, a disc image taken out of a GameCube archive is itself, everything else keeps its own.
        private static string TargetExt(Candidate c) =>
            IsDiscArchive(c) ? Path.GetExtension(c.InnerName ?? ".iso") : c.IsSevenZip ? ".zip" : c.Identity?.StripHeader == true && !c.IsArchive ? ".sfc" : c.Ext;

        private static bool IsDiscArchive(Candidate c) => c.IsArchive && c.Identity?.SystemId == GameCubeSystems.Id;

        private static string Kept(Candidate keeper, Candidate loser)
        {
            var k = keeper.IsSevenZip ? ".zip" : keeper.Ext.ToLowerInvariant();
            var l = loser.IsSevenZip ? ".zip" : loser.Ext.ToLowerInvariant();
            return k == l ? "other" : k;
        }

        private void DecideDuplicates(List<Candidate> winners, List<Candidate> twins, Dictionary<Candidate, Decision> decisions)
        {
            var all = winners.Concat(twins).GroupBy(c => c.Identity!.SystemId + "/" + c.Identity!.Name);
            foreach (var group in all)
            {
                var members = group.ToList();
                if (members.Count < 2)
                {
                    continue;
                }

                var name = members[0].Identity!.Name!;
                var keeper = members.OrderBy(m => Rank(m, name)).First();
                foreach (var m in members.Where(m => m != keeper))
                {
                    var sameContent = m.Identity!.Kind == IdentityKind.Content
                        || (m.Identity.Crc is not null && m.Identity.Size == keeper.Identity!.Size && m.Identity.Crc == keeper.Identity.Crc);
                    var isTwin = twins.Contains(m);
                    if (sameContent)
                    {
                        decisions[m] = new Decision
                        {
                            C = m, IsExisting = isTwin, Suggest = name, NeedsCode = Reasons.Duplicate, NeedsText = Reasons.DuplicateText(name, Kept(keeper, m)),
                            Keeper = twins.Contains(keeper) ? Eff(keeper.Rel) : KeeperTarget(keeper, name),
                        };
                    }
                    else
                    {
                        decisions[m] = new Decision { C = m, IsExisting = isTwin, NeedsCode = Reasons.TargetTaken, NeedsText = Reasons.TargetTakenText };
                    }
                }
            }
        }

        private string KeeperTarget(Candidate keeper, string name) => InPlaceTarget(keeper, name);

        private void ResolveTops(List<string> wanted)
        {
            var tops = Names(_root.Path);
            foreach (var w in wanted)
            {
                if (!tops.TryGetValue(w, out var actual) || string.Equals(actual, w, StringComparison.Ordinal))
                {
                    continue;
                }

                // Another capitals form exists, and not the exact one: it is renamed in two steps (shares ignore capitals).
                if (!Directory.Exists(Path.Combine(_root.Path, actual)))
                {
                    continue;
                }

                _caseMap[actual] = w;
                _caseSteps.Add(new PlanStep(new JournalLine { Type = "plan", Kind = StepKinds.FolderCase, Root = _root.Id, From = actual, To = w }));
                HadWork = true;
            }
        }

        private void PlanArcade(Candidate c)
        {
            var folder = TidyNames.ArcadeFolder(_s.Style);
            var target = TidyNames.Join(folder, c.Name);
            var cur = Eff(c.Rel);
            if (string.Equals(cur, target, StringComparison.Ordinal))
            {
                _plan.AlreadyTidy++;
                _plannedTargets.Add(target);
                return;
            }

            var same = string.Equals(cur, target, StringComparison.OrdinalIgnoreCase);
            if (!same && (_plannedTargets.Contains(target) || Exists(target)))
            {
                AddNeeds(c, Reasons.TargetTaken, Reasons.TargetTakenText);
                return;
            }

            _plannedTargets.Add(target);
            EnsureDirs(folder);
            HadWork = true;
            Add(new JournalLine { Type = "plan", Kind = StepKinds.Game, From = cur, To = target, Reason = "arcade", System = "arcade", Name = c.FileBase, CaseOnly = same ? true : null });
        }

        private void PlanGame(Candidate c, bool keepRegion)
        {
            var id = c.Identity!;
            var extract = IsDiscArchive(c);
            var convert = c.IsSevenZip && !extract;
            var strip = id.StripHeader;
            var folder = TidyNames.SystemFolder(_s.Style, id.SystemId!, c.System!.Name);
            var newBase = TidyNames.FileBase(_s.Style, id.Name!, keepRegion);
            var target = TidyNames.Join(folder, newBase + TargetExt(c));
            var cur = Eff(c.Rel);
            if (string.Equals(cur, target, StringComparison.Ordinal))
            {
                if (strip)
                {
                    PlanStripInPlace(c, id, cur);
                    return;
                }

                _plan.AlreadyTidy++;
                _plannedTargets.Add(target);
                return;
            }

            var same = string.Equals(cur, target, StringComparison.OrdinalIgnoreCase);
            if (!same && (_plannedTargets.Contains(target) || Exists(target)))
            {
                AddNeeds(c, Reasons.TargetTaken, Reasons.TargetTakenText);
                return;
            }

            var pairs = SavePairs(c.FileBase, newBase);
            if (SaveTargetTaken(pairs))
            {
                // Moving into Needs attention keeps the name, so its saves still match.
                AddNeeds(c, Reasons.SavesTaken, Reasons.SavesTakenText);
                return;
            }

            _plannedTargets.Add(target);
            foreach (var p in pairs)
            {
                _saveTargets.Add(p.To);
            }

            HadWork = true;
            EnsureDirs(folder);
            // Only the capitals change and the header goes too: the original steps aside first (the clean file cannot sit next to it under a name that differs only by capitals).
            PlanStep? away = null;
            if (strip && same)
            {
                var needsTo = NeedsTarget(c.Name);
                EnsureDirs(TidyNames.Parent(needsTo));
                away = Add(new JournalLine
                {
                    Type = "plan", Kind = StepKinds.NeedsAttention, From = cur, To = needsTo, Reason = Reasons.Converted, Text = Reasons.StrippedText,
                    System = id.SystemId, Keeper = target, Size = id.Size, Crc = id.Crc,
                });
            }

            var step = Add(new JournalLine
            {
                Type = "plan", Kind = convert || extract || strip ? StepKinds.Convert7z : StepKinds.Game, To = target, System = id.SystemId, Name = id.Name,
                Size = strip ? id.Size - SnesHeader.CopierSize : id.Size, Crc = strip ? id.CleanCrc : id.Crc, Reason = id.Kind == IdentityKind.User ? "user" : "content", CaseOnly = same && !strip ? true : null,
                Strip = strip ? true : null, Keeper = strip && same ? cur : null, From = strip && same ? away!.Line.To : cur,
            }, away);
            FollowArt(c, step, folder, newBase);
            FollowBoxArt(c, step, newBase);
            // The note is shown once per game, however many save files it has.
            var savesNoted = false;
            foreach (var (from, to) in pairs)
            {
                var save = Add(new JournalLine { Type = "plan", Kind = StepKinds.Save, Root = TidyRoot.SavesId, From = from, To = to }, step);
                if (!savesNoted)
                {
                    save.Notes.Add("Its saves are renamed too");
                    savesNoted = true;
                }
            }

            if (convert || extract || (strip && !same))
            {
                AddNeeds(c, Reasons.Converted, extract ? Reasons.ExtractedText : strip ? Reasons.StrippedText : Reasons.ConvertedText, null, null, target, step);
            }
        }

        /// <summary>
        /// A game already in its place whose ROM has a copier header. The clean file takes the same place, so the original goes to Needs attention first (a step of
        /// its own, as for any converted file) and the clean file is made from it there. Same name, so saves and pictures stay with it. If making it fails the
        /// run puts the original straight back (see the runner).
        /// </summary>
        private void PlanStripInPlace(Candidate c, Identity id, string cur)
        {
            _plannedTargets.Add(cur);
            HadWork = true;
            var to = NeedsTarget(c.Name);
            EnsureDirs(TidyNames.Parent(to));
            var away = Add(new JournalLine
            {
                Type = "plan", Kind = StepKinds.NeedsAttention, From = cur, To = to, Reason = Reasons.Converted, Text = Reasons.StrippedText,
                System = id.SystemId, Keeper = cur, Size = id.Size, Crc = id.Crc,
            });
            Add(new JournalLine
            {
                Type = "plan", Kind = StepKinds.Convert7z, From = to, To = cur, Keeper = cur, System = id.SystemId, Name = id.Name,
                Size = id.Size - SnesHeader.CopierSize, Crc = id.CleanCrc, Reason = id.Kind == IdentityKind.User ? "user" : "content", Strip = true,
            }, away);
        }

        // ---- one-file plans ----

        public void RunSingle(Candidate c, string? evictRel, string? evictText)
        {
            PlanStep? evict = null;
            if (evictRel is not null)
            {
                _freed.Add(evictRel);
                var to = NeedsTarget(TidyNames.LeafName(evictRel));
                EnsureDirs(TidyNames.Parent(to));
                evict = Add(new JournalLine
                {
                    Type = "plan", Kind = StepKinds.NeedsAttention, From = evictRel, To = to, Reason = Reasons.Duplicate, Text = evictText,
                    System = c.Identity!.SystemId, Name = c.Identity.Name,
                });
                HadWork = true;
            }

            var folder = TidyNames.SystemFolder(_s.Style, c.Identity!.SystemId!, c.System!.Name);
            ResolveTops([folder]);
            PlanGame(c, false);
            if (evict is not null)
            {
                var game = _steps.FirstOrDefault(s => s.Line.Kind is StepKinds.Game or StepKinds.Convert7z);
                evict.Line.Keeper = game?.Line.To;
            }

            Finish();
        }

        public void RunPutBack(string fromRel, string toRel)
        {
            EnsureDirs(TidyNames.Parent(toRel));
            HadWork = true;
            Add(new JournalLine { Type = "plan", Kind = StepKinds.Game, From = fromRel, To = toRel, Reason = "put-back" });
            Finish();
        }

        public void RunUnconvert(string sevenZipInNeeds, string original, string zipRel, long zipSize, string zipCrc, bool strip)
        {
            EnsureDirs(TidyNames.Parent(original));
            HadWork = true;
            var zipFull = TidyNames.ToFull(_root.Path, zipRel);
            var zipBase = Path.GetFileNameWithoutExtension(zipFull);
            var oldBase = Path.GetFileNameWithoutExtension(original);
            var step = Add(new JournalLine
            {
                Type = "plan", Kind = StepKinds.Unconvert, From = sevenZipInNeeds, To = original, Keeper = zipRel, Size = zipSize, Crc = zipCrc, Reason = "put-back", Strip = strip ? true : null,
            });
            // Saves go back to the .7z's name; pictures stay with the zip's name (the zip is going).
            foreach (var (from, to) in SavePairs(zipBase, oldBase))
            {
                Add(new JournalLine { Type = "plan", Kind = StepKinds.Save, Root = TidyRoot.SavesId, From = from, To = to }, step);
            }

            Finish();
        }
    }

    internal TidyIdentifier identifier { get; } = identifier;

    internal GamesPaths _games { get; } = games;

    internal AppsPaths _apps { get; } = apps;
}
