namespace Couchbox.Launcher.Apps;

/// <summary>One step of a plan, before it is numbered. A picture or a save has the game's step as its parent.</summary>
public sealed class PlanStep(JournalLine line, PlanStep? parent = null)
{
    public JournalLine Line { get; } = line;

    public PlanStep? Parent { get; } = parent;

    /// <summary>Where the file is on disk now (the step's From is where it will be once folders with other capitals are renamed).</summary>
    public string? DisplayFrom { get; set; }

    /// <summary>The small lines under the row in the preview: "picture moves too", "picture stays: that name is taken".</summary>
    public List<string> Notes { get; } = [];
}

/// <summary>"Looking at your games… 120 of 340".</summary>
public sealed record TidyProgress(int Done, int Total);

/// <summary>
/// Everything a run is going to do, worked out and ready to show. Nothing has been changed. The steps are numbered in the
/// order they will be done; the preview groups are built from them.
/// </summary>
public sealed class TidyPlan
{
    public required string PreviewId { get; init; }

    public required TidyRunKind RunKind { get; init; }

    public required TidySettings Settings { get; init; }

    /// <summary>The folders this plan reads, in the order of the log's "roots" list.</summary>
    public List<TidyRoot> Roots { get; } = [];

    public List<PlanStep> Steps { get; } = [];

    public List<string> Notes { get; } = [];

    public List<UnsupportedFolder> Unsupported { get; } = [];

    /// <summary>Files already where they belong (no step).</summary>
    public int AlreadyTidy { get; set; }

    /// <summary>Folders left out because they are offline, and folders that can't be changed.</summary>
    public bool AnyOffline { get; set; }

    public bool AnyReadOnlyWithWork { get; set; }

    /// <summary>The moved games' old and new places, for the last-played highlight (filled when the run is applied).</summary>
    public Dictionary<string, string> PathMoves { get; } = [];

    public bool HasWork => Steps.Any(s => s.Line.Kind is StepKinds.Game or StepKinds.NeedsAttention or StepKinds.Convert7z or StepKinds.Unconvert);

    public TidyRoot? RootById(string id) => Roots.FirstOrDefault(r => r.Id == id);

    /// <summary>Numbers the steps 1.. in order and writes the parents' numbers into their companions.</summary>
    public List<JournalLine> Number(int start = 1)
    {
        var n = start;
        foreach (var step in Steps)
        {
            step.Line.N = n++;
        }

        foreach (var step in Steps)
        {
            step.Line.Parent = step.Parent?.Line.N;
        }

        return Steps.Select(s => s.Line).ToList();
    }
}
