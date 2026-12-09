using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Look;

public enum RotationKeyKind
{
    Unsplash,
    Pexels,
}

/// <summary>
/// The household's own Unsplash and Pexels keys, in keys.json (folder 0700, file 0600, written through a temp file and
/// a rename). A key is never logged, never part of <see cref="ToString"/> and never shown whole: pages get
/// <see cref="Mask"/> only. No key ships with Couchbox.
/// </summary>
public sealed class RotationKeyStore
{
    public const int MaxKey = 200;
    public const string BadKeyText = "That doesn't look like a key. Paste just the key, with no spaces, up to 200 characters.";

    private sealed record Saved(
        [property: JsonPropertyName("unsplash")] string? Unsplash,
        [property: JsonPropertyName("pexels")] string? Pexels);

    private readonly string _file;
    private readonly object _lock = new();

    public RotationKeyStore(string directory)
    {
        _file = Path.Combine(directory, "keys.json");
    }

    /// <summary>Raised after a key is saved or removed.</summary>
    public event Action? Changed;

    /// <summary>Tells nothing about the keys: this ends up in logs and test output.</summary>
    public override string ToString() => "RotationKeyStore(keys hidden)";

    public bool Has(RotationKeyKind kind) => Get(kind) is not null;

    /// <summary>The key itself, for the one request that needs it. Never pass it to a page or a log.</summary>
    public string? Get(RotationKeyKind kind)
    {
        lock (_lock)
        {
            var saved = Read();
            var key = kind == RotationKeyKind.Unsplash ? saved.Unsplash : saved.Pexels;
            return string.IsNullOrEmpty(key) ? null : key;
        }
    }

    /// <summary>"••••••••abcd" (the last four), "Saved" for a short key, or null when there is no key.</summary>
    public string? Mask(RotationKeyKind kind)
    {
        var key = Get(kind);
        if (key is null)
        {
            return null;
        }

        return key.Length >= 12 ? new string('•', 8) + key[^4..] : "Saved";
    }

    /// <summary>The trimmed key when it is allowed (1 to 200 visible characters, no spaces inside), else null.</summary>
    public static string? Clean(string? typed)
    {
        var key = typed?.Trim() ?? "";
        return key.Length is > 0 and <= MaxKey && key.All(c => c is > ' ' and <= '~') ? key : null;
    }

    /// <summary>False when the key is not allowed or the file can't be written.</summary>
    public bool Save(RotationKeyKind kind, string typed)
    {
        if (Clean(typed) is not { } key)
        {
            return false;
        }

        lock (_lock)
        {
            var saved = Read();
            var next = kind == RotationKeyKind.Unsplash ? saved with { Unsplash = key } : saved with { Pexels = key };
            if (!SecretFile.Write(_file, JsonSerializer.SerializeToUtf8Bytes(next)))
            {
                return false;
            }
        }

        Changed?.Invoke();
        return true;
    }

    public void Remove(RotationKeyKind kind)
    {
        lock (_lock)
        {
            var saved = Read();
            var next = kind == RotationKeyKind.Unsplash ? saved with { Unsplash = null } : saved with { Pexels = null };
            SecretFile.Write(_file, JsonSerializer.SerializeToUtf8Bytes(next));
        }

        Changed?.Invoke();
    }

    private Saved Read()
    {
        try
        {
            return JsonSerializer.Deserialize<Saved>(File.ReadAllText(_file)) ?? new Saved(null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return new Saved(null, null);
        }
    }
}
