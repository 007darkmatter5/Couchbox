using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Apps;

/// <summary>What the Games library keeps: the style and "Prefer compressed copies" (on by default).</summary>
public sealed record TidySettings(TidyStyle Style, bool PreferCompressed)
{
    public static TidySettings Default { get; } = new(TidyStyle.Couchbox, true);
}


/// <summary>How a run began and what it is, for the Undo list. "what" in the log.</summary>
public enum TidyRunKind
{
    Tidy,
    Import,
    PutBack,
    Identify,
    Confirm,
    KeepCopy,
}

/// <summary>Which of the two things a person can ask for in one go.</summary>
public enum TidyPreviewKind
{
    Tidy,
    Import,
}

/// <summary>
/// One line of a run's log, one JSON object per line. Plan lines say what will be done (one per step, in order);
/// start/done/failed lines say how far it got. Paths are relative to the folder named by <see cref="Root"/>.
/// Never holds a password or a share login.
/// </summary>
public sealed class JournalLine
{
    [JsonPropertyName("type")] public string Type { get; set; } = "";

    // run header
    [JsonPropertyName("id")] public string? Id { get; set; }
    [JsonPropertyName("what")] public string? What { get; set; }
    [JsonPropertyName("started")] public string? Started { get; set; }
    [JsonPropertyName("preset")] public string? Preset { get; set; }
    [JsonPropertyName("couchbox")] public string? Couchbox { get; set; }
    [JsonPropertyName("roots")] public List<JournalRoot>? Roots { get; set; }

    // plan, start, done, failed
    [JsonPropertyName("n")] public int N { get; set; }
    [JsonPropertyName("kind")] public string? Kind { get; set; }
    [JsonPropertyName("root")] public string? Root { get; set; }
    [JsonPropertyName("from")] public string? From { get; set; }
    [JsonPropertyName("to")] public string? To { get; set; }
    [JsonPropertyName("size")] public long? Size { get; set; }
    [JsonPropertyName("crc")] public string? Crc { get; set; }

    /// <summary>For needs-attention steps: the reason code (see <see cref="Reasons"/>); for a game, how it was identified.</summary>
    [JsonPropertyName("reason")] public string? Reason { get; set; }

    /// <summary>The reason as shown to people.</summary>
    [JsonPropertyName("text")] public string? Text { get; set; }
    [JsonPropertyName("system")] public string? System { get; set; }

    /// <summary>The game's name in the shipped list (what it was identified as, or what is suggested).</summary>
    [JsonPropertyName("name")] public string? Name { get; set; }

    /// <summary>For a duplicate: where the copy that stayed in the library is (relative, same folder).</summary>
    [JsonPropertyName("keeper")] public string? Keeper { get; set; }

    /// <summary>The step this one belongs to (a picture or a save that follows its game). If that step fails this one is skipped.</summary>
    [JsonPropertyName("parent")] public int? Parent { get; set; }

    /// <summary>For a conversion step: the file is a SNES ROM with a 512-byte copier header, and the new file is made without it.</summary>
    [JsonPropertyName("strip")] public bool? Strip { get; set; }

    /// <summary>The name only changes capitals: done in two steps through a temporary name.</summary>
    [JsonPropertyName("caseOnly")] public bool? CaseOnly { get; set; }
    [JsonPropertyName("why")] public string? Why { get; set; }
    [JsonPropertyName("result")] public string? Result { get; set; }
    [JsonPropertyName("recovered")] public bool? Recovered { get; set; }

    // finished, stopped, undone
    [JsonPropertyName("moved")] public int? Moved { get; set; }
    [JsonPropertyName("converted")] public int? Converted { get; set; }
    [JsonPropertyName("needsAttention")] public int? NeedsAttention { get; set; }
    [JsonPropertyName("failed")] public int? Failed { get; set; }
    [JsonPropertyName("removed")] public int? Removed { get; set; }
    [JsonPropertyName("done")] public int? Done { get; set; }
    [JsonPropertyName("of")] public int? Of { get; set; }
    [JsonPropertyName("restored")] public int? Restored { get; set; }
    [JsonPropertyName("skipped")] public int? Skipped { get; set; }

    public JournalLine Copy() => (JournalLine)MemberwiseClone();
}

public sealed record JournalRoot(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label);

/// <summary>The step kinds in a run's log.</summary>
public static class StepKinds
{
    public const string Game = "game";
    public const string Art = "art";
    public const string Save = "save";
    public const string NeedsAttention = "needs-attention";
    public const string FolderCreate = "folder-create";
    public const string FolderCase = "folder-case";
    public const string Convert7z = "convert-7z";

    /// <summary>"Put back" of a converted .7z: the .7z returns and the zip Couchbox made is removed.</summary>
    public const string Unconvert = "unconvert";
    public const string FolderRemove = "folder-remove";
}


// ---- what the pages are given ------------------------------------------------------------------

/// <summary>One row of the preview list. Paths are relative to the Games folder they are in, never absolute.</summary>
public sealed record PreviewRow(string From, string To, string? Reason = null, IReadOnlyList<string>? Notes = null);

public sealed record PreviewGroup(string Id, string Title, int Count, IReadOnlyList<PreviewRow> Rows);

/// <summary>
/// What a tidy-up (or an import) would do. Nothing has been changed yet. <see cref="CanApply"/> is false when there is
/// nothing to do, or the folder is read-only (then <see cref="Blocked"/> says why, in words for people).
/// </summary>
public sealed record TidyPreview(
    string Id,
    TidyPreviewKind Kind,
    TidyStyle Style,
    int Moved,
    int Converted,
    int AlreadyTidy,
    int NeedsAttention,
    IReadOnlyList<PreviewGroup> Groups,
    IReadOnlyList<string> Notes,
    bool CanApply,
    string? Blocked,
    IReadOnlyList<UnsupportedFolder> Unsupported,
    int Stripped = 0)
{
    public bool NothingToDo => Moved + Converted + Stripped + NeedsAttention == 0;
}

/// <summary>A folder in Import named for a system Couchbox can't play yet. It is left where it is.</summary>
public sealed record UnsupportedFolder(string Name, int Files);

public enum TidyOutcome
{
    /// <summary>Everything planned was done (some single files may still have been reported as not moved).</summary>
    Done,

    /// <summary>The Games folder went offline part way. The run can be undone or finished later.</summary>
    Stopped,

    /// <summary>A game is running, or another run is working.</summary>
    Busy,

    /// <summary>The preview is not the current one any more.</summary>
    NoPreview,

    ReadOnly,
    Failed,
}

public sealed record TidyResult(
    TidyOutcome Outcome,
    string? RunId,
    int Moved,
    int Converted,
    int NeedsAttention,
    int Failed,
    int DoneSteps,
    int TotalSteps,
    EmptyFolderOffer? EmptyFolders,
    string Message,
    int Stripped = 0);

/// <summary>Folders that are completely empty after a run. <see cref="Id"/> is given back to confirm the removal.</summary>
public sealed record EmptyFolderOffer(string Id, int Count, IReadOnlyList<string> Folders);

public enum RunState
{
    /// <summary>All planned steps were tried.</summary>
    Finished,

    /// <summary>The Games folder went away part way.</summary>
    Stopped,

    /// <summary>No end line: the power went or the launcher stopped.</summary>
    Interrupted,

    Undone,

    /// <summary>An undo that did not get to the end.</summary>
    UndoPartial,
}

/// <summary>One run in the Undo list.</summary>
public sealed record TidyRunSummary(string Id, DateTimeOffset Started, TidyRunKind Kind, RunState State, string Summary, bool CanUndo, string? CannotUndoWhy);

public sealed record UndoResult(bool Ok, int Restored, int Skipped, string Message);

public sealed record TidyStatus(
    int NeedsAttentionCount,
    IReadOnlyList<TidyRunSummary> Runs,
    TidyRunSummary? Interrupted,
    int ImportCount,
    IReadOnlyList<UnsupportedFolder> ImportUnsupported,
    IReadOnlyList<string> Notes,
    bool ReadOnly,
    bool Offline,
    bool Working,
    TidySettings Settings);

public enum AttentionAction
{
    Identify,
    Confirm,
    KeepThisCopy,
    PutBack,
}

/// <summary>One file in Needs attention, with why it is there and what can be done with it.</summary>
public sealed record AttentionItem(
    string Id,
    string FileName,
    string Reason,
    string ReasonCode,
    string? SuggestedName,
    string? SystemId,
    IReadOnlyList<AttentionAction> Actions,
    string? Blocked,
    string Where);

public sealed record AttentionResult(bool Ok, string Message, string? RunId = null);
