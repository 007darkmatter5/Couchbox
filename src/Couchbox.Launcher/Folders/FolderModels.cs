using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Folders;

public static class FolderTypes
{
    public const string Smb = "smb";
    public const string Nfs = "nfs";

    public static bool Valid(string? type) => type is Smb or Nfs;
}

public static class FolderAccess
{
    public const string ReadOnly = "readonly";
    public const string ReadWrite = "readwrite";

    public static bool Valid(string? access) => access is ReadOnly or ReadWrite;
}

public enum FolderState
{
    Online,
    Offline,
    Checking,
    WrongPassword,

    /// <summary>Added last on purpose (saved states are read by name, but keep the numbers stable too).</summary>
    AccessDenied,
}

/// <summary>
/// One saved folder, as it is written to mounts.json. Nothing secret lives here: the user name and
/// password are in creds/&lt;id&gt;.cred, which only root can read.
/// </summary>
public sealed record FolderEntry(
    string Id,
    string Name,
    string Type,
    string Server,
    string Folder,
    string Access,
    string? UsedFor,
    DateTimeOffset CreatedAt,
    string? Version = null);

/// <summary>What the Settings page sees of a folder. No server name, no sign-in, never a secret.</summary>
public sealed record FolderItem(
    string Id,
    string Name,
    string Type,
    string Access,
    string? UsedFor,
    FolderState State,
    DateTimeOffset? CheckedAt,
    bool HasSignIn);

public static class FolderCodes
{
    public const string Ok = "ok";
    public const string NotFound = "not-found";
    public const string WrongPassword = "wrong-password";
    public const string AccessDenied = "access-denied";
    public const string NoFolder = "no-folder";
    public const string Timeout = "timeout";
    public const string TooNew = "too-new";
    public const string Invalid = "invalid";
    public const string Failed = "failed";
}

/// <summary>
/// One request line to the root helper. The password is only ever read for "test", "add" and "shares".
/// The ops "discover" (start a search) and "discoverResult" (what it has found so far, and whether it is done)
/// need no fields; "shares" uses Server, and User and Password when the server wants a sign-in. "browse" lists the
/// folders inside one share: Server, Share and Path (below the share, "" for its top), with the same User and Password.
/// "setAccess" uses Id and Access. "refresh" asks for a new look at every folder and answers at once.
/// </summary>
public sealed record FolderRequest(
    string Op,
    string? Id = null,
    string? Name = null,
    string? Type = null,
    string? Server = null,
    string? Folder = null,
    string? Access = null,
    string? UsedFor = null,
    string? User = null,
    string? Password = null,
    string? Version = null,
    string? Share = null,
    string? Path = null)
{
    // What an exception or a log line would print: the operation only, never the secrets.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append("Op = ").Append(Op);
        return true;
    }
}

public sealed record FolderResult(
    bool Ok,
    string? Code = null,
    string? Message = null,
    int? Folders = null,
    string? Id = null,
    string? Version = null,
    FolderItem[]? Items = null,
    Dictionary<string, string>? Errors = null,
    DiscoveredServer[]? Servers = null,
    string[]? Shares = null,
    bool? Done = null,
    string[]? Dirs = null,
    bool? More = null)
{
    public static FolderResult Success(string? message = null) => new(true, FolderCodes.Ok, message);

    public static FolderResult Fail(string code, string message, Dictionary<string, string>? errors = null) =>
        new(false, code, message, null, null, null, null, errors);
}

/// <summary>The words for each way a test can fail. These five sentences are the whole list.</summary>
public static class FolderSentences
{
    public const string NotFound = "Can't find that server.";
    public const string WrongPassword = "Wrong user name or password.";
    public const string AccessDenied = "The server signed this user in, but won't let it open that folder. Check this user's permissions on the NAS.";
    public const string NoFolder = "That folder isn't shared by the server.";
    public const string Timeout = "The server didn't answer in time.";
    public const string TooNew = "This server needs a newer sign-in type than Couchbox supports.";
    public const string NoShares = "Couldn't list that server's folders.";
    public const string NothingFound = "I couldn't find any file servers. Check that your NAS is on and on the same network.";
    public const string SignInFailed = "That user name or password didn't work. Try again.";

    public static string For(string code) => code switch
    {
        FolderCodes.NotFound => NotFound,
        FolderCodes.WrongPassword => WrongPassword,
        FolderCodes.AccessDenied => AccessDenied,
        FolderCodes.NoFolder => NoFolder,
        FolderCodes.Timeout => Timeout,
        FolderCodes.TooNew => TooNew,
        _ => NotFound,
    };

    public static string Connected(int folders) =>
        folders == 1 ? "Connected. I can see 1 folder." : $"Connected. I can see {folders} folders.";
}

public static class FolderJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

/// <summary>Where the folder helper reads and writes. Tests point these at a temp directory.</summary>
public sealed record FolderPaths
{
    /// <summary>Root-only, on the data partition. Survives A/B updates.</summary>
    public string MountsDir { get; init; } = "/var/lib/couchbox/mounts";

    /// <summary>Where the folders appear: one empty directory per folder, on the data partition.</summary>
    public string SharesDir { get; init; } = "/var/lib/couchbox/shares";

    /// <summary>Generated systemd units for this boot.</summary>
    public string UnitDir { get; init; } = "/run/systemd/system";

    /// <summary>Socket, status.json and the scratch spots for Test connection.</summary>
    public string RunDir { get; init; } = "/run/couchbox-mounts";

    public string SocketPath => Path.Combine(RunDir, "mounts.sock");

    public string MountsFile => Path.Combine(MountsDir, "mounts.json");

    public string CredsDir => Path.Combine(MountsDir, "creds");

    public string StatusFile => Path.Combine(RunDir, "status.json");

    /// <summary>Private (0700) directory for test mount points and temporary sign-in files.</summary>
    public string ScratchDir => Path.Combine(RunDir, "scratch");

    public string CredFile(string id) => Path.Combine(CredsDir, id + ".cred");

    public string MountPoint(string id) => Path.Combine(SharesDir, id);

    public static FolderPaths Default { get; } = new();
}
