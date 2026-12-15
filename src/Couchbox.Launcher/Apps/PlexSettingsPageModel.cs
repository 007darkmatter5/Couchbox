using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

/// <summary>
/// Plex settings (the Settings button of Plex's Store page, behind the PIN): an Updates row (the generic app updates screen,
/// like Retro Games settings has) and Sign out of Plex. Sign out asks first, and only works while Plex is not open. It deletes
/// what Plex saved (the sign-in too) and nothing else.
/// </summary>
public sealed class PlexSettingsPageModel : INavPage
{
    public const string Title = "Plex settings";
    public const string UpdatesLabel = "Updates";
    public const string UpdatesId = "updates";
    public const string SoundId = "sound";
    public const string SignOutId = "signout";
    public const string SignOutLabel = "Sign out of Plex";
    public const string ConfirmText = "Sign out of Plex? Plex will ask for a code next time.";
    public const string KeepLabel = "Keep";
    public const string SignedOutText = "Signed out. Plex will ask for a code next time.";
    public const string OpenText = "Plex is open. Close it first, then try again.";
    public const string FailedText = "Couldn't sign out. Try again.";

    public const string KeepId = "keep";
    public const string ConfirmId = "confirm";

    private readonly AppsPaths _paths;
    private readonly Func<bool> _plexRunning;
    private readonly Func<AppsPaths, bool> _delete;
    private readonly Func<PendingAppUpdate?>? _pendingUpdate;
    private readonly AppSoundRow? _sound;
    private int _focus;

    /// <summary>Where the Sign out row is among the rows (Updates, Send sound to, Sign out).</summary>
    private const int SignOutIndex = 2;

    public PlexSettingsPageModel(AppsPaths paths, Func<bool> plexRunning, Func<AppsPaths, bool>? delete = null, Func<PendingAppUpdate?>? pendingUpdate = null, AppSoundRow? sound = null)
    {
        _sound = sound;
        _pendingUpdate = pendingUpdate;
        _paths = paths;
        _plexRunning = plexRunning;
        _delete = delete ?? PlexFiles.DeleteSavedData;
    }

    public event Action? Changed;

    /// <summary>Raised when the Updates row is pressed: open the generic updates screen for Plex.</summary>
    public event Action? UpdatesRequested;

    /// <summary>The "are you sure" step is showing.</summary>
    public bool Confirming { get; private set; }

    /// <summary>The line under the buttons: what just happened.</summary>
    public string? Status { get; private set; }

    /// <summary>The buttons now showing, in order.</summary>
    public IReadOnlyList<AppButton> Buttons => Confirming
        ? [new(KeepId, KeepLabel), new(ConfirmId, SignOutLabel)]
        : [new(UpdatesId, UpdatesText()), new(SoundId, _sound?.Text() ?? AppSoundRow.Label + ": " + AppSoundRow.DefaultText), new(SignOutId, SignOutLabel)];

    /// <summary>"Updates: Up to date" or why an update is waiting ("Updates: new version").</summary>
    private string UpdatesText()
    {
        try
        {
            return UpdatesLabel + ": " + (_pendingUpdate?.Invoke()?.Reason ?? AppUpdatePageModel.UpToDateText);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return UpdatesLabel + ": " + AppUpdatePageModel.UpToDateText;
        }
    }

    /// <summary>Put the highlight on the Updates row (coming back from the updates screen).</summary>
    public void FocusUpdates() => _focus = 0;

    public string? FocusId => Buttons[Math.Clamp(_focus, 0, Buttons.Count - 1)].Id;

    public bool Handle(NavCommand command)
    {
        switch (command)
        {
            case NavCommand.Left when !Confirming && FocusId == SoundId:
                StepSound(-1);
                break;
            case NavCommand.Right when !Confirming && FocusId == SoundId:
                StepSound(1);
                break;
            case NavCommand.Up:
            case NavCommand.Left:
                _focus = Math.Max(0, _focus - 1);
                break;
            case NavCommand.Down:
            case NavCommand.Right:
                _focus = Math.Min(Buttons.Count - 1, _focus + 1);
                break;
            case NavCommand.Select:
                Press(FocusId!);
                break;
            case NavCommand.Back:
                if (Confirming)
                {
                    Confirming = false;
                    _focus = SignOutIndex;
                    Changed?.Invoke();
                    return true;
                }

                // From the rows: the launcher takes it, back to Plex's Store page.
                return false;
            default:
                // Home and Menu are the launcher's.
                return false;
        }

        Changed?.Invoke();
        return true;
    }

    public bool HandleText(string key) => false;

    /// <summary>A mouse click on a button.</summary>
    public void Activate(string id)
    {
        var index = Buttons.ToList().FindIndex(b => b.Id == id);
        if (index >= 0)
        {
            _focus = index;
            Press(id);
            Changed?.Invoke();
        }
    }

    private void Press(string id)
    {
        switch (id)
        {
            case UpdatesId:
                UpdatesRequested?.Invoke();
                break;
            case SoundId:
                StepSound(1);
                break;
            case SignOutId:
                Status = null;
                Confirming = true;
                _focus = 0; // Keep is the safe answer and starts highlighted
                break;
            case KeepId:
                Confirming = false;
                _focus = SignOutIndex;
                break;
            case ConfirmId:
                SignOut();
                break;
        }
    }

    /// <summary>"Send sound to": the next (or previous) output; saved at once, used the next time Plex starts.</summary>
    private void StepSound(int by)
    {
        Status = _sound is null || _sound.Step(by) ? null : AppSoundRow.SaveFailedText;
    }

    private void SignOut()
    {
        Confirming = false;
        _focus = SignOutIndex;
        if (_plexRunning())
        {
            // Never under a running Plex: its files are in use.
            Status = OpenText;
            return;
        }

        Status = _delete(_paths) ? SignedOutText : FailedText;
    }
}
