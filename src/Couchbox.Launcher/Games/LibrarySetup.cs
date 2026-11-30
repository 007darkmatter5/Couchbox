using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Games;

/// <summary>Where are your games? A share from the list, or a path typed with the pad.</summary>
public sealed class LibrarySetup
{
    private static readonly string[] KeyRows = ["qwertyuiop", "asdfghjkl", "zxcvbnm"];
    private static readonly string DigitRow = "1234567890";

    private readonly List<string> _shares = [];
    private string _step = "pick";
    private string _path = "";
    private string _user = "";
    private string _password = "";
    private bool _keyboard;
    private int _keyIndex;
    private string _focus = "type-path";
    private string _field = "path";

    public string Step => _step;

    public string PathText => _path;

    public string Username => _user;

    public bool KeyboardOpen => _keyboard;

    public string FocusId => _keyboard ? Keys()[Math.Clamp(_keyIndex, 0, Keys().Count - 1)].Id : _focus;

    public string? Error { get; private set; }

    public void Focus(string id)
    {
        if (_keyboard)
        {
            var keys = Keys();
            for (var i = 0; i < keys.Count; i++)
            {
                if (keys[i].Id == id)
                {
                    _keyIndex = i;
                    return;
                }
            }
        }

        _focus = id;
    }

    public void Load(IReadOnlyList<string> shares)
    {
        _shares.Clear();
        _shares.AddRange(shares);
        if (_step == "pick")
        {
            _focus = _shares.Count > 0 ? "share:0" : "type-path";
        }
    }

    public IReadOnlyList<FocusTarget> Targets()
    {
        if (_keyboard)
        {
            return Keys();
        }

        if (_step == "account")
        {
            return
            [
                new("guest", "Guest", 0, 0),
                new("username", _user.Length == 0 ? "Username" : _user, 1, 0),
                new("connect", "Connect", 2, 0),
            ];
        }

        var list = new List<FocusTarget>();
        for (var i = 0; i < _shares.Count; i++)
        {
            list.Add(new FocusTarget("share:" + i, _shares[i], i, 0));
        }

        list.Add(new FocusTarget("type-path", _path.Length == 0 ? "Type a path" : _path, _shares.Count, 0));
        return list;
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
            if (targets.Count == 0)
            {
                return;
            }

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

        if (_focus.StartsWith("share:", StringComparison.Ordinal) && int.TryParse(_focus["share:".Length..], out var at) && at < _shares.Count)
        {
            _path = _shares[at];
            _step = "account";
            _focus = "guest";
            Error = null;
            return;
        }

        if (_focus == "type-path")
        {
            _field = "path";
            _keyboard = true;
            _keyIndex = DigitRow.IndexOf('/');
            if (_keyIndex < 0)
            {
                _keyIndex = 0;
            }

            return;
        }

        if (_focus == "guest")
        {
            _choice = new LibraryChoice(_path, null, null, true);
            return;
        }

        if (_focus == "username")
        {
            _field = "user";
            _keyboard = true;
            _keyIndex = 0;
            return;
        }

        if (_focus == "connect")
        {
            if (_user.Length == 0)
            {
                Error = "That share didn't open. Check the name and password.";
                return;
            }

            _field = "password";
            _keyboard = true;
            _keyIndex = 0;
        }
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

        if (_step == "account")
        {
            _step = "pick";
            _focus = "type-path";
            return true;
        }

        return false;
    }

    public LibraryChoice? TakeChoice()
    {
        var choice = _choice;
        _choice = null;
        return choice;
    }

    public void ShowError(string text) => Error = text;

    private LibraryChoice? _choice;

    private void ApplyKey(NavCommand command)
    {
        var keys = Keys();
        if (command is NavCommand.Left or NavCommand.Right or NavCommand.Up or NavCommand.Down)
        {
            _keyIndex = LauncherNavigation.Move(keys, Math.Clamp(_keyIndex, 0, keys.Count - 1), command);
            return;
        }

        if (command != NavCommand.Select)
        {
            return;
        }

        var id = keys[Math.Clamp(_keyIndex, 0, keys.Count - 1)].Id["key:".Length..];
        if (id == "done")
        {
            _keyboard = false;
            if (_field == "path")
            {
                _step = "account";
                _focus = "guest";
            }
            else if (_field == "user")
            {
                _focus = "connect";
            }
            else
            {
                _choice = new LibraryChoice(_path, _user, _password, false);
                _password = "";
            }

            return;
        }

        if (id == "delete")
        {
            var value = Current();
            if (value.Length > 0)
            {
                SetCurrent(value[..^1]);
            }

            return;
        }

        if (id == "space" || Current().Length >= 64)
        {
            return;
        }

        SetCurrent(Current() + id);
    }

    private string Current() => _field switch
    {
        "user" => _user,
        "password" => _password,
        _ => _path,
    };

    private void SetCurrent(string value)
    {
        if (_field == "user")
        {
            _user = value;
        }
        else if (_field == "password")
        {
            _password = value;
        }
        else
        {
            _path = value;
        }
    }

    private List<FocusTarget> Keys()
    {
        var list = new List<FocusTarget>();
        var symbols = _field == "path" ? "/" + DigitRow + "." : DigitRow;
        for (var i = 0; i < symbols.Length; i++)
        {
            var ch = symbols[i].ToString();
            list.Add(new FocusTarget("key:" + ch, ch, 0, i));
        }

        var row = 1;
        for (var r = 0; r < KeyRows.Length; r++)
        {
            var letters = KeyRows[r];
            for (var c = 0; c < letters.Length; c++)
            {
                var letter = letters[c].ToString();
                list.Add(new FocusTarget("key:" + letter, letter, row + r, c));
            }
        }

        row += KeyRows.Length;

        list.Add(new FocusTarget("key:delete", "delete", row, 0));
        list.Add(new FocusTarget("key:done", "done", row, 1));
        return list;
    }
}

public sealed record LibraryChoice(string Unc, string? User, string? Password, bool Guest);
