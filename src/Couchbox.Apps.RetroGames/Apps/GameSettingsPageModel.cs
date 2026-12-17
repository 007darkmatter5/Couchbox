using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Hardware;

using static Couchbox.Launcher.Apps.GamesLibraryText;

namespace Couchbox.Launcher.Apps;

/// <summary>One line the highlight can stop on in Retro Games settings.</summary>
public sealed record GameSettingsRow(string Label, string? Value);

/// <summary>
/// Retro Games settings (opened from the Settings button on the Retro Games page, behind the PIN): how to leave a game with the pad,
/// recording your own two buttons, the game sound test, the Box art row (which opens the Box art page), the Systems row (which opens the Systems page: what this box can play, with an on/off switch each), the Controls row (the Controller map),
/// the ROMs folder row (which folder of the Games folder holds the games), the Games library row (tidy up, Needs attention, Undo, Import) and a last Updates row (which opens the generic
/// app updates screen for Retro Games).
/// Select or Right steps the first row forward, Left steps it back; every change is saved at once. While the two buttons
/// are being recorded the page keeps every command to itself (the buttons being held may be Start or Back), and only Esc
/// on a keyboard or remote cancels it (see <see cref="IEscapeAware"/>).
/// </summary>
public sealed class GameSettingsPageModel : INavPage, IEscapeAware, IDisposable
{
    public const int LeaveRow = 0;
    public const int RecordRow = 1;
    public const int TestRow = 2;
    public const int SoundRow = 3;
    public const int BoxArtRow = 4;
    public const int SystemsRow = 5;
    public const int ControlsRow = 6;
    public const int RomsFolderRow = 7;
    public const int LibraryRow = 8;
    public const int UpdatesRow = 9;

    public const string Title = "Retro Games settings";
    public const string BoxArtLabel = "Box art";
    public const string SystemsLabel = "Systems";
    public const string UpdatesLabel = "Updates";
    public const string ControlsLabel = "Controls";
    public const string RomsFolderLabel = "ROMs folder";
    public const string LibraryLabel = "Games library";
    public const string HelpText = "The Xbox/Guide button, Home, Back and Esc still work too.";
    public const string RecordLabel = "Record your own buttons";
    public const string TestLabel = "Test game sound";
    public const string RecordingText = "Hold the two buttons you want, together, for 2 seconds…";
    public const string SavedText = "Saved. Hold those two buttons for 2 seconds to leave a game.";
    public const string CancelledText = "Recording cancelled.";
    public const string NothingHeldText = "No buttons were held. Nothing changed.";

    public static readonly TimeSpan RecordTime = TimeSpan.FromSeconds(15);

    private readonly LeaveGameStore _store;
    private readonly IComboRecorder _recorder;
    private readonly GameSoundTest _test;
    private readonly TimeSpan _recordTime;
    private readonly Func<PendingAppUpdate?>? _pendingUpdate;
    private readonly AppSoundRow? _sound;
    private readonly SystemSwitches? _systems;
    private CancellationTokenSource? _recording;
    private bool _cancelled;
    private LeaveGameSetting _setting;

    public GameSettingsPageModel(LeaveGameStore store, IComboRecorder recorder, GameSoundTest test, TimeSpan? recordTime = null, Func<PendingAppUpdate?>? pendingUpdate = null, AppSoundRow? sound = null, SystemSwitches? systems = null)
    {
        _systems = systems;
        _sound = sound;
        _store = store;
        _recorder = recorder;
        _test = test;
        _recordTime = recordTime ?? RecordTime;
        _pendingUpdate = pendingUpdate;
        _setting = store.Load();
    }

    public int Focus { get; private set; }

    public bool Recording { get; private set; }

    public bool Testing { get; private set; }

    /// <summary>The line under the rows: what is happening or what just happened.</summary>
    public string? Status { get; private set; }

    /// <summary>The last recording or test, for tests and callers that wait for the end.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public event Action? Changed;

    /// <summary>Raised when the Box art row is pressed: open the Box art page.</summary>
    public event Action? BoxArtRequested;

    /// <summary>Raised when the Systems row is pressed: open the Systems page.</summary>
    public event Action? SystemsRequested;

    /// <summary>Raised when the Controls row is pressed: open the Controller map.</summary>
    public event Action? ControlsRequested;

    /// <summary>Raised when the ROMs folder row is pressed: open the ROMs folder picker.</summary>
    public event Action? RomsFolderRequested;

    /// <summary>Raised when the Games library row is pressed: open the Games library.</summary>
    public event Action? LibraryRequested;

    /// <summary>Raised when the Updates row is pressed: open the generic updates screen for Retro Games.</summary>
    public event Action? UpdatesRequested;

    public LeaveGameSetting Setting => _setting;

    public IReadOnlyList<GameSettingsRow> Rows =>
    [
        new("Leave a game", Describe(_setting)),
        new(RecordLabel, null),
        new(TestLabel, null),
        new(AppSoundRow.Label, _sound?.Value() ?? AppSoundRow.DefaultText),
        new(BoxArtLabel, null),
        new(SystemsLabel, _systems?.Summary()),
        new(ControlsLabel, null),
        new(RomsFolderLabel, null),
        new(LibraryLabel, null),
        new(UpdatesLabel, UpdatesValue()),
    ];

    /// <summary>"Up to date" or why an update is waiting ("new arcade emulator").</summary>
    private string UpdatesValue()
    {
        try
        {
            return _pendingUpdate?.Invoke()?.Reason ?? AppUpdatePageModel.UpToDateText;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return AppUpdatePageModel.UpToDateText;
        }
    }

    public static string Text(GameSettingsRow row) => row.Value is null ? row.Label : row.Label + ": " + row.Value;

    /// <summary>Always names the two seconds, so nobody holds the buttons for a moment and gives up.</summary>
    public static string Describe(LeaveGameSetting setting) => setting.Choice switch
    {
        LeaveChoice.LbRb => "Hold LB + RB for 2 seconds",
        LeaveChoice.Custom => "Hold your own buttons for 2 seconds",
        _ => "Hold Start + Select for 2 seconds",
    };

    /// <summary>The choices Left and Right step through; your own buttons only once some were recorded.</summary>
    private LeaveChoice[] Choices => _setting.HasCustom
        ? [LeaveChoice.StartSelect, LeaveChoice.LbRb, LeaveChoice.Custom]
        : [LeaveChoice.StartSelect, LeaveChoice.LbRb];

    public void FocusRow(int index)
    {
        Focus = Math.Clamp(index, 0, Rows.Count - 1);
        Changed?.Invoke();
    }

    /// <summary>A click on a row.</summary>
    public void Press(int index)
    {
        if (!Recording)
        {
            Focus = Math.Clamp(index, 0, Rows.Count - 1);
            Select();
        }

        Changed?.Invoke();
    }

    public bool Handle(NavCommand command)
    {
        if (Recording)
        {
            // Every command is swallowed: Back, Home and Menu may just be the buttons being held. Esc is HandleEscape.
            return true;
        }

        switch (command)
        {
            case NavCommand.Up:
                Focus = Math.Max(0, Focus - 1);
                break;
            case NavCommand.Down:
                Focus = Math.Min(Rows.Count - 1, Focus + 1);
                break;
            case NavCommand.Left:
                if (Focus == LeaveRow)
                {
                    Step(-1);
                }
                else if (Focus == SoundRow)
                {
                    StepSound(-1);
                }

                break;
            case NavCommand.Right:
                if (Focus == LeaveRow)
                {
                    Step(1);
                }
                else if (Focus == SoundRow)
                {
                    StepSound(1);
                }

                break;
            case NavCommand.Select:
                Select();
                break;
            default:
                // Back, Home and Menu are the launcher's.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    /// <summary>Esc on a keyboard or remote: stops a recording. False when nothing was being recorded.</summary>
    public bool HandleEscape()
    {
        if (!Recording)
        {
            return false;
        }

        _cancelled = true;
        _recording?.Cancel();
        return true;
    }

    private void Select()
    {
        switch (Focus)
        {
            case LeaveRow:
                Step(1);
                break;
            case RecordRow:
                StartRecording();
                break;
            case SoundRow:
                StepSound(1);
                break;
            case BoxArtRow:
                BoxArtRequested?.Invoke();
                break;
            case SystemsRow:
                SystemsRequested?.Invoke();
                break;
            case ControlsRow:
                ControlsRequested?.Invoke();
                break;
            case RomsFolderRow:
                RomsFolderRequested?.Invoke();
                break;
            case LibraryRow:
                LibraryRequested?.Invoke();
                break;
            case UpdatesRow:
                UpdatesRequested?.Invoke();
                break;
            default:
                StartTest();
                break;
        }
    }

    /// <summary>"Send sound to": the next (or previous) output; saved at once, used from the next game.</summary>
    private void StepSound(int by)
    {
        Status = _sound is null || _sound.Step(by) ? null : AppSoundRow.SaveFailedText;
    }

    private void Step(int by)
    {
        var choices = Choices;
        var at = Math.Max(0, Array.IndexOf(choices, _setting.Choice));
        var next = _setting with { Choice = choices[(at + by + choices.Length) % choices.Length] };
        if (_store.Save(next))
        {
            _setting = next;
            Status = null;
        }
        else
        {
            Status = NotSavedText;
        }
    }

    private void StartRecording()
    {
        if (Testing)
        {
            return;
        }

        Recording = true;
        _cancelled = false;
        Status = RecordingText;
        _recording = new CancellationTokenSource();
        Pending = RecordAsync(_recording.Token);
    }

    private async Task RecordAsync(CancellationToken ct)
    {
        (ushort A, ushort B)? pair = null;
        try
        {
            pair = await _recorder.RecordAsync(_recordTime, ct);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
        }

        if (_cancelled)
        {
            Status = CancelledText;
        }
        else if (pair is { } p && LeaveGameSetting.ValidPair(p.A, p.B))
        {
            var next = new LeaveGameSetting(LeaveChoice.Custom, p.A, p.B);
            if (_store.Save(next))
            {
                _setting = next;
                Status = SavedText;
            }
            else
            {
                Status = NotSavedText;
            }
        }
        else
        {
            Status = NothingHeldText;
        }

        Recording = false;
        _recording?.Dispose();
        _recording = null;
        Changed?.Invoke();
    }

    private void StartTest()
    {
        if (Testing)
        {
            return;
        }

        Testing = true;
        Status = GameSoundTest.PlayingText;
        Pending = TestAsync();
    }

    private async Task TestAsync()
    {
        // Let the page draw "Playing…" first, even when the answer is immediate.
        await Task.Yield();
        try
        {
            Status = (await _test.RunAsync()).Message;
        }
        finally
        {
            Testing = false;
            Changed?.Invoke();
        }
    }

    public void Dispose()
    {
        _cancelled = true;
        _recording?.Cancel();
    }
}
