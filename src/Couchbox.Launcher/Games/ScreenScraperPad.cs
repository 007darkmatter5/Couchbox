using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Games;

/// <summary>
/// Developer id, developer password, and an optional user login.
/// The password is not shown again after it is saved.
/// </summary>
public sealed class ScreenScraperPad
{
    private string _dev = "";
    private string _devPassword = "";
    private string _user = "";
    private string _userPassword = "";
    private string _field = "dev";
    private bool _keyboard;
    private readonly FieldKeyboard _keys = new();
    private string _focus = "ss-dev";
    private ScraperEntry? _result;

    public bool KeyboardOpen => _keyboard;

    public string FocusId => _keyboard ? _keys.CurrentId : _focus;

    public string Prompt => _field switch
    {
        "devpass" => Bullets(_devPassword.Length),
        "userpass" => Bullets(_userPassword.Length),
        "user" => _user,
        _ => _dev,
    };

    public void Focus(string id)
    {
        if (_keyboard)
        {
            _keys.Focus(id);
            return;
        }

        _focus = id;
    }

    public IReadOnlyList<FocusTarget> Targets()
    {
        if (_keyboard)
        {
            return _keys.Keys();
        }

        return
        [
            new("ss-dev", _dev.Length == 0 ? "Developer id" : _dev, 0, 0),
            new("ss-devpass", "Developer password", 1, 0),
            new("ss-user", _user.Length == 0 ? "User, optional" : _user, 2, 0),
            new("ss-userpass", "User password, optional", 3, 0),
            new("ss-save", "Save", 4, 0),
            new("ss-clear", "Clear", 5, 0),
        ];
    }

    public void Apply(NavCommand command)
    {
        if (_keyboard)
        {
            ApplyKey(command);
            return;
        }

        var targets = Targets();
        if (command is NavCommand.Left or NavCommand.Right or NavCommand.Up or NavCommand.Down)
        {
            var index = 0;
            for (var i = 0; i < targets.Count; i++)
            {
                if (targets[i].Id == _focus)
                {
                    index = i;
                }
            }

            _focus = targets[LauncherNavigation.Move(targets, index, command)].Id;
            return;
        }

        if (command != NavCommand.Select)
        {
            return;
        }

        if (_focus == "ss-save")
        {
            _result = new ScraperEntry(_dev, _devPassword, _user, _userPassword, false);
            return;
        }

        if (_focus == "ss-clear")
        {
            _result = new ScraperEntry("", "", "", "", true);
            return;
        }

        _field = _focus switch
        {
            "ss-devpass" => "devpass",
            "ss-user" => "user",
            "ss-userpass" => "userpass",
            _ => "dev",
        };
        _keyboard = true;
        _keys.Reset();
    }

    public bool HandleBack()
    {
        if (_keyboard)
        {
            var value = Current();
            if (value.Length > 0)
            {
                SetCurrent(value[..^1]);
            }
            else
            {
                _keyboard = false;
            }

            return true;
        }

        return false;
    }

    public ScraperEntry? TakeResult()
    {
        var result = _result;
        _result = null;
        return result;
    }

    private void ApplyKey(NavCommand command)
    {
        if (command is NavCommand.Left or NavCommand.Right or NavCommand.Up or NavCommand.Down)
        {
            _keys.Move(command);
            return;
        }

        if (command != NavCommand.Select)
        {
            return;
        }

        var stroke = _keys.Press();
        if (stroke.Kind == "done")
        {
            _keyboard = false;
            _keys.Reset();
            return;
        }

        if (stroke.Kind == "delete")
        {
            var value = Current();
            if (value.Length > 0)
            {
                SetCurrent(value[..^1]);
            }

            return;
        }

        if (!stroke.IsCharacter || Current().Length >= 64)
        {
            return;
        }

        SetCurrent(Current() + stroke.Text);
    }

    private string Current() => _field switch
    {
        "devpass" => _devPassword,
        "user" => _user,
        "userpass" => _userPassword,
        _ => _dev,
    };

    private void SetCurrent(string value)
    {
        switch (_field)
        {
            case "devpass":
                _devPassword = value;
                break;
            case "user":
                _user = value;
                break;
            case "userpass":
                _userPassword = value;
                break;
            default:
                _dev = value;
                break;
        }
    }

    private static string Bullets(int count) => count == 0 ? "" : new string('●', count);
}

public sealed record ScraperEntry(string DevId, string DevPassword, string User, string UserPassword, bool Clear);
