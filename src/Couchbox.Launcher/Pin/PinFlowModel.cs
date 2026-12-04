using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Pin;

public enum PinFlowMode
{
    /// <summary>Ask for the PIN; if none exists yet, choose one first.</summary>
    Unlock,

    /// <summary>Enter the current PIN, then choose a new one.</summary>
    Change,
}

public enum PinStep
{
    Enter,
    Current,
    Choose,
    Confirm,
    Done,
}

/// <summary>
/// The PIN pad without the browser: which key has the highlight, the dots, and what each step says.
/// The digits typed are kept only until the step ends and are never shown, only counted.
/// Back is never used here: it falls through so the launcher takes the person back where they came from.
/// </summary>
public sealed class PinFlowModel : INavPage
{
    public const string DeleteLabel = "Delete";

    /// <summary>Keys by row: 1-9, then 0 (wide) and Delete.</summary>
    public static readonly string[][] Rows =
    [
        ["1", "2", "3"],
        ["4", "5", "6"],
        ["7", "8", "9"],
        ["0", DeleteLabel],
    ];

    private readonly PinStore _store;
    private readonly PinSession _session;
    private string _entry = "";
    private string _first = "";
    private string _current = "";

    public PinFlowModel(PinStore store, PinSession session, PinFlowMode mode)
    {
        _store = store;
        _session = session;
        Mode = mode;
        Row = 1;
        Column = 1;
        Restart();
    }

    public PinFlowMode Mode { get; }

    /// <summary>What the pad says when it asks for the PIN (the Store asks before it installs or removes).</summary>
    public string? EnterPrompt { get; init; }

    public PinStep Step { get; private set; }

    public int Row { get; private set; }

    public int Column { get; private set; }

    /// <summary>A line under the prompt, such as "Those didn't match. Try again."</summary>
    public string? Notice { get; private set; }

    /// <summary>Raised when the page should redraw.</summary>
    public event Action? Changed;

    /// <summary>Raised once when the flow finishes: unlocked, or the PIN was changed.</summary>
    public event Action? Finished;

    /// <summary>How many digits are in, 0 to 4. The dots show this and nothing else.</summary>
    public int Filled => _entry.Length;

    public PinStatus Status => _store.Status();

    /// <summary>The pad takes digits only when it is not locked out or broken.</summary>
    public bool Usable => Status.State is PinState.Ready or PinState.NotSet;

    public const string SetUpTitle = "Set a parental PIN";
    public const string SetUpText = "Settings will ask for this PIN every time. Pick 4 numbers that grown-ups will remember.";

    public string Prompt => Step switch
    {
        PinStep.Choose => Mode == PinFlowMode.Unlock ? SetUpTitle : "Choose a new 4-digit PIN",
        PinStep.Confirm => "Enter it again",
        PinStep.Current => "Enter your current PIN",
        PinStep.Done => "PIN changed.",
        _ => EnterPrompt ?? "Enter your PIN to open Settings",
    };

    /// <summary>A sentence under the prompt: on the first-time set-up screen, what the PIN is for.</summary>
    public string? Intro => Mode == PinFlowMode.Unlock && Step == PinStep.Choose ? SetUpText : null;

    /// <summary>The line to show under the prompt now, including a live lockout countdown.</summary>
    public string? Message
    {
        get
        {
            var status = Status;
            return status.State switch
            {
                PinState.Locked => $"Too many tries. Try again in {Countdown(status.Remaining)}.",
                PinState.Unreadable => "The PIN can't be checked right now, so this stays locked. Press Back to leave.",
                _ => Notice,
            };
        }
    }

    public static string Countdown(TimeSpan left)
    {
        var seconds = (int)Math.Ceiling(Math.Max(0, left.TotalSeconds));
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    public string FocusLabel => Rows[Row][Column];

    /// <summary>Back out to the start of the flow (used when a locked pad opens again).</summary>
    public void Restart()
    {
        _entry = "";
        _first = "";
        _current = "";
        Notice = null;
        Step = Mode == PinFlowMode.Change ? PinStep.Current
            : _store.Status().State == PinState.NotSet ? PinStep.Choose : PinStep.Enter;
    }

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left:
                Column = Math.Max(0, Column - 1);
                break;
            case NavCommand.Right:
                Column = Math.Min(Rows[Row].Length - 1, Column + 1);
                break;
            case NavCommand.Up:
                MoveVertical(-1);
                break;
            case NavCommand.Down:
                MoveVertical(1);
                break;
            case NavCommand.Select:
                Press(FocusLabel);
                return true;
            default:
                // Back: nothing here ever skips the pad, and the launcher goes back.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key)
    {
        if (key == "Backspace")
        {
            Press(DeleteLabel);
            return true;
        }

        if (key.Length == 1 && key[0] is >= '0' and <= '9')
        {
            Press(key);
            return true;
        }

        return false;
    }

    /// <summary>A key pressed by Select, a number key or a click.</summary>
    public void Press(string label)
    {
        if (Step == PinStep.Done)
        {
            return;
        }

        if (!Usable)
        {
            Changed?.Invoke();
            return;
        }

        if (label == DeleteLabel)
        {
            if (_entry.Length > 0)
            {
                _entry = _entry[..^1];
            }
        }
        else if (_entry.Length < PinStore.Length)
        {
            _entry += label;
            if (_entry.Length == PinStore.Length)
            {
                Submit();
            }
        }

        Changed?.Invoke();
    }

    private void Submit()
    {
        var entry = _entry;
        _entry = "";
        Notice = null;
        switch (Step)
        {
            case PinStep.Enter:
                Check(_store.Verify(entry), () => Finish());
                break;
            case PinStep.Current:
                Check(_store.Verify(entry), () =>
                {
                    _current = entry;
                    Step = PinStep.Choose;
                });
                break;
            case PinStep.Choose:
                _first = entry;
                Step = PinStep.Confirm;
                break;
            case PinStep.Confirm:
                if (entry != _first)
                {
                    _first = "";
                    Step = PinStep.Choose;
                    Notice = "Those didn't match. Try again.";
                    break;
                }

                Save(entry);
                break;
        }
    }

    private void Check(PinResult result, Action onCorrect)
    {
        switch (result)
        {
            case PinResult.Correct:
                onCorrect();
                break;
            case PinResult.Wrong:
                Notice = "That's not the PIN.";
                break;
            default:
                // Locked or unreadable: Message shows why.
                break;
        }
    }

    private void Save(string pin)
    {
        var ok = Mode == PinFlowMode.Change
            ? _store.Change(_current, pin) == PinResult.Correct
            : _store.Create(pin);
        _first = "";
        _current = "";
        if (!ok)
        {
            Notice = "Couldn't save the PIN. Try again.";
            Step = Mode == PinFlowMode.Change ? PinStep.Current : PinStep.Choose;
            return;
        }

        Finish();
    }

    private void Finish()
    {
        Step = PinStep.Done;
        if (Mode == PinFlowMode.Unlock)
        {
            _session.Unlock();
        }

        Finished?.Invoke();
    }

    // The bottom row has two keys: 0 sits under columns 0 and 1, Delete under column 2.
    private void MoveVertical(int delta)
    {
        var target = Math.Clamp(Row + delta, 0, Rows.Length - 1);
        if (target == Row)
        {
            return;
        }

        var visual = Row == Rows.Length - 1 ? (Column == 0 ? 1 : 2) : Column;
        Row = target;
        Column = target == Rows.Length - 1 ? (visual == 2 ? 1 : 0) : visual;
    }
}
