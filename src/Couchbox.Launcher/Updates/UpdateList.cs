using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Couchbox.Launcher.Apps;

namespace Couchbox.Launcher.Updates;

/// <summary>One target's payload as the update list names it. <see cref="Sha256"/> is lower-case hex.</summary>
public sealed record ListTarget(string Name, string Url, long Size, string Sha256);

public sealed record ListRelease(
    SemVer Version,
    string Tag,
    bool Prerelease,
    string Channel,
    string Published,
    string SumsUrl,
    string SumsSha256,
    IReadOnlyDictionary<string, ListTarget> Targets,
    IReadOnlyList<string>? Notes = null)
{
    /// <summary>The short "What's new" bullets (empty when the list has none).</summary>
    public IReadOnlyList<string> Notes { get; init; } = Notes ?? [];
}

/// <summary>A list that passed every check. <see cref="Signed"/> says an envelope with a trusted signature carried it.</summary>
public sealed record ParsedList(long Serial, string Generated, IReadOnlyList<ListRelease> Releases, bool Signed)
{
    /// <summary>The same releases in the shape <see cref="ReleaseFeed"/> picks from, with the sha256 pins.</summary>
    public IReadOnlyList<Release> ToReleases() =>
        [.. Releases.Select(r => new Release(
            r.Tag,
            r.Version,
            r.Prerelease,
            [
                new ReleaseAsset(ReleaseFeed.SumsName, r.SumsUrl, r.SumsSha256),
                .. r.Targets.Values.Select(t => new ReleaseAsset(t.Name, t.Url, t.Sha256, t.Size)),
            ],
            r.Notes))];
}

/// <summary>What reading a fetched list found. <see cref="Reason"/> is a short word for the log.</summary>
public sealed record ListCheck(ParsedList? List, string Reason)
{
    public bool Ok => List is not null;

    public static ListCheck Bad(string reason) => new(null, reason);
}

/// <summary>
/// The update list couchbox-updates/1: a small JSON file on a release-download URL (not GitHub's rate-limited API).
/// It names each usable release, the payload for pc, pi4 and pi5 and the sha256 of every file the installer fetches.
/// It may be wrapped in a signed envelope {"format":"couchbox-updates-signed/1","keyId","list" (base64 of the
/// exact list bytes),"signature" (base64 DER ECDSA P-256 / SHA-256)}. The signed message is
/// "couchbox-updates/1\n" and then the list bytes, so a Store feed signature can never pass for one of these.
/// </summary>
public static class UpdateList
{
    public const string Format = "couchbox-updates/1";
    public const string SignedFormat = "couchbox-updates-signed/1";

    /// <summary>
    /// While false an unsigned list is accepted (a signed one must still verify). A later release sets this
    /// to true once the published list is always signed and every box in the field can check it.
    /// </summary>
    public const bool RequireSignature = false;

    public const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>In order. An array so a mirror (Cloudflare Pages) can be added without changing the code around it.</summary>
    public static readonly string[] DefaultUrls =
        ["https://github.com/007darkmatter5/Couchbox/releases/download/update-list/updates.json"];

    private static readonly Regex Sha256Hex = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);
    private static readonly string[] TargetNames = ["pc", "pi4", "pi5"];

    /// <summary>
    /// Is this a regular file (not a link) in a directory owned by root, itself owned by root and not writable by
    /// group or others? The launcher reads the root updater's saved list only if so.
    /// </summary>
    public static bool RootFileTrusted(string path)
    {
        try
        {
            var info = new FileInfo(path);
            var dir = info.DirectoryName;
            return info.Exists && info.LinkTarget is null && dir is not null
                && TestKeys.RootOwnedAndTight(path) && TestKeys.RootOwnedAndTight(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static byte[] SignedMessage(byte[] listBytes) =>
        [.. Encoding.ASCII.GetBytes(Format + "\n"), .. listBytes];

    /// <summary>Reads fetched or saved bytes: a plain list or a signed envelope.</summary>
    public static ListCheck Read(byte[] bytes, TrustedKeys keys, bool allowHttp = false, bool requireSignature = RequireSignature)
    {
        if (bytes.Length == 0 || bytes.Length > MaxBytes)
        {
            return ListCheck.Bad("wrong size");
        }

        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ListCheck.Bad("bad file");
            }

            switch (Text(root, "format"))
            {
                case Format:
                    return requireSignature ? ListCheck.Bad("not signed") : ReadList(root, allowHttp, signed: false);
                case SignedFormat:
                    return ReadEnvelope(root, keys, allowHttp);
                default:
                    return ListCheck.Bad("wrong format");
            }
        }
        catch (JsonException)
        {
            return ListCheck.Bad("bad json");
        }
    }

    private static ListCheck ReadEnvelope(JsonElement root, TrustedKeys keys, bool allowHttp)
    {
        var keyId = Text(root, "keyId");
        var list = Text(root, "list");
        var signature = Text(root, "signature");
        if (keyId is null || list is null || signature is null)
        {
            return ListCheck.Bad("bad envelope");
        }

        byte[] listBytes;
        byte[] signatureBytes;
        try
        {
            listBytes = Convert.FromBase64String(list);
            signatureBytes = Convert.FromBase64String(signature);
        }
        catch (FormatException)
        {
            return ListCheck.Bad("bad base64");
        }

        if (!keys.TryGet(keyId, out var spki))
        {
            return ListCheck.Bad("unknown key");
        }

        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spki, out _);
            if (!ecdsa.VerifyData(SignedMessage(listBytes), signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            {
                return ListCheck.Bad("bad signature");
            }
        }
        catch (CryptographicException)
        {
            return ListCheck.Bad("bad signature");
        }

        if (listBytes.Length == 0 || listBytes.Length > MaxBytes)
        {
            return ListCheck.Bad("wrong size");
        }

        try
        {
            using var inner = JsonDocument.Parse(listBytes, new JsonDocumentOptions { MaxDepth = 16 });
            if (inner.RootElement.ValueKind != JsonValueKind.Object || Text(inner.RootElement, "format") != Format)
            {
                return ListCheck.Bad("wrong format");
            }

            return ReadList(inner.RootElement, allowHttp, signed: true);
        }
        catch (JsonException)
        {
            return ListCheck.Bad("bad json");
        }
    }

    private static ListCheck ReadList(JsonElement root, bool allowHttp, bool signed)
    {
        if (!root.TryGetProperty("serial", out var serialElement) || serialElement.ValueKind != JsonValueKind.Number
            || !serialElement.TryGetInt64(out var serial) || serial < 0)
        {
            return ListCheck.Bad("bad serial");
        }

        if (!root.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
        {
            return ListCheck.Bad("no releases");
        }

        var kept = new List<ListRelease>();
        foreach (var item in releases.EnumerateArray())
        {
            if (ReadRelease(item, allowHttp) is { } release)
            {
                kept.Add(release);
            }
        }

        return new ListCheck(new ParsedList(serial, Text(root, "generated") ?? string.Empty, kept, signed), "ok");
    }

    /// <summary>Null when the entry is not usable: it is dropped, the rest of the list stands.</summary>
    private static ListRelease? ReadRelease(JsonElement item, bool allowHttp)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var versionText = Text(item, "version");
        var tag = Text(item, "tag");
        if (!SemVer.TryParse(versionText, out var version) || tag != "v" + versionText
            || !Flag(item, "prerelease", out var prerelease)
            || !item.TryGetProperty("sums", out var sums) || sums.ValueKind != JsonValueKind.Object
            || Text(sums, "url") is not { } sumsUrl || !ReleaseFeed.UrlAllowed(sumsUrl, allowHttp)
            || Text(sums, "sha256") is not { } sumsHash || !Sha256Hex.IsMatch(sumsHash))
        {
            return null;
        }

        var published = string.Empty;
        if (item.TryGetProperty("published", out var publishedElement))
        {
            if (publishedElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            published = publishedElement.GetString()!;
        }

        var targets = new Dictionary<string, ListTarget>();
        if (item.TryGetProperty("targets", out var map) && map.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in TargetNames)
            {
                if (map.TryGetProperty(name, out var entry) && ReadTarget(entry, allowHttp) is { } target)
                {
                    targets[name] = target;
                }
            }
        }

        return new ListRelease(version, tag!, prerelease, Text(item, "channel") ?? string.Empty, published, sumsUrl, sumsHash, targets, ReadNotes(item));
    }

    public const int MaxNotes = 12;
    public const int MaxNoteChars = 200;

    /// <summary>The optional "notes" bullets. Anything unexpected is ignored; this never drops the release.</summary>
    private static List<string> ReadNotes(JsonElement item)
    {
        var notes = new List<string>();
        if (!item.TryGetProperty("notes", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return notes;
        }

        foreach (var entry in array.EnumerateArray())
        {
            if (notes.Count >= MaxNotes)
            {
                break;
            }

            if (entry.ValueKind == JsonValueKind.String && entry.GetString()?.Trim() is { Length: > 0 } text)
            {
                notes.Add(text.Length > MaxNoteChars ? text[..MaxNoteChars] : text);
            }
        }

        return notes;
    }

    private static ListTarget? ReadTarget(JsonElement entry, bool allowHttp)
    {
        if (entry.ValueKind != JsonValueKind.Object
            || Text(entry, "name") is not { Length: > 0 } name || name.Contains('/') || name.Contains('\\')
            || Text(entry, "url") is not { } url || !ReleaseFeed.UrlAllowed(url, allowHttp)
            || Text(entry, "sha256") is not { } hash || !Sha256Hex.IsMatch(hash)
            || !entry.TryGetProperty("size", out var size) || size.ValueKind != JsonValueKind.Number
            || !size.TryGetInt64(out var bytes) || bytes <= 0)
        {
            return null;
        }

        return new ListTarget(name, url, bytes, hash);
    }

    private static string? Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool Flag(JsonElement item, string name, out bool value)
    {
        value = false;
        if (!item.TryGetProperty(name, out var element) || element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return false;
        }

        value = element.ValueKind == JsonValueKind.True;
        return true;
    }
}
