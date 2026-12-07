using Couchbox.Launcher.Focus;

namespace Couchbox.Launcher.Web;

public enum AccountsView
{
    /// <summary>The usernames, "Add an account", and per account Change password and Remove.</summary>
    List,
    Username,
    Password,
    Confirm,
    ChangePassword,
    ChangeConfirm,
    Remove,

    /// <summary>The accounts file cannot be read: "Start over" sets it aside.</summary>
    StartOver,
}

/// <summary>One button: its id and what it says.</summary>
public sealed record AccountsItem(string Id, string Label);

/// <summary>
/// The TV page for web accounts (Settings, Web settings, Accounts). Pure state: which step, which button has the
/// highlight, the on-screen keyboard. Passwords are held only while a step needs them and are never shown, only counted.
/// Back goes up one step and from the list returns false, so the launcher goes back to Web settings.
/// </summary>
public sealed class AccountsPageModel : INavPage
{
    public const string AddId = "add";
    public const string FieldId = "field";
    public const string NextId = "next";
    public const string YesId = "yes";
    public const string NoId = "no";
    public const string StartOverId = "startover";
    public const string ChangePrefix = "change:";
    public const string RemovePrefix = "remove:";

    private readonly WebAccounts _accounts;
    private string _focusId = AddId;
    private string _username = "";
    private string _password = "";
    private string _confirm = "";
    private string _target = "";

    public AccountsPageModel(WebAccounts accounts)
    {
        _accounts = accounts;
        Refresh();
        _focusId = Items[0].Id;
    }

    public AccountsView View { get; private set; }

    public IReadOnlyList<string> Names { get; private set; } = [];

    /// <summary>True when the accounts file exists but cannot be read.</summary>
    public bool Unreadable { get; private set; }

    public string? Notice { get; private set; }

    public bool NoticeIsError { get; private set; }

    /// <summary>A plain-words problem with what was typed on this step.</summary>
    public string? FieldError { get; private set; }

    public KeyboardModel? Keyboard { get; private set; }

    public string FocusId => _focusId;

    public string Target => _target;

    public event Action? Changed;

    public bool CanAdd => !Unreadable && Names.Count < WebAccounts.MaxAccounts;

    public bool IsTextStep => View is AccountsView.Username or AccountsView.Password or AccountsView.Confirm
        or AccountsView.ChangePassword or AccountsView.ChangeConfirm;

    public bool IsSecretStep => IsTextStep && View != AccountsView.Username;

    public string Title => View switch
    {
        AccountsView.Username => "Choose a username",
        AccountsView.Password => "Choose a password",
        AccountsView.Confirm => "Type the password again",
        AccountsView.ChangePassword => $"New password for {_target}",
        AccountsView.ChangeConfirm => "Type the new password again",
        AccountsView.Remove => $"Remove the account {_target}?",
        AccountsView.StartOver => "Start over?",
        _ => "Accounts",
    };

    public string Help => View switch
    {
        AccountsView.Username => $"Letters, numbers, dots, dashes and underscores, up to {WebAccounts.MaxUsername}.",
        AccountsView.Password or AccountsView.ChangePassword => $"At least {WebAccounts.MinPassword} characters.",
        AccountsView.Remove => "Anyone signed in with it on a computer is signed out. Other accounts are not changed.",
        AccountsView.StartOver => "The unreadable accounts file is set aside, not deleted. Then there are no web accounts, and the first web visit uses your PIN and a code from this screen again.",
        _ => string.Empty,
    };

    /// <summary>What the field shows: the text, dots for a password, "Not set" when empty.</summary>
    public string FieldText
    {
        get
        {
            var value = CurrentValue();
            return value.Length == 0 ? "Not set" : IsSecretStep ? new string('•', value.Length) : value;
        }
    }

    public IReadOnlyList<AccountsItem> Items
    {
        get
        {
            switch (View)
            {
                case AccountsView.List:
                    var items = new List<AccountsItem>();
                    if (Unreadable)
                    {
                        items.Add(new AccountsItem(StartOverId, "Start over"));
                        return items;
                    }

                    foreach (var name in Names)
                    {
                        items.Add(new AccountsItem(ChangePrefix + name, "Change password"));
                        items.Add(new AccountsItem(RemovePrefix + name, "Remove"));
                    }

                    if (CanAdd)
                    {
                        items.Add(new AccountsItem(AddId, "Add an account"));
                    }

                    return items;
                case AccountsView.Remove:
                    return [new AccountsItem(NoId, "Keep it"), new AccountsItem(YesId, "Remove")];
                case AccountsView.StartOver:
                    return [new AccountsItem(NoId, "Cancel"), new AccountsItem(YesId, "Start over")];
                default:
                    return [new AccountsItem(FieldId, Title), new AccountsItem(NextId, "Next")];
            }
        }
    }

    /// <summary>Read the accounts again (they may have changed elsewhere).</summary>
    public void Refresh()
    {
        Unreadable = _accounts.State() == AccountsState.Unreadable;
        Names = _accounts.List();
        if (View == AccountsView.List && Items.All(i => i.Id != _focusId))
        {
            _focusId = Items.Count > 0 ? Items[^1].Id : AddId;
        }

        Changed?.Invoke();
    }

    /// <summary>Called when the page goes away: nothing typed is kept.</summary>
    public void Forget()
    {
        Clear();
        Keyboard = null;
    }

    // ---- input --------------------------------------------------------------------------------

    public bool Handle(NavCommand command)
    {
        Notice = null;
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
                Select(_focusId);
                break;
            case NavCommand.Back:
                used = GoBack();
                break;
        }

        Changed?.Invoke();
        return used;
    }

    public bool HandleText(string key)
    {
        if (Keyboard is { } open)
        {
            var typed = open.TypeFromKeyboard(key);
            Changed?.Invoke();
            return typed;
        }

        // A physical keyboard on a question that wants text: the first key opens the on-screen one.
        if (!IsTextStep || _focusId != FieldId || (key.Length != 1 && key != "Backspace"))
        {
            return false;
        }

        OpenKeyboard();
        var used = Keyboard!.TypeFromKeyboard(key);
        Changed?.Invoke();
        return used;
    }

    /// <summary>A mouse click on a button: highlight it and press it.</summary>
    public void Activate(string id)
    {
        if (Keyboard is not null)
        {
            return;
        }

        Notice = null;
        _focusId = id;
        Select(id);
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

    // ---- moving about -------------------------------------------------------------------------

    private void Move(int by)
    {
        var items = Items;
        var at = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i].Id == _focusId)
            {
                at = i;
            }
        }

        _focusId = items[Math.Clamp(at + by, 0, items.Count - 1)].Id;
    }

    private bool GoBack()
    {
        switch (View)
        {
            case AccountsView.List:
                return false;
            case AccountsView.Confirm:
                Enter(AccountsView.Password);
                _confirm = "";
                break;
            case AccountsView.Password:
                Enter(AccountsView.Username);
                _password = "";
                break;
            case AccountsView.ChangeConfirm:
                Enter(AccountsView.ChangePassword);
                _confirm = "";
                break;
            default:
                ToList();
                break;
        }

        return true;
    }

    private void Enter(AccountsView view)
    {
        View = view;
        FieldError = null;
        _focusId = IsTextStep ? FieldId : NoId;
    }

    private void ToList(string? focus = null)
    {
        Clear();
        View = AccountsView.List;
        FieldError = null;
        Refresh();
        _focusId = focus is not null && Items.Any(i => i.Id == focus) ? focus : Items.Count > 0 ? Items[0].Id : AddId;
    }

    private void Clear()
    {
        _username = "";
        _password = "";
        _confirm = "";
        _target = "";
    }

    private string CurrentValue() => View switch
    {
        AccountsView.Username => _username,
        AccountsView.Password or AccountsView.ChangePassword => _password,
        AccountsView.Confirm or AccountsView.ChangeConfirm => _confirm,
        _ => string.Empty,
    };

    private void SetValue(string value)
    {
        switch (View)
        {
            case AccountsView.Username:
                _username = value;
                break;
            case AccountsView.Password:
            case AccountsView.ChangePassword:
                _password = value;
                break;
            default:
                _confirm = value;
                break;
        }
    }

    private void Select(string id)
    {
        if (View == AccountsView.List)
        {
            SelectInList(id);
            return;
        }

        if (View is AccountsView.Remove or AccountsView.StartOver)
        {
            if (id == YesId)
            {
                Confirmed();
            }
            else
            {
                ToList();
            }

            return;
        }

        if (id == FieldId)
        {
            OpenKeyboard();
            return;
        }

        if (id == NextId)
        {
            Next();
        }
    }

    private void SelectInList(string id)
    {
        if (id == AddId && CanAdd)
        {
            Clear();
            Enter(AccountsView.Username);
        }
        else if (id == StartOverId && Unreadable)
        {
            Enter(AccountsView.StartOver);
        }
        else if (id.StartsWith(ChangePrefix, StringComparison.Ordinal))
        {
            Clear();
            _target = id[ChangePrefix.Length..];
            Enter(AccountsView.ChangePassword);
        }
        else if (id.StartsWith(RemovePrefix, StringComparison.Ordinal))
        {
            _target = id[RemovePrefix.Length..];
            Enter(AccountsView.Remove);
        }
    }

    private void Confirmed()
    {
        if (View == AccountsView.StartOver)
        {
            var ok = _accounts.StartOver();
            ToList();
            SetNotice(ok ? "Done. There are no web accounts now." : "Couldn't set the file aside.", !ok);
            return;
        }

        var removed = _accounts.Remove(_target);
        ToList();
        SetNotice(removed ? "Account removed." : "Couldn't remove that account.", !removed);
    }

    private void SetNotice(string text, bool isError)
    {
        Notice = text;
        NoticeIsError = isError;
    }

    private void Next()
    {
        switch (View)
        {
            case AccountsView.Username:
                if (WebAccounts.CheckUsername(_username) is { } badName)
                {
                    FieldError = badName;
                }
                else if (Names.Any(n => string.Equals(n, _username, StringComparison.OrdinalIgnoreCase)))
                {
                    FieldError = "That username is already used.";
                }
                else
                {
                    Enter(AccountsView.Password);
                }

                break;
            case AccountsView.Password:
            case AccountsView.ChangePassword:
                if (WebAccounts.CheckPassword(_password) is { } badPassword)
                {
                    FieldError = badPassword;
                }
                else
                {
                    _confirm = "";
                    Enter(View == AccountsView.Password ? AccountsView.Confirm : AccountsView.ChangeConfirm);
                }

                break;
            case AccountsView.Confirm:
            case AccountsView.ChangeConfirm:
                if (!string.Equals(_password, _confirm, StringComparison.Ordinal))
                {
                    FieldError = "The two passwords don't match. Type it again.";
                    _confirm = "";
                }
                else
                {
                    Save();
                }

                break;
        }
    }

    private void Save()
    {
        var adding = View == AccountsView.Confirm;
        var result = adding ? _accounts.Create(_username, _password) : _accounts.ChangePassword(_target, _password);
        if (result.Ok)
        {
            ToList();
            SetNotice(adding ? "Account added." : "Password changed.", false);
            return;
        }

        switch (result.Outcome)
        {
            case AccountCreateOutcome.BadUsername or AccountCreateOutcome.Duplicate when adding:
                Enter(AccountsView.Username);
                FieldError = result.Message;
                break;
            case AccountCreateOutcome.BadPassword:
                _password = "";
                _confirm = "";
                Enter(adding ? AccountsView.Password : AccountsView.ChangePassword);
                FieldError = result.Message;
                break;
            default:
                ToList();
                SetNotice(result.Message ?? "That didn't work.", true);
                break;
        }
    }

    // ---- the keyboard -------------------------------------------------------------------------

    private void OpenKeyboard()
    {
        Keyboard = View switch
        {
            AccountsView.Username => new KeyboardModel("Username", _username, numeric: false, secret: false, maxLength: WebAccounts.MaxUsername),
            AccountsView.Password or AccountsView.ChangePassword =>
                new KeyboardModel("Password", _password, numeric: false, secret: true, allowReveal: false, maxLength: WebAccounts.MaxPassword),
            _ => new KeyboardModel("Password again", _confirm, numeric: false, secret: true, allowReveal: false, maxLength: WebAccounts.MaxPassword),
        };
    }

    private void CloseKeyboard(KeyboardModel keyboard, KeyboardOutcome outcome)
    {
        Keyboard = null;
        if (outcome == KeyboardOutcome.Done)
        {
            SetValue(keyboard.Text);
            FieldError = null;
            _focusId = NextId;
        }
    }
}
