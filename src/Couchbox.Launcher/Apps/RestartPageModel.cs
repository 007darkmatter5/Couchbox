using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

public enum RestartScreen
{
    /// <summary>"Restart Couchbox?" with Cancel (first, and highlighted) and Restart.</summary>
    Confirm,

    /// <summary>The helper has been asked: "Restarting Couchbox...". The box goes down in a moment.</summary>
    Restarting,

    /// <summary>Refused because an update or install is running, or the helper could not do it. One OK button.</summary>
    Refused,
}

/// <summary>
/// Settings, Restart: ask first, then ask the root helper to restart the box. Cancel is the button the highlight starts on, so a stray
/// OK press never restarts anything. Works with arrows + OK/A and Back/Esc/B only.
/// </summary>
public sealed class RestartPageModel(IRebootClient? client) : INavPage
{
    public const string Question = "Restart Couchbox?";
    public const string Explanation = "The box restarts and comes back to the home screen in a minute or so. Whatever is playing stops.";
    public const string RestartingText = "Restarting Couchbox...";

    private static readonly string[] ConfirmButtons = ["Cancel", "Restart"];
    private static readonly string[] OkButtons = ["OK"];

    public RestartScreen Screen { get; private set; } = RestartScreen.Confirm;

    /// <summary>Which button the highlight is on. Starts on Cancel.</summary>
    public int Focus { get; private set; }

    /// <summary>What went wrong, in plain words, when <see cref="Screen"/> is Refused.</summary>
    public string? Message { get; private set; }

    /// <summary>Set once Cancel or OK was pressed: the page asks the launcher to go back to the Settings list.</summary>
    public bool LeaveRequested { get; private set; }

    /// <summary>The request to the helper, for tests to wait on.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public event Action? Changed;

    public IReadOnlyList<string> Buttons => Screen switch
    {
        RestartScreen.Confirm => ConfirmButtons,
        RestartScreen.Refused => OkButtons,
        _ => [],
    };

    public bool Handle(NavCommand command)
    {
        if (Screen == RestartScreen.Restarting)
        {
            // Nothing to press while it restarts; Back still leaves the screen.
            return command != NavCommand.Back;
        }

        switch (command)
        {
            case NavCommand.Left:
            case NavCommand.Up:
                Focus = Math.Max(0, Focus - 1);
                break;
            case NavCommand.Right:
            case NavCommand.Down:
                Focus = Math.Min(Buttons.Count - 1, Focus + 1);
                break;
            case NavCommand.Select:
                Press(Focus);
                return true;
            default:
                // Back (Esc, B) is not used here: it is the same as Cancel, so the launcher takes it to the Settings list.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    public void Press(int index)
    {
        if (index < 0 || index >= Buttons.Count)
        {
            return;
        }

        Focus = index;
        if (Screen == RestartScreen.Refused || Buttons[index] == "Cancel")
        {
            LeaveRequested = true;
            Changed?.Invoke();
            return;
        }

        Screen = RestartScreen.Restarting;
        Changed?.Invoke();
        Pending = RestartAsync();
    }

    private async Task RestartAsync()
    {
        AppsResult? result = null;
        try
        {
            result = client is null ? null : await client.RebootAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
        }

        if (result is { Ok: true })
        {
            return;
        }

        Message = result is { Code: AppsCodes.Busy } ? AppsSentences.RestartBusy : AppsSentences.CouldNotRestart;
        Screen = RestartScreen.Refused;
        Focus = 0;
        Changed?.Invoke();
    }
}
