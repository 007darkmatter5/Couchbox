using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Apps;

public enum BoxArtView
{
    List,
    ConfirmRemove,
}

/// <summary>
/// Retro Games > Settings > Box art: the optional ScreenScraper login. Passwords are never drawn: a saved one reads "Saved".
/// Nothing here logs a value.
/// </summary>
public sealed class BoxArtViewModel : INavPage
{
    public const string DevIdId = "devid";
    public const string DevPasswordId = "devpass";
    public const string UserId = "user";
    public const string UserPasswordId = "userpass";
    public const string SaveId = "save";
    public const string RemoveId = "remove";
    public const string RemoveYesId = "remove-yes";
    public const string KeepId = "keep";

    public const string IntroText = "Couchbox finds box art by itself. ScreenScraper can find pictures for more games. It needs your own free ScreenScraper account.";
    public const string OwnFirstText = "Your own pictures in the Games folder are always used first.";
    public const string SavedText = "Saved. ScreenScraper will look for art Couchbox couldn't find.";
    public const string RemovedText = "Removed.";
    public const string FailedText = "Couldn't save. Try again.";
    public const string ConfirmText = "Remove the ScreenScraper login?";

    private readonly ScreenScraperLoginStore _store;
    private string _devId = string.Empty;
    private string _devPassword = string.Empty;
    private string _user = string.Empty;
    private string _userPassword = string.Empty;
    private bool _devSaved;
    private bool _userSaved;
    private string _focusId = DevIdId;
    private string _target = string.Empty;

    public BoxArtViewModel(ScreenScraperLoginStore store)
    {
        _store = store;
        if (store.Load() is { } saved)
        {
            _devId = saved.DevId;
            _devPassword = saved.DevPassword;
            _user = saved.User ?? string.Empty;
            _userPassword = saved.UserPassword ?? string.Empty;
            HasLogin = true;
            _devSaved = _userSaved = true;
        }
    }

    public event Action? Changed;

    public BoxArtView View { get; private set; }

    public KeyboardModel? Keyboard { get; private set; }

    public string? Status { get; private set; }

    /// <summary>A login is saved on the box.</summary>
    public bool HasLogin { get; private set; }

    public string FocusId => _focusId;

    public string DevId => _devId;

    public string User => _user;

    public bool HasDevPassword => _devPassword.Length > 0;

    public bool HasUserPassword => _userPassword.Length > 0;

    /// <summary>Save needs the developer pair.</summary>
    public bool CanSave => _devId.Trim().Length > 0 && _devPassword.Length > 0;

    /// <summary>The buttons the arrows move over, top to bottom.</summary>
    public IReadOnlyList<string> Items => View == BoxArtView.ConfirmRemove
        ? [RemoveYesId, KeepId]
        : [DevIdId, DevPasswordId, UserId, UserPasswordId, .. (CanSave ? [SaveId] : Array.Empty<string>()), .. (HasLogin ? [RemoveId] : Array.Empty<string>())];

    public static string Label(string id) => id switch
    {
        DevIdId => "Developer ID",
        DevPasswordId => "Developer password",
        UserId => "User name (optional)",
        UserPasswordId => "User password (optional)",
        _ => string.Empty,
    };

    /// <summary>What a row shows: text for the two names, "Saved" or "Entered" for a password (never the password).</summary>
    public string Value(string id) => id switch
    {
        DevIdId => _devId.Length == 0 ? "Not set" : _devId,
        UserId => _user.Length == 0 ? "Not set" : _user,
        DevPasswordId => PasswordValue(_devPassword, _devSaved),
        UserPasswordId => PasswordValue(_userPassword, _userSaved),
        _ => string.Empty,
    };

    private static string PasswordValue(string password, bool saved) =>
        password.Length == 0 ? "Not set" : saved ? "Saved" : "Entered";

    public bool Handle(NavCommand command)
    {
        if (Keyboard is { } keyboard)
        {
            var outcome = keyboard.Apply(command);
            if (outcome != KeyboardOutcome.None)
            {
                CloseKeyboard(keyboard, outcome);
            }

            Changed?.Invoke();
            return true;
        }

        var used = true;
        switch (command)
        {
            case NavCommand.Up:
            case NavCommand.Left:
                Move(-1);
                break;
            case NavCommand.Down:
            case NavCommand.Right:
                Move(1);
                break;
            case NavCommand.Select:
                Press(_focusId);
                break;
            case NavCommand.Back:
                if (View == BoxArtView.ConfirmRemove)
                {
                    View = BoxArtView.List;
                    _focusId = RemoveId;
                }
                else
                {
                    used = false;
                }

                break;
            default:
                used = false;
                break;
        }

        Changed?.Invoke();
        return used;
    }

    public bool HandleText(string key)
    {
        if (Keyboard is null)
        {
            return false;
        }

        var used = Keyboard.TypeFromKeyboard(key);
        Changed?.Invoke();
        return used;
    }

    /// <summary>A mouse click on a button: highlight it and press it.</summary>
    public void Activate(string id)
    {
        if (Keyboard is not null || !Items.Contains(id))
        {
            return;
        }

        _focusId = id;
        Press(id);
        Changed?.Invoke();
    }

    public void ClickKey(int row, int column)
    {
        if (Keyboard is not { } keyboard)
        {
            return;
        }

        var outcome = keyboard.Click(row, column);
        if (outcome != KeyboardOutcome.None)
        {
            CloseKeyboard(keyboard, outcome);
        }

        Changed?.Invoke();
    }

    private void Move(int delta)
    {
        var items = Items;
        var at = Math.Max(0, items.ToList().IndexOf(_focusId));
        _focusId = items[Math.Clamp(at + delta, 0, items.Count - 1)];
    }

    private void Press(string id)
    {
        switch (id)
        {
            case DevIdId:
                Open(id, new KeyboardModel(Label(id), _devId, numeric: false, secret: false, maxLength: 64));
                break;
            case UserId:
                Open(id, new KeyboardModel(Label(id), _user, numeric: false, secret: false, maxLength: 64));
                break;
            case DevPasswordId:
            case UserPasswordId:
                // Starts empty: a saved password is never shown again.
                Open(id, new KeyboardModel(Label(id), string.Empty, numeric: false, secret: true, allowReveal: false, maxLength: 64));
                break;
            case SaveId:
                Save();
                break;
            case RemoveId:
                View = BoxArtView.ConfirmRemove;
                _focusId = KeepId;
                Status = null;
                break;
            case RemoveYesId:
                _store.Remove();
                _devId = _devPassword = _user = _userPassword = string.Empty;
                _devSaved = _userSaved = false;
                HasLogin = false;
                View = BoxArtView.List;
                _focusId = DevIdId;
                Status = RemovedText;
                break;
            case KeepId:
                View = BoxArtView.List;
                _focusId = RemoveId;
                break;
        }
    }

    private void Open(string target, KeyboardModel keyboard)
    {
        _target = target;
        Keyboard = keyboard;
        Status = null;
    }

    private void CloseKeyboard(KeyboardModel keyboard, KeyboardOutcome outcome)
    {
        Keyboard = null;
        if (outcome != KeyboardOutcome.Done)
        {
            // Esc: this field stays as it was.
            return;
        }

        var text = keyboard.Text;
        switch (_target)
        {
            case DevIdId:
                _devId = text.Trim();
                break;
            case UserId:
                _user = text.Trim();
                break;
            case DevPasswordId when text.Length > 0:
                _devPassword = text;
                _devSaved = false;
                break;
            case UserPasswordId when text.Length > 0:
                _userPassword = text;
                _userSaved = false;
                break;
        }
    }

    private void Save()
    {
        if (!CanSave)
        {
            return;
        }

        var ok = _store.Save(_devId, _devPassword, _user, _userPassword);
        if (ok)
        {
            HasLogin = true;
            _devSaved = _userSaved = true;
        }

        Status = ok ? SavedText : FailedText;
    }
}
