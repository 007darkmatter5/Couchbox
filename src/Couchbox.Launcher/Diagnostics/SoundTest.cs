using System.Text;

namespace Couchbox.Launcher.Diagnostics;

/// <summary>Where the sound output files live. Tests point these at a temp directory.</summary>
public sealed record SoundPaths
{
    /// <summary>Couch-writable. The launcher drops its test request here.</summary>
    public string RunDir { get; init; } = "/run/couchbox";

    /// <summary>Root-owned, world-readable. couchbox-sound writes the chosen output and the test result here.</summary>
    public string SoundDir { get; init; } = "/run/couchbox-sound";

    public string RequestFile => Path.Combine(RunDir, "sound-request");

    public string StatusFile => Path.Combine(SoundDir, "test-status");

    public string OutputFile => Path.Combine(SoundDir, "output");

    /// <summary>What couchbox-sound wrote for ALSA's default. On the PC image (0.6.65) it holds the shared dmix "couchbox_out".</summary>
    public string HostConfFile => Path.Combine(SoundDir, "asound.conf");

    /// <summary>The launcher user's home: flatpak keeps each app's sandbox files under it (.var/app/ID).</summary>
    public string HomeDir { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 1 } home ? home : "/var/lib/couch";

    /// <summary>Every output the helper found (0.6.44), one per line: id, name, card, device, kind, connected.</summary>
    public string OutputsFile => Path.Combine(SoundDir, "outputs.tsv");

    /// <summary>Couch-writable folder on the data partition: the sound choices (the box default and each app's own), kept across updates.</summary>
    public string ChoiceDir { get; init; } = "/var/lib/couchbox/sound";

    public string ChoiceFile => Path.Combine(ChoiceDir, "choice");

    /// <summary>The kernel's sound card folder (the USB stream details for an app's private sound setup are read from it).</summary>
    public string ProcAsound { get; init; } = "/proc/asound";

    public static SoundPaths Default { get; } = new();
}

/// <summary>What couchbox-sound last said about the test: State is running, done or failed; At is Unix seconds.</summary>
public sealed record SoundTestStatus(string State, long At, string Label, string Message);

/// <summary>
/// The launcher's side of Status > Play test sound. It drops a request file and reads two small files the
/// root helper writes. It never plays anything itself and never elevates: a systemd path unit turns the
/// request file into the root helper. Every read is strict, size-capped and never throws.
/// </summary>
public sealed class SoundTestService
{
    /// <summary>The files are a few hundred bytes. Anything bigger is not ours and is ignored.</summary>
    public const int MaxBytes = 16 * 1024;

    /// <summary>The longest label or message that is shown.</summary>
    public const int MaxText = 300;

    private readonly SoundPaths _paths;

    public SoundTestService(SoundPaths paths) => _paths = paths;

    /// <summary>Asks for the test sound. False if the request file could not be written.</summary>
    public bool RequestTest()
    {
        try
        {
            Directory.CreateDirectory(_paths.RunDir);
            // The root side never reads this; the file's existence is the request.
            File.WriteAllText(_paths.RequestFile, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + "\n");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>True while the request has not been picked up yet.</summary>
    public bool RequestPending => File.Exists(_paths.RequestFile);

    /// <summary>The last test result, or null when there is none or the file is not what we expect.</summary>
    public SoundTestStatus? ReadStatus()
    {
        var values = ReadKeyValues(_paths.StatusFile);
        if (values is null || !values.TryGetValue("state", out var state) || state is not ("running" or "done" or "failed"))
        {
            return null;
        }

        if (!values.TryGetValue("at", out var at)
            || !long.TryParse(at, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
        {
            return null;
        }

        return new SoundTestStatus(state, seconds, Text(values, "label"), Text(values, "message"));
    }

    /// <summary>The one plain line that names the chosen output (for example "TV (S90F) over HDMI"), or null if nothing is chosen.</summary>
    public string? ReadOutputLabel()
    {
        var values = ReadKeyValues(_paths.OutputFile);
        if (values is null || !values.TryGetValue("state", out var state) || state != "ok")
        {
            return null;
        }

        var label = Text(values, "label");
        return label.Length == 0 ? null : label;
    }

    internal static string Text(Dictionary<string, string> values, string key)
    {
        if (!values.TryGetValue(key, out var value))
        {
            return string.Empty;
        }

        var clean = new string(value.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return clean.Length > MaxText ? clean[..MaxText] : clean;
    }

    internal static Dictionary<string, string>? ReadKeyValues(string path)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxBytes)
            {
                return null;
            }

            string text;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var buffer = new byte[(int)Math.Min(stream.Length, MaxBytes)];
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = stream.Read(buffer, read, buffer.Length - read);
                    if (n == 0)
                    {
                        break;
                    }

                    read += n;
                }

                text = new UTF8Encoding(false).GetString(buffer, 0, read);
            }

            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in text.Split('\n'))
            {
                var eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                // The first one wins: a repeated key is not ours to second-guess.
                values.TryAdd(line[..eq].Trim(), line[(eq + 1)..].Trim());
            }

            return values;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
