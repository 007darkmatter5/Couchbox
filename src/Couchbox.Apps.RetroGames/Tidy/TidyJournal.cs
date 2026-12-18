using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Apps;

/// <summary>What the log of one run says, read back (design 7.3).</summary>
public sealed class RunLog
{
    public required string Id { get; init; }

    public required string Path { get; init; }

    public required JournalLine Header { get; init; }

    /// <summary>The steps by number. A later plan line with the same number replaces the earlier one (a step moved somewhere else).</summary>
    public SortedDictionary<int, JournalLine> Steps { get; } = [];

    /// <summary>"started", "done" or "failed" for each step that got that far.</summary>
    public Dictionary<int, string> Progress { get; } = [];

    public Dictionary<int, JournalLine> DoneLines { get; } = [];

    public Dictionary<int, string> FailedWhy { get; } = [];

    public HashSet<int> Undid { get; } = [];

    public string? LastEnd { get; set; }

    public bool AnyUndoLine { get; set; }

    public JournalLine? Finished { get; set; }

    public JournalLine? Stopped { get; set; }

    public DateTimeOffset Started =>
        DateTimeOffset.TryParse(Header.Started, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : DateTimeOffset.MinValue;

    public TidyRunKind Kind => Header.What switch
    {
        "import" => TidyRunKind.Import,
        "putback" => TidyRunKind.PutBack,
        "identify" => TidyRunKind.Identify,
        "confirm" => TidyRunKind.Confirm,
        "keep" => TidyRunKind.KeepCopy,
        _ => TidyRunKind.Tidy,
    };

    public RunState State
    {
        get
        {
            if (LastEnd == "undone")
            {
                return RunState.Undone;
            }

            if (AnyUndoLine)
            {
                return RunState.UndoPartial;
            }

            return LastEnd switch
            {
                "finished" => RunState.Finished,
                "stopped" => RunState.Stopped,
                _ => RunState.Interrupted,
            };
        }
    }

    public bool IsDone(int n) => Progress.TryGetValue(n, out var p) && p == "done";

    /// <summary>The steps that still have to be done (never started, started without an answer, or failed only because of an interruption).</summary>
    public IEnumerable<JournalLine> Pending() =>
        Steps.Values.Where(s => !Progress.TryGetValue(s.N, out var p) || p == "started" || (p == "failed" && FailedWhy.GetValueOrDefault(s.N) is "interrupted" or "offline"));

    public IEnumerable<JournalLine> DoneSteps() => Steps.Values.Where(s => IsDone(s.N));

    public int Count(string kind) => DoneSteps().Count(s => s.Kind == kind);
}

public static class TidyJournal
{
    public static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static RunLog? Load(string path)
    {
        try
        {
            RunLog? log = null;
            foreach (var text in File.ReadLines(path))
            {
                if (text.Length == 0)
                {
                    continue;
                }

                JournalLine? line;
                try
                {
                    line = JsonSerializer.Deserialize<JournalLine>(text, Json);
                }
                catch (JsonException)
                {
                    continue; // A half-written last line after a power loss.
                }

                if (line is null)
                {
                    continue;
                }

                if (line.Type == "run")
                {
                    log ??= new RunLog { Id = line.Id ?? System.IO.Path.GetFileNameWithoutExtension(path), Path = path, Header = line };
                    continue;
                }

                if (log is null)
                {
                    continue;
                }

                switch (line.Type)
                {
                    case "plan":
                        log.Steps[line.N] = line;
                        break;
                    case "start":
                        log.Progress[line.N] = "started";
                        break;
                    case "done":
                        log.Progress[line.N] = "done";
                        log.DoneLines[line.N] = line;
                        break;
                    case "failed":
                        log.Progress[line.N] = "failed";
                        log.FailedWhy[line.N] = line.Why ?? "";
                        break;
                    case "undo":
                        log.AnyUndoLine = true;
                        if (line.Result is "ok" or "changed" or "missing")
                        {
                            log.Undid.Add(line.N);
                        }

                        break;
                    case "finished":
                        log.LastEnd = "finished";
                        log.Finished = line;
                        break;
                    case "stopped":
                        log.LastEnd = "stopped";
                        log.Stopped = line;
                        break;
                    case "undone":
                        log.LastEnd = "undone";
                        break;
                }
            }

            return log;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>"Dec 8, 3:02 PM — tidied 212 games, converted 4 .7z". The box's own time zone; no folder, file or game is named.</summary>
    public static string Summary(RunLog log)
    {
        var when = log.Started.ToLocalTime().ToString("MMM d, h:mm tt", CultureInfo.InvariantCulture);
        static string Files(int n) => n == 1 ? "1 file" : $"{n} files";
        static string Games(int n) => n == 1 ? "1 game" : $"{n} games";
        var moved = log.Count(StepKinds.Game);
        var stripped = log.DoneSteps().Count(s => s.Kind == StepKinds.Convert7z && s.Strip == true);
        var converted = log.Count(StepKinds.Convert7z) - stripped;
        var needs = log.DoneSteps().Count(s => s.Kind == StepKinds.NeedsAttention && s.Reason != Reasons.Converted);
        var removed = log.Count(StepKinds.FolderRemove);
        var sb = new StringBuilder();
        switch (log.Kind)
        {
            case TidyRunKind.Import:
                sb.Append($"filed {Games(moved + converted + stripped)} from Import");
                break;
            case TidyRunKind.PutBack:
                sb.Append($"put {Files(Math.Max(1, moved + log.Count(StepKinds.Unconvert)))} back");
                break;
            case TidyRunKind.Identify:
                sb.Append("moved 1 file out of Needs attention (identified)");
                break;
            case TidyRunKind.Confirm:
                sb.Append("moved 1 file out of Needs attention (confirmed)");
                break;
            case TidyRunKind.KeepCopy:
                sb.Append("kept a different copy of a game");
                break;
            default:
                sb.Append(moved > 0 || stripped == 0 ? $"tidied {Games(moved)}" : GamesLibraryText.StrippedDone(stripped));
                if (stripped > 0 && moved > 0)
                {
                    sb.Append($", {GamesLibraryText.StrippedDone(stripped)}");
                }

                if (converted > 0)
                {
                    sb.Append($", converted {converted} .7z");
                }

                break;
        }

        if (needs > 0 && log.Kind is TidyRunKind.Tidy or TidyRunKind.Import)
        {
            sb.Append($", {Files(needs)} to Needs attention");
        }

        if (removed > 0)
        {
            sb.Append($", removed {(removed == 1 ? "1 empty folder" : $"{removed} empty folders")}");
        }

        if (log.State == RunState.Stopped || log.State == RunState.Interrupted)
        {
            var total = log.Steps.Values.Count(s => s.Kind is StepKinds.Game or StepKinds.Convert7z or StepKinds.NeedsAttention);
            sb.Append($" (stopped part way: {log.DoneSteps().Count(s => s.Kind is StepKinds.Game or StepKinds.Convert7z or StepKinds.NeedsAttention)} of {total})");
        }

        return $"{when} — {sb}";
    }
}

/// <summary>Appends lines to a run's log and pushes each to the disk before going on, so a power loss loses nothing that was said.</summary>
public sealed class RunWriter : IDisposable
{
    private readonly FileStream _stream;

    public RunWriter(string path)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        _stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
    }

    public void Write(JournalLine line)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line, TidyJournal.Json) + "\n");
        _stream.Write(bytes);
        _stream.Flush(true);
    }

    public void Dispose() => _stream.Dispose();
}
