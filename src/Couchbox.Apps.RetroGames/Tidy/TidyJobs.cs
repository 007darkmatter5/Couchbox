namespace Couchbox.Launcher.Apps;

public enum TidyJobState
{
    Idle,

    /// <summary>Looking at the games to build a preview. Changes nothing, so it may be cancelled.</summary>
    Looking,

    /// <summary>A tidy-up, an import, an undo or a "finish it" is moving files. It is never cancelled by leaving a page.</summary>
    Working,
}

/// <summary>
/// The one tidy-up job the TV page and the web page share. A run is started here, on its own task with no cancel, so it
/// goes on when somebody leaves the page or the browser closes; coming back shows its progress or what it ended with.
/// The preview, the result and the empty-folder offer wait here until a page takes them (<see cref="Clear"/>).
/// Nothing here logs a name or a path.
/// </summary>
public sealed class TidyJobs(GameTidyService service)
{
    public const string FailedText = "That didn't work. Please try again.";

    private readonly object _lock = new();
    private CancellationTokenSource? _look;

    public TidyJobState State { get; private set; }

    /// <summary>Which sort of run the preview or the job is for.</summary>
    public TidyPreviewKind Kind { get; private set; }

    public TidyPreview? Preview { get; private set; }

    /// <summary>What a tidy-up, an import or a "finish it" ended with. Held until <see cref="Clear"/>.</summary>
    public TidyResult? Result { get; private set; }

    /// <summary>What an undo ended with.</summary>
    public UndoResult? UndoOutcome { get; private set; }

    /// <summary>A plain sentence when the job could not run at all.</summary>
    public string? Error { get; private set; }

    public event Action? Changed;

    /// <summary>"Looking at your games…" or "Tidying…" with how far it is. Null when nothing is going on.</summary>
    public (string Phase, TidyProgress Progress)? Progress => service.Current;

    public bool Active => State != TidyJobState.Idle;

    public GameTidyService Service => service;

    /// <summary>Starts looking. False when something is already going on.</summary>
    public bool StartPreview(TidyPreviewKind kind)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (State != TidyJobState.Idle)
            {
                return false;
            }

            State = TidyJobState.Looking;
            Kind = kind;
            Preview = null;
            Result = null;
            UndoOutcome = null;
            Error = null;
            cts = _look = new CancellationTokenSource();
        }

        Changed?.Invoke();
        _ = Task.Run(async () =>
        {
            TidyPreview? preview = null;
            string? error = null;
            try
            {
                preview = await service.BuildPreviewAsync(kind, null, cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception)
            {
                error = FailedText;
            }

            lock (_lock)
            {
                if (ReferenceEquals(_look, cts))
                {
                    _look = null;
                    State = TidyJobState.Idle;
                    Preview = preview;
                    Error = error;
                }
            }

            Changed?.Invoke();
        });
        return true;
    }

    /// <summary>Stops looking (nothing has been changed). A run that is moving files is never stopped.</summary>
    public void CancelLooking()
    {
        CancellationTokenSource? cts;
        lock (_lock)
        {
            if (State != TidyJobState.Looking)
            {
                return;
            }

            cts = _look;
            _look = null;
            State = TidyJobState.Idle;
            Preview = null;
        }

        cts?.Cancel();
        Changed?.Invoke();
    }

    /// <summary>Starts the run the preview showed. It can't be cancelled from here.</summary>
    public bool StartApply(string previewId) =>
        Begin(() => service.ApplyAsync(previewId), result => Result = result);

    /// <summary>"Finish it" for an interrupted run.</summary>
    public bool StartFinish(string runId) =>
        Begin(() => service.FinishInterruptedAsync(runId), result => Result = result);

    public bool StartUndo(string runId) =>
        Begin(() => service.UndoAsync(runId), result => UndoOutcome = result);

    private bool Begin<T>(Func<Task<T>> work, Action<T> keep)
        where T : class
    {
        lock (_lock)
        {
            if (State != TidyJobState.Idle)
            {
                return false;
            }

            State = TidyJobState.Working;
            Result = null;
            UndoOutcome = null;
            Error = null;
        }

        Changed?.Invoke();
        _ = Task.Run(async () =>
        {
            T? outcome = null;
            string? error = null;
            try
            {
                outcome = await work();
            }
            catch (Exception)
            {
                error = FailedText;
            }

            lock (_lock)
            {
                if (outcome is not null)
                {
                    keep(outcome);
                }

                Error = error;
                Preview = null;
                State = TidyJobState.Idle;
            }

            Changed?.Invoke();
        });
        return true;
    }

    /// <summary>A page took the preview or the result: forget them (never while a job is going on).</summary>
    public void Clear()
    {
        lock (_lock)
        {
            if (State != TidyJobState.Idle)
            {
                return;
            }

            Preview = null;
            Result = null;
            UndoOutcome = null;
            Error = null;
        }

        Changed?.Invoke();
    }
}
