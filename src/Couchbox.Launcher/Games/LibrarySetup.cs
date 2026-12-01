using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Games;

/// <summary>Where are your games? A server found on the network, or a path typed with the pad.</summary>
public sealed class LibrarySetup
{
    private static readonly string[] KeyRows = ["qwertyuiop", "asdfghjkl", "zxcvbnm"];
    private static readonly string DigitRow = "1234567890";

    private readonly List<DiscoveredServer> _servers = [];
    private readonly List<string> _shares = [];
    private readonly List<string> _folders = [];
    private string _step = "searching";
    private string _line = "Searching...";
    private DiscoveredServer? _server;
    private string _share = "";
    private string _folder = "";
    private string _path = "";
    private string _user = "";
    private string _password = "";
    private bool _guest = true;
    private bool _typed;
    private bool _keyboard;
    private bool _shift;
    private int _keyIndex;
    private string _focus = "refresh";
    private string _field = "path";
    private SetupAction? _action;
    private LibraryChoice? _choice;

    public string Step => _step;

    public string Line => _line;

    public string PathText => _typed ? _path : Unc();

    public bool KeyboardOpen => _keyboard;

    public string FocusId => _keyboard ? Keys()[Math.Clamp(_keyIndex, 0, Keys().Count - 1)].Id : _focus;

    /// <summary>Username is enough to try. An empty password is still sent.</summary>
    public bool CanConnect => _user.Length > 0;

    public string EntryLabel => _field switch
    {
        "user" => "Username",
        "password" => "Password",
        _ => "Path",
    };

    /// <summary>What the open field shows. A password is dots, never the characters.</summary>
    public string EntryValue => _field switch
    {
        "user" => _user,
        "password" => new string('•', _password.Length),
        _ => _path,
    };

    public string? Error { get; private set; }

    public DiscoveredServer? ChosenServer => _server;

    public string ChosenShare => _share;

    public bool UsingGuest => _guest;

    public string ChosenUser => _user;

    public string ChosenPassword => _password;

    public void ShowBusy(string line)
    {
        _step = "searching";
        _line = line;
        _keyboard = false;
        _action = null;
        Error = null;
    }

    public void ShowServers(IReadOnlyList<DiscoveredServer> servers)
    {
        _servers.Clear();
        _servers.AddRange(servers);
        _step = "servers";
        _line = _servers.Count == 0
            ? "No servers answered. Refresh, or type a path."
            : "Pick a server, or type a path such as //unas/ROMs.";
        _typed = false;
        _keyboard = false;
        _focus = _servers.Count > 0 ? "server:0" : "refresh";
        Error = null;
    }

    public void ClearPassword() => _password = "";

    public void ShowAccount()
    {
        _step = "account";
        _line = "Guest, or a username and password. The password stays on this box.";
        _keyboard = false;
        _shift = false;
        _focus = _user.Length == 0 ? "username" : "password";
    }

    public void ShowShares(IReadOnlyList<string> shares)
    {
        _shares.Clear();
        _shares.AddRange(shares);
        _step = "shares";
        _line = _server is null ? "Pick a share." : "Pick a share on " + _server.Name + ".";
        _keyboard = false;
        _focus = _shares.Count > 0 ? "share:0" : "refresh";
        Error = null;
    }

    public void ShowFolders(IReadOnlyList<string> folders)
    {
        _folders.Clear();
        _folders.AddRange(folders);
        _step = "folders";
        _line = _folder.Length == 0 ? "Use this folder, or open one inside it." : _folder;
        _keyboard = false;
        _focus = "use-folder";
        Error = null;
    }

    public void RememberGuest()
    {
        _guest = true;
        _user = "";
        _password = "";
    }

    public void RememberLogin(string user, string password)
    {
        _guest = false;
        _user = user;
        _password = password;
    }

    public void ShowError(string text) => Error = text;

    public void BackToServers()
    {
        _step = "servers";
        _keyboard = false;
        _line = _servers.Count == 0
            ? "No servers answered. Refresh, or type a path."
            : "Pick a server, or type a path such as //unas/ROMs.";
        _focus = _servers.Count > 0 ? "server:0" : "refresh";
    }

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

    public IReadOnlyList<FocusTarget> Targets()
    {
        if (_keyboard)
        {
            return Keys();
        }

        if (_step == "searching")
        {
            return [];
        }

        if (_step == "account")
        {
            return
            [
                new("guest", "Guest", 0, 0),
                new("username", _user.Length == 0 ? "Username" : _user, 1, 0),
                new("password", _password.Length == 0 ? "Password" : new string('•', Math.Min(_password.Length, 16)), 2, 0),
                new("connect", "Connect", 3, 0),
            ];
        }

        if (_step == "shares")
        {
            var shares = new List<FocusTarget>();
            for (var i = 0; i < _shares.Count; i++)
            {
                shares.Add(new FocusTarget("share:" + i, _shares[i], i, 0));
            }

            return shares;
        }

        if (_step == "folders")
        {
            var folders = new List<FocusTarget> { new("use-folder", "Use this folder", 0, 0) };
            for (var i = 0; i < _folders.Count; i++)
            {
                folders.Add(new FocusTarget("folder:" + i, _folders[i], i + 1, 0));
            }

            return folders;
        }

        var list = new List<FocusTarget>();
        for (var i = 0; i < _servers.Count; i++)
        {
            list.Add(new FocusTarget("server:" + i, _servers[i].Name, i, 0));
        }

        list.Add(new FocusTarget("refresh", "Refresh", _servers.Count, 0));
        list.Add(new FocusTarget("type-path", _path.Length == 0 ? "Type a path" : _path, _servers.Count + 1, 0));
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

        if (command != NavCommand.Select || targets.Count == 0)
        {
            return;
        }

        if (_focus == "refresh")
        {
            _action = new RefreshServers();
            return;
        }

        if (_focus.StartsWith("server:", StringComparison.Ordinal) && int.TryParse(_focus["server:".Length..], out var serverAt) && serverAt < _servers.Count)
        {
            _server = _servers[serverAt];
            _share = "";
            _folder = "";
            _typed = false;
            _action = new OpenServer(_server);
            return;
        }

        if (_focus == "type-path")
        {
            Error = null;
            _typed = true;
            _field = "path";
            _keyboard = true;
            _keyIndex = 0;
            return;
        }

        if (_focus == "guest")
        {
            RememberGuest();
            if (_typed)
            {
                _choice = new LibraryChoice(_path, null, null, true);
            }
            else
            {
                _action = new SubmitAccount(true, null, null);
            }

            return;
        }

        if (_focus == "username")
        {
            OpenField("user");
            return;
        }

        if (_focus == "password")
        {
            OpenField("password");
            return;
        }

        if (_focus == "connect")
        {
            SubmitLogin();
            return;
        }

        if (_focus.StartsWith("share:", StringComparison.Ordinal) && int.TryParse(_focus["share:".Length..], out var shareAt) && shareAt < _shares.Count)
        {
            _share = _shares[shareAt];
            _folder = "";
            _action = new OpenShare(_share);
            return;
        }

        if (_focus == "use-folder")
        {
            _choice = new LibraryChoice(Unc(), _guest ? null : _user, _guest ? null : _password, _guest);
            return;
        }

        if (_focus.StartsWith("folder:", StringComparison.Ordinal) && int.TryParse(_focus["folder:".Length..], out var folderAt) && folderAt < _folders.Count)
        {
            _folder = _folder.Length == 0 ? _folders[folderAt] : _folder + "/" + _folders[folderAt];
            _action = new OpenFolder(_folder);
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

        if (_step == "folders")
        {
            if (_folder.Contains('/'))
            {
                _folder = _folder[.._folder.LastIndexOf('/')];
                _action = new OpenFolder(_folder);
            }
            else if (_folder.Length > 0)
            {
                _folder = "";
                _action = new OpenFolder("");
            }
            else
            {
                _step = "shares";
                _line = _server is null ? "Pick a share." : "Pick a share on " + _server.Name + ".";
                _focus = _shares.Count > 0 ? "share:0" : "refresh";
            }

            return true;
        }

        if (_step is "shares" or "account")
        {
            _step = "servers";
            _line = _servers.Count == 0
                ? "No servers answered. Refresh, or type a path."
                : "Pick a server, or type a path such as //unas/ROMs.";
            _focus = _servers.Count > 0 ? "server:0" : "refresh";
            _typed = false;
            return true;
        }

        return false;
    }

    public SetupAction? TakeAction()
    {
        var action = _action;
        _action = null;
        return action;
    }

    public LibraryChoice? TakeChoice()
    {
        var choice = _choice;
        _choice = null;
        return choice;
    }

    private string Unc()
    {
        if (_typed)
        {
            return _path;
        }

        if (_server is null || _share.Length == 0)
        {
            return "";
        }

        var unc = "//" + _server.Host + "/" + _share;
        return _folder.Length == 0 ? unc : unc + "/" + _folder;
    }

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
            FinishField();
            return;
        }

        if (id == "shift")
        {
            _shift = !_shift;
            return;
        }

        if (id == "delete")
        {
            DeleteOne();
            return;
        }

        Append(id == "space" ? " " : Shifted(id));
    }

    /// <summary>
    /// A keyboard or VNC key while a field is being edited. Arrows stay on the pad path.
    /// </summary>
    public bool Type(string? key)
    {
        if (string.IsNullOrEmpty(key) || !EnsureEditing())
        {
            return false;
        }

        Error = null;

        if (key == " ")
        {
            Append(" ");
            return true;
        }

        if (key.Length != 1 || char.IsControl(key[0]))
        {
            return false;
        }

        Append(key);
        return true;
    }

    /// <summary>Leave the on-screen keyboard. Connect is what sends the password.</summary>
    public void FinishField()
    {
        _keyboard = false;
        _shift = false;
        if (_field == "path")
        {
            _step = "account";
            _line = "Guest, or a username and password. The password stays on this box.";
            _focus = "username";
            return;
        }

        _focus = _field == "user" ? "password" : "connect";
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

    private void OpenField(string field)
    {
        Error = null;
        _field = field;
        _keyboard = true;
        _shift = false;
        _keyIndex = 0;
    }

    private bool EnsureEditing()
    {
        if (_keyboard)
        {
            return true;
        }

        if (_focus == "username")
        {
            OpenField("user");
            return true;
        }

        if (_focus == "password")
        {
            OpenField("password");
            return true;
        }

        if (_focus == "type-path")
        {
            _typed = true;
            OpenField("path");
            return true;
        }

        return false;
    }

    private void SubmitLogin()
    {
        if (_user.Length == 0)
        {
            Error = "That share didn't open. Check the name and password.";
            return;
        }

        Error = null;
        _guest = false;
        if (_typed && _server is null)
        {
            _choice = new LibraryChoice(_path, _user, _password, false);
            return;
        }

        _action = new SubmitAccount(false, _user, _password);
    }

    private void DeleteOne()
    {
        var value = Current();
        if (value.Length > 0)
        {
            SetCurrent(value[..^1]);
        }
    }

    private void Append(string text)
    {
        if (text.Length == 0 || Current().Length >= 64)
        {
            return;
        }

        var room = 64 - Current().Length;
        SetCurrent(Current() + (text.Length > room ? text[..room] : text));
    }

    private string Shifted(string id) =>
        _shift && id.Length == 1 && char.IsLetter(id[0]) ? id.ToUpperInvariant() : id;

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
                var label = _shift ? letter.ToUpperInvariant() : letter;
                list.Add(new FocusTarget("key:" + letter, label, row + r, c));
            }
        }

        row += KeyRows.Length;
        if (_field is "user" or "password")
        {
            var extra = new[] { "space", "@", "!", "$", "\\", ".", "-", "_", "+" };
            for (var i = 0; i < extra.Length; i++)
            {
                list.Add(new FocusTarget("key:" + extra[i], extra[i], row, i));
            }

            row++;
            list.Add(new FocusTarget("key:shift", _shift ? "abc" : "ABC", row, 0));
            list.Add(new FocusTarget("key:delete", "delete", row, 1));
            list.Add(new FocusTarget("key:done", "done", row, 2));
            return list;
        }

        list.Add(new FocusTarget("key:delete", "delete", row, 0));
        list.Add(new FocusTarget("key:done", "done", row, 1));
        return list;
    }
}

public sealed record DiscoveredServer(string Name, string Host);

public abstract record SetupAction;

public sealed record RefreshServers : SetupAction;

public sealed record OpenServer(DiscoveredServer Server) : SetupAction;

public sealed record SubmitAccount(bool Guest, string? User, string? Password) : SetupAction;

public sealed record OpenShare(string Name) : SetupAction;

public sealed record OpenFolder(string Relative) : SetupAction;

public sealed record LibraryChoice(string Unc, string? User, string? Password, bool Guest);

public sealed record ShareListing(bool NeedsCredentials, IReadOnlyList<string> Names, string Error);

public sealed record FolderListing(IReadOnlyList<string> Names, string Error);
