using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Couchbox.Launcher.Folders;

/// <summary>What the Network folders page talks to: the root helper over its socket, or an in-process fake.</summary>
public interface IFolderClient
{
    /// <summary>The saved folders with their last known state. Null when the helper can't be reached.</summary>
    Task<FolderItem[]?> ListAsync(CancellationToken ct = default);

    /// <summary>Test a saved folder.</summary>
    Task<FolderResult> TestSavedAsync(string id, CancellationToken ct = default);

    /// <summary>Test a folder that is not saved yet. The password goes to the helper and nowhere else.</summary>
    Task<FolderResult> TestAsync(FolderDraft draft, CancellationToken ct = default);

    Task<FolderResult> AddAsync(FolderDraft draft, CancellationToken ct = default);

    Task<FolderResult> RemoveAsync(string id, CancellationToken ct = default);

    /// <summary>Start a search of the local network for file servers. Returns at once.</summary>
    Task<FolderResult> DiscoverAsync(CancellationToken ct = default);

    /// <summary>The servers found so far (<see cref="FolderResult.Servers"/>) and whether the search is finished (<see cref="FolderResult.Done"/>).</summary>
    Task<FolderResult> DiscoverResultAsync(CancellationToken ct = default);

    /// <summary>The folders a server shares. No user means a guest. The password goes to the helper and nowhere else.</summary>
    Task<FolderResult> SharesAsync(string server, string? user, string? password, CancellationToken ct = default);

    /// <summary>
    /// The folders inside a share, at path below it ("" for the top): <see cref="FolderResult.Dirs"/>, and
    /// <see cref="FolderResult.More"/> when the list was cut. A failure says why in <see cref="FolderResult.Message"/>.
    /// </summary>
    Task<FolderResult> BrowseAsync(string server, string share, string path, string? user, string? password, CancellationToken ct = default);

    /// <summary>Make a saved folder read only or able to change files. Its saved sign-in is kept.</summary>
    Task<FolderResult> SetAccessAsync(string id, string access, CancellationToken ct = default);

    /// <summary>Ask the helper to look at every folder again now. Best effort; answers at once. Stand-ins have nothing to look at.</summary>
    Task<FolderResult> RefreshAsync(CancellationToken ct = default) => Task.FromResult(FolderResult.Success());
}

/// <summary>The answers to the add questions. The password is held in memory only until it is sent.</summary>
public sealed class FolderDraft
{
    public string Type { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Server { get; set; } = string.Empty;

    public string Folder { get; set; } = string.Empty;

    public string User { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string Access { get; set; } = FolderAccess.ReadOnly;

    public string? UsedFor { get; set; }

    public string? Version { get; set; }

    public FolderRequest ToRequest(string op) =>
        new(
            op,
            Name: Name,
            Type: Type,
            Server: Server,
            Folder: Folder,
            Access: Access,
            UsedFor: UsedFor,
            User: Type == FolderTypes.Smb ? User : null,
            Password: Type == FolderTypes.Smb ? Password : null,
            Version: Version);

    // Never let a draft print its password.
    public override string ToString() => "FolderDraft";
}

public sealed class SocketFolderClient : IFolderClient
{
    public const string Unavailable = "Network folders aren't available right now.";

    private readonly string _socketPath;

    public SocketFolderClient(FolderPaths? paths = null) => _socketPath = (paths ?? FolderPaths.Default).SocketPath;

    public async Task<FolderItem[]?> ListAsync(CancellationToken ct = default) =>
        (await CallAsync(new FolderRequest("list"), TimeSpan.FromSeconds(8), ct))?.Items;

    public Task<FolderResult> TestSavedAsync(string id, CancellationToken ct = default) =>
        ResultAsync(new FolderRequest("test", Id: id), TimeSpan.FromSeconds(25), ct);

    public Task<FolderResult> TestAsync(FolderDraft draft, CancellationToken ct = default) =>
        ResultAsync(draft.ToRequest("test"), TimeSpan.FromSeconds(25), ct);

    public Task<FolderResult> AddAsync(FolderDraft draft, CancellationToken ct = default) =>
        ResultAsync(draft.ToRequest("add"), TimeSpan.FromSeconds(30), ct);

    public Task<FolderResult> RemoveAsync(string id, CancellationToken ct = default) =>
        ResultAsync(new FolderRequest("remove", Id: id), TimeSpan.FromSeconds(60), ct);

    public Task<FolderResult> DiscoverAsync(CancellationToken ct = default) =>
        ResultAsync(new FolderRequest("discover"), TimeSpan.FromSeconds(8), ct);

    public Task<FolderResult> DiscoverResultAsync(CancellationToken ct = default) =>
        ResultAsync(new FolderRequest("discoverResult"), TimeSpan.FromSeconds(8), ct);

    public Task<FolderResult> SharesAsync(string server, string? user, string? password, CancellationToken ct = default) =>
        ResultAsync(new FolderRequest("shares", Server: server, User: user, Password: password), TimeSpan.FromSeconds(25), ct);

    public Task<FolderResult> BrowseAsync(string server, string share, string path, string? user, string? password, CancellationToken ct = default) =>
        ResultAsync(new FolderRequest("browse", Server: server, User: user, Password: password, Share: share, Path: path), TimeSpan.FromSeconds(25), ct);

    public Task<FolderResult> SetAccessAsync(string id, string access, CancellationToken ct = default) =>
        ResultAsync(new FolderRequest("setAccess", Id: id, Access: access), TimeSpan.FromSeconds(60), ct);

    /// <summary>Ask the helper to look at every folder again now. It answers at once; a few seconds is all this waits.</summary>
    public Task<FolderResult> RefreshAsync(CancellationToken ct = default) =>
        ResultAsync(new FolderRequest("refresh"), TimeSpan.FromSeconds(5), ct);

    private async Task<FolderResult> ResultAsync(FolderRequest request, TimeSpan timeout, CancellationToken ct) =>
        await CallAsync(request, timeout, ct) ?? FolderResult.Fail(FolderCodes.Failed, Unavailable);

    private async Task<FolderResult?> CallAsync(FolderRequest request, TimeSpan timeout, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(_socketPath), cts.Token);
            using var stream = new NetworkStream(socket, ownsSocket: false);
            var line = JsonSerializer.Serialize(request, FolderJson.Options) + "\n";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(line), cts.Token);

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var response = await reader.ReadLineAsync(cts.Token);
            return string.IsNullOrWhiteSpace(response)
                ? null
                : JsonSerializer.Deserialize<FolderResult>(response, FolderJson.Options);
        }
        catch (Exception e) when (e is IOException or SocketException or JsonException or OperationCanceledException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>
/// An in-process stand-in for the helper, for screenshots and tests without hardware
/// (COUCHBOX_FOLDERS_MOCK=1). Tests set <see cref="TestResult"/> to script what the next test says.
/// </summary>
public sealed class MockFolderClient : IFolderClient
{
    private readonly List<FolderItem> _items = [];
    private readonly object _gate = new();

    public MockFolderClient(params FolderItem[] items) => _items.AddRange(items);

    /// <summary>What every test answers. Default: connected, 14 folders.</summary>
    public FolderResult TestResult { get; set; } =
        new(true, FolderCodes.Ok, FolderSentences.Connected(14), 14, null, "3.1.1");

    /// <summary>How long a test pretends to take.</summary>
    public Func<CancellationToken, Task>? TestDelay { get; set; }

    public bool Unreachable { get; set; }

    public List<FolderDraft> Added { get; } = [];

    public List<FolderDraft> Tested { get; } = [];

    public List<string> TestedSaved { get; } = [];

    public List<string> Removed { get; } = [];

    public Task<FolderItem[]?> ListAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult<FolderItem[]?>(Unreachable ? null : _items.ToArray());
        }
    }

    public async Task<FolderResult> TestSavedAsync(string id, CancellationToken ct = default)
    {
        TestedSaved.Add(id);
        if (TestDelay is { } d)
        {
            await d(ct);
        }

        return TestResult;
    }

    public async Task<FolderResult> TestAsync(FolderDraft draft, CancellationToken ct = default)
    {
        Tested.Add(Copy(draft));
        if (TestDelay is { } d)
        {
            await d(ct);
        }

        return TestResult;
    }

    public Task<FolderResult> AddAsync(FolderDraft draft, CancellationToken ct = default)
    {
        Added.Add(Copy(draft));
        lock (_gate)
        {
            var id = FolderValidator.Slug(draft.Name, _items.Select(i => i.Id).ToList());
            _items.Add(new FolderItem(id, draft.Name.Trim(), draft.Type, draft.Access, draft.UsedFor, FolderState.Checking, null, draft.Type == FolderTypes.Smb));
            return Task.FromResult(new FolderResult(true, FolderCodes.Ok, Id: id));
        }
    }

    public Task<FolderResult> RemoveAsync(string id, CancellationToken ct = default)
    {
        Removed.Add(id);
        lock (_gate)
        {
            _items.RemoveAll(i => i.Id == id);
        }

        return Task.FromResult(FolderResult.Success());
    }

    /// <summary>What a search finds. Tests and the dev mode set it.</summary>
    public DiscoveredServer[] Servers { get; set; } = [];

    /// <summary>How many "results so far" answers a search takes before it says it is done.</summary>
    public int DiscoverPolls { get; set; } = 1;

    public int DiscoverStarts { get; private set; }

    private int _polls;

    /// <summary>Per server address: what it shares, and the sign-in it wants (null user = guests may look).</summary>
    public Dictionary<string, MockShares> Shares { get; } = [];

    /// <summary>Every share request: server, user, password.</summary>
    public List<(string Server, string? User, string? Password)> ShareCalls { get; } = [];

    public sealed record MockShares(string[] Names, string? User = null, string? Password = null, bool DeniedForUser = false);

    public Task<FolderResult> DiscoverAsync(CancellationToken ct = default)
    {
        DiscoverStarts++;
        _polls = 0;
        return Task.FromResult(FolderResult.Success());
    }

    public Task<FolderResult> DiscoverResultAsync(CancellationToken ct = default)
    {
        _polls++;
        return Task.FromResult(new FolderResult(true, FolderCodes.Ok, Servers: Servers, Done: _polls >= DiscoverPolls));
    }

    public Task<FolderResult> SharesAsync(string server, string? user, string? password, CancellationToken ct = default)
    {
        ShareCalls.Add((server, user, password));
        if (!Shares.TryGetValue(server, out var entry))
        {
            return Task.FromResult(FolderResult.Fail(FolderCodes.NotFound, FolderSentences.NoShares));
        }

        if (entry.User is not null && (user != entry.User || password != entry.Password))
        {
            return Task.FromResult(FolderResult.Fail(
                FolderCodes.WrongPassword,
                string.IsNullOrEmpty(user) ? "This server needs a user name and password." : FolderSentences.SignInFailed));
        }

        if (entry.DeniedForUser && !string.IsNullOrEmpty(user))
        {
            return Task.FromResult(FolderResult.Fail(FolderCodes.AccessDenied, FolderSentences.AccessDenied));
        }

        return Task.FromResult(entry.Names.Length == 0
            ? FolderResult.Fail(FolderCodes.Failed, FolderSentences.NoShares)
            : new FolderResult(true, FolderCodes.Ok, Shares: entry.Names));
    }

    /// <summary>
    /// Per "server/share" or "server/share/path": the folders inside it. A key that is missing is a folder that is not there.
    /// Sign-ins are checked against <see cref="Shares"/>.
    /// </summary>
    public Dictionary<string, string[]> Dirs { get; } = [];

    /// <summary>Per the same keys: the answer to give instead of a list (not allowed, timed out ...).</summary>
    public Dictionary<string, FolderResult> BrowseFailures { get; } = [];

    /// <summary>When set, a browse waits for it (a server that is slow to answer).</summary>
    public Task? BrowseGate { get; set; }

    /// <summary>Every browse request: server, share, path, user, password.</summary>
    public List<(string Server, string Share, string Path, string? User, string? Password)> BrowseCalls { get; } = [];

    public bool BrowseMore { get; set; }

    public List<(string Id, string Access)> AccessChanges { get; } = [];

    public async Task<FolderResult> BrowseAsync(string server, string share, string path, string? user, string? password, CancellationToken ct = default)
    {
        BrowseCalls.Add((server, share, path, user, password));
        if (BrowseGate is { } gate)
        {
            await gate.WaitAsync(ct);
        }

        var key = path.Length == 0 ? $"{server}/{share}" : $"{server}/{share}/{path}";
        if (Shares.TryGetValue(server, out var entry) && entry.User is not null && (user != entry.User || password != entry.Password))
        {
            return FolderResult.Fail(FolderCodes.WrongPassword, SmbBrowse.NotAllowedText);
        }

        if (BrowseFailures.TryGetValue(key, out var failure))
        {
            return failure;
        }

        if (!Dirs.TryGetValue(key, out var names) && !(path.Length == 0 && Shares.TryGetValue(server, out var known) && known.Names.Contains(share)))
        {
            return FolderResult.Fail(FolderCodes.NoFolder, SmbBrowse.NotFoundText);
        }

        names ??= [];
        return new FolderResult(true, FolderCodes.Ok, names.Length == 0 ? SmbBrowse.EmptyText : null, Dirs: names, More: BrowseMore);
    }

    public Task<FolderResult> SetAccessAsync(string id, string access, CancellationToken ct = default)
    {
        AccessChanges.Add((id, access));
        lock (_gate)
        {
            var i = _items.FindIndex(x => x.Id == id);
            if (i < 0)
            {
                return Task.FromResult(FolderResult.Fail(FolderCodes.Invalid, "That folder isn't in the list."));
            }

            _items[i] = _items[i] with { Access = access };
        }

        return Task.FromResult(FolderResult.Success());
    }

    /// <summary>Change how a saved folder looks, as the 30-second check would.</summary>
    public void SetState(string id, FolderState state)
    {
        lock (_gate)
        {
            var i = _items.FindIndex(x => x.Id == id);
            if (i >= 0)
            {
                _items[i] = _items[i] with { State = state };
            }
        }
    }

    private static FolderDraft Copy(FolderDraft d) => new()
    {
        Type = d.Type,
        Name = d.Name,
        Server = d.Server,
        Folder = d.Folder,
        User = d.User,
        Password = d.Password,
        Access = d.Access,
        UsedFor = d.UsedFor,
        Version = d.Version,
    };
}
