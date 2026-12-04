using Couchbox.Launcher.Focus;
using Couchbox.Launcher.Network;

namespace Couchbox.Launcher.Folders;

public enum FoldersView
{
    /// <summary>One card per folder, and Add a network folder.</summary>
    List,

    /// <summary>The first question: two starting-point shortcuts above the plain type choice.</summary>
    Start,

    /// <summary>The type question again, after a shortcut.</summary>
    Type,

    Name,
    Server,
    Folder,
    User,
    Password,
    Access,

    /// <summary>The second question before "Can change files".</summary>
    AccessConfirm,

    Test,
    Remove,
}

/// <summary>An optional starting point: it only fills in the name, the hint, the "used for" label and Read only.</summary>
public sealed record FolderTemplate(string Key, string Name, string Hint, string UsedFor)
{
    public static readonly FolderTemplate Games =
        new("games", "Games", "Choose the folder with your game files.", "ROMs");

    public static readonly FolderTemplate Media =
        new("media", "Media", "Choose the folder with your movies, shows or music.", "Movies, shows and music");
}

/// <summary>
/// Everything the Network folders page does, without any markup, so it can be tested with arrows and
/// Enter. Back goes to the previous question, and from the first one to the list; the keyboard closes first.
/// </summary>
public sealed class FoldersViewModel : INavPage
{
    public const string FieldId = "field";
    public const string NextId = "next";
    public const string AddId = "add";

    private readonly IFolderClient _client;
    private readonly Stack<FoldersView> _history = new();
    private string? _focusId;
    private string? _removeId;
    private FolderItem? _removing;
    private CancellationTokenSource? _testCts;
    private bool _refreshing;

    public FoldersViewModel(IFolderClient client) => _client = client;

    public event Action? Changed;

    public FolderItem[]? Folders { get; private set; }

    public bool Unavailable { get; private set; }

    public FoldersView View { get; private set; } = FoldersView.List;

    public FolderDraft Draft { get; private set; } = new();

    public FolderTemplate? Template { get; private set; }

    public string? Message { get; private set; }

    public bool MessageIsError { get; private set; }

    public bool Busy { get; private set; }

    public KeyboardModel? Keyboard { get; private set; }

    /// <summary>A sentence under the field of the current question, when what was typed can't be used.</summary>
    public string? FieldError { get; private set; }

    /// <summary>The Test screen: still checking.</summary>
    public bool TestRunning { get; private set; }

    /// <summary>The Test screen: how it ended. Null while it runs.</summary>
    public FolderResult? TestOutcome { get; private set; }

    /// <summary>The last background action. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public FolderItem? Removing => _removing;

    public string? FocusId => Items.Any(i => i.Id == _focusId) ? _focusId : Items.FirstOrDefault()?.Id;

    public string TestMessage => TestRunning
        ? "Checking…"
        : TestOutcome is null ? string.Empty : TestOutcome.Message ?? string.Empty;

    public bool TestPassed => TestOutcome?.Ok == true;

    public IReadOnlyList<NetItem> Items => View switch
    {
        FoldersView.List => ListItems(),
        FoldersView.Start =>
        [
            new NetItem("tpl:games", "Add a Games folder"),
            new NetItem("tpl:media", "Add a Media folder"),
            new NetItem("type:smb", TypeLabel(FolderTypes.Smb)),
            new NetItem("type:nfs", TypeLabel(FolderTypes.Nfs)),
        ],
        FoldersView.Type =>
        [
            new NetItem("type:smb", TypeLabel(FolderTypes.Smb)),
            new NetItem("type:nfs", TypeLabel(FolderTypes.Nfs)),
        ],
        FoldersView.Name or FoldersView.Server or FoldersView.Folder or FoldersView.User or FoldersView.Password =>
        [
            new NetItem(FieldId, "Type it"),
            new NetItem(NextId, "Next"),
        ],
        FoldersView.Access =>
        [
            new NetItem("access:ro", "Read only"),
            new NetItem("access:rw", "Can change files"),
        ],
        FoldersView.AccessConfirm =>
        [
            new NetItem("rw:no", "No, keep it read only"),
            new NetItem("rw:yes", "Yes, let apps change files"),
        ],
        FoldersView.Test => TestItems(),
        FoldersView.Remove =>
        [
            new NetItem("confirm:keep", "Keep it"),
            new NetItem("confirm:remove", "Remove"),
        ],
        _ => [],
    };

    // The two choices are the only places the protocol names appear.
    public static string TypeLabel(string type) =>
        type == FolderTypes.Smb ? "Windows or NAS folder (SMB)" : "Linux NAS folder (NFS)";

    public static string StateWord(FolderState state) => state switch
    {
        FolderState.Online => "Online",
        FolderState.Offline => "Offline",
        FolderState.WrongPassword => "Wrong password",
        _ => "Checking",
    };

    public static string AccessWord(string access) =>
        access == FolderAccess.ReadWrite ? "Can change files" : "Read only";

    /// <summary>The question on the current screen.</summary>
    public string Question => View switch
    {
        FoldersView.Start => "What kind of folder do you want to add?",
        FoldersView.Type => "What kind of folder is it?",
        FoldersView.Name => "What should it be called?",
        FoldersView.Server => "Which server is it on?",
        FoldersView.Folder => "Which folder on the server?",
        FoldersView.User => "What is the user name?",
        FoldersView.Password => "What is the password?",
        FoldersView.Access => "What may apps do here?",
        FoldersView.AccessConfirm => "Let apps change files?",
        FoldersView.Test => "Trying it out",
        FoldersView.Remove => "Remove anyway?",
        _ => string.Empty,
    };

    /// <summary>A line of help under the question.</summary>
    public string Help => View switch
    {
        FoldersView.Start => "Pick a starting point, or just choose the kind of folder.",
        FoldersView.Name => "A name you will recognise, such as UNAS Movies.",
        FoldersView.Server => "The name or address of your NAS or computer, such as 192.168.1.20.",
        FoldersView.Folder when Draft.Type == FolderTypes.Nfs =>
            "The folder path the server offers, written like /var/nfs/shared/Movies.",
        FoldersView.Folder => "The name of the folder on the server, such as Movies.",
        FoldersView.User => "The user name you use to sign in to the server.",
        FoldersView.Password => "The password is never shown. It stays on this box.",
        FoldersView.Access => "Read only is safest. Apps can look at your files but not change them.",
        FoldersView.AccessConfirm => "Apps could change or delete files in this folder. Read only is safer.",
        _ => string.Empty,
    };

    /// <summary>What was typed on the current screen. A password is only ever dots.</summary>
    public string FieldText => View switch
    {
        FoldersView.Name => Draft.Name,
        FoldersView.Server => Draft.Server,
        FoldersView.Folder => Draft.Folder,
        FoldersView.User => Draft.User,
        FoldersView.Password => new string('•', Draft.Password.Length),
        _ => string.Empty,
    };

    // ---- loading ------------------------------------------------------------------------

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (_refreshing)
        {
            return;
        }

        _refreshing = true;
        try
        {
            var folders = await _client.ListAsync(ct);
            Unavailable = folders is null;
            if (folders is not null)
            {
                Folders = folders;
            }
        }
        finally
        {
            _refreshing = false;
        }

        Changed?.Invoke();
    }

    // ---- input --------------------------------------------------------------------------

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

        if (Busy && !(View == FoldersView.Test && command == NavCommand.Back))
        {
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
                Select(FocusId);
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
        if (!IsTextStep(View) || Busy || FocusId != FieldId || (key.Length != 1 && key != "Backspace"))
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
        if (Keyboard is not null || Busy)
        {
            return;
        }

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

    /// <summary>Called when the page goes away: nothing typed is kept.</summary>
    public void Forget()
    {
        _testCts?.Cancel();
        Draft.Password = string.Empty;
        Keyboard = null;
    }

    // ---- moving about -------------------------------------------------------------------

    private List<NetItem> ListItems()
    {
        var items = new List<NetItem>();
        foreach (var f in Folders ?? [])
        {
            items.Add(new NetItem("test:" + f.Id, "Test connection"));
            items.Add(new NetItem("remove:" + f.Id, "Remove"));
        }

        if (Unavailable && Folders is null)
        {
            items.Add(new NetItem("retry", "Try again"));
        }
        else if (Folders is not null)
        {
            items.Add(new NetItem(AddId, "Add a network folder"));
        }

        return items;
    }

    private List<NetItem> TestItems()
    {
        if (TestRunning || TestOutcome is null)
        {
            return [];
        }

        return TestOutcome.Ok
            ? [new NetItem("save", "Save"), new NetItem("back", "Go back")]
            : [new NetItem("saveanyway", "Save it anyway, I'll check later"), new NetItem("back", "Go back")];
    }

    private static bool IsTextStep(FoldersView view) =>
        view is FoldersView.Name or FoldersView.Server or FoldersView.Folder or FoldersView.User or FoldersView.Password;

    private void Move(int delta)
    {
        var items = Items;
        if (items.Count == 0)
        {
            return;
        }

        var current = items.ToList().FindIndex(i => i.Id == FocusId);
        _focusId = items[Math.Clamp(current + delta, 0, items.Count - 1)].Id;
    }

    private void Show(FoldersView view)
    {
        View = view;
        _focusId = null;
        FieldError = null;
    }

    private void Go(FoldersView view, bool remember = true)
    {
        if (remember)
        {
            _history.Push(View);
        }

        Show(view);
    }

    /// <summary>Back: the keyboard closes first (handled before), then one question back, then the list. False on the list.</summary>
    private bool GoBack()
    {
        if (View == FoldersView.List)
        {
            return false;
        }

        if (View == FoldersView.Test)
        {
            CancelTest();
        }

        Message = null;
        if (View == FoldersView.Remove || _history.Count == 0)
        {
            LeaveToList();
        }
        else
        {
            Show(_history.Pop());
        }

        return true;
    }

    private void LeaveToList()
    {
        CancelTest();
        _history.Clear();
        _removeId = null;
        _removing = null;
        Draft.Password = string.Empty;
        Draft = new FolderDraft();
        Template = null;
        Show(FoldersView.List);
    }

    private void StartAdd()
    {
        _history.Clear();
        Draft = new FolderDraft();
        Template = null;
        Message = null;
        Show(FoldersView.Start);
    }

    // ---- actions ------------------------------------------------------------------------

    private void Select(string? id)
    {
        if (id is null)
        {
            return;
        }

        if (id.StartsWith("test:", StringComparison.Ordinal))
        {
            TestSaved(id["test:".Length..]);
            return;
        }

        if (id.StartsWith("remove:", StringComparison.Ordinal))
        {
            _removeId = id["remove:".Length..];
            _removing = Folders?.FirstOrDefault(f => f.Id == _removeId);
            Message = null;
            Go(FoldersView.Remove, remember: false);
            return;
        }

        switch (id)
        {
            case "retry":
                Start(() => RefreshAsync());
                break;
            case AddId:
                StartAdd();
                break;
            case "tpl:games":
                ChooseTemplate(FolderTemplate.Games);
                break;
            case "tpl:media":
                ChooseTemplate(FolderTemplate.Media);
                break;
            case "type:smb":
            case "type:nfs":
                ChooseType(id["type:".Length..]);
                break;
            case FieldId:
                OpenKeyboard();
                break;
            case NextId:
                Next();
                break;
            case "access:ro":
                Draft.Access = FolderAccess.ReadOnly;
                Go(FoldersView.Test);
                StartTest();
                break;
            case "access:rw":
                Go(FoldersView.AccessConfirm);
                break;
            case "rw:no":
                Draft.Access = FolderAccess.ReadOnly;
                GoBack();
                break;
            case "rw:yes":
                Draft.Access = FolderAccess.ReadWrite;
                // The confirmation is not a place to come back to: Back from Test returns to Access.
                Go(FoldersView.Test, remember: false);
                StartTest();
                break;
            case "save":
            case "saveanyway":
                Save(id == "saveanyway");
                break;
            case "back":
                GoBack();
                break;
            case "confirm:remove":
                RemoveNow();
                break;
            case "confirm:keep":
                GoBack();
                break;
        }
    }

    private void ChooseTemplate(FolderTemplate template)
    {
        Template = template;
        Draft.Name = template.Name;
        Draft.UsedFor = template.UsedFor;
        Draft.Access = FolderAccess.ReadOnly;
        // The shortcut only fills things in: the type is still asked.
        Go(FoldersView.Type);
    }

    private void ChooseType(string type)
    {
        if (View == FoldersView.Start)
        {
            Template = null;
            Draft.UsedFor = null;
            Draft.Name = string.Empty;
        }

        Draft.Type = type;
        Go(FoldersView.Name);
    }

    private void Next()
    {
        var error = View switch
        {
            FoldersView.Name => FolderValidator.CheckName(Draft.Name),
            FoldersView.Server => FolderValidator.CheckServer(Draft.Server),
            FoldersView.Folder => FolderValidator.CheckFolder(Draft.Type, Draft.Folder),
            FoldersView.User => FolderValidator.CheckUser(Draft.User),
            FoldersView.Password => FolderValidator.CheckPassword(Draft.Password),
            _ => null,
        };
        if (error is not null)
        {
            FieldError = error;
            return;
        }

        switch (View)
        {
            case FoldersView.Name:
                Go(FoldersView.Server);
                break;
            case FoldersView.Server:
                Go(FoldersView.Folder);
                break;
            case FoldersView.Folder:
                Go(Draft.Type == FolderTypes.Smb ? FoldersView.User : FoldersView.Access);
                break;
            case FoldersView.User:
                Go(FoldersView.Password);
                break;
            case FoldersView.Password:
                Go(FoldersView.Access);
                break;
        }
    }

    private void OpenKeyboard()
    {
        Keyboard = View switch
        {
            FoldersView.Name => new KeyboardModel("Name for this folder", Draft.Name, numeric: false, secret: false, maxLength: FolderValidator.MaxName),
            FoldersView.Server => new KeyboardModel("Server name or address", Draft.Server, numeric: false, secret: false, maxLength: 120),
            FoldersView.Folder => new KeyboardModel("Folder on the server", Draft.Folder, numeric: false, secret: false, maxLength: FolderValidator.MaxFolder),
            FoldersView.User => new KeyboardModel("User name", Draft.User, numeric: false, secret: false, maxLength: FolderValidator.MaxUser),
            // A password has no Show key: it is dots here, and dots everywhere else.
            FoldersView.Password => new KeyboardModel("Password", Draft.Password, numeric: false, secret: true, allowReveal: false, maxLength: FolderValidator.MaxPassword),
            _ => null,
        };
    }

    private void CloseKeyboard(KeyboardModel keyboard, KeyboardOutcome outcome)
    {
        Keyboard = null;
        if (outcome != KeyboardOutcome.Done)
        {
            return;
        }

        var text = keyboard.Text;
        switch (View)
        {
            case FoldersView.Name:
                Draft.Name = text.Trim();
                break;
            case FoldersView.Server:
                Draft.Server = text.Trim();
                break;
            case FoldersView.Folder:
                Draft.Folder = text.Trim();
                break;
            case FoldersView.User:
                Draft.User = text.Trim();
                break;
            case FoldersView.Password:
                Draft.Password = text;
                break;
        }

        FieldError = null;
        _focusId = NextId;
    }

    // ---- the test, save and remove ------------------------------------------------------

    private void Start(Func<Task> work) => Work = work();

    private void StartTest()
    {
        CancelTest();
        _testCts = new CancellationTokenSource();
        var token = _testCts.Token;
        TestRunning = true;
        TestOutcome = null;
        Work = Task.Run(async () =>
        {
            FolderResult result;
            try
            {
                result = await _client.TestAsync(Draft, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            TestOutcome = result;
            if (result.Ok)
            {
                Draft.Version = result.Version;
            }

            TestRunning = false;
            _focusId = null;
            Changed?.Invoke();
        });
    }

    private void CancelTest()
    {
        _testCts?.Cancel();
        _testCts = null;
        TestRunning = false;
        TestOutcome = null;
    }

    private void TestSaved(string id)
    {
        var name = Folders?.FirstOrDefault(f => f.Id == id)?.Name ?? "Folder";
        Start(async () =>
        {
            Busy = true;
            Say("Checking…", false);
            Changed?.Invoke();
            try
            {
                var result = await _client.TestSavedAsync(id);
                Say($"{name}: {result.Message ?? FolderSentences.NotFound}", !result.Ok);
            }
            finally
            {
                Busy = false;
            }

            await RefreshAsync();
        });
    }

    private void Save(bool anyway)
    {
        Start(async () =>
        {
            Busy = true;
            Changed?.Invoke();
            try
            {
                var result = await _client.AddAsync(Draft);
                if (result.Ok)
                {
                    var name = Draft.Name;
                    LeaveToList();
                    Say(anyway ? $"Saved {name}. It shows Offline until it works." : $"Added {name}.", false);
                }
                else
                {
                    Say(result.Message ?? "Couldn't save that folder.", true);
                }
            }
            finally
            {
                Busy = false;
            }

            await RefreshAsync();
        });
    }

    private void RemoveNow()
    {
        var id = _removeId;
        var name = _removing?.Name ?? "The folder";
        if (id is null)
        {
            return;
        }

        Start(async () =>
        {
            Busy = true;
            Changed?.Invoke();
            try
            {
                var result = await _client.RemoveAsync(id);
                LeaveToList();
                Say(result.Ok ? $"Removed {name}." : result.Message ?? "Couldn't remove that folder.", !result.Ok);
            }
            finally
            {
                Busy = false;
            }

            await RefreshAsync();
        });
    }

    private void Say(string message, bool error)
    {
        Message = message;
        MessageIsError = error;
        Changed?.Invoke();
    }
}
