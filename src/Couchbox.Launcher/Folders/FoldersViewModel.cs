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

    /// <summary>Find on my network: the file servers found (and still being looked for).</summary>
    Servers,

    /// <summary>Find on my network: the folders one server shares.</summary>
    Shares,

    /// <summary>Find on my network: the folders inside one share, one level at a time.</summary>
    Browse,

    /// <summary>The second question before a saved folder is changed to "Can change files".</summary>
    ChangeAccess,
}

public enum SharesState
{
    Loading,
    Ready,
    Failed,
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
    public const string FindId = "find";
    public const string ManualId = "manual";
    public const string SearchAgainId = "search";

    private readonly IFolderClient _client;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _sharesCts;
    private CancellationTokenSource? _browseCts;

    // Browse: the share, and the folders below it that were opened (Media > Games is "Media" then "Games").
    private string _browseShare = string.Empty;
    private readonly List<string> _browseParts = [];
    private string? _browseCameFrom;

    // True while the User and Password questions are for a folder that turned a guest away (not for the share list).
    private bool _browseSignIn;
    private string? _accessId;
    private FolderItem? _accessFolder;

    // True while the User and Password questions are for looking at a server's folders (not for the folder itself).
    private bool _signIn;

    // True from picking a share on: the type, server, folder and sign-in are known, so those questions are skipped.
    private bool _found;
    private readonly Stack<FoldersView> _history = new();
    private string? _focusId;
    private string? _removeId;
    private FolderItem? _removing;
    private CancellationTokenSource? _testCts;
    private bool _refreshing;

    private readonly Web.FolderChangeNotifier? _changes;
    private bool _refreshAgain;

    public FoldersViewModel(IFolderClient client, Web.FolderChangeNotifier? changes = null)
    {
        _client = client;
        _changes = changes;
        // A folder added or removed from a computer shows up here within a second or two.
        if (_changes is not null)
        {
            _changes.Changed += OnFoldersChangedElsewhere;
        }
    }

    private void OnFoldersChangedElsewhere() => _ = RefreshAsync();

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

    /// <summary>Find on my network: the search is still going.</summary>
    public bool Searching { get; private set; }

    /// <summary>The servers found so far.</summary>
    public DiscoveredServer[] FoundServers { get; private set; } = [];

    /// <summary>How long to wait between asking the helper what it has found.</summary>
    public TimeSpan SearchPollEvery { get; set; } = TimeSpan.FromMilliseconds(500);

    public DiscoveredServer? SelectedServer { get; private set; }

    public SharesState SharesState { get; private set; }

    public string[] ShareNames { get; private set; } = [];

    public SharesState BrowseState { get; private set; }

    /// <summary>The folders inside the current place, sorted.</summary>
    public string[] BrowseDirs { get; private set; } = [];

    /// <summary>The list was longer than it shows.</summary>
    public bool BrowseMore { get; private set; }

    /// <summary>Why the Browse screen has nothing to list (empty, not allowed, timed out ...).</summary>
    public string? BrowseNote { get; private set; }

    /// <summary>Why the server list of folders failed, when it said (for example the user may not look).</summary>
    public string? SharesNote { get; private set; }

    /// <summary>The title of the Browse screen, such as "Media &gt; Games".</summary>
    public string BrowseTitle => SmbBrowse.Title(_browseShare, _browseParts);

    /// <summary>The folder "Use this folder" would fill in, such as "Media/Games".</summary>
    public string BrowseFolder => SmbBrowse.FolderPath(_browseShare, _browseParts);

    public FolderItem? ChangingAccess => _accessFolder;

    /// <summary>True from picking a share until the folder is saved or the flow is left.</summary>
    public bool Found => _found;

    /// <summary>The last background action. Tests await it.</summary>
    public Task Work { get; private set; } = Task.CompletedTask;

    public FolderItem? Removing => _removing;

    public string? FocusId => Items.Any(i => i.Id == _focusId)
        ? _focusId
        : View == FoldersView.Access && Draft.Access == FolderAccess.ReadWrite
            ? "access:rw"
            : Items.FirstOrDefault()?.Id;

    public string TestMessage => TestRunning
        ? "Checking…"
        : TestOutcome is null ? string.Empty : TestOutcome.Message ?? string.Empty;

    public bool TestPassed => TestOutcome?.Ok == true;

    public IReadOnlyList<NetItem> Items => View switch
    {
        FoldersView.List => ListItems(),
        FoldersView.Start when _found =>
        [
            new NetItem("tpl:games", "Add a Games folder"),
            new NetItem("tpl:media", "Add a Media folder"),
            new NetItem("tpl:none", "Just add it"),
        ],
        FoldersView.Servers => ServerItems(),
        FoldersView.Shares => SharesState switch
        {
            SharesState.Ready => ShareNames.Select((n, i) => new NetItem("share:" + i, n)).ToList(),
            SharesState.Failed => [new NetItem("back", "Go back")],
            _ => [],
        },
        FoldersView.Browse => BrowseItems(),
        FoldersView.ChangeAccess =>
        [
            new NetItem("chg:no", "No, keep it read only"),
            new NetItem("chg:yes", "Yes, let apps change files"),
        ],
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
        FolderState.AccessDenied => "No permission",
        _ => "Checking",
    };

    public static string AccessWord(string access) =>
        access == FolderAccess.ReadWrite ? "Can change files" : "Read only";

    /// <summary>The question on the current screen.</summary>
    public string Question => View switch
    {
        FoldersView.Start when _found => "What is this folder for?",
        FoldersView.Browse => BrowseTitle,
        FoldersView.ChangeAccess => "Let apps change files?",
        FoldersView.Servers => "Which server?",
        FoldersView.Shares => SelectedServer is { } s ? $"Folders on {s.Name}" : "Which folder?",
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
        FoldersView.Start when _found => "Pick what is in it, or just add it as it is.",
        FoldersView.Servers when FoundServers.Length > 0 => "Pick your NAS or computer, or enter its address yourself.",
        FoldersView.Shares when SharesState == SharesState.Ready => "Pick the folder you want to add.",
        FoldersView.Browse when BrowseState == SharesState.Ready => "Use this folder, or open one inside it.",
        FoldersView.ChangeAccess => $"Apps could change or delete files in “{_accessFolder?.Name}”. Read only is safer.",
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

    /// <summary>The line that says what is going on while looking for servers or folders, or why there is nothing to show.</summary>
    public string StatusLine => View switch
    {
        FoldersView.Servers when Searching => "Searching your network…",
        FoldersView.Servers when FoundServers.Length == 0 => FolderSentences.NothingFound,
        FoldersView.Shares when SharesState == SharesState.Loading => "Looking at the folders on that server…",
        FoldersView.Shares when SharesState == SharesState.Failed => SharesNote ?? FolderSentences.NoShares,
        FoldersView.Browse when BrowseState == SharesState.Loading => "Looking inside that folder…",
        FoldersView.Browse when BrowseState == SharesState.Failed => BrowseNote ?? SmbBrowse.FailedText,
        FoldersView.Browse when BrowseDirs.Length == 0 => BrowseNote ?? SmbBrowse.EmptyText,
        FoldersView.Browse when BrowseMore => $"Only the first {SmbBrowse.MaxListed} folders are shown.",
        _ => string.Empty,
    };

    /// <summary>True while something is being looked for, so the page can show that it is busy.</summary>
    public bool Looking => (View == FoldersView.Servers && Searching)
        || (View == FoldersView.Shares && SharesState == SharesState.Loading)
        || (View == FoldersView.Browse && BrowseState == SharesState.Loading);

    /// <summary>The smaller text under a button: a server's address.</summary>
    public string? Detail(string id) =>
        id.StartsWith("srv:", StringComparison.Ordinal) ? id["srv:".Length..] : null;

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
            // A change came in while the list was being read: read it once more when this one ends.
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                var folders = await _client.ListAsync(ct);
                Unavailable = folders is null;
                if (folders is not null)
                {
                    Folders = folders;
                }
            }
            while (_refreshAgain && !ct.IsCancellationRequested);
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
        if (_changes is not null)
        {
            _changes.Changed -= OnFoldersChangedElsewhere;
        }

        _testCts?.Cancel();
        CancelSearch();
        CancelShares();
        CancelBrowse();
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
            items.Add(new NetItem("chgaccess:" + f.Id, AccessChangeLabel(f.Access)));
        }

        if (Unavailable && Folders is null)
        {
            items.Add(new NetItem("retry", "Try again"));
        }
        else if (Folders is not null)
        {
            items.Add(new NetItem(AddId, "Add a network folder"));
            items.Add(new NetItem(FindId, "Find on my network"));
        }

        return items;
    }

    /// <summary>The button on a saved folder that flips its access: it says what it would change it to.</summary>
    public static string AccessChangeLabel(string access) =>
        access == FolderAccess.ReadWrite ? "Change to Read only" : "Change to Can change files";

    private List<NetItem> BrowseItems()
    {
        switch (BrowseState)
        {
            case SharesState.Ready:
                var items = new List<NetItem> { new("use", "Use this folder") };
                items.AddRange(BrowseDirs.Select((n, i) => new NetItem("dir:" + i, n)));
                return items;
            case SharesState.Failed:
                return [new NetItem("back", "Go back")];
            default:
                return [];
        }
    }

    private List<NetItem> ServerItems()
    {
        var items = FoundServers.Select(s => new NetItem("srv:" + s.Address, s.Name)).ToList();
        if (!Searching)
        {
            items.Add(new NetItem(SearchAgainId, "Search again"));
        }

        items.Add(new NetItem(ManualId, "Enter address instead"));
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

        if (View == FoldersView.Servers)
        {
            CancelSearch();
        }

        if (View == FoldersView.Shares || (_signIn && View is FoldersView.User or FoldersView.Password))
        {
            CancelShares();
        }

        if (View == FoldersView.Browse && _browseParts.Count > 0)
        {
            // One level up, in the same list, with the folder we came out of highlighted.
            CancelBrowse();
            _browseCameFrom = _browseParts[^1];
            _browseParts.RemoveAt(_browseParts.Count - 1);
            LoadBrowse(Draft.User, Draft.Password);
            return true;
        }

        if (View == FoldersView.Browse || (_browseSignIn && View is FoldersView.User or FoldersView.Password))
        {
            CancelBrowse();
        }

        Message = null;
        if (View is FoldersView.Remove or FoldersView.ChangeAccess || _history.Count == 0)
        {
            LeaveToList();
        }
        else
        {
            Show(_history.Pop());
            if (_browseSignIn && View == FoldersView.Shares)
            {
                // Turned back from a sign-in that only the folder asked for: the share list was a guest's.
                _signIn = false;
                _browseSignIn = false;
                Draft.User = "guest";
                Draft.Password = string.Empty;
            }

            if (View is FoldersView.Servers or FoldersView.Shares or FoldersView.Browse)
            {
                // Back above the sign-in or the shortcut question: what was typed there is dropped.
                _found = false;
                if (View == FoldersView.Servers)
                {
                    _signIn = false;
                    Draft.User = string.Empty;
                    Draft.Password = string.Empty;
                }
            }
        }

        return true;
    }

    private void LeaveToList()
    {
        CancelTest();
        CancelSearch();
        CancelShares();
        CancelBrowse();
        _signIn = false;
        _browseSignIn = false;
        _found = false;
        _history.Clear();
        _removeId = null;
        _removing = null;
        _accessId = null;
        _accessFolder = null;
        Draft.Password = string.Empty;
        Draft = new FolderDraft();
        Template = null;
        Show(FoldersView.List);
    }

    private void StartAdd()
    {
        CancelSearch();
        CancelShares();
        CancelBrowse();
        _signIn = false;
        _browseSignIn = false;
        _found = false;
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

        if (id.StartsWith("chgaccess:", StringComparison.Ordinal))
        {
            ChangeAccessOf(id["chgaccess:".Length..]);
            return;
        }

        if (id.StartsWith("dir:", StringComparison.Ordinal))
        {
            if (int.TryParse(id["dir:".Length..], out var at) && at >= 0 && at < BrowseDirs.Length)
            {
                OpenFolder(BrowseDirs[at]);
            }

            return;
        }

        if (id.StartsWith("srv:", StringComparison.Ordinal))
        {
            PickServer(id["srv:".Length..]);
            return;
        }

        if (id.StartsWith("share:", StringComparison.Ordinal))
        {
            if (int.TryParse(id["share:".Length..], out var index) && index >= 0 && index < ShareNames.Length)
            {
                PickShare(ShareNames[index]);
            }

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
            case FindId:
                StartFind();
                break;
            case SearchAgainId:
                StartSearch();
                break;
            case ManualId:
                // Exactly what "Add a network folder" does.
                StartAdd();
                break;
            case "tpl:games":
                ChooseTemplate(FolderTemplate.Games);
                break;
            case "tpl:media":
                ChooseTemplate(FolderTemplate.Media);
                break;
            case "tpl:none":
                Template = null;
                Draft.UsedFor = null;
                var last = Draft.Folder.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? Draft.Folder;
                Draft.Name = last.Length > FolderValidator.MaxName ? last[..FolderValidator.MaxName] : last;
                Draft.Access = FolderAccess.ReadOnly;
                Go(FoldersView.Name);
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
            case "use":
                UseThisFolder();
                break;
            case "chg:yes":
                ApplyAccess(_accessId, FolderAccess.ReadWrite);
                break;
            case "chg:no":
                GoBack();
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
        // Games usually need to save things next to the game files; media is only looked at. Both can be changed next.
        Draft.Access = template.Key == FolderTemplate.Games.Key ? FolderAccess.ReadWrite : FolderAccess.ReadOnly;
        // The shortcut only fills things in: the type is still asked (unless a share was picked on the network).
        Go(_found ? FoldersView.Name : FoldersView.Type);
    }

    // ---- find on my network -------------------------------------------------------------

    private void StartFind()
    {
        CancelShares();
        CancelBrowse();
        _signIn = false;
        _browseSignIn = false;
        _found = false;
        _history.Clear();
        Draft = new FolderDraft();
        Template = null;
        Message = null;
        SelectedServer = null;
        Go(FoldersView.Servers);
        StartSearch();
    }

    private void StartSearch()
    {
        CancelSearch();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var token = cts.Token;
        FoundServers = [];
        Searching = true;
        _focusId = null;
        Work = Task.Run(async () =>
        {
            try
            {
                var started = await _client.DiscoverAsync(token);
                while (started.Ok && !token.IsCancellationRequested)
                {
                    var result = await _client.DiscoverResultAsync(token);
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    if (!result.Ok)
                    {
                        break;
                    }

                    FoundServers = result.Servers ?? [];
                    Changed?.Invoke();
                    if (result.Done == true)
                    {
                        break;
                    }

                    await Task.Delay(SearchPollEvery, token);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!token.IsCancellationRequested)
            {
                Searching = false;
                Changed?.Invoke();
            }
        });
    }

    private void CancelSearch()
    {
        _searchCts?.Cancel();
        _searchCts = null;
        Searching = false;
    }

    private void CancelShares()
    {
        _sharesCts?.Cancel();
        _sharesCts = null;
    }

    private void PickServer(string address)
    {
        var server = FoundServers.FirstOrDefault(s => s.Address == address);
        if (server is null)
        {
            return;
        }

        CancelSearch();
        SelectedServer = server;
        _signIn = false;
        Draft = new FolderDraft { Type = FolderTypes.Smb, Server = server.Address };
        Go(FoldersView.Shares);
        LoadShares(null, null);
    }

    /// <summary>Ask the helper for the server's folders: as a guest first, then with what was typed.</summary>
    private void LoadShares(string? user, string? password)
    {
        CancelShares();
        var cts = new CancellationTokenSource();
        _sharesCts = cts;
        var token = cts.Token;
        var address = Draft.Server;
        var signedIn = !string.IsNullOrEmpty(user);
        SharesState = SharesState.Loading;
        SharesNote = null;
        ShareNames = [];
        Message = null;
        Work = Task.Run(async () =>
        {
            FolderResult result;
            try
            {
                result = await _client.SharesAsync(address, user, password, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            if (result.Ok && result.Shares is { Length: > 0 } shares)
            {
                if (!signedIn)
                {
                    // Guests may look: the folder is added as the guest user, with no password.
                    Draft.User = "guest";
                    Draft.Password = string.Empty;
                }

                ShareNames = shares;
                SharesState = SharesState.Ready;
                _focusId = null;
            }
            else if (result.Code == FolderCodes.WrongPassword)
            {
                // Ask for the sign-in (again). Back from there goes to the list of servers.
                _signIn = true;
                Draft.Password = string.Empty;
                if (!signedIn)
                {
                    Draft.User = string.Empty;
                }

                Show(FoldersView.User);
                Message = signedIn ? result.Message ?? FolderSentences.SignInFailed : null;
            }
            else
            {
                SharesState = SharesState.Failed;
                SharesNote = result.Code == FolderCodes.AccessDenied ? result.Message ?? FolderSentences.AccessDenied : null;
                _focusId = null;
            }

            Changed?.Invoke();
        });
    }

    /// <summary>A share is picked: look inside it, starting at its top.</summary>
    private void PickShare(string share)
    {
        _signIn = false;
        _browseSignIn = false;
        _browseShare = share;
        _browseParts.Clear();
        _browseCameFrom = null;
        BrowseDirs = [];
        Go(FoldersView.Browse);
        LoadBrowse(Draft.User, Draft.Password);
    }

    private void OpenFolder(string name)
    {
        _browseParts.Add(name);
        _browseCameFrom = null;
        LoadBrowse(Draft.User, Draft.Password);
    }

    /// <summary>"Use this folder": the place on screen (Media/Games) becomes the folder, and the usual questions follow.</summary>
    private void UseThisFolder()
    {
        _signIn = false;
        _found = true;
        Template = null;
        Draft.Type = FolderTypes.Smb;
        Draft.Folder = BrowseFolder;
        Draft.UsedFor = null;
        Draft.Name = string.Empty;
        Draft.Access = FolderAccess.ReadOnly;
        Go(FoldersView.Start);
    }

    private void CancelBrowse()
    {
        _browseCts?.Cancel();
        _browseCts = null;
    }

    /// <summary>Ask the helper for the folders at the current place. A guest that is turned away is asked to sign in.</summary>
    private void LoadBrowse(string? user, string? password)
    {
        CancelBrowse();
        var cts = new CancellationTokenSource();
        _browseCts = cts;
        var token = cts.Token;
        var address = Draft.Server;
        var share = _browseShare;
        var path = string.Join('/', _browseParts);
        var guest = string.IsNullOrEmpty(user) || (user == "guest" && string.IsNullOrEmpty(password));
        BrowseState = SharesState.Loading;
        BrowseDirs = [];
        BrowseMore = false;
        BrowseNote = null;
        _focusId = null;
        Work = Task.Run(async () =>
        {
            FolderResult result;
            try
            {
                result = await _client.BrowseAsync(address, share, path, user, password, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (token.IsCancellationRequested)
            {
                return;
            }

            if (result.Ok)
            {
                BrowseDirs = result.Dirs ?? [];
                BrowseMore = result.More == true;
                BrowseNote = BrowseDirs.Length == 0 ? result.Message ?? SmbBrowse.EmptyText : null;
                BrowseState = SharesState.Ready;
                _browseSignIn = false;
                // Coming back up: the folder we left is the one highlighted.
                var index = _browseCameFrom is null ? -1 : Array.IndexOf(BrowseDirs, _browseCameFrom);
                _focusId = index >= 0 ? "dir:" + index : null;
                _browseCameFrom = null;
            }
            else if (result.Code == FolderCodes.WrongPassword && guest)
            {
                // The share list was open to guests, this folder is not: ask who is looking.
                _signIn = true;
                _browseSignIn = true;
                Draft.User = string.Empty;
                Draft.Password = string.Empty;
                Show(FoldersView.User);
                Message = null;
            }
            else
            {
                BrowseNote = result.Message ?? SmbBrowse.FailedText;
                BrowseState = SharesState.Failed;
                _focusId = null;
            }

            Changed?.Invoke();
        });
    }

    /// <summary>The password of the sign-in is typed: look at the folders again with it.</summary>
    private void SubmitSignIn()
    {
        if (_history.Count > 0 && _history.Peek() == FoldersView.User)
        {
            _history.Pop();
        }

        if (_browseSignIn)
        {
            _signIn = false;
            Show(FoldersView.Browse);
            LoadBrowse(Draft.User, Draft.Password);
            return;
        }

        Show(FoldersView.Shares);
        LoadShares(Draft.User, Draft.Password);
    }

    private void ChooseType(string type)
    {
        if (View == FoldersView.Start)
        {
            Template = null;
            Draft.UsedFor = null;
            Draft.Name = string.Empty;
            Draft.Access = FolderAccess.ReadOnly;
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
                // A folder found on the network already has its server, folder and sign-in.
                Go(_found ? FoldersView.Access : FoldersView.Server);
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
            case FoldersView.Password when _signIn:
                SubmitSignIn();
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
                    _changes?.Notify();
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
                if (result.Ok)
                {
                    _changes?.Notify();
                }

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

    private void ChangeAccessOf(string id)
    {
        var folder = Folders?.FirstOrDefault(f => f.Id == id);
        if (folder is null)
        {
            return;
        }

        _accessId = id;
        _accessFolder = folder;
        Message = null;
        if (folder.Access == FolderAccess.ReadWrite)
        {
            // Towards the safer choice there is nothing to confirm.
            ApplyAccess(id, FolderAccess.ReadOnly);
            return;
        }

        Go(FoldersView.ChangeAccess, remember: false);
    }

    private void ApplyAccess(string? id, string access)
    {
        var name = _accessFolder?.Name ?? "The folder";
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
                var result = await _client.SetAccessAsync(id, access);
                if (result.Ok)
                {
                    _changes?.Notify();
                }

                LeaveToList();
                Say(
                    result.Ok
                        ? access == FolderAccess.ReadWrite ? $"{name} can now change files." : $"{name} is now read only."
                        : result.Message ?? "Couldn't change that folder.",
                    !result.Ok);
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
